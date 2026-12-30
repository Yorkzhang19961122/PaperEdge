# 纸边待办（PaperEdge）

贴在屏幕边缘的工作待办：**悬停速览、点击展开、随时速记、到期提醒**。面向同时承担开发与项目管理工作的个人用户；纯本地数据，不登录、不联网、不占桌面。

![纸边待办界面总览](docs/images/hero.png)

> **v1.0.19** · Windows 10 / 11 x64 · WPF + .NET 10 LTS · 单进程常驻托盘
> 旧名 EdgeTodo / 贴边待办；v1.0.17 起更名为纸边待办，英文/程序标识 **PaperEdge**。

## 文档入口

| 文档 | 适合谁 | 内容 |
| --- | --- | --- |
| [`AGENTS.md`](AGENTS.md) | **AI agent / 新维护者先读** | 仓库地图、命令、数据安全、改名对照、易错点、接手流程 |
| [`docs/USER_GUIDE.md`](docs/USER_GUIDE.md) | 使用者 / 支持 | 安装、界面操作、快捷键、分组规则、提醒、备份与恢复、常见问题 |
| [`docs/MODULE_DESIGN.md`](docs/MODULE_DESIGN.md) | 开发者 | 各模块职责、数据模型、规则、状态机、扩展步骤、测试覆盖 |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | 开发者 / 架构评审 | 组件图、启动/退出、线程/计时器、数据流、发布流程、设计取舍 |
| [`docs/CHANGELOG.md`](docs/CHANGELOG.md) | 所有人 | v1.0.0 → v1.0.19 每个版本做了什么、为什么 |
| [`docs/PRD.md`](docs/PRD.md) | 产品 / 设计 | 最初确认的产品需求与交互细节 |

## 为什么是它

- **桌面只有一个入口**：贴边胶囊只显示“逾期 + 今天”的数量；悬停出轻量速览卡，点击展开完整面板。
- **记录足够快**：面板打开即可输入，`Enter` 连续录入；任意程序中按 `Ctrl + Alt + Space` 弹出速记框。
- **真正防漏**：逾期/今天置顶、到期提醒、稍后提醒、睡眠唤醒和重启后的补提醒。
- **适合多项目并行**：一个任务归属一个项目；项目筛选标签最多两行，按待办数量排序，箭头展开全部；再次点击已选项目回到“全部”。
- **分组清晰**：逾期 → 今天 → 重点 → 未排期 → 明天 → 本周 → 更晚；未来任务不再混在一个“之后”里。
- **安静且原生**：WPF 自绘纸感界面，不套 WebView，不用数据库；数据在本地 JSON 里，可读、可备份。

## 功能一览

| 模块 | 能力 |
| --- | --- |
| 桌面形态 | 约 68×28 DIP 贴边胶囊、悬停速览、点击滑出面板、图钉固定、失焦/Esc 收起、位置与屏幕记忆、多显示器/DPI、可选全屏避让 |
| 任务管理 | 新增、编辑、勾选完成、删除、`Ctrl+Z` 撤销最近 25 步；优先级 P0–P3、截止日期/时间、单个项目、备注、标星、一层子任务 |
| 视图 | 固定 7 分组（更晚默认折叠）、已完成页、项目筛选（两行 + 箭头 + 再次点击已选项目恢复全部）、每个分组可折叠 |
| 快速输入 | 回车/“+”连续录入；右侧 项目 / 优先级 / 截止时间与提醒 选择器；行内语法 `#项目 !p1 @明天18:00`；全局快捷键速记窗 |
| 搜索 | `Ctrl+F`；匹配标题、备注、项目名、子任务；多关键词全部命中；包含已完成事项 |
| 子任务 | 父任务显示进度；**子任务全部完成前父任务不能直接完成**（列表/速览/提醒均阻止并提示）；**勾选最后一个子任务时弹出确认框，确认后才完成父任务**；取消任意子项自动重开；添加未勾选子项也会重开 |
| 提醒 | 到期时/提前 10 分钟/30 分钟/1 小时/1 天；提醒卡显示每条项目与优先级；可逐条完成/稍后 10 分钟/稍后 1 小时/知道了；无具体时间按当天 09:00 |
| 排序 | 智能排序（优先级 → 到期 → 手动顺序）与手动排序（拖拽）；切换手动时顺序不跳动；已完成按完成时间倒序 |
| 外观 | 暖纸浅色 / 暖深色 / 跟随系统；时间选择为 15 分钟一档下拉 |
| 数据 | 本地 `data.json`；原子写盘；`data.bak.json`；每日备份保留 14 份；手动备份；损坏自动恢复；每日/手动/发布来源的备份位置见用户指南 |
| 设置 | 置顶、全屏避让、失焦收起、悬停预览、开机自启、主题、提醒开关/提示音、全局快捷键、项目管理、数据目录/立即备份 |

