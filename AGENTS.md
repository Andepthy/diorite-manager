# AGENTS.md

本文件定义 AI Agent 和开发者在本仓库中的长期协作规则。若本文件与 `TECH_STACK.md` 或 `ARCHITECTURE.md` 冲突，应先指出冲突并请求维护者确认，不得自行选择其中一项。

## 1. 项目目标

开发一个本地优先的 Windows 视频工作流管理器。应用通过 WinUI 3 提供 Fluent Design 界面，使用 C# / .NET 管理播放列表、视频元数据、任务队列、外部程序、字幕、模板和 LLM 翻译。

开始实现前先阅读：

1. `TECH_STACK.md`
2. `ARCHITECTURE.md`
3. 与当前任务相关的代码和测试

不要仅根据用户一句话就重构整个项目。

## 2. 固定技术约束

- UI：WinUI 3 + XAML。
- 主语言：C#。
- 目标框架：`.NET 10`；WinUI 项目必须使用 Windows 专用 TFM，形式为 `net10.0-windows10.0.<Windows SDK API contract version>.0`，不能只写 `net10.0`。Windows SDK targeting version 与最低支持 OS 版本应分别配置，并固定在项目文件中。
- MVVM：CommunityToolkit.Mvvm。
- 数据库：SQLite + EF Core SQLite Provider。
- 架构：分层模块化单体。
- 后台任务：Task / async-await / Channel / 有界并发控制。
- 外部程序：统一 ProcessRunner + 工具专用 Adapter。
- 版本控制：Git；CI：GitHub Actions Windows Runner。

未经维护者明确同意，不得：

- 把 WinUI 3 换成 WPF、Qt、Tauri、Electron 或其他 UI 框架；
- 把主应用改成 C++、Python 或 Web 后端；
- 更换 SQLite；
- 引入微服务、Redis、Docker 或云端后端；
- 引入 Preview / Experimental SDK API 作为核心依赖；
- 大规模升级依赖主版本或更改目标框架。

## 3. 依赖和版本管理

- 优先使用 .NET / Microsoft 官方 API 和已经批准的 NuGet 包。
- 新增第三方依赖前，先说明它解决的问题、替代方案、维护状态、许可证和体积 / 运行时影响。
- 不要为了几行代码引入大型依赖。
- 使用稳定版本；不使用 nightly、preview 或 experimental 包，除非维护者明确批准。
- SDK 和 NuGet 依赖应固定并可复现。尊重 `global.json`、中央包版本文件和锁定文件。
- 不要在不同项目中引用同一包的互不兼容版本。
- 不得自动执行 `dotnet upgrade`、批量升级或自动修复所有警告而不检查差异。

## 4. 分层和依赖方向

- `DioriteManager.Core` 不依赖其他项目、WinUI、EF Core 或外部工具。
- `DioriteManager.Application` 可以依赖 Core；业务流程通过接口访问基础设施能力。
- `DioriteManager.Infrastructure` 实现数据库、进程、文件系统和 LLM 等接口。
- `DioriteManager.App` 负责 UI、ViewModel、依赖注入组合和启动流程。
- 不允许 View / XAML 直接调用 Process、DbContext、HttpClient 或文件系统执行耗时业务。
- 不允许 Infrastructure 反向引用 App。
- 不要把所有业务逻辑堆在 ViewModel、code-behind 或单个巨大 Service 中。

若项目文件夹或命名空间与上述规则不一致，先查明当前实现，不要机械地批量移动文件。

## 5. UI / MVVM 规则

