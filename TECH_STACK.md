# TECH_STACK.md

> 项目：Diorite Manager
> 文档状态：初始技术决策（Draft for implementation）
> 适用范围：Windows 桌面应用，面向本机视频下载、转录、字幕处理与自动化工作流
> 最后核对：2026-12-24

## 1. 产品技术定位

本项目是一个 **本地优先（local-first）的 Windows 视频工作流管理器**。它不是视频播放器，也不重新实现 yt-dlp、faster-whisper 的核心能力，而是负责组织数据、编排外部工具、调度任务、显示进度、管理日志和保存处理结果。

核心原则：

1. 使用成熟的本机工具完成专业工作，主应用负责协调它们。
2. UI 不执行耗时工作；后台任务不得依赖窗口或页面的生命周期。
3. 任务状态、执行记录和模板等结构化信息持久化到 SQLite。
4. 视频、字幕和大型日志等文件保存在普通文件系统中。
5. 单个任务或外部工具失败，不应导致应用整体退出。
6. 先实现易理解、可测试的模块化单体，不提前引入微服务或复杂工作流引擎。

## 2. 已确定的技术选型

| 层次 | 选择 | 用途 |
|---|---|---|
| 操作系统 | Windows 11 优先，Windows 10 兼容 | 第一目标平台 |
| UI 框架 | WinUI 3 | Fluent Design、Windows 桌面 UI |
| UI 描述 | XAML | 布局、样式、控件和数据绑定 |
| UI 语言与字体回退 | 简体中文（`zh-CN`） | 包默认语言与中文界面一致，WinUI 默认字体据此回退到 Microsoft YaHei UI；页面、对话框和弹出菜单使用同一套中文字形，不硬编码字体族 |
| 应用壳 | WinUI `TitleBar` + `NavigationView` | 标题栏内置可动画的面板开关；原生 NavigationView 提供分层分组、展开 / 收起过渡和选中指示；展开侧栏中“播放列表”分组标题本身是主页入口，不再显示冗余的“所有播放列表”子项，紧凑收起时的小菜单才保留该入口；日志与设置位于页脚，模板库入口已移除 |
| 播放列表主页 | WinUI 原生 `GridView` / `ListView` + `ProgressRing` | 启动默认进入“所有播放列表”，在大图标卡片网格与横向列表之间切换；封面与视频数来自播放列表摘要，缺失封面有占位、长名称单行省略；启动初始化期间显示居中的不确定进度环；进入播放列表详情使用详情视图级原生 `EntranceThemeTransition`，视频行列表清空默认容器过渡 |
| 应用实例 | Windows App SDK `AppInstance` + 自定义 `Program.Main` | 自定义入口在 WinUI 启动前注册实例键；再次启动只重定向激活并退出，主实例恢复并聚焦已有窗口，不创建第二个主窗口 |
| 主语言 | C# | 应用逻辑、任务管理、进程管理和数据访问 |
| 运行时 | .NET 10 LTS | 长期支持的运行时基线 |
| Windows UI 平台 | Windows App SDK Stable（仅 `Microsoft.WindowsAppSDK.WinUI` 分包） | 提供 WinUI 3；使用稳定通道，不使用 Preview / Experimental API；不引用会带入 AI / ML / Search / Widgets / DWrite 组件的 `Microsoft.WindowsAppSDK` 元包；Release 为自包含 + IL trimming（不使用 Native AOT、关闭 ReadyToRun），依赖 EF 编译模型、JSON 源生成与 `TrimmerRootAssembly` 根化 `DioriteManager.App` / `WinRT.Runtime`，以减小安装包体积 |
| UI 模式 | MVVM | 分离 View、ViewModel 和业务逻辑 |
| MVVM 工具 | CommunityToolkit.Mvvm | ObservableProperty、RelayCommand 等 |
| 设置项卡片 | CommunityToolkit.WinUI.Controls.SettingsControls | 微软 Windows Community Toolkit 的 `SettingsCard`（MIT）；按 Windows 11 设置页的原生布局提供标题、描述、图标、右侧控件、窄宽度换行和无障碍分组；设置页设置行（外部工具、翻译批处理大小、翻译并发数、颜色模式、任务完成时发送系统通知、备份文件、关于）统一使用该控件，各占一张卡片；“LLM 配置”是唯一的手写复合卡片（头行 + 卡内带分隔线的配置列表），不要改回每配置一张 `SettingsCard` |
| 应用架构 | 分层模块化单体 | 保持模块边界，但以单一桌面进程交付 |
| 数据库 | SQLite | 播放列表、视频元数据、任务和模板 |
| ORM | Entity Framework Core SQLite Provider | 数据库对象映射和迁移 |
| 后台通信 | `System.Threading.Channels` | 任务队列与后台工作者之间的异步通信 |
| 并发控制 | `Task`、`async/await`、`SemaphoreSlim` | 控制任务生命周期及不同任务类型的并发数 |
| 外部程序 | `System.Diagnostics.Process` | 启动、监控和终止本机工具 |
| 日志 | `Microsoft.Extensions.Logging` + 文件日志 | 每个任务只有一份运行日志（`logs/jobs/{jobId}.log`），包含全部步骤，不再有步骤日志；下载输出按行追加，终端式回车刷新取每路流最新行并约每 500ms 落盘一次；ANSI CSI 擦除序列在解析与写日志前剔除；日志窗口以等宽不换行、可水平滚动（Shift + 滚轮使用 `ChangeView` 原生动画，每次约 3 行）的方式查看末尾片段，并在任务运行中自动刷新；系统关联打开前解析打包虚拟路径的真实物理路径；日志页无手动刷新按钮，由任务事件自动更新；删除终态任务会同时删除任务日志并清理旧版本同名目录，失败时保留数据库记录可重试；日志筛选 / 搜索尚未实现 |
| 语音转录 | 本机 `faster-whisper-xxl` 1.1.1 + `ProcessRunner` | 模型下拉含 16 个支持项（默认 `large-v3-turbo`），语言可自由输入（默认 `en`，留空自动检测），CUDA、`float16`、`transcribe`、`--sentence`、`silero_v5_fw` VAD、beam 5 / best_of 5 / temperature 0、`--print_progress`、`--output_format srt`、`--beep_off`（关闭工具完成提示音）；默认 `--batched` 可关闭，VAD 可开关；作为统一任务的可选步骤，可在创建时与下载一起开启，由同一任务在下载完成后自动接续；输出先到暂存目录并校验为 SRT，再放到字幕目录 `{Code}.srt`，已存在则跳过；仅对已知 `0xC0000409` + 非空 SRT 容错为有警告成功 |
| 简繁转换 | OpenCC NuGet 包 `0.1.20`（纯 C#，MIT） | 仅用于翻译后处理中的繁体转简体：调用 `OpenCC.OpenCC.Converter("t", "cn")`（字符级简繁 + OpenCC 自带消歧词组，不做地区词汇替换），包内置词典、无原生依赖，固定版本不自动升级；词典源自 BYVoid/OpenCC（Apache-2.0）与 Unicode Unihan 数据，许可说明见 `THIRD-PARTY-NOTICES.md` |
| LLM 字幕翻译 | 本机 `VideoCaptioner` CLI（核实版本 `1.4.4.dev0+g73e9bc8ad.d20261129`）+ `ProcessRunner` | 只调用 `subtitle`，显式关闭优化 / 断句，目标语言固定简体中文（`zh-Hans`），JSON 中间结果；模型、API 地址、翻译批处理大小（5–50）、翻译并发数（1–50）和提示词随任务快照 / 传入，API Key 随配置明文保存在本机设置中并在运行时进入子进程环境。隔离的临时 VideoCaptioner 用户目录避免用户配置、缓存和请求日志污染；空译文按原批次最多返工一次，仍失败回退英文原文并警告；返回时间码与源不同时使用源时间码并警告，不返工。输入 `{Code}.srt`，输出 `{Code}-zh.srt`，不覆盖源字幕或已有目标字幕 |
| LLM 连接检查 | 应用内 `HttpClient` + `ILlmConnectionChecker` | 在 LLM 配置对话框按需请求 OpenAI 兼容 `GET /models`，验证连接并解析模型 ID 供当前对话框临时选择；模型列表不持久化，失败信息不泄露 API Key；这是连接检查专用调用，不替代实际使用 VideoCaptioner 的翻译链路 |
| 统一任务编排 | WinUI 原生 `TabView` + 有序 `JobSteps` 工作流 | “创建任务”用一个对话框的下载 / 转录 / 翻译步骤页一次性设置；“将执行：…”摘要与“创建”按钮共享。创建时原子写入全部所选步骤，前一步成功后自动转交下一步 worker，全部所选步骤成功（或带警告成功）才完成任务，失败 / 取消 / 中断后的后续步骤明确标记未执行。翻译页包含翻译开关、已保存 LLM 配置下拉与“中文字幕后处理”三个开关（自定义文本替换、内置标点清洗、繁体转简体） |
| 应用内通知 | WinUI 原生 `InfoBar` + 顶层覆盖层 | 右上角原生 `InfoBar` 浮层；严重性三档：成功（绿色）/ 中性 Info（蓝色）/ 错误（红色），成功与中性约 4 秒、错误约 6 秒自动关闭，也可手动关闭；带进入（淡入 + 右滑入）与退出（淡出 + 右滑出）过渡并遵守系统动画开关；设置自动保存成功静默，仅设置错误提示；应用内反馈不依赖系统 Toast（任务完成系统通知见下行） |
| 任务完成系统通知 | Windows App SDK 应用通知（`AppNotificationManager` / `AppNotificationBuilder`） | 任务完成 / 失败时通过 Windows 通知中心提醒（默认开启，可在设置关闭）；`Package.appxmanifest` 声明 `toastNotificationActivation` 与 `com:ExeServer`（`----AppNotificationActivated:`）；`App.OnLaunched` 先订阅 `NotificationInvoked` 再 `Register`，点击通知把单实例窗口带到前台，退出时 `Unregister`；发送失败只写 `Debug`，不影响任务结果；注册失败写 `app-error.log`，系统不支持时静默跳过 |
| 任务状态图标 | WinUI `InfoBar` 同源叠层符号 + `ProgressRing` | 完成 / 失败使用与 `InfoBar` 相同的 16 DIP 原生圆底和勾 / 叉符号及严重性主题色；活动状态使用 16 DIP 不确定进度，避免手绘图标与通知不一致 |
| 删除确认 | WinUI 原生 `ContentDialog` + `InfoBar`（Error）+ 基于 `AccentButtonStyle` 的 critical 危险按钮 | 所有删除 / 移除确认使用红色警示条和单一的红色主操作；沿用原生模板、圆角、反色前景；对话框取消按钮保持中性原生样式（基于 `DefaultButtonStyle` 的 `DioriteCancelButtonStyle`，仅原生文本，不添加图标）并取得初始焦点，避免两个填充按钮同时竞争注意力 |
| 设置持久化 | JSON + 450ms 防抖自动保存；LLM API Key 明文保存 | 设置与 LLM 配置（含 API Key）校验后静默写入 `appsettings.json`，仅失败提示；主题立即应用，无保存按钮；LLM 配置通过设置页对话框添加 / 编辑 / 删除，API Key 随配置明文保存且不回显；翻译批处理大小和翻译并发数为全局设置而非配置字段；自定义文本替换词表为全局设置（`TextReplacementRules`，设置页复合卡片管理，原文不可重复、最多 500 条、单条不超过 200 字符），任务创建时与三个后处理开关一起快照；获取到的模型列表只在对话框内存中存在；关于卡片显示图标、版本、版权和“打开 GitHub”（系统默认浏览器） |
| LLM 接入 | VideoCaptioner CLI + `ProcessRunner` + 任务级隔离目录 | 不直接集成供应商 SDK；通过外部 CLI 兼容不同 OpenAI 风格地址与模型，应用负责配置快照、凭据、结构化 JSON 校验、空批次返工 / 英文回退和 SRT 落盘；应用内翻译后处理位于结构化片段与 SRT 渲染之间：自定义替换 → 内置标点清洗 → OpenCC 字符级繁转简，仅处理成功翻译的片段 |
| 单元测试 | xUnit | 核心逻辑、状态机和任务调度测试 |
| 开发环境 | VS Code + .NET SDK | 日常开发，不强制使用 Visual Studio IDE |
| WinUI 命令行工具 | Windows App Development CLI（`winapp`） | 项目模板、构建和命令行开发辅助；注意其仍为 Public Preview |
| 版本控制 | Git + GitHub | 源码、Issue、PR 和版本标签 |
| CI/CD | GitHub Actions（Windows Runner） | 自动构建、测试和生成发布产物 |