## 快速开始

仓库的 `dist/` 下是构建好的产物（`dist/` 本身不提交到 Git）：

| 版本 | 位置 | 说明 |
| --- | --- | --- |
| **绿色便携版（推荐）** | [`dist/PaperEdge-portable/PaperEdge.exe`](dist/PaperEdge-portable/PaperEdge.exe) 或 [`dist/PaperEdge-v1.0.19-win-x64-portable.zip`](dist/PaperEdge-v1.0.19-win-x64-portable.zip) | 自带全部 .NET 运行时；免安装；启动时不向 `%TEMP%` 解压；约 170 MB（zip 约 70 MB） |
| 框架依赖版 | [`dist/PaperEdge-win-x64-framework-dependent/PaperEdge.exe`](dist/PaperEdge-win-x64-framework-dependent/PaperEdge.exe) | 需要 .NET 10 Desktop Runtime (x64) |

- 把**整个 `PaperEdge-portable` 文件夹**（或 zip 解压后的文件夹）放到可写位置，双击 `PaperEdge.exe`。**不要只复制 exe**。
- 首次运行如遇 SmartScreen，点“更多信息 → 仍要运行”，或执行 `Get-ChildItem .\PaperEdge-portable -Recurse | Unblock-File`。
- 首次启动会展开一次空面板；之后启动只显示胶囊。关闭窗口只是收起，**退出请用托盘图标右键 → 退出**。
- 旧版 `EdgeTodo-portable` 的数据会在 `scripts\build.ps1 -Task Publish` 时先备份再迁移到 `PaperEdge-portable\data`；旧目录默认保留，确认后可手动清理。更早位于 `%LocalAppData%\EdgeTodo` 的数据需手动复制到 `%LocalAppData%\PaperEdge`（详见用户指南）。

