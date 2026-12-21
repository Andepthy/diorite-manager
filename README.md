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
- 尚未接入：YouTube 播放列表同步、yt-dlp 下载、任务队列与日志写入、faster-whisper 转录、LLM 翻译。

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

数据库与日志默认位于 `%LOCALAPPDATA%\DioriteManager`。
