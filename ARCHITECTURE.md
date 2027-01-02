# ARCHITECTURE.md

> 项目：Diorite Manager  
> 文档状态：初始架构设计  
> 目标：为 Agent 和开发者提供一致的模块边界、任务模型和可靠性规则

## 1. 架构目标

应用采用 **分层模块化单体（Modular Monolith）**：一个 Windows 桌面应用进程，内部按职责划分项目和模块。当前不拆分微服务，也不单独部署后台服务。

核心质量目标：

- UI 始终可响应，不被下载、转录、文件读写或网络请求阻塞。
- 多个不同类型任务可以并行运行，并有独立的并发上限。
- 单个外部程序崩溃、网络失败或任务超时不会使整个应用崩溃。
- 任务状态在应用重启后仍可追踪。
- 用户能查看每个任务的日志、退出代码和失败原因。
- 模块可通过接口替换实现，测试不依赖真实 YouTube、GPU 或 LLM 服务。

本架构不承诺“绝不出错”。目标是错误可检测、可隔离、可记录、可恢复，并避免静默丢失数据。

## 2. 总体结构

```mermaid
flowchart TB
    subgraph UI[DioriteManager.App - WinUI 3]
        V[Views / XAML]
        VM[ViewModels]
        V <--> VM
    end

    subgraph APP[DioriteManager.Application]
        PS[Playlist Services]
        WS[Workflow Services]
        JS[Job Scheduler]
        EV[Application Events]
    end

    subgraph CORE[DioriteManager.Core]
        M[Entities / Value Objects]
        I[Interfaces]
        S[State Rules]
    end

    subgraph INFRA[DioriteManager.Infrastructure]
        DB[EF Core / SQLite]
        PR[Process Runner]
        AD[External Tool Adapters]
        FS[File System]
        LLM[LLM Providers]
        LOG[Logging]
    end

    VM --> PS
    VM --> WS
    PS --> I
    WS --> JS
    JS --> I
    I -. implemented by .-> INFRA
    JS --> EV
    EV --> VM
    AD --> PR
    INFRA --> DB
    INFRA --> FS
    INFRA --> LLM
    INFRA --> LOG
```

依赖方向原则：

- `Core` 不依赖其他项目。
- `Application` 可以依赖 `Core`，但不依赖 WinUI、SQLite 具体实现或某个外部工具。
- `Infrastructure` 实现 `Core` / `Application` 定义的接口。
- `App` 负责组合依赖、展示 UI，并将 ViewModel 请求转交给 Application。
- 外部工具原始输出不得直接穿透到 ViewModel；必须经 Adapter 转换为应用内部事件。

## 3. 推荐解决方案结构

```text
DioriteManager/
├── DioriteManager.sln
├── global.json
├── Directory.Build.props
├── Directory.Packages.props        # 若采用中央包版本管理
├── src/
│   ├── DioriteManager.App/
│   │   ├── App.xaml
│   │   ├── Views/
│   │   ├── ViewModels/
│   │   ├── Controls/
│   │   ├── Converters/
│   │   ├── Resources/
│   │   └── Composition/             # DI 注册和启动配置
│   ├── DioriteManager.Core/
│   │   ├── Playlists/
│   │   ├── Videos/
│   │   ├── Jobs/
│   │   └── Abstractions/
│   ├── DioriteManager.Application/
│   │   ├── Playlists/
│   │   ├── Videos/
│   │   ├── Jobs/
│   │   ├── Workflows/
│   │   └── Abstractions/
│   └── DioriteManager.Infrastructure/
│       ├── Persistence/
│       ├── Processes/
│       ├── Tools/
│       ├── FileSystem/
│       ├── Llm/
│       └── Logging/
├── tests/
│   ├── DioriteManager.Core.Tests/
│   ├── DioriteManager.Application.Tests/
│   └── DioriteManager.Infrastructure.Tests/
├── docs/
├── .github/workflows/
├── AGENTS.md
├── TECH_STACK.md
└── ARCHITECTURE.md
```

不要为了追求目录数量而提前创建空模块。实际功能到来时再添加文件和类；但不得打破项目依赖方向。

## 4. UI 与 MVVM

### 4.1 View

View 只负责 XAML 布局、样式、控件和绑定，不直接：

- 启动或终止外部程序；
- 执行数据库查询；
- 读写大型文件；
- 调用 LLM API；
- 实现下载、转录或翻译业务规则。

### 4.2 ViewModel

ViewModel 管理界面状态并调用 Application 服务。使用 `CommunityToolkit.Mvvm` 的属性通知和命令能力。

ViewModel 应暴露适合 UI 的状态，例如：

- 当前选中的 Playlist；
- 当前播放列表的 Video / PlaylistItem 集合；
- 活动任务摘要；
- 错误提示和空状态；
- 页面级加载状态。

ViewModel 不应持有长生命周期的 EF Core `DbContext`，也不应直接解析进程 stdout / stderr。

### 4.3 UI 更新

后台线程产生的事件应通过线程安全的消息 / 事件通道交给 ViewModel，并使用 WinUI Dispatcher 在 UI 线程更新绑定属性。不得让后台工作者直接修改 UI 控件。

### 4.4 主窗口布局与交互约定（当前实现）

- 主窗口使用 WinUI 原生 `TitleBar`：显式扩展内容到标题栏，只显示标题与面板开关，不显示标题栏图标（`TitleBar.IconSource` 已移除，`Assets/AppIcon.svg` 不再被界面引用）。由于没有搜索框、命令区等需要 Tall 的内容，不设置 `TitleBarHeightOption.Tall`，采用标准 32 DIP 高度，也不使用占位文案撑高。`TitleBar.IsPaneToggleButtonVisible=True`，`PaneToggleRequested` 切换下方 `NavigationView.IsPaneOpen`；`NavigationView` 自身隐藏内置面板开关与返回按钮，避免重复入口。按钮在标题栏内、导航在下一行，遵循 WinUI Gallery 与官方 Title bar 集成方式。任务栏与窗口图标仍由 `AppWindow.SetIcon("Assets/AppIcon.ico")` 提供。
- 标题栏与系统窗口按钮的主题以 `RootLayout.ActualTheme` 为准：设置 `AppWindow.TitleBar.PreferredTheme` 并监听 `ActualThemeChanged`，同时更新 `ButtonForegroundColor`、`ButtonHoverForegroundColor` 和 `ButtonHoverBackgroundColor`。后三项沿用 WinUI Gallery `TitleBarHelper` 的配色（深色为 24 alpha 白色悬停背景，浅色为 24 alpha 黑色悬停背景），避免最小化 / 最大化在运行时切换主题后仍使用不合适的默认悬停底色。切换浅色 / 深色 / 系统默认时，标题栏按钮和内容配色保持同步。
- 主导航是单个 `NavigationView`，挂载于标题栏下方并承载全部页面内容。`PaneDisplayMode=Auto`：宽布局（默认阈值 1008 DIP 以上）展开约 320 DIP 侧栏；窗口变窄时自动收为 48 DIP 紧凑图标栏，再打开时以覆盖层显示。最小窗口宽度 960 DIP，所以最小窗口仍保留图标栏。`IsPaneOpen` 与主 ViewModel 的 `IsNavigationPaneOpen` 双向绑定。
- “播放列表”是原生分层分组。侧栏展开时，分组标题就是主页入口：组内只包含“新建播放列表”和动态播放列表子项，不再显示显式的“所有播放列表”子项；位于主页时 `SelectedItem` 指向 `PlaylistNavigationGroup`，选中指示落在分组标题上。此时父分组的 `SelectsOnInvoked=True`，用户点击标题会由原生选择路径触发 `SelectionChanged`：`MainPage` 调用 `ShowAllPlaylists()`，并立即和低优先级再次保持 `IsExpanded=true`，避免 WinUI 在选中父分组时折叠子项。`AllPlaylistsNavigationItem` 仅在侧栏收起（`IsNavigationPaneOpen=false`）时可见；`MainPage` 随 `IsNavigationPaneOpen` 切换它的可见性、父分组的 `SelectsOnInvoked` 和主页的 `SelectedItem`。紧凑模式收起时父分组为 `SelectsOnInvoked=False`，点击“播放列表”由 `NavigationView` 在图标旁弹出它自己的原生子项 flyout：其中只有“所有播放列表”“新建播放列表”和动态播放列表，整条侧栏（含底部“日志”“设置”）保持收起；选择“所有播放列表”才进入主页并关闭子菜单。紧凑模式不拦截父分组、不设置 `IsPaneOpen=true` 或 `IsExpanded`：前者会把小菜单替换成整条侧栏覆盖层，后者会破坏原生展开状态，都是已经修正的回归。动态子项保留名称 / 视频数模板、tooltip、无障碍名称以及编辑 / 删除上下文菜单；主菜单在“播放列表”分组之后提供“文本处理”顶级入口（图标 `E8A5`），FooterMenuItems 只保留“日志”和“设置”（“模板库”已移除）。设置项使用 `AnimatedIcon` + `AnimatedSettingsVisualSource`。导航子项按播放列表 ID 增量协调：更新现有子项的自动化名称 / tooltip，只为新增、删除或重排的播放列表增删 / 移动容器；播放列表名称与视频数变化通过原实例的属性通知更新。代码后置把 `ActiveSection` / `SelectedPlaylistItem` 的变化同步到 `SelectedItem`：展开侧栏的主页选中父分组，紧凑栏的主页选中 `AllPlaylistsNavigationItem`，有子项时选中对应子项。由导航控件发起的 `SelectionChanged` 在调用 ViewModel 期间不会把 `SelectedItem` 再写回控件，避免打断原生选中指示器过渡。
- 展开 / 收起过渡、选中指示器、分组箭头和汉堡图标动效由 WinUI 原生 `NavigationView` / `TitleBar`（内置 `AnimatedGlobalNavigationButtonVisualSource`）处理；不要改回并排双侧栏或手写 `VisualState` + `Storyboard` 宽度 / 角度动画。
- “新建播放列表”通过 `ItemInvoked` 打开现有编辑对话框，并用重入保护避免重复调用同时创建两个 `ContentDialog`；空播放列表状态仍提供同等入口。编辑对话框字段顺序为：播放列表名称、YouTube URL、工作文件夹、字幕文件夹、视频简介模板、LLM 翻译提示词。
- 播放列表标题区右上角提供编辑和删除按钮，不使用“更多”菜单隐藏入口。编辑 / 删除也可从侧栏子项的上下文菜单进入。
- 侧栏内部控件遵循 WinUI Gallery 同款导航模式：选中项由侧栏原生强调条标识；当前选择为“所有播放列表”、某个播放列表子项、“文本处理”、“日志”或“设置”之一。导航项和页面标题保持文档既有的“日志”，空态使用“还没有日志 / 任务运行后在这里查看日志”，仅修正原先“下载任务”这一错误文案。
- 设置页与日志页标题固定在滚动区外，与“所有播放列表”等页面一致；`SettingsContent` 与日志列表内容列 `LogsContent` 的宽度取可用宽度并封顶 1000 DIP（`MaxContentColumnWidth`），超出后左侧对齐，日志卡片与设置卡片在宽窗口下同宽且左边缘对齐。设置页、日志页应在最小、默认和宽窗口三种宽度下回归。
- 设置页设置行使用 CommunityToolkit `SettingsCard`（圆角 8、内边距 16、`MinHeight=0`）：外部工具、翻译批处理大小、翻译并发数、颜色模式、任务完成时发送系统通知、备份文件与关于。复合卡片只有一张：“LLM 配置”（手写 `Border`，与其他卡同底色、同描边、圆角 8）：头行 `Padding=18,16,16,16`、列间距 20（`FontIcon` 20px；左内边距需比 `SettingsCard` 自身的 16 多 2 DIP，才能抵消原生模板差异，使图标与标题列与相邻 `SettingsCard` 的标题列在 150% DPI 下像素对齐）；头行标题用 `Body` 14、说明用 `Caption` 12 次要色，标题与相邻 `SettingsCard` 字重一致，不要用 `BodyStrong`（否则比兄弟设置项更粗）；配置列表在卡内（`ItemsControl`），每行顶部为 1px `DividerStrokeColorDefaultBrush` 细分隔线（`Margin=20,0,16,0`），行 `Padding=58,10,16,10`（子行文字与头行标题同列），名称 `Body` 14、摘要 `Caption` 12，右侧为 32×32 圆角 4 的“编辑 / 删除”图标按钮（tooltip + 含配置名的无障碍名称）；行本身不可点，不加整行悬停；无配置时隐藏列表，头行说明显示“还没有 LLM 配置”。不要再改回“一张头卡 + 每个配置一张独立 `SettingsCard`”：同底色同间距会让配置与兄弟设置项失去层级；也不要改成卡中卡。“自定义文本替换”改为标准 `SettingsCard`（图标 `E70F`、标题“自定义文本替换”、动态说明“还没有替换词条”或“已添加 N 条词条，按列表顺序替换”、右侧按钮“管理词条…”），点击后打开 `TextReplacementRulesDialog` 对话框集中展示全部词条：顶部一行说明“按列表顺序依次替换，区分大小写”，其下为同一行的原文 / 替换为输入框与“添加”按钮（编辑时显示“取消”与“保存”，字段错误显示在输入行下方）；列表每行以“原文 → 替换内容”展示（空替换显示“删除”），右侧为 32×32 圆角 4 的编辑 / 删除图标按钮，当前编辑行左侧显示强调条；无词条时仅显示单行“还没有词条”；底部为右对齐的“完成”按钮，按 Esc 也可关闭。对话框内校验与保存走设置服务的串行化 gate，每项成功修改立即写入 `appsettings.json` 并刷新列表，失败在字段下或顶部错误 `InfoBar` 显示原因。工具路径输入框带完整路径 ToolTip（为空时为 PATH 提示），窄宽度下由 `SettingsCard` 自动换行；备份卡片标题为“备份文件”，说明为“导出或导入所选播放列表，可选择包含任务日志与替换词表”。除复合卡片外，设置页不使用手写卡片或 `MinWidth` 写死的滑块容器。
- “文本处理”页面（`AppSection.TextTools`、`TextToolsViewModel`）标题固定在滚动区外，内容列与设置页一致封顶 1000 DIP；页面只包含三条等宽卡片行，每行依次为操作图标、操作名称与右侧“浏览…”按钮：自定义替换（图标 `E8AB`）、标点清洗（`E8C1`）、繁体转简体（`E8A5`）。点击任意一行“浏览…”即打开文件选择器，选定文件后直接只执行该行操作并自动保存，不显示文件摘要、结果预览或“另存为”步骤；替换词条管理只保留在设置页，本页不提供入口或说明文字。三项彼此独立，不组成固定流水线。
- 页面主标题统一使用 `TitleTextBlockStyle` 并设置 `AutomationProperties.HeadingLevel=Level1`，设置页分区小标题为 `Level2`；设置页 `SettingsContent` 的分区根 `StackPanel` 使用 28 DIP `Spacing`，在上一分区的卡片与下一分区小标题之间留出明确间隔。
- 窗口启用 Mica 系统背景：标题栏、侧栏、内容画布和页面根都保持透明，整个应用内部均透出 Mica；`ContentRoot` 与 `StartupLoadingOverlay` 不再设置不透明底色，卡片继续使用 `CardBackgroundFillColorDefaultBrush` 等半透明叠层。应用级资源将 `NavigationViewContentBackground`、`NavigationViewContentGridBorderBrush`、`NavigationViewDefaultPaneBackground` 覆盖为透明，并将 `NavigationViewBorderThickness` 设为 0，避免 `NavigationView` 用 `LayerFillColorDefaultBrush` 和描边在 Mica 之上再画一层灰色内容区域，使侧栏与内容区共用同一系统背景。`MainWindow` 中的 `BackdropFallback` 纯色 base 层仅在 `MicaController.IsSupported()` 为 false（Windows 10）时保留显示，Mica 启用时折叠，保证不支持的系统上仍为可读的主题纯色底。明暗切换由主题资源完成，不硬编码颜色。
- 应用界面文案为简体中文，`DioriteManager.App.csproj` 的 `DefaultLanguage=zh-CN` 决定生成的 AppX 语言为 `ZH-CN`，使 WinUI 文本的默认 `Language` 为 `zh-Hans-CN`，从而把不含汉字的默认 Segoe UI Variable 正确回退到 Microsoft YaHei UI。不要用逐控件硬编码 `FontFamily` 来修字体；`MenuFlyout` 等内容位于独立弹出窗口，曾因包默认语言为 `en-US` 而回退成日文字形。修改语言设置后应在页面文字和弹出菜单中同时回归。
- 设置无需单独的保存操作：文本字段和颜色模式修改由 `SettingsViewModel` 校验；合法配置在约 450ms 防抖后自动保存到 `appsettings.json`，颜色模式在选中时立即应用。有效修改静默保存，只有校验 / 保存错误通过 `ErrorNotificationRequested` 提醒。无效路径只在字段下方显示错误，不覆盖已保存配置；同时到达的写入通过串行化 gate 处理。关于区是一张 `SettingsCard`，左侧为应用图标、版本（读取程序集版本，不写死）和版权文字，右侧为“打开 GitHub”按钮；链接由 `IExternalUriLauncher`（WinRT `Launcher`）交给系统默认浏览器。“任务完成时发送系统通知”开关对应 `AppSettings.TaskCompletionNotificationEnabled`（默认 `true`），修改同样防抖保存；旧设置文件缺少该字段时按默认开启读取。
- 应用内反馈使用单个原生 `InfoBar` 浮层，锚定窗口右上角（`Width=420`、`Margin=0,16,24,0`，在 `RootLayout` 中声明为最后一个子元素以位于导航壳之上；`Canvas.ZIndex` 对 `Grid` 子元素无效，不要使用）。`StatusSeverity`（`StatusNotificationSeverity`：Success / Informational / Error）通过 `StatusNotificationSeverityToInfoBarSeverityConverter` 映射到 InfoBar 的 Success（绿色）/ Informational（蓝色）/ Error（红色）严重性。成功与中性提示约 4 秒、错误约 6 秒后自动关闭，均可手动关闭。显示 / 关闭由代码后置驱动：打开时淡入（180ms）并从右滑入 16 DIP（240ms，EaseOut）；关闭时（自动关闭或点击关闭按钮）淡出（120ms）并向右滑出 16 DIP（150ms，EaseIn），`InfoBar.Closing` 取消原生立即关闭并在退出动画 `Completed` 后再设置 `IsOpen=false`；已在显示时更新消息只替换文本、不重播进入动画。`UISettings.AnimationsEnabled` 为 false 时跳过过渡直接显示 / 关闭。用户主动取消某次操作（取消导入备份）或操作仍在进行（“正在取消下载任务…”）属于中性结果，使用 Informational 而不是 Success。自动保存设置成功继续静默（仅 `ErrorNotificationRequested` 报错）；创建 / 保存 / 删除 / 同步 / 取消 / 重试 / 复制等业务成功提示保留。这是应用内临时通知，不是 Windows 系统 Toast / AppNotification，不应用于后台或跨应用提醒。通知与错误文案统一用短句：成功以“已…”陈述结果，失败用“操作失败：原因”，中性结果用“已取消… / 正在…”；短句不加句号、不用感叹号，只保留对象名、数量以及“磁盘文件保留”“备份 .bak”等关键信息，异常详情只在冒号后追加。
- 任务完成系统通知使用 Windows App SDK 应用通知（`AppNotificationManager` / `AppNotificationBuilder`），与上面的应用内 `InfoBar` 是两套独立通道：`DownloadJobService` 在任务 Completed / Failed 终态持久化后读取 `TaskCompletionNotificationEnabled`，开启时通过 `IJobCompletionNotifier`（App 层 `WinUIJobCompletionNotifier`）在 UI 线程调用 `Show`；标题为“任务完成 / 任务完成（带警告）/ 任务失败”，正文含视频标题与步骤摘要，失败时附错误摘要，用户取消不通知。`App.OnLaunched` 先订阅 `NotificationInvoked` 再调用 `Register`，点击通知把单实例窗口带到前台；消息循环结束后 `Unregister`。`Package.appxmanifest` 声明 `windows.toastNotificationActivation` 与 `com:ExeServer`（`Arguments="----AppNotificationActivated:"`）并固定通知激活 CLSID。系统不支持或注册失败时静默跳过（注册失败写 `app-error.log`），发送失败只写 `Debug`，不影响任务结果。
- 所有删除 / 移除确认都通过 `DestructiveConfirmationDialog`：WinUI 原生 `ContentDialog` 内放原生 `InfoBar`（`Severity=Error`，不可关闭）显示红色警示；只有主按钮使用 `DioriteDestructiveButtonStyle`（基于 `AccentButtonStyle` 的原生模板，只替换 `SystemFillColorCriticalBrush` / `TextFillColorInverseBrush` 及局部同色悬停、按下状态）。取消按钮使用基于原生 `DefaultButtonStyle` 的 `DioriteCancelButtonStyle`（当前只继承原生模板、保持原生文本，不加图标）；对话框用 `DefaultButton=None` 阻止 WinUI 给默认按钮套用蓝色 Accent 填充，并在打开后把初始焦点设到“取消”，因此 Enter 仍是安全操作、红色删除操作不会默认获得焦点。局部 Accent 悬停资源只被红色主按钮使用，取消从不会因悬停变红。覆盖删除播放列表、移除视频、删除任务与日志三类操作；其他对话框继续使用默认 WinUI 按钮。
- 表单对话框保留原生输入控件，右侧为滚动条预留独立内边距；`CreateEditPlaylistDialog` / `CreateTaskDialog` 在 `Opened` 与窗口内容 `SizeChanged` 时按窗口可用高度约束滚动区域。`FocusDismissalBehavior` 在主窗口和含文本框的对话框根部监听 PointerPressed（`handledEventsToo`）：当前焦点是 TextBox / PasswordBox / RichEditBox / AutoSuggestBox 且点击不在任何可聚焦控件内时，把焦点移出文本框；点击按钮、列表项等原生控件时保持 WinUI 自己的焦点行为。视频行的代码列使用 Consolas 等宽字体。
- 应用为单实例。`DioriteManager.App.csproj` 定义 `DISABLE_XAML_GENERATED_MAIN`，由 `Program.Main` 在调用 `Application.Start` 前使用 Windows App SDK `AppInstance.FindOrRegisterForKey("DioriteManager.App.MainInstance")` 做实例判定。第一个实例注册 `Activated` 事件并正常启动 WinUI；后续实例只调用 `RedirectActivationToAsync` 把激活转发给主实例，然后退出，因此不会构造 `App`、服务容器或窗口。主实例在 `Activated` 回调中通过 `DispatcherQueue` 回 UI 线程，对最小化窗口执行 `ShowWindow(SW_RESTORE)` 并 `Activate` / `SetForegroundWindow`。重定向用 Win32 事件与 `CoWaitForMultipleObjects` 等待完成。当前只承诺单窗口激活，不承担打开文件 / 深链参数。
- 不在实际界面中展示概念图的设计注释或“后续添加”占位文案；尚未实现的功能不应做成点击无反馈的按钮。

