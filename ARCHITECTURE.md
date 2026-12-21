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
│   │   ├── Templates/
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

## 5. 核心领域模型

初始实体建议如下；字段可随实际功能调整，但不得在未评估数据迁移影响前随意重命名或删除持久化字段。

### 5.1 Playlist

表示用户在应用中创建的播放列表或工作集合。

可能字段：

- `Id`：内部主键。
- `Name`：用户显示名称。
- `SourceUrl`：可选的 YouTube 播放列表 URL。
- `CreatedAtUtc` / `UpdatedAtUtc`。
- `LastSyncedAtUtc`：最近一次同步时间。
- `ThumbnailPath`：可选的本地缩略图路径。

### 5.2 Video

表示视频的全局基础资料。

可能字段：

- `Id`：内部主键。
- `Platform`：平台标识，初期主要为 YouTube。
- `ExternalId`：平台视频 ID；对同一平台应唯一。
- `Title`、`Duration`、`Url`、`ThumbnailUrl` 等元数据。
- `MetadataUpdatedAtUtc`。

不要用标题作为视频唯一标识；标题可能变化，也可能重复。

### 5.3 PlaylistItem

表示 Video 在某个 Playlist 中的成员关系。

可能字段：

- `Id`、`PlaylistId`、`VideoId`。
- `Position`：播放列表中的位置。
- `AddedAtUtc`。
- 播放列表维度的备注或覆盖信息（确实需要时再加入）。

同一视频可以出现在多个播放列表中。不要为了重复出现而复制 Video 的基础资料。

### 5.4 Job 与 JobStep

`Job` 表示一次用户请求的处理工作，例如“下载这个视频”或“执行完整字幕流程”。`JobStep` 表示其中一个具体步骤，例如下载、转录、翻译或导出。

Job 可能字段：

- `Id`、`PlaylistItemId` 或 `VideoId`（视任务目标而定）。
- `Kind`：Download / Transcription / Translation / Script / Workflow 等。
- `Status`、`Progress`、`CreatedAtUtc`、`StartedAtUtc`、`FinishedAtUtc`。
- `LogPath`、`ErrorCode`、`ErrorSummary`。
- `AttemptNumber` 或与 JobAttempt 的关联。

JobStep 可能字段：

- `Id`、`JobId`、`StepType`、`Sequence`。
- `Status`、`Progress`、开始 / 结束时间。
- `InputPath`、`OutputPath` 或结构化输入 / 输出引用。
- `ToolName`、`ExitCode`、`ErrorSummary`。

重试时保留原始尝试记录，不要静默覆盖失败尝试。第一版可以采用 Job + JobAttempt / JobStep 的简化模型，不必设计通用 DAG 引擎。

### 5.5 Templates

至少区分：

- `TextTemplate`：视频简介、发布描述等可复制文本。
- `PromptTemplate`：字幕翻译或文本处理使用的 LLM 提示词。

模板需要名称、正文、用途、创建和更新时间。用户模板不应被应用升级覆盖。

## 6. 任务调度设计

### 6.1 基本模型

任务系统由以下部分组成：

- `JobService`：创建、查询、取消、重试任务。
- `JobScheduler`：把可运行任务分发给对应类别的 Worker。
- `Channel<T>`：在生产者和 Worker 之间传递任务请求。
- `Worker`：执行一种任务类型或一类适配器。
- `ProcessRunner`：执行外部进程并产生输出事件。
- `JobRepository`：持久化状态变化。

不同任务类型使用独立的有界队列或等价的非阻塞分发策略，避免某一类任务的并发槽位被占满时阻塞其他类别任务。

建议首版并发默认值（均应可配置）：

| 类别 | 初始并发上限 | 原因 |
|---|---:|---|
| yt-dlp 下载 | 2 | 避免无节制并发和网络 / 磁盘压力 |
| faster-whisper 转录 | 1 | 控制 GPU 显存和模型资源占用 |
| LLM 翻译 | 2 | 初始保守值，后续按 Provider 限流调整 |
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

### 6.3 任务恢复

应用启动时：

