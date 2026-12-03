# 砚台 Android 移植计划

## 目标与边界

Android 端使用 .NET MAUI，直接引用 `Inkstone.Core`，保持桌面端和手机端的数据模型、备份格式、审校规则及 AI 请求一致。手机端界面按触屏工作流重新设计，不逐像素复制 WPF 界面。

最低支持 Android 8.0（API 26），当前编译目标为 Android SDK 36。

## 本机环境

| 项目 | 当前配置 |
| --- | --- |
| .NET SDK | 10.0.301，由 `global.json` 固定 |
| MAUI | .NET 10 Android 工作负载 |
| Java | OpenJDK 21.0.8 |
| Android SDK | SDK Platform 36、Build Tools 36 |
| 模拟器 | `Inkstone_API_36`，1080 x 2400，WHPX 加速 |
| 英文构建路径 | `C:\Users\chenyy\Inkstone` |

Android 资源工具不能可靠处理当前仓库的中文物理路径，因此还原、构建和发布命令必须使用英文目录联接；源码仍保存在原目录。

## 阶段 1：可运行写作原型（已完成）

- [x] 创建 `net10.0-android` MAUI 工程并引用 `Inkstone.Core`
- [x] 建立依赖注入和 MVVM 工作区状态
- [x] 实现作品、章节切换与新建
- [x] 实现标题、故事核心、正文、备注和状态编辑
- [x] 实现字数统计、手动保存、800 毫秒自动保存和错误状态
- [x] 使用应用私有目录保存 `library.json`
- [x] 为书库和作品增加 `SchemaVersion`，兼容无版本旧数据并拒绝未来版本
- [x] 使用 MAUI `SecureStorage` 保存 API Key，普通 JSON 只保存非敏感配置
- [x] 完成 Android 编译、模拟器安装、启动、键盘适配和自动保存验证
- [x] 16 项核心测试通过

验收结果：调试 APK 可在 API 36 x86_64 模拟器启动；主进程无崩溃；章节切换和自动保存有效；竖屏及软键盘状态无控件重叠。

## 阶段 2：核心功能闭环（进行中）

- [x] 增加底部导航：写作、AI 审校、设置
- [x] 实现 AI 设置页，支持服务商、地址、模型检测、密钥保存和连接测试
- [x] 实现本地审校结果列表，点击问题可定位正文
- [x] 实现 AI 深度审校，并提供请求中、取消、失败和重试状态
- [x] 在写作页增加 AI 审校快捷入口、错字/建议统计及结果快速展开
- [x] 支持 Android 正文错字高亮、悬浮建议和点击建议定位原文
- [x] 正文修改后增量移除命中建议并自动校准其余建议位置
- [ ] 实现四幕大纲查看、编辑及 AI 生成
- [ ] 接入 Android 系统文件选择器，支持 JSON 备份导入/导出和 TXT 整书导出
- [ ] 增加导入前版本检查、覆盖确认和失败回滚

AI 配置通过 `SecureStorage` 保存密钥；`ai-config.json` 仅保存服务商、地址和模型。模拟器已验证临时测试密钥不会以明文出现在普通 JSON 或 Android 加密偏好文件中。

验收标准：不依赖桌面端即可在手机上完成“新建作品 -> 写作 -> 审校 -> 导出备份”的完整流程；API Key 不出现在日志、JSON 或备份文件中。

## 阶段 3：移动体验与可靠性（进行中）

- [x] 增加专注写作模式和章节快速跳转
- [x] 完成竖屏小屏紧凑布局和软键盘适配
- [x] 压缩写作页品牌栏，增加可折叠作品区域和悬浮底部导航
- [x] 将作品与章节选择整合为悬浮书库入口和底部导航抽屉
- [x] 支持章节搜索、作品切换、新建入口、选择后自动关闭及返回键关闭
- [x] 统一移动端矢量图标风格并增加轻量交互动效
- [ ] 处理返回键、应用挂起、进程回收和异常退出前的数据保存
- [ ] 增加定时本地备份、备份保留策略和恢复入口
- [ ] 支持系统深色模式、动态字体和无障碍标签
- [ ] 适配横屏、平板和折叠屏布局
- [ ] 增加移动端 ViewModel、存储迁移和导入导出自动化测试

验收标准：杀进程、旋转屏幕和前后台切换不丢正文；关键流程可由自动化测试重复验证。

## 阶段 4：发布准备

- [ ] 配置正式应用图标、启动页、版本号和隐私说明
- [ ] 生成并安全保管 Android 签名密钥
- [ ] 产出 Release AAB，启用链接裁剪并按 ABI 验证
- [ ] 在至少一台实体 Android 设备完成兼容性和输入法测试
- [ ] 完成性能、离线、弱网和长篇小说压力测试
- [ ] 建立发布清单、回滚方案和数据格式升级记录

验收标准：Release 包可提交应用商店内部测试；升级安装后旧书库可读取，签名和用户数据保持连续。

## 存储优化

- 中文 UI 字体使用从源码实际用字生成的 `NotoSansSC-Regular.otf` 子集，约 331 KB；正文和用户自定义内容缺少字形时由 Android 系统字体回退渲染。
- 未使用的 OpenSans 模板字体和 `dotnet_bot.png` 不再进入 Android 包；调试日志依赖也不会进入 Release 构建。
- 导出、设备同步和应用内更新文件统一写入应用缓存的 `Transfers`/`Updates` 目录。应用启动时清理超过 3 天的临时文件，不触碰书库、版本和同步数据。

## 常用命令

```powershell
$env:JAVA_HOME = 'C:\Program Files\Android\openjdk\jdk-21.0.8'
$env:ANDROID_HOME = 'C:\Users\chenyy\AppData\Local\Android\Sdk'

dotnet restore C:\Users\chenyy\Inkstone\src\Inkstone.Mobile\Inkstone.Mobile.csproj `
  --configfile C:\Users\chenyy\Inkstone\NuGet.Config

dotnet build C:\Users\chenyy\Inkstone\src\Inkstone.Mobile\Inkstone.Mobile.csproj `
  -f net10.0-android --no-restore

dotnet run --project C:\Users\chenyy\Inkstone\src\Inkstone.Core.Tests\Inkstone.Core.Tests.csproj `
  --no-restore
```

需要用 `adb install` 独立安装 Debug APK 时，应在构建命令中加入
`-p:EmbedAssembliesIntoApk=true -p:AndroidUseSharedRuntime=false`。普通 Debug 构建默认使用 Fast Deployment，不能只复制 APK 安装。

2026-08-03 移动导航与写作审校验收：独立 APK 已覆盖安装到 API 36 x86_64 模拟器；1080×2400 与 720×1600 竖屏布局无重叠；键盘关闭后悬浮入口可恢复；作品切换、章节搜索、章节选择自动关闭和系统返回键关闭抽屉均通过；写作栏审校统计、错字高亮、响应式建议浮框、点击定位和专注模式自动收起均通过；应用进程存活且无 AndroidRuntime、mono-rt 或 monodroid 崩溃日志。