### 2.1 版本基线策略

截至文档核对日期：

- `.NET 10` 是 LTS 版本，支持期至 2028 年 11 月。`.NET 11` 是 STS；本项目优先选择 LTS。
- WinUI 3 项目应使用 Windows 专用 TFM，形式为 `net10.0-windows10.0.<Windows SDK API contract version>.0`，不能只写 `net10.0`。具体 Windows SDK targeting version 和最低支持的 Windows 版本是两个独立设置，应在项目骨架创建时依据已安装的稳定 Windows SDK 和最终支持范围确定，并提交到 `.csproj`。
- Windows App SDK 使用 **Stable** 通道。当前核对到的稳定版本为 2.7.2；创建项目时选择当时最新、受支持的稳定补丁版本，并在仓库中固定实际版本。
- `winapp` CLI 目前为 Public Preview。可以用于官方模板、命令行构建和 Agent 工作流，但不得将 Preview CLI 本身视为应用运行时依赖。若 CLI 升级造成项目生成或构建不稳定，应暂时固定已验证版本，或使用官方 MSBuild / `dotnet` 构建路径。
- NuGet 依赖采用兼容 `net10.0` 和所选 Windows App SDK 的稳定版本。不要追逐预览版，也不要无理由自动升级主版本。
- 首次创建可编译项目后，提交 `global.json`（固定 .NET SDK feature band）和 NuGet 锁定配置；具体补丁号以实际安装并通过 CI 验证的版本为准。

