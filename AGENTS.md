# AGENTS.md — 纸边待办 / PaperEdge 接手说明

> 写给接手本仓库的 AI agent（也适合新加入的人类维护者）。**先读这一页，再按链接读细文档**。
> 最后更新：2026-12-30（v1.0.19）。产品名称已从 EdgeTodo 更名为 **纸边待办 / PaperEdge**。

## 1. 60 秒速览

- **产品**：Windows 桌面的轻量个人待办工具。贴边胶囊（约 68×28 DIP）常驻屏幕边缘，悬停出速览，点击展开 448 DIP 宽主面板；支持项目/优先级/截止时间/提醒、子任务、搜索、撤销、纸感浅/深主题；纯本地 JSON，无网络/账号/同步。
- **技术栈**：C# / .NET 10（net10.0-windows）/ WPF + 少量 WinForms 托盘 + Win32 P/Invoke；无第三方 UI 包；xUnit 单测。目标用户为个人（研发/项目管理），单进程单用户。
- **当前版本**：v1.0.19（子任务完成保护 + 最后一个子任务确认框；v1.0.17 是改名为纸边待办 / PaperEdge 的版本）。源码项目：`PaperEdge.Core`、`PaperEdge.App`、`PaperEdge.Core.Tests`；可执行文件 `PaperEdge.exe`。
- **当前状态**：功能已实现并验证；`dist/PaperEdge-portable/` 是可用产物，真实用户数据位于 `dist/PaperEdge-portable/data/`（旧目录 `dist/EdgeTodo-portable` 可能仍保留，不要删除或写入其数据）。Git 远程 `origin` = `https://github.com/Yorkzhang19961122/PaperEdge`，`main` 已跟踪并推送（本机凭据保存在 Git Credential Manager，账号 `Yorkzhang19961122`）。
- **测试基线**：单测 **94 passed**；UI 冒烟 **86 项 / 20 张截图**；控制器冒烟 **40 项**。任何改动至少让三者保持通过并更新对应计数。
- **用户语言**：中文。回复应简洁、具体、承认不确定；不要只给泛泛建议；涉及数据时先保证不丢数据。

## 2. 先读哪些文档

| 文档 | 内容 |
| --- | --- |
| [`README.md`](README.md) | 产品总览、快速开始、截图、文档入口 |
| [`docs/USER_GUIDE.md`](docs/USER_GUIDE.md) | 完整使用说明、快捷键、分组规则、数据/备份/恢复、已知限制 |
| [`docs/MODULE_DESIGN.md`](docs/MODULE_DESIGN.md) | 各模块职责、数据模型、状态与规则、扩展步骤、关键不变量 |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | 架构图、启动/退出、线程/计时器、数据流、发布流程、设计取舍、问题定位表 |
| [`docs/CHANGELOG.md`](docs/CHANGELOG.md) | v1.0.0 → v1.0.19 每个版本做了什么、为何改 |
| [`docs/PRD.md`](docs/PRD.md) | 最初确认的产品需求与交互细节（有历史痕迹，当前状态以本页/CHANGELOG 为准） |

## 3. 仓库地图

