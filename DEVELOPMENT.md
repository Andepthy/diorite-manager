# 开发指南

本地运行、排障、常用命令与发布流程。功能概览见 [README.md](README.md)，架构与行为约定见 [ARCHITECTURE.md](ARCHITECTURE.md)。

## 本地构建与运行（WinUI 3 打包应用）

Diorite Manager 是 MSIX 打包（package identity）应用，不是普通桌面 exe。`dotnet build` 只编译文件；本地启动必须通过 `winapp` CLI 以“开发模式注册包 + 按 AUMID 启动”的方式运行。不要使用 `dotnet run`，也不要直接双击或运行 `bin\...\DioriteManager.App.exe`（裸 exe 没有包标识，无法正常启动）。

```powershell
Set-Location C:\Projects\diorite-manager

# 1) 还原与编译（0 错误）
dotnet restore DioriteManager.sln
dotnet build DioriteManager.sln --no-restore

# 2) 测试
dotnet test DioriteManager.sln --no-build

# 3) 构建 + 重新生成 AppX 布局 + 开发模式注册 + 启动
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
| 编译成功但界面没变化 | 没走 `winapp run`：已注册的包运行的是 `bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\AppX\` 下的 loose 布局副本，`dotnet build` 只更新 `win-x64\` 根目录的程序集。关闭正在运行的单实例应用后重新执行 `winapp run` |
| 直接运行 `bin\...\DioriteManager.App.exe` 报错 | 正常。打包应用需要包标识与 `winapp` 注册，改用 `winapp run` |
| `winapp` 不是内部或外部命令 | 用绝对路径 `& "$env:LOCALAPPDATA\Microsoft\WindowsApps\winapp.exe" ...` |
| 命令一直不返回 | 缺少 `--detach`（或 `--no-launch`） |
| 改了代码再启动仍没有变化，或没有出现新窗口 | 应用是单实例的，再次启动只会激活旧窗口；先关闭正在运行的 `DioriteManager.App` 进程，再重新执行 `winapp run` |
| 项目文件不存在 / MSB1009 | 当前目录不对，先 `Set-Location C:\Projects\diorite-manager` |

本地调试只使用开发模式 loose 注册：不生成或签名 MSIX，不需要证书，不运行 `eng\ci\Build-Release.ps1`。`winapp run` 会更新开发模式注册的包（`DioriteManager.App`）；应用数据位于 `%LOCALAPPDATA%\DioriteManager`，不要删除，也不要给 `winapp run` 加 `--clean`。

重新部署前先确认应用没有正在进行的任务（下载、转录或翻译的 Pending / Queued / Running / CancelRequested 状态）；存在活动任务时不要关闭应用，否则会中断用户任务。可只读查询本机数据库 `database\diorite-manager.db` 的 `DownloadJobs` 表确认，或等用户任务结束后再部署。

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

Release 构建为 .NET 自包含并启用 IL trimming（不使用 Native AOT），禁用 ReadyToRun。ReadyToRun 会让安装包增大约 20–30 MB 而收益有限；应用只引用 `Microsoft.WindowsAppSDK.WinUI` 分包，不引用会带入 AI / ML / Search / Widgets / DWrite 组件的 `Microsoft.WindowsAppSDK` 元包。

Trimming 依赖以下约束，改动相关代码后必须重新发布 Release 包并做启动回归：

- JSON 序列化全部使用源生成上下文（`AppSettingsJsonContext`、`TextReplacementSnapshotJsonContext`、`BackupJsonContext`），不要改回反射式 `JsonSerializer` 调用。
- EF Core 使用 `Persistence/CompiledModels` 下的编译模型；修改实体或 `OnModelCreating` 后重新运行 `dotnet ef dbcontext optimize --output-dir Persistence/CompiledModels --namespace DioriteManager.Infrastructure.Persistence.CompiledModels`。EF Core 的查询表达式仍会输出 IL2026/IL2104 裁剪分析警告，这是已知限制。
- `DioriteManager.App`、`WinRT.Runtime`、三个业务程序集以及 EF Core / SQLite 程序集通过 `TrimmerRootAssembly` 保留，避免 CsWinRT 反射查找 ABI 辅助类型、EF 迁移校验反射构建模型时崩溃。
- XAML 使用 `x:Bind`，不要用 `DisplayMemberPath` 等依赖运行时反射的绑定方式。

还原本地 EF Core 工具并管理数据库迁移：

```powershell
dotnet tool restore
dotnet ef migrations add <MigrationName> --project src/DioriteManager.Infrastructure/DioriteManager.Infrastructure.csproj --startup-project src/DioriteManager.Infrastructure/DioriteManager.Infrastructure.csproj --output-dir Persistence/Migrations
```

## CI 与发布

| 工作流 | 触发 | 内容 |
|---|---|---|
| `.github/workflows/ci.yml` | push / Pull Request 到 `main`，或手动触发；仅 Markdown 变更时跳过 | 在 `windows-latest` 上还原、构建并运行全部测试 |
| `.github/workflows/release.yml` | 推送三段式数字版本标签（`X.Y.Z`），或手动指定已有标签 | 校验版本与说明、重新构建并测试、生成已签名的 x64 / x86 / ARM64 MSIX 与测试证书、发布正式 Release |

版本号规则：

- 应用版本、关于文本和标签使用三段式版本号（`X.Y.Z`）；`Package.appxmanifest` 强制四段数字，内部包版本写 `X.Y.Z.0`。
- 关于文本读取程序集版本，不写死。发布脚本会校验 csproj、清单、`release-notes/<版本>.md` 与标签一致。

发布步骤：

1. 更新 `DioriteManager.App.csproj` 的 `Version` 与 `Package.appxmanifest` 的 `Version`。
2. 在 `release-notes/<版本>.md` 写更新说明。
3. 确认仓库 Secrets `MSIX_CERTIFICATE_BASE64`（签名 PFX 的 Base64）与 `MSIX_CERTIFICATE_PASSWORD` 已设置。工作流只读取 Secrets，私钥不会进入仓库或 Release。
4. 提交后打标签并推送，无需在本地打包或上传：

```powershell
git tag <版本>
git push origin main <版本>
```

5. 推送后同步更新本机开发版：关闭运行中的 `DioriteManager.App`，再执行 `winapp run src\DioriteManager.App\DioriteManager.App.csproj -p:Platform=x64 --no-restore --devtools off --detach`，并用 `Get-AppxPackage DioriteManager.App` 确认已注册包版本为新版本（`X.Y.Z.0`）。

发布脚本位于 `eng/ci/Build-Release.ps1`。工作流会校验版本，安装固定版本 WinApp CLI `0.9.0`，核验每个架构 MSIX 的清单、证书与清单发布者一致，并输出安装包与证书的 SHA-256。Release 只包含 MSIX 安装包与测试证书 `.cer`，不附带 ZIP、安装脚本或证书安装器。

安装：

1. 在管理员 PowerShell 中把 `DioriteManager-Preview-Test.cer` 导入 `Cert:\LocalMachine\TrustedPeople`（同一台电脑只需一次）。
2. 运行 `Add-AppxPackage -Path .\DioriteManager-<版本>-<架构>.msix`；同一台电脑信任过测试证书后，后续版本可直接升级。