**数据安全提醒**：本机真实数据在 `dist\PaperEdge-portable\data\`（旧版曾在 `dist\EdgeTodo-portable\data\`）。不要把测试/演示数据写进去，升级发布时不要删除该 `data` 目录；发布脚本会在删除前自动快照到 `.user-data-backups\` 并在打包后恢复，且 zip 不包含用户数据。

## 截图

| 浅色面板 | 深色面板 |
| --- | --- |
| ![浅色面板](docs/images/panel-light.png) | ![深色面板](docs/images/panel-dark.png) |

| 编辑浮层（日历） | 搜索 |
| --- | --- |
| ![编辑浮层](docs/images/editor-calendar.png) | ![搜索](docs/images/search.png) |

| 悬停预览 | 到期提醒 |
| --- | --- |
| ![悬停预览](docs/images/peek.png) | ![到期提醒](docs/images/reminder.png) |

| 快捷输入 · 项目 | 快捷输入 · 优先级 |
| --- | --- |
| ![快捷输入项目](docs/images/quickadd-project.png) | ![快捷输入优先级](docs/images/quickadd-priority.png) |

| 快捷输入 · 截止时间、时间下拉与提醒 | 项目筛选（两行 + 箭头） |
| --- | --- |
| ![快捷输入截止时间](docs/images/quickadd-due.png) | ![项目筛选两行](docs/images/project-chips-collapsed.png) |

| 项目筛选 · 展开全部 | 设置（浅色） |
| --- | --- |
| ![项目筛选展开全部](docs/images/project-chips-expanded.png) | ![设置浅色](docs/images/settings-light.png) |

> 以上图片由仓库内 UI 冒烟渲染器用真实视图模型/窗口离屏生成（`--ui-smoke`），不是设计稿。全部 20 张状态图与报告在 [docs/shots/smoke](docs/shots/smoke)；控制器冒烟报告在 [docs/shots/controller-smoke-report.txt](docs/shots/controller-smoke-report.txt)。

## 数据、备份与恢复（摘要）

- 实际数据目录按 `--data-dir` / `PAPEREDGE_DATA_DIR` → `portable.flag` 同级 `data` → `%LocalAppData%\PaperEdge` → exe 同级 `data` → `%AppData%\PaperEdge` → `%TEMP%\PaperEdgeData` 的顺序寻找可写位置；已有 `data.json` 的目录不可写时会明确报错而不是改用空目录。
- 保存：临时文件 + 原子替换；任务/项目约 400ms 防抖，设置立即写盘，退出前再保存；旧文件成为 `data.bak.json`。
- 每日备份：`backups\data-YYYY-MM-DD.json`，每天首次启动/保存生成一次，保留 14 天（注意是**当天最早内容**）；手动备份：设置 → 数据 → 立即备份，保留 14 份；损坏恢复顺序 `data.json` → `data.bak.json` → 每日备份。
- 完整说明与手动恢复步骤见 [`docs/USER_GUIDE.md`](docs/USER_GUIDE.md) §7。

## 项目结构

```text
PaperEdge.slnx
AGENTS.md                    # AI agent 接手说明（先读）
src/
  PaperEdge.Core/            # 领域层：模型、分组/排序、快捷输入解析、搜索、TodoStore、JSON 存储
  PaperEdge.App/             # WPF 应用：窗口、ViewModels、Services、Infrastructure、主题
tests/
  PaperEdge.Core.Tests/      # xUnit（94 个）
docs/
  USER_GUIDE.md MODULE_DESIGN.md ARCHITECTURE.md CHANGELOG.md PRD.md
  images/                    # README / 交付截图
  shots/smoke/               # --ui-smoke 输出（20 张 PNG + smoke-report.txt）
scripts/
  build.ps1                  # Restore / Build / Test / Publish / All（数据安全快照/恢复/迁移）
  dn.ps1                     # 使用工作区 .tools\dotnet 的直通脚本
assets/PaperEdge-256.png
```

`.gitignore` 排除：`bin/`、`obj/`、`.tools/`、`.ui-test-data/`、`.verify/`、`.user-data-backups/`、`dist/`、`*.user`、`.vs/`、`*.binlog`、`TestResults/`。

## 开发与构建

- 环境：Windows 10/11 x64；**PowerShell 5.1+**；.NET 10 SDK（项目本地在 `.tools\dotnet\`，gitignored）。本机没有全局 PowerShell 7 / Git；Git 操作可用本地 MinGit：`.tools\git\cmd\git.exe`。
- 本机实测环境：Windows 10 19045、Windows PowerShell 5.1.19041.6456。

```powershell
# 在工作区根目录（PowerShell 5.1）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Restore
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Build
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Test      # 94 个单元测试
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task Publish   # 生成 dist 产物
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Task All

