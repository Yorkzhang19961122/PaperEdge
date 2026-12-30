# 软件架构设计（Architecture）

> 适用版本：v1.0.19（纸边待办 / PaperEdge）。面向接手维护的 AI agent，说明系统边界、运行时组件、数据流、线程/计时器、部署与关键约束。
> 使用说明见 [`USER_GUIDE.md`](USER_GUIDE.md)，模块细则见 [`MODULE_DESIGN.md`](MODULE_DESIGN.md)，版本历史见 [`CHANGELOG.md`](CHANGELOG.md)。

## 1. 系统定位与架构目标

**纸边待办**是一个 Windows 桌面个人待办工具：

- 技术上：单进程、单用户、无服务器、无数据库、无网络请求；WPF（.NET 10，net10.0-windows）+ WinForms（仅托盘）。
- 形态：常驻系统托盘的“贴边胶囊”+ 悬停速览 + 主面板 + 独立全局速记小窗 + 到期提醒 + 设置窗口。
- 数据：本地单个 `data.json`；原子写 + 上一版 + 每日/手动备份 + 损坏恢复。
- 目标用户：同时做研发与项目管理的个人；界面中文、纸感暖色/深色主题。
- 非目标（v1.0）：账号、云同步、多人协作、导入导出、周报、项目独立胶囊、重复任务/依赖、附件、插件/AI/第三方集成。

架构取舍：**纯原生 WPF + 少量 Win32 P/Invoke**，不引入 WebView、ORM、MVVM 框架或第三方 UI 库；视图模型和规则尽量与 UI 解耦，使核心逻辑可被 xUnit 单测，窗口可被无屏幕冒烟测试。

---

## 2. 组件图

```mermaid
flowchart TB
    User[用户 / Windows 桌面]
    subgraph App[PaperEdge.App — 单进程 WPF + WinForms 托盘]
        AppStart[App.xaml.cs<br/>启动/单实例/异常兜底]
        MC[MainController<br/>运行时总控]
        subgraph Views[窗口 Views]
            Cap[CapsuleWindow]
            Peek[PeekWindow]
            Panel[PanelWindow]
            QA[QuickAddWindow]
            Rem[ReminderWindow]
            Set[SettingsWindow]
        end
        subgraph VMs[ViewModels]
            PVM[PanelViewModel]
            EVM[TaskEditorVm]
            SVM[SettingsViewModel]
            PeekVM[PeekViewModel]
            CapVM[CapsuleViewModel]
            RemC[ReminderCenter]
        end
        subgraph Infra[Infrastructure / Services]
            Layout[WindowLayout]
            Theme[ThemeManager]
            Tray[TrayService]
            Hotkey[HotkeyService]
            AutoStart[AutostartService]
            Fullscreen[FullscreenDetector]
            PathResolver[DataPathResolver]
            Native[NativeMethods]
            TextMeasure[UiTextMeasure / TimeOptionList]
        end
    end
    subgraph Core[PaperEdge.Core — 无 UI 依赖]
        Models[Models]
        Rules[TaskRules]
        Parser[QuickAddParser]
        Search[TodoSearch]
        Store[TodoStore]
        JsonStore[JsonDataStore]
    end
    Disk[(data.json / backups / logs)]

    AppStart --> PathResolver
    AppStart --> MC
    MC --> Views
    MC --> VMs
    MC --> Tray
    MC --> Hotkey
    MC --> Theme
    MC --> AutoStart
    MC --> Fullscreen
    MC --> Layout
    MC --> RemC
    Panel --> PVM
    Panel --> EVM
    Set --> SVM
    Peek --> PeekVM
    Cap --> CapVM
    Rem --> RemC
    PVM --> Store
    EVM --> Store
    SVM --> Store
    PeekVM --> Store
    RemC --> Store
    Store --> Rules
    Store --> Parser
    Store --> Search
    MC --> JsonStore
    JsonStore --> Disk
    Hotkey --> Native
    Cap --> Layout
    Fullscreen --> Native
    PVM --> TextMeasure
    Panel --> TextMeasure
```

依赖规则：

- `PaperEdge.Core` 目标框架 `net10.0`，不引用 WPF/WinForms；可被单元测试和潜在 CLI/服务复用。
- `PaperEdge.App` 目标 `net10.0-windows`，启用 WPF 与 WinForms；引用 Core。
- `PaperEdge.Core.Tests` 只引用 Core（net10.0），无 UI 依赖。
- 修改数据的唯一入口是 `TodoStore`（内存）→ `MainController` 保存管线 → `JsonDataStore`（磁盘）；窗口/VM 不直接读写 JSON 文件（`SettingsViewModel` 通过回调让控制器执行备份/打开目录）。
- 主题：`ThemeManager` 操作 `Application.Current.Resources`，窗口/样式用 `DynamicResource`；`UiBrushes` 供 VM 创建/取用画刷。

