# Windows 正式分发与代码签名

## 为什么直接发送安装包会被拦截

`Inkstone-Setup-*.exe` 是 Windows 可执行文件。未签名的安装包没有可验证的发布者，部分启用 Windows 11“智能应用控制”的电脑会直接阻止运行，而且没有“仍要运行”按钮。

改名、重新压缩、改用 ZIP 或提交病毒误报均不能建立发布者身份。不要要求读者关闭“智能应用控制”：这是系统级安全降级，关闭后通常也不能直接重新开启。

## 推荐方案一：受信任的代码签名证书

向公共信任的证书颁发机构申请 OV 或 EV 代码签名证书。证书必须包含代码签名用途和可访问的私钥，并出现在以下任一 Windows 证书存储中：

- `Cert:\CurrentUser\My`
- `Cert:\LocalMachine\My`

查看可用证书及指纹：

```powershell
Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Select-Object Subject, Thumbprint, NotAfter, HasPrivateKey

Get-ChildItem Cert:\LocalMachine\My -CodeSigningCert |
    Select-Object Subject, Thumbprint, NotAfter, HasPrivateKey
```

正式构建：

```powershell
.\build-installer.ps1 `
    -Version 1.2.5 `
    -CertificateThumbprint '证书指纹' `
    -RequireSigned
```

也可以把证书指纹放在当前构建终端的环境变量中，避免每次输入：

```powershell
$env:INKSTONE_SIGNING_CERT_THUMBPRINT = '证书指纹'
.\build-installer.ps1 -Version 1.2.5 -RequireSigned
```

脚本会执行以下操作：

1. 使用 SHA-256 和可信时间戳签名 `Inkstone.exe`、`Inkstone.dll`、`Inkstone.Core.dll`。
2. 让 Inno Setup 签名卸载程序和最终安装包。
3. 使用 SignTool 和 `Get-AuthenticodeSignature` 验证每个签名。
4. `-RequireSigned` 模式下，缺少证书、私钥、时间戳或有效签名时立即停止构建。

默认时间戳服务为 `http://timestamp.digicert.com`。如证书服务商有指定地址，可传入 `-TimestampUrl`。如果 Windows SDK 不在默认位置，可传入 `-SignToolPath`。

签名后仍应在文件属性的“数字签名”页确认发布者名称，并在一台启用“智能应用控制”的干净 Windows 11 电脑上测试安装和升级。

## 推荐方案二：Microsoft Store

没有代码签名证书时，可把桌面应用打包并提交 Microsoft Store。用户通过 Store 安装和更新，由 Store 提供可信分发链。这条路线需要开发者账户、商店资料、隐私政策和审核时间，但不需要把未签名的 EXE 私下发送给用户。

## 不适合正式分发的方案

- 自签名证书：只有手动把证书安装到每台电脑的受信任存储后才有效，不适合普通读者。
- 关闭“智能应用控制”：降低整台电脑的安全性，不应作为安装步骤。
- 仅打包 ZIP：解压后的程序仍然没有可信发布者，依然可能被拦截。
- 只签安装包：程序主体和卸载程序仍会显示未知发布者，因此正式构建会同时签署全部自有二进制。

## 分发检查

正式发送前运行：

```powershell
$setup = '.\dist\installer\Inkstone-Setup-1.2.5-win-x64.exe'
Get-AuthenticodeSignature $setup |
    Select-Object Status, StatusMessage, SignerCertificate, TimeStamperCertificate
```

`Status` 必须为 `Valid`，并且安装包应通过 HTTPS、网盘或发布页提供 SHA-256 校验值。聊天软件可能重新包装或限制可执行文件，建议发送下载链接，而不是直接发送 EXE 文件。
