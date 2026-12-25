# Diorite Manager __VERSION__ — Windows 安装说明

预发布测试包，包含 x86、x64、ARM64，Windows 会自动选择匹配的版本。支持 Windows 10 2004（Build 19041）及以上和 Windows 11；无需另装 .NET 或 Windows App SDK。

## 安装

1. 完整解压 ZIP 到普通文件夹。
2. 右键 `Install.cmd`，选择“以管理员身份运行”。
3. 从开始菜单打开 **Diorite Manager**。

脚本会校验证书和安装包哈希，把测试证书公钥加入本机“受信任的人”存储后安装 MSIX Bundle。已安装旧测试版可直接运行新版脚本升级。

## 手动安装

在管理员 PowerShell 中进入本文件夹执行：

```powershell
Import-Certificate -FilePath .\DioriteManager-Preview-Test.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
Add-AppxPackage -Path .\__PACKAGE_NAME__
```

自签名证书只用于测试，公钥有效期至 2027-12-24；不要把 `.pfx` 私钥发给其他人。安装无需开启开发者模式。

## 卸载

- 在“设置 → 应用”中卸载 Diorite Manager，或执行 `Get-AppxPackage DioriteManager.App | Remove-AppxPackage`。
- 不再测试时，可在管理员 PowerShell 中移除测试证书：`Remove-Item Cert:\LocalMachine\TrustedPeople\__THUMBPRINT__`。

应用数据位于 `%LOCALAPPDATA%\DioriteManager`，卸载不会自动删除；测试前请自行备份。