---

## 3. 启动、单实例与退出

### 3.1 正常启动顺序

1. `App.OnStartup`：
   - 注册应用级 `TextBox` 双击全选类处理器。
   - 若参数含 `--ui-smoke <dir>` / `--controller-smoke <dir>`：直接运行冒烟、写报告、`Shutdown(exitCode)`，**不进入正常单实例和数据流程**。
   - `DataPathResolver.Resolve(args)` → 得到实际数据目录；失败弹“无法准备数据目录”并退出。
   - 写 `logs\startup.log`（进程、系统、数据目录、回退提示）。
2. 单实例检查：实例 key = 规范化数据目录路径的 SHA-256 前 8 字节（十六进制）；互斥体 `Local\PaperEdge.Instance.{key}` 和事件 `Local\PaperEdge.Show.{key}`。
   - 第二实例：打开已有事件并 `Set()`（通知第一实例显示面板），释放互斥体后退出。
   - 第一实例：创建事件并启动后台线程等待；收到信号后在 WPF Dispatcher 调 `MainController.ShowPanelFromExternal()`。
3. `MainController` 构造：
   - `JsonDataStore.Load()` → `TodoStore(data)` → `NormalizeSettingsBeforeStartup()`（设置默认值迁移）。
   - `ThemeManager.Apply(theme)`（必须先于窗口/VM 构造）。
   - 已有有效 `data.json` 时 `EnsureDailyBackup`；否则等首次真正保存时生成当天快照。
   - 创建 VM：`PanelViewModel`、`PeekViewModel`、`ReminderCenter`。
   - 创建窗口：`CapsuleWindow`、`PanelWindow`、`PeekWindow`、`QuickAddWindow`、`ReminderWindow`；设置窗口延迟到打开时创建。
   - 创建 `TrayService`、设置菜单事件、热键（胶囊窗口句柄）、显示并贴边胶囊；注册计时器和系统事件。
4. `MainController.Start(args)`：
   - 若开启开机自启则调用 `AutostartService.EnsureCurrentExecutable()`；
   - `--seed-demo` 可在空数据写演示；首次运行标记 `HasCompletedFirstRun`；无 `data.json` 时立即 `FlushSaveNow`。
   - 启动 15s 提醒/刷新计时器、1200ms 全屏检测计时器。
   - `DispatcherPriority.ApplicationIdle` 后：提示数据恢复/热键失败；根据参数 `--quick-add` / `--settings` / `--open-panel`，或首次启动决定是否展开面板；最后 `CheckReminders()`。
5. `App.OnExit`：取消监听线程 → `controller.Dispose()`（保存、关闭窗口、释放托盘/热键/计时器）→ 释放事件/互斥体。

### 3.2 异常与日志

- `DispatcherUnhandledException`：写 `logs\error.log`，弹窗，标记 `e.Handled=true`，程序继续运行（每个进程只弹一次未处理错误，避免连环弹窗）。
- 启动/保存失败：写错误日志，托盘气泡或 MessageBox；启动失败退出码 1。
- 日志：`logs\startup.log`、`logs\error.log`（MainController 还有 `logs\app.log` 记录全屏/定位信息）；启动日志超过 256 KB 删除重建；`app.log` 超过阈值重写。日志不包含任务内容（除异常堆栈可能包含相关值）。

---

## 4. 运行时线程与计时器模型

- **WPF UI 线程**：所有 VM、窗口、store 事件、保存、提醒检查、托盘菜单回调、布局对齐都在 Dispatcher 线程执行（`MainController.Dispatch` 保证跨线程调用回到 Dispatcher）。
- **后台线程**：仅 `App.StartShowListener` 的 `PaperEdge.InstanceListener` 线程阻塞等待单实例事件；收到后 `Dispatcher.BeginInvoke` 显示面板。
- **WinForms 托盘**：`NotifyIcon` 在 WPF Dispatcher 上创建/触发；不运行 `System.Windows.Forms.Application.Run` 消息循环。
- 计时器（都在 Dispatcher 上）：

