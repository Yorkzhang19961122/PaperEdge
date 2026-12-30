# 模块功能设计（Module Design）

> 面向接手开发的 AI agent / 工程师。描述“每个模块负责什么、规则是什么、改哪里”。
> 架构、启动流程、线程模型和发布流程见 [`ARCHITECTURE.md`](ARCHITECTURE.md)；使用说明见 [`USER_GUIDE.md`](USER_GUIDE.md)；版本变化见 [`CHANGELOG.md`](CHANGELOG.md)。

## 0. 分层总览

```text
PaperEdge.Core（net10.0，无 UI 依赖）
  Models.cs            领域模型 / 枚举 / AppData / TaskDraft / JSON 配置
  TaskRules.cs         纯规则：分组、排序、日期/截止文案、数量、手动排序、提醒时刻
  QuickAddParser.cs    行内快速输入解析
  TodoSearch.cs        全文搜索
  TodoStore.cs         内存中的唯一数据源 + 校验 + 撤销 + 事件
  JsonDataStore.cs     原子保存、备份、载入/恢复、手动备份
        ▲
PaperEdge.App（net10.0-windows，WPF + WinForms 托盘）
  App.xaml.cs          进程启动、数据目录解析、单实例、全局 TextBox 双击全选、异常兜底
  MainController.cs    运行时总控：窗口、托盘、热键、提醒、保存、定位、全屏、生命周期
  Services/            DataPathResolver、ThemeManager、TrayService、HotkeyService、
                       AutostartService、ReminderCenter、DemoDataSeeder、FullscreenDetector
  Infrastructure/      WindowLayout、NativeMethods、TimeOptionList、UiTextMeasure、
                       Converters、ObservableObject、RelayCommand
  ViewModels/          PanelViewModel(+QuickAdd, +ProjectChips)、TaskEditorVm、
                       SettingsViewModel、PeekViewModel、CapsuleViewModel、TaskItemVm 等
  Views/               Capsule / Peek / Panel / QuickAdd / Reminder / Settings 窗口 + XAML
  Themes/              Light.xaml、Dark.xaml、Styles.xaml
  UiSmokeRunner.cs     离屏 UI 冒烟（真实 VM/窗口，输出 20 张 PNG + 报告）
  ControllerSmokeRunner.cs  真实 MainController 集成冒烟（虚拟光标 + 计时器）
        ▲
PaperEdge.Core.Tests（xUnit，94 个用例）
```

依赖方向：`App -> Core`，`Tests -> Core`；Core 不引用 WPF/WinForms。App 内部的 ViewModel 可以引用 Core 规则，但窗口不直接改 store。所有会修改数据的操作都经过 `TodoStore`，随后由事件驱动刷新/保存。

---

## 1. Core 模块

### 1.1 Models.cs — 数据模型与 JSON 约定

| 类型 | 关键内容 |
| --- | --- |
| `Priority` | `P0=0, P1=1, P2=2, P3=3, None=4`；`PriorityRank` 直接使用枚举值，值越小越优先 |
| `SortMode` | `Smart=0, Manual=1` |
| `TaskGroup` | `Overdue=0, Today=1, Starred=2, Unscheduled=3, Tomorrow=4, ThisWeek=5, Later=6` |
| `DockSide` | `Right=0, Left=1` |
| `AppTheme` | `System, Light, Dark` |
| `TodoItem` | Id（32 位无连字符 GUID）、Title、Notes、IsStarred、Priority、DueDate?、DueTime?、ReminderMinutesBefore?、NextReminderAt?、ProjectId?、Subtasks、IsCompleted、CompletedAt?、SortOrder、CreatedAt、UpdatedAt |
| `Subtask` | 一层子任务：Id、Title、IsDone |
| `Project` | Id、Name、Color（`#RRGGBB`）、CreatedAt |
| `HotkeySetting` | Win32 `MOD_*` 组合键 + 虚拟键码；默认 `Ctrl+Alt+Space`（Modifiers=3, VirtualKey=0x20） |
| `AppSettings` | 见 §3；`CurrentSettingsVersion = 2` |
| `AppData` | `SchemaVersion = 1`、Tasks、Projects、Settings |
| `TaskDraft` | 创建/编辑时的输入载体；`ProjectName` 非空时优先创建/复用项目 |
| `JsonConfig` | `camelCase`、缩进、不转义中文、枚举序列化为 `camelCase` 字符串；`Serialize/Deserialize` |

约定：

- 所有可变数据对象都用 `new` 初始化列表，避免反序列化缺字段时为空。
- `Ids.NewId()` = `Guid.NewGuid().ToString("N")`。
- `NextReminderAt` 是持久化的“下一次触发时刻”，用它可以跨重启补提醒。
- `Checklist` 只有一层子任务；没有重复任务/依赖/附件/时区字段。

### 1.2 TaskRules.cs — 分组、排序与日期规则

**分组顺序**（`GroupOrder`）：
`Overdue -> Today -> Starred -> Unscheduled -> Tomorrow -> ThisWeek -> Later`，空组不生成。

`Classify(task, now)`：

1. `IsOverdue`：`DueDate < today`，或 `DueDate == today && DueTime != null && now > dueDate+dueTime`；只有日期且当天 → 不是逾期。
2. `DueDate == today` → `Today`。
3. `IsStarred` → `Starred`（在检查明天/未来之前；因此星标任务永远优先于未来日期分组）。
4. `DueDate == null` → `Unscheduled`。
5. `DueDate == today+1` → `Tomorrow`。
6. `endOfWeek = today + ((Sunday - today.DayOfWeek + 7) % 7)`（周一为一周开始）；`DueDate <= endOfWeek` → `ThisWeek`。
7. 其余 → `Later`。

注意边界：今天是周六时，明天（周日）属于 `Tomorrow`，`ThisWeek` 为空；今天是周日时，下周一属于 `Tomorrow`，下周二及以后属于 `Later`。已有单元测试覆盖周日跨周。