1. 查询数据库中遗留为 `Running` 或 `CancelRequested` 的任务。
2. 将其标记为 `Interrupted`，记录应用重新启动时的时间和恢复原因。
3. 检查已知输出文件是否存在、大小是否稳定、是否通过轻量校验。
4. 不得仅凭文件存在就判定任务成功。
5. 由用户选择重试 / 重新运行；未来可以按工具能力增加自动恢复策略。

第一版任务 Worker 与 UI 同属应用进程，因此应用退出时不能承诺任务继续运行。应用关闭策略（提示用户、请求取消或最小化到托盘）属于待产品决策。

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

设置页应能配置：

- yt-dlp 可执行文件路径；
- faster-whisper 启动命令 / 可执行文件路径；
- ffmpeg / ffprobe 路径（如需要）；
- Python 解释器路径（如用户使用 Python 脚本）；
- 默认工作目录、下载目录和字幕目录。

提供“浏览”“检测”“显示版本”“测试运行”等操作。不要假设所有用户都安装在同一个目录。

## 8. 数据库与文件一致性

- SQLite 采用 WAL 模式，并设置合理的 busy timeout。
- 数据库操作使用短事务；不要在事务中等待网络、进程或用户交互。
- 使用 `IDbContextFactory<TContext>` 或等价方式创建短生命周期 DbContext；不要跨多个后台任务共享同一个 DbContext 实例。
- 对经常并发更新的任务进度进行节流 / 批量写入，避免每一行 stdout 都触发数据库写事务。
- 对播放列表同步使用事务，避免同步中途失败后留下不完整的列表状态。
- 文件写入优先采用临时文件 + 完成后原子替换（在目标文件系统支持时）。
- 删除文件前先确认引用关系和用户设置；数据库记录删除与物理文件删除应有明确策略。
- 提供数据库备份功能；备份应使用 SQLite 兼容的安全备份方式，不能在数据库活动写入时简单复制主 DB 文件并假定备份完整。

## 9. LLM 与字幕流水线

LLM Provider 只负责模型请求和响应，不负责遍历整个播放列表或直接修改数据库。

推荐职责拆分：

- `SubtitleRepository`：读写字幕文件及元数据。
- `SubtitleParser`：解析 SRT / VTT。
- `SubtitleValidator`：验证序号、时间戳、段落结构和必要约束。
- `ITranslationProvider`：发送待翻译文本并返回翻译结果。
- `SubtitleTranslationService`：组织分块、提示词、Provider 调用、结果合并与校验。

必须保留原始字幕文件。翻译结果写入新的目标文件，不得默认覆盖源文件。

翻译时应保护 SRT / VTT 时间码和结构。优先将字幕拆成带稳定 ID 的文本片段供模型翻译，再按 ID 合并；合并后验证所有 ID、时间轴和段落数量。模型输出不符合格式时应判为步骤失败或进入可见的修复流程，不能静默写入坏字幕。

LLM 请求应支持取消、超时、有限次数重试和速率限制。不要对所有 API 错误盲目重试；认证错误、无效请求和配额耗尽应清楚显示给用户。API 密钥不能写入日志。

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

## 12. 测试策略

### 单元测试

- 任务状态转换是否合法；
- 重试是否保留历史尝试；
- 播放列表去重和顺序更新；
- 进度解析器对边界输入的处理；
- 字幕时间轴和结构验证；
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

CI 不应依赖真实 YouTube、真实 API Key、GPU 或大型模型。真实工具的端到端测试应作为开发者本机手动 / 可选测试。

### UI 测试

重点验证应用启动、导航、列表更新、任务状态显示、错误提示和高频进度更新时 UI 仍可响应。WinUI 自动化测试可后续加入，不应阻塞第一阶段核心架构建立。

## 13. MVP 范围建议

第一版只实现：

1. 主窗口、侧边栏和播放列表 CRUD；
2. YouTube 播放列表导入 / 同步；
3. 视频列表和基础元数据；
4. yt-dlp 下载任务；
5. 任务中心、状态、进度和日志；
6. SQLite 持久化与启动后的中断任务识别；
7. 文本模板保存和一键复制。

第二阶段加入 faster-whisper 与字幕预览；随后再做自定义脚本、LLM 翻译和更复杂的工作流。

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