| 计时器 | 间隔 | 作用 |
| --- | --- | --- |
| `_saveTimer` | 400ms（Background 优先级） | 合并任务/项目/设置变更后的写盘；`SaveRequested` 重置；退出前强制 flush |
| `_tickTimer` | 15s | `ReminderCenter.CheckNow()` + `RefreshTimeSensitiveViews()`（日期变化/时间签名变化时刷新分组、胶囊、面板、速览） |
| `_fullscreenTimer` | 1200ms | 全屏检测；控制胶囊隐藏/恢复；面板/速记/提醒窗口可见时不做误判 |
| `_peekShowTimer` | 250ms | 胶囊悬停延迟显示预览 |
| `_peekHideTimer` | 220ms | 移开后延迟隐藏预览（考虑鼠标跨间隙移动到卡片） |

- 没有 `async/await` 后台任务、线程池、网络 I/O 或数据库连接；所有磁盘读写是同步小文件 I/O（个人规模）。
- 提醒检查也由 `Start` 的初始化和系统 `PowerModeChanged`（恢复）触发，以覆盖睡眠/启动补提醒。

---

## 5. 组件职责与数据流

### 5.1 View → ViewModel → Store → Persistence

典型“修改”流程（以勾选完成为例）：

```text
PanelWindow 行 CheckBox 绑定/点击
  -> PanelViewModel.ToggleTask(taskId)
     -> TodoStore.SetCompleted(id, completed)   [入撤销栈、更新字段、触发事件]
        -> Changed 事件        -> MainController.RefreshTimeSensitiveViews / PanelViewModel.Refresh（经订阅）
        -> SaveRequested 事件  -> MainController.OnStoreSaveRequested -> _saveTimer.Start()
           -> 400ms 后 FlushSaveNow() -> JsonDataStore.Save(...)
              -> 原子写 data.json + 滚动 data.bak.json + 尝试每日备份
```

`PanelViewModel.Refresh()` 是 UI 状态的“重算”：重新读 store、计算分组/计数/筛选/搜索/空态、重建 `Groups/CompletedTasks/SearchResults/ProjectChips` 等集合，并触发属性通知。由于 Refresh 频率高（每次变更 + 时间推进），方法必须保持幂等、不要在其中做磁盘 I/O 或长时间工作；UI 侧只做绑定和事件转发。

### 5.2 全局速记（快速记录）流程

```text
用户按 Ctrl+Alt+Space（或点托盘“快速记录”）
  -> HotkeyService.Pressed / TrayService.QuickAddRequested -> MainController.ShowQuickAdd()
     - 如果面板已打开且没有编辑浮层：激活面板并聚焦面板内快速输入框
     - 否则：记录当前前台窗口 _previousForeground；隐藏 peek；重置速记窗；显示并定位 QuickAddWindow；
       激活并聚焦输入框
  -> 用户 Enter：QuickAddWindow.SubmitHandler -> MainController.QuickAddSubmit(text)
       -> PanelViewModel.AddQuickTask(text)（走与面板相同的解析/选择器/校验/store 流程）
  -> 关闭速记窗后：恢复 _previousForeground（Win32 SetForegroundWindow）
```

- 独立速记窗使用面板相同的 `PanelViewModel.AddQuickTask` 逻辑，因此行内语法、项目创建、提醒规则一致；它没有右侧选择器（独立输入模式）。
- 速记窗位置由 `WindowLayout` 按当前光标所在显示器/工作区定位（避免超出屏幕）。

### 5.3 面板与胶囊生命周期（含竞态）

- `ShowPanel()`：计算面板初始顶部位置 `_panelTopPx`（除非已固定 top），设置宽度 448 DIP，限制最大高度不超过工作区；显示/激活/聚焦；记录 `_panelShownTick`；胶囊 VM `SetPanelOpen(true)` 显示“收起”。
- `ClosePanel()`：隐藏面板、重置 `ResetForClose`、胶囊 `SetPanelOpen(false)`、记录 `_panelAutoClosedAtTick`。
- `OnPanelAutoCloseRequested()`：由 `PanelWindow.AutoCloseRequested`（失焦/点击外部）触发：
  - 若 `_panelWindow` 仍激活/正在淡入，忽略；
  - 若**光标位于胶囊上**，忽略（让胶囊点击统一处理开关，避免点击“收起”先触发自动收起、随后点击又打开）；
  - 若 `_panelVm.CanAutoCollapse` 为 false（编辑浮层打开/固定/设置关闭）则忽略；
  - 否则关闭。