**截止文案**：`FormatDue` = 今天/明天/昨天/周几（未来 6 天内）/M月D日（当年）/YYYY年M月D日；有时间追加 `HH:mm`。`FormatFullDate` 用于编辑浮层。`FormatReminder` 用于提醒预设文案。

**排序**：

- `CompareSmart`：PriorityRank → 到期时刻（只有日期视为 23:59:59；无日期为 `DateTimeOffset.MaxValue`）→ SortOrder → CreatedAt → Id。
- `CompareManual`：SortOrder → CreatedAt → Id。
- `BuildOpenSections` 对未完成且属于当前项目的任务分组，按组顺序和排序返回 `TaskSection(Group, Title, Tasks)`。
- `GetCompleted`：已完成，按 CompletedAt 倒序，再手动排序。
- `CountActive`：逾期/今天计数，支持项目过滤；`CountCapsule` = 全部项目的 CountActive（胶囊只显示逾期+今天）。
- `RenumberManual`：把当前智能顺序（按分组顺序）冻结为 SortOrder 10, 20, 30…；已完成任务不动。
- `MoveWithinGroup`：只允许同一分组内移动；重排全部未完成任务，返回 false 表示拒绝（跨组/同任务/找不到/已完成）。不接受跨分组拖放。
- `NextSortOrder`：全局最大 SortOrder + 10。

**提醒时刻**：

- `ComputeReminderMoment`：有 DueDate 且有 ReminderMinutesBefore 时，用 `DueTime ?? 09:00` 与 `now.Offset` 计算到期时刻，再减分钟数；否则 null。
- `ScheduleNewReminder`：仅当计算出的时刻严格晚于 now 时返回，否则 null（新建/编辑不立即补发）。
- 提醒预设：null 不提醒、0 到期时、10、30、60、1440 分钟。
- 新任务/编辑后按字段变化（到期日/时间/提醒）重新排期；`NextReminderAt` 由 `TodoStore` 或 ReminderCenter 维护。

### 1.3 QuickAddParser.cs — 行内语法

- 输入按空白切分；标记必须位于行首或前面是空白（`(?<!\S)`），否则留在标题里。
- 处理顺序：`#项目` → `!优先级` → `@日期/时间`；被识别的标记从标题中移除，剩余连续空白归一为空格并 Trim。
- 项目：`#` 后非空白字符，去掉尾部标点；同名项目（不区分大小写）复用。
- 优先级：`!p0..!p3`/`!0..!3`（p 大小写均可），可带尾部标点。
- 日期：今天/明天/后天/大后天；星期（`周X/星期X`、`下周X`；本周内最近一次，今天算本周）；`MM-DD` 或 `YYYY-MM-DD`（省略年份且已过时顺延下一年）；日期可紧跟时间（`18:00`/`9点30分`，需要无空格地连在日期后，支持全角冒号）。
- 时间：只有时间时默认今天；与同行的日期标记组合时以日期为准；日期标记优先于时间标记。
- `QuickAddResult`：清理后的 Title、Priority、DueDate、DueTime、ProjectName。没有标题时 view model 会拒绝创建。
- 与右侧选择器的优先级：`PanelViewModel.AddQuickTaskWithComposer` 先解析文本，再用右侧已选值覆盖项目/优先级/日期/时间/提醒；未选的字段才用文本解析值。右侧截止日期优先，未选截止时采用文本日期；文本有日期且右侧未选时默认到期时提醒的规则在 UI 层处理（见 QuickAdd partial）。

### 1.4 TodoSearch.cs — 搜索

- `SplitTerms`：按空白（null 分隔符）分割、去重（忽略大小写）。
- `Matches`：在 Title、Notes、项目名、所有子任务标题拼接文本中做 `OrdinalIgnoreCase` 包含判断；所有词都命中才算匹配（AND）。空查询返回空结果。
- `Search`：在所有任务（含已完成）中匹配；未完成部分用 `TaskRules.BuildOpenSections`（智能排序、跨项目）排列，已完成用 `GetCompleted`。搜索不受当前项目筛选影响。

### 1.5 TodoStore.cs — 数据源、校验与撤销

- 构造时 `NormalizeData`：补空列表/空项目设置；空 Id 生成新 Id；`ProjectId` 空字符串→null；项目颜色非法（不是 `#RRGGBB`）→调色板首色；空项目 Id 补 Id；`SchemaVersion<=0`→1。
- 事件：`Changed`（任务/项目/设置变化后）、`SaveRequested`（需要写盘，触发 400ms 防抖）、`SettingsChanged`（仅设置变化；用于重新应用主题/热键/自启等）。
- 撤销：每次任务/项目变更前把 `Tasks + Projects` 序列化为快照（不包含 Settings）；最多 25 步（`MaxUndo`）；`Undo` 恢复后 `NormalizeData` 并触发 `Changed/SaveRequested`；`NextUndoLabel` 用于底栏提示。`UpdateSettings` 和 `SetNextReminder` 不入撤销栈。
- 校验/限制：Title 300、Notes 5000、Subtask 200、项目名 40、提醒分钟数 30 天；空白子任务跳过；子任务 Id 重复则换新 Id；Title 为空则 `AddTask` 抛 `ArgumentException`（见 `AddTask`）；项目按名称不区分大小写唯一；新项目从 `ProjectPalette` 选第一个未用颜色（不足时按索引循环）。
- 任务操作：
  - `AddTask`：归一化 → 解析项目（ProjectName 优先）→ 设置 SortOrder（追加）→ 计算提醒（只排未来）→ 记录 Undo → 触发 Changed/SaveRequested。
  - `AddQuickTask`：从解析结果创建（Title 为空会抛错；引用项目名）。
  - `UpdateTask`：归一化草稿、比较字段；`NextReminderAt` 仅在到期/时间/提醒变化时重算；分组变化/子任务重开时调整 SortOrder；空值 UI 校验在 TaskEditorVm 先做。**不会因为保存后所有子任务已完成而自动完成父任务**——由 `PanelViewModel.SaveEditor` 在保存后弹出确认框，用户确认再调用 `SetCompleted`。
  - `SetCompleted`：**父任务还有未完成子任务时 `SetCompleted(id, true)` 返回 `false`，不修改数据、不增加撤销步骤**；无子任务或所有子任务已完成时才允许勾选完成（全部完成后的完成只设置父任务状态）。取消完成（`completed=false`）会把所有子任务 `IsDone` 一并置空并重新打开父任务；取消完成时把 SortOrder 推到末尾；`NextReminderAt` 清空。
  - `SetSubtaskDone`：**只更新子任务状态，不再自动完成父任务**——勾选最后一个子任务后由 UI 弹确认框，确认才调用 `SetCompleted`；取消任一子任务→父任务重开；重开时 SortOrder 推到末尾；子任务状态与父任务保持一致。
  - `ToggleStar`、`DeleteTask`、`ClearCompleted(projectId)`（可限项目；返回删除数；触发生命周期）、`SetSortMode`（切到 Manual 时调用 `RenumberManual`）、`MoveTask`（调用 TaskRules.MoveWithinGroup）、`SetNextReminder`（提醒服务专用，不入撤销）。
  - 项目：`GetOrCreateProject`、`RenameProject`（同名不区分大小写拒绝）、`CycleProjectColor`、`DeleteProject`（任务 ProjectId 置 null）；项目修改均入撤销栈。