# 本地 dotnet 直通
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\dn.ps1 build src\PaperEdge.App\PaperEdge.App.csproj -c Release --no-restore
```

- `Build/Test` 使用 `--no-restore`；首次/改包引用先 `Restore`；发布需要网络还原 win-x64 运行时包。
- **发布前必须退出正在运行的 `PaperEdge.exe`（以及旧 `EdgeTodo.exe`）**；脚本会拒绝在程序运行时发布。发布脚本会快照并恢复用户数据、生成 zip 后恢复数据；详见 `ARCHITECTURE.md` §8。
- 数据安全：不要没有备份就删除 `dist\PaperEdge-portable\data`；不要用真实数据目录做测试。

### 冒烟与测试

```powershell
# UI 冒烟（离屏，真实 VM/窗口；86 项断言，20 张截图）
.\dist\PaperEdge-portable\PaperEdge.exe --ui-smoke .\.verify\ui
# 控制器冒烟（真实 MainController + 虚拟光标；40 项断言）
.\dist\PaperEdge-portable\PaperEdge.exe --controller-smoke .\.verify\controller
```

- 当前基线：单元测试 **94 个全部通过**；UI 冒烟 **86 项 / 20 张截图**；控制器冒烟 **40 项**。
- 测试时钟固定；输出目录自包含，不会读写正常数据目录，不参与单实例。
- 真实进程 UIA 验证过搜索、编辑、设置、主题、单实例唤起、`WM_HOTKEY` 速记、启动补提醒、快捷输入选择器（含时间下拉选 18:30 并落盘）。真实鼠标物理悬停/拖拽手势与拖拽排序手感仍需在解锁桌面人工确认。
- 改了 UI/行为后请同步：测试计数、`docs/shots`、`docs/images`、README/PRD/AGENTS/CHANGELOG 和版本号。

### 版本发布检查清单（简版）

1. 三处版本号：`src/PaperEdge.App/PaperEdge.App.csproj`、`src/PaperEdge.App/ViewModels/SettingsViewModel.cs`、`scripts/build.ps1`；
2. 更新 `docs/CHANGELOG.md`，同步 README / 相应用户与架构文档；
3. 运行 Build/Test 与两种冒烟；
4. 请用户退出应用，执行 Publish，核对数据快照/恢复与任务数，重新生成截图；
5. 检查 `git status` / `git diff --cached`，确认无用户数据、日志、`.tools`、`dist`、`.verify` 后提交并推送。远程已配置为 [`Yorkzhang19961122/PaperEdge`](https://github.com/Yorkzhang19961122/PaperEdge)，`main` 跟踪 `origin/main`；本机使用 `.tools\git\cmd\git.exe`（MinGit，凭据由 Git Credential Manager 保存），推送时注意设置可写 `TEMP` 并把 Git 加入 PATH（见 `AGENTS.md` §4）。

## 当前测试与已知限制

- 94 个 Core 单测（分组边界含周日跨周、解析、搜索、store、备份/恢复、设置迁移）；86 项 UI 冒烟；40 项控制器冒烟。
- 无自动更新/安装包/代码签名；提醒仅在程序运行时触发（下次启动会补发已到点提醒）；每日备份是当天最早版本；时间下拉为 15 分钟步长（行内语法仍可任意分钟）；项目标签宽度为估算。
- 完整限制见 `ARCHITECTURE.md` §10 与 `USER_GUIDE.md` §9。

## 交付记录

- 可执行文件（均需保留所在文件夹）：[`dist/PaperEdge-portable/PaperEdge.exe`](dist/PaperEdge-portable/PaperEdge.exe)（推荐）、[`dist/PaperEdge-v1.0.19-win-x64-portable.zip`](dist/PaperEdge-v1.0.19-win-x64-portable.zip)、[`dist/PaperEdge-win-x64-framework-dependent/PaperEdge.exe`](dist/PaperEdge-win-x64-framework-dependent/PaperEdge.exe)。
- 变更历史：[`docs/CHANGELOG.md`](docs/CHANGELOG.md)；产品需求：[`docs/PRD.md`](docs/PRD.md)；截图与报告：[`docs/images`](docs/images)、[`docs/shots`](docs/shots)。
- 旧名说明：v1.0.0–v1.0.16 叫 EdgeTodo / 贴边待办；旧 `dist/EdgeTodo-portable` 目录在 v1.0.17 迁移后默认保留，仅作备份/对照，请使用新的 `PaperEdge` 目录与 `PaperEdge.exe`。
