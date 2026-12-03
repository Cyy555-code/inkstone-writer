# 砚台 · 原生文本创作平台

“砚台”是原生 Windows 桌面程序，无需通过浏览器访问，不启动 Web 服务，也不监听本机端口。番茄发布助手使用应用内 WebView2 登录作者后台。

版本变化见 [`CHANGELOG.md`](CHANGELOG.md)。

## 直接启动

双击下面的程序：

```text
dist\Inkstone\Inkstone.exe
```

当前构建支持 Windows 10/11，并自带 .NET 8 桌面运行时，不要求接收方另外安装 .NET。

## 功能

- 多类型文本创作项目：小说、影视 / 短剧剧本、舞台剧 / 广播剧、短篇小说和非虚构文章共用作品管理、搜索、修订、备份与 AI 基础能力；剧本项目支持场次模板、格式快捷插入和 Fountain 导出
- 原生 Windows 章节管理和正文编辑器
- 无服务器本地身份：首次设置后自动进入写作页，顶部用户入口可查看 ID、创建时间并修改昵称
- 550 毫秒防抖自动保存
- 今日写作字数、每日目标、连续写作天数和目标完成进度
- 写作冲刺、实时码字速度、最近冲刺记录、16 周日历热力图和全书截止日期测算
- 每 10 分钟自动创建完整书库版本，默认保留最近 30 个版本
- 可自选自动备份目录和保留数量，自动发现 OneDrive、Dropbox、坚果云、百度网盘、阿里云盘等本机同步目录，也可手动标记其他网盘目录，并可复制现有历史版本
- OneDrive 与 WebDAV 第一版 API 直连，支持后台自动上传、启动补传、云端版本列表、下载和安全恢复；OneDrive 需要自有 Microsoft 应用 Client ID，WebDAV 默认仅允许 HTTPS
- 历史版本恢复和危险操作前的强制安全版本
- 章节回收站、原位置恢复和安全清空
- 当前作品标题、正文与章节意图的全文搜索和批量替换
- 按作品、章节、审校、资料分别保存的增量工作区，适合百万字长篇
- 旧版 `library.json` 双阶段无损迁移，并保留原文件作为回滚源
- 同步修订链、内容哈希、快照和分叉冲突副本机制
- 作品私有资料库，以及跨多部小说共享的系列资料库
- 系列人物、地点、势力和世界规则支持头像、别名、标签、自定义字段、搜索与筛选
- 原生人物关系图和自动分层家谱，父母关系包含循环检测
- 分层全书 AI 一致性检查，覆盖人物状态、时间线、地点、物品和世界规则
- 一致性检查可取消，运行期间可继续写作，正文变化后结果会标记为旧版本
- 草稿、修订中、已完成状态
- 专注写作模式
- 全局编辑体验设置：字体、字号、行距、正文宽度、打字机模式和自动段首空两格
- 当前章节查找替换：`Ctrl+F`；全书搜索：`Ctrl+Shift+F`
- 大纲中心：四幕总大纲、每章结构化细纲、完成度与状态
- 独立创作规划工作台：故事时间线、增强伏笔设计和角色弧
- 可配置的本地错别字、标点、重复、空格、“的/地”和长句检查
- 作品级自定义词库：错词替换、专有名词保护和忽略词
- DeepSeek / OpenAI 兼容 API 深度审校
- AI 审校、全书一致性、大纲规划和 AI 灵感可分别指定模型与长期自定义提示词，留空时使用全局默认模型
- AI 任务中心：统一进度、取消、失败原因、异常退出恢复和重试
- AI Token 与费用统计：今日输入、输出、累计用量、请求次数，以及按普通输入、缓存输入和输出单价计算的今日/累计预估费用
- DeepSeek 官网价格读取：精确匹配当前模型，页内确认后采用，并保存来源与更新时间
- AI 灵感悬浮工作台，支持读取章节细纲与相关伏笔、上下文选择、三方向生成、收藏、章节意图和大纲落地
- DeepSeek AI 四幕大纲生成
- Windows 原生导入、导出文件对话框
- TXT、Markdown、DOCX 稿件导入：自动识别编码、分卷和章节，可选择创建新小说、加入当前小说的指定分卷，或追加/覆盖当前章节正文
- TXT、Markdown、DOCX、EPUB 和出版 PDF 高级导出，支持分卷/章节范围和附加规划内容
- A4 出版预览与 Windows 原生打印，支持封面扉页、版权页、章节题图、页眉页码和中文标点换行禁则
- 可扩展的小说平台发布中心；内置番茄、起点、晋江、纵横、17K、Royal Road、Wattpad、Scribble Hub、Tapas 和 Webnovel，支持自定义平台、规则校验、规范稿预览、标题/正文复制和本地发布状态追踪
- 番茄发布中心以单一主按钮完成账号连接和一键填稿；复制、准备等低频操作收进“更多操作”，发布记录默认折叠。填稿脚本只写入章节标题与正文，发布前由作者在番茄页面确认
- JSON 项目备份
- 应用内更新中心：Windows 与 Android 均支持版本检查、更新日志、下载进度、SHA-256 校验和系统安装引导

