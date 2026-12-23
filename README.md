# Diorite Manager

本地优先的 Windows 视频工作流管理器（WinUI 3 + .NET 10）。

设计说明与协作约束请先阅读：

- [AGENTS.md](AGENTS.md)
- [TECH_STACK.md](TECH_STACK.md)
- [ARCHITECTURE.md](ARCHITECTURE.md)

## 当前状态

- 已统一项目命名、解决方案、程序集名、命名空间与文档为 `DioriteManager` 前缀。
- 已配置最低支持 Windows 10（`10.0.19041.0` / 2004 及以上），并兼容 Windows 11（Mica 效果在不支持的系统上自动降级）。
- 已完成 MVP 第一阶段基础能力：核心领域模型（`Playlist` / `Video` / `PlaylistItem`）、EF Core SQLite（WAL 模式 + 初始迁移 `InitialCreate`）、`PlaylistService` CRUD 与校验、Fluent Design 主界面壳与新建/编辑播放列表对话框。
- 已完成实际窗口回归：空状态、空名称校验、创建 / 编辑 / 删除、字段修正后旧错误消失、重启后的 SQLite 持久化，以及最小窗口尺寸下的对话框与列表布局。
- 已完成 YouTube 播放列表只读同步：通过统一 `ProcessRunner` 与 `YtDlpAdapter` 获取视频元数据和播放列表缩略图，按平台与视频 ID 去重并追加新条目；已有视频与条目状态保留。
- 已完成设置页：可选的 yt-dlp 与 faster-whisper-xxl 路径（留空时从 PATH 调用）、系统/浅色/深色颜色模式，以及关于信息；设置会校验并在修改后自动保存，无需单独的保存操作。
- 已完成视频行操作菜单：创建任务、复制内容、编辑元数据、更改状态（已完成 / 未下载）、重新获取数据和从播放列表移除；整行支持右键打开同一菜单，行尾“…”按钮仍然保留。自定义二位代码与 `{custom}` 占位符可持久化，自动代码会在自定义数字代码后顺延。
- 已完成视频简介模板与复制流程：`{title}`、`{url}`、`{date}`、`{custom}` 会按视频实时渲染，视频行“复制…”可复制 URL、标题、原始说明、模板生成的简介和章节时间戳。原始说明、发布日期与章节来自按需执行的“重新获取数据”（统一 `ProcessRunner` / yt-dlp），并持久化到 SQLite；缺失数据或不完整占位符会显示明确提示，不会复制半成品。
- 已完成下载任务链路：创建任务对话框（视频 / 缩略图 / 说明，视频流与音频流的 codec / 质量选项由 yt-dlp 实时探测可用格式后生成）、SQLite 任务与队列、两个并发的应用内 worker、yt-dlp 下载、实时进度 / ETA 和每任务文件日志。
- 已完成取消与重试：运行中的任务可取消（终止进程树并进入 Cancelled），失败 / 已取消 / 已中断任务可重试；每次重试创建新的任务记录、递增尝试次数并通过 RetryOfJobId 关联旧记录，旧尝试不会被覆盖。启动时会把遗留运行中任务标记为 Interrupted，检查候选输出 / 部分文件并重新排队遗留的 Queued 任务。
- 已完成日志界面重做：日志页以任务卡片展示视频标题、实际步骤摘要、创建时间、状态图标、进度 / ETA 与错误摘要；不再在卡片上显示播放列表名或尝试次数，有步骤记录时退出码保留在步骤详情中。保留取消、重试、步骤详情浮层与独立步骤日志入口。卡片菜单的“删除”会删除已经结束的任务及步骤数据库记录，并实际删除其任务日志和步骤日志（含专属日志目录）；不改播放列表状态或下载的视频 / 字幕。删除日志失败时保留数据库记录并提示原因，可关闭占用日志的程序后重试。日志窗口使用等宽字体、不自动换行且可水平滚动，支持 Shift + 滚轮横向滚动，运行中自动刷新，并支持用 Windows 默认关联程序打开非空的日志文件。
- 所有删除 / 移除确认统一使用原生 `ContentDialog` 与原生 `InfoBar` 红色严重性提示；只有主操作按钮基于 WinUI `AccentButtonStyle` 的原生模板、圆角和焦点效果并改用 critical 主题色，取消按钮使用中性的原生 `DefaultButtonStyle`，打开后默认聚焦取消。两者不再同时填充、同时强调。涉及播放列表删除、视频移除、模板删除、任务与日志删除。
- 已统一任务卡片状态图标：完成 / 失败使用与全局 `InfoBar` 通知相同的 WinUI 原生叠层符号（`F136` 圆形底 + `F13E` 勾 / `F13D` 叉），16 DIP，取同一套严重性色和反色前景；状态列保留 20 DIP 布局槽位，活动状态为 16 DIP `ProgressRing`。不再自绘 Border 加小号 FontIcon，避免日志运行中 / 完成瞬间或通知与卡片之间勾的大小、形状和位置不一致。
- 应用已改为单实例：再次从开始菜单或应用入口启动时不会创建第二个窗口，而是激活已有主窗口；最小化的窗口会恢复。第二次启动在创建任何窗口、服务容器和数据库上下文之前被重定向并退出。
- 下载任务的 stdout / stderr 在运行期间按行追加到任务与步骤日志（带 `[stdout]` / `[stderr]` 前缀），结束时追加耗时、输出数量、结束时间和最终状态；不再在结尾重复整段原始输出。单个任务的流式输出最多写入 2,000,000 个字符，超出时写入 `output truncated` 标记并继续排空进程输出，不让日志无限增长。日志查看器读取末尾最多 200,000 个字符并提示截断。
- 已完成主导航壳：使用 WinUI 原生 `TitleBar` + `NavigationView` 重构汉堡菜单与播放列表侧栏。标题栏只保留应用图标、标题、系统窗口按钮和集成在标题栏内的面板开关，采用标准 32 DIP 高度，不放占位文案；设置项使用 `AnimatedSettingsVisualSource` 原生图标动效。展开 / 收起、选中指示、分组箭头由原生控件处理，播放列表显示名称和数量。系统窗口按钮的前景色、悬停前景色与悬停背景色按 WinUI Gallery 的 `TitleBarHelper` 方案随明暗主题显式同步。
- 已完成最新 UI 回归：设置页在最小、默认与宽窗口下自适应铺满内容区；设置修改校验后自动保存（无单独保存按钮，主题立即生效）；成功 / 错误反馈改为右上角临时浮层通知并自动消失；关于信息统一为常规正文样式；交互界面不显示概念图中的注释或“后续添加”文案。
- 已完成本轮交互细节修正：从设置 / 日志返回先前已选中的播放列表会恢复播放列表内容；页面主标题使用 `TitleTextBlockStyle`，设置页各分区之间的间距增大；深色模式内容底色采用 `SolidBackgroundFillColorBaseBrush`，减少大面积浅色卡片造成的发白感。
- 已完成视频行“打开…”：视频 / 视频原始说明 / 英文字幕 / 中文字幕全部按系统默认关联方式打开；文件按平台 videoId 或“播放列表二位代码 + 固定字幕文件名”在根目录定位，不依赖可能被转换过的标题，不按“已完成 / 未下载”状态禁用。命中多个文件时打开所在文件夹，未找到时只显示简短提示。
- 已完成独立模板库：新增“模板库”页面与 SQLite `Templates` 表，可新建 / 编辑 / 删除带名称、类型（简介文本 / 翻译提示词）、正文和创建 / 更新时间戳的模板；编辑播放列表时可从模板库套用到现有简介模板或 LLM 提示词文本框，套用后仍可继续编辑，播放列表保存的是自己的文本快照。
- 已完成独立 JobStep / 步骤级日志：新增 `JobSteps` 表与 EF 迁移；下载任务创建 / 重试时原子写入一条排队中的下载步骤，启动、成功、失败、取消、重试与启动恢复都会与任务状态原子更新；每个实际运行的步骤有独立日志路径。旧的已完成任务保持零步骤，不补造历史；升级前遗留的 Queued 任务真正开始执行时才创建步骤。
- 已进入第二阶段：视频行菜单新增“转录字幕”。转录按用户旧工作流的已验证参数调用本机 faster-whisper-xxl：`large-v3-turbo`、CUDA、`float16`、英语、`transcribe`、`--sentence`、`silero_v5_fw` VAD、beam 5 / best_of 5 / temperature 0 / condition_on_previous_text true，以及可选的 VAD 和默认开启的 `--batched`；关闭批处理后使用 sequential。模型、设备等固定设置和本机 CLI 1.1.1 的可用参数已核对。转录任务有独立的容量 16 有界队列和 1 个 worker，不占用 yt-dlp 下载队列；原始输出按行进入任务 / 步骤日志。
- 转录结果校验为非空、结构有效的 SRT 后，写入字幕文件夹的 `{代码}.srt`（沿用现有英文“打开…”与字幕目录约定），不会覆盖已存在的目标字幕；目标已存在时任务成功并跳过转录。已知退出异常 `0xC0000409` 只有在非空 SRT 已生成时才记作“已完成（有警告）”，其他非零退出码仍失败。应用内不提供字幕预览界面，字幕交给系统默认关联的字幕编辑器；`SrtParser` 只用于转录输出的结构校验。
- 日志筛选 / 搜索尚未实现；LLM 翻译与用户脚本仍属后续阶段。当前转录由视频行菜单对已下载的本地媒体独立发起，尚未自动串在下载任务完成后；下载选择仍使用现有的实时格式探测与用户选择，没有改成旧脚本的自动 1080p60 预设。