- **不变量**：`Tasks`/`Projects` 是 `Data` 的同一引用；`Undo` 会整体替换这两个列表引用（视图只通过事件刷新）；ViewModels 使用 `_store.Tasks` 每次重新枚举。ID 在实体生命周期内保持稳定。

### 1.6 JsonDataStore.cs — 持久化与恢复

- 目录：`DataDirectory`、`DataFilePath=data.json`、`PreviousFilePath=data.bak.json`、`BackupsDirectory=backups`。
- `Load()`：
  1. 创建目录；若 `data.json` 可读则返回。
  2. 主文件不可读：先把损坏主体改名 `data.corrupt-*.json` 保留；若改名失败则标记下一次保存跳过一次 `data.bak.json`（避免坏数据覆盖最后好版本）。
  3. 依次尝试 `data.bak.json`、`backups\data-*.json`（按文件名从新到旧）；首个可读即返回，并带 `RecoveredFrom`。
  4. 全部不可读：返回全新 `AppData`、`StartedEmpty=true`，损坏文件保留。
- `Save(data)`：
  - 序列化 JSON（UTF-8 无 BOM）→ 写 `data.json.tmp`（FileOptions.WriteThrough，flushToDisk）→ 用 `File.Replace` 原子替换（失败降级 Copy + Move）→ 旧主体成为 `data.bak.json`。
  - 每次保存尝试 `TryCreateDailyBackup`：若 `backups\data-YYYY-MM-DD.json` 不存在则写当天快照；之后 `PruneDailyBackups` 只保留最近 14 个（`BackupRetention=14`）。每日快照取**当天首次保存**的内容；保存失败不使主保存失败。
  - 首次写入（无旧 data.json）不会生成 data.bak。
- `EnsureDailyBackup`：启动时有有效数据时调用，确保当天快照存在。
- `CreateManualBackup`：`manual-YYYYMMDD-HHmmss.json`（同秒追加 -1、-2）；只保留最近 14 份手动快照；返回路径。
- 正则 `data-\d{4}-\d{2}-\d{2}.json` 只匹配每日快照；手动备份单独匹配；损坏副本 `data.corrupt-*` 不参与加载/备份计数。
- **不同步、不加密、无云**；数据是明文可读 JSON，安全依赖本机用户目录权限。

---

## 2. App 层：模块与职责

### 2.1 App.xaml.cs

- 先注册 `TextBox` 类级 `PreviewMouseLeftButtonDown`：`ClickCount >= 2` 且非只读/已禁用时 `Focus + SelectAll`，`e.Handled=true`。这是双击全选的唯一实现。
- 先处理 `--ui-smoke` / `--controller-smoke`（独立输出目录、退出码），再进入正常启动。
- `DataPathResolver.Resolve` → 记录启动日志。
- 单实例：按**规范化数据目录路径的 SHA-256 前 8 字节**生成 key，创建 `Local\PaperEdge.Instance.{key}` 互斥体与 `Local\PaperEdge.Show.{key}` 事件；第二个实例 Set 事件后退出；后台线程等待事件，收到后 `Dispatcher.BeginInvoke(ShowPanelFromExternal)`。
- 异常：`DispatcherUnhandledException` 记 `error.log` + 弹窗（每次进程只弹一次未处理错误），不立即退出；启动失败写日志并弹窗。
- 退出：取消监听线程、Dispose controller、释放互斥体/事件。

### 2.2 MainController.cs

运行时总控（WinForms 托盘 + WPF 窗口 + 计时器）。

- 构造顺序：`JsonDataStore.Load` → `TodoStore` → 设置规范化 → `ThemeManager.Apply(theme)`（先应用主题，保证后续窗口构造时画刷正确）→ 启动备份（已有主数据文件时 `EnsureDailyBackup`）→ 创建 `PanelViewModel / PeekViewModel / ReminderCenter` → 创建 6 个窗口并设 DataContext → 托盘、菜单与事件 → 计时器 → 绑定 store/reminder 事件 → 创建托盘 handle、注册全局热键、创建并显示胶囊 → 订阅系统事件 → 初始计数。
- 计时器：
  - `_saveTimer` 400ms（Background priority）：合并 store 的 `SaveRequested`；`SettingsChanged` 触发的保存会跳过防抖直接由设置路径写盘（`_settingsSaveHandled`）。
  - `_tickTimer` 15s：`ReminderCenter.CheckNow` + 时间敏感刷新（日期变化导致分组变化时 Refresh 各视图、重算时间签名）。
  - `_fullscreenTimer` 1200ms：检测前台窗口是否全屏；胶囊隐藏/恢复；面板打开时不因全屏收起。
  - `_peekShowTimer` 250ms / `_peekHideTimer` 220ms：悬停预览延迟显示/延迟隐藏。