### 4.5 视频行操作与对话框（当前实现）

视频表列为代码、标题、时长、状态、剩余时间（ETA）和行操作菜单。状态列支持“未下载”“排队中”“下载中 (45.5%)”“转录中 (45.0%)”“翻译中”“已完成”“失败”等；下载与转录中时保留一位小数的百分比，剩余时间由活动任务提供。下载同时勾选视频流与音频流时，进度条与状态使用按两路流文件体积加权的总进度（取自创建任务时格式探测得到的体积；缺失时用 yt-dlp 进度行中的“of X MiB”总量补足，仍未知则以等权兜底），视频通常远大于音频，因此总进度主要随视频推进，音频阶段只推进剩余的少量百分比；任务卡片在进度条下额外显示“视频 x% · 音频 y%”的分轨明细；音频未开始前只显示已出现的轨道，ETA 取当前活动流的剩余时间。

状态列文字按语义着色并与日志卡保持一致：`Completed` 使用 `SystemFillColorSuccessBrush`，`Failed` / `Cancelled` / `Interrupted` 使用 `SystemFillColorCriticalBrush`，`NotDownloaded` 使用次要文本色，排队与进行中保持主文本色。颜色通过四个各自绑定 `Visibility` 的 `TextBlock` + `ThemeResource` 实现（`PlaylistVideoRowViewModel.IsStatusSecondary` / `IsStatusPrimary` / `IsStatusCompleted` / `IsStatusFailure`），运行期切换明暗主题时随主题资源自动更新，不要改成在转换器里查 `Application.Resources` 返回固定画刷。详情页缩略图占位与主页封面占位统一显示“暂无封面”。图标-only 按钮统一为 32×32、圆角 4 的方形按钮（详情页编辑 / 删除、日志卡删除、行尾“…”）；详情页“定位”按钮使用 `E8B7`（Segoe Fluent Icons 中为文件夹；离机用 MDL2 渲染会显示为保存软盘，核对字形必须加载 `SegoeIcons.ttf`）。`PlaylistItemStatus.Translating` 由活动步骤为 Translate 的任务在排队 / 运行 / 取消请求期间使用；翻译步骤只使用不确定进度，不伪造百分比。

行模板根 `Grid` 使用透明命中背景，并在 `Loaded` 时把行尾“…”按钮的 `MenuFlyout` 同时设为行的 `ContextFlyout`。因此在视频行任意位置（含空白区域）右键都打开与“…”按钮完全相同的菜单；原生键盘上下文菜单键和触摸长按也走同一入口。

行操作菜单的概念项及当前落点：

| 菜单项 | 子项 / 行为 | 当前状态 |
|---|---|---|
| 创建任务 | 打开创建任务对话框 | 已实现 |
| 打开… | 视频 / 视频原始说明 / 英文字幕 / 中文字幕 | 已实现；四项始终可用，按实际文件打开，不依赖下载状态 |
| 复制… | 视频 URL / 视频标题 / 视频原始说明 / 由模板生成的简介 / 章节时间戳 | 已实现；写入系统剪贴板并显示成功 / 缺失数据提示；短暂占用自动重试，详情缺失自动补取 |
| 编辑元数据 | 自定义代码、`{custom}` 占位符 | 已实现 |
| 更改状态为… | 已完成 / 未下载 | 已实现；存在活动任务时拒绝 |
| 重新获取数据 | 重新抓取单个视频的完整元数据 | 已实现；播放列表打开或同步后自动预取缺失项，此按钮作为强制刷新和失败后备；刷新期间在行状态旁显示不确定进度，失败时显示原因 |
| 移除 | 移除播放列表条目 | 已实现；仅删数据库条目，需确认，活动任务期间拒绝；不删磁盘文件 |

**编辑元数据**：自定义代码可留空恢复自动编号；非空时最多 2 个字符，不允许空白或控制字符，且不得与其他自定义代码重复。`{custom}` 占位符可留空，最长 256 个字符，用于简介模板替换。确认后立即刷新表格。

**打开…**：视频与视频原始说明只在 `Playlist.WorkingDirectory\{videoId}` 子目录中按 yt-dlp `--windows-filenames` 清理后的视频标题匹配（与下载模板 `%(id)s/%(title)s.%(ext)s` 一致，`.f137` 等保留的中间流文件不参与匹配）。不查找工作文件夹根目录，也不保留旧版 `标题 [videoId]` 命名回退。视频忽略缩略图与 `.description`，`.description` 单独作为原始说明候选。字幕在 `Playlist.SubtitleDirectory` 根目录按固定名称查找：英文为 `{item.Code}.srt`、中文为 `{item.Code}-zh.srt`；由于代码会成为文件名，自定义代码额外拒绝文件名非法字符。代码是快照，重命名自定义代码不会自动重命名已有字幕。命中唯一文件时使用 `IFileLauncher` 经 Windows 默认关联程序打开；命中多个时用 `IFolderLauncher` 打开对应文件夹；没有候选或目录未配置仅通过 `InfoBar` 简短提示。四项子菜单不根据 `PlaylistItem.Status` 禁用或隐藏，因为用户可能在应用外已有文件或手动标记状态。

**复制…**：视频 URL 与标题直接取当前记录；原始说明和章节时间戳使用已持久化的详情，未预取完成时复制动作会自动先获取该视频详情再继续，不再要求用户先手动点“重新获取数据”。章节每行按 `[H:]mm:ss 标题` 输出（不足一小时为 `mm:ss`，超过一小时为 `h:mm:ss`）。由模板生成的简介使用当前播放列表的 `DescriptionTemplate`，只识别 `{title}`、`{url}`、`{date}`、`{custom}` 四个小写占位符：`{date}` 采用 `yyyy-MM-dd`，`{custom}` 缺省时替换为空串，未知花括号文本保持原样；替换一次完成，不会把替换值中的占位符再次展开。模板未配置、缺少模板所需的标题 / URL / 发布日期，或渲染结果为空时不修改剪贴板并显示具体原因。设计上的“视频原始说明”和“由模板生成的简介”始终作为两种不同内容。`MainPageViewModel` 在选中播放列表、完成同步或刷新摘要后调用 `IVideoMetadataService.PopulateMissingMetadataAsync`，仅针对 `DetailsUpdatedAtUtc` 为空且有 URL 的视频按 Position 顺序在后台预取；连续两次失败即停止本轮，避免配置 / 网络故障时为每个剩余视频启动进程。每成功一个视频就通过 Dispatcher 将累计详情应用到 UI；切换播放列表或返回主页会取消预取。复制原始说明 / 章节时若详情仍缺失，会等待 `EnsureVideoMetadataAsync` 自动获取；复制模板简介仅在缺少 `{date}` 所需发布日期时触发补取。剪贴板写入对短暂占用最多尝试 4 次（70 / 140 / 210 ms 间隔）；最终失败时若异常没有 Message 则显示异常类型与 HRESULT，不再出现冒号后空白。


**创建任务（统一步骤工作流）**：

  - 视频行菜单只有一个“创建任务”入口，不提供独立的转录或翻译任务入口。`CreateTaskDialog` + `TaskEditorViewModel` 使用 WinUI 原生 `TabView`（不可关闭、不可拖动）组织“下载 / 转录 / 翻译”三个步骤页，底部共享“将执行：…”摘要和唯一的“创建”按钮。对话框只保留必要的控件与错误提示，不放置顶部说明句、转录页的来源 / 输出摘要、模型说明卡片或成功提示长文案。
  - 下载阶段是否加入任务由三个下载内容开关（原生 `ToggleSwitch`：下载视频 / 缩略图 / 说明）中至少一个决定；三项均未开启时跳过下载步骤。转录页由“转录视频为字幕”开关（默认关闭）决定是否加入转录步骤，并可在同一对话框设置模型、语言、VAD 与 batched。模型使用原生 ComboBox 列出 16 个支持项（默认 `large-v3-turbo`，含 large-v1/v2/v3、medium、small、base、tiny 及其 `.en` 与 distil 系列）；语言是原生 TextBox，可填语言代码或英文名称，留空则自动检测。翻译页由“翻译字幕（LLM）”开关（默认关闭）决定是否加入翻译步骤，开关下方是用于选择设置页中已保存且带 API Key 的 LLM 配置的原生 ComboBox（目标语言固定为简体中文 `zh-Hans`），再下方一张卡片提供三个默认开启的独立开关（不显示卡片标题与说明文字）：自定义文本替换、内置标点清洗、繁体转简体；它们受翻译开关控制，未启用翻译时禁用。若目标 `{Code}-zh.srt` 已存在，翻译开关直接禁用并显示提示；没有配置、没有已有英文字幕且未选择转录时同样显示原因并禁止创建。应用内所有复选框均已改为开关（另含下载页“保留中间文件”与导出备份对话框中的播放列表 / 任务日志 / 替换词表选择），统一使用 `Controls/StateToggleSwitch`（`DioriteManager.App.Controls`）。该控件内部仍使用未修改的 WinUI 原生 `ToggleSwitch` 模板与视觉状态，在开关左侧以同一行显示“开 / 关”状态文案，开关本体贴右边缘，与 Windows 设置 / PowerToys 一致；原生模板的 `OnContent` / `OffContent` 固定渲染在开关右侧，而用 `FlowDirection=RightToLeft` 镜像会破坏开关滑块动画，因此采用外层 `UserControl` + 内部原生 `ToggleSwitch` 的组合，不复制或魔改原生模板。外层暴露依赖属性 `IsOn`（支持 `x:Bind` 双向绑定），禁用时状态文案切换为 `ToggleSwitchContentForegroundDisabled`，并在加载时把 `AutomationProperties.Name` 转发给内部 `ToggleSwitch`，保证 UI 自动化与屏幕阅读器仍将其识别为带名称的开关。`DioriteToggleSwitchStyle` 已移除，不要恢复 RTL 镜像写法。