## 当前行为约定

- 设置修改约 450ms 防抖后自动写入 `appsettings.json`；无效工具路径只显示字段错误，不覆盖已保存配置；颜色模式选择后立即应用。
- 应用内通知浮在窗口右上角，成功提示约 4 秒、错误提示约 6 秒后自动消失，也可手动关闭。
- 应用只保留一个主实例。验证时第二次从正常应用入口启动后，进程列表仍只有原 PID，窗口标题不变；只有完全退出第一个实例后才能重新冷启动。
- 主导航的宽窗口展开 / 窗口变窄时自动紧凑与覆盖层、播放列表分组展开 / 收起均使用 WinUI 原生 `NavigationView` 行为；标题栏汉堡按钮在浅色、深色和系统主题下随窗口主题切换。
- 界面语言为简体中文：应用包的 `DefaultLanguage` 固定为 `zh-CN`，WinUI 对页面和弹出菜单统一使用简体中文字形回退（Microsoft YaHei UI）；不要把包默认语言改回 `en-US` 或改为硬编码字体族。
- 视频行的“…”按钮与整行右键菜单使用同一 `MenuFlyout`，菜单项、状态和可用性一致；右键落在行的空白区域也会打开菜单。
- “打开…”四个子项始终显示且不禁用。视频与原始说明在播放列表的工作文件夹根目录按 `[videoId]` 文件名后缀定位（例如 `标题 [videoId].mp4`、`标题 [videoId].description`）；标题变化或特殊字符转换不影响匹配。字幕在字幕文件夹根目录使用固定文件名：英文 `xx.srt`，中文 `xx-zh.srt`（`xx` 为视频行的二位代码）。不会扫描子目录；多个候选项就打开对应根文件夹；没有文件时仅显示“未找到…”提示。文件打开使用 Windows 默认关联程序（`.description` 走系统关联），不以下载状态作为前置判断。
- 深色内容画布使用 WinUI 的 base surface，卡片继续使用 `CardBackgroundFillColorDefaultBrush` 叠层；明暗主题切换时标题栏按钮颜色与内容主题同时更新。
- 模板库按模板类型允许同名（简介文本与提示词各可有一个），同一类型下名称不区分大小写唯一；正文按原样保存并保持非空，长度上限与播放列表模板一致（16,000）。套用只复制正文，不会建立后台联动，因此以后修改或删除模板库条目不会悄悄改动已有播放列表文本。
- 新下载任务（包括每次重试的新尝试）分别对应一条 `JobStep`；旧任务不回填步骤。步骤日志写入 `logs/jobs/{jobId}/{stepId}.log`，任务日志仍写入 `logs/jobs/{jobId}.log`。没有步骤的旧任务卡片保持原样；步骤记录随任务级联删除，只有从日志页显式删除任务时才会一并清理磁盘日志，播放列表 / 视频条目的级联删除不清理日志。
- 日志卡片的“删除”仅在任务已经结束时可用；需在红色警示对话框中确认，随后删除数据库中的任务与步骤记录，以及磁盘上的任务日志（`logs/jobs/{jobId}.log`）和整个专属步骤日志目录（`logs/jobs/{jobId}/`）。不会删除下载的视频、字幕，也不更改视频的下载状态。日志文件或目录被占用导致删除失败时，任务与步骤记录会保留并提示原因，可稍后重试；重复删除已不存在的日志按成功处理。点击卡片上的“…”或右键卡片都会打开同一“删除”菜单；“步骤详情”浮层列出步骤状态、退出码、错误摘要和“查看步骤日志”。
- 日志页的“删除”只针对该项任务的日志；从播放列表移除视频或删除播放列表仍按既有行为只删数据库记录（会级联删除对应任务记录），不自动删除磁盘日志，确认对话框会明确说明保留磁盘文件。
- 任务日志窗口使用 Consolas 等宽字体和 `NoWrap`，长行通过水平滚动查看；`Shift + 滚轮`每次按约 3 行日志高度横向移动，并通过 WinUI `ChangeView` 的原生动画逐帧过渡（不关闭动画），连续滚轮会累计目标位置。打开时显示末尾最多 200,000 个字符。活动任务显示“日志会自动更新”，约每 0.7 秒检查一次追加内容；在窗口底部时自动跟随尾部，向上滚动后不会强制拉回。日志缺失或读取失败在窗口内显示错误；“打开文件”交给系统默认关联程序，失败时保留窗口并显示原因。打包应用的 LocalAppData 路径会发生虚拟重定向，`IFileLauncher` 会在交给系统前先用文件句柄解析最终物理路径，避免外部编辑器打开到空文件。
- 对话框按钮使用 WinUI `ContentDialog` 的原生 `DefaultButtonStyle` 和原生圆角，不覆写 `PrimaryButtonStyle` / `CloseButtonStyle`。删除 / 移除确认是例外：统一使用 `DestructiveConfirmationDialog`，其主操作按 `AccentButtonStyle` 原生模板派生，只替换 critical 填充、反色文字及同色的悬停 / 按下状态；取消按钮保持原生 `DefaultButtonStyle`，由对话框在打开后把焦点放到“取消”，避免与红色主操作同时形成强调填充，也避免 Enter 误执行破坏性操作。
- 视频简介模板中 `{date}` 使用 `yyyy-MM-dd`，`{custom}` 留空时替换为空字符串；模板引用但当前缺少 `{title}`、`{url}` 或 `{date}` 时显示错误而不复制部分结果，未知的花括号文本按原样保留。
- 视频同步仍使用轻量的 `--flat-playlist`；只有用户显式选择“重新获取数据”时才获取该视频的完整元数据（原始说明、发布日期、章节等），刷新期间该行显示进度状态。
- yt-dlp 自身负责下载后的音视频合并、缩略图转换等后处理；本应用只传递参数，不直接调用或单独配置 FFmpeg。
- 下载任务的视频 / 音频选项不是硬编码枚举：打开“创建任务”时通过 yt-dlp 查询该视频的真实 formats，再按实际可用 codec / 质量和 format_id 选择；下载时用精确的 `-f <视频 format_id>+<音频 format_id>`（单流时为对应单个 id）。
- 视频的“已完成 / 未下载”可手动设置；存在活动任务时禁止手动改状态或移除条目。移除播放列表条目不会删除磁盘上的视频、缩略图或字幕文件。
- 任务重试不会复用或覆盖旧记录：新任务 AttemptNumber 递增、RetryOfJobId 指向原任务；取消 / 中断后的候选文件不会被自动判定为完整成功。
- 任务日志按行实时落盘不是逐字符刷新；运行中的日志窗口通过共享读取追赶追加内容，文件末尾 UTF-8 字符和追加写入不要求停止下载任务。
- “转录字幕”使用工作文件夹根目录中按 `[videoId]` 匹配的视频 / 音频文件，支持的扩展名包括 `.mkv` / `.mp4` / `.webm` / `.mov` / `.m4v` / `.avi` 与常见音频格式；多个候选时选最后修改时间最新的文件。必须先配置工作文件夹和字幕文件夹；目标字幕路径是 `SubtitleDirectory\{代码}.srt`。
- 转录运行在临时暂存目录中，成功并通过 SRT 结构校验后才移动到目标路径；取消、失败或畸形 SRT 不会留下不完整的正式字幕。v1 采用 faster-whisper 的输出作为进度不确定的活动任务（任务卡显示转圈动画，不伪造百分比）；`--print_progress` 的原始输出仍实时写入任务 / 步骤日志。
- 旧工作流里的“已有 SRT 则跳过”与“0xC0000409 在 SRT 已写入时仅警告”均已保留；不同之处是路径映射到本应用的字幕目录 / 编号，并先写临时目录验证。旧脚本把 SRT 放在视频旁边；本应用不自动搬运旧目录中的 SRT，也不会为旧输出做隐式迁移。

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

## 环境要求

- Windows 10（2004 / Build 19041 及以上）或 Windows 11
- .NET SDK `10.0.405`（由 `global.json` 固定 feature band）
- Windows SDK `10.0.26100.0`
- 启用 Windows Developer Mode
- 可选：`winapp` CLI（用于命令行启动与打包辅助）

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

还原本地 EF Core 工具并管理数据库迁移：

```powershell
dotnet tool restore
dotnet ef migrations add <MigrationName> --project src/DioriteManager.Infrastructure/DioriteManager.Infrastructure.csproj --startup-project src/DioriteManager.Infrastructure/DioriteManager.Infrastructure.csproj --output-dir Persistence/Migrations
```

使用 `winapp` CLI 启动调试运行（请显式指定 `x64`，避免解决方案项目在未指定平台时生成缺少运行时文件的布局）：

```powershell
winapp run src/DioriteManager.App/DioriteManager.App.csproj -p:Platform=x64 --no-restore
```

数据库、设置、缓存与任务日志默认位于 `%LOCALAPPDATA%\DioriteManager`（`appsettings.json`、`database/`、`cache/thumbnails/`、`logs/jobs/{jobId}.log` 以及步骤日志 `logs/jobs/{jobId}/{stepId}.log`）。