- 保存：`FlushSaveNow(showError)`；失败写 `error.log`，首次/显式时托盘气泡或弹窗；退出前再保存一次。
- 提醒：`ReminderCenter.AlertRequested` → `ReminderWindow.Show()` + 可选系统提示音；提醒窗口位置由 `WindowLayout.AlignReminder` 按主显示器工作区对齐。
- 面板生命周期：
  - `ShowPanel`：记录 `_panelTopPx`（首次/重新对位），计算屏幕与最大高度，淡入/滑入，激活并聚焦快速输入；`ShowPanelFromExternal` 用于单实例二次唤起。
  - `ClosePanel` / `OnPanelAutoCloseRequested`：自动收起受 `PanelViewModel.CanAutoCollapse`（非编辑、非固定、设置开启）约束；注意胶囊点击竞态——鼠标在胶囊上时自动收起直接忽略，并有 400ms 防抖防止收起后同一次点击重开。
  - `OnCapsuleClicked`：切换开关；`ShowQuickAdd` 若面板已开且非编辑则聚焦面板输入，否则显示独立速记窗。
  - `AlignPanel`：首次展开/胶囊移动/显示器变化重新对位；内容高度变化保持顶部固定，只在底部超出工作区时上移。
- 悬停预览：250ms 显示、220ms 隐藏；指针移动容差（跨间隙到卡片）由 `IsCursorInsideCard` 判断；点击预览卡打开面板。
- 胶囊：拖动、贴边、DPI/显示设置/会话结束/电源恢复处理；全屏检测；右键菜单；胶囊隐藏状态。
- 设置：`OpenSettings` 创建 `SettingsWindow`，回调包括 `TrySetHotkey`（先 Probe 再注册，冲突保留原值）、`TrySetAutostartRegistry`、`BackupNow`（先保存再 `CreateManualBackup`）、`OpenDataDirectory`；窗口关闭后置空引用。
- 其他：系统事件（显示设置、电源模式、用户偏好、会话结束）、Exit（保存/释放）。
- 开发启动参数：`--seed-demo` 在空数据上写演示、`--open-panel`、`--quick-add`、`--settings`。

### 2.3 Services

| 模块 | 职责与关键点 |
| --- | --- |
| `DataPathResolver` | 解析可写数据目录；显式 `--data-dir` / `PAPEREDGE_DATA_DIR`（兼容 `EDGETODO_DATA_DIR`）严格使用；候选顺序见用户指南 §7.1；探针文件名 `.paperedge-write-test-*`；已存在 data.json 的目录不可写直接抛错 |
| `ThemeManager` | 切换 Light/Dark/System 资源字典；跟随系统时响应系统主题；先应用主题再建窗口 |
| `TrayService` | WinForms NotifyIcon + ContextMenuStrip；左键点击打开、右键菜单；托盘提示“纸边待办 · PaperEdge”；由 MainController 订阅事件 |
| `HotkeyService` | 用胶囊窗口句柄注册全局热键（RegisterHotKey）；WM_HOTKEY 通知；Probe 检测冲突；Dispose 注销 |
| `AutostartService` | HKCU Run 项（值名 `PaperEdge`）读写；确保注册路径为 `PaperEdge.exe`；失败返回错误不抛未处理异常 |
| `ReminderCenter` | 提醒队列：`CheckNow` 查找未完成且 `NextReminderAt <= now` 且不在队列中的任务；触达后清除 `NextReminderAt` 并加入 `Items`；支持完成/稍后/知道了；**`Complete` 返回 `bool`，父任务还有未完成子任务时被 store 拒绝并保留提醒项、不移除**；`ReminderItemVm` 暴露 `CanComplete/HasIncompleteSubtasks/CompletionHint`（提醒卡完成按钮绑定禁用并显示提示）；存储变化时刷新已显示项的标题/项目/优先级/到期文案和子任务状态；事件 `Changed`、`AlertRequested` |
| `DemoDataSeeder` | 仅 `--seed-demo` 且空库时写入演示任务/项目；**不得对真实数据自动调用** |
| `FullscreenDetector` | 判断前台窗口是否无标题栏并覆盖显示器；供全屏避让使用 |
| `HotkeyFormatter` | 把 Win32 修饰符+虚拟键格式化为可读快捷键文本（托盘菜单显示） |
| `WindowLayout` | 纯布局计算：胶囊、速览、面板、速记、提醒对齐；显示器/工作区像素与 DIP；`CapsuleMargin=0`、面板顶部锚点、提醒外框留白 4px 等 |
| `UiTextMeasure` | 用 WPF FormattedText 估算项目标签文本宽度（项目筛选两行布局用） |
| `TimeOptionList` | 生成 96 个 15 分钟时间选项；`Build(existingTime)` 会把历史非整刻时间插入并排序 |
| `ObservableObject` / `RelayCommand` | 简单 INotifyPropertyChanged 基类与 ICommand 实现 |
| `Converters` | `BoolToVisibilityConverter`（WPF 绑定用） |
| `NativeMethods` | Win32 P/Invoke：鼠标位置、鼠标事件、SetForegroundWindow 等 |

### 2.4 ViewModels

#### PanelViewModel（`PanelViewModel.cs`、`PanelViewModel.QuickAdd.cs`、`PanelViewModel.ProjectChips.cs`）

状态：`_selectedProjectId`、`_isCompletedTab`、`_isSearchOpen`、`_searchText`、`_isEditorOpen`、`_isPinned`、`_collapsedGroups`、撤销提示、编辑/搜索/选择器相关状态。

- `Refresh()` 主刷新管线：
  1. 处理选中项目已删除（归 null）、项目数 `HasProjects`。
  2. 调用 `RebuildProjectChips()`。
  3. 计算计数（`TaskRules.CountActive`）、待办/已完成数量、底栏/空态文案、分组（`BuildOpenSections` + `_collapsedGroups`）和已完成列表（`GetCompleted`）；搜索打开时填充 `SearchResults`（`TodoSearch.Search`）且不显示项目筛选。
  4. 同步 `TodoTabText / CompletedTabText / SortModeText / HeaderSummaryText / DateText`，触发所有派生属性变更。
  5. 保留每行的 `IsSubtaskExpanded` 状态（由 `TaskItemVm` 自身维护/清理策略）。