- 任务至少选择一个步骤。所选步骤在 `DownloadJobService.CreateTaskAsync` 一次校验，用户选择写入一个 `DownloadJob` 以及按 `Sequence` 排序的全部 `JobStep`（Download → Transcribe → Translate）；`TaskWorkflowOptions` 只在创建时传递选择，之后以已持久化步骤为准。下载步骤的选项继续保存在 `DownloadJob.Options`，转录 VAD / batched / 模型 / 语言保存在任务列；启用转录时创建前会解析 faster-whisper 可执行文件路径。UI 会保留关于源媒体的前提校验（下载媒体时使用新文件，未下载视频时要求已有本地媒体；字幕目录或视频代码无效时禁用创建并显示原因），但不再持续显示冗余说明文案。
- 对话框的 `DialogRoot` 在 `Opened` 和窗口内容 `SizeChanged` 时把高度约束为 `Clamp(XamlRoot.Size.Height - 170, 240, 560)`，中段内容行使用 `*` + 竖向 ScrollViewer，下载格式探测状态集中在单一可见性分组中，消除加载完成后的多余间距。最小窗口高度下底部“将执行”摘要与“创建 / 取消”不被裁切，长表单内容可滚动到底部。格式探测失败时的“重新获取格式”按钮和任务卡的“重试”按钮在文字前显示 `E72C` 图标；任务卡取消按钮使用 `E711` X 图标 + 文字；播放列表同步进行时只显示不确定 `ProgressRing` 与禁用的同步按钮，不提供页内“取消同步”按钮；对话框的“取消”按钮保持原生文本，不添加图标。任何取消路径仍保留原有命令、禁用和确认逻辑。
- 下载内容：`DownloadVideo`（默认 true）、`DownloadThumbnail`（默认 true）、`DownloadDescription`（默认 true）。这里的“说明”是视频原始说明，不是由播放列表模板生成的简介。
- 打开对话框后先异步调用 yt-dlp 探测当前视频的真实可用格式，不在代码中预置 codec / 质量枚举。探测命令为 `yt-dlp --skip-download --dump-single-json --no-playlist --no-warnings --no-progress --encoding utf-8 -- <videoUrl>`；解析 `formats` 数组，把 `vcodec` / `acodec` 归一化为 codec 家族（如 `av01`、`vp9`、`avc1`、`opus`、`mp4a`），并保留真实的 `format_id`、分辨率、fps、码率、容器与 `filesize` / `filesize_approx` 下载大小；存在直接 HTTP(S) 格式时优先过滤掉 m3u8 等重复清单格式；只列出视频专用（无音频）和音频专用（无视频）格式，混合格式不用于分离流选择。
- 视频流：`IncludeVideoStream`（默认 true）。codec 下拉只列出该视频实际存在的视频 codec；质量下拉随所选 codec 过滤，只列出该 codec 的真实分辨率 / fps / 码率与下载大小（精确值、约值或“大小未知”，不显示容器扩展名和 format_id），实际 format_id 仅内部用于组装 `-f`，默认选最高可用项。
- 音频流：`IncludeAudioStream`（默认 true）。codec 与质量下拉同样来自该视频实际的音频格式（显示码率与下载大小，不显示容器扩展名和 format_id），默认选最高可用码率项。某个方向没有独立格式时关闭对应开关并显示提示；探测失败时显示错误与“重新获取格式”，不预置假选项。
- “保留中间文件”开关（`DownloadVideo` 开启时可操作）将 `KeepIntermediateFiles=true` 写入任务选项，并在下载视频参数中追加 `-k` / `--keep-video`，保留 yt-dlp 合并前的分离视频 / 音频流文件；仅下载附加内容时不传 `-k`。该选项随任务持久化到 `DownloadJobs.Options_KeepIntermediateFiles`（迁移 `AddKeepIntermediateFilesOption`，旧任务默认 false），克隆、重试和日志选项摘要都会保留 / 记录它。
- 新任务选择的结果保存为 `VideoFormatId` / `AudioFormatId`；下载时使用 `yt-dlp -f "<videoFormatId>+<audioFormatId>"`，仅音频流时为 `<audioFormatId>`，仅视频流时为 `<videoFormatId>`。`VideoCodec` / `VideoQuality` / `AudioCodec` / `AudioQuality` 仅记录格式探测界面的筛选偏好；缺少精确 format id 时下载直接失败，不再回退旧选择器。
- 验证：至少选择一个总步骤；只要包含下载阶段，就继续要求至少开启一项下载内容（下载视频 / 缩略图 / 说明），开启下载视频时至少启用视频流或音频流，并必须已从探测结果选择对应的精确 format id。需要下载视频的探测加载中或没有可用格式时“创建”按钮禁用；只创建缩略图 / 说明或仅转录任务不依赖该探测成功。关闭“下载视频”时，流开关、codec / 质量选项与“保留中间文件”开关禁用。选择转录但没有下载视频时仅允许使用已有的本地媒体。
- 同一 `PlaylistItem` 同时只允许一个活动任务。对话框的“创建”按钮先持久化任务，再进入队列，不直接启动进程。
- 选中步骤执行完成后才推进：下载 worker 在下载成功时先完成 Download 步骤、任务保持 `Running`、清空下载进度快照并向任务日志追加 `Stage completed: Download` / `Next step: Transcribe`，释放下载 worker 后把同一 job id 放入转录有界队列；转录 worker 启动下一步时才把 Transcribe 步骤从 `Queued` 改为 `Running`，完成最后一个所选步骤后任务才进入 `Completed`。两个 worker 各自独立并发容量，交接期间任务不占用下载槽位，等转录时仍计入“同一视频已有活动任务”。
- 当下载失败、用户取消或应用退出发生在某步骤时，当前步骤记录真实结果（Failed / Cancelled / Interrupted），其后的尚未开始步骤标 `Skipped`（界面“未执行”）并记录原因，不伪造成功；整条任务为失败 / 取消 / 中断。中断发生在下载阶段时仍做候选输出检查；中断发生在转录阶段时提示下载已完成但字幕未确认，不把候选 SRT 视为成功。任务卡片的运行中文案根据当前步骤显示“下载中 (x%)”“等待转录 / 转录中 (x%)”等，步骤摘要始终由实际 `JobSteps` 的名称组成。

**转录步骤**：使用 faster-whisper-xxl，默认启用 VAD 过滤与 batched 批量模式（关闭批处理后为 sequential）；模型默认 `large-v3-turbo` 并可选择 `TranscriptionJobOptions.SupportedModels` 的 16 项，语言默认 `en` 并可自由填写代码或英文名（空白时 Adapter 省略 `--language` 使用自动检测）。其余使用 `cuda`、`float16`、`transcribe`、`--sentence`、`silero_v5_fw`、beam 5、best_of 5、temperature 0、condition_on_previous_text true、`--print_progress`、`--output_format srt` 和 `--beep_off`（关闭 faster-whisper-xxl 完成时的提示音，任务完成通知由应用负责）。参数通过 `FasterWhisperAdapter` 生成，由统一 `ProcessRunner` 启动，stderr / stdout 并行读取并逐行写入任务 / 步骤日志（单任务正文仍受 2,000,000 字符上限约束）。`--print_progress` 输出（例如 ` 45% | 2046/4564 | 01:52<<02:18 | 18.13 audio seconds/s`）由 `FasterWhisperProgressParser` 解析出百分比与 `<<` 右侧的剩余时间，经 `DownloadJobService` 按与下载相同的 250ms 节流与单调递增规则写入任务进度并刷新 UI；无法识别的行被忽略，首条进度到达前保持不确定状态。源文件只在 `WorkingDirectory\{videoId}` 子目录中按与视频标题匹配的媒体文件定位（标题清理规则与下载一致，不查找根目录或旧版 `标题 [videoId]` 命名），按支持的视频 / 音频扩展名筛选，多候选取最后修改时间最新者；如果同任务先执行了下载步骤，可自然定位到刚下载的新命名媒体。目标固定为 `SubtitleDirectory\{Code}.srt`。

转录在独立暂存目录运行，成功后先规范化零时长字幕块：结束时间等于开始时间时，在不早于 0 且不与相邻字幕重叠的前提下向前、向后各尝试延长 0.1s，只有两侧都无空间才丢弃该条，全部丢弃仍判失败。随后解析并验证 SRT 为非空、序号递增、时间码有效且每条有正文，再移动到目标 `{Code}.srt`；目标已存在（创建前或完成时）则跳过 / 不覆盖，转录步骤按成功处理并继续整个任务的完成判断。只有退出码 0，或已知的 .NET 有符号形式 `0xC0000409`（`unchecked((int)0xC0000409)`）且非空 SRT 已生成时才成功；后者把转录步骤记 `SucceededWithWarning`、保留真实退出码与警告，任务仍可在其他步骤成功时记 `Completed`，其他非零退出码即使写出了 SRT 也失败。活动转录步骤显示确定进度条、“转录中 (x%)”与“剩余 mm:ss”。应用内不提供字幕预览 UI；用户通过现有“打开… → 英文字幕”交给系统字幕编辑器，`SrtParser` 用于写入前规范化与校验。

**翻译步骤**：任务创建时要求设置中已保存且包含 API Key 的 LLM 配置，并由服务端再次校验 VideoCaptioner 可执行文件、配置元数据、API Key 存在、源英文字幕（选择转录时由前置步骤产生）以及目标 `{Code}-zh.srt` 不存在。创建时把所选配置的名称、API 地址、模型、翻译批处理大小（5–50）、翻译并发数（1–50）、目标语言 `zh-Hans`、播放列表的 `TranslationPromptTemplate`、三个后处理开关以及全局自定义文本替换词表的 JSON 快照进 `DownloadJobs`；提示词为空时不传自定义提示词，词表为空时快照为空。旧任务没有后处理字段时按三个开关关闭处理；重试复制原任务的后处理快照，之后修改全局词表只影响新建任务。API Key 不进入任务快照，而是随 LLM 配置明文保存在本机 `appsettings.json`，每次运行时按配置 ID 从当前设置读取。翻译使用独立容量 16 / 1 worker 的有界队列，经 `ProcessRunner` 调用显式路径的 `VideoCaptioner.exe subtitle`，同时关闭其默认启用的字幕优化与断句，只启用 LLM 翻译和 JSON 输出；任务日志记录工具、配置摘要、源 / 目标路径、退出码、耗时、返工批次数、回退条数和修复时间码数，不记录提示词正文或密钥。翻译进行时使用 `Translating` 与不确定进度，不解析或伪造百分比。

`SubtitleTranslationPipeline` 以 JSON 为唯一结构化结果源，校验期望序号并始终使用源字幕的片段序号、时间和顺序生成目标 SRT；VideoCaptioner 返回的时间码与源不一致时直接采用源时间码并记警告，不触发返工。条目译文缺失或为空时，仅对原批次中的空条目生成子 SRT 并独立返工一次；返工后仍为空或返工进程异常时，该条目回退为英文原文并产生可见警告。额外 / 无法映射的键被忽略并记警告。初始翻译进程失败、无 JSON 或 JSON 根结构无效仍使翻译步骤失败且不写目标文件。结果由 `SubtitleTranslationService` 写入暂存并再次经 `SrtParser` 校验，worker 才以 `overwrite:false` 移到 `{Code}-zh.srt`；目标在运行期间出现时不覆盖并带警告完成。任务结束时删除独立暂存目录和隔离的 VideoCaptioner 配置 / 缓存 / 请求日志目录。警告通过 `SucceededWithWarning` 步骤和任务卡片的警告行呈现；原始英文和已有中文字幕都不会被覆盖。

模板相关字段与占位符约定见 5.5。

**日志页面**：左侧“日志”入口与页面标题统一为“日志”，空态为“还没有日志 / 任务运行后在这里查看日志”；不要使用“下载任务”措辞。展示最近 100 条任务（所有任务按创建时间倒序）；每个任务是一张卡片：标题行显示视频标题、状态图标、“查看日志”按钮和仅显示 `E74D` 垃圾桶图标的删除按钮（32×32、圆角 4 方形，保留“删除任务和日志”提示及无障碍名称）；下方显示步骤名摘要（例如“下载、转录”）、创建时间、错误摘要与活动进度 / ETA，不显示播放列表名或尝试次数。日志页查看任务日志：转录步骤在 `Subtitle timeline normalization` 段记录被调整或移除的零时长字幕块（字幕序号与原 / 新时间码）；翻译步骤在 `Subtitle timecodes` 段列出模型返回时间码与源字幕不一致、最终保留源时间轴的片段（含序号、源时间码与模型返回值），并在 `Traditional characters` 段列出检测到并转换的繁简字符及次数（启用繁体转简体但未检测到时显示 `none detected`）。自定义文本替换与标点清洗只保留开关摘要，不记录逐条内容或清洗明细。`JobListItemViewModel` 从有序步骤推导运行中文案：下载步骤显示“下载中 (x%)”，交接等待时显示“等待转录”，转录运行显示“转录中 (x%)”并显示确定进度条与 ETA。状态图标固定占用 20 DIP 槽位，完成 / 失败使用与全局错误 InfoBar 相同的原生叠层符号（`F136` 圆底 + `F13E` / `F13D`，16 DIP，严重性主题色与反色前景），活动状态为 16 DIP `ProgressRing`。步骤仅供内部编排，卡片不再提供“步骤详情”浮层或步骤日志入口。活动任务提供“取消”，Failed / Cancelled / Interrupted 任务提供“重试”（以新尝试重跑原任务所选的全部步骤）。**页面不提供手动刷新按钮**：任务创建、进度、阶段切换、取消 / 重试、完成与失败都会触发 `PlaylistChanged`，`OnDownloadJobsPlaylistChanged` 在日志页可见时通过 Dispatcher 自动重载（进入页面时先加载一次）。日志任务按 ID 增量协调并在原 `JobListItemViewModel` 上更新可观察状态；后台进度刷新不切换 `IsLoadingJobs` 整页遮罩。卡片右上角直接显示删除图标按钮，仅对终态任务启用：经红色警示确认后删除数据库中的任务及其级联步骤，并实际删除该任务的任务日志（同时清理旧版本遗留的同名 jobId 目录）；不改变播放列表条目状态，也不删除下载的视频或字幕。活动任务禁用该项。

