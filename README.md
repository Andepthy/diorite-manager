# Diorite Manager

本地优先的 Windows 视频工作流管理器（WinUI 3 + .NET 10）。同步 YouTube 播放列表，按需下载视频，转录英文字幕并翻译为简体中文，再按模板生成视频简介复制到剪贴板；数据全部保存在本机。

设计与协作文档：[AGENTS.md](AGENTS.md) · [ARCHITECTURE.md](ARCHITECTURE.md) · [TECH_STACK.md](TECH_STACK.md)

## 功能概览

- **播放列表**：创建、编辑、删除；同步 YouTube 视频与封面；大图标 / 列表视图切换。
- **视频行**：复制模板简介与视频信息、章节时间戳、打开视频 / 字幕、自定义代码与占位符、手动状态、创建任务。
- **任务**：下载 → 转录 → 翻译可任意组合；独立有界队列、进度与剩余时间、取消、重试、启动恢复。
- **日志**：任务卡片、实时日志窗口、按任务删除日志。
- **设置**：外部工具路径、LLM 配置、翻译批处理大小与并发数、颜色模式、备份导出 / 导入、关于。

## 环境要求

- Windows 10（`10.0.19041.0` / 2004 及以上）或 Windows 11（Mica 在不支持的系统上自动降级）
- .NET SDK `10.0.405`（由 `global.json` 固定 feature band）
- Windows SDK `10.0.26100.0`
- 启用 Windows Developer Mode
- `winapp` CLI（WinApp CLI，用于本地启动调试打包应用；仅执行还原 / 构建 / 测试时可不装）
- 可选：VideoCaptioner（仅 LLM 字幕翻译步骤使用；可在设置中指定位置，或将其加入 PATH）

## 本地构建与运行（WinUI 3 打包应用）

Diorite Manager 是 MSIX 打包（package identity）应用，不是普通桌面 exe。`dotnet build` 只编译文件；本地启动必须通过 `winapp` CLI 以“开发模式注册包 + 按 AUMID 启动”的方式运行。不要使用 `dotnet run`，也不要直接双击或运行 `bin\...\DioriteManager.App.exe`（裸 exe 没有包标识，无法正常启动）。

```powershell
Set-Location C:\Projects\diorite-manager

# 1) 还原 + 编译检查（必须 0 错误）
dotnet restore DioriteManager.sln
dotnet build DioriteManager.sln --no-restore

# 2) 测试（提交前必跑）
dotnet test DioriteManager.sln --no-build

# 3) 构建 + 重新生成 AppX 布局 + 开发模式注册 + 启动（一步完成）
#    必须显式指定 -p:Platform=x64，漏掉会生成缺少运行时文件的布局
winapp run src\DioriteManager.App\DioriteManager.App.csproj -p:Platform=x64 --no-restore --devtools off --detach
```

自动化 / 命令行场景必须带 `--devtools off --detach`，否则 `winapp run` 会等待应用退出并启用 DevTools，命令不会返回。`winapp` 不在 PATH 时改用绝对路径 `& "$env:LOCALAPPDATA\Microsoft\WindowsApps\winapp.exe" run ...`。

只部署并更新 AppX、不启动；已部署后仅启动（不重新构建）：

```powershell
winapp run src\DioriteManager.App\DioriteManager.App.csproj -p:Platform=x64 --no-restore --no-launch
$pfn = (Get-AppxPackage DioriteManager.App).PackageFamilyName
explorer.exe "shell:AppsFolder\$pfn!App"
```

自检：

```powershell
Get-AppxPackage DioriteManager.App | Select-Object Name, Version, Status, IsDevelopmentMode  # 期望 Ok / True
Get-Process DioriteManager.App -ErrorAction SilentlyContinue                               # 期望存在进程
```

常见现象：