- `OnCapsuleClicked()`：受 400ms 兜底防抖保护（若刚自动收起不到 400ms，不重开）；面板开着则关闭，否则显示。
- 这些逻辑是回归高发区，改动后必须跑控制器冒烟；相关断言在 `ControllerSmokeRunner`。

### 5.4 悬停速览

- 胶囊 `PointerEntered` → `_peekShowTimer.Start()`（250ms）；若期间离开/面板打开等则不显示；到点 `ShowPeek()`：填充 `PeekViewModel.Refresh()`（最多 5 条）、定位、显示非激活预览卡。
- 离开胶囊 → `_peekHideTimer`（220ms）；到点前若光标进入速览卡则取消隐藏（允许从胶囊移到卡片上勾选）；卡片离开后重新计时。
- 点击速览卡 → 打开面板并隐藏预览；`OpenRequested` 事件由控制器处理。
- 预览卡和胶囊都是非激活/不抢焦点窗口，不能遮挡当前工作应用的输入。

### 5.5 提醒流程

```text
_tickTimer(15s) / Start / PowerModeChanged
  -> ReminderCenter.CheckNow()
     查找 !IsCompleted 且 NextReminderAt <= now 且不在 Items 中的任务
     -> 清除每个任务的 NextReminderAt，写入队列 Item（项目/优先级/到期文案/画刷）
     -> 触发 AlertRequested
  -> MainController.OnReminderAlert：显示 ReminderWindow + 可选系统提示音
 用户操作：
   完成    -> TodoStore.SetCompleted(taskId, true) -> 队列移除、隐藏空队列窗口
   稍后 X  -> TodoStore.SetNextReminder(taskId, now + X)（不入撤销）-> 队列移除
   知道了   -> 清空队列并隐藏窗口
   Store 变化 -> ReminderCenter 重新生成/刷新可见项；任务已完成/已删除时移除
```

- `ReminderCenter.CheckNow` 在 `RemindersEnabled=false` 时直接返回（但已有队列是否保留由设置关闭路径处理；检查代码/设置 VM 的联动）。
- 提醒窗口位置：`WindowLayout.AlignReminder` 按主显示器工作区右下角，外框 margin 4px（含阴影后可见卡片距边缘约 14px）。
- 有 `NextReminderAt` 只对未来的保存；`ComputeReminderMoment` 用任务创建/编辑时的 `now.Offset` 作为本地时区（不含跨时区旅行处理，属已知限制）。

### 5.6 日期/时间敏感刷新

`MainController.RefreshTimeSensitiveViews()`：当日期变化或“时间签名”变化（由 `ComputeTimelineSignature(now)` 生成：当天日期、小时、分钟？）时刷新 Panel/Peek/Capsule 等，确保跨天时分组（今天→逾期等）自动变化而不需要用户操作；`_lastTimelineSignature` 用于去抖。

### 5.7 窗口定位与 DPI

- `WindowLayout` 是纯计算模块（DI 可测）：输入显示器工作区（物理像素）、窗口期望尺寸（DIP）、胶囊位置/停靠侧、锚定比例等，计算 WPF 窗口的 Left/Top/Width/MaxHeight。
- 采用 PerMonitorV2（`app.manifest`），窗口在 `DpiChanged`/`DisplaySettingsChanged` 时重新计算；`MainController` 对尺寸变化做 Dispatcher 延迟对齐（Layout 完成后读实际尺寸），避免用到旧 Win32 rect。
- `CapsuleMargin=0`：胶囊外沿紧贴屏幕边缘；`Panel` 需要阴影留白；`AlignReminder` 外框 margin 4px；面板位置由顶部锚点控制（仅在底部超出工作区时上移）。
- 胶囊允许透明、无边框、无任务栏图标、Topmost；使用 WinForms `Screen` 获取显示器工作区；混合 DPI 环境下物理像素和 WPF DIP 的换算需谨慎（改动 `WindowLayout` 后跑控制器冒烟并手动验证）。

### 5.8 全屏避让

- `_fullscreenTimer` 每 1200ms 调用 `ApplyFullscreenState`：`FullscreenDetector` 检查前台窗口是否无标题栏且覆盖整块显示器。
- 若为全屏且设置开启：隐藏胶囊；退出全屏恢复。若当前前台窗口是应用自己的窗口（面板/速记/提醒），保持现状；面板打开/用户交互期间不隐藏；面板关闭后的下一 tick 才可能隐藏。
- 该检测可能对无边框最大化宿主/VDI 误判，所以自 v1.0.1 默认关闭，并记录 `logs\app.log`。

---