- 使用 XAML 描述界面；优先使用 WinUI 3 原生控件和 Fluent Design 资源。
- 使用 `CommunityToolkit.Mvvm` 的 ObservableObject / ObservableProperty / RelayCommand 等能力。
- View 只负责呈现和绑定；业务规则放在 Application / Core。
- ViewModel 调用应用服务，不直接启动外部进程或持有长生命周期 DbContext。
- 所有绑定属性必须有清晰的加载、空、成功、失败和禁用状态。
- 所有后台结果通过安全的线程切换机制更新 UI；不得从后台线程直接修改控件。
- 耗时操作必须提供可见反馈；未知进度使用不确定进度条，不得编造百分比。
- 高频进度更新要节流，避免反复刷新整张列表。
- 支持键盘操作、合理焦点顺序、可访问名称和明暗主题。
- 不要只追求“看起来像设计稿”；需考虑窗口缩放、长标题、空数据、错误状态和不同 DPI。
- 不得在 code-behind 中累积业务逻辑。少量纯 UI 行为可以留在 code-behind，并说明原因。

## 6. 异步、任务和并发规则

- UI 线程不得执行下载、转录、网络请求、长时间文件操作或阻塞等待。
- 使用 async/await；不得在 UI 路径中使用 `.Result`、`.Wait()` 或同步等待 Task。
- 每个后台任务必须具有独立的异常边界，并将结果反馈给 JobService。
- 对任务取消使用 `CancellationToken`，并将令牌向下传递到可取消的 API。
- 外部进程取消必须由 ProcessRunner 统一管理；需等待进程退出和输出读取完成。
- 按任务类型配置并发上限。不得无限制 `Task.Run` 或无界创建进程。
- 任务队列使用有界 Channel 或等价机制，考虑背压。
- 不同任务类别不应因单一类别的并发槽位被占满而互相阻塞。
- 不要在任务执行中共享同一个 EF Core DbContext。
- 任务状态只能通过统一服务 / 状态规则更新，不得由 ViewModel 直接改数据库状态。
- 用户取消、应用退出和进程异常是不同情况，必须区分记录。
- 首版不实现“暂停”，除非针对具体工具证明暂停 / 恢复语义可靠。

## 7. 外部进程规则

所有 yt-dlp、faster-whisper、FFmpeg、Python、PowerShell 和用户脚本调用必须经过统一 ProcessRunner 和对应 Adapter。

必须遵守：

1. 使用明确的可执行文件路径。
2. 使用 `ProcessStartInfo.ArgumentList` 或等价参数数组，不拼接未经转义的命令字符串。
3. 默认 `UseShellExecute = false`。
4. 明确工作目录和必要环境变量。
5. stdout 和 stderr 必须并行异步读取。
6. 记录退出代码、耗时和错误摘要。
7. 支持取消、超时和进程树终止策略。
8. 对进度格式变化和不完整输出保持容错。
9. 不将密钥、访问令牌或敏感参数写入日志。
10. 不假设外部工具固定安装在某个路径；路径必须可配置并可检测。

不得让 UI 直接调用 `Process.Start`。不得把 YouTube 标题、字幕、LLM 输出或其他外部内容当作 shell 命令执行。

## 8. 数据库和文件规则

- 所有结构化业务数据使用 SQLite。
- 数据库结构修改必须通过 EF Core Migration；不得只改实体类而忽略迁移。
- 不得在未说明的情况下删除列、重命名持久化字段或重置用户数据库。
- 对数据库变更提供迁移和必要测试。
- 使用短生命周期 DbContext / DbContextFactory。
- 不在数据库事务中等待网络、外部进程或用户输入。
- WAL 模式下仍需考虑 SQLite 单写者限制；避免长事务和高频无节制写入。
- 大文件、字幕和完整日志保存在文件系统，数据库只保存路径和必要元数据。
- 删除数据时明确区分删除数据库引用和删除用户磁盘文件；不得擅自递归删除目录。
- 对输出文件采用临时文件和完成后替换的方式（适用时）。
- API Key 按维护者要求以明文保存在本机 `appsettings.json` 的 LLM 配置中，不使用 Windows 凭据管理器或额外加密；不得将真实 API Key 写入源码、SQLite、测试快照、日志、备份或 Git 历史。
- 用户配置和模板升级时必须保留用户已有内容。

## 9. 错误处理、恢复和日志