“查看日志”打开专用的任务日志 `ContentDialog`：标题、等宽 Consolas 日志区、错误 `InfoBar` 以及“确定 / 打开文件”按钮。日志区 `TextWrapping=NoWrap`，由双向滚动条查看长行；WinUI `ScrollViewer` 没有公开的 Shift+滚轮水平映射，所以内部日志内容区的 `PointerWheelChanged` 在 Shift 按下时将滚轮增量换算为约 3 行日志高度，累计到目标水平偏移并调用 `ChangeView(target, null, null, disableAnimation: false)`。保留 `ChangeView` 的原生动画（`ViewChanged.IsIntermediate` 为 true）与惯性过渡，连续滚轮按目标累计，标记 `Handled` 后不触发原生纵向滚动。`IsTextSelectionEnabled` 允许复制；`IJobLogReader` 只共享读取末尾最多 200,000 个字符并显示截断提示，不持有写锁。活动任务打开时由 `DispatcherQueueTimer` 约每 0.7 秒刷新一次：若读取内容变化且日志滚动位置在底部，则以低优先级调度滚动到尾部；用户上滚后不强制跟随。任务状态离开活动态时停止定时器。“打开文件”通过既有 `IFileLauncher` 交给 Windows 默认关联程序，失败时显示在窗口 `InfoBar` 中且不关闭窗口。非删除用途的对话框按钮继续使用 WinUI `ContentDialog` 的原生模板与圆角，不覆写 `PrimaryButtonStyle`；对话框的取消按钮使用基于 `DefaultButtonStyle` 的 `DioriteCancelButtonStyle`，保持原生文本和焦点行为，不再添加 `E711` X 图标。删除确认仅对主操作使用前述原生派生危险样式，取消按钮保持中性并获得初始焦点。键盘、焦点和主题行为保持原生。

**打包应用路径与外部打开**：MSIX 打包运行时，应用可把 `%LOCALAPPDATA%\DioriteManager` 别名读到包容器的 `LocalCache\Local`，但由 `Launcher.LaunchFileAsync` 启动的未打包查看器拿到的若是该别名，就会打开空的新文件。因此 `WinUIFileLauncher` 先通过 `FinalPathResolver`（对 `File.OpenHandle` 取得的文件句柄调用 `GetFinalPathNameByHandleW`）解析真实物理路径，再把物理路径封装为 `StorageFile` 交给系统关联。此逻辑同时用于日志、视频与字幕等通过 `IFileLauncher` 打开的文件，也保留数据库里的既有虚拟路径，不需要迁移用户数据。

### 4.6 所有播放列表主页与启动加载（当前实现）

- 冷启动默认显示“所有播放列表”主页，不自动选中或加载第一个播放列表。`MainPageViewModel.RefreshPlaylistsAsync` 在 `selectedId=null` 时清空当前详情并保留主页状态；新建播放列表仍进入新详情，同步、移除视频或重新获取数据时保持当前详情（同步完成按当前选择刷新，不切回被同步的播放列表），删除当前播放列表后返回主页。同步状态由 Application 层 `PlaylistSyncTracker` 按播放列表独立跟踪：每个播放列表最多一个进行中的同步，不同播放列表可同时同步；切换播放列表不会继承其他播放列表的“同步中 / 取消”状态，取消按钮只取消当前播放列表的同步，完成提示包含播放列表名称。同步命令必须是 `AllowConcurrentExecutions = true` 的 `AsyncRelayCommand`，否则共享命令在任一同步执行期间自身 `CanExecute` 恒为 false，会让其他播放列表的同步按钮变灰；是否允许启动只由当前播放列表的 `CanSyncCurrentPlaylist` 与 tracker 决定。侧栏展开时，父分组“播放列表”本身是主页入口，`UpdateSelectedNavigationItem` 在主页选中该父分组，显式的“所有播放列表”子项通过 `Visibility.Collapsed` 隐藏；在其他页面点击父分组会通过 `SelectionChanged` 调用 `ShowAllPlaylists()` 并回到展开的主页分组。侧栏在紧凑模式收起时，显式“所有播放列表”子项恢复可见，父分组改回 `SelectsOnInvoked=False`；点击父分组只打开它的原生子项 flyout，不触发导航，也不打开整条侧栏。`OnNavigationItemInvoked` 不拦截父分组，并继续处理“新建播放列表”。
- 主页标题为“所有播放列表”，右上角提供原生 `ToggleButton` 组成的视图切换（“大图标视图”默认为选中、“列表视图”），两个按钮具有可读的无障碍名称与 tooltip。选择只用内存中的 `IsPlaylistGridView` 保持，不写入设置文件，冷启动回到大图标视图。
- 大图标视图使用原生 `GridView` + `ItemsWrapGrid` 展示 `PlaylistListItemViewModel`：卡片固定 272 DIP 宽、16:9 封面区，随可用宽度自动换行；封面来自同步时保存的 `Playlist.ThumbnailPath`，通过 `PlaylistSummary.ThumbnailPath` 随摘要查询返回，不新增表或迁移。封面文件缺失或不可读时显示“暂无封面”占位，封面区右下角显示“N 个视频”徽标（包括 0），下方名称强制单行省略并使用完整名称作为 tooltip。列表视图使用相同数据源，以 144×81 DIP 封面、名称与数量徽标的紧凑横向行展示。详情页头部保持原有 188×106 DIP 封面尺寸，仅在封面右下角叠加与主页卡片相同的“N 个视频”半透明徽标（`CurrentPlaylistVideoCountBadge`，内缩 8 DIP）；元数据行只显示“上次同步时间：…”，不再重复视频数。两个视图均使用原生列表容器的点击 / Enter / 方向键导航和 `ItemClick` 进入 `SelectPlaylist`；卡片根元素设置包含名称与视频数的 `AutomationProperties.Name`。
- 空播放列表时保留主页标题和视图切换，在内容区居中显示现有空态说明与“新建播放列表”按钮。“还没有日志”空态沿用与“还没有播放列表”相同的 64×64 圆角图标容器、`SubtitleTextBlockStyle` 标题与 `BodyTextBlockStyle` 说明文字（无操作按钮）。打开播放列表时详情视图使用单个原生 `EntranceThemeTransition`，视频行 `ListView` 显式清空 `ItemContainerTransitions`，不再逐行播放默认的容器新增 / 扩散隐现动画。通知反馈仍使用窗口右上角 `InfoBar`。
- 启动加载状态由 `MainPageViewModel.IsLoading` 驱动，初始默认即为 true，避免首次渲染闪现内容。`MainPage` 在标题栏下方显示覆盖整个应用区域的 `StartupLoadingOverlay`（透明覆盖层，仅包含 48 DIP 原生不确定 `ProgressRing`，不伪造百分比；不支持 Mica 时由主窗口纯色回退层提供底色），同时将主导航设为不可见；初始化依次完成数据库迁移、播放列表摘要与主页、设置、任务队列恢复，最后统一关闭加载覆盖层。数据库初始化失败会结束加载并显示具体错误；任务队列初始化失败会显示错误，但不阻止已加载的主页使用。

## 5. 核心领域模型

初始实体建议如下；字段可随实际功能调整，但不得在未评估数据迁移影响前随意重命名或删除持久化字段。

### 5.1 Playlist

表示用户在应用中创建的播放列表或工作集合。

可能字段：

- `Id`：内部主键。
- `Name`：用户显示名称。
- `SourceUrl`：YouTube 播放列表 URL。创建 / 保存播放列表时必填；旧数据中的空值允许读取，但再次保存前必须补齐。
- `CreatedAtUtc` / `UpdatedAtUtc`。
- `LastSyncedAtUtc`：最近一次同步时间。
- `ThumbnailPath`：可选的本地缩略图路径。

播放列表同步由 `IPlaylistSyncService` 使用 `yt-dlp --flat-playlist` 读取元数据与封面，按平台与视频 ID 去重后追加到末尾，已有视频与条目状态保持不变，整个过程在事务中提交。同步状态按播放列表独立跟踪（`PlaylistSyncTracker`），不同播放列表可同时同步，同一播放列表进行中时不会重复启动。打开播放列表或同步完成后会自动在后台预取缺失的原始说明、发布日期与章节，自动补全成功时静默更新，失败时通过应用内通知提示；“重新获取数据”用于强制刷新与失败后备，刷新期间行状态旁显示不确定进度。简介模板和 LLM 翻译提示词只保存在播放列表自身（见 5.5），没有独立模板库。

### 5.2 Video

表示视频的全局基础资料。

可能字段：

- `Id`：内部主键。
- `Platform`：平台标识，初期主要为 YouTube。
- `ExternalId`：平台视频 ID；对同一平台应唯一。
- `Title`、`Duration`、`Url`、`ThumbnailUrl` 等基础元数据。
- `Description`：yt-dlp 返回的原始视频说明；尚未预取或刷新完成时为 `null`，后台预取成功或复制时自动补取后写入。
- `PublishedDate`：视频发布日期（`DateOnly?`），缺失时为空；`{date}` 以 `yyyy-MM-dd` 输出。
- `DetailsUpdatedAtUtc`：最近一次成功获取完整元数据的 UTC 时间，用于区分“尚未刷新”和“已刷新但没有说明 / 章节”。
- `MetadataUpdatedAtUtc`：最近一次元数据写入时间。
- `Chapters` / `VideoChapters` 表：按 `Position` 保存章节标题、开始时间与可选结束时间；替换刷新结果时旧行会被移除。

不要用标题作为视频唯一标识；标题可能变化，也可能重复。

### 5.3 PlaylistItem

表示 Video 在某个 Playlist 中的成员关系。

当前字段：

- `Id`、`PlaylistId`、`VideoId`。
- `Code`：显示在表格第一列的代码。自动代码从 `01` 开始按两位数字递增；非空自定义代码最多 2 个字符。`IsCodeCustom = true` 的条目保留自定义代码，自动编号会跳过已被自定义代码占用的数字；数字型自定义代码之后的自动代码从该数字之后继续顺延。重复自定义代码必须拒绝。
- `IsCodeCustom`：标识代码是否由用户手动设置；留空自定义代码会把该条目恢复为自动编号。
- `CustomPlaceholder`：可选的 `{custom}` 占位符值，最长 256 个字符，按播放列表条目独立保存。
- `Position`：播放列表中的位置。
- `Status`：当前条目的高层状态（未下载、排队中、下载中、已完成、失败等）。
- `DownloadProgressPercent` / `VideoProgressPercent` / `AudioProgressPercent` / `EtaText`：活动下载任务镜像到条目的总进度、分轨进度快照和 ETA 文本；任务离开 Running 时清空。
- `AddedAtUtc`。

同一视频可以出现在多个播放列表中。不要为了重复出现而复制 Video 的基础资料。

### 5.4 Job 与 JobStep

`Job` 表示一次用户请求的处理工作；`JobStep` 是同一任务内部按顺序执行的步骤，仅用于队列路由、状态、错误摘要和进度判断，不再是独立 UI 实体。每个任务创建 / 重试时都会原子写入至少一个步骤，不存在 `JobKind` 或单步骤特殊类型。

当前 `DownloadJobs` 表字段：

- `Id`、`PlaylistId`、`PlaylistItemId`、`VideoId`。
- `Status`：`Pending` / `Queued` / `Running` / `CancelRequested` / `Completed` / `Failed` / `Cancelled` / `Interrupted`。
- `Options`（EF owned columns）：下载选项、探测时选择的 codec / quality 偏好，以及实时探测得到的精确 `VideoFormatId` / `AudioFormatId`。实际下载只使用精确 format id；缺少 id 时直接失败，不再回退旧 codec / quality 选择器。
- 转录字段：VAD / batched、模型、语言和 `TranscriptionOutputPath`。任务创建时保存模型 / 语言等选项，转录步骤成功后保存目标 SRT 路径；不包含转录步骤的任务不使用它们。
- 翻译字段：`TranslationProfileId` / `TranslationProfileName`、`TranslationApiBase`、`TranslationModel`、`TranslationBatchSize`、`TranslationThreadCount`、`TranslationTargetLanguage`、`TranslationPrompt`、`TranslationCustomReplacementsEnabled`、`TranslationSanitizeEnabled`、`TranslationTraditionalToSimplifiedEnabled`、`TranslationCustomReplacements`（自定义词表 JSON 快照）和 `TranslationOutputPath`。翻译配置、提示词与后处理快照在创建任务时写入（API Key 不落库），最后一项在翻译步骤成功后保存 `{Code}-zh.srt` 路径。迁移 `AddTranslationWorkflowOptions` 仅新增可空翻译列；迁移 `AddTranslationPostProcessingOptions` 新增三个默认 `false` 的开关列与可空的词表快照列，旧任务保持后处理关闭。
- `ProgressPercent`、`VideoProgressPercent`、`AudioProgressPercent`、`EtaText`、`ErrorSummary`、`LogPath`、`ExitCode`。
- `AttemptNumber`、`RetryOfJobId`、`RecoveryChecked`、`CreatedAtUtc`、`StartedAtUtc`、`FinishedAtUtc`。

迁移 `CleanupLegacyJobModel` 删除 `DownloadJobs.Kind`：旧 `Download` / `Transcription` 单步骤行在迁移时补成一条对应的 `JobStep`，无法还原步骤的零步骤旧 Workflow 行被清理。运行时代码不再读取旧 Kind、无步骤任务或旧格式选择器。

当前 `JobSteps` 字段：

- `Id`、`JobId`（FK 到 `DownloadJobs`，级联删除）、`StepType`（`Download` / `Transcribe` / `Translate`）、`Sequence`；同一 `(JobId, Sequence)` 唯一。
- `Status`（`Queued` / `Running` / `Succeeded` / `SucceededWithWarning` / `Failed` / `Cancelled` / `Interrupted` / `Skipped`）、`ToolName`、`ExitCode`、`ErrorSummary`。`Skipped` 表示该步骤已选中但从未运行（前序失败、取消或中断）。
- `StartedAtUtc`、`FinishedAtUtc`。步骤没有日志路径、进度百分比、输入 / 输出路径；转录与翻译结果路径分别保存在任务行 `TranscriptionOutputPath` 与 `TranslationOutputPath`。

任务状态与步骤在同一 `SaveChanges` 中更新：创建 / 重试插入全部步骤为 `Queued`；worker 开始当前步骤时步骤 `Queued → Running`；普通成功 → `Succeeded`（退出码 0）；faster-whisper 已知退出异常且 SRT 有效、或翻译发生空批次回退 / 时间码修复并带警告交付 → `SucceededWithWarning`，失败 → `Failed`、用户取消 → `Cancelled`。任一步骤成功后若后续仍有 `Queued` 步骤，任务保持 `Running`、清空进度快照、当前步骤完成并写 `Next step: …`，下一个 worker 真正开始后才把下一步骤置为 `Running`；最后一个所选步骤成功时任务才 `Completed`。中文翻译结果不覆盖已有目标；若目标在运行期间出现则跳过替换并带警告完成。取消 / 中断把当前步骤记 `Cancelled` / `Interrupted`，未开始的后续步骤 `Skipped`。重试创建新任务行、递增尝试次数并克隆原任务的有序步骤类型及配置快照（包括翻译提示词、API 地址和模型），旧尝试和步骤保持不变；API Key 每次从当前设置中的同 ID 配置读取。

每个任务只有一份完整日志 `logs/jobs/{jobId:N}.log`，包含所有阶段和任务摘要；不再写 `logs/jobs/{jobId}/{stepId}.log`，日志卡片也不再显示“步骤详情”或“查看步骤日志”。用户从卡片直接点“删除”时，`DownloadJobService.DeleteJobAsync` 在任务状态转换 gate 下校验终态，然后调用 `IJobLogWriter.DeleteJobLogsAsync`：删除任务日志并清理旧版本遗留的同名 jobId 目录，成功后调用 `IJobRepository.DeleteAsync` 删除任务及级联步骤。若日志被占用 / 无权限则返回失败且不删除数据库记录；若日志清理成功但数据库删除失败，提示「日志已删除但记录删除失败」并保留记录以便重试。删除不修改 PlaylistItem 状态；播放列表 / 视频级联删除仍保留磁盘日志。日志筛选 / 搜索仍未实现。
### 5.5 模板文本（无独立模板库）

模板就是播放列表自己的两段文本：`Playlist.DescriptionTemplate`（视频简介模板）和 `Playlist.TranslationPromptTemplate`（LLM 翻译提示词）。编辑播放列表时直接编辑并保存文本快照，不再需要第二层名称、类型、时间戳或套用关系。先前的独立模板库（`Templates` 表、`Template` 实体、服务、仓储、导航页、编辑器下拉框与测试）已按维护者要求完整移除；迁移 `RemoveTemplateLibraryAndExtendTranscriptionOptions` 会删除 `Templates` 表，但不会改动已有播放列表中的模板文本。现有简介占位符渲染与复制规则保持不变。