## 6. 数据持久化架构

- 所有数据在内存 `AppData`，由 `TodoStore` 包装并维护变更/撤销；`JsonDataStore` 只负责文件。**完成状态不变量**：有未完成子任务的父任务不得直接完成；该规则在 `TodoStore.SetCompleted` 强制（返回 false、无变更、无撤销记录），各 UI 入口（面板列表、速览卡、提醒卡）只负责回退/提示/禁用。**v1.0.19 起，`SetSubtaskDone`/`UpdateTask` 不再静默完成父任务**：勾选最后一个子任务（或在编辑浮层保存全部子任务已完成）后，`PanelViewModel` 设置 `IsCompletionConfirmOpen` 打开面板内确认浮层；只有点击“标记完成”才调用 `SetCompleted`。确认框打开期间 `CanAutoCollapse=false`、`Esc` 优先取消；取消后父任务保持未完成且所有子任务已勾选，可直接点击父任务复选框完成。
- `data.json` 是唯一事实来源；`data.bak.json`/`backups` 仅恢复用，不参与运行时读取（除启动恢复）。
- 写入顺序（原子性）：临时文件 → Flush(true) → `File.Replace(temp, data.json, data.bak.json)`；不支持 Replace 的文件系统降级为 Copy + Move。读取损坏时的恢复链见 `MODULE_DESIGN.md`。
- `schemaVersion` 保护：若磁盘的 `schemaVersion` 高于 `AppData.CurrentSchemaVersion`，`TryRead` 判定不可读（防止旧程序覆盖新版本数据）；当前版本为 1。`settingsVersion` 用于一次性默认值迁移（当前 2，v1.0.0→v1.0.1 全屏设置默认改关）。
- 每日备份由 `Save` 和启动 `EnsureDailyBackup` 触发生成；`BackupRetention=14`；手动备份独立命名/计数。备份与日志同目录保存；`logs` 不备份。
- 数据目录选择与回退（`DataPathResolver`）见用户指南 §7.1；便携版没有 `portable.flag` 时会先尝试 LocalAppData（本机不可写）再回退 exe 目录 `data`；exe 同目录 `data` 就是当前用户真实数据。任何升级/发布不能删除它。
- 单实例 key 基于数据目录，意味着同一目录只允许一个实例；不同数据目录可以并行（用于测试/多配置）。
- 旧名称兼容（v1.0.17）：默认目录 `PaperEdge`；环境变量兼容 `EDGETODO_DATA_DIR`；旧 `EdgeTodo-portable\data` 由发布脚本迁移（见 §8）；数据文件格式不变。

---

## 7. 关键设计决策（Why）

| 决策 | 原因/约束 |
| --- | --- |
| WPF + 原生自绘 + 少量 WinForms | 轻量、无 WebView/Web 运行时；自定义纸感 UI；托盘用 WinForms 最省事；不引入第三方组件以降低维护/授权风险 |
| 文件夹发布（自包含 / 框架依赖），不再单文件 exe | 单文件自包含首次启动要解压原生依赖到 `%TEMP%\.net\...`，受管/云桌面环境可能失败且无提示（v1.0.1 教训）；文件夹方式启动无解压、无 SmartScreen 反复临时目录问题（仍需一次 SmartScreen 确认） |
| 本地 JSON 而非数据库 | 个人规模数据、人工可读可备份、便于手工恢复；避免数据库依赖和迁移复杂度；用原子写+备份降低损坏风险 |
| 领域规则放 Core 纯函数 | 分组/排序/解析/提醒计算可单测且可复用；App 仅负责展示与编排 |
| 撤销用 JSON 快照（25 步） | 个人待办规模小，快照实现简单可靠；只存任务/项目、不含设置；避免复杂命令逆操作 |
| 日期分组优先规则固定 | 用户明确要求按“逾期→今天→重点→未排期→明天→本周→更晚”显示；标星未来任务仍归重点（保留既有星标语义） |
| 项目筛选标签宽度预算式布局 | 避免自定义 Measure 控件/重布局循环；用 FormattedText 估算 + 余量保证两行；宽度变化时重算。代价：极端字体/DPI 差异可能提前收起一个项目，但不会溢出到三行 |
| 子任务完成确认 | 最后一个子任务完成不再静默完成父任务；`TodoStore` 保持纯规则（`SetSubtaskDone`/`UpdateTask` 不自动完成父任务），UI 用面板内确认浮层；默认焦点在“暂不完成”，`Esc` 取消，打开期间禁用失焦自动收起；确认后才 `SetCompleted` |
| 单实例用命名互斥体 + 事件 | 无需网络/套接字；按数据目录隔离；二次启动通过事件让第一实例显示面板 |
| 前台窗口/全屏通过 Win32 检测 | WPF 无直接全屏应用检测；`FullscreenDetector` 判断无标题栏且覆盖显示器；默认关闭避免误伤 |
| 一次性迁移 settingsVersion | 避免改变默认值影响老用户习惯；只做一次并记录版本 |