作品和 AI 配置保存在当前 Windows 用户的数据目录：

```text
%LOCALAPPDATA%\Inkstone
```

该目录与程序安装目录相互独立。本地身份保存在 `%LOCALAPPDATA%\Inkstone\profile.json`，编辑偏好、更新设置、备份设置、云备份设置、平台发布状态、自定义平台和浏览器账号备注分别保存在 `editor-preferences.json`、`update-config.json`、`backup-settings.json`、`cloud-backup-settings.json`、`publishing-state.json`、`publishing-platforms.json`、`publishing-browser-accounts.json`。番茄 WebView2 登录会话保存在本机 `%LOCALAPPDATA%\Inkstone\BrowserProfiles\Fanqie`，不进入小说、发布配置或备份文件。新版本使用 `%LOCALAPPDATA%\Inkstone\Workspace` 保存增量工作区，写作冲刺与热力图、Token 统计和 AI 任务分别保存在其中的 `writing-stats.json`、`ai-usage.json`、`ai-tasks.json`，作品级审校设置与创作规划分别保存在 `review-settings.json`、`planning.json`，系列元数据、共享资料和关系独立保存在 `series` 目录。自动历史版本默认保存在 `%LOCALAPPDATA%\Inkstone\Backups`，也可改为网盘客户端同步目录，或通过 OneDrive / WebDAV API 异步上传；旧 `library.json` 会保留用于回滚。AI 密钥、OneDrive 刷新令牌和 WebDAV 登录凭据由 Windows 凭据管理器单独保存；砚台不会读取番茄密码或 Cookie。覆盖升级或卸载程序时不会删除这些数据，重新安装后会自动读取原有内容。

起点、晋江及多数国内外小说网站没有面向普通作者开放的章节发布 API，因此当前采用辅助发布。番茄支持复用砚台内嵌浏览器中的登录会话并自动填入章节稿件；其他平台可复制规范稿后在官方后台提交。最终发布始终由作者在平台页面检查并确认。详细范围见 [`docs/PUBLISHING_PLATFORMS.md`](docs/PUBLISHING_PLATFORMS.md)。

## Windows 安装包