版本信息来源：

- [.NET releases and support](https://learn.microsoft.com/dotnet/core/releases-and-support)
- [WinUI 3 overview](https://learn.microsoft.com/windows/apps/winui/)
- [Windows App SDK release channels](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)
- [Windows versions and SDK overview](https://learn.microsoft.com/windows/apps/get-started/versioning-overview)
- [Windows App Development CLI](https://learn.microsoft.com/windows/apps/dev-tools/winapp-cli/)

## 3. 为什么选择这套方案

### 3.1 WinUI 3，而不是 WPF / Qt / Tauri

本项目明确以 Windows 桌面体验为首要目标，并希望采用 Fluent Design。WinUI 3 是微软推荐的新 Windows 桌面原生 UI 框架，使用 XAML，并支持 C#。

WPF 仍然成熟、受支持且生态丰富，是合理的备选；但本项目优先考虑 WinUI 3 与 Windows 11 视觉体系的一致性。Qt 的跨平台和 C++ 能力很强，但不是本项目当前的首要需求。Tauri 适合 Web UI 技术栈，但用户明确希望界面呈现为 Windows 原生桌面应用，因此不作为首选。

### 3.2 C#，而不是用 C++ 重写整个应用

主应用是协调者（orchestrator），主要工作是：

- 调用 yt-dlp、faster-whisper、FFmpeg 和用户配置的脚本；
- 监听外部程序的标准输出、标准错误和退出代码；
- 管理任务队列、取消、超时、重试和恢复；
- 访问 SQLite、管理文件和调用 LLM API；
- 把状态变化传递给 UI。

这些工作与 .NET 的异步编程、进程 API、文件 API、HTTP API 和数据库生态匹配。视频转录和编码的主要计算仍由 faster-whisper / FFmpeg 执行；主应用使用 C# 不会替代或拖慢这些工具的核心计算。

### 3.3 SQLite + 文件系统，而不是用 JSON 保存全部数据

SQLite 负责具有关系、查询和事务需求的结构化数据。JSON 只用于应用设置或可移植配置。视频、字幕、音频和完整任务日志留在文件系统，数据库保存文件路径、元数据和状态。

启用 SQLite WAL 模式以改善读写并发体验，但要记住 SQLite 仍然只有一个同时写入者。数据库写操作应短小、使用事务，并避免多个任务长时间占用写锁。

## 4. 数据存储规则

| 数据 | 存储方式 | 备注 |
|---|---|---|
| 播放列表 | SQLite | 名称、来源 URL、创建时间、最近同步时间等 |
| 视频基础资料 | SQLite | YouTube video ID 为稳定外部标识；按需刷新会保存原始说明、发布日期、完整元数据更新时间和章节（`VideoChapters`） |
| 播放列表中的视频顺序 | SQLite | 通过 PlaylistItem 关联，避免重复保存视频基础资料 |
| 视频条目扩展字段 | SQLite | `PlaylistItem` 保存二位代码 / 是否自定义 / `{custom}` 占位符；活动任务的进度和 ETA 镜像到条目 |
| 下载任务 | SQLite | `DownloadJobs` 保存下载内容、流开关、`KeepIntermediateFiles`（`-k` 保留中间文件）、探测得到的精确 `VideoFormatId` / `AudioFormatId`、状态、进度 / ETA、退出码、错误摘要、日志路径与起止时间；codec / 质量列仅保存探测界面偏好，实际下载不回退旧选择器；输出模板为 `%(id)s/%(title)s.%(ext)s`，只在 `{videoId}` 子目录按标题定位，不保留旧命名回退 |
| 任务步骤与尝试记录 | SQLite | 所有任务不再有 `JobKind`；每个任务在其 `JobSteps` 中按 `Sequence` 原子写入全部所选步骤（Download / Transcribe / Translate），由同一任务行保存聚合状态、转录选项与输出路径，以及翻译配置与后处理快照（名称、API 地址、模型、翻译批处理大小与并发数、目标语言、提示词、三个后处理开关与自定义词表 JSON）和输出路径；API Key 不在任务行。重试新增带递增 `AttemptNumber`、`RetryOfJobId` 的新任务行并重建原步骤类型和翻译快照；步骤只用于执行编排与状态摘要，不再有步骤日志路径。迁移 `CleanupLegacyJobModel` 把旧单步骤任务补成一步任务，并删除 `DownloadJobs.Kind`、`JobSteps.LogPath`；迁移 `AddTranslationWorkflowOptions` 增加翻译快照与输出列；迁移 `AddTranslationPostProcessingOptions` 增加三个后处理开关与词表快照列（旧任务默认关闭）；独立 JobAttempt / 通用事件总线仍为规划项 |
| 模板文本 | SQLite（仅播放列表字段） | 简介文本模板与 LLM 翻译提示词直接保存在 `Playlist.DescriptionTemplate` / `TranslationPromptTemplate`；不设独立模板库、套用关系或 `Templates` 表。迁移会删除遗留表，保留播放列表文本与占位符渲染 |
| 普通应用偏好设置 | JSON | 位于用户 LocalAppData 下的应用配置目录；修改后自动校验并保存 |
| 数据版本 | SQLite | `AppDataStates.DataVersion` 记录本地数据格式版本；`AppDataUpgradeService` 在 EF 迁移后逐版本升级，高于当前应用版本时拒绝加载 |
| 备份文件 | ZIP 单文件 | `.dioritebackup` 内包含 `backup.json`、可选的播放列表缩略图 `thumbnails/` 与可选的所选播放列表终态任务日志 `logs/jobs/{jobId}.log`（不打包整个 logs 目录）；清单记录格式 / 数据版本与缩略图条目，导入前完整预检真实冲突，只恢复清单中任务对应的日志（旧备份中的无关日志条目校验后忽略），无引用的孤立视频记录可被备份记录替换；遇到同名或同 ID 播放列表时返回冲突列表并询问用户是否覆盖，确认后在同一事务内替换这些本地播放列表及其任务日志；导入后缩略图路径和任务日志路径重新映射到当前应用数据目录 |
| API 密钥 | 本机 `appsettings.json` 中的 LLM 配置字段（明文，不加密） | 按维护者要求不使用 Windows 凭据管理器；不得写入源码、SQLite、日志、任务参数、备份或 Git；仅在启动 VideoCaptioner 子进程时注入环境变量并在写入日志前脱敏 |
| 视频、音频、字幕 | 文件系统 | 用户可配置工作目录 |
| 完整任务日志 | 文件系统 | 每个任务只有一份完整日志文件；数据库只存路径和摘要。日志页删除终态任务时删除任务日志并清理旧版本同名目录；查看器通过共享读取获取末尾片段，运行中按约 0.7 秒刷新 |

建议数据目录（最终名称可调整）：

```text
%LOCALAPPDATA%/DioriteManager/
├── appsettings.json
├── database/
│   └── diorite-manager.db
├── logs/
│   ├── app-error.log
│   └── jobs/
│       └── {jobId:N}.log
└── cache/
    └── thumbnails/
```

用户指定的工作目录应独立于应用数据目录，例如 `D:\Videos\`，并由用户在设置中配置。

当前工作集：步骤队列按工具类别拆分，下载队列是容量 64 的有界 `Channel<Guid>`，应用进程内 2 个 worker；转录队列是容量 16 的有界 `Channel<Guid>`，1 个 worker；翻译队列是容量 16 的有界 `Channel<Guid>`，1 个 worker，互不占用。任意前一步骤成功并提交后，同一 job id 自动放入下一步骤队列，任务保持 `Running`；全部所选步骤成功或带警告成功才 `Completed`，失败 / 取消 / 中断的未开始后续步骤 `Skipped`。进度数据库写入节流约 250ms，多流下载的进度保持单调不回退；转录与翻译不伪造百分比。完整 stdout / stderr 只记录在每任务一个日志文件中，数据库只保存路径和摘要；任务日志按阶段追加 `Stage completed: …` / `Next step: …`，翻译输出行写入前做密钥脱敏。每个实际工具阶段持有独立的联动 `CancellationTokenSource`：取消走 `Running → CancelRequested → Cancelled` 并终止进程树，排队中取消直接变 `Cancelled`，停在阶段之间的任务可立即收尾；重试仅接受 `Failed` / `Cancelled` / `Interrupted`，插入新的任务尝试行并重建原步骤类型 / 翻译快照后再入首个阶段队列。启动时对中断下载任务做轻量候选输出 / `.part` 检查并记录备注，不自动判定成功；中断发生在转录或翻译阶段只提示字幕未确认并允许重试，不自动续跑。

## 5. 外部工具集成约定

主应用通过统一的进程执行抽象调用外部工具。初期至少预留以下 Adapter：

- `YtDlpAdapter` / `YtDlpDownloader`：分别解析播放列表信息 / 下载视频并解析进度与输出文件。
- `FasterWhisperAdapter`：调用本机 faster-whisper CLI 或用户指定的启动脚本。
- `FfmpegAdapter`：可选的媒体探测、音视频转换和处理。
- `ScriptAdapter`：执行用户明确配置并信任的 PowerShell / Python / BAT 脚本。
- `VideoCaptionerExecutor`：调用本机 VideoCaptioner CLI 的 LLM 字幕翻译，使用 JSON 结构化结果和任务级隔离目录。

每个 Adapter 负责把具体工具的参数、输出格式、进度格式和退出代码转换成应用内部统一的事件和结果；UI 不应直接解析 yt-dlp 或 faster-whisper 的原始输出。

当前已落地 yt-dlp 相关的 `YtDlpAdapter`（播放列表 JSON、可用格式探测、单个视频完整元数据探测）、`YtDlpDownloader`（下载参数、进度行、输出类别检查）、`DownloadOutputInspector`、`FasterWhisperAdapter`（转录参数、输出 SRT 校验、已知崩溃退出容错）、`VideoCaptionerExecutor` / `SubtitleTranslationPipeline` / `SubtitleTranslationService`（翻译参数、隔离执行、JSON 校验、空批次单次返工、英文回退、源时间码优先和暂存 SRT）与 `SrtParser` / `SubtitleSrtWriter`（字幕结构校验 / 规范化与 SRT 写入，不提供应用内字幕预览）；其余 Adapter 是预留。`VideoMetadataService` 按需调用元数据探测，保存原始说明、发布日期、章节，并支持视频简介模板渲染。创建任务时先解析真实 `formats` 的 codec 家族、分辨率 / fps、码率、容器及 `filesize` / `filesize_approx` 下载大小，质量下拉仅展示分辨率 / 码率 / 下载大小（不显示容器扩展名与 format_id）；再由用户选择并持久化精确 `format_id`，下载用这些 id 组装 `-f <videoId>+<audioId>`，可选 `-k` 保留合并前中间文件。yt-dlp 的音视频合并、缩略图转 PNG 等后处理由 yt-dlp 自身完成，Diorite Manager 不直接调用或配置 FFmpeg；faster-whisper-xxl 与 VideoCaptioner 自带的运行依赖由各自工具负责。未来仅在应用自身需要直接处理媒体时再引入 `FfmpegAdapter` 与路径设置。

进程执行必须遵循：

1. 使用明确的可执行文件路径和参数列表（例如 `ProcessStartInfo.ArgumentList`），避免拼接一整条 shell 命令。
2. 默认 `UseShellExecute = false`，通过独立参数传递输入。
3. 同时异步读取 stdout 与 stderr，避免管道缓冲区填满造成死锁。
4. 记录退出代码、运行时间和错误摘要。
5. 设置取消令牌、超时和进程树终止策略。
6. 对可配置工具提供路径检查、版本检查和“测试工具”功能。
7. 不假定所有工具都提供相同格式的进度；每个 Adapter 单独实现并测试解析逻辑。
8. 不把超大输出或完整字幕正文直接写入 UI 绑定属性；使用日志文件和适当的分页 / 摘要。
9. 需要实时进度时，通过 `ProcessRunner` 的逐行回调重载向 Adapter 提供输出行；完整 stdout / stderr 仍受长度上限约束，供日志和结果检查使用。

## 6. 明确不引入的技术

在没有明确需求和评估前，不引入：

- PostgreSQL / MySQL：单机桌面场景由 SQLite 满足。
- Redis：不需要分布式缓存或分布式队列。
- Docker：本机直接调用 Windows 程序更简单。
- 微服务：本项目采用单机模块化单体。
- Electron：当前 UI 目标是 WinUI 3。
- 独立 Python Web 后端：已有 Python 工具通过进程方式调用即可。
- 分布式任务调度器：当前不需要跨机器运行任务。
- 大型可视化工作流引擎：第一版先做可预测的预设步骤流程。

## 7. 尚未最终决定的事项

以下事项应通过原型和用户体验测试决定，不允许 Agent 擅自假定：

1. **打包方式**：MSIX、未打包桌面应用或两者兼容。需验证外部工具路径、工作目录权限、安装 / 更新体验和依赖部署。
2. **窗口关闭时的行为**：退出时提示、取消运行任务，还是最小化到托盘继续运行。
3. **应用支持的最低 Windows 版本（已初步确定）**：当前设定为 `10.0.19041.0`（Windows 10 2004 及以上），并兼容 Windows 11。具体视觉效果（如 Mica）在不支持的系统版本上自动降级。
4. **字幕工作流的自动化程度**：下载 → 转录 → 翻译已改为在“创建任务”里一次性选择并按固定流水线自动串联；转录也可单独或针对已有本地媒体执行，翻译可针对已有英文字幕单独执行。更自由的步骤组合 / DAG 与其他目标语言仍是后续事项；翻译字幕的中文字幕后处理（自定义替换、内置标点清洗、繁转简）已落地。
5. **LLM 服务和模型**：由用户在设置中添加和管理多个 VideoCaptioner 配置（API 地址、模型与独立 API Key），翻译批处理大小和翻译并发数作为独立全局设置；配置对话框可检查 `/models` 连接并临时列出模型，翻译任务只选择配置；播放列表保存翻译提示词，任务创建时快照全局参数。不要把单一供应商、模型或密钥硬编码进应用。
6. **备份体验**：当前只支持手动导出 / 导入单文件；自动备份频率和工作文件清理策略仍待定。

已确认项：faster-whisper-xxl 使用本机 1.1.1 的实际 CLI；模型（默认 `large-v3-turbo`，下拉 16 项）与语言（默认 `en`，留空自动检测）由用户选择，CUDA / float16 / `--batched` / VAD 等其他参数及 `0xC0000409` 容错按用户旧工作流与 `--help` 输出固定，详见 `ARCHITECTURE.md` 9.1。翻译使用本机核实的 VideoCaptioner CLI，只启用 LLM 翻译并关闭其优化 / 断句，目标固定简体中文，`--format json` 作为结构化结果；翻译批处理大小 5–50、翻译并发数 1–50 为全局设置，详见 `ARCHITECTURE.md` 9.2。转录 / 翻译进度文本不解析为百分比，因此 UI 使用不确定动画，不猜测数值。

## 8. 官方参考

- [WinUI 3](https://learn.microsoft.com/windows/apps/winui/)
- [NavigationView](https://learn.microsoft.com/windows/apps/develop/ui/controls/navigationview)
- [Title bar control](https://learn.microsoft.com/windows/apps/develop/ui/controls/title-bar)
- [Title bar design](https://learn.microsoft.com/windows/apps/design/basics/titlebar-design)
- [Windows App SDK release channels](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)
- [Windows versions and SDK overview](https://learn.microsoft.com/windows/apps/get-started/versioning-overview)
- [.NET releases and support](https://learn.microsoft.com/dotnet/core/releases-and-support)
- [Windows App Development CLI](https://learn.microsoft.com/windows/apps/dev-tools/winapp-cli/)
- [Entity Framework Core SQLite provider](https://learn.microsoft.com/ef/core/providers/sqlite/)
- [SQLite Write-Ahead Logging](https://sqlite.org/wal.html)
- [System.Diagnostics.Process](https://learn.microsoft.com/dotnet/api/system.diagnostics.process)