```text
PaperEdge.slnx                 # 解决方案（src + tests）
src/PaperEdge.Core/            # 领域层（net10.0，无 UI 依赖）
  Models.cs                    # 模型/枚举/AppData/AppSettings/TaskDraft/JsonConfig
  TaskRules.cs                 # 分组、排序、日期文案、计数、手动重排、提醒时刻
  QuickAddParser.cs            # #项目 !p1 @明天18:00 行内语法
  TodoSearch.cs                # 多关键词全文搜索（标题/备注/项目/子任务）
  TodoStore.cs                 # 内存唯一数据源 + 校验 + 撤销(25步快照) + 事件
  JsonDataStore.cs             # 原子保存/上一版/每日+手动备份/损坏恢复
src/PaperEdge.App/             # WPF 应用（net10.0-windows）
  App.xaml.cs                  # 启动、数据目录、单实例、双击全选、异常兜底
  MainController.cs            # 运行时总控：窗口/托盘/热键/提醒/保存/定位/全屏/退出
  Services/                    # DataPathResolver、ThemeManager、TrayService、HotkeyService、
                               # AutostartService、ReminderCenter、DemoDataSeeder、FullscreenDetector…
  Infrastructure/              # WindowLayout、NativeMethods、TimeOptionList、UiTextMeasure、
                               # Converters、ObservableObject、RelayCommand
  ViewModels/                  # PanelViewModel(+.QuickAdd/.ProjectChips)、TaskEditorVm、
                               # SettingsViewModel、PeekViewModel、CapsuleViewModel、TaskItemVm…
  Views/                       # Capsule/Peek/Panel/QuickAdd/Reminder/Settings 窗口 + XAML
  Themes/                      # Light.xaml、Dark.xaml、Styles.xaml
  Assets/PaperEdge.ico
  UiSmokeRunner.cs             # --ui-smoke：真实 VM/窗口离屏渲染 + 86 断言 + 20 PNG
  ControllerSmokeRunner.cs     # --controller-smoke：真实控制器 + 虚拟光标 + 40 断言
tests/PaperEdge.Core.Tests/    # xUnit 94 个用例（固定时钟 2026-12-21 10:00 +08:00）
scripts/build.ps1              # Restore / Build / Test / Publish / All（会做数据安全备份）
scripts/dn.ps1                 # 本地 dotnet 直通脚本
assets/PaperEdge-256.png       # README/演示用图标大图
docs/                          # 见上一节 + images/、shots/
dist/                          # 构建发布产物（gitignored，不提交）
.user-data-backups/            # 发布/迁移前的数据快照（gitignored，不要删）
.tools/                        # 本地 .NET SDK、NuGet 缓存、MinGit（gitignored）
```

## 4. 环境与命令（本机实测）