---

## 8. 构建、测试与发布架构

### 8.1 环境

- Windows 10/11 x64；PowerShell 5.1+（本机为 Windows PowerShell 5.1.19041.6456；无全局 PowerShell 7 / git，需要时用 `.tools\` 本地 SDK 与本地 MinGit）。
- .NET 10 SDK 项目本地安装于 `.tools\dotnet\`（gitignored）；脚本设置 `DOTNET_ROOT`、`DOTNET_CLI_HOME`、`USERPROFILE`、`APPDATA`、`LOCALAPPDATA`、`TEMP`、NuGet 缓存路径都在 `.tools\` 内，避免污染宿主/受管环境。
- 构建脚本：`scripts/build.ps1`（Restore/Build/Test/Publish/All）、`scripts/dn.ps1`（用本地 dotnet 的直通助手）。
- 首次还原需网络访问 NuGet；发布 `win-x64` 自包含运行时包也需网络（或已缓存）。

### 8.2 测试体系

| 层 | 命令/入口 | 位置与输出 | 特征 |
| --- | --- | --- | --- |
| 单元测试 | `scripts/build.ps1 -Task Test` 或 `dn.ps1 test tests\PaperEdge.Core.Tests\...` | `tests/PaperEdge.Core.Tests` | 94 个 xUnit；固定时钟；不依赖 UI/磁盘真实用户数据 |
| UI 冒烟 | `PaperEdge.exe --ui-smoke < dir>`（常放在 `.verify/` 或 `docs/shots/smoke`） | `UiSmokeRunner.cs`；20 PNG + `smoke-report.txt` | 真实 VM + 真实窗口；离屏 `RenderTargetBitmap`；不依赖屏幕/单实例；当前 86 项断言 |
| 控制器冒烟 | `PaperEdge.exe --controller-smoke <dir>` | `ControllerSmokeRunner.cs`；`controller-report.txt` | 真实 `MainController` + 窗口/托盘/热键/计时器 + 虚拟光标；输出目录下自建 `data\`，不碰真实数据；40 断言 |
| 真实进程 UIA | 手工/脚本 | — | 验证下拉选择、键盘、单实例唤起等；真实鼠标物理悬停/拖拽仍需解锁桌面人工确认 |

- `--ui-smoke` / `--controller-smoke` 在 `App.OnStartup` 最前面处理，绕过单实例/数据目录解析；因此可以与其他实例并行运行。
- 测试时钟：UI 冒烟固定 `2026-12-21 10:00 +08:00`（周一），保证日期相关断言与截图稳定；Core 单测固定 `2026-12-21` 附近。新日期规则测试需维护周日跨周等边界。
- 更新截图后把输出复制到 `docs/shots/smoke`，README/PRD 中的截图计数和实际输出需一致；PNG 由 `RenderTargetBitmap` 生成（不含系统标题栏/真实桌面）。

### 8.3 发布流程与数据安全（关键！）

`scripts/build.ps1 -Task Publish`：

1. 检查是否有 `PaperEdge.exe`（及历史 `EdgeTodo.exe`）正在运行，且路径在目标发布目录/旧便携目录下；若在运行直接报错退出（不删不改任何东西）。**发布前必须先从托盘退出应用。**
2. 对 `dist\PaperEdge-portable`、`dist\PaperEdge-win-x64-framework-dependent` 中的 `data\` 与 `portable.flag` 快照到 `.user-data-backups\<目录名>-<时间戳>\`。
3. 首次更名迁移：若新便携目录没有 `data\` 而旧 `dist\EdgeTodo-portable\data` 存在，则额外快照到 `.user-data-backups\EdgeTodo-portable-migrated-<时间戳>\` 并计划恢复到新便携目录（旧目录保留）。
4. 删除并重建新发布目录；清理旧版本 zip（`PaperEdge-v*.zip` 与历史 `EdgeTodo-v*.zip`；zip 永不包含用户数据）。
5. 两次 `dotnet publish`：自包含 `win-x64`（普通文件夹，`PublishSingleFile=false`）到 `dist\PaperEdge-portable`；框架依赖到 `dist\PaperEdge-win-x64-framework-dependent`；然后用 `Compress-Archive` 生成 `dist\PaperEdge-v{version}-win-x64-portable.zip`。
6. 把快照中的 `data`/`portable.flag` 恢复到对应最新发布目录，输出备份根目录路径。
7. 输出三个产物路径。

数据安全规则（接手者必读）：

- **绝不能删除/覆盖 `dist\**\data` 用户数据**（尤其本机 `dist\PaperEdge-portable\data`，这是真实数据；历史上 v1.0.1 前后曾发生发布清理误删用户任务且不可恢复）。
- 不要运行 `--seed-demo` / 冒烟写入真实数据目录；测试用 `.verify/` 等独立目录或 `--data-dir`。
- 发布前确认应用已完全退出；不要通过杀掉进程绕过脚本检查（`build.ps1` 也会检查）。
- `.user-data-backups` 不是自动定时备份（那是发布脚本的安全快照）；应用自身备份说明见用户指南 §7。
- zip 中不得包含 `data/`；`dist/` 整个目录被 `.gitignore` 排除，不进入 Git。

### 8.4 版本发布检查清单

1. 更新版本号（三处必须一致）：`src/PaperEdge.App/PaperEdge.App.csproj` 的 `<Version>`、`src/PaperEdge.App/ViewModels/SettingsViewModel.cs` 的 `Version`、`scripts/build.ps1` 的 `$version`。
2. 在 `docs/CHANGELOG.md` 顶部加新版本条目；更新 `README.md`、`docs/USER_GUIDE.md`/`MODULE_DESIGN.md`/`ARCHITECTURE.md` 中受影响的说明与计数；按需更新 `docs/PRD.md`。
3. 运行 `scripts/build.ps1 -Task Build/Test`；从构建输出或发布产物运行 `--ui-smoke` 与 `--controller-smoke`，确认退出码 0、断言数、截图数。
4. 关闭正在运行的 `PaperEdge.exe`（并确保旧 `EdgeTodo.exe` 未运行），执行 `-Task Publish`；确认数据快照/恢复日志和任务/项目数量。
5. 把新的 `docs/shots` 与精选 `docs/images`、`hero.png` 更新；检查文档链接与版本号无旧版本残留。
6. 确认没有把真实用户数据/凭据/本机路径/日志提交进 Git（`git status`、`git diff --cached`、必要时搜索敏感标题）。
7. 提交；若需要，在用户提供远程地址/凭据后推送（本仓库当前不含远程）。

---

## 9. 目录结构与文件索引

```text
PaperEdge.slnx
src/PaperEdge.Core/
  Models.cs, TaskRules.cs, QuickAddParser.cs, TodoSearch.cs, TodoStore.cs, JsonDataStore.cs