- 快捷输入（QuickAdd partial）：`QuickAddPicker`（None/Project/Priority/Due）、`ToggleQuickAddPicker`、`CloseQuickAddPicker`、项目/优先级/提醒选择、月份切换、日期快捷、`QuickAddHasTime`（勾选时若空则设 `09:00`）、`QuickAddTimeText`、`CreateQuickAddProject`、`AddQuickTask`、`AddQuickTaskWithComposer`、`QuickAddError`、提交后 `ResetQuickAddComposer`。
  - 右侧选择器优先于文本解析；提醒默认值：只选日期时到期时；文本有日期而右侧未选时默认到期时；由 `BuildQuickAddDraft`/composer 处理。
  - 时间选项来自 `TimeOptionList.Default`。
- 项目筛选（ProjectChips partial）：
  - 每次 Refresh 重新构建 `_allProjectChips`：第一项“全部”，随后项目按**未完成待办数量降序**、同数量按原项目顺序。
  - `_projectChipAvailableWidth` 默认 400 DIP，由 `PanelWindow` 的 `ProjectChipsItems.SizeChanged` 与 Attach 时 `UpdateProjectChipLayoutWidth` 更新；宽度变化触发重算。
  - `FitsInTwoRows` 使用 `ProjectChipWidth = 40 + UiTextMeasure.TextWidth(name, 11.5)`（溢出标签按 40）估算；实际 XAML 中 chip 宽度含 padding/border/dot/margin。
  - `UpdateProjectChipDisplay`：全部放得下→无箭头；放不下→`HasProjectChipOverflow`；收起状态从最大可见前缀向下试（末尾可见项目 + 箭头标签必须两行内），若选中项目被隐藏且可见项目数≥2 则用选中项目替换最后一个可见项目；展开状态显示全部 + 收起箭头。`IsProjectChipsExpanded` 由 `ToggleProjectChipsExpanded` 切换。
  - `SelectProject(projectId)`：项目不存在则忽略；**再次点击已选中的同一项目**把目标设为 null（回到全部）；否则切换；`Refresh`。
- 子任务完成确认（v1.0.19）：
  - `ChangeSubtaskDone` 是列表内子任务回调的统一入口，先用 `_store.SetSubtaskDone` 保存子任务；如果刚刚勾选的是最后一个未完成子任务、且父任务原本未完成，则调用 `RequestParentCompletionConfirm`。
  - 确认状态：`_completionConfirmTaskId`、`IsCompletionConfirmOpen`、`CompletionConfirmMessage`；`CompletionConfirmMessage` 形如 `「{标题}」下的所有子任务已全部完成，是否将该待办标记为完成？`。事件 `CompletionConfirmFocusRequested` 让 `PanelWindow` 把焦点放到“暂不完成”按钮。
  - `ConfirmParentCompletion()`：先关闭确认状态，再调用 `_store.SetCompleted(taskId, true)`，然后聚焦快速输入；`CancelParentCompletion()`：只关闭确认状态并聚焦快速输入，父任务保持未完成。`Esc` 优先取消确认框（见 `PanelWindow.xaml.cs`）。
  - `CanAutoCollapse` 在确认框打开期间为 false，`ResetForClose` 会关闭确认框；`Refresh` 中的 `ValidateCompletionConfirm` 在待办被删/已完成/出现未完成子任务时自动收掉确认框。
  - `SaveEditor`：调用 `UpdateTask` 后，若原本未完成、保存成功且现在所有子任务已勾选，也会调用 `RequestParentCompletionConfirm`（编辑浮层先关闭）。
  - `SetSubtaskDone` / `UpdateTask` 本身不再静默完成父任务；确认流程全部通过 `SetCompleted` 完成，并受“有未完成子任务不可完成”的 store 规则保护。
- 其他命令/方法：`ShowTodoTab`、`ShowCompletedTab`、`ToggleTask/ToggleSubtask/ToggleStar/DeleteTask/ClearCompleted`、`UndoLast`、`ShowUndoNotice`、`ToggleGroup`（仅 `TaskGroup.Later` 的折叠状态持久化到 `Settings.UpcomingCollapsed`，其余只在本实例 `_collapsedGroups`）、`ToggleSortMode`、`MoveTask`、`ToggleSubtaskExpansion`、`TogglePin`、`OpenEditor/CancelEditor/SaveEditor`、`ResetForClose`（每次面板关闭时清理临时状态）、`ConfirmParentCompletion/CancelParentCompletion`。
- 关闭面板时 `ResetForClose` 负责关闭选择器/搜索/编辑并恢复基本状态；自动收起判断 `CanAutoCollapse`。
- 注意：`PanelViewModel` 是 `partial`，新增功能优先放在独立 partial 文件，避免主文件继续膨胀。

#### TaskEditorVm

- 构造：读取任务字段；建立 `PriorityChoices`、`ReminderChoices`、`ProjectChoices`（含“无项目”+ 已有项目 + 新建入口）、`Subtasks`、`CalendarDays`；`TimeOptions = TimeOptionList.Build(currentTime)`；默认展开状态/日历选中。
- 属性：Title、Notes、IsStarred、HasDue、DueDisplayText、HasTime、TimeText、TimeOptions、NewProjectName、NewSubtaskTitle、IsCalendarOpen、ReminderPreview；`TimeText` 改变会更新到期预览和提醒预览；`HasTime` 勾选且空时默认 `09:00`，无日期强制 false。
- 命令：选择优先级/提醒/项目（`ChoiceVm` 回调）、切换/翻月/选日/日期快捷（今天、明天、下周一、清除）、添加/删除子任务。
- `TryBuildDraft`：校验标题非空，解析时间（`TimeTextParser`），生成 `TaskDraft`，错误写入 `ErrorMessage`；标题为空/时间非法不保存。
- `TimeTextParser`：`H:mm` / `HH:mm`（全角冒号也支持）解析为 `TimeOnly`，范围校验；仍用于兼容手动设置和内部测试。
- 项目新建：`NewProjectName` 非空时在保存草稿中传 `ProjectName` 由 store 创建/复用。