- 不得使用空 `catch`。
- 不得捕获异常后只显示“发生未知错误”并丢弃诊断信息。
- 不要用 `catch (Exception)` 隐藏程序错误；若在任务边界捕获顶层异常，必须记录完整异常并将任务标记为失败。
- 可预期的用户输入错误应在创建任务前验证。
- 可恢复错误应给出明确的重试路径；不可恢复错误不得无限重试。
- 一个任务失败不得停止无关任务。
- 启动时检测残留 Running 任务并标记 Interrupted；不得假设它们已经完成。
- 任务日志必须有关联 Job ID，并记录工具、阶段、时间和退出代码。
- 日志输出应有上限或轮转策略；不得让日志无限增长。
- 日志中隐藏密钥、Authorization Header、Cookie 和其他敏感值。
- 对关键数据库写入失败，应向用户明确报告，不能仅写一条普通日志后继续假装成功。

## 10. 字幕和 LLM 规则

- 原始字幕不得被翻译结果默认覆盖。
- 保留字幕序号、稳定片段 ID、时间戳和文件格式。
- LLM 输入优先采用结构化片段，而不是要求模型重写整份 SRT 文档。
- 合并模型响应后必须验证片段 ID、数量、时间码和输出格式。
- 模型响应格式错误时，明确失败或进入可见修复步骤；不得静默生成可能损坏的字幕。
- LLM 请求必须支持取消、超时和有限重试。
- 认证错误、无效请求和配额错误不得无限重试。
- API Key 从本机 LLM 配置读取，仅在调用外部工具时通过子进程环境传递；日志必须脱敏。
- Provider 通过接口隔离；不要把特定供应商 SDK 调用散落在 UI 或业务代码中。

## 11. 用户脚本的安全规则

- 用户脚本默认不自动运行，必须由用户明确添加并启用。
- UI 应显示解释器、脚本路径、参数和工作目录。
- 不默认以管理员权限运行。
- 不自动执行视频元数据、字幕或 LLM 返回内容中的命令。
- 不把任意用户文本直接拼接成脚本源代码或 shell 命令。
- 用户脚本执行失败、超时和取消都必须作为任务结果记录。
- 不得宣称普通 PowerShell / Python 进程已被安全沙箱隔离。

## 12. 测试要求

任何非纯文案的功能改动，都应增加或更新相应测试。

至少覆盖：

- 正常路径；
- 空值、无效输入和边界条件；
- 取消和超时；
- 外部进程非零退出；
- stdout / stderr 并行输出；
- 外部进程异常退出；
- 数据库写入失败或迁移失败时的处理；
- 任务状态转换和重试；
- 字幕结构 / 时间轴验证。

测试必须可重复，不依赖真实 YouTube、用户 API Key、真实 LLM 配额或 GPU。外部程序行为使用测试专用的假进程模拟。真实端到端测试应单独标记为手动或可选测试。

提交前至少运行：

```powershell
dotnet restore
dotnet build --no-restore
dotnet test --no-build
```

若某条命令无法运行，必须报告原因，不得声称测试通过。

### 12.1 本地运行（WinUI 3 打包应用，必须遵守）

本项目是 MSIX 打包（package identity）应用，不是普通桌面 exe。`dotnet build` 只更新程序集，不会让本机已注册的应用运行新代码；验证启动或界面时必须使用 `winapp` CLI 走“开发模式注册包 + 按 AUMID 启动”的流程（完整说明与排障见 `DEVELOPMENT.md` 的“本地构建与运行”）：

```powershell
dotnet restore DioriteManager.sln
dotnet build DioriteManager.sln --no-restore
dotnet test DioriteManager.sln --no-build
winapp run src\DioriteManager.App\DioriteManager.App.csproj -p:Platform=x64 --no-restore --devtools off --detach
```

必须遵守：