- 机器：Windows 10（10.0.19045）；**Windows PowerShell 5.1.19041.6456**（没有全局 PowerShell 7，也没有全局 `git`）。
- .NET 10 SDK 在 `.tools\dotnet\`（项目本地安装，gitignored）；NuGet 缓存等也约束在 `.tools\`。不要依赖系统 PATH 的 dotnet。
- 本地 Git（MinGit 2.56.1，gitignored）在 `.tools\git\cmd\git.exe`，命令示例：
  ```powershell
  .\.tools\git\cmd\git.exe status
  .\.tools\git\cmd\git.exe -C . log --oneline -5
  .\.tools\git\cmd\git.exe remote -v
  .\.tools\git\cmd\git.exe push            # 推送到 origin/main（需要可用凭据）
  ```
  本机 `%TEMP%` 对 Git Credential Manager 不可写；执行 push 或重新登录前请设置可写 TEMP 并把 Git 加入 PATH：
  ```powershell
  $env:TEMP = Join-Path $PWD '.tools\tmp'; $env:TMP = $env:TEMP
  $env:PATH = (Join-Path $PWD '.tools\git\cmd') + ';' + (Join-Path $PWD '.tools\git\usr\bin') + ';' + $env:PATH
  .\.tools\git\cmd\git.exe push
  # 凭据失效时重新授权（设备码流程）：
  .\.tools\git\ucrt64\bin\git-credential-manager.exe github login --device --no-ui --username Yorkzhang19961122
  ```
  GCM 已保存账号 `Yorkzhang19961122` 的 GitHub 凭据；不要再把 token 写进仓库、脚本或远程 URL。
- 构建/测试（PowerShell 5.1）：
  ```powershell
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Restore
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Build
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Test
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Publish
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task All
  # 或直接使用本地 dotnet：
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\dn.ps1 build src\PaperEdge.App\PaperEdge.App.csproj -c Release --no-restore
  ```
  - `Build/Test` 带 `--no-restore`；改 csproj/首次需 `Restore`。发布需要网络还原 win-x64 运行时包。
  - 脚本把 `DOTNET_ROOT/CLI_HOME/USERPROFILE/APPDATA/LOCALAPPDATA/TEMP/NuGet` 等都指向 `.tools` 内，避免受管环境污染。
- 冒烟：
  ```powershell
  # 从构建输出（不碰 dist/真实数据）：
  .\src\PaperEdge.App\bin\Release\net10.0-windows\PaperEdge.dll --ui-smoke .\.verify\ui
  # 从发布产物（会写输出目录，不碰真实数据）：
  .\dist\PaperEdge-portable\PaperEdge.exe --ui-smoke .\.verify\ui
  .\dist\PaperEdge-portable\PaperEdge.exe --controller-smoke .\.verify\controller
  ```
  - 两者退出码 0 为通过；UI 输出 `smoke-report.txt` + PNG；控制器输出 `controller-report.txt`。**不要**把 `dist\...\data` 当冒烟输出目录。
- 启动参数（开发用）：`--data-dir`、`--open-panel`、`--quick-add`、`--settings`、`--seed-demo`、`--ui-smoke <dir>`、`--controller-smoke <dir>`（详见 USER_GUIDE §8）。
  - `--data-dir` 和 `--seed-demo` 对真实数据有影响；不要对真实目录使用 `--seed-demo`。

## 5. 数据安全 —— 先看这一节再动文件

> 历史事故：早期一次发布清理误删了用户任务且不可恢复。此后加入发布脚本保护；**不要重蹈覆辙**。

- **真实用户数据**：本机 `dist\PaperEdge-portable\data\`（升级前在 `dist\EdgeTodo-portable\data\`，v1.0.17 发布脚本已迁移并保留旧目录）。这些是用户真实任务，不是测试数据。**禁止删除、清空、覆盖、重命名或把测试数据写进去**。
- `.user-data-backups\` 是发布/迁移前的安全快照，也**不要删除**；`.user-data-backups\EdgeTodo-portable-*` 是更早（改名/历次发布）的保护副本。
- `scripts/build.ps1 -Task Publish` 当前行为：
  1. 检查 `PaperEdge.exe` 和历史 `EdgeTodo.exe` 是否从发布/旧便携目录运行；若运行中直接报错（不会删任何文件）。**发布前请让用户从托盘退出**，不要强杀进程绕过。
  2. 把 `dist\PaperEdge-portable\data`、`dist\PaperEdge-win-x64-framework-dependent\data` 及 `portable.flag` 快照到 `.user-data-backups\<目录名>-<时间戳>\`。
  3. 若新便携目录无 `data` 而旧 `dist\EdgeTodo-portable\data` 存在，把旧数据快照到 `.user-data-backups\EdgeTodo-portable-migrated-<时间戳>\` 并迁移到新便携目录（旧目录保留）。
  4. 重建发布目录、生成 zip（zip 在恢复数据前生成，故不含任何用户数据）、最后恢复数据。
- 应用自身的备份机制（与发布备份不同）：`data.bak.json`（上次保存版本）+ `backups\data-YYYY-MM-DD.json`（每天首次保存/启动生成，保留 14 份）+ 手动备份（设置 → 立即备份，保留 14 份）。每日快照是当天最早内容，不会随当天后续修改更新。
- 不要改动 `%LocalAppData%\PaperEdge`（若存在），除非用户明确要求；本机 `%LocalAppData%` 写入被拒，应用回退到 exe 同级 `data`。
- 用 `--data-dir .verify\...` 做隔离测试；测试结束清理 `.verify/`（gitignored）是安全的。

## 6. 改名遗留与兼容对照（v1.0.17）

| 旧 | 新 |
| --- | --- |
| 产品名 EdgeTodo · 贴边待办 | 纸边待办（英文/标识 PaperEdge） |
| 项目/命名空间 `EdgeTodo.Core/App` | `PaperEdge.Core/App` |
| 可执行 `EdgeTodo.exe` | `PaperEdge.exe` |
| 解决方案 `EdgeTodo.slnx` | `PaperEdge.slnx` |
| 发布目录 `dist\EdgeTodo-portable` 等 | `dist\PaperEdge-portable` 等 |
| zip `EdgeTodo-v*.zip` | `PaperEdge-v*.zip` |
| 默认数据目录/环境变量 `EdgeTodo` / `EDGETODO_DATA_DIR` | `PaperEdge` / `PAPEREDGE_DATA_DIR`（旧环境变量仍兼容） |
| 单实例互斥体/事件 `EdgeTodo.Instance/Show` | `PaperEdge.Instance/Show` |
| 拖拽格式 `EdgeTodo.TaskId` | `PaperEdge.TaskId` |
| `app.manifest` assemblyIdentity | `PaperEdge.app` |
| 开机自启注册表值名 `EdgeTodo` | `PaperEdge`（旧值不会自动删除；用户若以前勾过自启，升级后建议在设置里重新开关/手动清理旧值） |
| 设置版本字符串 `EdgeTodo 1.0.x` | `纸边待办 1.0.x` |

代码中仍保留 `EdgeTodo` 字样的合理位置（不要误改）：`scripts/build.ps1` 的历史进程名/旧目录迁移/旧 zip 名匹配；`DataPathResolver` 对 `EDGETODO_DATA_DIR` 的兼容；文档中的历史记录。测试临时目录前缀已改为 `paperedge-tests-`。

**改名时需要注意的兼容点**：
- 应用数据文件格式未变（`schemaVersion=1`、`settingsVersion=2`）；旧 `data.json` 可直接读取。
- 旧 `%LocalAppData%\EdgeTodo` 数据不会自动搬迁（本机用不到）；升级文档要求用户手动复制到 `%LocalAppData%\PaperEdge`。
- 旧自启动注册表值名不同（见上表）；当前界面在 `AutostartService` 中使用新值名。
- `docs/PRD.md` 中 v1.0.0–v1.0.16 的产品名/截图引用已替换为新名；历史语义仍以 CHANGELOG 为准。

## 7. 关键规则与易错点（改代码前）

- **分组顺序固定**：逾期 → 今天 → 重点 → 未排期 → 明天 → 本周 → 更晚；空组隐藏。`TaskGroup` 枚举与 `TaskRules.GroupOrder`、`GroupTitle`、`Classify` 保持一致。周界按“周一为一周开始”：`ThisWeek` 仅覆盖“后天到本周日”；明天单独成组。标星且未逾期/今天的任务一律归“重点”（优先于未来日期分组），因此明天/本周/更晚仅含未标星任务。`UpcomingCollapsed` 是历史字段名，现在控制“更晚”折叠。
- **项目筛选标签**：最多两行；排序按未完成待办数降序（同数量保持创建顺序）；超出用末尾箭头标签；收起时当前选中项目若被隐藏且可见项目≥2，则替换最后一个可见项目；再次点击已选项目回“全部”。`ProjectChipExtraWidth=40` / `OverflowChipWidth=40` / 默认 400 DIP；改 padding、字号、圆点、边距时同步调整宽度预算；`PanelWindow.ProjectChipsItems.SizeChanged` 负责实测宽度回传。
- **时间输入**：`TimeOptionList` 是 15 分钟步长的 96 个选项；`TimeOptionList.Build(existingTime)` 会插入非整刻历史时间并排序。编辑浮层/快速输入使用 `TimeComboBoxStyle`（自定义非编辑 ComboBox）；Esc 在 `PanelWindow.xaml.cs` 优先关闭打开的 ComboBox。行内语法仍可任意分钟。
- **提醒**：`ScheduleNewReminder` 只排未来，不立即触发；`ReminderCenter.CheckNow`（15s / 启动 / 睡眠恢复）只触发已到点且有 `NextReminderAt` 的任务；触发即清 `NextReminderAt`，避免重启重复。稍后/完成/知道了由 ReminderCenter 操作；`SetNextReminder` 不入撤销栈。
- **撤销**：`TodoStore` 每次任务/项目变更前快照 Tasks+Projects（JSON），最多 25 步；设置/提醒时刻不入栈；撤销后触发 `Changed`/`SaveRequested`。
- **子任务**：父任务还有未完成子任务时禁止直接完成：`TodoStore.SetCompleted(id, true)` 返回 `false` 且不产生变更/撤销步骤；列表复选框通过 `TaskItemVm` 回退并显示底部提示（无“撤销”按钮）；速览卡底部提示；提醒卡“完成”按钮禁用并显示提示，`ReminderCenter.Complete` 返回 `false` 且不移除提醒。**`SetSubtaskDone` 与 `UpdateTask` 不再自动完成父任务**：勾选最后一个子任务（或在编辑浮层保存全部子任务已完成）后，`PanelViewModel` 打开确认框（`IsCompletionConfirmOpen`，文案含待办标题和“所有子任务已全部完成，是否将该待办标记为完成？”；“暂不完成/标记完成”，默认焦点在“暂不完成”，Esc 取消）；只有确认才调用 `SetCompleted(id, true)`。取消后父任务保持未完成但所有子任务已勾选，之后直接点击父任务复选框可完成。取消任一子任务→父重开；给已完成父任务加未勾选子任务→重开；取消已完成的父任务会同时清空所有子任务（既有行为）。
- **保存**：任务/项目变更 400ms 防抖；设置变更立即保存；退出前保存；`FlushSaveNow` 失败写 `logs/error.log` 并提示。`JsonDataStore.Save` 原子替换 + 旧版 `data.bak.json` + 每日快照。不要绕过 `TodoStore` 直接改 `AppData` 的列表引用/字段（撤销与事件会失效）。
- **面板定位/胶囊**：`AlignPanel` 顶部锚点；`OnPanelAutoCloseRequested` 忽略鼠标在胶囊上的失焦；`OnCapsuleClicked` 400ms 防抖；不抢焦点窗口、`DispatcherPriority.Loaded` 对齐等。任何相关改动跑 `--controller-smoke`，并在解锁桌面真实鼠标测试胶囊/拖拽（若会话被锁则说明未手测）。
- **单实例**：按数据目录哈希；不同 `--data-dir` 可并行；`--ui-smoke`/`--controller-smoke` 绕过单实例并退出。
- **WinForms 托盘** 与 WPF 共用 Dispatcher；不要引入 `System.Windows.Forms.Application.Run`。
- **测试时钟**：UI 冒烟固定 2026-12-21（周一）10:00 +08:00；新增日期规则（明天/本周/更晚、跨周边界、提醒）要用该时钟推演并更新预期。
- **截图/计数同步**：改动 UI 或冒烟断言会改变 PNG/计数；更新 `docs/shots/smoke`、相关 `docs/images`、README/PRD/本文件/CHANGELOG 中的测试数（当前 94/86/40）。`RenderTargetBitmap` 只渲染客户区，不含系统标题栏。

## 8. 工作流程建议

1. **先复述目标与约束**（简要），检查相关文档与测试；涉及 UI 交互先看 PRD/用户指南与已有截图。
2. **定位代码**：参考 `ARCHITECTURE.md` §11 的“想改什么 → 去哪里”。
3. **修改**：保持 Core 纯逻辑可单测；优先新增/更新测试；不要一次性大重构无关代码。
4. **验证**：
   - `scripts\build.ps1 -Task Test`（94 个）；
   - 从构建输出运行 `--ui-smoke .verify\ui`，检查 `FAIL/DONE/ALL CHECKS` 与 `PASS` 数；必要时看图；
   - 发布后运行 `--ui-smoke` 与 `--controller-smoke`（需要真实桌面会话；锁屏下真实鼠标不可用）。
5. **发布**（仅当用户要求或需要更新交付物）：
   - **先确认 `PaperEdge.exe`（及旧 EdgeTodo）没有运行**；用户从托盘退出后再 `-Task Publish`；
   - 核对 `dist\PaperEdge-portable\data\data.json` 的任务/项目数量与发布前一致（或来自旧目录的迁移）；查看 `.user-data-backups` 新快照；
   - 跑 zip 解压后的 `--ui-smoke`，确认 zip 无 `data` 目录；
   - 更新 docs/images / hero / smoke 报告；把版本号/计数/变更记录同步。
6. **Git**：检查 `git status`；确保无 `dist/`、`.tools/`、`.user-data-backups/`、`.verify/`、真实数据；提交信息写清楚版本与用户可见变化。远程 `origin` 为 `https://github.com/Yorkzhang19961122/PaperEdge`，提交后用 `git push` 推送 `main`（本机 MinGit/GCM 注意事项见 §4）。不要修改/强制推送历史；先 fetch/rebase 再 push。
7. **向用户汇报**：中文、简洁；列出改了什么、验证结果、数据是否保留、启动路径/链接；涉及选择时给明确推荐。