#### 其他 VM

- `SettingsViewModel`：常规/外观/提醒/快捷键/项目管理/数据；`ThemeChoices`、`ProjectRows`（`ProjectRowVm`）；通过回调与 MainController 交互（快捷键注册、自启读写、立即备份、打开数据目录）；`Version => "纸边待办 1.0.17"`；`Dispose` 处理失焦保存/取消订阅。
- `PeekViewModel`：取最紧急 5 条未完成（按分组+智能排序），显示分组标题、标题、到期、优先级；`Refresh`；完成勾选会写 store。父任务有未完成子任务时 store 会拒绝完成，复选框回退并在 3 秒内把底部 `FooterText` 显示为“还有 N 个子任务未完成，请先完成子任务”（`DispatcherTimer` 后恢复）。
- `CapsuleViewModel`：胶囊显示数量/“收起”、逾期是否警示；`IsPanelOpen` 与 `SetPanelOpen`；`Update`。
- `TaskItemVm`：行显示属性（标题、到期文案、项目色点/名称、优先级 key/label/brush、星标、子任务进度/展开、已完成标志等）；`IsCompleted` 是两向绑定源：setter 调用 `Func<TaskItemVm,bool> ToggleCompletedRequested`，返回 `false` 时自动回退复选框状态（例如父任务被 store 拒绝完成）。`UiBrushes` 主题画刷缓存/获取；`TaskGroupVm`（组标题、计数、折叠箭头、强调色）；`ProjectChipVm`（项目筛选标签模型，含 `IsOverflow/IsOverflowExpanded/OverflowGlyph/AccessibleName`）。
- `EditorSubtaskVm`、`SubtaskVm`：编辑/列表中的子任务状态；`ChoiceVm`、`CalendarDayVm`、`RelayCommand` 等辅助类型。

### 2.5 Views（XAML + code-behind）

| 窗口 | 作用与关键点 |
| --- | --- |
| `CapsuleWindow` | 68×28 DIP 无激活贴边小标签（允许透明、无任务栏图标、Topmost 按设置）；点击/右键/拖动/悬停事件；`SetDockSide` 左右镜像圆角/箭头；`SetPanelOpen` 切换“收起”显示；贴边定位由 WindowLayout 完成 |
| `PeekWindow` | 悬停速览卡，非激活不抢焦点；最多 5 条待办、可直接勾选（但父任务有未完成子任务时会被拒绝并回退，底部 3 秒提示）；鼠标进出由 MainController 计时 |
| `PanelWindow` | 主面板（448 DIP 宽）；DataContext 绑定 `PanelViewModel`；包含顶部栏、页签、快速输入栏、右侧选择器、项目筛选条、分组列表、已完成/搜索视图、编辑浮层；`ProjectChip_Click` 处理筛选标签/溢出箭头；`ProjectChipsItems.SizeChanged` 更新筛选条宽度；`Window_PreviewKeyDown` 处理 Esc（时间下拉→编辑→搜索→选择器→面板）等；失焦收起通过 `AutoCloseRequested`；`Attach(vm)` 订阅 VM 焦点事件；拖拽用 `DragFormat="PaperEdge.TaskId"` |
| `QuickAddWindow` | 全局快捷键唤起的独立速记小窗（`Ctrl+Alt+Space`）；无任务栏图标/不抢焦点的显示策略；Enter 提交，Esc 关闭；提交后恢复之前前台窗口 |
| `ReminderWindow` | 到期提醒卡；每条含标题、项目/优先级元信息、到期时间、完成/稍后 10 分钟/稍后 1 小时；顶部“知道了”；位置右下角，不抢焦点；父任务有未完成子任务时“完成”按钮禁用并显示“还有 N 个子任务未完成…”提示 |
| `SettingsWindow` | 620×700 设置窗口；常规/外观/提醒/热键/项目/数据；色板、项目行、快捷键录制、主题选择、立即备份/打开数据目录、版本显示 |

- 共享样式：`Themes/Styles.xaml` 定义输入、按钮、单选/复选、圆角卡片、`TimeComboBoxStyle`（非编辑 ComboBox 自定义模板，含 `PART_Popup`、内部滚动、15 分钟选项样式、占位 `HH:mm`）；`Themes/Light.xaml` / `Dark.xaml` 仅在运行时解析的动态画刷（`DynamicResource`）供主题切换。**新增颜色要同时加到 Light/Dark 两个字典**。
- 窗口多为 `AllowsTransparency` 自定义纸感卡片、`WindowStyle=None`；设置窗口使用系统标题栏。`PanelWindow` 的 XAML 很大（1000+ 行），修改选择器/标签时注意已有 `x:Name`、DataTrigger 和事件。
- 项目筛选标签使用 `TimeComboBoxStyle` 的相近视觉（`ChipBg`/`ChipSelectedBg`），文本宽度估算常量见 `PanelViewModel.ProjectChips.cs`；改 padding/字号/圆点尺寸时要同步更新 `ProjectChipExtraWidth` 或宽度估算。

### 2.6 主题与画刷

- `Light.xaml`/`Dark.xaml` 定义 `PaperBg`、`PaperBorder`、`TextPrimary/TextMuted`、`Accent`、`AccentSoft`、`AccentOn`、`Danger`、`Gold`、`ChipBg`、`ChipFg`、`ChipSelectedBg/Border`、`InputBg/Border`、优先级色（P0–P3）等。
- `UiBrushes.Resource(key)` 从 Application 资源取画刷；`UiBrushes.FromHex` 创建冻结画刷；`ThemeManager.Apply` 在启动前和设置切换时替换资源字典。
- 文本/控件使用 `DynamicResource` 才能在主题切换后即时更新；项目色与优先级色在 VM 中按色值生成画刷。

---

## 3. 数据模型与设置字段

### 3.1 `data.json` 示例（字段以实际序列化为准）