当前已约定的视频简介模板占位符：

- `{title}`：视频标题。
- `{url}`：视频 URL。
- `{date}`：视频发布日期。
- `{custom}`：用户在“编辑元数据”中为条目手动指定的字段，保存在 `PlaylistItem.CustomPlaceholder`。

模板文本保存、占位符渲染和“由模板生成的简介”复制已接入：`{date}` 来自后台预取 / 手动刷新的 `PublishedDate`，`{custom}` 来自条目的 `CustomPlaceholder`，替换规则与缺失数据处理见 4.5。修改播放列表对话框展示这些可用占位符。章节时间戳作为独立复制项，不新增模板占位符。设计上的“视频原始说明”和“由模板生成的简介”必须保持为两种不同内容。

### 5.6 备份、恢复与数据版本

设置页“备份文件”卡片导出 / 导入单个 `.dioritebackup` 文件（ZIP 容器）。导出对话框要求至少选择一个播放列表；日志范围只包含所选播放列表终态任务对应的 `logs/jobs/{jobId}.log`（不再枚举整个 logs 目录，`app-error.log`、旧版嵌套目录和其他播放列表的任务日志不会进入备份）。`backup.json` 记录 `formatVersion`、`dataVersion`、创建时间、是否包含任务日志、是否包含替换词表（`includesTextReplacementRules`）与词条列表（`textReplacementRules`，每项 `source` / `replacement`）、每个所选播放列表的字段、条目、视频完整元数据 / 章节、终态任务 / 步骤，以及可选的缩略图清单条目 `thumbnailFile`；未勾选“包括所选播放列表的任务日志”时，清单中任务的 `logPath` 为空，不引用未打包的日志文件（任务历史与步骤仍保留）；`thumbnails/{playlistId}.{ext}` 包含所选播放列表的本地缓存缩略图（优先 `Playlist.ThumbnailPath`，缺失时回退到相同 ID 的缓存文件）。导入时先验证清单（必须包含至少一个播放列表；`IncludesLogs=false` 时包内不得有日志条目；`IncludesTextReplacementRules=false` 时不得带词条，词条须通过长度 / 换行校验）、日志与缩略图条目路径、缩略图与播放列表的对应关系以及 ID 关系，再检查现有播放列表名称 / ID、视频 ID 与平台标识、章节、条目、任务与步骤；归档中的日志条目只有属于清单内某个任务的 `logs/jobs/{jobId}.log` 才会被暂存和恢复，旧版本备份随包携带的其他日志文件通过路径合法性与重复项校验后忽略，既不阻断导入也不会写入磁盘。任务日志没有独立冲突检查：清单中的任务 id 已保证不与本地任务重复（否则“已存在 ID 相同的任务”直接失败），目标位置若存在同名文件只能是已删除任务遗留的孤儿日志，导入时以备份版本替换（旧文件先改名为 `.import-bak`，提交后删除，失败时恢复）。遇到播放列表 ID / 名称冲突时，`ImportAsync` 默认策略（`BackupPlaylistConflictPolicy.Abort`）会在结果中返回 `PlaylistConflicts`（`BackupPlaylistConflict`，含备份 / 本地 ID 与名称、是否同 ID / 同名），设置页据此弹出红色警示确认框列出将被覆盖的本地播放列表并说明风险；用户确认后以 `BackupImportOptions(BackupPlaylistConflictPolicy.Overwrite)` 重新导入：在同一事务内删除冲突的本地播放列表（级联视频条目、任务与步骤），再执行其余冲突检查；任何其他冲突（例如被其他播放列表引用的视频）仍会回滚并保持本地数据与日志不变。成功结果用 `OverwrittenPlaylistCount` 报告覆盖数量，用户取消时不修改任何数据。其他真实冲突仍返回具体原因并放弃整个导入。删除播放列表会级联条目与任务但保留全局 `Videos` 记录，因此导入时只把仍被 `PlaylistItems` 或 `DownloadJobs` 引用的视频视为冲突；匹配备份 ID 或平台视频标识的无引用孤立记录会在同一事务中删除并替换，章节随视频级联删除。数据库写入在事务中完成，日志和缩略图先暂存到临时目录，数据库保存后、事务提交前再移动到受控日志 / 缩略图目录；失败会回滚并清理本次已移动的文件。导入时缓存缩略图 `Playlist.ThumbnailPath` 重新指向当前应用缓存目录的对应文件，`includesLogs=true` 时每个任务的 `DownloadJob.LogPath` 重新指向当前应用数据目录的 `logs/jobs/{jobId}.log`，不保留导出机器上的绝对路径，因此换机恢复后仍可读取日志文本；`includesLogs=false` 时 `LogPath` 保持为空（包括旧版本导出的清单中残留的日志路径），不产生日志条目。替换词表导入采用合并策略：先按规范化 `source` 收集本地词条，再依次加入备份中本地不存在的词条，来源已存在的词条跳过并计数；本地词条顺序与替换内容保持不变，合并结果须通过 `TextReplacementRuleValidation.ValidateRuleSet`（含 500 条上限），否则在修改任何数据前中止导入。合并后的设置文件在数据库事务提交前写入，提交失败时恢复原设置；成功结果以 `TextReplacementRuleCount` 报告新增条目、`SkippedTextReplacementRuleCount` 报告跳过的重复项。来自更高数据版本的备份被拒绝。

本地数据格式版本保存在 `AppDataStates.DataVersion`。`AppDataUpgradeService` 在 EF 架构迁移后、业务数据读取前运行：未版本化的旧数据按版本 0 处理，逐版本执行升级后再写入当前版本；本地版本高于当前应用支持版本时拒绝继续。破坏性格式变更必须新增显式升级步骤，而不是在仓储 / ViewModel 中保留旧格式分支。

## 6. 任务调度设计

### 6.1 基本模型

任务系统由以下部分组成：

- `JobService`：创建、查询、取消、重试任务。
- `JobScheduler`：把可运行任务分发给对应类别的 Worker。
- `Channel<T>`：在生产者和 Worker 之间传递任务请求。
- `Worker`：执行一种任务类型或一类适配器。
- `ProcessRunner`：执行外部进程并产生输出事件。
- `JobRepository`：持久化状态变化。

当前落点：`Application.Jobs.DownloadJobService`（历史类名）承担统一任务的 `CreateTaskAsync`、按首个 `Queued` 步骤入队、分阶段 worker 调度、步骤交接、取消、重试和完成回写；`Infrastructure.Persistence.JobRepository` 实现 `IJobRepository`，`YtDlpDownloader`、`FasterWhisperAdapter` 与 `VideoCaptionerExecutor` 经同一个 `ProcessRunner` 执行，`FileJobLogWriter` 负责文件日志。步骤队列按工具类别拆分：下载步骤使用容量 64 / 2 worker 的 `Channel<Guid>`，转录步骤使用容量 16 / 1 worker 的独立 `Channel<Guid>`，翻译步骤使用容量 16 / 1 worker 的独立 `Channel<Guid>`，互不占用槽位。前一步骤成功后 worker 完成当前步骤并提交数据库、从 `_runningJobs` 移除本阶段取消源，再把同一 job id 交给下一步骤的 Channel；下一 worker 读取同一任务、验证第一个 `Queued` 步骤类型并继续执行。`_runningJobs` 只表示当前实际运行的外部工具阶段，不是任务身份；取消等待下一步骤的任务时若没有活动取消源，会立即把任务和未开始步骤收尾。脚本等后续类别也必须各自拥有独立队列 / worker，不能共享会被占满的队列。

取消和重试由 `DownloadJobService` 的短状态转换 gate 串行化：活跃工具阶段获得独立链接 CancellationToken；取消将 `Running → CancelRequested`，Cts 触发终止进程树后由当前阶段 worker 写入 `Cancelled`，未开始步骤 `Skipped`；任务停在阶段之间的队列时无活动 Cts，取消会立即收尾。`Queued` 任务取消直接变 `Cancelled`；`Failed` / `Cancelled` / `Interrupted` 可重试，在无其他活动任务时创建新 `DownloadJob`（AttemptNumber 递增、RetryOfJobId 指向旧行）并按原工作流步骤重新入队首个阶段；旧行不覆盖。正在运行 / 排队 / 等后续步骤的任务不能通过重试创建并行副本。

不同任务类型使用独立的有界队列或等价的非阻塞分发策略，避免某一类任务的并发槽位被占满时阻塞其他类别任务。

建议首版并发默认值（均应可配置）：

| 类别 | 初始并发上限 | 原因 |
|---|---:|---|
| yt-dlp 下载 | 2 | 避免无节制并发和网络 / 磁盘压力 |
| faster-whisper 转录 | 1 | 控制 GPU 显存和模型资源占用 |
| LLM 翻译 | 1 个 worker（CLI 内默认 4 线程，可在 LLM 配置中设 1–50） | 每个 worker 内并发请求数由用户配置控制；默认保守，避免多个任务同时占满 Provider 限流 |
| 普通脚本 / 文件任务 | 1 | 防止未知脚本同时修改相同文件 |

这些是初始产品默认值，不是对所有设备的最佳值。UI 设置应允许用户调整，并对 GPU 密集型任务提供安全的默认并发限制。

### 6.2 任务状态机

```mermaid
stateDiagram-v2
    [*] --> Pending
    Pending --> Queued
    Queued --> Running
    Running --> Completed
    Running --> Failed
    Running --> CancelRequested
    CancelRequested --> Cancelled
    Running --> Interrupted
    Pending --> Cancelled
    Queued --> Cancelled
    Failed --> Queued: 用户重试（新尝试）
    Interrupted --> Queued: 用户确认恢复 / 重试
```

状态含义：

- `Pending`：已创建，尚未进入可运行队列。
- `Queued`：等待可用 Worker。
- `Running`：正在执行。
- `CancelRequested`：已请求取消，正在等待子进程退出或被终止。
- `Completed`：成功完成并通过必要的结果检查。
- `Failed`：任务已结束，但未成功。
- `Cancelled`：用户取消或应用按明确策略取消。
- `Interrupted`：应用异常退出或系统关机导致任务未能正常收尾。

不要在第一版展示无法可靠实现的“暂停”功能。对 yt-dlp、faster-whisper 等不同工具而言，安全暂停和恢复语义并不相同。先支持取消与重新排队 / 重试。

所有状态转换必须经过统一的领域规则或 JobService 校验，不能由 UI 随意直接设置。

当前统一任务的实际流转为：`Queued → Running → Completed | Failed`；多步骤任务在阶段成功后保持 `Running` 直到最后一个所选步骤成功，任一步骤失败则任务 `Failed` 并把后续未开始步骤标 `Skipped`；`Queued` 可直接 `Cancelled`；`Running → CancelRequested → Cancelled`；`Failed` / `Cancelled` / `Interrupted` 可经重试产生新的 `Queued` 任务行。启动恢复会把遗留的 `Running` / `CancelRequested` 改为 `Interrupted`。`Pending` 仍未有实际生产路径；`AttemptNumber` 在重试时递增并由旧任务行保留尝试历史。

### 6.3 任务恢复

应用启动时：

1. 查询数据库中遗留为 `Running` 或 `CancelRequested` 的任务。
2. 将其标记为 `Interrupted`，记录应用重新启动时的时间和恢复原因。
3. 检查已知输出文件是否存在、大小是否稳定、是否通过轻量校验。
4. 不得仅凭文件存在就判定任务成功。
5. 由用户选择重试 / 重新运行；未来可以按工具能力增加自动恢复策略。

第一版任务 Worker 与 UI 同属应用进程，因此应用退出时不能承诺任务继续运行。应用关闭策略（提示用户、请求取消或最小化到托盘）属于待产品决策。

当前已实现的启动恢复：`DownloadJobService.InitializeAsync` 在启动 worker 前调用 `MarkInterruptedAsync`，把遗留的 `Running` / `CancelRequested` 任务标记为 `Interrupted` 并清空条目进度；随后 `AnnotateInterruptedJobsAsync` 对未检查的中断任务用 `DownloadOutputInspector` 检查工作文件夹中的候选完整文件和 `.part` / `.ytdl` 临时文件，把数量写入 `ErrorSummary` 并标记 `RecoveryChecked`（只更新任务备注，不改条目最终状态，也不把文件存在当作成功）。遗留的 `Queued` 任务会重新写入当前进程队列。用户可在任务中心查看中断原因并点击“重试”，重试创建新尝试行。不会自动把中断任务判为完成；更深入的文件完整性验证 / 自动恢复尚未实现。

### 6.4 进度事件

定义应用内部统一事件，例如：

- `JobStarted`
- `JobProgressChanged`
- `JobLogLineReceived`
- `JobStepCompleted`
- `JobCompleted`
- `JobFailed`
- `JobCancellationRequested`

进度事件至少包含 `JobId`、时间戳、阶段、可选百分比和可选说明。未知进度应使用 `null`，不要伪造百分比。UI 可以显示 indeterminate progress。

原始 stdout / stderr 应写入任务日志。UI 只展示最新若干行或经过节流的摘要，避免高频输出拖慢界面。

当前实现：`DownloadJobService` 在任务状态 / 进度变化时触发 `PlaylistChanged(playlistId)`；MainPageViewModel 通过 WinUI `DispatcherQueue` 回到 UI 线程重载当前播放列表详情（以及日志页的最近 100 条任务），不直接从后台线程改控件。列表刷新使用 `KeyedCollectionReconciler` 按 ID 增量协调：`RefreshPlaylistsAsync`、`ApplyPlaylistDetail`、`LoadJobsAsync` 与侧栏动态子项都不再 `Clear()` 后重建；未变化项的实例和 UI 容器保留，播放列表与视频行仅更新变化字段，任务和步骤仅在内容变化时发出属性通知。协调器先移除不在目标集合中的旧项，再插入或移动目标项，避免切换播放列表时旧行参与插入 / 重排动画；任务卡片的确定进度条使用 `DioriteDeterminateProgressBarStyle`，保持 WinUI 默认轨道 / 强调色与圆角外观，但省略官方模板在每次 Value 更新时触发的 `Updating -> Determinate` RepositionThemeAnimation，避免 250ms 进度刷新时填充条持续追赶、滞后且看起来像慢动画。当前播放列表头部的标题、目录、模板、缩略图、同步时间和视频数不变时，进度更新只更新变化的视频行，不重新给 `CurrentPlaylist` 赋值或重建缩略图。进度数据库写入按 250ms 间隔节流，进度文本由 `YtDlpDownloader` 从 yt-dlp 的 `[download] ...% ... ETA ...` 行解析。`DownloadProgressTracker` 通过 `Destination:` 行和格式 ID 区分视频流与音频流，各轨百分比分别保持单调不回退；同时存在两路流时，总进度按两路流的体积加权（`DownloadJobOptions.VideoFormatSizeBytes` / `AudioFormatSizeBytes` 保存创建任务时探测到的格式体积；缺失时使用 yt-dlp 进度行的 `of X MiB` 总量，仍未知时回退为等权），视频流占绝大部分权重，视频下完后进度停在接近完成的位置，音频阶段继续推进到 100%，分轨百分比与当前活动流的 ETA 一并写入数据库并显示在任务卡片。`IYtDlpDownloader.DownloadAsync` 同时把原始 stdout / stderr 行回调给应用层，`DownloadJobService` 用有界生命周期内的无界输出 channel 与单一泵串行追加到任务 / 步骤日志；这是日志文件增量，不是新的 UI 事件总线。JobStep 状态随对应任务状态在一次数据库更新中持久化，并在下一次 `PlaylistChanged` 刷新时批量读出（`GetJobStepsAsync`）；通用的 `JobStarted` / `JobProgressChanged` / `JobStepCompleted` 事件总线仍未实现。

## 7. 外部进程管理

`ProcessRunner` 是统一边界。具体工具的 Adapter 不应各自复制一套进程生命周期管理代码。