- 不要使用 `dotnet run`，也不要直接双击或执行 `bin\...\DioriteManager.App.exe`。裸 exe 没有包标识，无法正常启动。`winapp run` 是该仓库唯一的本地启动入口。
- 必须显式传 `-p:Platform=x64`；漏掉会生成缺少运行时文件的布局。`winapp` 不在 PATH 时使用 `%LOCALAPPDATA%\Microsoft\WindowsApps\winapp.exe`。
- 自动化 / 非交互场景必须加 `--devtools off --detach`，否则命令会等待应用退出并一直不返回；只部署不启动加 `--no-launch`。
- 已注册应用运行的是 `bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\AppX\` 下的 loose 布局副本，而不是 `win-x64\` 根目录的程序集。修改 XAML / 代码后必须重新执行 `winapp run` 才会生效。
- 应用是单实例的；重新部署 / 启动前先关闭正在运行的 `DioriteManager.App` 进程，否则再次启动只会激活旧窗口，看到的仍是旧构建。
- 本地调试只使用开发模式 loose 注册：不要生成或签名 MSIX，不需要证书，不要运行 `eng\ci\Build-Release.ps1`。
- 应用数据位于 `%LOCALAPPDATA%\DioriteManager`，不得删除，也不得给 `winapp run` 加 `--clean`。
- 自检：`Get-AppxPackage DioriteManager.App | Select-Object Name, Version, Status, IsDevelopmentMode`（期望 `Ok` / `True`）与 `Get-Process DioriteManager.App`（期望存在进程）。

## 13. Git 和变更范围

- 一次任务尽量聚焦一个功能或修复。
- 不要顺手格式化或重写无关文件。
- 不得覆盖用户已有修改。
- 不得重置、清理或删除用户数据目录。
- 不得提交 API Key、私有字幕、视频文件、模型文件、缓存和本地日志。
- 更新 `.gitignore` 以排除构建输出、IDE 临时文件、本地设置和敏感数据。
- 提交前检查 `git diff`，确认没有意外文件、密钥或大文件。
- 数据库迁移应随对应代码变更一起提交。
- 不要未经批准创建 Release、推送强制覆盖分支或修改 GitHub 仓库设置。

## 14. Agent 工作流程

每项开发任务按以下步骤进行：

1. 阅读相关文档和现有实现。
2. 用简短计划说明将修改哪些模块及测试。
3. 尽量采用最小可行改动，优先复用已有抽象。
4. 编写 / 更新测试。
5. 运行构建和相关测试；涉及界面或运行时行为时，按第 12.1 节用 `winapp run` 重新部署并验证。
6. 检查 diff，确认没有越层依赖、意外依赖和敏感信息。
7. 更新相关文档：行为、交互或概念设计有新增 / 变化时同步更新 `README.md`、`ARCHITECTURE.md`，涉及技术选型、依赖、存储或工具约束时同步 `TECH_STACK.md`；尚未实现的设计项必须标明“规划中 / 部分完成”，不能写成已实现。
8. 总结完成内容、测试结果、未解决事项和可能风险。

遇到需求与技术决策冲突时，先报告冲突，不要自行更换技术栈或大幅重构。需求不完整但可以安全实现时，选择最小、可逆的实现并清楚标注假设；涉及数据删除、密钥处理、脚本执行、迁移或不可逆操作时，必须先请求确认。

## 15. 完成定义（Definition of Done）

一项功能只有满足适用条件后才算完成：

- [ ] 功能符合需求和架构边界。
- [ ] UI 有加载、空、成功和错误状态（适用时）。
- [ ] 后台工作不会阻塞 UI。
- [ ] 异常、取消和超时有明确处理（适用时）。
- [ ] 数据持久化和文件行为经过检查。
- [ ] 增加或更新了自动化测试。
- [ ] 本地构建成功；涉及界面或运行时行为时已按第 12.1 节用 `winapp run` 重新部署并核对。
- [ ] 相关测试通过；未通过的原因已明确列出。
- [ ] `git diff` 中没有无关改动、密钥或不应提交的用户文件。
- [ ] 已检查并更新 `README.md`、`ARCHITECTURE.md`、`TECH_STACK.md`（适用时），与当前实现及最新概念设计一致；未实现项有明确状态标注。