| 现象 | 原因与处理 |
|---|---|
| 编译成功但界面没变化 | 没走 `winapp run`：本机已注册的包运行的是 `bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\AppX\` 下的 loose 布局副本，`dotnet build` 只更新 `win-x64\` 根目录的程序集。关闭正在运行的单实例应用后重新执行 `winapp run` |
| 直接运行 `bin\...\DioriteManager.App.exe` 报错 | 正常。打包应用需要包标识与 `winapp` 注册，改用 `winapp run` |
| `winapp` 不是内部或外部命令 | 用绝对路径 `& "$env:LOCALAPPDATA\Microsoft\WindowsApps\winapp.exe" ...` |
| 命令一直不返回 | 缺少 `--detach`（或 `--no-launch`） |
| 改了代码再启动仍没有变化，或没有出现新窗口 | 应用是单实例的，再次启动只会激活旧窗口；先关闭正在运行的 `DioriteManager.App` 进程，再重新执行 `winapp run` |
| 项目文件不存在 / MSB1009 | 当前目录不对，先 `Set-Location C:\Projects\diorite-manager` |

本地调试只使用开发模式 loose 注册，不需要也不应该生成 / 签名 MSIX，不需要证书，不要运行 `eng\ci\Build-Release.ps1`。

`winapp run` 会更新开发模式注册的包（包名 `DioriteManager.App`）；应用数据位于 `%LOCALAPPDATA%\DioriteManager`，不要删除，也不要给 `winapp run` 加 `--clean`。

## 行为说明

控件模板、图标字形、队列实现、迁移名等实现细节见 [ARCHITECTURE.md](ARCHITECTURE.md)；本节只列用户可见行为与约定。

### 播放列表与同步

- 创建 / 编辑必填 YouTube URL；旧数据中已存在的空 URL 可读取，重新保存前必须补齐。工作文件夹、字幕文件夹、简介模板和 LLM 翻译提示词可选。模板只保存在播放列表自身，没有独立模板库。
- 简介模板占位符：`{title}`、`{url}`、`{date}`（`yyyy-MM-dd`）、`{custom}`（留空时替换为空字符串）；未知花括号文本原样保留。模板引用但缺失 `{title}`、`{url}` 或 `{date}` 时报错，不复制半成品。翻译提示词为空时不传自定义提示词。
- 同步使用 yt-dlp `--flat-playlist` 获取元数据与封面，按平台与视频 ID 去重追加；已有视频与条目状态保留。打开或同步后自动在后台预取缺失的原始说明、发布日期与章节；“重新获取数据”用于强制刷新和失败后备，刷新期间该行显示进度。自动补全成功时静默更新，失败时显示错误通知。
- 启动默认进入“所有播放列表”，默认大图标视图：卡片显示封面（缺失时为“暂无封面”占位）、名称和视频数徽标，长名称单行省略并通过 tooltip 显示全文；可切换列表视图，视图选择不跨重启持久化。空列表显示空态与“新建播放列表”入口。
- 侧栏展开时，“播放列表”分组标题即主页入口，组内只有“新建播放列表”和动态播放列表子项；侧栏收为紧凑图标栏时，点击分组只在图标旁弹出原生菜单（含“所有播放列表”入口）。从设置 / 日志返回先前选中的播放列表时恢复其内容。

### 视频行

- 行尾“…”与整行右键（含空白区域）打开同一菜单：创建任务、复制…、编辑元数据、更改状态为（已完成 / 未下载）、重新获取数据、打开…、从播放列表移除。
- 二位代码默认自动编号，可在“编辑元数据”中自定义并设置 `{custom}` 占位符；自动代码在自定义数字代码之后顺延。
- “复制…”可复制 URL、标题、原始说明、模板生成的简介和章节时间戳。剪贴板被其他进程短暂占用时自动重试，仍失败则显示异常类型 / HRESULT 原因；数据缺失或模板不完整时给出提示，不复制半成品。
- “打开…”四项始终显示且不禁用：视频、原始说明、英文字幕、中文字幕，交给 Windows 默认关联程序。视频与原始说明只在 `WorkingDirectory\{videoId}\` 子目录中按 yt-dlp 清理后的标题匹配（规则与 `--windows-filenames` 一致），不查找工作文件夹根目录，也没有 `标题 [videoId].ext` 回退；`.f137` 等保留的中间流文件不计入最终输出。字幕在字幕文件夹根目录使用固定文件名：英文 `xx.srt`、中文 `xx-zh.srt`（`xx` 为视频二位代码）。命中多个候选项时打开该视频子目录；找不到时只提示“未找到…”。
- “已完成 / 未下载”可手动设置；存在活动任务时禁止改状态或移除条目。移除条目或删除播放列表只删除数据库记录（级联相关任务记录），不删除磁盘上的视频、缩略图、字幕或日志；确认对话框会说明保留磁盘文件。

### 创建任务

- 对话框分“下载 / 转录 / 翻译”三页，共用一个“创建”按钮和底部“将执行：…”摘要。下载选项全关时跳过下载；打开“转录视频为字幕”才加入转录（VAD、batched 仅在开启后可编辑）；翻译默认关闭，开启后选择设置中已保存且带 API Key 的 LLM 配置。目标 `{Code}-zh.srt` 已存在时翻译开关禁用并提示不会覆盖；只翻译不转录时要求已有 `{Code}.srt`。
- 下载内容可选视频、缩略图、说明；“保留中间文件”（yt-dlp `-k`）仅在开启“下载视频”时可操作，保留的分离流中间文件留在视频子目录，但不计入最终输出，也不会被打开或转录。
- 下载格式在打开对话框时通过 yt-dlp 实时探测，不预置 codec / 质量枚举：只列出该视频实际存在的视频 / 音频 codec；质量选项只显示分辨率 / fps、码率与下载大小（优先 `filesize`，否则 `filesize_approx` 显示约值，都缺失时显示“大小未知”），不显示容器扩展名与 format_id。下载使用精确的 `-f <视频 format_id>+<音频 format_id>`（单流时为单个 id）。音视频合并、缩略图转换等后处理由 yt-dlp 完成，应用不直接调用或配置 FFmpeg。
- 下载输出模板为 `%(id)s/%(title)s.%(ext)s`：媒体、缩略图与说明统一写入 `WorkingDirectory\{videoId}\`，文件名使用 `--windows-filenames` 清理后的标题，不含 `[videoId]` 后缀。

### 转录

- 使用本机 faster-whisper-xxl。模型默认 `large-v3-turbo`，可选 large / medium / small / base / tiny / distil 共 16 项；语言可填代码或英文名，留空自动检测。其余默认参数：CUDA、`float16`、`transcribe`、`--sentence`、`silero_v5_fw` VAD、beam 5 / best_of 5 / temperature 0、condition_on_previous_text true；VAD 过滤可选，`--batched` 默认开启。
- 源文件只在 `WorkingDirectory\{videoId}\` 子目录中按清理后的标题匹配（支持 `.mkv`、`.mp4`、`.webm`、`.mov`、`.m4v`、`.avi` 与常见音频格式），多个候选取最后修改时间最新者；必须先配置工作文件夹和字幕文件夹；目标为 `SubtitleDirectory\{代码}.srt`。开启“下载视频”时使用下载完成后的新媒体，否则使用已有本地媒体。
- 转录结果先写入临时暂存目录：结束时间等于开始时间的字幕块在不早于 0 且不与相邻字幕重叠的前提下，向前或向后延长 0.1s，否则丢弃，全部丢弃判失败；规范化后的 SRT 再经非空、序号递增、时间码和正文校验后才移动到目标路径。目标已存在时跳过转录并记为成功；取消、失败或畸形 SRT 不会留下不完整的正式字幕。
- 已知退出异常 `0xC0000409` 只在非空 SRT 已生成时记为带警告成功（`SucceededWithWarning`），其他非零退出码仍判失败。任务卡显示不确定进度，不伪造百分比；`--print_progress` 原始输出实时写入任务日志。应用内不提供字幕预览界面，转录结果交给系统默认关联的字幕编辑器。

### 翻译

- 使用本机 VideoCaptioner 的 `subtitle` 命令，只启用 LLM 翻译并关闭其优化、断句和合成功能。输入为字幕文件夹中的 `{Code}.srt`，输出为仅含简体中文译文的 `{Code}-zh.srt`；不覆盖原始英文字幕和已有中文字幕。
- 每个翻译任务在创建时快照所选 LLM 配置（名称、API 地址、模型）、全局翻译批处理大小 / 并发数和播放列表的翻译提示词，重试沿用快照；API Key 每次从本机设置中该配置读取，不进入命令行、任务记录、数据库、备份或日志。
- VideoCaptioner 以 `--format json` 返回逐条结果，应用校验序号、原文、译文与时间码后自行写入 SRT；返回时间码与源字幕不一致时直接使用源字幕时间码并给出警告，不返工。某批次返回空译文时只对该批返工一次，仍未成功的条目回退为英文原文，步骤记为带警告成功并在任务卡显示警告。进程失败、认证失败或结果无法解析按翻译失败处理，不写入目标字幕。
- 翻译使用独立暂存目录和隔离的 VideoCaptioner 用户配置目录，任务结束清理；支持取消、超时、终止进程树、stdout / stderr 并行写入任务日志和密钥脱敏。

### 队列、取消与重试

- 下载（2 个并发 yt-dlp worker）、转录（容量 16 / 1 worker）、翻译（容量 16 / 1 worker）各自使用独立有界队列；前一步成功后同一任务保持 `Running` 并自动交接，全部所选步骤成功（或带警告成功）后才标记完成；失败或取消时后续未执行步骤标记为“未执行”（`Skipped`）。
- 运行中的任务可取消（终止进程树并进入 Cancelled）；失败、已取消、已中断的任务可重试。每次重试创建新任务记录，`AttemptNumber` 递增并通过 `RetryOfJobId` 指向原任务，旧尝试不会被覆盖；取消 / 中断后的候选文件不会被自动判定为完整成功。
- 启动恢复把遗留的运行中任务标记为 `Interrupted` 并检查候选 / 部分文件，同时重新排队遗留的排队中任务。

### 任务日志

- 每次任务尝试（包含重试）只有一份日志 `logs/jobs/{jobId}.log`，按步骤顺序写入各阶段输出以及 `Stage: …` / `Next step: …` 交接标记。stdout / stderr 带 `[stdout]` / `[stderr]` 前缀追加；终端回车式进度（如 yt-dlp `[download] 81.8% ...`）按每路流取最新一行，首个更新立即落盘，之后最多约每 500ms 落盘一次，进程结束提交剩余状态；ANSI CSI 擦除序列（如 `ESC[K`）在解析与写日志前剔除。单个任务的流式输出上限为 2,000,000 字符，超出后写入 `output truncated` 标记并继续排空进程输出。
- 日志页以任务卡片展示视频标题、步骤摘要、创建时间、状态图标、进度 / 剩余时间（ETA）与错误摘要，操作有“查看日志”“删除”“取消”“重试”；页面没有手动刷新按钮，事件到达时自动更新。空态为“还没有日志 / 任务运行后在这里查看日志”。
- 任务卡“删除”仅在任务结束后可用，需在红色警示对话框中确认：删除任务与步骤记录及磁盘日志 `logs/jobs/{jobId}.log`（并清理旧版同名 jobId 目录），不删除视频、字幕，也不更改下载状态。日志文件被占用导致失败时保留记录并提示原因，可稍后重试；重复删除不存在的日志按成功处理。
- 日志窗口使用 Consolas 等宽字体、不自动换行、可水平滚动，`Shift + 滚轮`每次约移动 3 行高度并累计；打开时显示末尾最多 200,000 个字符并提示截断。活动任务约每 0.7 秒检查追加内容，位于底部时自动跟随，向上滚动后不强制拉回；日志缺失或读取失败在窗口内显示错误，“打开文件”交给默认关联程序，失败时保留窗口并显示原因（打包应用的 LocalAppData 虚拟重定向会先解析为最终物理路径）。

### 设置

- 外部工具路径（yt-dlp、faster-whisper-xxl、VideoCaptioner）留空时从 PATH 调用；路径输入框悬停显示完整路径；无效路径只在字段下显示错误，不覆盖已保存配置。
- 修改约 450ms 防抖后自动校验并保存到 `appsettings.json`：有效修改静默保存，仅校验 / 保存错误发出通知。颜色模式（系统默认 / 浅色 / 深色）选择后立即应用。
- LLM 配置可添加、编辑、删除，保存名称、API 地址、模型和 API Key。名称不能重复；API 地址必须是绝对 http / https 地址，不能内嵌凭据、查询参数或片段。API Key 按既定要求明文保存在本机设置文件中，不使用 Windows 凭据管理器、不加密、界面不回显。“检查 LLM 连接”使用当前输入（编辑时密钥留空则使用已保存密钥）请求 OpenAI 兼容的 `/models` 接口，成功后列出模型供本次选择（仅存于内存，不持久化），选定后只把模型名保存到配置。
- 翻译批处理大小（5–50，每次请求合并翻译的字幕片段数）与翻译并发数（1–50，同时发送的翻译请求数）是独立于配置的全局翻译设置；设置页设置行统一使用 CommunityToolkit `SettingsCard`（“LLM 配置”为卡内嵌配置列表的复合卡片）。
- 备份与恢复：将所选播放列表导出为单个 `.dioritebackup`（ZIP 容器），可选包括全部日志。备份包含 `backup.json`（格式 / 数据版本、播放列表字段、条目、视频、章节、终态任务与步骤、缩略图条目）、`thumbnails/{playlistId}.{ext}` 与可选的 `logs/`。导入前完整预检播放列表名称 / ID、视频与平台标识、章节、条目、任务、步骤、日志路径以及缩略图声明的对应关系与重复项，任何真实冲突都会放弃整个导入且不修改现有数据或日志；仍被播放列表或任务引用的视频才视为冲突，无引用的孤立视频记录可被备份中的记录替换。导入后缩略图与日志路径重映射到当前应用数据目录；来自更高数据版本的备份被拒绝。
- 关于区显示应用图标、版本（读取程序集版本）、版权文字和“打开 GitHub”按钮（系统默认浏览器）。

### 界面与数据

- 界面为简体中文；应用包 `DefaultLanguage=zh-CN` 使 WinUI 对页面与弹出菜单统一回退 Microsoft YaHei UI，不要改回 `en-US` 或逐控件硬编码字体族。
- 启动期间显示纯色背景与居中不确定 `ProgressRing` 并隐藏主导航，直到数据库、播放列表摘要、设置和任务队列恢复全部完成；初始化失败时结束加载并显示具体错误。
- 应用单实例：再次从正常入口启动只激活已有主窗口（最小化时恢复），第二个进程在创建窗口、服务与数据库之前退出。
- 主导航为 WinUI 原生 `TitleBar` + `NavigationView`：标题栏 32 DIP，仅含应用图标、标题、窗口按钮和面板开关；宽布局（≥1008 DIP）展开侧栏，窗口变窄自动收为 48 DIP 图标栏，最小窗口宽度 960 DIP。标题栏按钮颜色随 `ActualTheme` 同步。
- 通知浮在窗口右上角：成功 / 信息约 4 秒、错误约 6 秒后自动消失，均可手动关闭。深色内容画布使用 base surface，卡片使用 `CardBackgroundFillColorDefaultBrush` 叠层。
- 对话框保持原生 `ContentDialog` 按钮模板与圆角；“取消”为中性样式，不额外加图标。删除 / 移除确认统一使用 `DestructiveConfirmationDialog`：红色主操作（基于 `AccentButtonStyle`）、中性取消按钮，默认焦点在取消。表单对话框为滚动条预留右侧留白，小窗口下仍显示底部主操作与“将执行”摘要；点击非交互空白处清除文本框焦点。
- 空态（“还没有播放列表”“还没有日志”）统一使用 64×64 圆角图标容器与相同的标题、说明排版。设置页标题固定在滚动区外，设置页与日志列表的内容列宽度自适应并上限 1000 DIP。列表按稳定 ID 增量更新，只更新变化的字段与容器；任务进度更新不会触发整页加载遮罩或全部日志卡片重绘。
- 本地数据位于 `%LOCALAPPDATA%\DioriteManager`（`appsettings.json`、`database/`、`cache/thumbnails/`、`logs/jobs/{jobId}.log`）。数据库格式版本记录在 `AppDataStates.DataVersion`，`AppDataUpgradeService` 在 EF 迁移后、业务加载前按版本顺序升级；数据版本高于当前应用时拒绝启动加载。

## 项目结构

```text
DioriteManager.sln
global.json
dotnet-tools.json
Directory.Build.props
Directory.Packages.props
src/
  DioriteManager.App/              # WinUI 3 UI / MVVM 组合根
  DioriteManager.Core/             # 核心领域模型、验证与接口（无外部依赖）
  DioriteManager.Application/      # 应用服务与抽象接口（仅依赖 Core）
  DioriteManager.Infrastructure/   # EF Core SQLite 与持久化迁移（依赖 Core / Application）
tests/
  DioriteManager.Core.Tests/
  DioriteManager.Application.Tests/
  DioriteManager.Infrastructure.Tests/
  DioriteManager.FakeProcess/        # ProcessRunner / yt-dlp 测试用替身可执行程序
```

## 常用命令

```powershell
dotnet restore DioriteManager.sln
dotnet build DioriteManager.sln --no-restore
dotnet test DioriteManager.sln --no-build
```

指定平台构建 WinUI 3 应用（解决方案中 `Any CPU` 已映射到 `x64`）：

```powershell
dotnet build DioriteManager.sln -p:Platform=x64 --no-restore
```

Release 发布构建是 .NET 自包含并保留 ReadyToRun，但禁用 IL trimming。WinUI 3、EF Core 与 CommunityToolkit 依赖反射所需的元数据，开启 trimming 会导致安装包启动即崩溃；请勿为追求体积重新开启 `PublishTrimmed`。

本地运行打包应用（界面 / 运行时验证）必须使用 `winapp run`，完整流程、自检与常见现象见上文“本地构建与运行（WinUI 3 打包应用）”。

还原本地 EF Core 工具并管理数据库迁移：

```powershell
dotnet tool restore
dotnet ef migrations add <MigrationName> --project src/DioriteManager.Infrastructure/DioriteManager.Infrastructure.csproj --startup-project src/DioriteManager.Infrastructure/DioriteManager.Infrastructure.csproj --output-dir Persistence/Migrations
```

## CI 与发布

- `.github/workflows/ci.yml` 在推送到 `main`、针对 `main` 的 Pull Request 或手动触发时，在 `windows-latest` 上还原、构建并运行全部测试。
- `.github/workflows/release.yml` 在推送三段式纯数字标签（如 `1.2.0`）或手动输入已有标签时运行：校验标签、项目版本与清单版本，重新构建和测试，安装固定版本 WinApp CLI `0.9.0`，分别生成并签名 x64 / x86 / ARM64 三个 `.msix` 与测试证书 `.cer`，然后自动创建或更新预发布 Release。Release 只包含 MSIX 安装包与证书 `.cer`，不再生成 ZIP、安装脚本或证书安装器。
- 应用版本、关于文本和标签使用三段式版本号（当前 `1.2.0`）；Windows `Package.appxmanifest` 强制四段数字，因此内部包版本写 `1.2.0.0`；关于文本读取程序集版本，不写死。发布脚本会校验 csproj、清单、`release-notes/<版本>.md` 与标签一致。
- 发布前将简短说明写入 `release-notes/<版本>.md`，并确认仓库 Secrets `MSIX_CERTIFICATE_BASE64`（签名 PFX 的 Base64）与 `MSIX_CERTIFICATE_PASSWORD` 已设置。工作流只读取 Secrets，私钥不会进入仓库或 Release。
- 常规发布只需提交版本号和说明、创建并推送标签；无需在本地打包或上传：

```powershell
git tag 1.2.0
git push origin main 1.2.0
```

发布脚本位于 `eng/ci/Build-Release.ps1`。工作流会核验每个架构 MSIX 的清单、证书与清单发布者一致，并输出安装包与证书的 SHA-256。安装时先在管理员 PowerShell 中用 `Import-Certificate` 将 `DioriteManager-Preview-Test.cer` 导入 `Cert:\LocalMachine\TrustedPeople`（同一台电脑只需一次），再运行 `Add-AppxPackage -Path .\DioriteManager-<版本>-<架构>.msix`；旧版本被这台电脑信任过测试证书即可直接升级。
