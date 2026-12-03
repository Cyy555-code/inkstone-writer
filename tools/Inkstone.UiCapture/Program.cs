using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Desktop;

namespace Inkstone.UiCapture;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WINDIR")))
        {
            var systemRoot = Environment.GetEnvironmentVariable("SystemRoot");
            Environment.SetEnvironmentVariable("WINDIR", string.IsNullOrWhiteSpace(systemRoot) ? @"C:\Windows" : systemRoot);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--probe", StringComparison.Ordinal))
        {
            ProbeLibrary(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--login", StringComparison.Ordinal))
        {
            CaptureLogin(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--profile", StringComparison.Ordinal))
        {
            CaptureProfile(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--series", StringComparison.Ordinal))
        {
            CaptureSeriesLibrary(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--volume", StringComparison.Ordinal))
        {
            CaptureVolumeName(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--new-project", StringComparison.Ordinal))
        {
            CaptureNewProject(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--new-project-inline", StringComparison.Ordinal))
        {
            CaptureNewProjectInline(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--new-features", StringComparison.Ordinal))
        {
            CaptureNewFeatures(args[1]);
            return;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--pricing", StringComparison.Ordinal))
        {
            var quote = new AiOfficialPricingService()
                .GetDeepSeekPricingAsync(args[1])
                .GetAwaiter()
                .GetResult();
            Console.WriteLine(
                $"{quote.Model}|{quote.ModelVersion}|{quote.Pricing.Currency}|"
                + $"{quote.Pricing.NonCachedInputPricePerMillion}|"
                + $"{quote.Pricing.CachedInputPricePerMillion}|"
                + $"{quote.Pricing.OutputPricePerMillion}|"
                + $"peak-notice={quote.HasUpcomingPeakPricingNotice}");
            return;
        }

        var outputDirectory = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.Combine(Environment.CurrentDirectory, "artifacts", "ui");
        var dataDirectory = Path.Combine(Path.GetTempPath(), "inkstone-ui-capture", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDirectory);

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var storage = new ProjectStorage(dataDirectory);
        var library = LibraryDocument.CreateSample();
        var customCoverData = CreateTestCoverData();
        library.ActiveProject.KnowledgeEntries =
        [
            new KnowledgeEntry
            {
                Type = KnowledgeEntryType.Character,
                Name = "林砚",
                Summary = "修复旧物的年轻人，收到失踪母亲从未来寄来的信。",
                Aliases = ["阿砚"],
            },
            new KnowledgeEntry
            {
                Type = KnowledgeEntryType.Location,
                Name = "白礁旧港邮局",
                Summary = "停用七年的海边邮局，每次大雾前都会出现来历不明的信。",
            },
            new KnowledgeEntry
            {
                Type = KnowledgeEntryType.Faction,
                Name = "雾港夜巡队",
                Summary = "负责封锁雾墙的民间组织，与旧港邮局保持秘密交易。",
            },
        ];
        var reviewChapter = library.ActiveProject.ActiveChapter;
        reviewChapter.Scenes =
        [
            new Scene
            {
                Id = "capture-scene-letter",
                Title = "雾中来信",
                PovCharacter = "林砚",
                Location = "旧港修复铺",
                StoryTime = "第一天凌晨四点",
                Goal = "确认信件来源",
                Conflict = "邮戳日期来自明天",
                Outcome = "决定前往旧港邮局",
                Notes = "压低环境声，突出纸张摩擦声。",
                Status = SceneStatus.Revising,
            },
            new Scene
            {
                Id = "capture-scene-postmark",
                Title = "检查邮戳",
                PovCharacter = "林砚",
                Location = "旧港修复铺",
                StoryTime = "第一天凌晨四点十分",
                Goal = "验证日期是否被篡改",
                Conflict = "墨迹和纸张年份互相矛盾",
                Outcome = "发现旧邮局储物柜编号",
                Status = SceneStatus.Draft,
            },
            new Scene
            {
                Id = "capture-scene-decision",
                Title = "决定赴约",
                PovCharacter = "林砚",
                Location = "防波堤",
                StoryTime = "第一天黎明",
                Goal = "穿过涨潮前的雾区",
                Conflict = "夜巡队提前封锁旧港",
                Status = SceneStatus.Planned,
            },
        ];
        library.ActiveProject.Chapters[1].Scenes =
        [
            new Scene
            {
                Id = "capture-scene-clock",
                Title = "停在六点十七分的钟",
                PovCharacter = "林砚",
                Location = "白礁旧港邮局",
                StoryTime = "第一天清晨",
                Status = SceneStatus.Planned,
            },
        ];
        reviewChapter.Content = "既使他在次检查信封，也没有发现问题。";
        reviewChapter.Annotations =
        [
            new ChapterAnnotation
            {
                Id = "capture-annotation-wording",
                Start = 0,
                Length = 2,
                Quote = "既使",
                Note = "确认这里是人物口语，还是需要统一为“即使”。",
                Color = "Amber",
            },
            new ChapterAnnotation
            {
                Id = "capture-annotation-ending",
                Start = 15,
                Length = 2,
                Quote = "问题",
                Note = "结尾可以补一个具体异常，让章节钩子更明确。",
                Color = "Teal",
                Status = AnnotationStatus.NeedsReview,
            },
        ];
        reviewChapter.RevisionTasks =
        [
            new RevisionTask { Id = "capture-task-reaction", Title = "补写林砚看到邮戳后的反应", Note = "控制在两句内，不提前解释时间规则。", Priority = RevisionTaskPriority.High },
            new RevisionTask { Id = "capture-task-sound", Title = "统一雾中的环境声", Note = "检查本卷里海浪和汽笛的描写。", Priority = RevisionTaskPriority.Normal, Status = RevisionTaskStatus.InProgress },
            new RevisionTask { Id = "capture-task-done", Title = "删去重复的信封颜色", Priority = RevisionTaskPriority.Low, Status = RevisionTaskStatus.Done },
        ];
        reviewChapter.Snapshots =
        [
            new ChapterSnapshot
            {
                Id = "capture-snapshot-first",
                Name = "收到反馈前",
                Title = reviewChapter.Title,
                Content = "他再次检查信封，仍然没有发现问题。",
                WordCount = ProofreadingService.CountWords("他再次检查信封，仍然没有发现问题。"),
                CreatedAt = DateTimeOffset.Now.AddHours(-2),
            },
            ChapterSnapshotService.Create(reviewChapter, "当前修订稿"),
        ];
        library.ActiveProject.ReviewByChapter[reviewChapter.Id] = new ProofreadingService()
            .Review(reviewChapter.Content)
            .ToList();
        library.ActiveProject.Inspirations =
        [
            new InspirationItem
            {
                GenerationId = "capture-generation",
                Mode = InspirationMode.Plot,
                Title = "让回信提前抵达",
                Content = "林砚还没有寄出回信，收件箱里却先出现了自己未来的答复。他必须判断这是警告、诱饵，还是另一个时间线中的求救。",
                Reason = "延续邮戳来自明天的核心悬念，并把被动收信转成主动选择。",
                Risk = "需要限定时间循环规则，避免未来信息可以无限解决问题。",
                ChapterId = reviewChapter.Id,
                Provider = "DeepSeek",
                Model = AiConfig.DefaultDeepSeekModel,
            },
            new InspirationItem
            {
                GenerationId = "capture-generation",
                Mode = InspirationMode.Conflict,
                Title = "守夜人要求交换名字",
                Content = "周逊愿意带林砚进入旧邮局，但条件不是烧信，而是让所有人暂时忘记母亲的名字。林砚必须在真相和记忆之间选择。",
                Reason = "让世界规则直接作用于人物关系，并制造可持续的代价。",
                Risk = "交换规则需要提前埋下可以验证的迹象。",
                ChapterId = reviewChapter.Id,
                Provider = "DeepSeek",
                Model = AiConfig.DefaultDeepSeekModel,
                IsFavorite = true,
                Status = InspirationStatus.Saved,
            },
            new InspirationItem
            {
                GenerationId = "capture-generation",
                Mode = InspirationMode.Character,
                Title = "母亲故意留下错误日期",
                Content = "林砚发现日期并非时间错乱，而是母亲生前约定的私人密码。真正的线索藏在邮戳分钟数和潮汐表之间。",
                Reason = "给母亲更多主动性，也能把情感记忆转化为调查行动。",
                Risk = "密码不能过于便利，应让错误解读先造成损失。",
                ChapterId = reviewChapter.Id,
                Provider = "DeepSeek",
                Model = AiConfig.DefaultDeepSeekModel,
            },
        ];
        var captureDate = DateOnly.FromDateTime(DateTime.Now);
        library.WritingStatistics = new WritingStatistics
        {
            DailyGoal = 2000,
            Days =
            [
                new WritingDayRecord { Date = captureDate, WordsWritten = 1280 },
                new WritingDayRecord { Date = captureDate.AddDays(-1), WordsWritten = 2140 },
                new WritingDayRecord { Date = captureDate.AddDays(-2), WordsWritten = 1760 },
            ],
        };
        library.AiUsageStatistics = new AiUsageStatistics
        {
            Days =
            [
                new AiUsageDayRecord
                {
                    Date = captureDate,
                    InputTokens = 12400,
                    OutputTokens = 2800,
                    TotalTokens = 15200,
                    CachedInputTokens = 6400,
                    RequestCount = 4,
                    Breakdowns =
                    [
                        new AiUsageBreakdownRecord
                        {
                            Provider = "DeepSeek",
                            Model = AiConfig.DefaultDeepSeekModel,
                            Feature = AiUsageFeature.Review,
                            InputTokens = 12400,
                            OutputTokens = 2800,
                            TotalTokens = 15200,
                            CachedInputTokens = 6400,
                            RequestCount = 4,
                            PricedRequestCount = 4,
                            BillingCurrency = "CNY",
                            EstimatedCost = 0.0468m,
                            LastUsedAt = DateTimeOffset.Now,
                        },
                    ],
                },
                new AiUsageDayRecord
                {
                    Date = captureDate.AddDays(-1),
                    InputTokens = 2400,
                    OutputTokens = 600,
                    TotalTokens = 3000,
                    RequestCount = 1,
                    Breakdowns =
                    [
                        new AiUsageBreakdownRecord
                        {
                            Provider = "DeepSeek",
                            Model = AiConfig.DefaultDeepSeekModel,
                            Feature = AiUsageFeature.Inspiration,
                            InputTokens = 2400,
                            OutputTokens = 600,
                            TotalTokens = 3000,
                            RequestCount = 1,
                            PricedRequestCount = 1,
                            BillingCurrency = "CNY",
                            EstimatedCost = 0.0112m,
                            LastUsedAt = DateTimeOffset.Now.AddDays(-1),
                        },
                    ],
                },
            ],
        };
        library.ActiveProject.LastConsistencyReport = new ConsistencyReport
        {
            SourceFingerprint = ProjectConsistencyService.ComputeFingerprint(library.ActiveProject),
            Model = AiConfig.DefaultDeepSeekModel,
            Issues =
            [
                new ConsistencyIssue
                {
                    Type = ConsistencyIssueType.Timeline,
                    Severity = ConsistencySeverity.Critical,
                    Title = "邮戳日期与渡船失踪时间冲突",
                    Message = "第一章写明邮戳来自明天，但第三章的档案又把同一封信登记在七年前的渡船事故当天。",
                    Suggestion = "确认信件经历的时间路径，并统一档案登记日期。",
                    ChapterId = library.ActiveProject.Chapters[0].Id,
                    RelatedChapterId = library.ActiveProject.Chapters[2].Id,
                },
                new ConsistencyIssue
                {
                    Type = ConsistencyIssueType.Character,
                    Severity = ConsistencySeverity.Warning,
                    Title = "林砚是否惧水需要确认",
                    Message = "资料库写明林砚惧怕深水，第二章却直接描述他独自潜入旧港水道，没有交代心理变化。",
                    ChapterId = library.ActiveProject.Chapters[1].Id,
                },
                new ConsistencyIssue
                {
                    Type = ConsistencyIssueType.WorldRule,
                    Severity = ConsistencySeverity.Info,
                    Title = "雾墙规则可以提前埋线",
                    Message = "夜巡队知道雾墙开启条件，但前两章尚未出现对应线索。",
                },
            ],
        };
        library.ActiveProject.ProofreadingSettings.Dictionary =
        [
            new CustomDictionaryEntry { Type = CustomDictionaryEntryType.Replacement, Term = "雾墙门", Replacement = "雾墙之门", Note = "世界观固定写法" },
            new CustomDictionaryEntry { Type = CustomDictionaryEntryType.ProtectedTerm, Term = "白礁旧港", Note = "核心地点" },
            new CustomDictionaryEntry { Type = CustomDictionaryEntryType.IgnoredTerm, Term = "潮汛", Note = "故事内自定义术语" },
        ];
        library.ActiveProject.CreativePlan = new CreativePlan
        {
            Timeline =
            [
                new TimelineEvent { TimeLabel = "七年前", Title = "渡船失踪", Description = "母亲乘坐的渡船在白礁附近失去信号。", SortOrder = 0, Status = PlanningItemStatus.Completed },
                new TimelineEvent { TimeLabel = "第一天凌晨", Title = "收到明日来信", Description = "林砚在修复铺收到母亲寄来的信，邮戳日期却来自明天。", ChapterId = reviewChapter.Id, SortOrder = 1, Status = PlanningItemStatus.InProgress },
                new TimelineEvent { TimeLabel = "第三天傍晚", Title = "雾墙开启", Description = "潮位抵达红线，旧港邮局在浓雾中重新亮灯。", SortOrder = 2 },
            ],
            Foreshadowing =
            [
                new ForeshadowingItem
                {
                    Title = "停在六点十七分的钟",
                    Purpose = "把渡船失踪时间藏进反复出现的环境异常。",
                    Setup = "旧邮局所有时钟停在同一刻。",
                    ReaderClue = "不同地点的钟同时停摆，但人物最初把它归因于受潮。",
                    Payoff = "对应渡船最后一次呼叫时间。",
                    Notes = "在第二卷回收前，只增加重复次数，不直接解释原因。",
                    SetupChapterId = reviewChapter.Id,
                    PayoffChapterId = library.ActiveProject.Chapters[1].Id,
                    Status = PlanningItemStatus.InProgress,
                },
            ],
            CharacterArcs =
            [
                new CharacterArc { CharacterName = "林砚", StartState = "回避母亲失踪的真相", TurningPoint = "发现母亲主动进入雾墙", EndState = "接受无法挽回过去并接管邮局" },
            ],
        };
        library.AiTasks =
        [
            new AiTaskRecord { ProjectId = library.ActiveProject.Id, ChapterId = reviewChapter.Id, Type = AiTaskType.Review, Status = AiTaskStatus.Completed, Title = "AI 审校 · 潮汛留下的信", Message = "审校完成 · 6 项建议", Provider = "DeepSeek", Model = AiConfig.DefaultDeepSeekModel, CreatedAt = DateTimeOffset.Now.AddMinutes(-8), CompletedAt = DateTimeOffset.Now.AddMinutes(-6) },
            new AiTaskRecord { ProjectId = library.ActiveProject.Id, Type = AiTaskType.Consistency, Status = AiTaskStatus.Interrupted, Title = "全书一致性 · 雾港来信", Message = "上次退出时任务尚未完成，可重试", Provider = "DeepSeek", Model = AiConfig.DefaultDeepSeekModel, CreatedAt = DateTimeOffset.Now.AddHours(-1) },
            new AiTaskRecord { ProjectId = library.ActiveProject.Id, ChapterId = reviewChapter.Id, Type = AiTaskType.Inspiration, Status = AiTaskStatus.Failed, Title = "灵感 · 潮汛留下的信", Message = "任务失败，可重试", Error = "连接暂时不可用", Provider = "DeepSeek", Model = AiConfig.DefaultDeepSeekModel, CreatedAt = DateTimeOffset.Now.AddDays(-1) },
        ];
        var secondProject = ProjectDocument.CreateBlank("纸上星河");
        secondProject.Profile = new NovelProfile
        {
            Author = "沈遥",
            Genre = "科幻",
            SerializationStatus = "筹备中",
            Synopsis = "航天员在返航后发现，地球上的每一封信都来自不同的时间线。",
            Tags = ["科幻", "群像", "时间线"],
            TargetWordCount = 180000,
            CoverImageData = customCoverData,
            CoverImageMimeType = "image/png",
        };
        secondProject.Chapters.Add(new Chapter
        {
            Title = "第二章 星图背面",
            VolumeId = secondProject.Volumes[0].Id,
            Content = "星图背面写着一串不属于这个时代的坐标。",
        });
        library.Projects.Add(secondProject);
        storage.SaveLibrary(library);
        new AppUpdateSettingsStore(dataDirectory).SaveAsync(new AppUpdateSettings
        {
            AutomaticChecksEnabled = false,
        }).GetAwaiter().GetResult();
        var window = new MainWindow(storage)
        {
            Width = 1280,
            Height = 720,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };

        try
        {
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(650));
            var windowLibraryField = typeof(MainWindow).GetField("_library", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("无法读取桌面验收数据。");
            var windowLibrary = (LibraryDocument?)windowLibraryField.GetValue(window)
                ?? throw new InvalidOperationException("桌面验收数据不存在。");

            AssertChecked(window, "HomeNav", "桌面启动后没有进入小说主页。");
            AssertVisible(window, "HomePanel", "小说主页没有显示。");
            AssertCollapsed(window, "SidebarHost", "小说主页仍显示章节侧栏。");
            AssertCollapsed(window, "InspectorHost", "小说主页仍显示审校侧栏。");
            AssertText(window, "HomeTitleText", "雾港来信", "小说主页没有显示当前书名。");
            AssertText(window, "HomeAuthorText", "砚台示例", "小说主页没有显示作者。");
            AssertText(window, "HomeGenreText", "悬疑", "小说主页没有显示题材。");
            AssertText(window, "HomeChapterCountText", "3", "小说主页章节统计不正确。");
            AssertText(window, "HomeVolumeCountText", "1", "小说主页分卷统计不正确。");
            AssertVisible(window, "HomeGeneratedCover", "默认作品没有显示自动封面。");
            AssertCollapsed(window, "HomeCoverImage", "默认作品错误显示了自定义封面。");
            AssertNoOverlap(window, "HomeCoverFrame", "HomeDetailsPanel", "常规窗口中封面与作品资料发生重叠。");
            Capture(window, Path.Combine(outputDirectory, "novel-home-regular-150.png"));

            Click(window, "PublishingButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(420));
            AssertVisible(window, "PublishingCenterPanel", "发布中心没有显示在主窗口工作区。");
            AssertChecked(window, "PublishingNav", "打开发布中心后导航状态没有更新。");
            AssertCollapsed(window, "HomePanel", "打开发布中心后主页仍然显示。");
            if (Application.Current.Windows.Count != 1)
                throw new InvalidOperationException("发布中心不应创建独立二级窗口。");
            var publishingHost = window.FindName("PublishingCenterHost") as ContentControl
                ?? throw new InvalidOperationException("发布中心工作区不存在。");
            var publishingView = publishingHost.Content as PublishingCenterView
                ?? throw new InvalidOperationException("发布中心工作区没有创建内容页面。");
            AssertVisible(publishingView, "BackButton", "发布中心没有返回工作台入口。");
            AssertVisible(publishingView, "FanqieActionsPanel", "番茄发布流程没有显示单一主操作区。");
            AssertVisible(publishingView, "OneClickPublishButton", "番茄一键发布按钮不可见。");
            AssertText(publishingView, "OneClickPublishButtonText", "连接番茄账号", "未绑定时主按钮没有引导连接账号。");
            AssertCollapsed(publishingView, "OtherPublishingActionsPanel", "番茄平台仍显示复制和准备等多组主操作。");
            Capture(window, Path.Combine(outputDirectory, "publishing-center-inline-main-window.png"));
            var detailContent = publishingView.FindName("DetailContent") as Grid
                ?? throw new InvalidOperationException("发布中心章节详情区域不存在。");
            var detailScroll = FindVisualChildren<ScrollViewer>(detailContent)
                .OrderByDescending(scroll => scroll.ExtentHeight - scroll.ViewportHeight)
                .FirstOrDefault()
                ?? throw new InvalidOperationException("发布中心章节详情滚动区域不存在。");
            detailScroll.ScrollToEnd();
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            Capture(window, Path.Combine(outputDirectory, "publishing-center-one-click-actions.png"));
            detailScroll.ScrollToTop();
            Click(publishingView, "BackButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            AssertVisible(window, "HomePanel", "发布中心返回后没有恢复原来的主页。");
            AssertCollapsed(window, "PublishingCenterPanel", "返回工作台后发布中心仍然打开。");

            Click(window, "NewProjectButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            AssertVisible(window, "NewProjectPanel", "新建作品没有显示在当前工作台。");
            AssertCollapsed(window, "HomePanel", "打开新建作品时仍显示主页内容。");
            if (Application.Current.Windows.Count != 1)
                throw new InvalidOperationException("新建作品流程不应创建独立的二级窗口。");
            Capture(window, Path.Combine(outputDirectory, "new-project-inline-main-window.png"));
            var inlineNewProject = (NewProjectForm)(window.FindName("InlineNewProjectForm")
                ?? throw new InvalidOperationException("内嵌新建作品页面不存在。"));
            if (inlineNewProject.ActualWidth < window.ActualWidth * 0.75)
                throw new InvalidOperationException("新建作品页面在宽窗口中没有使用足够的可用宽度。");
            Click(inlineNewProject, "CancelButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            AssertVisible(window, "HomePanel", "取消内嵌新建作品后没有返回原页面。");
            AssertCollapsed(window, "NewProjectPanel", "取消新建作品后页面仍然打开。");

            SelectRadio(window, "WriteNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(320));
            Capture(window, Path.Combine(outputDirectory, "writing-canvas-regular-150.png"));
            Click(window, "FocusButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            Capture(window, Path.Combine(outputDirectory, "writing-canvas-focus-150.png"));
            Click(window, "FocusButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            SelectRadio(window, "HomeNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(260));

            window.Width = 800;
            window.Height = 620;
            PumpDispatcher(TimeSpan.FromMilliseconds(620));
            AssertVisible(window, "HomePanel", "最小窗口中小说主页被隐藏。");
            AssertVisible(window, "HomeNav", "最小窗口中主页入口被隐藏。");
            AssertVisible(window, "EditNovelProfileButton", "最小窗口中编辑资料入口不可见。");
            AssertNoOverlap(window, "HomeCoverFrame", "HomeDetailsPanel", "最小窗口中封面与作品资料发生重叠。");
            Capture(window, Path.Combine(outputDirectory, "novel-home-minimum-150.png"));
            SelectRadio(window, "WriteNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(620));
            Capture(window, Path.Combine(outputDirectory, "writing-canvas-regular-minimum-150.png"));
            Click(window, "FocusButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            Capture(window, Path.Combine(outputDirectory, "writing-canvas-focus-minimum-150.png"));
            Click(window, "FocusButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            SelectRadio(window, "HomeNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            window.Width = 1280;
            window.Height = 720;
            PumpDispatcher(TimeSpan.FromMilliseconds(300));

            var projectSwitcher = window.FindName("ProjectSwitcher") as ComboBox
                ?? throw new InvalidOperationException("顶部缺少小说切换器。");
            projectSwitcher.SelectedItem = windowLibrary.Projects.Single(project => project.Id == secondProject.Id);
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            AssertText(window, "HomeTitleText", "纸上星河", "切换小说后主页书名没有更新。");
            AssertText(window, "HomeAuthorText", "沈遥", "切换小说后作者没有更新。");
            AssertVisible(window, "HomeCoverImage", "切换小说后自定义封面没有显示。");
            AssertCollapsed(window, "HomeGeneratedCover", "显示自定义封面时自动封面没有隐藏。");
            Capture(window, Path.Combine(outputDirectory, "novel-home-custom-cover-150.png"));
            projectSwitcher.SelectedItem = windowLibrary.Projects[0];
            PumpDispatcher(TimeSpan.FromMilliseconds(240));

            var profileSaved = false;
            var profileTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            profileTimer.Tick += (_, _) =>
            {
                var profileWindow = Application.Current.Windows.OfType<NovelProfileWindow>().FirstOrDefault();
                if (profileWindow is null) return;
                profileTimer.Stop();
                AssertText(profileWindow, "TitleBox", "雾港来信", "作品资料窗口没有读取当前书名。");
                var selectedGenre = ((profileWindow.FindName("GenreCombo") as ComboBox)?.SelectedItem as ComboBoxItem)?.Content?.ToString();
                if (!string.Equals(selectedGenre, "悬疑", StringComparison.Ordinal))
                    throw new InvalidOperationException("作品资料窗口没有正确回填题材。");
                (profileWindow.FindName("AuthorBox") as TextBox)!.Text = "林舟";
                (profileWindow.FindName("SynopsisBox") as TextBox)!.Text = "雾港的每一场大雾，都会送来一封写自未来的信。";
                (profileWindow.FindName("TagsBox") as TextBox)!.Text = "悬疑、海港、时间谜题";
                (profileWindow.FindName("TargetWordCountBox") as TextBox)!.Text = "160000";
                var deadline = DateTime.Today.AddDays(14);
                var deadlinePicker = profileWindow.FindName("DeadlinePicker") as DatePicker
                    ?? throw new InvalidOperationException("作品资料中缺少完成日期控件。");
                deadlinePicker.SelectedDate = deadline;
                deadlinePicker.ApplyTemplate();
                var calendarButton = deadlinePicker.Template.FindName("PART_Button", deadlinePicker) as Button
                    ?? throw new InvalidOperationException("玻璃日期控件缺少日历按钮模板部件。");
                calendarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpDispatcher(TimeSpan.FromMilliseconds(120));
                if (!deadlinePicker.IsDropDownOpen)
                    throw new InvalidOperationException("点击玻璃日历按钮后没有打开日期选择弹层。");
                deadlinePicker.IsDropDownOpen = false;
                SetProfileCover(profileWindow, customCoverData, "image/png");
                AssertVisible(profileWindow, "CoverPreviewImage", "作品资料窗口没有预览自定义封面。");
                Capture(profileWindow, Path.Combine(outputDirectory, "novel-profile-editor-150.png"));
                Click(profileWindow, "SaveProfileButton");
                profileSaved = true;
            };
            profileTimer.Start();
            Click(window, "EditNovelProfileButton");
            if (!profileSaved) throw new InvalidOperationException("作品资料窗口没有完成保存。");
            PumpDispatcher(TimeSpan.FromMilliseconds(720));
            AssertText(window, "HomeAuthorText", "林舟", "保存作品资料后主页作者没有刷新。");
            AssertVisible(window, "HomeCoverImage", "保存作品资料后主页自定义封面没有刷新。");
            var persistedProject = storage.LoadLibraryAsync().GetAwaiter().GetResult().Projects
                .Single(project => project.Id == library.Projects[0].Id);
            if (persistedProject.Profile.Author != "林舟"
                || persistedProject.Profile.TargetWordCount != 160000
                || persistedProject.Profile.Deadline != DateOnly.FromDateTime(DateTime.Today.AddDays(14))
                || persistedProject.Profile.CoverImageData != customCoverData)
                throw new InvalidOperationException("关闭前重新读取工作区时，作品主页资料没有完整保存。");
            Capture(window, Path.Combine(outputDirectory, "novel-home-edited-150.png"));

            SelectRadio(window, "OutlineNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            AssertVisible(window, "OutlinePanel", "大纲页面没有显示。");
            AssertText(window, "OutlineSummaryText", "6 个情节点 · 1 个写作中 · 完成度 17%", "大纲完成度摘要不正确。");
            AssertNoOverlap(window, "OutlineTitlePanel", "OutlineActions", "大纲页标题和操作按钮发生重叠。");
            var setupOutline = window.FindName("SetupList") as ListBox
                ?? throw new InvalidOperationException("大纲页缺少开端列表。");
            var risingOutline = window.FindName("RisingList") as ListBox
                ?? throw new InvalidOperationException("大纲页缺少发展列表。");
            if (setupOutline.Items.Count != 2 || risingOutline.Items.Count != 2)
                throw new InvalidOperationException("大纲四幕卡片数量不正确。");
            Capture(window, Path.Combine(outputDirectory, "outline-board-regular-150.png"));

            var outlineMenuButton = FindVisualChildren<Button>(setupOutline)
                .FirstOrDefault(button => string.Equals(button.ToolTip?.ToString(), "编辑、排序与移动", StringComparison.Ordinal))
                ?? throw new InvalidOperationException("大纲卡片缺少操作菜单。");
            outlineMenuButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            var outlineMenu = outlineMenuButton.ContextMenu
                ?? throw new InvalidOperationException("大纲卡片操作菜单未创建。");
            if (!outlineMenu.IsOpen
                || outlineMenu.Items[0] is not MenuItem { Tag: string outlineId }
                || outlineId != windowLibrary.ActiveProject.Outline[0].Id
                || outlineMenu.Items[1] is not MenuItem { IsEnabled: true })
                throw new InvalidOperationException("大纲卡片操作菜单没有绑定当前情节点或关联章节。");
            outlineMenu.IsOpen = false;

            window.Width = 800;
            window.Height = 620;
            PumpDispatcher(TimeSpan.FromMilliseconds(620));
            AssertVisible(window, "OutlinePanel", "最小窗口中大纲页被隐藏。");
            AssertNoOverlap(window, "OutlineTitlePanel", "OutlineActions", "最小窗口中大纲标题和操作按钮发生重叠。");
            Capture(window, Path.Combine(outputDirectory, "outline-board-minimum-150.png"));
            window.Width = 1280;
            window.Height = 720;
            PumpDispatcher(TimeSpan.FromMilliseconds(300));

            SelectRadio(window, "OutlineChapterTab");
            PumpDispatcher(TimeSpan.FromMilliseconds(240));
            AssertVisible(window, "ChapterOutlineView", "章节细纲页没有显示。");
            var chapterOutlineList = window.FindName("ChapterOutlineList") as ListBox
                ?? throw new InvalidOperationException("章节细纲页缺少章节列表。");
            if (chapterOutlineList.Items.Count != windowLibrary.ActiveProject.Chapters.Count)
                throw new InvalidOperationException("章节细纲列表没有覆盖全部章节。");
            var chapterOutlinePurpose = window.FindName("ChapterOutlinePurposeBox") as TextBox
                ?? throw new InvalidOperationException("章节细纲页缺少章节作用输入框。");
            if (string.IsNullOrWhiteSpace(chapterOutlinePurpose.Text))
                throw new InvalidOperationException("章节细纲页没有读取当前章节的细纲内容。");
            AssertNoOverlap(window, "OutlineTabsSelector", "OutlineTabsHint", "章节细纲页签和说明文字发生重叠。");
            Capture(window, Path.Combine(outputDirectory, "chapter-outline-regular-150.png"));

            window.Width = 800;
            window.Height = 620;
            PumpDispatcher(TimeSpan.FromMilliseconds(620));
            AssertVisible(window, "ChapterOutlineView", "最小窗口中章节细纲页被隐藏。");
            AssertNoOverlap(window, "OutlineTabsSelector", "OutlineTabsHint", "最小窗口中大纲页签和说明文字发生重叠。");
            Capture(window, Path.Combine(outputDirectory, "chapter-outline-minimum-150.png"));

            window.Width = 1280;
            window.Height = 720;
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            SelectRadio(window, "OutlineForeshadowingTab");
            PumpDispatcher(TimeSpan.FromMilliseconds(240));
            AssertVisible(window, "OutlineForeshadowingView", "伏笔设计页没有显示。");
            var foreshadowingList = window.FindName("OutlineForeshadowingList") as ListBox
                ?? throw new InvalidOperationException("伏笔设计页缺少伏笔列表。");
            if (foreshadowingList.Items.Count != 1)
                throw new InvalidOperationException("伏笔设计页没有显示共用的创作规划数据。");
            Capture(window, Path.Combine(outputDirectory, "foreshadowing-design-regular-150.png"));

            window.Width = 800;
            window.Height = 620;
            PumpDispatcher(TimeSpan.FromMilliseconds(620));
            AssertVisible(window, "OutlineForeshadowingView", "最小窗口中伏笔设计页被隐藏。");
            Capture(window, Path.Combine(outputDirectory, "foreshadowing-design-minimum-150.png"));

            window.Width = 1280;
            window.Height = 720;
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            SelectRadio(window, "OutlineMasterTab");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));

            var outlineEditor = new OutlineItemWindow(windowLibrary.ActiveProject.Chapters, windowLibrary.ActiveProject.Outline[0])
            {
                Owner = window,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            outlineEditor.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            AssertText(outlineEditor, "TitleBox", "收到明日来信", "情节点编辑窗口没有回填标题。");
            if ((outlineEditor.FindName("StatusCombo") as ComboBox)?.SelectedIndex != 2
                || (outlineEditor.FindName("ChapterCombo") as ComboBox)?.SelectedIndex != 1)
                throw new InvalidOperationException("情节点编辑窗口没有回填状态或关联章节。");
            Capture(outlineEditor, Path.Combine(outputDirectory, "outline-item-editor-150.png"));
            outlineEditor.Close();

            var outlinePrompt = new OutlinePromptWindow
            {
                Owner = window,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            outlinePrompt.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            if (outlinePrompt.ReplaceExisting)
                throw new InvalidOperationException("AI 大纲默认写入方式应为追加。");
            (outlinePrompt.FindName("ReplaceModeRadio") as RadioButton)!.IsChecked = true;
            if (!outlinePrompt.ReplaceExisting)
                throw new InvalidOperationException("AI 大纲无法切换到替换模式。");
            Capture(outlinePrompt, Path.Combine(outputDirectory, "outline-ai-planning-150.png"));
            outlinePrompt.Close();

            var foreshadowingEditor = new PlanningItemWindow(
                PlanningEditorMode.Foreshadowing,
                windowLibrary.ActiveProject,
                windowLibrary.ActiveProject.CreativePlan.Foreshadowing[0])
            {
                Owner = window,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            foreshadowingEditor.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            AssertText(foreshadowingEditor, "ForeshadowingPurposeBox", "把渡船失踪时间藏进反复出现的环境异常。", "伏笔编辑窗口没有回填设计目的。");
            AssertText(foreshadowingEditor, "ForeshadowingClueBox", "不同地点的钟同时停摆，但人物最初把它归因于受潮。", "伏笔编辑窗口没有回填读者线索。");
            AssertText(foreshadowingEditor, "ForeshadowingNotesBox", "在第二卷回收前，只增加重复次数，不直接解释原因。", "伏笔编辑窗口没有回填设计备注。");
            Capture(foreshadowingEditor, Path.Combine(outputDirectory, "foreshadowing-editor-150.png"));
            foreshadowingEditor.Close();

            SelectRadio(window, "HomeNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(220));

            var importResult = ManuscriptImportService.ParseText("""
                第一卷 雾起

                第一章 来信
                凌晨四点，雾从海面漫进来。

                第二章 灯塔
                灯塔在六点十七分停摆。

                第三章 回声
                潮水把一只旧木箱推上岸。
                """, "导入的雾港来信");
            var importAccepted = false;
            var importTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            importTimer.Tick += (_, _) =>
            {
                var importWindow = Application.Current.Windows.OfType<ManuscriptImportWindow>().FirstOrDefault();
                if (importWindow is null) return;
                importTimer.Stop();
                AssertText(importWindow, "ImportTitleBox", "导入的雾港来信", "导入预览没有回填作品名称。");
                var importItems = (importWindow.FindName("ImportChapterList") as ListBox)?.Items
                    .OfType<ImportChapterItem>().ToList() ?? throw new InvalidOperationException("导入预览缺少章节列表。");
                if (importItems.Count != 3) throw new InvalidOperationException("导入预览章节数量不正确。");
                importItems[1].IsSelected = false;
                typeof(ManuscriptImportWindow).GetMethod("UpdateSummary", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(importWindow, null);
                Capture(importWindow, Path.Combine(outputDirectory, "manuscript-import-preview-150.png"));
                Click(importWindow, "ConfirmImportButton");
                importAccepted = true;
            };
            importTimer.Start();
            var importDialog = new ManuscriptImportWindow(importResult, windowLibrary.ActiveProject)
            {
                Owner = window,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            importDialog.ShowDialog();
            if (!importAccepted || importDialog.Result is null || importDialog.Result.SelectedChapterIds.Count != 2)
                throw new InvalidOperationException("导入预览没有按选择结果生成新小说。");

            var recentChapters = window.FindName("HomeRecentChapterList") as ItemsControl
                ?? throw new InvalidOperationException("小说主页缺少最近章节列表。");
            var secondChapterId = windowLibrary.Projects[0].Chapters[1].Id;
            FindVisualChildren<Button>(recentChapters)
                .Single(button => string.Equals(button.Tag?.ToString(), secondChapterId, StringComparison.Ordinal))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            AssertChecked(window, "WriteNav", "点击最近章节后没有进入写作页。");
            if (windowLibrary.ActiveProject.ActiveChapterId != secondChapterId)
                throw new InvalidOperationException("点击最近章节后没有切换到对应章节。");
            SelectRadio(window, "HomeNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            recentChapters = (ItemsControl)window.FindName("HomeRecentChapterList");
            FindVisualChildren<Button>(recentChapters)
                .Single(button => string.Equals(button.Tag?.ToString(), reviewChapter.Id, StringComparison.Ordinal))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            AssertChecked(window, "WriteNav", "从主页返回当前章节后没有进入写作页。");
            if (windowLibrary.ActiveProject.ActiveChapterId != reviewChapter.Id)
                throw new InvalidOperationException("从主页返回当前章节时定位不正确。");

            var todayWriting = window.FindName("TodayWritingText") as TextBlock
                ?? throw new InvalidOperationException("今日写作统计不存在。");
            if (!todayWriting.Text.Contains("1,280", StringComparison.Ordinal))
                throw new InvalidOperationException("今日写作字数没有显示保存的活动记录。");

            var taskButton = window.FindName("AiTasksButton") as Button
                ?? throw new InvalidOperationException("顶部缺少 AI 任务中心入口。");
            var taskBadge = window.FindName("AiTaskBadgeText") as TextBlock
                ?? throw new InvalidOperationException("AI 任务入口缺少状态角标。");
            if (!taskButton.IsVisible || taskBadge.Text != "2")
                throw new InvalidOperationException("AI 任务入口没有显示待处理任务数量。");

            var revisionSourceEditor = window.FindName("ChapterBodyBox") as TextBox
                ?? throw new InvalidOperationException("正文编辑器不存在。");
            revisionSourceEditor.Select(0, 2);
            var revisionCaptured = false;
            var revisionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            revisionTimer.Tick += (_, _) =>
            {
                var revisionWindow = Application.Current.Windows.OfType<RevisionCenterWindow>().FirstOrDefault();
                if (revisionWindow is null) return;
                revisionTimer.Stop();
                revisionWindow.Width = 800;
                revisionWindow.Height = 620;
                revisionWindow.UpdateLayout();
                AssertText(revisionWindow, "SelectionQuoteText", "“既使”", "修订中心没有读取正文选区。");
                var annotationList = revisionWindow.FindName("AnnotationList") as ListBox
                    ?? throw new InvalidOperationException("修订中心缺少批注列表。");
                if (annotationList.Items.Count != 2)
                    throw new InvalidOperationException("修订中心没有显示保存的批注。");
                Capture(revisionWindow, Path.Combine(outputDirectory, "revision-center-annotations-150.png"));

                var revisionTabs = revisionWindow.FindName("RevisionTabs") as TabControl
                    ?? throw new InvalidOperationException("修订中心缺少功能页签。");
                revisionTabs.SelectedIndex = 1;
                revisionWindow.UpdateLayout();
                var revisionTasks = revisionWindow.FindName("TaskList") as ListBox
                    ?? throw new InvalidOperationException("修订中心缺少任务列表。");
                if (revisionTasks.Items.Count != 2)
                    throw new InvalidOperationException("修订中心待处理任务筛选不正确。");
                Capture(revisionWindow, Path.Combine(outputDirectory, "revision-center-tasks-150.png"));

                revisionTabs.SelectedIndex = 2;
                revisionWindow.UpdateLayout();
                var snapshotList = revisionWindow.FindName("SnapshotList") as ListBox
                    ?? throw new InvalidOperationException("修订中心缺少快照列表。");
                if (snapshotList.Items.Count != 2)
                    throw new InvalidOperationException("修订中心没有显示章节快照。");
                snapshotList.SelectedIndex = 1;
                revisionWindow.UpdateLayout();
                AssertVisible(revisionWindow, "RestoreSnapshotButton", "章节快照缺少恢复入口。");
                Capture(revisionWindow, Path.Combine(outputDirectory, "revision-center-snapshots-150.png"));
                revisionCaptured = true;
                revisionWindow.Close();
            };
            revisionTimer.Start();
            Click(window, "RevisionCenterButton");
            if (!revisionCaptured) throw new InvalidOperationException("修订中心没有完成离屏验收。");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            var annotationAdornerField = typeof(MainWindow).GetField("_chapterAnnotationAdorner", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("正文批注高亮层不存在。");
            if (annotationAdornerField.GetValue(window) is not ChapterAnnotationAdorner)
                throw new InvalidOperationException("正文批注高亮层没有挂载到编辑器。");
            Capture(window, Path.Combine(outputDirectory, "revision-highlights-150.png"));

            var liveLibrary = windowLibrary;
            liveLibrary.AiTasks.Insert(0, new AiTaskRecord
            {
                ProjectId = liveLibrary.ActiveProject.Id,
                ChapterId = liveLibrary.ActiveProject.ActiveChapter.Id,
                Type = AiTaskType.Review,
                Status = AiTaskStatus.Running,
                Title = "AI 审校 · 潮汛留下的信",
                Message = "正在检查第 2/5 段，可继续写作",
                ProgressCurrent = 2,
                ProgressTotal = 5,
                Provider = "DeepSeek",
                Model = AiConfig.DefaultDeepSeekModel,
                CreatedAt = DateTimeOffset.Now,
                StartedAt = DateTimeOffset.Now,
            });
            var refreshTaskChrome = typeof(MainWindow).GetMethod("RefreshAiTaskChrome", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("AI 任务状态刷新入口不存在。");
            refreshTaskChrome.Invoke(window, null);
            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            AssertVisible(window, "AiTaskActivityButton", "宽窗口没有显示进行中的 AI 任务摘要。");
            if (taskBadge.Text != "1")
                throw new InvalidOperationException("AI 任务入口没有优先显示进行中任务数量。");
            Click(window, "AiTasksButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(280));
            AssertChecked(window, "AiTasksToolTab", "顶部 AI 任务入口没有打开任务中心。");
            Click(window, "AiTasksButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            Capture(window, Path.Combine(outputDirectory, "ai-task-running-150.png"));

            var goalCaptured = false;
            var goalCaptureTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            goalCaptureTimer.Tick += (_, _) =>
            {
                var goalWindow = Application.Current.Windows.OfType<WritingDashboardWindow>().FirstOrDefault();
                if (goalWindow is null) return;
                goalCaptureTimer.Stop();
                var goalBox = goalWindow.FindName("DailyGoalBox") as TextBox
                    ?? throw new InvalidOperationException("每日目标输入框不存在。");
                if (goalBox.Text != "2000")
                    throw new InvalidOperationException("每日目标设置窗口没有读取当前目标。");
                Capture(goalWindow, Path.Combine(outputDirectory, "writing-goal-150.png"));
                goalCaptured = true;
                goalWindow.Close();
            };
            goalCaptureTimer.Start();
            Click(window, "WritingStatsButton");
            if (!goalCaptured) throw new InvalidOperationException("写作目标设置窗口没有打开。");
            PumpDispatcher(TimeSpan.FromMilliseconds(320));

            var settingsCaptured = false;
            var settingsCaptureTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            settingsCaptureTimer.Tick += (_, _) =>
            {
                var settingsWindow = Application.Current.Windows.OfType<SettingsWindow>().FirstOrDefault();
                if (settingsWindow is null) return;
                settingsCaptureTimer.Stop();
                var todayTokens = settingsWindow.FindName("TokenTodayText") as TextBlock
                    ?? throw new InvalidOperationException("Token 今日合计不存在。");
                var totalTokens = settingsWindow.FindName("TokenTotalText") as TextBlock
                    ?? throw new InvalidOperationException("Token 累计合计不存在。");
                if (todayTokens.Text != "15.2k" || totalTokens.Text != "18.2k")
                    throw new InvalidOperationException("Token 用量统计没有显示保存的记录。");
                var todayCost = settingsWindow.FindName("TodayCostText") as TextBlock
                    ?? throw new InvalidOperationException("今日费用不存在。");
                var totalCost = settingsWindow.FindName("TotalCostText") as TextBlock
                    ?? throw new InvalidOperationException("累计费用不存在。");
                if (todayCost.Text != "¥0.0468" || totalCost.Text != "¥0.0580")
                    throw new InvalidOperationException("AI 费用统计没有显示保存的记录。");
                Capture(settingsWindow, Path.Combine(outputDirectory, "ai-token-usage-150.png"));
                var pricingScroll = settingsWindow.FindName("SettingsScrollViewer") as ScrollViewer
                    ?? throw new InvalidOperationException("AI 设置滚动区域不存在。");
                var nonCachedPrice = settingsWindow.FindName("NonCachedInputPriceBox") as TextBox
                    ?? throw new InvalidOperationException("普通输入单价不存在。");
                var cachedPrice = settingsWindow.FindName("CachedInputPriceBox") as TextBox
                    ?? throw new InvalidOperationException("缓存输入单价不存在。");
                var outputPrice = settingsWindow.FindName("OutputPriceBox") as TextBox
                    ?? throw new InvalidOperationException("输出单价不存在。");
                nonCachedPrice.Text = "2";
                cachedPrice.Text = "0.2";
                outputPrice.Text = "3";
                pricingScroll.ScrollToVerticalOffset(pricingScroll.ScrollableHeight);
                PumpDispatcher(TimeSpan.FromMilliseconds(180));
                if (!nonCachedPrice.IsVisible || !cachedPrice.IsVisible || !outputPrice.IsVisible)
                    throw new InvalidOperationException("滚动后计费单价输入框不可见。");
                Capture(settingsWindow, Path.Combine(outputDirectory, "ai-pricing-150.png"));
                var pricingPreview = settingsWindow.FindName("OfficialPricingPreviewPanel") as Border
                    ?? throw new InvalidOperationException("官网价格预览区域不存在。");
                var pricingPreviewText = settingsWindow.FindName("OfficialPricingPreviewText") as TextBlock
                    ?? throw new InvalidOperationException("官网价格预览文字不存在。");
                var pricingWarningText = settingsWindow.FindName("OfficialPricingWarningText") as TextBlock
                    ?? throw new InvalidOperationException("官网峰时价格提示不存在。");
                pricingPreviewText.Text = "DeepSeek-V4-Flash-0731 · 普通输入 $0.14 · 缓存输入 $0.0028 · 输出 $0.28 / 百万 Token";
                pricingWarningText.Text = "官网提示未来可能启用峰时 2 倍价格；本次读取的是当前常规价。";
                pricingWarningText.Visibility = Visibility.Visible;
                pricingPreview.Visibility = Visibility.Visible;
                PumpDispatcher(TimeSpan.FromMilliseconds(120));
                pricingScroll.ScrollToVerticalOffset(pricingScroll.ScrollableHeight);
                PumpDispatcher(TimeSpan.FromMilliseconds(180));
                var acceptPricing = settingsWindow.FindName("AcceptOfficialPricingButton") as Button
                    ?? throw new InvalidOperationException("官网价格确认按钮不存在。");
                if (!acceptPricing.IsVisible)
                    throw new InvalidOperationException("官网价格预览后确认按钮不可见。");
                Capture(settingsWindow, Path.Combine(outputDirectory, "ai-official-pricing-preview-150.png"));
                settingsCaptured = true;
                settingsWindow.Close();
            };
            settingsCaptureTimer.Start();
            var systemMenuButton = window.FindName("SystemMenuButton") as Button
                ?? throw new InvalidOperationException("系统菜单入口不存在。");
            systemMenuButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(80));
            var settingsMenuItem = systemMenuButton.ContextMenu?.Items.OfType<MenuItem>()
                .FirstOrDefault(item => string.Equals(item.Name, "SettingsButton", StringComparison.Ordinal))
                ?? throw new InvalidOperationException("系统菜单中缺少 AI 设置入口。");
            settingsMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (!settingsCaptured) throw new InvalidOperationException("AI 设置窗口没有打开。");
            PumpDispatcher(TimeSpan.FromMilliseconds(260));

            var editorPreviewUpdates = 0;
            var editorWindow = new EditorExperienceWindow(
                new EditorPreferences(),
                new EditorPreferencesStore(dataDirectory),
                _ => editorPreviewUpdates++)
            {
                Owner = window,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            editorWindow.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            var fontSizeSlider = editorWindow.FindName("FontSizeSlider") as Slider
                ?? throw new InvalidOperationException("编辑体验字号滑块不存在。");
            fontSizeSlider.Value = 19;
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            if (editorPreviewUpdates == 0)
                throw new InvalidOperationException("编辑体验调整没有实时应用。");
            Capture(editorWindow, Path.Combine(outputDirectory, "editor-experience-150.png"));
            editorWindow.Close();

            using (var updateService = new AppUpdateService())
            {
                var updateResult = new AppUpdateCheckResult(
                    new AppUpdateManifest
                    {
                        Version = "1.5.0",
                        ReleaseDate = DateTimeOffset.Now,
                        ReleaseNotes = "新增应用内更新中心，支持自动检查、更新日志、下载进度与 SHA-256 校验。\n\n新增编辑体验设置、打字机模式和章内查找替换。",
                        InstallerUrl = "https://updates.example.test/Inkstone-Setup-1.5.0-win-x64.exe",
                        Sha256 = new string('A', 64),
                        InstallerSizeBytes = 52_000_000,
                        MinimumSupportedVersion = "1.4.0",
                        IsInstallerSigned = false,
                    },
                    IsUpdateAvailable: true,
                    IsMandatory: false);
                var updateWindow = new UpdateWindow(
                    "1.4.0",
                    dataDirectory,
                    new AppUpdateSettings { FeedUrl = "https://updates.example.test/update.json" },
                    new AppUpdateSettingsStore(dataDirectory),
                    updateService,
                    updateResult)
                {
                    Owner = window,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                };
                updateWindow.Show();
                PumpDispatcher(TimeSpan.FromMilliseconds(260));
                var releasePanel = updateWindow.FindName("ReleasePanel") as Border
                    ?? throw new InvalidOperationException("更新日志区域不存在。");
                if (!releasePanel.IsVisible) throw new InvalidOperationException("可用更新没有显示更新日志。");
                Capture(updateWindow, Path.Combine(outputDirectory, "app-update-150.png"));
                updateWindow.Close();
            }

            var openEditorFind = typeof(MainWindow).GetMethod("OpenEditorFind", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("章内查找入口不存在。");
            openEditorFind.Invoke(window, null);
            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            var editorFindQuery = window.FindName("EditorFindQueryBox") as TextBox
                ?? throw new InvalidOperationException("章内查找输入框不存在。");
            editorFindQuery.Text = "既使";
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            var editorFindBar = window.FindName("EditorFindBar") as Border
                ?? throw new InvalidOperationException("章内查找栏不存在。");
            if (!editorFindBar.IsVisible || editorFindBar.ActualHeight < 80)
                throw new InvalidOperationException("章内查找栏没有在编辑区展开。");
            Capture(window, Path.Combine(outputDirectory, "chapter-find-150.png"));
            var closeEditorFind = typeof(MainWindow).GetMethod("CloseEditorFind", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("章内查找关闭逻辑不存在。");
            closeEditorFind.Invoke(window, null);
            PumpDispatcher(TimeSpan.FromMilliseconds(200));

            var reviewSettings = new ReviewSettingsWindow(library.ActiveProject.ProofreadingSettings)
            {
                Owner = window,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            reviewSettings.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            var dictionaryList = reviewSettings.FindName("DictionaryList") as ListBox
                ?? throw new InvalidOperationException("自定义词库列表不存在。");
            if (dictionaryList.Items.Count != 3)
                throw new InvalidOperationException("审校设置没有显示保存的自定义词库。");
            Capture(reviewSettings, Path.Combine(outputDirectory, "review-settings-150.png"));
            reviewSettings.Close();

            var exportWindow = new AdvancedExportWindow(library.ActiveProject)
            {
                Owner = window,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            exportWindow.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            Capture(exportWindow, Path.Combine(outputDirectory, "advanced-export-150.png"));
            exportWindow.Close();

            SelectRadio(window, "PlanningNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(320));
            var planningList = window.FindName("PlanningList") as ListBox
                ?? throw new InvalidOperationException("创作规划列表不存在。");
            if (planningList.Items.Count != 3)
                throw new InvalidOperationException("创作规划没有显示时间线事件。");
            Capture(window, Path.Combine(outputDirectory, "creative-planning-150.png"));
            SelectRadio(window, "WriteNav");
            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            var closeWorkspaceTools = typeof(MainWindow).GetMethod("CloseWorkspaceTools", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("创作工具抽屉缺少关闭逻辑。");
            closeWorkspaceTools.Invoke(window, [false]);
            PumpDispatcher(TimeSpan.FromMilliseconds(120));

            var chapterList = window.FindName("ChapterList") as ListBox
                ?? throw new InvalidOperationException("章节侧栏不存在。");
            var activeChapterItem = chapterList.Items.OfType<ChapterListItem>()
                .SingleOrDefault(item => item.Id == reviewChapter.Id)
                ?? throw new InvalidOperationException("章节侧栏没有当前章节。");
            if (activeChapterItem.Scenes.Count != 3)
                throw new InvalidOperationException("章节侧栏的数据源没有保留当前章节的三个场景。");
            var sceneMoreButton = FindVisualChildren<Button>(chapterList)
                .FirstOrDefault(button => string.Equals(button.ToolTip?.ToString(), "更多场景操作", StringComparison.Ordinal) && button.IsVisible)
                ?? throw new InvalidOperationException("场景卡片缺少拆分与合并入口。");
            sceneMoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(80));
            if (sceneMoreButton.ContextMenu is not { IsOpen: true } sceneMenu || sceneMenu.Items.OfType<MenuItem>().Count() < 2)
                throw new InvalidOperationException("场景拆分与合并菜单没有打开。");
            if (sceneMenu.Items.OfType<MenuItem>().Any(item => !string.Equals(item.Tag?.ToString(), "capture-scene-letter", StringComparison.Ordinal)))
                throw new InvalidOperationException("场景拆分与合并菜单没有绑定当前场景。");
            sceneMenu.IsOpen = false;
            Capture(window, Path.Combine(outputDirectory, "scene-cards-150.png"));

            var sceneEditor = new SceneEditorWindow(windowLibrary.ActiveProject, reviewChapter, reviewChapter.Scenes[0])
            {
                Owner = window,
                Width = 700,
                Height = 620,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            sceneEditor.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            AssertText(sceneEditor, "SceneTitleBox", "雾中来信", "场景编辑器没有读取场景标题。");
            AssertText(sceneEditor, "ScenePovBox", "林砚", "场景编辑器没有读取视角人物。");
            AssertVisible(sceneEditor, "SaveSceneButton", "最小高度下场景保存入口不可见。");
            Capture(sceneEditor, Path.Combine(outputDirectory, "scene-editor-minimum-150.png"));
            sceneEditor.Close();

            window.Width = 800;
            window.Height = 620;
            PumpDispatcher(TimeSpan.FromMilliseconds(620));
            AssertVisible(window, "SidebarCollapsedRail", "窄窗口没有自动收起章节侧栏。");
            var sidebarExpandButton = window.FindName("SidebarExpandButton") as Button
                ?? throw new InvalidOperationException("章节侧栏缺少展开按钮。");
            for (var attempt = 0; attempt < 10 && !sidebarExpandButton.IsEnabled; attempt++)
                PumpDispatcher(TimeSpan.FromMilliseconds(100));
            if (!sidebarExpandButton.IsEnabled)
                throw new InvalidOperationException("章节侧栏的自动收起动画没有正常结束。");
            Click(window, "SidebarExpandButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(320));
            AssertVisible(window, "ChapterSidebar", "窄窗口无法临时展开章节侧栏。");
            var narrowSceneButtons = FindVisualChildren<Button>(chapterList)
                .Where(button => string.Equals(button.ToolTip?.ToString(), "更多场景操作", StringComparison.Ordinal) && button.IsVisible)
                .ToList();
            if (narrowSceneButtons.Count == 0 || narrowSceneButtons.Any(button => button.ActualWidth < 20))
                throw new InvalidOperationException("窄窗口展开后场景操作按钮不可用。");
            Capture(window, Path.Combine(outputDirectory, "scene-cards-minimum-150.png"));
            Click(window, "SidebarCollapseButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(280));
            window.Width = 1280;
            window.Height = 720;
            PumpDispatcher(TimeSpan.FromMilliseconds(360));

            Click(window, "InspirationButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(620));
            AssertVisible(window, "InspirationDrawer", "AI 灵感入口没有打开悬浮抽屉。");
            var inspirationList = window.FindName("InspirationList") as ListBox
                ?? throw new InvalidOperationException("灵感方案列表不存在。");
            if (inspirationList.Items.Count != 3)
                throw new InvalidOperationException("灵感抽屉没有显示当前批次的三个方案。");
            Capture(window, Path.Combine(outputDirectory, "inspiration-drawer-150.png"));
            window.Width = 800;
            window.Height = 620;
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            if (!taskButton.IsVisible)
                throw new InvalidOperationException("窄窗口隐藏了 AI 任务中心入口。");
            if ((window.FindName("AiTaskActivityButton") as Button)?.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("窄窗口没有收起 AI 任务进度摘要。");
            var collapsedToday = window.FindName("CollapsedTodayWritingText") as TextBlock
                ?? throw new InvalidOperationException("侧栏收起后的今日字数不存在。");
            if (collapsedToday.Text != "1,280" || !collapsedToday.IsVisible)
                throw new InvalidOperationException("侧栏收起后没有保留今日写作字数。");
            Capture(window, Path.Combine(outputDirectory, "inspiration-drawer-narrow-150.png"));
            window.Width = 1280;
            window.Height = 720;
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            var noteButton = FindVisualChildren<Button>(inspirationList)
                .FirstOrDefault(button => string.Equals(button.ToolTip?.ToString(), "追加到关联章节的章节意图", StringComparison.Ordinal))
                ?? throw new InvalidOperationException("灵感卡片缺少加入章节意图按钮。");
            var appliedIdeaTitle = (noteButton.DataContext as InspirationListItem)?.Title
                ?? throw new InvalidOperationException("灵感卡片没有绑定方案数据。");
            noteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            var chapterNote = window.FindName("ChapterNoteBox") as TextBox
                ?? throw new InvalidOperationException("章节意图编辑器不存在。");
            if (!chapterNote.Text.Contains(appliedIdeaTitle, StringComparison.Ordinal))
                throw new InvalidOperationException("灵感没有写入关联章节意图。");
            var closeInspiration = window.FindName("InspirationDrawer") as Border
                ?? throw new InvalidOperationException("灵感抽屉不存在。");
            var closeButton = FindVisualChildren<Button>(closeInspiration)
                .FirstOrDefault(button => string.Equals(button.ToolTip?.ToString(), "收起 AI 灵感", StringComparison.Ordinal))
                ?? throw new InvalidOperationException("灵感抽屉缺少关闭按钮。");
            closeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(240));
            var chapterBody = window.FindName("ChapterBodyBox") as TextBox
                ?? throw new InvalidOperationException("正文编辑器不存在。");
            var replaceTyposButton = window.FindName("InspectorReplaceTyposButton") as Button
                ?? throw new InvalidOperationException("替换已选按钮不存在。");
            var issueList = window.FindName("InspectorIssueList") as ListBox
                ?? throw new InvalidOperationException("审校建议列表不存在。");
            if (replaceTyposButton.IsEnabled)
                throw new InvalidOperationException("尚未选择错字时，替换已选按钮不应启用。");
            var singleReplaceButtons = FindVisualChildren<Button>(issueList)
                .Where(button => string.Equals(button.ToolTip?.ToString(), "只替换这一处错字", StringComparison.Ordinal))
                .ToList();
            if (singleReplaceButtons.Count < 2)
                throw new InvalidOperationException("可替换错字没有显示单条替换按钮。");
            var originalContent = chapterBody.Text;
            singleReplaceButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            var remainingWrongWords = new[] { "既使", "在次" }.Count(chapterBody.Text.Contains);
            if (remainingWrongWords != 1)
                throw new InvalidOperationException("单条替换没有只修改一处错字。");
            if (!chapterBody.CanUndo)
                throw new InvalidOperationException("单条替换没有进入正文撤销历史。");

            chapterBody.Undo();
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            if (chapterBody.Text != originalContent || issueList.Items.Count < 2)
                throw new InvalidOperationException("撤销单条替换后正文或审校结果没有恢复。");

            var typoCheckBoxes = FindVisualChildren<CheckBox>(issueList)
                .Where(checkBox => checkBox.DataContext is ReviewIssueItem { CanReplace: true })
                .ToList();
            if (typoCheckBoxes.Count < 2)
                throw new InvalidOperationException("可替换错字没有显示多选框。");
            foreach (var checkBox in typoCheckBoxes)
            {
                checkBox.IsChecked = true;
                checkBox.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            if (!replaceTyposButton.IsEnabled)
                throw new InvalidOperationException("选择错字后，替换已选按钮没有启用。");
            Capture(window, Path.Combine(outputDirectory, "review-selection-before-150.png"));
            Click(window, "InspectorReplaceTyposButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            if (chapterBody.Text.Contains("既使", StringComparison.Ordinal)
                || chapterBody.Text.Contains("在次", StringComparison.Ordinal))
                throw new InvalidOperationException("替换已选没有修改全部选中的错字。");
            if (replaceTyposButton.IsEnabled)
                throw new InvalidOperationException("选中错字替换后按钮仍处于可用状态。");

            chapterBody.Undo();
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            if (chapterBody.Text != originalContent || issueList.Items.Count < 2)
                throw new InvalidOperationException("撤销替换已选后正文或审校结果没有恢复。");

            chapterBody.Redo();
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            if (chapterBody.Text.Contains("既使", StringComparison.Ordinal)
                || chapterBody.Text.Contains("在次", StringComparison.Ordinal)
                || issueList.Items.Count != 0)
                throw new InvalidOperationException("重做替换已选后正文或审校结果不正确。");

            Click(window, "WorkspaceToolsButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(320));
            AssertChecked(window, "SearchToolTab", "全书检索入口没有打开全书检索标签。");
            SelectRadio(window, "AiTasksToolTab");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            var taskList = window.FindName("AiTaskList") as ListBox
                ?? throw new InvalidOperationException("AI 任务列表不存在。");
            if (taskList.Items.Count != 4)
                throw new InvalidOperationException("AI 任务中心没有显示保存的任务历史。");
            Capture(window, Path.Combine(outputDirectory, "ai-task-center-150.png"));
            var locateTaskButton = FindVisualChildren<Button>(taskList)
                .FirstOrDefault(button => string.Equals(button.ToolTip?.ToString(), "打开任务位置", StringComparison.Ordinal))
                ?? throw new InvalidOperationException("AI 任务卡片缺少定位入口。");
            locateTaskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            AssertVisible(window, "ReviewPanel", "AI 审校任务没有定位到对应结果页面。");
            AssertChecked(window, "ReviewNav", "AI 审校任务定位后没有同步主导航状态。");
            Click(window, "AiTasksButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            AssertChecked(window, "AiTasksToolTab", "任务定位后无法重新打开 AI 任务中心。");
            SelectRadio(window, "KnowledgeToolTab");
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            AssertChecked(window, "KnowledgeToolTab", "创作工具没有切换到资料库标签。");
            Click(window, "WorkspaceToolsButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            AssertChecked(window, "SearchToolTab", "从资料库点击检索入口没有返回全书检索。");
            SelectRadio(window, "KnowledgeToolTab");
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            Capture(window, Path.Combine(outputDirectory, "knowledge-list-150.png"));

            Click(window, "OpenConsistencyButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(320));
            Capture(window, Path.Combine(outputDirectory, "consistency-results-150.png"));
            Click(window, "ConsistencyBackButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(240));

            Click(window, "NewKnowledgeButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(320));
            Capture(window, Path.Combine(outputDirectory, "knowledge-editor-150.png"));
        }
        finally
        {
            window.Close();
            app.Shutdown();
            try
            {
                if (Directory.Exists(dataDirectory)) Directory.Delete(dataDirectory, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void ProbeLibrary(string dataDirectory)
    {
        var storage = new ProjectStorage(dataDirectory);
        var library = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Console.WriteLine($"SchemaVersion={library.SchemaVersion}");
        Console.WriteLine($"Projects={library.Projects.Count}");
        Console.WriteLine($"Volumes={library.Projects.Sum(project => project.Volumes.Count)}");
        Console.WriteLine($"Chapters={library.Projects.Sum(project => project.Chapters.Count)}");
        Console.WriteLine($"ReviewedChapters={library.Projects.Sum(project => project.ReviewByChapter.Count)}");
        Console.WriteLine($"RecycledChapters={library.Projects.Sum(project => project.DeletedChapters.Count)}");
        Console.WriteLine($"KnowledgeEntries={library.Projects.Sum(project => project.KnowledgeEntries.Count)}");
        Console.WriteLine($"Inspirations={library.Projects.Sum(project => project.Inspirations.Count)}");
        Console.WriteLine($"ConsistencyReports={library.Projects.Count(project => project.LastConsistencyReport is not null)}");
        Console.WriteLine($"WorkspaceManifest={File.Exists(storage.WorkspaceManifestPath)}");
        Console.WriteLine($"LegacyRollbackSource={File.Exists(storage.LibraryFilePath)}");
    }

    private static void CaptureNewFeatures(string outputDirectory)
    {
        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var pdfDirectory = Path.Combine(outputDirectory, "pdf");
        var uiDirectory = Path.Combine(outputDirectory, "ui");
        Directory.CreateDirectory(pdfDirectory);
        Directory.CreateDirectory(uiDirectory);

        var project = ProjectDocument.CreateSample();
        project.Profile.Author = "林砚";
        project.Profile.TargetWordCount = 120000;
        project.Profile.Deadline = DateOnly.FromDateTime(DateTime.Today.AddDays(90));
        project.Profile.CoverImageData = CreateTestCoverData();
        project.Profile.CoverImageMimeType = "image/png";
        project.Chapters[0].TitleImageData = CreateTestChapterImageData();
        project.Chapters[0].TitleImageMimeType = "image/png";
        project.Chapters[0].Content = string.Join("\r\n\r\n", Enumerable.Repeat(project.Chapters[0].Content, 5));

        var secondVolume = new Volume { Title = "第二卷 雾墙彼端" };
        project.Volumes.Add(secondVolume);
        project.Chapters.Add(new Chapter
        {
            VolumeId = secondVolume.Id,
            Title = "寄往昨日的信",
            Note = "回收邮戳日期与六点十七分的伏笔。",
            Content = string.Join("\r\n\r\n", Enumerable.Repeat(
                "潮水退去以后，旧码头露出一条从未记录在海图上的石阶。林砚沿着石阶向下，听见邮袋里的信一封接一封地响。", 18)),
        });

        var options = new AdvancedExportOptions
        {
            Format = AdvancedExportFormat.Pdf,
            Scope = AdvancedExportScope.EntireBook,
            IncludePremise = true,
            IncludeChapterNotes = true,
            IncludeOutline = true,
            IncludeTitlePage = true,
            IncludeCopyrightPage = true,
            IncludeChapterTitleImages = true,
            CopyrightText = $"版权所有 © {DateTime.Now.Year} 林砚。保留所有权利。",
        };

        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var statistics = new WritingStatistics { DailyGoal = 2200 };
        for (var index = 0; index < 84; index++)
        {
            var date = today.AddDays(-index);
            if (index % 5 == 0) continue;
            statistics.Days.Add(new WritingDayRecord
            {
                Date = date,
                WordsWritten = 180 + (index * 173) % 2600,
                UpdatedAt = now.AddDays(-index),
            });
        }
        statistics.Sprints.Add(new WritingSprintRecord
        {
            ProjectId = project.Id,
            ChapterId = project.ActiveChapterId,
            TargetMinutes = 25,
            TargetWords = 600,
            WordsWritten = 328,
            StartedAt = now.AddMinutes(-9),
            Status = WritingSprintStatus.Running,
        });
        statistics.Sprints.Add(new WritingSprintRecord
        {
            ProjectId = project.Id,
            ChapterId = project.ActiveChapterId,
            TargetMinutes = 25,
            TargetWords = 500,
            WordsWritten = 612,
            StartedAt = now.AddDays(-1).AddMinutes(-25),
            EndedAt = now.AddDays(-1),
            Status = WritingSprintStatus.Completed,
        });

        var profiles = new AiTaskProfiles
        {
            Review = new AiTaskProfile { Model = "deepseek-v4-flash", CustomInstructions = "保留人物口语，只标出确定错误。" },
            Consistency = new AiTaskProfile { Model = "deepseek-reasoner", CustomInstructions = "优先检查时间线、人物称谓和世界规则。" },
            Outline = new AiTaskProfile { Model = "deepseek-reasoner", CustomInstructions = "采用四幕结构，结尾必须留下人物选择。" },
            Inspiration = new AiTaskProfile { Model = "deepseek-v4-flash", CustomInstructions = "提供三个差异明显的方案，避免直接替作者决定。" },
        };

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        using var cloudCoordinator = new CloudBackupCoordinator(
            Path.Combine(Path.GetTempPath(), "inkstone-backup-ui-capture", Guid.NewGuid().ToString("N")));
        try
        {
            CaptureWindow(
                new BackupSettingsWindow(
                    new BackupSettings { DirectoryPath = @"C:\Users\writer\OneDrive\砚台备份", RetentionCount = 60 },
                    @"C:\Users\writer\Documents\砚台\Backups",
                    cloudCoordinator),
                Path.Combine(uiDirectory, "backup-settings.png"));

            var dashboard = new WritingDashboardWindow(statistics, project, today, now);
            CaptureWindow(dashboard, Path.Combine(uiDirectory, "writing-goals.png"), close: false);
            var tabs = FindVisualChildren<TabControl>(dashboard).First();
            tabs.SelectedIndex = 1;
            PumpDispatcher(TimeSpan.FromMilliseconds(160));
            Capture(dashboard, Path.Combine(uiDirectory, "writing-sprint.png"));
            tabs.SelectedIndex = 2;
            PumpDispatcher(TimeSpan.FromMilliseconds(160));
            Capture(dashboard, Path.Combine(uiDirectory, "writing-heatmap.png"));
            dashboard.Close();

            CaptureWindow(new AiTaskProfilesWindow(profiles), Path.Combine(uiDirectory, "ai-task-profiles.png"));

            var exportWindow = new AdvancedExportWindow(project);
            var formatCombo = exportWindow.FindName("FormatCombo") as ComboBox
                ?? throw new InvalidOperationException("高级导出窗口缺少格式选择器。");
            formatCombo.SelectedIndex = 4;
            CaptureWindow(exportWindow, Path.Combine(uiDirectory, "advanced-export-pdf.png"));

            CaptureWindow(new PublicationPreviewWindow(project, options), Path.Combine(uiDirectory, "publication-preview.png"));
            PublicationPdfService.ExportAsync(project, Path.Combine(pdfDirectory, "inkstone-publication-smoke.pdf"), options)
                .GetAwaiter()
                .GetResult();
        }
        finally
        {
            app.Shutdown();
        }
    }

    private static void CaptureWindow(Window window, string path, bool close = true)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        try
        {
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            Capture(window, path);
        }
        finally
        {
            if (close) window.Close();
        }
    }

    private static void CaptureNewProject(string outputDirectory)
    {
        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();

        try
        {
            var window = new NewProjectWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            if (window.FindName("DialogFrame") is not Border dialogFrame || dialogFrame.BorderThickness.Top != 0)
                throw new InvalidOperationException("新建作品窗口的内容区顶部仍绘制重复边框。");
            if (window.Width < window.MinWidth || window.Height < window.MinHeight)
                throw new InvalidOperationException("新建作品窗口没有保留最小可用尺寸。");
            if (((Button)window.FindName("CreateButton")).IsEnabled)
                throw new InvalidOperationException("作品名称为空时，新建按钮应禁用。");
            AssertText(window, "DialogHeadingText", "小说", "新建作品没有默认选择小说。");
            Capture(window, Path.Combine(outputDirectory, "new-project-novel.png"));

            ((RadioButton)window.FindName("ScreenplayTypeChoice")).IsChecked = true;
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            AssertText(window, "TitleLabel", "作品名称", "剧本模板没有切换作品名称标签。");
            AssertText(window, "PremiseLabel", "故事梗概 / Logline（可选）", "剧本模板没有切换梗概提示。");
            AssertText(window, "StructureBadgeText", "幕 · 场次", "剧本模板没有切换幕与场次结构。");
            Capture(window, Path.Combine(outputDirectory, "new-project-screenplay.png"));

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            var workTypeOptions = FindVisualChildren<RadioButton>(window)
                .Where(choice => choice.GroupName == "WorkType")
                .ToList();
            if (workTypeOptions.Count != 5 || workTypeOptions.Any(choice => !choice.IsVisible))
                throw new InvalidOperationException("新建作品窗口收缩后没有完整显示五种创作类型。");
            var typeCard = (Border)window.FindName("WorkTypeCard");
            var cardBounds = typeCard.TransformToAncestor(window)
                .TransformBounds(new Rect(0, 0, typeCard.ActualWidth, typeCard.ActualHeight));
            var cardContent = new Rect(
                cardBounds.X + typeCard.BorderThickness.Left + typeCard.Padding.Left,
                cardBounds.Y + typeCard.BorderThickness.Top + typeCard.Padding.Top,
                cardBounds.Width - typeCard.BorderThickness.Left - typeCard.BorderThickness.Right - typeCard.Padding.Left - typeCard.Padding.Right,
                cardBounds.Height - typeCard.BorderThickness.Top - typeCard.BorderThickness.Bottom - typeCard.Padding.Top - typeCard.Padding.Bottom);
            var clippedType = workTypeOptions.FirstOrDefault(choice => !cardContent.Contains(
                choice.TransformToAncestor(window).TransformBounds(new Rect(0, 0, choice.ActualWidth, choice.ActualHeight))));
            Capture(window, Path.Combine(outputDirectory, "new-project-compact.png"));
            if (clippedType is not null)
            {
                var clippedBounds = clippedType.TransformToAncestor(window)
                    .TransformBounds(new Rect(0, 0, clippedType.ActualWidth, clippedType.ActualHeight));
                throw new InvalidOperationException(
                    $"新建作品窗口收缩后，创作类型卡片被窗口裁切。window={window.ActualWidth:0}x{window.ActualHeight:0}; "
                    + $"card={cardContent}; option={clippedBounds}; selected={clippedType.Content}; "
                    + $"options={string.Join(", ", workTypeOptions.Select(choice => $"{choice.Content}:{choice.ActualHeight:0}"))}");
            }
            if (!((Button)window.FindName("CreateButton")).IsVisible)
                throw new InvalidOperationException("新建作品窗口收缩后创建按钮不可见。");
            window.Close();

            var preferredTypeWindow = new NewProjectWindow(WorkType.Screenplay)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            preferredTypeWindow.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(100));
            AssertText(preferredTypeWindow, "DialogHeadingText", "影视 / 短剧剧本", "新作品类型没有优先使用当前作品的创作类型。");
            preferredTypeWindow.Close();

            var createWindow = new NewProjectWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            Exception? creationError = null;
            var createTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            createTimer.Tick += (_, _) =>
            {
                createTimer.Stop();
                try
                {
                    ((RadioButton)createWindow.FindName("ScreenplayTypeChoice")).IsChecked = true;
                    ((TextBox)createWindow.FindName("TitleBox")).Text = "雾港来信 · 第 1 集";
                    ((TextBox)createWindow.FindName("PremiseBox")).Text = "林砚收到一封来自明天的来信，必须在天亮前查清寄信人。";
                    Click(createWindow, "CreateButton");
                }
                catch (Exception error)
                {
                    creationError = error;
                    createWindow.Close();
                }
            };
            createTimer.Start();
            var result = createWindow.ShowDialog();
            if (creationError is not null) throw new InvalidOperationException("创建剧本作品失败。", creationError);
            if (result != true || createWindow.Result is not { } project)
                throw new InvalidOperationException("确认创建后没有返回作品。");
            if (project.WorkType != WorkType.Screenplay
                || project.Title != "雾港来信 · 第 1 集"
                || project.Premise != "林砚收到一封来自明天的来信，必须在天亮前查清寄信人。")
                throw new InvalidOperationException("新建作品没有保留所选类型或梗概。");

            Console.WriteLine("New-project window visuals and screenplay creation passed.");
            Console.WriteLine($"Screenshots: {outputDirectory}");
        }
        finally
        {
            app.Shutdown();
        }
    }

    private static void CaptureNewProjectInline(string outputDirectory)
    {
        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();

        try
        {
            var form = new NewProjectForm();
            ProjectDocument? created = null;
            form.ProjectCreated += (_, project) => created = project;
            var window = new Window
            {
                Width = 1180,
                Height = 760,
                MinWidth = 800,
                MinHeight = 620,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                Background = (Brush)app.FindResource("CanvasBrush"),
                Content = form,
            };
            form.Prepare(WorkType.Novel);
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(260));
            if (((Button)form.FindName("CreateButton")!).IsEnabled)
                throw new InvalidOperationException("内嵌新建页在作品名称为空时不应启用创建按钮。");
            AssertText(form, "HeadingText", "小说", "内嵌新建页没有默认选择小说。");
            Capture(window, Path.Combine(outputDirectory, "new-project-inline-novel.png"));

            SelectRadio(form, "ScreenplayTypeChoice");
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            AssertText(form, "PremiseLabel", "故事梗概 / Logline（可选）", "内嵌新建页没有切换剧本梗概标签。");
            AssertText(form, "StructureBadgeText", "幕 · 场次", "内嵌新建页没有切换剧本结构。");
            ((TextBox)form.FindName("TitleBox")!).Text = "雾港来信 · 第 1 集";
            ((TextBox)form.FindName("PremiseBox")!).Text = "林砚收到一封来自明天的来信。";
            Click(form, "CreateButton");
            if (created is not { WorkType: WorkType.Screenplay, Title: "雾港来信 · 第 1 集" })
                throw new InvalidOperationException("内嵌新建页没有返回剧本作品。");
            window.Close();
            Console.WriteLine("Inline new-project workspace visuals and creation passed.");
            Console.WriteLine($"Screenshots: {outputDirectory}");
        }
        finally
        {
            app.Shutdown();
        }
    }

    private static void CaptureLogin(string outputPath)
    {
        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var dataDirectory = Path.Combine(Path.GetTempPath(), "inkstone-login-capture", Guid.NewGuid().ToString("N"));
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var auth = new LocalAuthService(dataDirectory);
        var window = new LoginWindow(auth)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        var workspaceRequested = false;
        window.LocalWorkspaceRequested += (_, _) => workspaceRequested = true;

        try
        {
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(500));
            AssertVisible(window, "CloudStatusBorder", "云账号占位状态没有显示。");
            Capture(window, outputPath);
            var displayNameBox = window.FindName("DisplayNameBox") as TextBox
                ?? throw new InvalidOperationException("本地称呼输入框不存在。");
            displayNameBox.Text = "测试作者";
            Click(window, "LocalWorkspaceButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            if (!workspaceRequested)
                throw new InvalidOperationException("本地工作区入口没有触发启动事件。");
            var session = auth.GetCurrentSessionAsync().GetAwaiter().GetResult();
            if (session?.DisplayName != "测试作者")
                throw new InvalidOperationException("本地身份没有通过登录页保存。");
        }
        finally
        {
            window.Close();
            app.Shutdown();
            try
            {
                if (Directory.Exists(dataDirectory)) Directory.Delete(dataDirectory, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void CaptureProfile(string outputPath)
    {
        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var dataDirectory = Path.Combine(Path.GetTempPath(), "inkstone-profile-capture", Guid.NewGuid().ToString("N"));
        var auth = new LocalAuthService(dataDirectory);
        var session = auth.StartLocalSessionAsync("林砚").GetAwaiter().GetResult();
        var originalUserId = session.UserId;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var window = new ProfileWindow(auth, session)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };

        try
        {
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(250));
            Capture(window, outputPath);
            var displayNameBox = window.FindName("DisplayNameBox") as TextBox
                ?? throw new InvalidOperationException("用户界面的称呼输入框不存在。");
            displayNameBox.Text = "阿砚";
            Click(window, "SaveButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            AssertVisible(window, "StatusBorder", "保存用户资料后没有显示状态。");
            if (window.CurrentSession.DisplayName != "阿砚" || window.CurrentSession.UserId != originalUserId)
                throw new InvalidOperationException("用户界面修改昵称时替换了本地身份。");
        }
        finally
        {
            window.Close();
            app.Shutdown();
            try
            {
                if (Directory.Exists(dataDirectory)) Directory.Delete(dataDirectory, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void CaptureVolumeName(string outputPath)
    {
        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var window = new VolumeNameWindow("重命名分卷", "保存名称", "第一卷")
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };

        try
        {
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(250));
            var nameBox = window.FindName("NameBox") as TextBox
                ?? throw new InvalidOperationException("分卷名称输入框不存在。");
            if (nameBox.ActualHeight < 39)
                throw new InvalidOperationException("分卷名称输入框高度不足。");

            var center = nameBox.TransformToAncestor(window).Transform(
                new Point(nameBox.ActualWidth / 2, nameBox.ActualHeight / 2));
            var hit = window.InputHitTest(center) as DependencyObject;
            if (hit is null || !IsDescendantOf(hit, nameBox))
                throw new InvalidOperationException("分卷名称输入框被其他布局区域遮挡。");

            nameBox.Focus();
            nameBox.Text = "第二卷";
            nameBox.SelectAll();
            PumpDispatcher(TimeSpan.FromMilliseconds(120));
            if (!nameBox.IsKeyboardFocusWithin || nameBox.Text != "第二卷")
                throw new InvalidOperationException("分卷名称输入框无法获得焦点或输入文字。");
            Capture(window, outputPath);
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }
    }

    private static void CaptureSeriesLibrary(string outputDirectory)
    {
        outputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();

        var first = ProjectDocument.CreateBlank("雾港来信");
        first.KnowledgeEntries.Add(new KnowledgeEntry
        {
            Name = "旧港灯塔",
            Type = KnowledgeEntryType.Location,
            Summary = "第一部小说尚未提升的私有地点资料。",
        });
        var second = ProjectDocument.CreateBlank("雾港无眠");
        var library = new LibraryDocument { ActiveProjectId = first.Id, Projects = [first, second] };
        var series = SeriesLibraryService.CreateSeries(library, "雾港纪事", "围绕雾墙、旧邮局与林氏家族展开的长篇系列。");
        SeriesLibraryService.AddProject(library, series.Id, first.Id);
        SeriesLibraryService.AddProject(library, series.Id, second.Id);
        var grandmother = new KnowledgeEntry
        {
            Type = KnowledgeEntryType.Character,
            Name = "林雪舟",
            Summary = "曾经负责白礁邮路的守夜人，掌握雾墙最早的通行规则。",
            Tags = ["林家", "守夜人"],
            CustomFields = [new KnowledgeCustomField { Name = "年龄", Value = "68" }],
        };
        var mother = new KnowledgeEntry
        {
            Type = KnowledgeEntryType.Character,
            Name = "林岚",
            Summary = "七年前在渡船事故中失踪，却持续从未来寄信。",
            Aliases = ["岚姐"],
            Tags = ["林家", "失踪者"],
            CustomFields = [new KnowledgeCustomField { Name = "职业", Value = "邮务员" }],
        };
        var protagonist = new KnowledgeEntry
        {
            Type = KnowledgeEntryType.Character,
            Name = "林砚",
            Summary = "修复旧物的年轻人，被迫继承旧港邮局的守夜职责。",
            Aliases = ["阿砚"],
            Tags = ["林家", "主角"],
            CustomFields = [new KnowledgeCustomField { Name = "年龄", Value = "24" }],
        };
        var partner = new KnowledgeEntry
        {
            Type = KnowledgeEntryType.Character,
            Name = "周逊",
            Summary = "夜巡队最年轻的领航员，对旧邮路有自己的调查。",
            Tags = ["夜巡队", "盟友"],
        };
        series.KnowledgeEntries.AddRange([
            grandmother,
            mother,
            protagonist,
            partner,
            new KnowledgeEntry { Type = KnowledgeEntryType.Location, Name = "白礁旧港邮局", Summary = "只在雾墙开启时重新亮灯。", Tags = ["旧港", "核心场景"] },
            new KnowledgeEntry { Type = KnowledgeEntryType.Faction, Name = "雾港夜巡队", Summary = "维护雾墙边界秩序的民间组织。", Tags = ["组织"] },
            new KnowledgeEntry { Type = KnowledgeEntryType.WorldRule, Name = "明日邮戳", Summary = "寄入旧邮筒的信会在寄出前一天抵达，但每人只能收到三封。", Tags = ["时间规则"] },
        ]);
        SeriesLibraryService.AddRelationship(library, series.Id, grandmother.Id, mother.Id, KnowledgeRelationshipType.Parent);
        SeriesLibraryService.AddRelationship(library, series.Id, mother.Id, protagonist.Id, KnowledgeRelationshipType.Parent);
        SeriesLibraryService.AddRelationship(library, series.Id, protagonist.Id, partner.Id, KnowledgeRelationshipType.Ally, "调查搭档");

        var window = new SeriesLibraryWindow(library, first)
        {
            Width = 1180,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        try
        {
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            var seriesList = window.FindName("SeriesList") as ListBox
                ?? throw new InvalidOperationException("系列列表不存在。");
            var knowledgeList = window.FindName("KnowledgeList") as ListBox
                ?? throw new InvalidOperationException("共享资料列表不存在。");
            if (seriesList.Items.Count != 1 || knowledgeList.Items.Count != 7)
                throw new InvalidOperationException("系列资料没有完整显示。");
            knowledgeList.SelectedIndex = 2;
            PumpDispatcher(TimeSpan.FromMilliseconds(160));
            Capture(window, Path.Combine(outputDirectory, "series-library-detail-150.png"));

            var graphTab = FindVisualChildren<RadioButton>(window)
                .First(button => string.Equals(button.Tag?.ToString(), "Graph", StringComparison.Ordinal));
            graphTab.IsChecked = true;
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            var graph = window.FindName("RelationshipCanvas") as Canvas
                ?? throw new InvalidOperationException("关系图画布不存在。");
            if (graph.Children.Count < 10) throw new InvalidOperationException("关系图没有绘制资料节点和连接线。");
            Capture(window, Path.Combine(outputDirectory, "series-library-graph-150.png"));

            var familyTab = FindVisualChildren<RadioButton>(window)
                .First(button => string.Equals(button.Tag?.ToString(), "Family", StringComparison.Ordinal));
            familyTab.IsChecked = true;
            PumpDispatcher(TimeSpan.FromMilliseconds(180));
            var family = window.FindName("FamilyCanvas") as Canvas
                ?? throw new InvalidOperationException("家谱画布不存在。");
            if (family.Children.Count < 6) throw new InvalidOperationException("家谱没有绘制人物层级。");
            Capture(window, Path.Combine(outputDirectory, "series-library-family-150.png"));

            window.Width = 800;
            window.Height = 620;
            window.UpdateLayout();
            PumpDispatcher(TimeSpan.FromMilliseconds(160));
            Capture(window, Path.Combine(outputDirectory, "series-library-family-compact-150.png"));
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }
    }

    private static string CreateTestCoverData()
    {
        const int width = 240;
        const int height = 360;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(41, 62, 82)), null, new Rect(0, 0, width, height));
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(104, 190, 183)), null, new Rect(24, 42, 74, 6));
            drawing.DrawEllipse(new SolidColorBrush(Color.FromArgb(82, 255, 255, 255)), null, new Point(178, 94), 48, 48);
            drawing.DrawRectangle(new SolidColorBrush(Color.FromArgb(44, 255, 255, 255)), null, new Rect(24, 286, 192, 1));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return Convert.ToBase64String(stream.ToArray());
    }

    private static string CreateTestChapterImageData()
    {
        const int width = 720;
        const int height = 260;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(230, 239, 235)), null, new Rect(0, 0, width, height));
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(35, 94, 81)), null, new Rect(0, 205, width, 55));
            drawing.DrawEllipse(new SolidColorBrush(Color.FromRgb(250, 213, 126)), null, new Point(570, 72), 39, 39);
            drawing.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(93, 137, 127)), 4), new Point(70, 175), new Point(650, 175));
            drawing.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(157, 188, 180)), 2), new Point(120, 145), new Point(590, 145));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return Convert.ToBase64String(stream.ToArray());
    }

    private static void SetProfileCover(NovelProfileWindow window, string data, string mimeType)
    {
        var dataField = typeof(NovelProfileWindow).GetField("_coverData", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("作品资料窗口缺少封面数据字段。");
        var mimeField = typeof(NovelProfileWindow).GetField("_coverMimeType", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("作品资料窗口缺少封面类型字段。");
        var refresh = typeof(NovelProfileWindow).GetMethod("RefreshCoverPreview", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("作品资料窗口缺少封面预览刷新入口。");
        dataField.SetValue(window, data);
        mimeField.SetValue(window, mimeType);
        refresh.Invoke(window, [null]);
        PumpDispatcher(TimeSpan.FromMilliseconds(120));
    }

    private static void AssertText(FrameworkElement root, string name, string expected, string message)
    {
        var actual = root.FindName(name) switch
        {
            TextBlock text => text.Text,
            TextBox text => text.Text,
            _ => throw new InvalidOperationException($"Text element '{name}' was not found."),
        };
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"{message} 实际值：{actual}");
    }

    private static void AssertCollapsed(FrameworkElement root, string name, string message)
    {
        if (root.FindName(name) is not FrameworkElement { Visibility: Visibility.Collapsed })
            throw new InvalidOperationException(message);
    }

    private static void AssertNoOverlap(FrameworkElement root, string firstName, string secondName, string message)
    {
        var first = root.FindName(firstName) as FrameworkElement
            ?? throw new InvalidOperationException($"Element '{firstName}' was not found.");
        var second = root.FindName(secondName) as FrameworkElement
            ?? throw new InvalidOperationException($"Element '{secondName}' was not found.");
        var firstBounds = first.TransformToAncestor(root).TransformBounds(new Rect(0, 0, first.ActualWidth, first.ActualHeight));
        var secondBounds = second.TransformToAncestor(root).TransformBounds(new Rect(0, 0, second.ActualWidth, second.ActualHeight));
        firstBounds.Intersect(secondBounds);
        if (!firstBounds.IsEmpty && firstBounds.Width > 0.5 && firstBounds.Height > 0.5)
            throw new InvalidOperationException(message);
    }

    private static void Click(FrameworkElement root, string name)
    {
        var button = root.FindName(name) as Button
            ?? throw new InvalidOperationException($"Button '{name}' was not found.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void SelectRadio(FrameworkElement root, string name)
    {
        var radio = root.FindName(name) as RadioButton
            ?? throw new InvalidOperationException($"Radio button '{name}' was not found.");
        radio.IsChecked = true;
    }

    private static void AssertChecked(FrameworkElement root, string name, string message)
    {
        if (root.FindName(name) is not RadioButton { IsChecked: true })
            throw new InvalidOperationException(message);
    }

    private static void AssertVisible(FrameworkElement root, string name, string message)
    {
        if (root.FindName(name) is not FrameworkElement { Visibility: Visibility.Visible, IsVisible: true })
            throw new InvalidOperationException(message);
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private static void Capture(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        const double scale = 1.5;
        var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * scale));
        var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * scale));
        var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }

    private static void PumpDispatcher(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = duration,
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
