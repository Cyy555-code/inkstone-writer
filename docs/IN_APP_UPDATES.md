# 应用内更新发布说明

砚台的更新中心读取公开的 HTTPS JSON 清单。软件不会上传小说、身份信息或 AI 密钥；自动检查只会请求更新清单。

## 正式发布

准备两个可公开访问的 HTTPS 地址：

- 更新清单地址：`https://github.com/Cyy555-code/Inkstone/releases/latest/download/update-manifest.json`
- 安装包地址，例如 `https://github.com/Cyy555-code/Inkstone/releases/download/v1.9.0/Inkstone-Setup-1.9.0-win-x64.exe`

构建时传入实际地址：

```powershell
.\build-installer.ps1 `
    -Version 1.9.0 `
    -UpdateFeedUrl 'https://github.com/Cyy555-code/Inkstone/releases/latest/download/update-manifest.json' `
    -InstallerDownloadUrl 'https://github.com/Cyy555-code/Inkstone/releases/download/v1.9.0/Inkstone-Setup-1.9.0-win-x64.exe' `
    -ReleaseNotes '本次更新的用户可见说明'
```

脚本会生成：

- `dist\installer\Inkstone-Setup-1.9.0-win-x64.exe`
- `dist\portable\Inkstone-1.9.0-win-x64-portable.zip`
- `dist\update\update-manifest.json`

先上传安装包，再上传更新清单。清单中的 `installerSizeBytes` 和 `sha256` 由脚本从最终安装包计算，不要手工猜测。使用代码签名证书构建时，`isInstallerSigned` 会自动设为 `true`。

## 暂无服务器

不传入地址时，脚本只生成 `update-manifest.template.json`，软件不会连接假地址。可在软件的“应用更新”窗口手动填写后续部署的清单地址；保存后，启动自动检查会按设定间隔运行。

静态对象存储、GitHub Releases 配合静态清单、Cloudflare R2 或任意支持 HTTPS 的文件服务器都可以承载这两个文件。更新清单必须允许普通 GET 请求，不需要账号登录或 Cookie。

## 清单格式

```json
{
  "version": "1.9.0",
  "releaseDate": "2026-08-05T08:00:00Z",
  "releaseNotes": "更新日志正文",
  "installerUrl": "https://github.com/Cyy555-code/Inkstone/releases/download/v1.9.0/Inkstone-Setup-1.9.0-win-x64.exe",
  "sha256": "64 位十六进制 SHA-256",
  "installerSizeBytes": 52000000,
  "minimumSupportedVersion": "1.4.0",
  "isInstallerSigned": false
}
```

`minimumSupportedVersion` 高于用户当前版本时，更新中心会显示“必须更新”，但仍不会绕过用户直接运行安装程序。安装包下载和安装启动均由用户明确触发。

## Android 发布

Android 使用独立清单，默认地址为：

```text
https://github.com/Cyy555-code/Inkstone/releases/download/android-latest/update-manifest-android.json
```

该地址使用独立的 `android-latest` Release 标签，不跟随 Windows 的“最新 Release”。清单结构与 Windows 相同，但 `installerUrl` 必须指向 HTTPS `.apk` 文件。推荐在该 Android Release 上传：

```text
Inkstone-Android.apk
update-manifest-android.json
```

应用会先核对服务器文件大小，再计算 SHA-256；点击安装时还会复核一次。Android 8 及更高版本首次安装应用内更新时，需要在系统页允许砚台“安装未知应用”。包名与签名必须保持为当前正式版本所用值，否则 Android 会拒绝覆盖安装，已有数据也无法直接继承。

发布顺序必须是先上传最终 APK，再上传引用其真实大小和 SHA-256 的清单。清单未发布时客户端会明确显示 HTTP 404，而不会把它误报为手机断网。