### 7.1 执行流程

1. 校验可执行文件存在、参数和工作目录有效。
2. 构造 `ProcessStartInfo`，使用 `ArgumentList` 逐项传参。
3. 默认禁用 ShellExecute，显式设置工作目录和必要的环境变量。
4. 启动进程后并行读取 stdout 与 stderr。
5. 将输出发送到日志写入器和工具专用 Parser。
6. 等待退出、取消或超时。
7. 取消时先执行工具可用的温和取消方式；超时后按策略终止进程树。
8. 等待输出读取任务结束，收集退出代码和结果。
9. 由 Adapter 判断退出代码和输出文件是否满足成功条件。
10. 向 JobService 报告结果，由 JobService 更新数据库状态。

当前实现补充：`ProcessRunner` 同时保留完整 stdout / stderr（各自有长度上限），并提供逐行回调重载供下载进度解析。`YtDlpDownloader` 只使用 `--progress`，不传 `--newline`，让 yt-dlp 保留终端式回车刷新；`ProcessRunner` 将单独 `\r` 标记为 `IsCarriageReturnUpdate=true` 的同一行更新（进度解析仍逐次收到最新百分比），`\r\n` / `\n` 才是完整行。`YtDlpDownloader` 在回调与解析前剔除 yt-dlp 回车进度附带的 ANSI CSI 擦除序列（如 `ESC[K`），否则以 `[download]` 开头的进度正则会因控制码前缀无法匹配，日志也会混入不可见控制码。`DownloadJobService` 的日志泵按输出通道缓存这些回车更新，在首个更新立即落盘，之后每路流最多约每 500ms 把当前最新进度写入任务日志；遇到完整行时同通道的待写更新由最终行替代，其他通道的待写更新先落盘，进程结束时提交剩余最新状态。这样下载仍在运行时日志窗口能看到进度，同时不会把每次终端重绘都逐条写入磁盘。普通日志、错误输出和最大 2,000,000 字符上限保持不变。下载参数优先用探测得到的 `VideoFormatId` / `AudioFormatId` 组合 exact `-f` 选择器，只有旧任务缺少格式 id 时才回退旧的 codec / quality 选择器。下载输出模板为 `%(title)s.%(ext)s`，文件直接写入播放列表工作文件夹，仅使用经 `--windows-filenames` 清理后的标题，不再包含 `[videoId]` 后缀或按视频 ID 创建子目录。下载成功除检查退出码 0 外，还通过 `DownloadOutputInspector` 验证每类已开启输出：视频任务至少有一个最终媒体文件、缩略图任务有 PNG/JPG/WebP 等图像、说明任务有 `.description`，缺少任一预期类别即失败；每个视频只在 `WorkingDirectory\{videoId}` 子目录中按清理后的标题精确匹配最终输出，`.f<formatId>` 等 `-k` 中间流文件不计入最终输出；根目录文件和旧版 `标题 [videoId]` 命名不再参与查找。下载超时为 6 小时，取消或超时会终止进程树。

单视频元数据刷新也复用同一 `ProcessRunner` 与 `YtDlpAdapter`：只读取 JSON，不下载媒体；超时 2 分钟，stdout / stderr 有长度上限并保留错误摘要。`YtDlpAdapter` 同时服务播放列表同步、创建任务的格式探测与完整元数据刷新；业务层分别使用 `IPlaylistSyncService`、`DownloadFormatService` 与 `VideoMetadataService`，避免让 UI 直接解析外部程序输出。

### 7.2 防止常见故障

- stdout 与 stderr 必须同时读取，防止管道死锁。
- 不能只依据“进程启动成功”判定任务成功。
- 不能只依据“退出代码为 0”判定文件完整；必要时进行输出文件检查。
- 进度解析器必须容忍不完整行、未知行和工具版本变化。
- 日志应限流 / 轮转，防止异常程序无限输出耗尽磁盘。
- 超时应按任务类型配置，不设置一个不合理的全局固定超时。
- 终止子进程时应考虑进程树；但要测试不同启动方式下的实际行为。
- 不得把 UI 输入直接拼成 shell 命令字符串。

### 7.3 工具配置

当前设置页已实现：

- yt-dlp 可执行文件路径（非空时必须为绝对路径且文件存在；留空时从 PATH 查找 `yt-dlp.exe` / `yt-dlp`）；
- faster-whisper-xxl 可执行文件路径（校验并保存；转录创建任务前再次解析，找不到时显示可操作错误，也可从 PATH 查找）；
- VideoCaptioner 可执行文件路径（校验并保存；翻译创建任务前再次解析，找不到时显示可操作错误，也可从 PATH 查找 `VideoCaptioner.exe` / `videocaptioner.exe`）；
- 字幕翻译 LLM 配置列表：每个配置只包含名称、OpenAI 兼容 API 地址、模型和 API Key；配置通过“添加配置 / 编辑 / 删除”对话框管理，名称不可重复，API 地址必须为绝对 http/https 且不得带用户名密码、查询参数或片段。API Key 随配置明文存入本机 `appsettings.json`，不使用 Windows 凭据管理器、不加密；列表只显示配置名称与模型，不显示 API Key 保存状态，对话框不回显已保存的密钥；删除配置同时删除其 API Key。
- 全局字幕翻译参数：翻译批处理大小（5–50）与翻译并发数（1–50）保存在 `appsettings.json`，独立于所有 LLM 配置，在“设置 → 字幕翻译”各用一张独立的 `SettingsCard` 直接提供滑杆和数值，卡片说明分别为“每次请求合并翻译的字幕片段数”和“同时发送的翻译请求数”；新任务创建时从全局设置快照。
- 自定义文本替换词表：作为全局设置保存在 `appsettings.json` 的 `TextReplacementRules`（`{ source, replacement }[]`，按列表顺序应用，替换内容可为空表示删除），在“设置 → 字幕翻译”的标准 `SettingsCard` 中通过“管理词条…”打开 `TextReplacementRulesDialog` 维护；全部词条在对话框内列出并可直接添加 / 编辑 / 删除（原文与替换内容均限制 200 字符、不可包含换行，原文不可重复，最多 500 条）；校验失败时在对话框字段或错误 `InfoBar` 显示原因，成功修改后立即保存并刷新列表与文本处理页自定义替换按钮的可用性。
- “检查 LLM 连接”：`ILlmConnectionChecker` / `OpenAiCompatibleLlmConnectionChecker` 使用当前对话框中的 API 地址和 API Key（编辑时留空则用已保存密钥），请求 OpenAI 兼容的 `GET /models`，验证状态码并解析 `data[].id`（也兼容根数组）。连接成功后才把模型列表放入当前对话框的临时 `ObservableCollection` 供选择，模型列表不写入设置、数据库或日志；只有用户选定并保存配置后的模型名会持久化。连接失败只显示错误信息，不改变已保存配置，API Key 在错误摘要中脱敏。
- 颜色模式（系统默认 / 浅色 / 深色）、任务完成时发送系统通知开关（默认开启）与关于卡片（应用图标、当前版本号、`© 2026 Andepthy. 保留所有权利。`、调用系统默认浏览器的“打开 GitHub”按钮，URL 为 `https://github.com/Andepthy/diorite-manager`）；
- “备份文件”：导出时打开对话框选择播放列表（至少一个）、是否包含所选播放列表的任务日志（`logs/jobs/{jobId}.log`）以及是否包含自定义替换词表（默认开启），导入时选择单个 `.dioritebackup` 文件；只恢复清单中任务对应的日志，旧备份中的无关日志条目被忽略；替换词表按 `source` 去重后合并到本地设置，本地已有词条保持原值且不重复添加，成功导入后刷新播放列表和日志页，并在新增词条后重新加载设置，通知中报告新增与跳过的词条数量；播放列表同名 / 同 ID 冲突时列出冲突项并询问是否覆盖（确认后替换本地播放列表），其余冲突以错误通知说明原因。

设置通过“浏览”选择可执行文件，修改后自动校验并静默保存，仅失败时显示错误通知；不再弹出的“设置已保存”提示。LLM 配置保存由对话框内的校验与结果控制，API Key 明文写入本机设置文件但不回显。默认工作目录 / 字幕目录是播放列表字段，不在全局设置中。未来直接集成 Python 或用户脚本时再增加对应解释器 / 路径设置，并提供“检测”“显示版本”“测试运行”等操作。

FFmpeg 边界：yt-dlp 的音视频合并、缩略图转 PNG（当前下载参数包含 `--convert-thumbnails png`）等后处理由 yt-dlp 及其发行版自身可用的 FFmpeg 能力完成；Diorite Manager 不直接启动或配置 `ffmpeg` / `ffprobe`。只有未来由应用自身直接进行媒体探测或转换时，才新增 `FfmpegAdapter` 和单独的工具路径设置。不要假设所有用户都安装在同一个目录。

## 8. 数据库与文件一致性