```json
{
  "schemaVersion": 1,
  "tasks": [
    {
      "id": "9f1c2a...",
      "title": "评审回调方案",
      "notes": "",
      "isStarred": false,
      "priority": "p0",
      "dueDate": "2026-12-25",
      "dueTime": "14:30:00",
      "reminderMinutesBefore": 30,
      "nextReminderAt": "2026-12-25T14:00:00+08:00",
      "projectId": "项目id",
      "subtasks": [{ "id": "...", "title": "准备材料", "isDone": false }],
      "isCompleted": false,
      "completedAt": null,
      "sortOrder": 10.0,
      "createdAt": "2026-12-24T10:00:00+08:00",
      "updatedAt": "2026-12-24T10:00:00+08:00"
    }
  ],
  "projects": [{ "id": "项目id", "name": "示例项目", "color": "#7C8C5C", "createdAt": "..." }],
  "settings": {
    "settingsVersion": 2,
    "capsuleSide": "right",
    "capsuleScreen": null,
    "capsuleAnchorRatio": 0.42,
    "alwaysOnTop": true,
    "hideOnFullscreen": false,
    "autoCollapsePanel": true,
    "hoverPreview": true,
    "startWithWindows": false,
    "remindersEnabled": true,
    "reminderSound": true,
    "sortMode": "smart",
    "theme": "system",
    "quickAddHotkey": { "modifiers": 3, "virtualKey": 32 },
    "upcomingCollapsed": true,
    "hasCompletedFirstRun": true
  }
}
```

- 枚举序列化为小写 `camelCase`（如 `p0`、`smart`、`right`）；`DateOnly` 为 `YYYY-MM-DD`，`TimeOnly` 为 `HH:mm:ss`。
- `UpcomingCollapsed` 是历史字段名，v1.0.13 起控制“更晚”分组是否折叠（默认 true）。`SettingsVersion` 只在默认值变更需要一次性迁移时递增，当前为 2。
- 兼容性：新增字段要有默认值；不要改变既有字段语义；更名/升级只改变路径，不改数据格式。

### 3.2 AppSettings 字段说明

| 字段 | 默认 | 说明 |
| --- | --- | --- |
| `CapsuleSide` | Right | 胶囊停靠左/右边缘 |
| `CapsuleScreen` | null | 显示器设备名（`\\.\DISPLAY1`），null 表示主屏 |
| `CapsuleAnchorRatio` | 0.42 | 胶囊垂直中心占工作区高度比例（0..1） |
| `AlwaysOnTop` | true | 面板等置顶 |
| `HideOnFullscreen` | false | 全屏应用时隐藏胶囊 |
| `AutoCollapsePanel` | true | 面板失焦自动收起 |
| `HoverPreview` | true | 悬停胶囊显示速览 |
| `StartWithWindows` | false | 开机自启（注册表 HKCU Run） |
| `RemindersEnabled` | true | 全局到期提醒开关 |
| `ReminderSound` | true | 提醒提示音 |
| `SortMode` | Smart | 智能/手动排序 |
| `Theme` | System | 跟随系统/浅/深 |
| `QuickAddHotkey` | Ctrl+Alt+Space | 全局速记快捷键（Win32 码） |
| `UpcomingCollapsed` | true | “更晚”分组折叠（历史名） |
| `HasCompletedFirstRun` | false | 首次启动后设为 true，用来只自动展开一次面板 |

---

## 4. 关键规则速查（修改前先读）

1. **新建/编辑任务的时间处理**：`TaskRules.ScheduleNewReminder` 只排未来时刻，不会立即提醒；打开应用时 `ReminderCenter.CheckNow` 补发已到点的持久化提醒。
2. **完成状态与子任务**：**父任务有未完成子任务时不能直接完成**（`TodoStore.SetCompleted` 返回 false；面板复选框回退并显示底部提示；速览卡底部提示；提醒卡完成按钮禁用/拒绝且不移除提醒）。**勾选最后一个子任务或在编辑浮层保存全部子任务已完成时，父任务不会自动完成，而是弹出确认框**（`IsCompletionConfirmOpen`，按钮“暂不完成/标记完成”，默认焦点在“暂不完成”，Esc 取消）；确认后才调用 `SetCompleted` 完成父任务并清提醒；取消后父任务保持未完成，子任务保持已勾选，之后点击父任务复选框可直接完成。取消任一子任务→父任务重开；取消已完成父任务→清空子任务并重开；父任务重开时 SortOrder 推到最后。
3. **撤销**：只包含 `Tasks + Projects`；设置和 `NextReminderAt` 不入栈；撤销后视图由 `Changed` 事件重建。
4. **项目筛选**：项目 ID 不存在会被 `SelectProject` 忽略；删除当前筛选项目后 `Refresh` 把 `_selectedProjectId` 置 null；再次点击同一项目会清除筛选。
5. **项目标签宽度预算**：`ProjectChipExtraWidth=40`、`OverflowChipWidth=40`、默认宽度 400 DIP；布局在 `PanelWindow.ProjectChipsItems.SizeChanged` 更新。改动标签 padding/字号/圆点/边距时必须同步该常量，否则两行可能变成三行。
6. **保存触发**：任何 `TodoStore` 任务/项目/设置改动都会触发 `SaveRequested`（400ms 防抖），但设置由设置页直接写盘（`_settingsSaveHandled` 逻辑）；手动备份会先立即 `Save` 再创建快照。
7. **每日备份**：只保留当天最早内容，不随当天后续改动更新；保留 14 天；手动备份保留 14 份。
8. **面板位置**：一次展开期间保持顶部锚点，除非底部将超出工作区；编辑浮层/选择器新增高度可能触发重新对齐，需在控制器回归中检查顶部坐标。
9. **胶囊点击竞态**：自动收起与胶囊点击同刻到达可能导致面板重开；`OnPanelAutoCloseRequested` 与 400ms 防抖、`OnCapsuleClicked` 的鼠标位置检查必须保留。
10. **WinForms/WPF 混合**：托盘是 WinForms，其余是 WPF；`System.Windows.Forms.Application` 未运行消息循环，NotifyIcon 由 WPF Dispatcher 驱动。
11. **单实例按数据目录隔离**：不同 `--data-dir`/环境变量可并行运行；同一数据目录只允许一个实例；测试/冒烟不占用正常实例。
12. **双击全选**是应用级 TextBox 类处理器；新增文本框自动生效，不要在单个 TextBox 重复实现。

