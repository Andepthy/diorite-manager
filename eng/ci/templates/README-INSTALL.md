# Diorite Manager __VERSION__ — Windows 安装说明

预发布测试包，适用于 `__ARCHITECTURE__` 架构。支持 Windows 10 2004（Build 19041）及以上和 Windows 11；无需另装 .NET 或 Windows App SDK。

## 安装

1. 首次安装时，先完整解压独立的 `DioriteManager-Certificate-__VERSION__.zip`，右键 `Install-Certificate.cmd`，选择“以管理员身份运行”。同一台电脑只需执行一次。
2. 完整解压本架构 ZIP 到普通文件夹。
3. 右键 `Install.cmd`，选择“以管理员身份运行”。
4. 从开始菜单打开 **Diorite Manager**。

脚本会校验安装包哈希并确认测试证书已受信任，然后安装本架构的 MSIX。已安装旧测试版可直接运行新版脚本升级，无需再次安装证书。

## 手动安装

在管理员 PowerShell 中进入本文件夹执行：

```powershell
Add-AppxPackage -Path .\__PACKAGE_NAME__
```

自签名证书只用于测试，公钥有效期至 2027-12-24；不要把 `.pfx` 私钥发给其他人。安装无需开启开发者模式。证书独立安装包只包含公钥和安装脚本。

## 卸载

- 在“设置 → 应用”中卸载 Diorite Manager，或执行 `Get-AppxPackage DioriteManager.App | Remove-AppxPackage`。
- 不再测试时，可在管理员 PowerShell 中移除测试证书：`Remove-Item Cert:\LocalMachine\TrustedPeople\__THUMBPRINT__`。

应用数据位于 `%LOCALAPPDATA%\DioriteManager`，卸载不会自动删除；测试前请自行备份。