- SQLite 采用 WAL 模式，并设置合理的 busy timeout。
- 数据库操作使用短事务；不要在事务中等待网络、进程或用户交互。
- 使用 `IDbContextFactory<TContext>` 或等价方式创建短生命周期 DbContext；不要跨多个后台任务共享同一个 DbContext 实例。
- 对经常并发更新的任务进度进行节流 / 批量写入，避免每一行 stdout 都触发数据库写事务。
- 对播放列表同步使用事务，避免同步中途失败后留下不完整的列表状态。
- 文件写入优先采用临时文件 + 完成后原子替换（在目标文件系统支持时）。
- 删除文件前先确认引用关系和用户设置；数据库记录删除与物理文件删除应有明确策略。
- 备份使用应用层导出所选播放列表、视频元数据、章节、终态任务 / 步骤、可选的这些任务日志以及可选的全局替换词表，不直接复制正在写入的 SQLite 主文件；导入必须通过完整预检并保持数据库与日志的一致提交 / 失败清理。
- 应用数据目录为 `%LOCALAPPDATA%\DioriteManager`（打包运行时实际映射到 `...\Packages\<PackageFamilyName>\LocalCache\Local\DioriteManager`），包含 `appsettings.json`、`database\`、`cache\thumbnails\` 与 `logs\jobs\{jobId}.log`。移除视频条目或删除播放列表只删除数据库记录（播放列表级联条目与任务），不删除磁盘上的视频、缩略图、字幕或日志，确认对话框会说明保留磁盘文件；删除终态任务会同时删除其任务日志（并清理旧版同名 jobId 目录），日志被占用导致删除失败时保留数据库记录并提示原因、可稍后重试，日志本就不存在按成功处理。

当前已落地：迁移 `AddDownloadJobsAndVideoMetadata` 新增 `DownloadJobs` 表，以及 `PlaylistItems.IsCodeCustom`、`CustomPlaceholder`、`DownloadProgressPercent`、`EtaText` 四列。迁移 `AddJobRetryAndFormatSelection` 为 `DownloadJobs` 增加 `Options_VideoFormatId`、`Options_AudioFormatId`、`ExitCode`、`RetryOfJobId`、`RecoveryChecked`。迁移 `AddVideoDetailsAndChapters` 为 `Videos` 增加 `Description`、`PublishedDate`、`DetailsUpdatedAtUtc`，并创建 `VideoChapters` 表（按 `VideoId`、`Position` 关联章节，删除视频时级联删除）。迁移 `AddJobSteps` 新增 `JobSteps`，迁移 `AddTemplateLibrary` 曾新增 `Templates`。迁移 `AddTranscriptionJobs` 为 `DownloadJobs` 增加 `Kind`（旧行默认 0 = Download）、`TranscriptionVadFilter`、`TranscriptionUseBatched`、`TranscriptionOutputPath`，为转录任务提供持久化选项与结果路径。迁移 `RemoveTemplateLibraryAndExtendTranscriptionOptions` 删除已废弃的 `Templates` 表，并为 `DownloadJobs` 增加带默认值的 `TranscriptionModel` / `TranscriptionLanguage`；已有播放列表的模板正文与历史任务保持不变。`PlaylistRepository.UpdateVideoDetailsAsync` 在一次 `SaveChanges` 中更新视频字段并移除旧章节、插入新章节；`GetByIdWithItemsAsync` 读取章节供列表详情映射。`JobRepository.UpdateProgressAsync` 按约 250ms 的节流频率更新任务和条目的进度 / ETA；任务终态、取消、重试、手动状态变更和移除都使用短 DbContext，不跨操作持有上下文。任务结束、失败、取消或中断时会清理条目上的进度快照。后续迁移 `CleanupLegacyJobModel` 移除 `DownloadJobs.Kind` / `JobSteps.LogPath` 并补齐旧单步骤任务；迁移 `AddAppDataVersion` 创建 `AppDataStates` 版本账本；迁移 `AddKeepIntermediateFilesOption` 增加保留中间文件选项；迁移 `AddTranslationWorkflowOptions` 为 `DownloadJobs` 增加翻译配置快照、提示词和输出路径等可空列，不修改旧任务数据；迁移 `AddSplitDownloadProgress` 为 `DownloadJobs` 与 `PlaylistItems` 增加可空的 `VideoProgressPercent` / `AudioProgressPercent` 分轨进度列；迁移 `AddDownloadFormatSizes` 为 `DownloadJobs` 增加可空的 `Options_VideoFormatSizeBytes` / `Options_AudioFormatSizeBytes`，用于按视频 / 音频体积加权总进度，旧任务为空时按进度行总量或等权兜底。



## 9. LLM 与字幕流水线

### 9.1 faster-whisper 转录（第二阶段已落地）

当前实现来自用户旧的手动下载 / 转录工作流并经本机 faster-whisper-xxl 1.1.1 `--help` / `--version` 核实：模型默认 `large-v3-turbo`，下拉可选 16 个受支持模型；`--device cuda`、`--compute_type float16`、语言默认 `en` 并允许自由填写语言代码或英文名（留空时省略 `--language` 使用自动检测）、`--task transcribe`、`--sentence`、`--vad_filter true|false`（默认 true）、`--vad_method silero_v5_fw`、`--beam_size 5`、`--best_of 5`、`--temperature 0`、`--condition_on_previous_text true`、`--print_progress`、`--output_format srt`、`--output_dir <暂存目录>`、`--beep_off`（关闭工具完成提示音）；默认添加 `--batched`（位于 `--beam_size` 之前，与旧工作流一致），用户取消勾选时省略该参数即 sequential。一次运行只处理一个本地媒体文件。`FasterWhisperAdapter` 验证工具路径、输入文件、输出目录和结果 SRT；`ProcessRunner` 负责 6 小时超时、进程树取消、并行 stdout / stderr。`--print_progress` 格式不解析成假百分比，活动状态使用 `ProgressRing` 转圈动画，原始输出逐行进入任务 / 步骤日志。

输出路径不是直写用户字幕：`TranscriptionFiles` 定位最新的匹配媒体（仅在 `WorkingDirectory\{videoId}` 子目录按清理后的标题匹配 `.mkv` / `.mp4` / `.webm` / `.mov` / `.m4v` / `.avi` 与常见音频格式，多候选取最后修改时间最新者；创建任务前要求已配置工作文件夹和字幕目录），用临时目录接收 SRT；`SrtParser` 先规范化零时长字幕块（结束等于开始时前后各可延长 0.1s，两侧都被时间 0 或相邻字幕阻挡才丢弃），再验证非空、序号递增、时间码和正文，把修改后的临时文件内容写回后 `File.Move` 到 `SubtitleDirectory\{Code}.srt`，然后才记成功。目标已存在时跳过工具调用，转录步骤按成功处理，不覆盖用户字幕。退出码 0 正常成功；Windows `0xC0000409`（.NET `int` 为 -1073740791 / `unchecked((int)0xC0000409)`）仅在非空 SRT 已生成时按 `SucceededWithWarning` 计成功并保留真实退出码；其他非零退出码一律失败。旧脚本的自动编解码偏好 / 1080p60 上限与下载命名规则没有复制到下载步骤；下载仍沿用实时格式探测与用户选择，转录可由同一任务在下载后自动接续，也可只对已有本地媒体执行。

应用不实现字幕预览或编辑器；系统已有字幕编辑器，字幕通过既有“打开… → 英文字幕 / 中文字幕”交给默认关联程序。`SrtParser` 只解析暂存转录结果，修复可延长或可丢弃的零时长块并验证非空、序号、时间码和正文，再允许其移动到 `{Code}.srt`；不向 UI 暴露预览集合。

### 9.2 LLM 翻译与中文字幕后处理（已落地）

1.1 的 LLM 翻译由外部 VideoCaptioner CLI 完成模型请求，应用不直接调用供应商 SDK，也不保存供应商协议细节。职责拆分：

- `LlmTranslationProfile` / `LlmProfileValidation`：配置模型（含按用户要求明文保存的 API Key）与字段校验；全局 `LlmBatchSize` / `LlmThreadCount` 由独立校验规则约束。运行时从当前设置的对应配置读取 API Key，只通过子进程环境传递并在日志写入前脱敏。
- `ILlmConnectionChecker` / `OpenAiCompatibleLlmConnectionChecker`：检查 OpenAI 兼容 `/models` 连接并返回临时模型列表；只在对话框 ViewModel 中存在，不持久化列表。
- `VideoCaptionerExecutor`：统一生成 CLI 参数、子进程环境、隔离用户目录与临时配置，经 `ProcessRunner` 执行 `subtitle` 命令；错误摘要与超时由它返回。
- `VideoCaptionerJsonParser`：解析 VideoCaptioner 的逐条 JSON 结果，缺条 / 多余键按约定交给流水线处理。
- `SubtitleTranslationPipeline`：组织初次调用、空条目批次返工、英文回退、时间码修复与警告汇总，输出结构化 `SubtitleCue` 列表；合并译文时通过可选委托只对成功翻译的片段执行后处理，回退的英文原文不处理后处理。
- `SubtitleTranslationService`：从请求的后处理选项与自定义词表构造 `ChineseSubtitlePostProcessor`，在暂存结果和 SRT 渲染校验前执行后处理。
- `DownloadJobService`：只负责翻译任务的配置快照、独立队列、取消、重试、阶段交接与终态回写。

实际 CLI 参数以本机核实结果为准：`subtitle <input.srt> --config <任务私有 toml> --no-optimize --no-split --translator llm --target-language zh-Hans --model <模型> --api-base <地址> [--prompt-file <提示词文件>] --thread-num <1–50> --batch-size <5–50> --format json -o <暂存 json> -v`。优化和断句必须显式关闭，否则 VideoCaptioner 默认会额外调用 LLM。API 地址、模型、目标语言与批处理参数全部由显式参数覆盖，子进程还会得到与本次配置一致的 `OPENAI_API_KEY` / `VIDEOCAPTIONER_LLM_API_KEY` 等环境变量；API Key 不写入参数、TOML 或日志。提示词使用支持 UTF-8 多行文本的 `--prompt-file`，被嵌入 VideoCaptioner 内置翻译要求的术语与要求段，不替换内置系统提示词；空提示词省略该参数。

VideoCaptioner 默认会读取用户自己的配置并把翻译缓存、请求日志写入用户配置目录，而其翻译缓存键不包含提示词。每次翻译尝试因此使用独立暂存目录和重定向的 `USERPROFILE` / `HOME` 等用户目录；`--config` 指向应用生成的空配置，只传递本次显式设置。这样不会让用户已有的 VideoCaptioner 配置或旧提示词缓存影响结果，也避免把源字幕、提示词和翻译结果写进用户平时的 VideoCaptioner 请求日志；任务结束时清理整个暂存目录（包括隔离的配置、缓存与日志）。

结果处理规则：

- 源字幕 `{Code}.srt` 只读，结果写入暂存 `translated-zh.srt`，最终移到 `{Code}-zh.srt`，不覆盖已有目标。创建任务时目标已存在会禁用翻译开关；运行期间出现目标则不移动暂存结果并给出警告。
- 以 JSON 键按片段位置映射（兼容源 SRT 保留非连续原序号）；最终 SRT 始终使用源片段的序号、顺序与时间码。返回的时间码缺失或与源不一致时直接修复为源时间码并警告，不返工。
- 返回的 `translated_subtitle` 缺失或为空白时，按原始 `batchSize` 分组，仅对空条目重新生成子 SRT 并最多返工一次。返工仍无译文或返工调用异常时，该条目使用英文原文并计入可见警告，任务以 `SucceededWithWarning` 交付。
- 初始翻译进程失败、初始 JSON 根结构无法解析或没有结果文件时，翻译步骤失败且不生成正式目标；认证、配额等错误不进入无限重试。额外键被忽略并警告。
- 渲染后的 SRT 再经 `SrtParser.Parse` 校验；取消终止整个进程树，关闭应用遗留的任务由启动恢复标为 `Interrupted`，不自动把候选文件视为成功。

中文字幕后处理位于 `SubtitleTranslationPipeline` 合并译文之后、`SubtitleTranslationService` 渲染并校验 SRT 之前，由 `ChineseSubtitlePostProcessor` 对每条成功翻译的片段逐行按固定顺序执行：① 自定义文本替换（按用户词表顺序执行 `string.Replace`，替换内容为空表示删除）；② 内置标点清洗（沿用约定规则：`"。 "→"。"`、`"？ "→"？"`、`"！ "→"！"`、`"。"→" "`、`"，"→" "`、`"、"→" "`、`"..."→"…"`、`"……"→"…"`、`"  "→" "`，随后折叠连续空格并去掉行首尾空白）；③ 繁体转简体（通过 `ITraditionalToSimplifiedConverter` 调用纯托管 OpenCC 包的 `t→cn` 转换，只做字符级简繁转换与 OpenCC 自带的少量消歧词组，不做台湾 / 香港地区词汇替换）。处理后为空的行会被移除；若整条片段处理后为空，则保留处理前的译文，避免生成空字幕块。时间轴、序号与原始英文字幕保持不变，回退为英文的片段不参与后处理。OpenCC 依赖版本固定在 `Directory.Packages.props`，转换实现在 `OpenCcTraditionalToSimplifiedConverter` 中并加锁串行访问共享转换器；词典与许可说明见 `THIRD-PARTY-NOTICES.md`。

### 9.3 手动文本处理（已实现）

“文本处理”页面面向已存在的本地文本 / 字幕文件，与任务内的翻译后处理共享同一套规则与转换器，但不受任务队列控制，也不修改已有任务或原始文件：

- 文件类型与编码：文件选择器仅列出 `.srt`、`.vtt`、`.ass`、`.ssa`、`.lrc`、`.txt`；`TextFileProcessingService` 读取时识别 UTF-8（有无 BOM）、UTF-16 LE / BE BOM 并用严格解码，保存时保留原编码与 BOM 设置；单个文件上限 10 MB，超过上限、无效 UTF-8、包含 NUL 的二进制内容或不存在文件分别返回明确错误，不静默写入损坏结果。
- 独立操作：`TextToolsViewModel` 提供三个独立命令，每次只为 `TranslationPostProcessingOptions` 打开一个开关：自定义文本替换（传入设置词条快照）、标点清洗或繁体转简体；三项不会自动串联，也不会自动作用于上一次的处理结果。文件内容按行处理并保留原始换行符（CRLF / LF / CR）、空行与行尾换行；替换与繁简转换保留行首尾空白，标点清洗沿用既有清洗规则（含首尾空白整理）。
- 直接执行与自动保存：点击某一行的“浏览…”按钮后选择文件，随即只运行该行操作；`TextToolsViewModel` 通过 `ITextFileProcessingService` 在后台读取、处理并保存，OpenCC 等 CPU 处理通过 `Task.Run` 离开 UI 线程。`SaveInPlaceAsync` 先把原文件原子复制为同目录的 `{源文件名}.bak`（重复执行仅保留最新的一个 `.bak`，覆盖旧备份），再以临时文件 + `File.Move(overwrite: true)` 将处理结果写回原文件，不改变文件名。处理中显示居中不确定 `ProgressRing` 并禁用按钮，成功或失败通过全局 Toast 提示，页面内不保留文件摘要、结果预览、错误条或“另存为”步骤。
- 页面状态：仅保留按钮禁用态（处理中或没有替换词条时禁用自定义替换）与居中进度环；设置词条在对话框中被修改后，通过 `SettingsViewModel.PropertyChanged` 立即刷新自定义替换按钮可用性。页面上不显示空态、说明文案或词条管理入口。

## 10. 用户脚本与安全边界

自定义脚本等同于允许执行本机代码。应用应：

- 明确显示脚本路径、解释器、参数、工作目录和启用状态；
- 仅执行用户主动配置并信任的脚本；
- 提供禁用和测试功能；
- 将脚本退出代码、输出和错误记录到任务日志；
- 支持超时和取消；
- 默认不以管理员权限运行；
- 不自动执行从 YouTube 元数据、字幕文本或 LLM 输出中取得的命令 / 脚本。

不要声称脚本执行可被完全沙箱隔离。普通桌面进程执行 PowerShell / Python 脚本，通常具有当前用户权限。

## 11. 错误处理与可观测性

错误分层：

1. **用户输入错误**：在 UI 提示，不创建任务。
2. **配置错误**：工具未安装、路径无效、API Key 缺失；显示可操作的修复提示。
3. **可恢复任务错误**：网络中断、限速、临时文件占用；记录原因，由策略或用户重试。
4. **不可恢复任务错误**：参数错误、认证失败、输入损坏；标记 Failed，不无限重试。
5. **应用级错误**：记录结构化日志，尽可能保护用户数据并显示错误报告入口。

每个任务日志至少包括 Job ID、工具、参数摘要（隐藏密钥和敏感值）、开始 / 结束时间、退出代码、错误摘要和输出路径。

日志不能记录 API 密钥、授权令牌或用户不希望记录的敏感信息。日志写入失败时也不能递归触发无限异常。

任务日志由 `FileJobLogWriter` 写入 `%LOCALAPPDATA%\DioriteManager\logs\jobs\{jobId:N}.log`（打包运行时使用应用本地重定向目录）。唯一日志按阶段记录 Job ID、Attempt、Tool、Started、Stage、Video ID、工作目录、选项摘要、运行中的 `[stdout]` / `[stderr]` 输出行、耗时、找到的输出文件数、Finished、Status、退出码与错误摘要；数据库 `DownloadJobs.LogPath` 保存路径。不再创建或记录步骤级日志。`YtDlpDownloader` 通过 `ProcessRunner` 逐行回调把输出交给 `DownloadJobService` 的单一泵，按当前已排队行成批追加；终端回车刷新只在日志中保留每路流最新一行。单任务流式正文上限为 `DownloadJobService.MaxStreamedOutputCharacters`（2,000,000 字符），达到后继续读取并丢弃后续输出行、写入 `output truncated` 标记。`FileJobLogReader` 用 `FileShare.ReadWrite | FileShare.Delete` 共享读取末尾最多 200,000 个字符。删除终态任务时，`FileJobLogWriter.DeleteJobLogsAsync` 按 job id 删除任务日志并清理旧版本遗留的同名目录；遇到 `IOException` / `UnauthorizedAccessException` 返回失败提示并保留任务记录。删除播放列表、移除视频保留磁盘任务日志。

转录步骤使用同一日志泵：记录源媒体、目标字幕、VAD / batched 等选项与 `Duration` / `Warning` / `Subtitle` / `Finished` / `Status` / `ExitCode`；faster-whisper 的 stdout / stderr 以同样前缀实时追加到同一任务日志。失败时捕获 `InvalidDataException`（畸形 SRT）与一般异常，将摘要截断至 1800 字符并写入任务日志；取消或应用关闭时仍通过进程树终止与启动恢复区分 `Cancelled` / `Interrupted`。任务日志先包含下载阶段，再在其后追加转录阶段；交接处写入 `Stage completed: Download`、`Next step: Transcribe`，因此一个日志窗口可按顺序查看完整流水线。

翻译步骤继续使用同一日志泵：记录源 / 目标字幕、配置摘要（模型、目标语言、批处理大小、并发数、是否使用自定义提示词与 `postProcess(custom=…, sanitize=…, traditionalToSimplified=…)` 开关，不记录 API 地址、词条内容或密钥）、退出码与 `Duration` / `Retried batches` / `Fallback cues` / `Repaired timecodes` / `Warning` / `Subtitle` / `Finished` 摘要。CLI 的 stdout / stderr 流式写入任务日志，服务层在写入前会以本次 API Key 原文及常见 `Authorization: Bearer …` / `api_key=…` 形式脱敏；配置、提示词全文和密钥不进入日志。阶段交接可写 `Stage completed: Transcribe` / `Next step: Translate` 或 `Stage completed: Download` / `Next step: Translate`。

## 12. 测试策略

### 单元测试

- 任务状态转换是否合法；
- 重试是否保留历史尝试；
- 播放列表去重和顺序更新；
- 播放列表二位代码的自动编号、数字自定义代码后的顺延、重复自定义代码与长度校验；
- 任务仓库的队列状态、进度 / ETA 镜像、活动任务去重和启动恢复；
- 真实 yt-dlp `formats` 数据的 codec 归一化、HTTP(S) 过滤、视频 / 音频流与质量选项生成（含 `filesize` / `filesize_approx` 下载大小与展示标签）、无可用格式回退；
- 探测得到的准确 `format_id` 到 `-f` 选择器的组装、旧任务 legacy 回退、进度行解析、输出类别检查；
- 任务 worker 的完成、失败、进度落库和日志写入，运行中取消、排队中取消、重试递增 AttemptNumber 与旧行保留；
- 中断恢复的候选输出文件 / 临时文件检查，不把候选文件当作成功；
- 单视频完整元数据 JSON 的发布日期回退、原始说明 / 章节解析、缺失可选字段与错误响应；
- 简介模板的单次占位符替换、未知花括号保留、缺失标题 / URL / 发布日期、空 `{custom}` 与空模板 / 空结果；章节时间戳格式化；
- 视频说明、发布日期、详情更新时间和章节（含二次刷新整体替换）的 SQLite 持久化，以及 `VideoMetadataService` 的 yt-dlp 传参、成功映射、URL 缺失、异常与取消；
- 进度解析器对边界输入的处理；
- 字幕时间轴和结构验证；
- LLM 配置字段、全局翻译批处理大小 / 并发数的 5–50 与 1–50 边界校验，API Key 在本机设置文件中明文往返，且不进入任务记录和日志；
- LLM 连接检查的 `/models` 地址归一化、Bearer 认证、模型 ID 去重排序、非成功状态 / 无法识别响应 / 超时错误，以及错误文本中的 API Key 脱敏；
- VideoCaptioner 参数、子进程环境、隔离用户目录、提示词文件、超时 / 非零退出；
- 翻译 JSON 的缺条 / 空译文 / 多余键 / 时间码变化处理，空批次只返工一次后回退英文、警告汇总、原时间码与序号保留；
- 中文字幕后处理：自定义词条顺序与删除、空行移除与整条空结果保护、内置标点清洗与空白折叠、繁体转简体的字符转换与地区词不替换、开关关闭时不处理、回退英文字幕不处理后处理，以及任务快照 / 重试克隆与设置词条校验；
- 手动文本处理：独立替换 / 清洗 / 繁简转换各自只执行自身规则，保留 CRLF / LF / 空行 / 行尾换行与替换、转换时的空白，统计行数与修改行数；文件服务覆盖 UTF-8（有无 BOM）与 UTF-16 LE BOM 的读取 / 保存编码保持、无效 UTF-8、二进制内容、超过 10 MB、缺失文件、临时文件替换且不残留临时文件；
- 翻译任务快照、源 / 目标字幕约束、阶段交接（下载 → 转录 → 翻译）、取消、中断、重试克隆和带警告完成；
- 配置验证和参数构造。

### 集成测试

使用测试专用的假进程 / Mock 可执行程序模拟：

- 正常输出并退出 0；
- stdout 和 stderr 同时大量输出；
- 非零退出代码；
- 输出不完整或格式异常；
- 长时间不退出；
- 用户取消；
- 启动后崩溃；
- 创建子进程后被终止；
- 输出文件缺失或损坏。

当前测试专用的 `tests/DioriteManager.FakeProcess` 提供 `--flat-playlist --dump-single-json` 播放列表夹具、`--skip-download --dump-single-json` 的真实结构格式夹具（含 HLS 重复项、视频 / 音频专用格式）、`--progress` 下载模式（进度行 + 创建视频 / 缩略图 / `.description` 输出）、并发 stdout / stderr、非零退出、崩溃、超时子进程等模式；`YtDlpFormatProbeTests`、`YtDlpDownloaderTests` 与 `ProcessRunnerTests` 直接执行该替身程序。`YtDlpVideoMetadataTests`、`VideoDescriptionTemplateRendererTests`、`VideoMetadataServiceTests` 及仓库元数据测试使用 JSON 夹具 / 内存替身覆盖不依赖网络的路径。真实 yt-dlp 网络探测和下载参数验证作为人工 / 可选测试，不进入 CI。

翻译测试通过内存 / 脚本化 executor 覆盖全部业务规则；`VideoCaptionerExecutorTests` 用进程替身检查命令参数、环境与隔离目录。开发验证另用本机真实 VideoCaptioner 二进制配合本地假 OpenAI 服务验证过正常翻译、空批次返工、二次仍空后回退英文、提示词传递、缓存隔离与密钥不入日志，不依赖真实 API Key 或外网；该真实二进制契约验证不作为 CI 前置条件。

CI 不应依赖真实 YouTube、真实 API Key、GPU 或大型模型。真实工具的端到端测试应作为开发者本机手动 / 可选测试。

### UI 测试

重点验证应用启动、导航、列表更新、任务状态显示、错误提示和高频进度更新时 UI 仍可响应。当前已做的人工实际窗口回归包括：最小 / 默认 / 宽窗口下设置页自适应；设置自动保存、无效路径不写入、主题即时切换；右上角通知自动消失；自定义代码顺延；真实 yt-dlp 在创建任务对话框中返回并显示实际 codec / 质量 / format id，切换 codec 后质量列表随之更新；假 yt-dlp 任务从“下载中 (45.5%) / ETA”到“已完成”；在任务中心取消运行中 / 已排队任务，失败 / 取消任务重试为第 2 次尝试并保留第 1 次；查看完整多行日志；最小窗口下创建任务对话框滚动。主导航壳回归：标题栏按钮展开 / 收起（标题栏不显示图标）、紧凑状态选中指示、动态播放列表选择与数量、文本处理 / 日志 / 设置切换、最小宽度自动紧凑与覆盖层、浅 / 深色标题栏按钮同步，以及新建播放列表对话框入口（取消，不写入数据）。全窗口 Mica 与 ToggleSwitch 回归：Win11 下主页、详情、设置、文本处理页的内容画布与侧栏连成同一片 Mica，无额外灰色内容层；设置页“任务完成时发送系统通知”的开关显示“开 / 关”文案，文字位于开关左侧；关闭时滑块在左、重新开启后滑块在右，状态与文案一致。文本处理与词表回归：文本处理页仅显示三条操作行（图标 + 名称 + “浏览…”），无额外文案、文件摘要、结果预览或词条入口；点击“浏览…”选文件后直接执行对应单项，原文件覆盖为处理结果并保留唯一的同目录 `.bak` 备份，成功 / 失败经全局 Toast 提示；设置页“自定义文本替换”与 LLM 配置卡片标题列在 150% DPI 下与相邻 `SettingsCard` 对齐，词条管理对话框可打开并显示空态 / 词条列表 / 编辑态（取消与保存） / 删除。LLM 配置界面回归：设置页显示 VideoCaptioner 路径、LLM 配置区和全局 5–50 / 1–50 滑杆；添加对话框提供“检查 LLM 连接”与临时模型下拉，空字段校验正常且 API Key 不回显；创建任务翻译页在目标中文字幕已存在时禁用翻译开关并显示提示。播放列表同步与编辑回归：一个播放列表同步中切换到另一个时不显示上一播放列表的进度 / 取消状态，同步按钮可用且可启动独立同步；编辑播放列表对话框字段顺序为播放列表名称、YouTube URL、工作文件夹、字幕文件夹、视频简介模板、LLM 翻译提示词。视频元数据与模板回归：通过真实 yt-dlp 刷新单个视频后，原始说明、发布日期、详情更新时间和章节集合持久化；模板渲染的复制结果使用该视频的真实 URL 和发布日期，真实原始说明的剪贴板内容与持久化文本一致；刷新期间行内进度可见，刷新前说明 / 日期缺失、无章节等情况显示明确提示且不会复制半成品。WinUI 自动化测试可后续加入，不应阻塞第一阶段核心架构建立。

## 13. MVP 范围建议

第一版范围及截至 2026-12-23 的落地状态：

1. 主窗口、导航壳和播放列表 CRUD —— 已完成（原生 TitleBar + 可展开 / 收起的 NavigationView、动态播放列表分组、菜单入口、自适应设置和临时通知；通过 Windows App SDK 重定向保证单实例，只激活已有主窗口）。
2. YouTube 播放列表导入 / 同步 —— 已完成（只读同步、缩略图缓存；只追加 / 更新，不删除本地已有条目）。
3. 视频列表和基础元数据 —— 已完成（行操作菜单、复制菜单、自动预取原始说明 / 发布日期 / 章节并支持手动刷新后备、自定义代码、`{custom}`、手动状态、移除；视频行的“打开…”已接入视频 / 原始说明 / 英文字幕 / 中文字幕，只在 `{videoId}` 子目录按清理后的标题定位媒体与说明，字幕按二位代码定位）。
4. yt-dlp 下载任务 —— 已完成（真实格式探测后的精确格式选择、任务持久化、有界队列、进度、输出类别检查、每任务文件日志）。
5. 任务中心、状态、进度和日志 —— 已完成日志界面重做：卡片式任务列表、完成 / 活动 / 失败状态图标、直接“删除”按钮及真实任务日志、等宽不换行日志窗口、运行中自动刷新、系统关联“打开文件”和下载期间真实逐行落盘；取消、重试和内部 JobStep 状态跟踪保留，步骤详情 / 步骤日志 UI 已移除。日志筛选 / 搜索仍未实现。
6. SQLite 持久化与启动后的中断任务识别 —— 已完成最小链路：`Running` / `CancelRequested` → `Interrupted`、候选输出 / 部分文件检查记录、`Queued` 重新入队、用户从任务中心重试并保留旧尝试；不做自动成功判定或自动重试。
7. 文本模板保存和一键复制 —— 已完成：模板文本、`{custom}` 与单视频全部占位符渲染已实现，“由模板生成的简介”可从视频行一键复制。模板只保存在播放列表自身；独立的模板库页面、套用下拉框和 `Templates` 表已完整移除。

第一阶段原规划中尚未完成的只剩日志页的日志筛选 / 搜索（日志窗口仍可查看单个任务）。第二阶段已完成 faster-whisper 转录与 VideoCaptioner LLM 字幕翻译，并统一为同一任务的步骤，可与下载一次性创建并按顺序自动执行；转录模型下拉与语言自由输入、VAD / batched、翻译 LLM 配置管理与任务内配置选择均已接入。用户明确不需要应用内字幕预览（系统有字幕编辑器），因此预览 UI 已移除。翻译结果的应用内“中文字幕后处理”（自定义替换、内置标点清洗与繁转简）已落地并可在翻译页分别开关，文档中的旧“预留边界、未实现规则”表述应视为已过期。后续为自定义脚本。更复杂的自由 DAG / 并行步骤、设备 / 计算精度设置 UI、转录进度百分比解析、VTT 解析尚未实现，仍不得显示成可点击但没有实际行为的入口。

不要在 MVP 阶段实现通用 DAG 编辑器、插件市场、跨设备同步、服务端或微服务。

## 14. 架构决策记录（ADR）

| ID | 决策 | 理由 | 状态 |
|---|---|---|---|
| ADR-001 | C# + .NET 10 | 异步、进程、数据库和 HTTP 生态适合协调型桌面应用 | Accepted |
| ADR-002 | WinUI 3 + XAML | Windows 原生 Fluent Design 体验 | Accepted |
| ADR-003 | SQLite + EF Core | 单机结构化数据、事务和迁移 | Accepted |
| ADR-004 | MVVM | 分离 UI 与业务逻辑 | Accepted |
| ADR-005 | 模块化单体 | 保持简单部署和清晰边界 | Accepted |
| ADR-006 | Channel + Worker 调度 | 异步排队、有限并发和背压 | Accepted |
| ADR-007 | 外部程序通过 Adapter + ProcessRunner 执行 | 统一进程生命周期、日志和错误处理 | Accepted |
| ADR-008 | 任务首版仅在应用进程内运行 | 降低 MVP 复杂度；后续再评估后台服务 | Accepted for MVP |
| ADR-009 | MSIX / unpackaged 部署方式 | 需要实测外部工具集成和安装体验 | Open |
| ADR-010 | 应用内通知使用顶层 `InfoBar` 浮层 + ViewModel 定时关闭 | 当前通知是应用内即时反馈，不需要注册系统级后台通知；复用 WinUI 原生控件，不新增依赖 | Accepted for MVP |
| ADR-011 | 设置变更自动校验并保存，无单独保存按钮 | 主题立即生效，路径 / 主题修改免去额外步骤；450ms 防抖和串行写入避免频繁写入与竞争 | Accepted |
| ADR-012 | yt-dlp 的合流、缩略图 PNG 转换由 yt-dlp 自身后处理完成 | 应用只传递 yt-dlp 参数，不重复实现媒体处理，也不直接配置 FFmpeg 路径；工具自身的运行依赖由工具负责 | Accepted for MVP |
| ADR-013 | 创建任务的视频 / 音频流选项由实时 yt-dlp 格式探测结果生成，并持久化精确 format id | 不同视频可供选择的 codec / 质量并不同；探测+精确 `-f` 选择器避免把概念图示例硬编码成不存在的选项，也验证传递的 yt-dlp 参数 | Accepted |
| ADR-014 | 下载重试通过新的 `DownloadJob` 行保留尝试历史 | `AttemptNumber` 递增 + `RetryOfJobId` 指向旧行即可保留原失败 / 取消记录；避免为当前单一任务类型提前建立独立 JobAttempt 表 | Accepted for MVP |
| ADR-015 | 主壳使用 WinUI 原生 `TitleBar` + `NavigationView` | 标题栏内建面板开关含 `AnimatedGlobalNavigationButtonVisualSource`，NavigationView 提供一致的展开 / 收起过渡、分层分组、选中指示器、键盘与无障碍行为；复用 Gallery 同款标准控件，移除自绘双侧栏和手写 Storyboard | Accepted |
| ADR-016 | 播放列表同步保持轻量；完整视频元数据由 Application 后台逐个经统一 `YtDlpAdapter` 预取，手动刷新作为后备，模板渲染放在 Application 层 | 每个视频描述 / 章节的完整探测耗时且数据量大，同步请求保持快速；打开或同步后在后台补齐详情，使复制通常无需等待或手动刷新。原始 `Description` 与模板输出保持分离，渲染器单次替换并在缺失必填数据时失败，避免写入半成品或二次展开用户数据 | Accepted |
| ADR-017 | 日志“移除”只删数据库中的终态任务和级联步骤，保留磁盘日志与播放列表下载状态 | 符合“只移除引用，不擅自删除用户磁盘文件”的规则；活动任务禁止移除以避免与 worker 竞争，日志仍可用系统关联程序打开 | Superseded by ADR-022 |
| ADR-018 | `IFileLauncher` 交给 Windows 前解析打包虚拟路径的最终物理路径 | MSIX 的 LocalAppData 虚拟重定向只对包内进程有效；外部查看器收到虚拟别名会显示空内容，解析至物理路径后无需迁移数据并可打开真实非空日志 | Accepted for MVP |
| ADR-019 | 转录复用 `DownloadJobs` + `JobSteps`，以 `Kind` / `StepType` 区分而不新建第二套任务表 | 复用已有队列状态机、重试链、删除、日志和历史展示；表/类名保留为历史名称，旧行迁移为 Download | Superseded by ADR-024 |
| ADR-020 | 转录采用旧工作流的 faster-whisper 参数、跳过已有 SRT 和已知崩溃容错，但输出到现有字幕目录 `{Code}.srt` | 保留用户已验证的 GPU / 模型约定和异常退出语义，同时兼容现有英文字幕打开路径；暂存 + SRT 校验 + 不覆盖已有文件保证不写坏源字幕 | Accepted for MVP |
| ADR-021 | 使用自定义 `Program.Main` + Windows App SDK `AppInstance` 重定向实现单实例，并以 InfoBar 的原生叠层符号统一任务状态图标 | 在创建窗口、DI 和数据库上下文之前判定实例，第二次启动不做无效初始化；原生符号避免自绘图标与全局通知在尺寸、形状和主题色上不一致 | Accepted for MVP |
| ADR-022 | 日志页“移除”改名“删除”，删除终态任务时同时删除任务日志并清理旧版本步骤日志目录；所有删除 / 移除确认使用红色 critical 警示 | 任务日志是应用自有诊断文件，不应随数据库记录删除后成为无法管理的残留。先删文件再删记录可在文件被占用时保留可重试入口，路径仅从 job id 推导以避免任意文件删除；播放列表 / 视频删除仍保留磁盘日志 | Accepted for MVP |
| ADR-023 | 删除确认统一由 `DestructiveConfirmationDialog` 提供红色 InfoBar，仅主操作使用红色原生派生按钮，取消保持中性并取得初始焦点 | 复用原生 ContentDialog 模板与 DefaultButtonStyle；`DefaultButton=None` 避免默认按钮被套用 Accent 蓝色、局部资源仅作用于红色主按钮，避免悬停将取消染红，也避免两个填充按钮同时竞争注意力或 Enter 默认执行破坏性操作 | Accepted for MVP |
| ADR-024 | 一个“创建任务”统一选择并编排下载 / 转录 / 翻译步骤，每个任务使用多个有序 `JobStep` 但只有一个任务日志 | 用户要一次设置后自动完成整个流程；`JobSteps` 只作内部编排和状态，日志与 UI 不再按步骤拆分。前一步成功后同一任务自动转交下一步骤的 worker；失败 / 取消 / 中断时未开始步骤明确标 `Skipped`，避免拆任务或伪造成功 | Accepted |
| ADR-025 | 完整移除独立模板库，模板只保存在播放列表的简介模板 / 翻译提示词文本中 | 简介文本本身就是模板，独立名称、类型、套用关系与 `Templates` 表是重复抽象。新增迁移删除该表，保留播放列表文本与现有占位符渲染 | Accepted |
| ADR-026 | 设置自动保存成功保持静默、业务成功提示保留；输入焦点支持点击空白清除；转录模型可选、语言自由输入 | 自动保存每次成功都弹提示会造成噪声，因此仅抑制“设置已保存”；业务操作仍需明确反馈。空白点击不丢焦点是 WinUI 文本框的默认行为，需应用级指针行为补齐；faster-whisper-xxl 支持多模型与语言代码 / 英文名，固定默认值限制用户能力 | Accepted |
| ADR-027 | LLM 字幕翻译通过 VideoCaptioner CLI 执行，使用 JSON 中间结果、空批次单次返工 / 英文回退和源时间码优先；LLM 配置与 API Key 一起明文保存在本机设置 | 复用已配置的 VideoCaptioner LLM 能力而不在应用内重复实现供应商调用；JSON 比 SRT 更明确地暴露空译文；隔离用户目录规避不包含提示词的缓存键和请求日志污染；按维护者要求不使用 Windows 凭据管理器或加密；API Key 只进入子进程环境并在日志写入前脱敏；结构化片段到 SRT 渲染之间为后续后处理留出边界 | Accepted |
