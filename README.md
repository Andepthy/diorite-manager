<p align="center">
  <img src="src/DioriteManager.App/Assets/Square150x150Logo.scale-200.png" alt="Diorite Manager" width="112" height="112" />
</p>

<h1 align="center">Diorite Manager</h1>

<p align="center">
  <a href="https://github.com/Andepthy/diorite-manager/actions/workflows/ci.yml"><img src="https://github.com/Andepthy/diorite-manager/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://github.com/Andepthy/diorite-manager/releases"><img src="https://img.shields.io/github/v/release/Andepthy/diorite-manager?label=release" alt="Release" /></a>
  <a href="#环境要求"><img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white" alt="Windows 10 / 11" /></a>
  <a href="#环境要求"><img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
  <a href="#环境要求"><img src="https://img.shields.io/badge/WinUI-3-0078D4" alt="WinUI 3" /></a>
  <a href="#环境要求"><img src="https://img.shields.io/badge/SQLite-3-003B57?logo=sqlite&logoColor=white" alt="SQLite 3" /></a>
</p>

本地优先的 Windows 视频工作流管理器，使用 WinUI 3 与 .NET 10 构建。它同步 YouTube 播放列表，按需下载视频，调用本机 faster-whisper 转录英文字幕、经 VideoCaptioner 做 LLM 翻译，再按模板生成视频简介供复制。数据保存在本机，无账号，也不依赖云端后端。

## 功能

- **播放列表**：同步 YouTube 视频、封面与视频数；大图标 / 列表两种视图；可配置工作文件夹、字幕目录、简介模板与翻译提示词。
- **视频行**：复制模板简介、章节时间戳、URL / 标题 / 原始说明；打开视频、原始说明与中英文字幕；自定义二位代码、手动状态、移除条目与发起任务。
- **任务**：下载、转录、翻译可任意组合，各自使用独立有界队列；翻译支持中文字幕后处理（自定义文本替换、内置标点清洗与繁体转简体，可在翻译页分别开关）；显示进度与剩余时间，支持取消、重试与异常退出后的启动恢复。
- **日志与提醒**：每次任务尝试一份日志，可在应用内查看、交给系统程序打开或随任务删除；任务完成或失败时可选发 Windows 系统通知。
- **文本处理**：选择本地文本或字幕文件，单独运行自定义文本替换、标点清洗或繁体转简体，预览后另存为新文件，不自动覆盖源文件。
- **设置与备份**：yt-dlp、faster-whisper-xxl、VideoCaptioner 路径；LLM 配置、翻译批处理 / 并发参数与自定义文本替换词表（对话框内集中管理）；浅色 / 深色主题；`.dioritebackup` 导出与导入（可包含任务日志与替换词表）。

界面行为与数据规则的细节见 [ARCHITECTURE.md](ARCHITECTURE.md)，技术选型见 [TECH_STACK.md](TECH_STACK.md)。

## 环境要求

安装发行版 MSIX 不需要单独安装 .NET 运行时或 Windows App SDK 运行时：应用以 .NET 自包含方式发布，运行时已打包在安装包内。

- Windows 10 2004（`10.0.19041.0`）或更高版本；Windows 11 使用 Mica 背景，不支持时回退纯色
- 从源码构建：.NET SDK `10.0.405`（由 `global.json` 固定）与 Windows SDK `10.0.26100.0`
- 本地运行 / 调试：启用 Windows Developer Mode，并安装 WinApp CLI（`winapp`）；只还原、构建或运行测试时可不装
- 可选外部工具（可在设置中指定路径，或加入 `PATH`）：`yt-dlp`（同步与下载）、`faster-whisper-xxl`（转录）、`VideoCaptioner`（仅 LLM 翻译）

## 本地构建与运行

本应用是 MSIX 打包（package identity）应用，不能使用 `dotnet run`，也不能直接双击或运行 `bin\...\DioriteManager.App.exe`。本地调试需要通过 `winapp` 以开发模式注册并启动：

```powershell
dotnet restore DioriteManager.sln
dotnet build DioriteManager.sln --no-restore
dotnet test DioriteManager.sln --no-build

# 构建 + 更新 AppX 布局 + 开发模式注册 + 启动
winapp run src\DioriteManager.App\DioriteManager.App.csproj -p:Platform=x64 --no-restore --devtools off --detach
```

- `-p:Platform=x64` 不能省略，否则生成的 AppX 布局缺少运行时文件。
- 自动化场景要带 `--devtools off --detach`，否则命令不会返回；`winapp` 不在 `PATH` 时改用 `%LOCALAPPDATA%\Microsoft\WindowsApps\winapp.exe`。
- `dotnet build` 只更新编译产物。修改 XAML 或代码后需重新执行 `winapp run`；应用为单实例，重新部署前先关闭正在运行的窗口。
- 自检命令、常见问题排查、只部署不启动、常用开发命令与数据库迁移见 [DEVELOPMENT.md](DEVELOPMENT.md)。

应用数据位于 `%LOCALAPPDATA%\DioriteManager`（打包运行时映射到 `...\Packages\DioriteManager.App_v0br03yvacc94\LocalCache\Local\DioriteManager`），包含设置、SQLite 数据库、缩略图缓存和任务日志；请不要手工删除。

## 项目结构

```text
DioriteManager.sln
global.json / dotnet-tools.json / Directory.Build.props / Directory.Packages.props
src/
  DioriteManager.App/              # WinUI 3 界面、MVVM 与组合根
  DioriteManager.Core/             # 领域模型与接口（无外部依赖）
  DioriteManager.Application/      # 应用服务与抽象（仅依赖 Core）
  DioriteManager.Infrastructure/   # SQLite、进程、文件系统、外部工具适配器
tests/
  DioriteManager.Core.Tests/
  DioriteManager.Application.Tests/
  DioriteManager.Infrastructure.Tests/
  DioriteManager.FakeProcess/      # 测试用假外部程序
```

## 文档

- [ARCHITECTURE.md](ARCHITECTURE.md)：架构、界面与交互约定、领域模型、任务队列、字幕流水线、日志、备份与通知
- [TECH_STACK.md](TECH_STACK.md)：技术选型、依赖、存储与外部工具约定
- [DEVELOPMENT.md](DEVELOPMENT.md)：本地运行排障、常用命令、数据库迁移、CI 与发布
- [AGENTS.md](AGENTS.md)：AI Agent 与协作者的仓库规则
- [release-notes/](release-notes/)：版本更新说明
- [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)：第三方组件与词典许可说明

## 发布

推送到 `main` 或提交 Pull Request 时，GitHub Actions 构建并运行测试；推送三段式版本标签（`X.Y.Z`）会构建 x64 / x86 / ARM64 的 MSIX、创建正式 Release，并附带测试证书。版本号、发布步骤与安装方法见 [DEVELOPMENT.md](DEVELOPMENT.md)。