---

## 5. 扩展指南

### 5.1 给任务加一个新字段（示例流程）

1. `Models.cs`：`TodoItem` + `TaskDraft` 加字段（给默认值/可空）；需要序列化保持 camelCase 自动生效。
2. `TodoStore.cs`：在 `AddTask`/`UpdateTask` 归一化、校验、赋值、比较；需要提醒/排序影响时更新 `TaskRules`。
3. `TaskEditorVm.cs`：读取字段、暴露属性/命令、`TryBuildDraft` 校验并写入草稿。
4. `PanelWindow.xaml` / 对应 VM：显示与交互；新增画刷需在 Light/Dark 双主题添加。
5. 搜索/分组/快捷输入相关时更新 `TodoSearch`/`TaskRules`/`QuickAddParser`。
6. 更新单元测试（`tests/PaperEdge.Core.Tests`）、UI 冒烟（`UiSmokeRunner.cs`），必要时真实进程 UIA 验证；更新 `docs/MODULE_DESIGN.md`、`USER_GUIDE.md`、`CHANGELOG.md` 与版本号。

### 5.2 加分组/调整分组规则

- 改 `TaskGroup` 枚举（新值追加避免影响旧代码逻辑）、`GroupOrder`、`GroupTitle`、`Classify`、`TaskGroupVm.AccentBrush`（如需颜色）；更新 `TaskRulesTests`（所有分组/顺序/边界断言）。
- 折叠状态：除 `TaskGroup.Later` 外只在当前 `_collapsedGroups` 内存中保存；若要持久化需加 `AppSettings` 字段并写迁移/测试。
- 分组变化会影响 `RenumberManual`、`MoveWithinGroup`、搜索排序、UI 冒烟截图和 `docs/USER_GUIDE.md`。

### 5.3 加提醒预设/快捷时间

- 预设：`TaskRules.ReminderPresets` + `FormatReminder` 文案；选择器用 `QuickAddReminderChoices`/`TaskEditorVm.ReminderChoices` 从预设生成；`TaskStore` 的 `ReminderMinutesBefore` 范围校验（0–43200）无需改。
- 时间粒度：`Infrastructure/TimeOptionList.cs` 修改步长（当前 15 分钟）；`QuickAddTimeOptions` 和 `TaskEditorVm.TimeOptions` 自动使用；需检查 UI 下拉高度/滚动。
- 其他全局快捷键：`HotkeyService` + `SettingsViewModel` 录制逻辑；注意 `MainController` 的 `TrySetHotkey` 冲突处理。

### 5.4 数据存储扩展

- 只加可选字段/列表时，老 `data.json` 直接可读（默认值）；必须保持 `JsonConfig` 的 `camelCase`/字符串枚举策略。
- 若要改 schema：更新 `AppData.CurrentSchemaVersion`、迁移逻辑、`JsonDataStore` 的兼容检查（当前实现会把高于程序支持版本的文件视为不可读）及单元测试。
- 数据目录名修改会影响单实例 key、备份路径与发布脚本；同步更新 `DataPathResolver`、`build.ps1`、`AGENTS.md`、`README.md`。当前 `PaperEdge` 名称和 `EDGETODO_DATA_DIR` 兼容逻辑是 v1.0.17 特意保留的。

---

## 6. 测试与已知覆盖边界

- **单元测试（94）**：`tests/PaperEdge.Core.Tests/`：`TaskRulesTests`（分类、顺序、日期、排序、手动重排、周界）、`QuickAddParserTests`、`TodoSearchTests`、`TodoStoreTests`（校验、撤销、子任务、项目、提醒、store 变更）、`JsonDataStoreTests`（保存、备份、恢复、schema 检查、设置迁移）。使用固定时钟 `2026-12-21 10:00 +08:00`（`TestTime`）。
- **UI 冒烟（86 项，20 张图）**：`UiSmokeRunner.cs`。用真实 VM/窗口离屏渲染；不依赖屏幕，可在锁屏/远程会话运行；包含日期/时间/提醒联动、项目筛选标签两行与展开/收起、再次点击恢复全部、明天/本周/更晚分组、搜索、编辑浮层、子任务及父任务完成保护（列表/速览/提醒、最后子任务/编辑保存后的确认框、取消与确认、重复询问）、排序、预览、提醒元信息、设置、主题切换等；输出到 `docs/shots/smoke/`。
- **控制器冒烟（40 项）**：`ControllerSmokeRunner.cs`。实例化真实 `MainController`（真实窗口、托盘、全局热键、计时器、存储），虚拟光标替代真实鼠标驱动控制器事件；覆盖胶囊点击/拖拽/尺寸/左右停靠翻转、面板顶部固定、悬停显示/交接、自动收起竞态、面板文案“收起”、退出清理/保存、启动参数等。输出 `controller-report.txt`。
- **真实进程 UI Automation 手工验证过**：搜索、复选框/单选框、编辑保存、设置开关与主题切换、单实例唤起、`WM_HOTKEY` 速记、启动补提醒、快捷输入选择器（新建/选择项目、P1、日历、时间下拉选 18:30、提前 30 分钟、提交落盘与复位）。
- **自动化未覆盖/需真实桌面人工确认**：真实鼠标物理悬停/点击/拖拽手感（冒烟会话可能处于锁屏，无法注入真实鼠标按键）；拖拽排序手柄的 OLE 拖放体验。警告：胶囊拖动/贴边由控制器逻辑覆盖，但改动后仍建议在解锁桌面手测。
- 测试输出目录 `--ui-smoke` / `--controller-smoke` 是自包含的：UI 冒烟使用内存 store；控制器冒烟使用输出目录下的 `data\`，不会读写正常数据目录。**不要把真实用户数据目录传给冒烟**。