## 9. 当前未完成 / 后续候选

- 当前无未完成的 bug 修复；v1.0.19 为最后一个子任务完成前的确认框（不再静默自动完成父任务）；v1.0.18 增加“子任务未全部完成时父任务不能直接完成”的保护；v1.0.17 为改名/文档/Git 版本，无功能行为变化。
- 远程仓库已配置并推送：`origin` = `https://github.com/Yorkzhang19961122/PaperEdge`，`main` 跟踪 `origin/main`（提交 `d1e688c` 是首个代码提交，基于 GitHub 生成的占位 README 初始提交 `b8a162c`）。
- 已知非 v1.0 范围（不要擅自实现）：项目独立胶囊（v1.1 候选）、周报/回顾、Markdown/CSV 导入导出、多端同步/协作、重复任务/依赖、看板/甘特/日历视图、附件、插件/AI/第三方集成。
- 已知限制/风险见 `ARCHITECTURE.md` §10（无自动更新/签名、每日备份取当天最早、15 分钟时间步长、估算标签宽度、真实鼠标物理拖拽未自动化等）。
- 若用户后续要求推送到其它 GitHub/GitLab 仓库：先确认新的远程地址与认证方式（不要自行猜测/写入凭据，也不要把 token 放进仓库或 URL）；继续推送当前 `origin` 时直接使用本机 MinGit + GCM（见 §4）。

## 10. 容易误操作清单

- ❌ 删除/清空 `dist\*\data` 或 `.user-data-backups`；❌ 对真实数据跑 `--seed-demo`/冒烟。
- ❌ 应用仍在运行时执行发布或手动删除 `dist`；❌ 强杀进程绕过检查。
- ❌ 只改一处版本号（csproj / SettingsViewModel / build.ps1 必须一致）或只改 CHANGELOG 不改测试计数。
- ❌ 把 `dist/`、`.tools/`、`.verify/`、日志、用户数据 `git add -f` 进仓库。
- ❌ 在 Core 中引入 WPF/WinForms 依赖；❌ 绕过 `TodoStore` 直接改数据。
- ❌ 删除 `OnCapsuleClicked`/`OnPanelAutoCloseRequested` 的竞态保护；❌ 把时间下拉改回文本输入（用户已明确要求下拉）。
- ❌ 改变已确认的分组顺序/标星规则/项目标签最多两行与重复点击行为，除非用户明确要求并更新测试与文档。
- ❌ 提交前不检查 `git diff --cached`（尤其确认不包含用户任务标题/本机绝对路径/凭据）。