src/PaperEdge.App/
  App.xaml(.cs), MainController.cs, UiSmokeRunner.cs, ControllerSmokeRunner.cs, app.manifest
  Services/…
  Infrastructure/…
  ViewModels/…
  Views/…
  Themes/…
  Assets/PaperEdge.ico
tests/PaperEdge.Core.Tests/
  TaskRulesTests.cs, QuickAddParserTests.cs, TodoSearchTests.cs, TodoStoreTests.cs,
  JsonDataStoreTests.cs, TestHelpers.cs
scripts/build.ps1, scripts/dn.ps1
assets/PaperEdge-256.png
docs/
  AGENTS.md? -> 根目录 AGENTS.md
  USER_GUIDE.md, MODULE_DESIGN.md, ARCHITECTURE.md, CHANGELOG.md, PRD.md
  images/ (README 与交付截图), shots/smoke/ (UI 冒烟输出), shots/controller-smoke-report.txt
README.md
AGENTS.md
```

`.gitignore` 排除：`bin/`、`obj/`、`.tools/`（本地 .NET SDK、NuGet 缓存、MinGit）、`.ui-test-data/`、`.verify/`、`.user-data-backups/`、`dist/`、`*.user`、`.vs/`、`*.binlog`、`TestResults/`。

---

## 10. 已知限制、风险与后续候选

- **无版本间自动数据迁移**（除 v1.0.0→v1.0.1 设置迁移和 v1.0.17 的便携目录迁移）：改数据目录/名称时需显式迁移；新增字段必须可选带默认值。
- **无自动更新/安装包/代码签名**：发布为绿色文件夹 + zip；SmartScreen 需手动确认。
- **提醒仅在进程运行时触发**；退出后的到点提醒在下次启动补发。
- **时间下拉为 15 分钟步长**：界面只能选刻钟，行内语法仍可任意分钟；历史非整刻时间编辑时保留。
- **项目标签宽度为估算**：极端字体/DPI 下可能提前收起一个项目；如出现三行，调大 `ProjectChipExtraWidth` 或改为真实测量。当前 86 项 UI 断言中不含真实渲染三行检测，但截图与 `ActualHeight <= 70` 冒烟检查覆盖了合成场景。
- **手动拖拽排序/胶囊物理拖拽**依赖 OLE/鼠标/真实桌面，自动化只覆盖控制器逻辑与模拟事件；修改后必须真实桌面手测。
- **全屏检测**基于 Win32 前台窗口启发式，可能误判无边框全屏宿主；默认关闭。
- **时区**：`ComputeReminderMoment` 使用编辑时 `now.Offset` 的固定偏移构造本地时间，跨时区旅行/夏令时切换不重新解释；当前用户在中国标准时区，影响有限。
- **数据安全**：明文 JSON，无加密；依赖 Windows 用户目录权限。手动备份/发布备份不能替代异地备份。
- **单用户单机**；无并发写保护（单实例按数据目录），不要两个进程共享同一 data 目录。
- 后续候选（未排期，v1.0 之外）：项目独立胶囊（v1.1 候选）、周报辅助、导入导出、云同步、重复任务/依赖、看板/日历视图、插件/AI；加入前需先更新 PRD/架构文档。

---

## 11. 常见任务定位（给接手者）

| 想改什么 | 去哪里 |
| --- | --- |
| 分组/逾期判定/“明天/本周/更晚”边界 | `Core/TaskRules.cs`（`Classify`、`GroupOrder`、`GroupTitle`） |
| 智能/手动排序 | `TaskRules.CompareSmart/CompareManual`、`MoveWithinGroup`、`RenumberManual` |
| 日期/时间/项目/优先级行内语法 | `Core/QuickAddParser.cs` + `QuickAddParserTests.cs` |
| 快捷输入栏选择器/状态 | `PanelViewModel.QuickAdd.cs`、`PanelWindow.xaml` 的快速输入区 |
| 任务编辑浮层 | `TaskEditorVm.cs`、`PanelWindow.xaml` 编辑浮层 |
| 提醒预设/触发/稍后 | `TaskRules` 提醒相关、`ReminderCenter.cs`、`ReminderWindow.xaml`、`PanelViewModel` 提醒预览 |
| 项目筛选标签（两行/箭头/重复点击） | `PanelViewModel.ProjectChips.cs`、`TaskItemVm.cs` 的 `ProjectChipVm`、`PanelWindow.xaml` 项目筛选区、`PanelWindow.xaml.cs` |
| 胶囊尺寸/文案“收起”/圆角翻转 | `CapsuleWindow.xaml(.cs)`、`CapsuleViewModel`、`WindowLayout`、`MainController` 胶囊逻辑 |
| 面板顶部固定/定位 | `MainController.ShowPanel/AlignPanel/QueuePanelAlign`、`WindowLayout` |
| 悬停预览 | `MainController` peek 计时器/方法、`PeekWindow.xaml(.cs)`、`PeekViewModel` |
| 主题/颜色/样式 | `Themes/Light.xaml`、`Dark.xaml`、`Styles.xaml`（时间下拉 `TimeComboBoxStyle` 在此） |
| 数据路径/回退/环境变量 | `Services/DataPathResolver.cs`、`build.ps1`、`USER_GUIDE.md` §7 |
| 备份/恢复 | `Core/JsonDataStore.cs` + `JsonDataStoreTests` |
| 保存管线 | `MainController.OnStoreSaveRequested/OnSaveTimerTick/FlushSaveNow` |
| 设置项/设置页 | `Models.cs` 的 `AppSettings`、`SettingsViewModel.cs`、`SettingsWindow.xaml(.cs)`、`MainController.ApplySettings` |
| 托盘/快捷键/自启 | `Services/TrayService.cs`、`HotkeyService.cs`、`AutostartService.cs`、`MainController` 对应方法 |
| 测试断言/截图 | `UiSmokeRunner.cs`、`ControllerSmokeRunner.cs`、`tests/PaperEdge.Core.Tests` |
| 发布/版本号/数据保护 | `scripts/build.ps1`、`ARCHITECTURE.md` §8、`AGENTS.md` |
