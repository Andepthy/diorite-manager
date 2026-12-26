# Diorite Manager __VERSION__ — 测试证书安装器

这个安装包只负责信任 Diorite Manager 的测试证书公钥，**同一台电脑只需运行一次**。以后更新应用时，只需下载对应架构的应用安装包并运行其中的 `Install.cmd`。

1. 完整解压本 ZIP。
2. 右键 `Install-Certificate.cmd`，选择“以管理员身份运行”。
3. 看到成功提示后即可关闭，不需要保持此文件夹。

脚本会把测试证书公钥加入本机“受信任的人”存储，不会安装应用或修改应用数据。

自签名证书只用于测试，公钥有效期至 2027-12-24；不要把 `.pfx` 私钥发给其他人。

不再测试时，可在管理员 PowerShell 中移除测试证书：

```powershell
Remove-Item Cert:\LocalMachine\TrustedPeople\__THUMBPRINT__
```