Windows x64 安装版和便携版可从 [砚台 Releases](https://github.com/Cyy555-code/Inkstone/releases/latest) 下载。

安装 Inno Setup 6 或 7 后，在项目目录运行：

```powershell
.\build-installer.ps1
```

安装包输出到 `dist\installer`。默认发布独立运行的 Windows x64 版本，不要求用户另行安装 .NET；安装器使用固定应用身份和安装路径，支持直接覆盖升级，并创建开始菜单与桌面快捷方式。

当前安装包：

```text
dist\installer\Inkstone-Setup-1.11.0-win-x64.exe
```

免安装版：

```text
dist\portable\Inkstone-1.11.0-win-x64-portable.zip
```

AI 密钥不会进入作品备份或源代码。

## DeepSeek 配置

点击窗口右上角“AI 设置”，选择 DeepSeek：

- API 地址：`https://api.deepseek.com/v1`
- 默认模型：`deepseek-v4-flash`
- 推理模型：`deepseek-reasoner`

保存时会发送一条最小测试消息。

## 从源码构建

```powershell
.\build.ps1
```

核心测试：

```powershell
dotnet run --project .\src\Inkstone.Core.Tests\Inkstone.Core.Tests.csproj
```

## Android 版本

仓库已包含 `Inkstone.Mobile`，当前 Android 原型支持：

- 多作品和多章节切换、新建
- 标题、故事核心、正文、备注和章节状态编辑
- 字数统计、800 毫秒防抖自动保存和手动保存
- 写作页使用固定悬浮书库入口，作品和章节集中在底部导航抽屉中
- 抽屉支持章节搜索、作品切换和新建，选择章节后自动收起
- 小屏自动紧凑布局和一键专注写作模式
- 写作、AI 审校、设置三页统一悬浮导航
- 手动保存移入顶部品牌栏，章节状态与本章意图合并显示
- 统一细线矢量图标，并使用 Android 原生页面滑动转场和防并发导航
- 本地文字检查和当前章节 AI 深度审校
- 写作栏显示错字与建议数量，并提供 AI 审校快捷入口
- Android 正文错字高亮、悬浮修改建议和点击建议定位原文
- 修改正文时只移除受影响的建议，其余建议自动校准位置并继续保留
- 今日写作字数、每日目标进度和连续写作天数
- 当前章节查找与替换，支持上下定位、区分大小写、单次替换和全部替换
- 正文字号、行距、横屏/平板正文宽度、打字机模式和回车自动空两格
- 今日与累计 AI Token、请求数和预估费用统计
- AI 任务中心统一显示进度、失败原因和历史记录，支持取消、重试与原章节定位
- 故事时间线、伏笔管理和角色弧创作规划，支持关联章节
- Markdown、Word 和 EPUB 高级导出，并调用 Android 系统分享面板
- 与桌面端双向导入导出设备同步包，支持首次连接、修订预判、安全备份和分叉冲突副本
- Android 独立更新通道、下载进度、SHA-256 校验、后台下载保持和授权返回续装
- DeepSeek、OpenAI 及其他兼容服务的模型检测与连接测试
- 与桌面端共用带版本号的书库数据格式
- 使用 Android 安全存储保存 AI 密钥

Android 构建必须通过不含中文的路径执行。本机已建立 `C:\Users\chenyy\Inkstone` 目录联接：

```powershell
$env:JAVA_HOME = 'C:\Program Files\Android\openjdk\jdk-21.0.8'
$env:ANDROID_HOME = 'C:\Users\chenyy\AppData\Local\Android\Sdk'

dotnet restore C:\Users\chenyy\Inkstone\src\Inkstone.Mobile\Inkstone.Mobile.csproj `
  --configfile C:\Users\chenyy\Inkstone\NuGet.Config
dotnet build C:\Users\chenyy\Inkstone\src\Inkstone.Mobile\Inkstone.Mobile.csproj `
  -f net10.0-android
```

生成可由 `adb install` 独立安装的 Debug APK：

```powershell
dotnet build C:\Users\chenyy\Inkstone\src\Inkstone.Mobile\Inkstone.Mobile.csproj `
  -f net10.0-android --no-restore `
  -p:EmbedAssembliesIntoApk=true `
  -p:AndroidUseSharedRuntime=false
```

生成不可调试、可用于应用内覆盖更新的 Release APK 时，签名信息只通过当前进程的环境变量提供：

```powershell
$env:INKSTONE_ANDROID_KEYSTORE = 'D:\secure\inkstone-release.keystore'
$env:INKSTONE_ANDROID_KEY_ALIAS = 'inkstone'
$env:INKSTONE_ANDROID_STORE_PASSWORD = '<仅在当前终端设置>'
$env:INKSTONE_ANDROID_KEY_PASSWORD = '<仅在当前终端设置>'
$env:INKSTONE_ANDROID_CERT_SHA256 = '<64 位证书 SHA-256>'

C:\Users\chenyy\Inkstone\build-android.ps1 `
  -Version 1.9.0 `
  -VersionCode 14 `
  -ReleaseNotes '设备同步、存储事务与更新安全修复' `
  -NoRestore
```

脚本会拒绝 `debuggable=true`、包名/版本不符或证书指纹不符的 APK，并自动生成版本化 APK、稳定文件名副本和 `dist\update\update-manifest-android.json`。签名密钥和密码不得提交到仓库；已经安装过的版本必须继续使用兼容签名，否则无法覆盖安装并继承数据。

完整迁移计划和验收标准见 [`docs/MOBILE_MIGRATION.md`](docs/MOBILE_MIGRATION.md)。
