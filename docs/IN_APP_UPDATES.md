# 应用内更新发布说明

砚台的更新中心读取公开的 HTTPS JSON 清单。软件不会上传小说、身份信息或 AI 密钥；自动检查只会请求更新清单。

## 正式发布

准备两个可公开访问的 HTTPS 地址：

- 更新清单地址：`https://github.com/Cyy555-code/Inkstone/releases/latest/download/update-manifest.json`
- 安装包地址，例如 `https://github.com/Cyy555-code/Inkstone/releases/download/v1.11.0/Inkstone-Setup-1.11.0-win-x64.exe`

构建时传入实际地址：

```powershell
.\build-installer.ps1 `
    -Version 1.11.0 `
    -UpdateFeedUrl 'https://github.com/Cyy555-code/Inkstone/releases/latest/download/update-manifest.json' `
    -InstallerDownloadUrl 'https://github.com/Cyy555-code/Inkstone/releases/download/v1.11.0/Inkstone-Setup-1.11.0-win-x64.exe' `
    -ReleaseNotesFile '.\docs\RELEASE_NOTES_1.11.0.md'
```

脚本会生成：

- `dist\installer\Inkstone-Setup-1.11.0-win-x64.exe`
- `dist\portable\Inkstone-1.11.0-win-x64-portable.zip`
- `dist\update\update-manifest.json`

先上传安装包，再上传更新清单。清单中的 `installerSizeBytes` 和 `sha256` 由脚本从最终安装包计算，不要手工猜测。使用代码签名证书构建时，`isInstallerSigned` 会自动设为 `true`。

## 暂无服务器

不传入地址时，脚本只生成 `update-manifest.template.json`，软件不会连接假地址。可在软件的“应用更新”窗口手动填写后续部署的清单地址；保存后，启动自动检查会按设定间隔运行。

静态对象存储、GitHub Releases 配合静态清单、Cloudflare R2 或任意支持 HTTPS 的文件服务器都可以承载这两个文件。更新清单必须允许普通 GET 请求，不需要账号登录或 Cookie。

## 清单格式

```json
{
  "version": "1.11.0",
  "releaseDate": "2026-12-03T08:00:00Z",
  "releaseNotes": "更新日志正文",
  "installerUrl": "https://github.com/Cyy555-code/Inkstone/releases/download/v1.11.0/Inkstone-Setup-1.11.0-win-x64.exe",
  "sha256": "64 位十六进制 SHA-256",
  "installerSizeBytes": 52000000,
  "minimumSupportedVersion": "1.4.0",
  "isInstallerSigned": false
}
```

`minimumSupportedVersion` 高于用户当前版本时，更新中心会显示“必须更新”，但仍不会绕过用户直接运行安装程序。安装包下载和安装启动均由用户明确触发。

Windows 清单可以省略 `versionCode`。Android 清单必须提供正整数 `versionCode`，并与 APK 内的版本码完全一致；`version` 与 `versionCode` 必须同时递增。

## Android 发布

Android 使用独立清单，默认地址为：

```text
https://github.com/Cyy555-code/Inkstone/releases/download/android-latest/update-manifest-android.json
```

该地址使用独立的 `android-latest` Release 标签，不跟随 Windows 的“最新 Release”。清单结构与 Windows 相同，但 `installerUrl` 必须指向 HTTPS `.apk` 文件。推荐在该 Android Release 上传：

```text
Inkstone-Android-1.9.0.apk
update-manifest-android.json
```

应用会先核对服务器文件大小，再计算 SHA-256；点击安装时还会解析 APK，核对包名、versionCode 和签名证书。Android 8 及更高版本首次安装应用内更新时，需要在系统页允许砚台“安装未知应用”。包名与签名必须保持为当前正式版本所用值，否则应用会在打开系统安装器前阻止安装。

发布顺序必须是先上传最终 APK，再上传引用其真实大小和 SHA-256 的清单。清单未发布时客户端会明确显示 HTTP 404，而不会把它误报为手机断网。

首次启用 Android 更新时，必须先创建标签为 `android-latest` 的公开 Release，并上传版本化 APK 与 `update-manifest-android.json`。仅在本地生成文件不会使应用内更新生效；默认地址返回 HTTP 404 表示该 Release 或清单资产尚未发布。后续发布应先上传新 APK，确认下载地址可访问，再替换清单，避免客户端读到指向缺失文件的新版本。

## Android 本地闭环验收

发布前使用 `adb reverse` 和本机 HTTP 服务验证完整客户端链路。HTTP 例外只接受精确的 `127.0.0.1` 或 `localhost`；局域网地址、相似域名和 HTTPS 降级重定向仍会被客户端拒绝。Android 网络安全配置也只对这两个回环主机放行明文流量，因此该通道不能用作正式更新源。

候选 APK 必须满足以下条件：

- 包名是 `com.inkstone.writer`；
- `versionName` 和 `versionCode` 均高于手机当前安装版本；
- 使用与手机当前版本相同的签名证书；
- 候选 APK 自身包含本次更新客户端代码。

在纯 ASCII 路径构建候选 APK 后，生成本地清单：

```powershell
.\test\prepare-android-update-feed.ps1 `
  -ApkPath .\tmp\candidate\Inkstone-Android-1.9.1.apk `
  -InstalledVersionCode 14
```

脚本会用 Android SDK 核对包名、APK 内版本和签名有效性，再按文件真实大小及 SHA-256 生成 `tmp\android-update-feed\update-manifest-android.json`。随后分别运行：

```powershell
python -m http.server 8765 --bind 127.0.0.1 --directory .\tmp\android-update-feed
adb reverse tcp:8765 tcp:8765
```

在手机更新页填写 `http://127.0.0.1:8765/update-manifest-android.json`。验收顺序固定为：检查到新版本和版本码、显示下载进度、SHA-256 通过、点击安装前通过包名/版本码/签名复核、首次授权未知应用后返回并继续打开系统安装器。

至少再执行四个失败用例：修改清单 SHA-256 后下载必须失败；让清单 `versionCode` 与 APK 不一致时安装必须被阻止；换成不同包名或不同签名 APK 时必须在打开系统安装器前被阻止；把源改成非回环 HTTP 地址时必须在发起请求前被拒绝。完成验收后运行 `adb reverse --remove tcp:8765` 并把更新源恢复为正式 HTTPS 地址。
