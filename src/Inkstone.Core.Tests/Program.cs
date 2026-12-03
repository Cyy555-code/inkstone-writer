using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

var failures = new List<string>();
var total = 0;

Run("旧作品类型默认为小说，新创剧本使用场次结构", () =>
{
    var legacy = JsonSerializer.Deserialize<ProjectDocument>("""{"Title":"旧作品"}""");
    Assert(legacy?.WorkType == WorkType.Novel, "旧项目缺失 WorkType 时必须保持小说类型");

    var screenplay = ProjectDocument.CreateBlank("白礁", "雾港收到来自未来的信。", WorkType.Screenplay);
    Assert(screenplay.WorkType == WorkType.Screenplay, "剧本项目类型没有保存");
    Assert(screenplay.Volumes.Single().Title == "第一幕", "剧本项目默认结构应使用幕");
    Assert(screenplay.ActiveChapter.Title == "场 1", "剧本项目默认结构应使用场次");
    Assert(screenplay.ActiveChapter.Content.StartsWith("INT. 【地点】 - DAY", StringComparison.Ordinal), "剧本首场应带可编辑场景标题模板");
    Assert(WorkTypeCatalog.NewUnitTitle(WorkType.Screenplay, 2) == "场 2", "新场次标题没有使用剧本格式");
    Assert(WorkTypeCatalog.NewUnitTitle(WorkType.ShortStory, 2) == "第2篇", "短篇作品新篇章标题格式不正确");
    Assert(WorkTypeCatalog.WholeWorkLabel(WorkType.Screenplay) == "整部剧本", "剧本导出范围文案不正确");
});

Run("剧本导出为 Fountain 保留标题页、幕和场景顺序", () =>
{
    var project = ProjectDocument.CreateBlank("雾港来信", "来自未来的信", WorkType.Screenplay);
    project.Profile.Author = "砚台示例";
    project.ActiveChapter.Content = "INT. 旧港邮局 - NIGHT\r\n\r\n林砚站在柜台前。";
    project.Volumes.Add(new Volume { Id = "act-2", Title = "第二幕" });
    project.Chapters.Add(new Chapter
    {
        Id = "scene-2",
        Title = "场 2",
        VolumeId = "act-2",
        Content = "EXT. 防波堤 - DAWN\n\n林砚走进浓雾。",
    });

    var fountain = FountainExportService.Build(project);
    Assert(fountain.StartsWith("Title: 雾港来信\r\nAuthor: 砚台示例\r\nCredit: 来自未来的信\r\n", StringComparison.Ordinal), "Fountain 标题页字段顺序不正确");
    Assert(fountain.IndexOf("# 第一幕", StringComparison.Ordinal) < fountain.IndexOf("INT. 旧港邮局 - NIGHT", StringComparison.Ordinal), "第一幕结构不正确");
    Assert(fountain.IndexOf("INT. 旧港邮局 - NIGHT", StringComparison.Ordinal) < fountain.IndexOf("# 第二幕", StringComparison.Ordinal), "Fountain 场景顺序不正确");
    Assert(fountain.Contains("INT. 旧港邮局 - NIGHT", StringComparison.Ordinal)
        && fountain.Contains("EXT. 防波堤 - DAWN", StringComparison.Ordinal), "场景正文未写入 Fountain");
    Assert(!fountain.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\n'), "Fountain 行尾未规范化");
    try
    {
        FountainExportService.Build(ProjectDocument.CreateBlank("普通小说"));
        throw new InvalidOperationException("普通小说不应导出为 Fountain 剧本");
    }
    catch (ArgumentException)
    {
    }
});

Run("剧本高级导出支持 Fountain 选中场次和类型化标题", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var project = ProjectDocument.CreateBlank("雾港来信", "一个关于未来来信的故事", WorkType.Screenplay);
        project.ActiveChapter.Content = "INT. 旧港邮局 - NIGHT\n\n林砚停下脚步。";
        var secondScene = new Chapter
        {
            Id = "selected-scene",
            Title = "场 2",
            VolumeId = project.ActiveVolumeId,
            Content = "EXT. 防波堤 - DAWN\n\n雾中出现灯光。",
        };
        project.Chapters.Add(secondScene);

        var options = new AdvancedExportOptions
        {
            Format = AdvancedExportFormat.Fountain,
            Scope = AdvancedExportScope.SelectedChapters,
            ChapterIds = [secondScene.Id],
            IncludeTitle = true,
            IncludePremise = true,
        };
        var path = Path.Combine(directory, "selected.fountain");
        var result = AdvancedExportService.ExportAsync(project, path, options).GetAwaiter().GetResult();
        var fountain = File.ReadAllText(path);
        Assert(result.ChapterCount == 1, "Fountain 选中范围的场次数不正确");
        Assert(fountain.Contains("Title: 雾港来信", StringComparison.Ordinal)
            && fountain.Contains("Credit: 一个关于未来来信的故事", StringComparison.Ordinal), "Fountain 标题页字段缺失");
        Assert(fountain.Contains("EXT. 防波堤 - DAWN", StringComparison.Ordinal)
            && !fountain.Contains("INT. 旧港邮局 - NIGHT", StringComparison.Ordinal), "Fountain 未遵守选中场次范围");

        options.Format = AdvancedExportFormat.Markdown;
        var markdownPath = Path.Combine(directory, "selected.md");
        AdvancedExportService.ExportAsync(project, markdownPath, options).GetAwaiter().GetResult();
        var markdown = File.ReadAllText(markdownPath);
        Assert(markdown.Contains("## 故事梗概 / Logline", StringComparison.Ordinal)
            && markdown.Contains("### 场 2", StringComparison.Ordinal), "剧本 Markdown 标题没有使用作品类型词汇");

        var textPath = Path.Combine(directory, "selected.txt");
        ProjectStorage.ExportPlainTextAsync(project, textPath).GetAwaiter().GetResult();
        Assert(File.ReadAllText(textPath).Contains("场 2", StringComparison.Ordinal), "纯文本导出没有保留类型化场次标题");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("DeepSeek 地址补全", () =>
{
    var uri = AiService.NormalizeChatEndpoint("https://api.deepseek.com/v1");
    Assert(uri.AbsoluteUri == "https://api.deepseek.com/v1/chat/completions", uri.AbsoluteUri);
});

Run("完整地址保持不变", () =>
{
    var uri = AiService.NormalizeChatEndpoint("https://example.com/v1/chat/completions");
    Assert(uri.AbsoluteUri == "https://example.com/v1/chat/completions", uri.AbsoluteUri);
});

Run("模型地址补全", () =>
{
    var uri = AiService.NormalizeModelsEndpoint("https://api.deepseek.com/v1");
    Assert(uri.AbsoluteUri == "https://api.deepseek.com/v1/models", uri.AbsoluteUri);
});

Run("从聊天地址推导模型地址", () =>
{
    var uri = AiService.NormalizeModelsEndpoint("https://example.com/v1/chat/completions");
    Assert(uri.AbsoluteUri == "https://example.com/v1/models", uri.AbsoluteUri);
});

Run("DeepSeek 默认模型", () =>
{
    var config = new AiConfig();
    Assert(config.Model == "deepseek-v4-flash", "默认模型名称不正确");
    Assert(!config.AutoReviewEnabled, "自动 AI 审校应默认关闭");
    Assert(config.AutoReviewIntervalMinutes == 30, "自动 AI 审校默认间隔不正确");
    Assert(AiConfig.NormalizeAutoReviewInterval(0) == 30, "无效间隔应恢复默认值");
});

Run("DeepSeek Token 用量解析", () =>
{
    var usage = AiService.ParseTokenUsage("""
        {
          "usage": {
            "prompt_tokens": 1200,
            "completion_tokens": 360,
            "total_tokens": 1560,
            "prompt_cache_hit_tokens": 800,
            "prompt_cache_miss_tokens": 400
          }
        }
        """);
    Assert(usage.IsReported, "DeepSeek usage 应标记为已报告");
    Assert(usage.InputTokens == 1200 && usage.OutputTokens == 360 && usage.TotalTokens == 1560, "DeepSeek Token 字段解析不正确");
    Assert(usage.CachedInputTokens == 800, "DeepSeek 缓存 Token 解析不正确");
});

Run("OpenAI Token 别名与推理用量解析", () =>
{
    var usage = AiService.ParseTokenUsage("""
        {
          "usage": {
            "input_tokens": 900,
            "output_tokens": 220,
            "input_tokens_details": { "cached_tokens": 300 },
            "output_tokens_details": { "reasoning_tokens": 80 }
          }
        }
        """);
    Assert(usage.IsReported, "OpenAI usage 应标记为已报告");
    Assert(usage.InputTokens == 900 && usage.OutputTokens == 220 && usage.TotalTokens == 1120, "OpenAI Token 别名解析不正确");
    Assert(usage.CachedInputTokens == 300 && usage.ReasoningTokens == 80, "缓存或推理 Token 解析不正确");
    Assert(!AiService.ParseTokenUsage("{\"choices\":[]}").IsReported, "缺少 usage 时不应伪造 Token");
});

Run("AI 费用按缓存与非缓存 Token 分别估算", () =>
{
    var pricing = new AiPricingConfig
    {
        Currency = "CNY",
        NonCachedInputPricePerMillion = 2m,
        CachedInputPricePerMillion = 0.2m,
        OutputPricePerMillion = 3m,
    };
    var cost = AiUsageStatisticsService.EstimateCost(
        pricing,
        new AiTokenUsage(true, 1000, 200, 1200, 600, 0));
    Assert(cost is not null, "完整单价应生成费用");
    Assert(cost!.Currency == "CNY" && cost.Amount == 0.00152m, $"费用计算不正确：{cost.Amount}");
    Assert(AiUsageStatisticsService.EstimateCost(new AiPricingConfig(), new AiTokenUsage(true, 1000, 200, 1200, 0, 0)) is null,
        "未设置单价时不应伪造费用");
    Assert(AiUsageStatisticsService.EstimateCost(pricing, new AiTokenUsage(false, 0, 0, 0, 0, 0)) is null,
        "缺少 usage 时不应估算费用");
});

Run("DeepSeek 官网价格表按模型列解析", () =>
{
    const string html = """
        <html><body>
        <table>
          <tr><th>MODEL</th><th>deepseek-v4-flash</th><th>deepseek-v4-pro</th></tr>
          <tr><td>MODEL VERSION</td><td>DeepSeek-V4-Flash-0731</td><td>DeepSeek-V4-Pro</td></tr>
          <tr><td>PRICING</td><td>1M INPUT TOKENS (CACHE HIT)</td><td>$0.0028</td><td>$0.003625</td></tr>
          <tr><td>1M INPUT TOKENS (CACHE MISS)</td><td>$0.14</td><td>$0.435</td></tr>
          <tr><td>1M OUTPUT TOKENS</td><td>$0.28</td><td>$0.87</td></tr>
        </table>
        <p>The API service will soon adopt a peak/off-peak pricing policy. Prices will be 2x.</p>
        </body></html>
        """;
    var retrievedAt = new DateTimeOffset(2026, 8, 5, 15, 0, 0, TimeSpan.FromHours(8));
    var flash = AiOfficialPricingService.ParseDeepSeekPricing(html, "deepseek-v4-flash", retrievedAt);
    Assert(flash.ModelVersion == "DeepSeek-V4-Flash-0731", "官网模型版本解析不正确");
    Assert(flash.Pricing.Currency == "USD", "官网计价币种解析不正确");
    Assert(flash.Pricing.CachedInputPricePerMillion == 0.0028m, "官网缓存输入价格解析不正确");
    Assert(flash.Pricing.NonCachedInputPricePerMillion == 0.14m, "官网普通输入价格解析不正确");
    Assert(flash.Pricing.OutputPricePerMillion == 0.28m, "官网输出价格解析不正确");
    Assert(flash.HasUpcomingPeakPricingNotice, "官网峰时价格提示没有识别");

    var pro = AiOfficialPricingService.ParseDeepSeekPricing(html, "deepseek-v4-pro", retrievedAt);
    Assert(pro.Pricing.CachedInputPricePerMillion == 0.003625m
        && pro.Pricing.NonCachedInputPricePerMillion == 0.435m
        && pro.Pricing.OutputPricePerMillion == 0.87m,
        "官网第二个模型列发生错位");
});

Run("AI Token 用量按日期和模型累计", () =>
{
    var statistics = new AiUsageStatistics();
    var today = new DateOnly(2026, 8, 5);
    var localNoon = today.ToDateTime(new TimeOnly(12, 0));
    var todayAtNoon = new DateTimeOffset(localNoon, TimeZoneInfo.Local.GetUtcOffset(localNoon));
    AiUsageStatisticsService.Record(statistics, new AiTokenUsageReportedEventArgs
    {
        Provider = "DeepSeek",
        Model = "deepseek-v4-flash",
        Feature = AiUsageFeature.Review,
        Usage = new AiTokenUsage(true, 1000, 200, 1200, 600, 0),
        EstimatedCost = new AiCostEstimate(0.00152m, "CNY"),
        OccurredAt = todayAtNoon,
    });
    AiUsageStatisticsService.Record(statistics, new AiTokenUsageReportedEventArgs
    {
        Provider = "DeepSeek",
        Model = "deepseek-v4-flash",
        Feature = AiUsageFeature.Inspiration,
        Usage = new AiTokenUsage(false, 0, 0, 0, 0, 0),
        OccurredAt = todayAtNoon.AddMinutes(5),
    });
    AiUsageStatisticsService.Record(statistics, new AiTokenUsageReportedEventArgs
    {
        Provider = "OpenAI",
        Model = "gpt-test",
        Feature = AiUsageFeature.Outline,
        Usage = new AiTokenUsage(true, 400, 100, 500, 0, 20),
        EstimatedCost = new AiCostEstimate(0.004m, "USD"),
        OccurredAt = todayAtNoon.AddDays(-1),
    });
    AiUsageStatisticsService.Record(statistics, new AiTokenUsageReportedEventArgs
    {
        Provider = "Custom",
        Model = "free-test",
        Feature = AiUsageFeature.Review,
        Usage = new AiTokenUsage(true, 100, 20, 120, 0, 0),
        OccurredAt = todayAtNoon.AddDays(-1).AddMinutes(5),
    });

    var summary = AiUsageStatisticsService.GetSummary(statistics, today);
    Assert(summary.TodayInputTokens == 1000 && summary.TodayOutputTokens == 200 && summary.TodayTotalTokens == 1200, "今日 Token 汇总不正确");
    Assert(summary.TodayRequestCount == 2 && summary.TodayUnreportedRequestCount == 1, "今日请求覆盖率不正确");
    Assert(summary.TotalTokens == 1820 && summary.TotalRequestCount == 4, "累计 Token 或请求数不正确");
    Assert(summary.TotalUnreportedRequestCount == 1, "未返回 usage 的请求没有记录");
    Assert(summary.TodayUnpricedRequestCount == 0 && summary.TotalUnpricedRequestCount == 1, "未设置单价的请求没有记录");
    Assert(summary.TodayEstimatedCosts["CNY"] == 0.00152m, "今日人民币费用不正确");
    Assert(summary.TotalEstimatedCosts["USD"] == 0.004m, "累计美元费用不正确");
    Assert(summary.LastModel == "deepseek-v4-flash", "最近使用模型不正确");
});

Run("今日字数按每章最高净增量累计", () =>
{
    var date = new DateOnly(2026, 8, 5);
    var statistics = new WritingStatistics { DailyGoal = 1000 };
    var now = new DateTimeOffset(2026, 8, 5, 9, 0, 0, TimeSpan.FromHours(8));

    Assert(WritingStatisticsService.RecordEdit(statistics, "book-a", "chapter-a", "", "甲乙丙", date, now) == 3, "首次新增字数不正确");
    Assert(WritingStatisticsService.RecordEdit(statistics, "book-a", "chapter-a", "甲乙丙", "甲乙", date, now) == 0, "删除文字不应倒扣或新增");
    Assert(WritingStatisticsService.RecordEdit(statistics, "book-a", "chapter-a", "甲乙", "甲乙丙", date, now) == 0, "撤销后重做不应重复累计");
    Assert(WritingStatisticsService.RecordEdit(statistics, "book-a", "chapter-a", "甲乙丙", "甲乙丙丁", date, now) == 1, "超过当日峰值的新增字数不正确");
    Assert(WritingStatisticsService.RecordEdit(statistics, "book-b", "chapter-a", "", "戊己", date, now) == 2, "不同作品应分别累计");

    var summary = WritingStatisticsService.GetSummary(statistics, date);
    Assert(summary.TodayWords == 6, $"今日字数应为 6，实际为 {summary.TodayWords}");
    Assert(summary.DailyGoal == 1000 && !summary.GoalCompleted, "每日目标状态不正确");
});

Run("连续写作天数跨过今日空档", () =>
{
    var today = new DateOnly(2026, 8, 5);
    var statistics = new WritingStatistics
    {
        Days =
        [
            new WritingDayRecord { Date = today.AddDays(-1), WordsWritten = 800 },
            new WritingDayRecord { Date = today.AddDays(-2), WordsWritten = 600 },
            new WritingDayRecord { Date = today.AddDays(-4), WordsWritten = 400 },
        ],
    };

    Assert(WritingStatisticsService.GetSummary(statistics, today).CurrentStreak == 2, "今天尚未写作时应保留截至昨天的连续天数");
    statistics.Days.Add(new WritingDayRecord { Date = today, WordsWritten = 1 });
    Assert(WritingStatisticsService.GetSummary(statistics, today).CurrentStreak == 3, "今天写作后连续天数应包含今天");
});

Run("写作冲刺统计速度并保留历史", () =>
{
    var statistics = new WritingStatistics();
    var startedAt = new DateTimeOffset(2026, 8, 8, 10, 0, 0, TimeSpan.FromHours(8));
    var sprint = WritingStatisticsService.StartSprint(statistics, "book-a", "chapter-a", 25, 600, startedAt);
    WritingStatisticsService.RecordSprintWords(statistics, "book-a", 250);
    var summary = WritingStatisticsService.SummarizeSprint(sprint, startedAt.AddMinutes(10));
    Assert(summary.WordsWritten == 250 && summary.WordsPerHour == 1500, "冲刺字数或实时速度不正确");
    Assert(summary.Remaining == TimeSpan.FromMinutes(15), "冲刺剩余时间不正确");
    Assert(!WritingStatisticsService.CompleteExpiredSprint(statistics, startedAt.AddMinutes(24)), "未到时间不应结束冲刺");
    Assert(WritingStatisticsService.CompleteExpiredSprint(statistics, startedAt.AddMinutes(25)), "到时后应完成冲刺");
    Assert(sprint.Status == WritingSprintStatus.Completed && sprint.EndedAt.HasValue, "冲刺完成状态没有保存");
});

Run("写作热力图与截止日期目标", () =>
{
    var today = new DateOnly(2026, 8, 8);
    var statistics = new WritingStatistics
    {
        Days =
        [
            new WritingDayRecord { Date = today, WordsWritten = 1200 },
            new WritingDayRecord { Date = today.AddDays(-2), WordsWritten = 600 },
        ],
    };
    var heatmap = WritingStatisticsService.GetHeatmap(statistics, today, 14);
    Assert(heatmap.Count == 14 && heatmap[^1].WordsWritten == 1200, "热力图日期或字数不正确");
    var deadline = WritingStatisticsService.GetDeadlineSummary(20000, 50000, today.AddDays(9), today);
    Assert(deadline.DaysRemaining == 10 && deadline.DailyWordsNeeded == 3000, "截止日期每日所需字数不正确");
});

Run("AI 任务可独立选择模型和提示词", () =>
{
    var config = new AiConfig
    {
        Model = "base-model",
        TaskProfiles = new AiTaskProfiles
        {
            Review = new AiTaskProfile { Model = "review-model", CustomInstructions = "保留方言" },
        },
    };
    var review = config.ForFeature(AiUsageFeature.Review);
    var outline = config.ForFeature(AiUsageFeature.Outline);
    Assert(review.Model == "review-model", "审校任务没有采用独立模型");
    Assert(outline.Model == "base-model", "未配置任务不应覆盖默认模型");
    Assert(config.CustomInstructionsFor(AiUsageFeature.Review) == "保留方言", "任务提示词没有保存");
});

Run("自定义备份目录可写入并轮换", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-backup-settings", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(Path.Combine(directory, "data"));
        var selectedDirectory = Path.Combine(directory, "OneDrive", "Inkstone");
        var settingsStore = new BackupSettingsStore(storage.DataDirectory);
        var settings = new BackupSettings { DirectoryPath = selectedDirectory, RetentionCount = 12 };
        settingsStore.SaveAsync(settings).GetAwaiter().GetResult();
        var loaded = settingsStore.LoadAsync().GetAwaiter().GetResult();
        BackupSettingsStore.ValidateDirectory(loaded.DirectoryPath);
        var service = new LibraryBackupService(storage, loaded.RetentionCount, TimeSpan.Zero, loaded.DirectoryPath);
        var created = service.CreateAsync(LibraryDocument.CreateSample(), "custom", true).GetAwaiter().GetResult();
        Assert(created is not null && File.Exists(created.Path), "自定义目录没有生成备份");
        Assert(Path.GetFullPath(created!.Path).StartsWith(Path.GetFullPath(selectedDirectory), StringComparison.OrdinalIgnoreCase), "备份写入了错误目录");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("自动发现本机网盘同步目录并建立独立备份路径", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-cloud-folders", Guid.NewGuid().ToString("N"));
    try
    {
        var oneDrive = Path.Combine(root, "OneDrive");
        var nutstore = Path.Combine(root, "Nutstore");
        Directory.CreateDirectory(oneDrive);
        Directory.CreateDirectory(nutstore);
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = root,
            ["OneDrive"] = oneDrive,
            ["APPDATA"] = Path.Combine(root, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(root, "AppData", "Local"),
        };

        var candidates = CloudSyncFolderDiscoveryService.Discover(root, environment);
        Assert(candidates.Count(candidate => candidate.ProviderId == "onedrive") == 1,
            "OneDrive 环境变量和默认目录产生了重复候选项");
        Assert(candidates.Any(candidate => candidate.ProviderId == "nutstore" && candidate.IsWritable),
            "没有发现可写的坚果云同步目录");
        var selected = candidates.Single(candidate => candidate.ProviderId == "onedrive");
        Assert(selected.BackupDirectory == Path.Combine(oneDrive, CloudSyncFolderDiscoveryService.BackupFolderName),
            "网盘候选项没有使用独立备份子目录");
        Assert(CloudSyncFolderDiscoveryService.FindContainingProvider(
                   Path.Combine(selected.BackupDirectory, "library-test.json"), candidates)?.ProviderId == "onedrive",
            "无法识别同步目录内的备份路径");

        var normalized = BackupSettings.Normalize(new BackupSettings
        {
            SchemaVersion = 1,
            DirectoryPath = selected.BackupDirectory,
            RetentionCount = 18,
            ConnectionMode = BackupConnectionMode.SyncedFolder,
            ProviderId = "OneDrive",
        });
        Assert(normalized.SchemaVersion == BackupSettings.CurrentSchemaVersion
               && normalized.ConnectionMode == BackupConnectionMode.SyncedFolder
               && normalized.ProviderId == "onedrive",
            "旧版备份设置没有升级或保留网盘连接信息");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("写作目标和活动记录可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.CreateSample();
        library.WritingStatistics.DailyGoal = 3600;
        library.WritingStatistics.Days.Add(new WritingDayRecord
        {
            Date = new DateOnly(2026, 8, 5),
            WordsWritten = 1280,
            PeakWordCounts = { ["book:chapter"] = 1280 },
        });
        storage.SaveLibrary(library);

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(loaded.SchemaVersion == DocumentSchema.CurrentVersion, "书库数据版本未升级");
        Assert(loaded.WritingStatistics.DailyGoal == 3600, "每日目标未恢复");
        Assert(loaded.WritingStatistics.Days.Single().WordsWritten == 1280, "写作活动记录未恢复");
        Assert(File.Exists(Path.Combine(storage.WorkspaceDirectory, "writing-stats.json")), "工作区缺少独立写作统计文件");

        var legacyManifest = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject()
            ?? throw new InvalidDataException("测试工作区清单 JSON 无效。");
        legacyManifest["FormatVersion"] = 1;
        File.WriteAllText(
            storage.WorkspaceManifestPath,
            legacyManifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Delete(Path.Combine(storage.WorkspaceDirectory, "writing-stats.json"));
        var migrated = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(migrated.WritingStatistics.DailyGoal == WritingStatisticsService.DefaultDailyGoal, "旧工作区应补齐默认每日目标");
        Assert(migrated.WritingStatistics.Days.Count == 0, "旧工作区应补齐空活动记录");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("AI Token 统计可保存并兼容旧工作区", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.CreateSample();
        library.AiUsageStatistics.Days.Add(new AiUsageDayRecord
        {
            Date = new DateOnly(2026, 8, 5),
            InputTokens = 2400,
            OutputTokens = 600,
            TotalTokens = 3000,
            RequestCount = 2,
            Breakdowns =
            [
                new AiUsageBreakdownRecord
                {
                    Provider = "DeepSeek",
                    Model = "deepseek-v4-flash",
                    Feature = AiUsageFeature.Review,
                    InputTokens = 2400,
                    OutputTokens = 600,
                    TotalTokens = 3000,
                    RequestCount = 2,
                    PricedRequestCount = 2,
                    BillingCurrency = "CNY",
                    EstimatedCost = 0.006m,
                },
            ],
        });
        storage.SaveLibrary(library);

        var usagePath = Path.Combine(storage.WorkspaceDirectory, "ai-usage.json");
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(File.Exists(usagePath), "工作区缺少独立 AI 用量文件");
        Assert(loaded.AiUsageStatistics.Days.Single().TotalTokens == 3000, "AI Token 统计未恢复");
        Assert(loaded.AiUsageStatistics.Days.Single().Breakdowns.Single().EstimatedCost == 0.006m, "AI 费用统计未恢复");

        var legacyManifest = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject()
            ?? throw new InvalidDataException("测试工作区清单 JSON 无效。");
        legacyManifest["FormatVersion"] = 1;
        File.WriteAllText(
            storage.WorkspaceManifestPath,
            legacyManifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Delete(usagePath);
        var migrated = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(migrated.SchemaVersion == DocumentSchema.CurrentVersion, "旧工作区数据版本未迁移");
        Assert(migrated.AiUsageStatistics.Days.Count == 0, "旧工作区应补齐空 Token 统计");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("本地身份可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var auth = new LocalAuthService(directory);
        var created = auth.StartLocalSessionAsync("  林砚  ").GetAwaiter().GetResult();
        var loaded = new LocalAuthService(directory).GetCurrentSessionAsync().GetAwaiter().GetResult();

        Assert(created.UserId.StartsWith("local:", StringComparison.Ordinal), "本地身份标识格式不正确");
        Assert(loaded is not null, "本地身份没有恢复");
        Assert(loaded!.UserId == created.UserId, "恢复后的本地身份标识发生变化");
        Assert(loaded.DisplayName == "林砚", "本地称呼没有规范化保存");
        Assert(loaded.Mode == AccountMode.Local, "本地身份模式不正确");
        Assert(File.Exists(auth.ProfileFilePath), "本地身份文件不存在");
        var profileJson = File.ReadAllText(auth.ProfileFilePath);
        Assert(!profileJson.Contains("password", StringComparison.OrdinalIgnoreCase), "本地身份文件不应包含密码");
        Assert(!profileJson.Contains("api", StringComparison.OrdinalIgnoreCase), "本地身份文件不应包含 API 信息");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("修改本地称呼时保持身份标识", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var auth = new LocalAuthService(directory);
        var original = auth.StartLocalSessionAsync("本地作者").GetAwaiter().GetResult();
        var updated = auth.StartLocalSessionAsync("新称呼").GetAwaiter().GetResult();

        Assert(updated.UserId == original.UserId, "修改称呼不应创建新的本地身份");
        Assert(updated.DisplayName == "新称呼", "本地称呼没有更新");
        Assert(updated.CreatedAt == original.CreatedAt, "修改称呼不应改变身份创建时间");
        Assert(updated.UpdatedAt >= original.UpdatedAt, "身份更新时间没有前进");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("退出本地身份不删除工作区", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var workspaceMarker = Path.Combine(directory, "library.json");
        File.WriteAllText(workspaceMarker, "workspace");
        var auth = new LocalAuthService(directory);
        _ = auth.StartLocalSessionAsync("本地作者").GetAwaiter().GetResult();
        auth.SignOutAsync().GetAwaiter().GetResult();

        Assert(!File.Exists(auth.ProfileFilePath), "退出后本地身份文件仍然存在");
        Assert(File.Exists(workspaceMarker), "退出本地身份不应删除工作区文件");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("无服务器同步保持本地状态", () =>
{
    ISyncService sync = new LocalSyncService();
    var result = sync.SynchronizeAsync().GetAwaiter().GetResult();
    Assert(result.State == SyncState.LocalOnly, "无服务器时同步状态应为仅本地");
});

Run("旧 DeepSeek 默认模型自动迁移", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var storage = new ProjectStorage(directory);
        File.WriteAllText(storage.ConfigFilePath, """
            {
              "Provider": "DeepSeek",
              "BaseUrl": "https://api.deepseek.com/v1",
              "ApiKey": "test-key",
              "Model": "deepseek-v4flash"
            }
            """);
        var config = storage.LoadAiConfigAsync().GetAwaiter().GetResult();
        Assert(config.Model == AiConfig.DefaultDeepSeekModel, "旧默认模型名称未迁移");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("自动 AI 审校设置可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var config = new AiConfig
        {
            ApiKey = "test-key",
            AutoReviewEnabled = true,
            AutoReviewIntervalMinutes = 45,
            Pricing = new AiPricingConfig
            {
                Currency = "CNY",
                NonCachedInputPricePerMillion = 2m,
                CachedInputPricePerMillion = 0.2m,
                OutputPricePerMillion = 3m,
                SourceUrl = AiOfficialPricingService.DeepSeekPricingUrl,
                SourceRetrievedAt = new DateTimeOffset(2026, 8, 5, 15, 0, 0, TimeSpan.FromHours(8)),
            },
        };
        storage.SaveAiConfigAsync(config).GetAwaiter().GetResult();
        var loaded = storage.LoadAiConfigAsync().GetAwaiter().GetResult();
        Assert(loaded.AutoReviewEnabled, "自动审校开关未恢复");
        Assert(loaded.AutoReviewIntervalMinutes == 45, "自动审校间隔未恢复");
        Assert(loaded.Pricing.OutputPricePerMillion == 3m, "AI 计费单价未恢复");
        Assert(loaded.Pricing.SourceUrl == AiOfficialPricingService.DeepSeekPricingUrl
            && loaded.Pricing.SourceRetrievedAt.HasValue, "官网计价来源未恢复");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("AI 密钥从旧配置迁移到独立安全存储", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var metadataStorage = new ProjectStorage(directory);
        metadataStorage.SaveAiConfigAsync(new AiConfig
        {
            Provider = "DeepSeek",
            ApiKey = "legacy-test-secret",
            AutoReviewEnabled = true,
            Pricing = new AiPricingConfig
            {
                Currency = "USD",
                NonCachedInputPricePerMillion = 1m,
                CachedInputPricePerMillion = 0.5m,
                OutputPricePerMillion = 4m,
            },
        }).GetAwaiter().GetResult();
        var secrets = new MemoryAiSecretStore();
        var store = new SeparatedAiConfigStore(metadataStorage, secrets);

        var migrated = store.LoadAsync().GetAwaiter().GetResult();
        Assert(migrated.ApiKey == "legacy-test-secret", "迁移后未返回原密钥");
        Assert(secrets.Value == "legacy-test-secret", "密钥未写入独立安全存储");
        Assert(!File.ReadAllText(metadataStorage.ConfigFilePath).Contains("legacy-test-secret", StringComparison.Ordinal), "旧明文密钥未从 JSON 清除");

        migrated.ApiKey = "new-test-secret";
        store.SaveAsync(migrated).GetAwaiter().GetResult();
        Assert(secrets.Value == "new-test-secret", "新密钥未更新到安全存储");
        var metadata = metadataStorage.LoadAiConfigAsync().GetAwaiter().GetResult();
        Assert(string.IsNullOrEmpty(metadata.ApiKey), "普通配置中不应保存密钥");
        Assert(metadata.AutoReviewEnabled, "迁移时丢失了普通配置");
        Assert(metadata.Pricing.Currency == "USD" && metadata.Pricing.OutputPricePerMillion == 4m, "迁移时丢失了计费单价");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("长篇审校分段不丢失正文", () =>
{
    var content = string.Concat(Enumerable.Repeat("雾沿着长街漫过来，灯一盏接一盏熄灭。\n", 1200));
    var segments = AiService.CreateReviewSegments(content, 1000);
    Assert(segments.Count > 1, "长篇正文应拆成多个片段");
    Assert(segments.All(segment => segment.Text.Length <= 1000), "片段超过长度限制");
    Assert(string.Concat(segments.Select(segment => segment.Text)) == content, "分段后正文不完整");
    Assert(segments.Select((segment, index) => index == 0 || segment.Offset == segments[index - 1].Offset + segments[index - 1].Text.Length).All(value => value), "片段位置不连续");

    var crlfContent = new string('甲', 599) + "\r\n" + new string('乙', 599);
    var crlfSegments = AiService.CreateReviewSegments(crlfContent, 600);
    Assert(crlfSegments.All(segment => segment.Text.Length <= 600), "CRLF 分段超过长度限制");
    Assert(crlfSegments.All(segment => !segment.Text.EndsWith('\r')), "不应在 CRLF 中间切分");
    Assert(string.Concat(crlfSegments.Select(segment => segment.Text)) == crlfContent, "CRLF 分段后正文不完整");
});

Run("审校分段优先保留自然段和场景边界", () =>
{
    var content = new string('甲', 400) + "\n"
        + new string('乙', 400) + "\n\n"
        + new string('丙', 400);
    var segments = AiService.CreateReviewSegments(content, 1000);
    Assert(segments.Count == 2, $"自然段正文应拆成 2 段，实际为 {segments.Count}");
    Assert(segments[0].Text.EndsWith("\n\n", StringComparison.Ordinal), "应优先在空行处结束片段");
    Assert(segments[1].Text.StartsWith("丙", StringComparison.Ordinal), "空行后的自然段起点不正确");

    var sceneContent = new string('前', 320) + "\n***\n" + new string('后', 320);
    var sceneSegments = AiService.CreateReviewSegments(sceneContent, 600);
    Assert(sceneSegments.Count == 2, "场景分隔线应形成两个片段");
    Assert(sceneSegments[0].Text.EndsWith("***\n", StringComparison.Ordinal), "应在场景分隔线后切分");
    Assert(string.Concat(sceneSegments.Select(segment => segment.Text)) == sceneContent, "场景分段后正文不完整");
});

Run("超长自然段按完整句子切分", () =>
{
    var content = new string('甲', 350) + "。”" + new string('乙', 350) + "。”";
    var segments = AiService.CreateReviewSegments(content, 600);
    Assert(segments.Count == 2, $"超长自然段应拆成 2 段，实际为 {segments.Count}");
    Assert(segments[0].Text.EndsWith("。”", StringComparison.Ordinal), "应在完整句末切分");
    Assert(segments.All(segment => segment.Text.Length <= 600), "句子分段超过长度限制");
    Assert(string.Concat(segments.Select(segment => segment.Text)) == content, "句子分段后正文不完整");
});

Run("AI 错别字检查按句子组成短批次", () =>
{
    var content = new string('甲', 350) + "。”"
        + new string('乙', 350) + "？”"
        + new string('丙', 350) + "。";
    var segments = AiService.CreateTypoReviewSegments(content, 600);
    Assert(segments.Count == 3, $"错别字检查应拆成 3 个短批次，实际为 {segments.Count}");
    Assert(segments[0].Text.EndsWith("。”", StringComparison.Ordinal), "第一批应在完整句末切分");
    Assert(segments[1].Text.EndsWith("？”", StringComparison.Ordinal), "第二批应保留句末引号");
    Assert(segments.All(segment => segment.Text.Length <= 600), "错别字批次超过长度限制");
    Assert(string.Concat(segments.Select(segment => segment.Text)) == content, "错别字分句后正文不完整");
    Assert(AiService.GetReviewStepCount(content) == AiService.CreateTypoReviewSegments(content).Count + 1,
        "总步骤应包含错别字批次和一次全文审校");
});

Run("AI 灵感上下文遵守用户选择", () =>
{
    var project = ProjectDocument.CreateBlank("灵感测试");
    project.Premise = "一座城市每天都会忘记一个人。";
    var previous = project.ActiveChapter;
    previous.Title = "失踪名单";
    previous.Content = "前章秘密：钟楼会保存名字。";
    var current = new Chapter
    {
        Title = "无人记得",
        VolumeId = project.ActiveVolumeId,
        Note = "让主角发现自己正在被遗忘。",
        Content = new string('甲', 7200) + "当前结尾线索",
    };
    project.Chapters.Add(current);
    project.Outline.Add(new OutlineBeat("beat", OutlineStage.Rising, "钟楼真相", "名字被藏在钟声里。"));
    project.KnowledgeEntries.Add(new KnowledgeEntry { Id = "person", Name = "林砚", Summary = "唯一记得失踪者的人。" });
    current.DetailedOutline = new ChapterOutline
    {
        Purpose = "迫使主角直面被遗忘的风险。",
        TurningPoint = "同伴第一次叫错主角的名字。",
    };
    project.CreativePlan.Foreshadowing.Add(new ForeshadowingItem
    {
        Title = "褪色的名牌",
        Purpose = "提前暗示主角也会被城市遗忘。",
        ReaderClue = "名牌上的姓氏比前一章更淡。",
        Setup = "主角擦拭名牌时发现字迹褪色。",
        Payoff = "名牌彻底变空，证明遗忘已经开始。",
        SetupChapterId = current.Id,
    });

    var minimal = InspirationContextBuilder.Build(project, current,
        new InspirationGenerationRequest(InspirationMode.Plot, "继续推进", false, false, false));
    Assert(minimal.Text.Contains("当前结尾线索", StringComparison.Ordinal), "灵感上下文应包含当前章节末尾");
    Assert(!minimal.Text.Contains("前章秘密", StringComparison.Ordinal), "未选择时不应包含前一章");
    Assert(!minimal.Text.Contains("钟楼真相", StringComparison.Ordinal), "未选择时不应包含大纲");
    Assert(!minimal.Text.Contains("唯一记得", StringComparison.Ordinal), "未选择时不应包含资料库");

    var full = InspirationContextBuilder.Build(project, current,
        new InspirationGenerationRequest(InspirationMode.Plot, "继续推进", true, true, true));
    Assert(full.Text.Contains("前章秘密", StringComparison.Ordinal), "选择后应包含前一章");
    Assert(full.Text.Contains("钟楼真相", StringComparison.Ordinal), "选择后应包含大纲");
    Assert(full.Text.Contains("唯一记得", StringComparison.Ordinal), "选择后应包含资料库");
    Assert(full.Text.Contains("迫使主角直面", StringComparison.Ordinal)
        && full.Text.Contains("同伴第一次叫错", StringComparison.Ordinal), "灵感上下文没有包含当前章节细纲");
    Assert(full.Text.Contains("褪色的名牌", StringComparison.Ordinal)
        && full.Text.Contains("名牌上的姓氏", StringComparison.Ordinal), "灵感上下文没有包含本章相关伏笔");
    Assert(full.KnowledgeEntryIds.SequenceEqual(["person"]), "应记录实际使用的资料条目");
});

Run("大纲规划支持排序跨幕关联与进度统计", () =>
{
    var project = ProjectDocument.CreateBlank("大纲测试");
    var secondChapter = new Chapter { Id = "chapter-two", Title = "第二章", VolumeId = project.ActiveVolumeId };
    project.Chapters.Add(secondChapter);
    project.Outline.Clear();

    var setupOne = new OutlineBeat("setup-one", OutlineStage.Setup, "诱因", "主角收到来信。")
    {
        ChapterId = project.ActiveChapterId,
        Status = OutlineBeatStatus.Done,
    };
    var setupTwo = new OutlineBeat("setup-two", OutlineStage.Setup, "决定", "主角决定赴约。")
    {
        Status = OutlineBeatStatus.Writing,
    };
    var ending = new OutlineBeat("ending", OutlineStage.Ending, "余波", "主角寄出回信。");
    Assert(OutlinePlanningService.Add(project, setupOne), "应添加第一个情节点");
    Assert(OutlinePlanningService.Add(project, ending), "应添加结局情节点");
    Assert(OutlinePlanningService.Add(project, setupTwo), "应把新增开端放在结局之前");
    Assert(project.Outline.Select(item => item.Id).SequenceEqual(["setup-one", "setup-two", "ending"]), "按幕插入顺序不正确");

    Assert(OutlinePlanningService.MoveBy(project, setupTwo.Id, -1), "同幕上移失败");
    Assert(project.Outline[0].Id == setupTwo.Id, "同幕上移后位置不正确");
    Assert(OutlinePlanningService.MoveToAdjacentStage(project, setupTwo.Id, 1), "跨幕移动失败");
    Assert(setupTwo.Stage == OutlineStage.Rising && project.Outline[1].Id == setupTwo.Id, "跨幕后应位于发展幕末尾");

    var replacement = new OutlineBeat(setupTwo.Id, OutlineStage.Climax, "代价", "选择带来代价。")
    {
        ChapterId = secondChapter.Id,
        Status = OutlineBeatStatus.Done,
    };
    Assert(OutlinePlanningService.Replace(project, setupTwo.Id, replacement), "更新情节点失败");
    Assert(setupTwo.Stage == OutlineStage.Climax && setupTwo.ChapterId == secondChapter.Id && setupTwo.Status == OutlineBeatStatus.Done,
        "更新后阶段、章节或状态不正确");

    var summary = OutlinePlanningService.Summarize(project);
    Assert(summary.Total == 3 && summary.Done == 2 && summary.Writing == 0 && summary.CompletionPercent == 67,
        "大纲完成度统计不正确");
    Assert(summary.Stages.Single(item => item.Stage == OutlineStage.Climax).Done == 1, "高潮幕统计不正确");
});

Run("章节细纲完整度统计", () =>
{
    var empty = OutlinePlanningService.SummarizeChapter(new ChapterOutline());
    Assert(empty.FilledFields == 0 && empty.TotalFields == 8 && empty.CompletionPercent == 0 && !empty.HasContent,
        "空章节细纲统计不正确");

    var partial = OutlinePlanningService.SummarizeChapter(new ChapterOutline
    {
        Purpose = "推进调查。",
        Summary = "主角进入旧邮局。",
        PovCharacter = "林砚",
        StoryTime = "第一天清晨",
    });
    Assert(partial.FilledFields == 4 && partial.TotalFields == 8 && partial.CompletionPercent == 50 && partial.HasContent,
        "章节细纲完成度统计不正确");
});

Run("旧大纲数据自动补齐新增字段", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-outline-normalize", Guid.NewGuid().ToString("N"));
    try
    {
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("旧大纲"));
        library.ActiveProject.SchemaVersion = 13;
        library.ActiveProject.Outline =
        [
            new OutlineBeat
            {
                Id = string.Empty,
                Title = "  ",
                Description = null!,
                ChapterId = "missing-chapter",
                Stage = (OutlineStage)99,
                Status = (OutlineBeatStatus)99,
            },
        ];
        var storage = new ProjectStorage(directory);
        storage.SaveLibrary(library);
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject.Outline.Single();
        Assert(!string.IsNullOrWhiteSpace(loaded.Id), "旧情节点应补齐 ID");
        Assert(loaded.Title == "未命名情节点" && loaded.Description == string.Empty, "旧情节点文本未规范化");
        Assert(loaded.ChapterId == string.Empty, "失效章节关联应清除");
        Assert(loaded.Stage == OutlineStage.Setup && loaded.Status == OutlineBeatStatus.Planned, "旧情节点枚举应恢复默认值");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("v14 作品自动补齐章节细纲和增强伏笔", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-outline-v15", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "library-v14.json");
        var project = ProjectDocument.CreateBlank("旧规划作品");
        project.SchemaVersion = 14;
        project.ActiveChapter.DetailedOutline = null!;
        project.DeletedChapters.Add(new DeletedChapter
        {
            Chapter = new Chapter { Title = "已删除章节", DetailedOutline = null! },
        });
        project.CreativePlan.Foreshadowing.Add(new ForeshadowingItem
        {
            Title = " 旧钥匙 ",
            Setup = " 首章出现 ",
            Payoff = " 终章开门 ",
            Purpose = null!,
            ReaderClue = null!,
            Notes = null!,
        });
        var library = LibraryDocument.FromProject(project);
        library.SchemaVersion = 14;
        File.WriteAllText(path, JsonSerializer.Serialize(library));

        var migrated = new ProjectStorage(directory).ImportLibraryBackupAsync(path).GetAwaiter().GetResult();
        var loaded = migrated.ActiveProject;
        Assert(migrated.SchemaVersion == DocumentSchema.CurrentVersion && loaded.SchemaVersion == DocumentSchema.CurrentVersion,
            "v14 数据没有升级到当前版本");
        Assert(loaded.ActiveChapter.DetailedOutline is not null
            && !OutlinePlanningService.SummarizeChapter(loaded.ActiveChapter.DetailedOutline).HasContent,
            "旧章节没有补齐空的章节细纲");
        Assert(loaded.DeletedChapters.Single().Chapter.DetailedOutline is not null,
            "回收站章节没有补齐章节细纲");
        var foreshadowing = loaded.CreativePlan.Foreshadowing.Single();
        Assert(foreshadowing.Title == "旧钥匙" && foreshadowing.Purpose == string.Empty
            && foreshadowing.ReaderClue == string.Empty && foreshadowing.Notes == string.Empty,
            "旧伏笔没有补齐并规范化增强字段");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("AI 灵感响应解析为三个结构化方案", () =>
{
    var chapter = new Chapter { Id = "chapter", Title = "无灯之夜" };
    var request = new InspirationGenerationRequest(InspirationMode.Conflict, "让冲突升级", true, true, false);
    var config = new AiConfig { Provider = "DeepSeek", Model = "deepseek-v4-flash" };
    const string response = """
        [
          {"title":"封锁钟楼","content":"守夜人先封锁入口，迫使主角选择暴露秘密。","reason":"延续钟楼线索。","risk":"避免反派突然降智。"},
          {"title":"名字交易","content":"主角必须用一个重要名字交换进入钟楼的机会。","reason":"让设定转化为人物代价。","risk":"需要提前说明交易规则。"},
          {"title":"同伴遗忘","content":"同伴在关键时刻忘记主角，原有计划立即失效。","reason":"直接作用于人物关系。","risk":"避免重复使用失忆反转。"}
        ]
        """;

    var ideas = AiService.ParseInspirationResponse(response, config, chapter, request, ["person"]);
    Assert(ideas.Count == 3, "应解析三个灵感方案");
    Assert(ideas.Select(item => item.GenerationId).Distinct().Count() == 1, "同次生成应共享批次标识");
    Assert(ideas.All(item => item.ChapterId == "chapter" && item.Mode == InspirationMode.Conflict), "灵感关联信息不正确");
    Assert(ideas.All(item => item.Model == "deepseek-v4-flash"), "应记录来源模型");
});

Run("本地审校识别典型问题", () =>
{
    var issues = new ProofreadingService().Review("既使他飞快的跑出去，，也没有赶上。 ");
    Assert(issues.Count(issue => issue.Type == ReviewIssueType.Typo) == 2, "应识别错字和的/地问题");
    Assert(issues.Any(issue => issue.Type == ReviewIssueType.Punctuation), "应识别标点问题");
    var deDiIssue = issues.Single(issue => issue.Title == "“的 / 地”用法");
    Assert(deDiIssue.Excerpt == "的" && deDiIssue.Suggestion == "地", "的/地建议应是可直接应用的局部替换");
});

Run("本地审校完整定位混用和未闭合标点", () =>
{
    const string content = "甲,乙?丙。这里有”反向引号“，还有【未闭合书签。";
    var issues = new ProofreadingService().Review(content);
    var mixedPunctuation = issues.Where(issue => issue.Title == "中英文标点混用").ToList();
    Assert(mixedPunctuation.Count == 2, $"连续相邻的半角标点应全部识别，实际 {mixedPunctuation.Count} 个。");
    Assert(mixedPunctuation[0].Index == 1 && mixedPunctuation[1].Index == 3, "半角标点位置不准确。");

    var pairIssues = issues.Where(issue => issue.Title == "成对标点未闭合").ToList();
    Assert(pairIssues.Count == 3, $"反向引号和未闭合书签应精确报告三处，实际 {pairIssues.Count} 处。");
    Assert(pairIssues.All(issue => issue.Index >= 0 && issue.Excerpt.Length == 1), "成对标点建议应带有可定位的正文位置。");
    Assert(issues.Zip(issues.Skip(1), (left, right) => left.Index <= right.Index).All(value => value), "本地审校结果应按正文位置排列。");
});

Run("本地审校去除完全重复的建议", () =>
{
    var proofreader = new ProofreadingService();
    var duplicate = new ReviewIssue
    {
        Type = ReviewIssueType.Typo,
        Title = "重复建议",
        Message = "同一条建议",
        Suggestion = "即使",
        Excerpt = "既使",
        Index = 0,
    };
    var issues = proofreader.FilterIssues("既使", [duplicate, new ReviewIssue
    {
        Type = duplicate.Type,
        Title = duplicate.Title,
        Message = duplicate.Message,
        Suggestion = duplicate.Suggestion,
        Excerpt = duplicate.Excerpt,
        Index = duplicate.Index,
    }], new ProofreadingSettings());
    Assert(issues.Count == 1, "完全重复的审校建议应只显示一次。");
});

Run("一键替换全部可直接处理的错字", () =>
{
    const string content = "甲既使乙在次丙。";
    var issues = new List<ReviewIssue>
    {
        new() { Id = "first", Type = ReviewIssueType.Typo, Index = 1, Excerpt = "既使", Suggestion = "即使" },
        new() { Id = "second", Type = ReviewIssueType.Typo, Index = 4, Excerpt = "在次", Suggestion = "再次" },
        new() { Id = "style", Type = ReviewIssueType.Style, Index = 6, Excerpt = "丙", Suggestion = "调整表达" },
    };

    var result = ReviewBatchReplacementService.ReplaceTypos(content, issues);
    Assert(result.Content == "甲即使乙再次丙。", "应按原文位置替换全部错字");
    Assert(result.Replacements.Count == 2, "应替换两处错字");
    Assert(result.RemainingIssues.Count == 1 && result.RemainingIssues[0].Id == "style", "表达建议应继续保留");
    Assert(issues.Count == 3, "批量替换不应修改调用方的审校集合");
});

Run("只替换指定的审校建议", () =>
{
    const string content = "甲既使乙在次丙。";
    var issues = new List<ReviewIssue>
    {
        new() { Id = "first", Type = ReviewIssueType.Typo, Index = 1, Excerpt = "既使", Suggestion = "即使" },
        new() { Id = "second", Type = ReviewIssueType.Typo, Index = 4, Excerpt = "在次", Suggestion = "再次" },
    };

    var result = ReviewBatchReplacementService.ReplaceTypos(content, issues, ["second"]);
    Assert(result.Content == "甲既使乙再次丙。", "只应修改指定的错字");
    Assert(result.Replacements.Count == 1 && result.Replacements[0].IssueId == "second", "替换记录应对应指定建议");
    Assert(result.RemainingIssues.Count == 1 && result.RemainingIssues[0].Id == "first", "未选择的建议应继续保留");
});

Run("一键替换后校准其余建议位置", () =>
{
    const string content = "甲一没有乙问题丙";
    var issues = new List<ReviewIssue>
    {
        new() { Id = "insert", Type = ReviewIssueType.Typo, Index = 1, Excerpt = "一", Suggestion = "一只" },
        new() { Id = "kept", Type = ReviewIssueType.Style, Index = 5, Excerpt = "问题", Suggestion = "结合上下文调整" },
    };

    var result = ReviewBatchReplacementService.ReplaceTypos(content, issues);
    Assert(result.Content == "甲一只没有乙问题丙", "漏字建议应直接补全");
    Assert(result.RemainingIssues.Count == 1 && result.RemainingIssues[0].Index == 6, "后续建议位置应随正文变化校准");
});

Run("一键替换跳过失效和重叠建议", () =>
{
    const string content = "甲既使乙";
    var issues = new List<ReviewIssue>
    {
        new() { Id = "valid", Type = ReviewIssueType.Typo, Index = 1, Excerpt = "既使", Suggestion = "即使" },
        new() { Id = "duplicate", Type = ReviewIssueType.Typo, Index = 1, Excerpt = "既使", Suggestion = "即使" },
        new() { Id = "stale", Type = ReviewIssueType.Typo, Index = 0, Excerpt = "错", Suggestion = "对" },
        new() { Id = "unsafe", Type = ReviewIssueType.Typo, Index = 1, Excerpt = "既", Suggestion = "建议改为即" },
    };

    Assert(ReviewBatchReplacementService.CountApplicableTypos(content, issues) == 1, "重复范围只应计划一次替换");
    var result = ReviewBatchReplacementService.ReplaceTypos(content, issues);
    Assert(result.Content == "甲即使乙" && result.Replacements.Count == 1, "只应处理有效且不重叠的建议");
});

Run("AI 整句错字可收缩为局部差异", () =>
{
    var issue = new ReviewIssue
    {
        Type = ReviewIssueType.Typo,
        Source = "ai",
        Index = 10,
        Excerpt = "他在次回头看了一眼",
        Suggestion = "他再次回头看了一眼",
    };

    Assert(ReviewIssuePrecision.Normalize(issue), "整句错字范围应被校准");
    Assert(issue.Type == ReviewIssueType.Typo, "局部替换仍应保留错字类型");
    Assert(issue.Index == 11 && issue.Excerpt == "在" && issue.Suggestion == "再", "应只保留真正变化的文字");
});

Run("AI 漏字可定位到相邻字符", () =>
{
    var issue = new ReviewIssue
    {
        Type = ReviewIssueType.Typo,
        Source = "ai",
        Index = 20,
        Excerpt = "一没有邮差的手",
        Suggestion = "一只没有邮差的手",
    };

    Assert(ReviewIssuePrecision.Normalize(issue), "漏字范围应被校准");
    Assert(issue.Index == 20 && issue.Excerpt == "一" && issue.Suggestion == "一只", "漏字应落到插入位置旁的单字");
});

Run("AI 整句改写不会计为错字", () =>
{
    var issue = new ReviewIssue
    {
        Type = ReviewIssueType.Typo,
        Source = "ai",
        Index = 30,
        Excerpt = "一没有邮差的手把信推进来",
        Suggestion = "建议改为“一只没有主人的手把信推进来”或“一只苍白的手把信推进来”；请结合语境重写该句。",
    };

    Assert(ReviewIssuePrecision.Normalize(issue), "不规范的整句错字应被校准");
    Assert(issue.Type == ReviewIssueType.Style, "整句改写应降为表达建议，避免整句红色高亮");
});

Run("修改一条审校内容时保留其他建议", () =>
{
    var issues = new List<ReviewIssue>
    {
        new() { Id = "first", Index = 1, Excerpt = "错误", Title = "第一处" },
        new() { Id = "second", Index = 4, Excerpt = "问题", Title = "第二处" },
    };

    var removed = ReviewIssueTracker.RebaseAfterEdit(issues, "甲错误乙问题丙", "甲正确乙问题丙");
    Assert(removed == 1, "应只移除被修改覆盖的建议");
    Assert(issues.Count == 1 && issues[0].Id == "second", "未修改的建议应保留");
    Assert(issues[0].Index == 4, "等长修改不应改变后续建议位置");

    removed = ReviewIssueTracker.RebaseAfterEdit(issues, "甲正确乙问题丙", "新增甲正确乙问题丙");
    Assert(removed == 0, "在建议前插入文字不应移除建议");
    Assert(issues[0].Index == 6, "插入文字后应校准建议位置");
});

Run("撤销正文修改时恢复原审校结果", () =>
{
    var history = new ReviewUndoHistory();
    var originalIssues = new List<ReviewIssue>
    {
        new() { Id = "resolved", Index = 1, Excerpt = "错误", Title = "原审校建议", Source = "ai" },
        new() { Id = "kept", Index = 4, Excerpt = "问题", Title = "保留建议", Source = "ai" },
    };
    history.Remember("project", "chapter", "甲错误乙问题丙", true, originalIssues);

    var editedIssues = originalIssues.Select(issue => new ReviewIssue
    {
        Id = issue.Id,
        Index = issue.Index,
        Excerpt = issue.Excerpt,
        Title = issue.Title,
        Source = issue.Source,
    }).ToList();
    ReviewIssueTracker.RebaseAfterEdit(editedIssues, "甲错误乙问题丙", "甲正确乙问题丙");
    history.Remember("project", "chapter", "甲正确乙问题丙", true, editedIssues);

    Assert(history.TryRestore("project", "chapter", "甲错误乙问题丙", out var hasReview, out var restored), "应找到撤销前的审校快照");
    Assert(hasReview, "恢复后应保持已审校状态");
    Assert(restored.Count == 2 && restored.Any(issue => issue.Id == "resolved"), "撤销后应恢复被处理的审校建议");
    Assert(history.TryRestore("project", "chapter", "甲正确乙问题丙", out _, out var redone), "应找到重做后的审校快照");
    Assert(redone.Count == 1 && redone[0].Id == "kept", "重做后应恢复修改后的建议状态");

    restored[0].Title = "外部修改";
    history.TryRestore("project", "chapter", "甲错误乙问题丙", out _, out var restoredAgain);
    Assert(restoredAgain[0].Title == "原审校建议", "审校历史快照不应被外部修改污染");
});

Run("审校替换支持连续撤销且不覆盖手动编辑", () =>
{
    var history = new ReviewReplacementHistory();
    var firstIssues = new List<ReviewIssue>
    {
        new() { Id = "first", Type = ReviewIssueType.Typo, Index = 1, Excerpt = "错", Suggestion = "正" },
        new() { Id = "second", Type = ReviewIssueType.Typo, Index = 3, Excerpt = "误", Suggestion = "确" },
    };
    history.Remember("project", "chapter", "甲错乙误", "甲正乙误", firstIssues);
    history.Remember("project", "chapter", "甲正乙误", "甲正乙确", [firstIssues[1]]);

    Assert(history.CanUndo("project", "chapter", "甲正乙确"), "最新替换应可撤销");
    Assert(history.TryUndo("project", "chapter", "甲正乙确", out var firstRestore, out var firstRestoredIssues), "第一次撤销失败");
    Assert(firstRestore == "甲正乙误", "第一次撤销正文不正确");
    Assert(firstRestoredIssues.Count == 1 && firstRestoredIssues[0].Id == "second", "第一次撤销建议不正确");
    Assert(history.TryUndo("project", "chapter", firstRestore, out var secondRestore, out var secondRestoredIssues), "第二次撤销失败");
    Assert(secondRestore == "甲错乙误" && secondRestoredIssues.Count == 2, "第二次撤销未恢复初始状态");

    history.Remember("project", "chapter", "甲错乙误", "甲正乙误", firstIssues);
    Assert(!history.TryUndo("project", "chapter", "手动修改后的正文", out var untouched, out _), "不应覆盖手动修改后的正文");
    Assert(untouched == "手动修改后的正文", "拒绝撤销时应保持当前正文");
});

Run("项目可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var sample = ProjectDocument.CreateSample();
        storage.SaveProject(sample);
        var loaded = storage.LoadProjectAsync().GetAwaiter().GetResult();
        Assert(loaded.Title == sample.Title, "作品名不一致");
        Assert(loaded.Chapters.Count == 3, "章节数量不一致");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("旧项目自动迁移到书库", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var sample = ProjectDocument.CreateSample();
        storage.SaveProject(sample);
        var library = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(library.Projects.Count == 1, "旧项目应迁移为一部作品");
        Assert(library.ActiveProject.Title == sample.Title, "迁移后的作品名不一致");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("多本小说可保存并切换", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var first = ProjectDocument.CreateBlank("第一部");
        var second = ProjectDocument.CreateBlank("第二部");
        var library = new LibraryDocument { ActiveProjectId = second.Id, Projects = [first, second] };
        storage.SaveLibrary(library);
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(loaded.Projects.Count == 2, "应恢复两部作品");
        Assert(loaded.ActiveProject.Title == "第二部", "活动作品恢复不正确");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("作品主页资料可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("长夜来信");
        project.Profile = new NovelProfile
        {
            Author = "临川",
            Genre = "悬疑",
            SerializationStatus = "筹备中",
            Synopsis = "一封跨越十年的来信改变了整座小城。",
            Tags = ["群像", "推理"],
            TargetWordCount = 280000,
            CoverImageData = Convert.ToBase64String([1, 2, 3, 4]),
            CoverImageMimeType = "image/png",
        };
        storage.SaveLibrary(LibraryDocument.FromProject(project));

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject;
        Assert(loaded.Profile.Author == "临川" && loaded.Profile.Genre == "悬疑", "作者或题材未恢复");
        Assert(loaded.Profile.SerializationStatus == "筹备中" && loaded.Profile.TargetWordCount == 280000, "状态或目标字数未恢复");
        Assert(loaded.Profile.Tags.SequenceEqual(["群像", "推理"]), "作品标签未恢复");
        Assert(loaded.Profile.CoverImageData == project.Profile.CoverImageData, "封面数据未恢复");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("旧作品自动补齐主页资料", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "legacy-profile.json");
        File.WriteAllText(path, """
            {
              "title": "没有主页字段的作品",
              "activeChapterId": "legacy-chapter",
              "chapters": [
                { "id": "legacy-chapter", "title": "第一章", "content": "旧稿正文" }
              ]
            }
            """);

        var imported = new ProjectStorage(directory).ImportBackupAsync(path).GetAwaiter().GetResult();
        var profile = imported.Profile ?? throw new InvalidDataException("旧作品未补齐主页资料");
        Assert(profile.SerializationStatus == "连载中", "旧作品默认状态不正确");
        Assert(profile.Tags.Count == 0 && profile.CoverImageData.Length == 0, "旧作品主页默认值不正确");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("AI 灵感记录可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("灵感作品");
        project.Inspirations.Add(new InspirationItem
        {
            Id = "idea-1",
            GenerationId = "generation-1",
            Mode = InspirationMode.Character,
            Title = "拒绝求救",
            Content = "人物因为愧疚拒绝求救。",
            ChapterId = project.ActiveChapterId,
            KnowledgeEntryIds = ["person-1"],
            Provider = "DeepSeek",
            Model = "deepseek-v4-flash",
            IsFavorite = true,
            Status = InspirationStatus.Saved,
        });
        storage.SaveLibrary(LibraryDocument.FromProject(project));

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject.Inspirations;
        Assert(loaded.Count == 1 && loaded[0].Id == "idea-1", "灵感记录未从工作区恢复");
        Assert(loaded[0].IsFavorite && loaded[0].KnowledgeEntryIds.SequenceEqual(["person-1"]), "灵感元数据未完整恢复");
        Assert(File.Exists(Path.Combine(storage.WorkspaceDirectory, "projects", project.Id, "inspirations.json")), "工作区缺少独立灵感文件");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("旧版备份自动补齐数据版本", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "legacy.json");
        File.WriteAllText(path, """
            {
              "title": "旧版作品",
              "activeChapterId": "legacy-chapter",
              "chapters": [
                { "id": "legacy-chapter", "title": "第一章", "content": "旧稿正文" }
              ]
            }
            """);

        var imported = new ProjectStorage(directory).ImportBackupAsync(path).GetAwaiter().GetResult();
        Assert(imported.SchemaVersion == DocumentSchema.CurrentVersion, "旧版备份应升级到当前数据版本");
        Assert(imported.Title == "旧版作品", "旧版作品标题不一致");
        Assert(imported.Volumes.Count == 1, "旧版作品应自动创建默认分卷");
        Assert(imported.Volumes[0].Title == "第一卷", "默认分卷名称不正确");
        Assert(imported.Chapters.All(chapter => chapter.VolumeId == imported.Volumes[0].Id), "旧章节未迁移到默认分卷");
        Assert(imported.ActiveVolumeId == imported.Volumes[0].Id, "活动分卷未与活动章节同步");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("分卷可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("分卷作品");
        var secondVolume = new Volume { Title = "第二卷" };
        var secondChapter = new Chapter { Title = "远行", VolumeId = secondVolume.Id };
        project.Volumes.Add(secondVolume);
        project.Chapters.Add(secondChapter);
        project.ActiveVolumeId = secondVolume.Id;
        project.ActiveChapterId = secondChapter.Id;

        storage.SaveProject(project);
        var loaded = storage.LoadProjectAsync().GetAwaiter().GetResult();
        Assert(loaded.Volumes.Count == 2, "分卷数量未恢复");
        Assert(loaded.Volumes[1].Title == "第二卷", "分卷名称未恢复");
        Assert(loaded.ActiveVolumeId == secondVolume.Id, "活动分卷未恢复");
        Assert(loaded.ActiveChapter.VolumeId == secondVolume.Id, "章节归属未恢复");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("场景资料可保存并恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("场景作品");
        var chapter = project.ActiveChapter;
        chapter.Scenes.Add(new Scene
        {
            Id = "scene-tide-letter",
            Title = "雾中来信",
            PovCharacter = "林砚",
            Location = "旧港修复铺",
            StoryTime = "凌晨四点",
            Goal = "确认来信的寄件人",
            Conflict = "邮戳日期来自明天",
            Outcome = "决定前往旧港邮局",
            Notes = "控制信息揭示速度",
            Status = SceneStatus.Revising,
        });
        chapter.Scenes.Add(new Scene
        {
            Id = "scene-old-post-office",
            Title = "停摆的邮局",
            Status = SceneStatus.Planned,
        });

        storage.SaveLibrary(LibraryDocument.FromProject(project));
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        var scenes = loaded.ActiveProject.ActiveChapter.Scenes;
        Assert(scenes.Count == 2, "场景数量未恢复");
        Assert(scenes[0].Id == "scene-tide-letter" && scenes[1].Id == "scene-old-post-office", "场景顺序未恢复");
        Assert(scenes[0].Title == "雾中来信", "场景标题未恢复");
        Assert(scenes[0].PovCharacter == "林砚" && scenes[0].Location == "旧港修复铺", "场景人物或地点未恢复");
        Assert(scenes[0].StoryTime == "凌晨四点", "场景故事时间未恢复");
        Assert(scenes[0].Goal == "确认来信的寄件人" && scenes[0].Conflict == "邮戳日期来自明天", "场景目标或冲突未恢复");
        Assert(scenes[0].Outcome == "决定前往旧港邮局" && scenes[0].Notes == "控制信息揭示速度", "场景结果或备注未恢复");
        Assert(scenes[0].Status == SceneStatus.Revising, "场景状态未恢复");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("旧章节自动迁移空场景列表", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "legacy-scenes.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": 10,
              "title": "旧场景作品",
              "activeChapterId": "legacy-chapter",
              "chapters": [
                { "id": "legacy-chapter", "title": "旧章节", "content": "旧正文" }
              ]
            }
            """);

        var imported = new ProjectStorage(directory).ImportBackupAsync(path).GetAwaiter().GetResult();
        Assert(imported.SchemaVersion == DocumentSchema.CurrentVersion, "旧场景数据版本未迁移");
        var migratedScenes = imported.ActiveChapter.Scenes
            ?? throw new InvalidOperationException("旧章节未补齐场景列表");
        Assert(migratedScenes.Count == 0, "旧章节应迁移为空场景列表");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("场景规划支持新增编辑复制排序拆分合并跨章和删除", () =>
{
    var project = ProjectDocument.CreateBlank("场景操作");
    var firstChapter = project.ActiveChapter;
    var secondChapter = new Chapter { Title = "第二章", VolumeId = project.ActiveVolumeId };
    project.Chapters.Add(secondChapter);
    var firstScene = new Scene
    {
        Id = "scene-first",
        Title = "收到来信",
        PovCharacter = "林砚",
        Location = "修复铺",
        Status = SceneStatus.Draft,
    };
    var secondScene = new Scene { Id = "scene-second", Title = "检查邮戳" };
    var targetScene = new Scene { Id = "scene-target", Title = "进入邮局" };

    Assert(ScenePlanningService.Add(project, firstChapter.Id, firstScene), "场景新增失败");
    Assert(ScenePlanningService.Add(project, firstChapter.Id, secondScene), "第二个场景新增失败");
    Assert(ScenePlanningService.Add(project, secondChapter.Id, targetScene), "跨章节目标场景新增失败");
    Assert(!ScenePlanningService.Add(project, secondChapter.Id, firstScene), "重复场景标识不应被再次新增");

    var duplicate = ScenePlanningService.Duplicate(project, firstScene.Id)
        ?? throw new InvalidOperationException("场景复制失败");
    Assert(duplicate.Id != firstScene.Id && duplicate.Title == "收到来信（副本）", "场景副本标识或标题不正确");
    Assert(duplicate.PovCharacter == "林砚" && duplicate.Location == "修复铺" && duplicate.Status == SceneStatus.Draft, "场景副本丢失资料");
    Assert(firstChapter.Scenes.Select(scene => scene.Id).SequenceEqual([firstScene.Id, duplicate.Id, secondScene.Id]), "场景副本没有插入原场景之后");

    Assert(ScenePlanningService.MoveBy(project, duplicate.Id, 1), "同章场景下移失败");
    Assert(firstChapter.Scenes.Select(scene => scene.Id).SequenceEqual([firstScene.Id, secondScene.Id, duplicate.Id]), "同章场景排序结果不正确");

    var edited = new Scene { Id = "temporary-id", Title = "收到明日来信", Status = SceneStatus.Revising };
    Assert(ScenePlanningService.Replace(project, firstScene.Id, firstChapter.Id, edited), "场景编辑失败");
    Assert(firstChapter.Scenes[0].Id == firstScene.Id && firstChapter.Scenes[0].Title == "收到明日来信", "场景编辑没有保留标识或位置");

    Assert(ScenePlanningService.MoveBefore(project, firstScene.Id, targetScene.Id), "跨章节拖动失败");
    Assert(secondChapter.Scenes.Select(scene => scene.Id).SequenceEqual([firstScene.Id, targetScene.Id]), "跨章节拖动顺序不正确");
    Assert(ScenePlanningService.MoveToEnd(project, secondScene.Id, secondChapter.Id), "场景移至章节末尾失败");
    Assert(secondChapter.Scenes[^1].Id == secondScene.Id, "场景没有移动到目标章节末尾");

    var continuation = new Scene
    {
        Id = "scene-continuation",
        Title = "追查回信",
        Location = "旧港邮局",
        Goal = "确认寄信时间",
        Outcome = "找到储物柜编号",
        Notes = "保留潮声",
        Status = SceneStatus.Done,
    };
    Assert(ScenePlanningService.Split(project, firstScene.Id, secondChapter.Id, continuation), "场景拆分失败");
    Assert(secondChapter.Scenes[1].Id == continuation.Id, "拆分出的场景没有插入原场景之后");
    var merged = ScenePlanningService.MergeWithNext(project, firstScene.Id);
    Assert(merged is not null && ScenePlanningService.Find(project, continuation.Id) is null, "场景合并没有移除后半场景");
    Assert(merged!.Location == "旧港邮局" && merged.Goal == "确认寄信时间" && merged.Outcome == "找到储物柜编号", "场景合并丢失结构资料");
    Assert(merged.Status == SceneStatus.Revising && merged.Notes.Contains("追查回信", StringComparison.Ordinal), "场景合并状态或来源说明不正确");

    Assert(ScenePlanningService.Delete(project, duplicate.Id), "场景删除失败");
    Assert(ScenePlanningService.Find(project, duplicate.Id) is null, "已删除场景仍能被找到");
});

Run("纯文本按分卷顺序导出", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var firstVolume = new Volume { Title = "上卷" };
        var secondVolume = new Volume { Title = "下卷" };
        var project = new ProjectDocument
        {
            Title = "导出测试",
            Volumes = [firstVolume, secondVolume],
            Chapters =
            [
                new Chapter { Title = "后章", Content = "乙", VolumeId = secondVolume.Id },
                new Chapter { Title = "前章", Content = "甲", VolumeId = firstVolume.Id },
            ],
        };
        var path = Path.Combine(directory, "export.txt");
        ProjectStorage.ExportPlainTextAsync(project, path).GetAwaiter().GetResult();
        var text = File.ReadAllText(path);
        Assert(text.Contains("上卷") && text.Contains("下卷"), "导出内容缺少分卷标题");
        Assert(text.IndexOf("上卷", StringComparison.Ordinal) < text.IndexOf("前章", StringComparison.Ordinal), "上卷标题顺序不正确");
        Assert(text.IndexOf("前章", StringComparison.Ordinal) < text.IndexOf("下卷", StringComparison.Ordinal), "分卷导出顺序不正确");
        Assert(text.IndexOf("下卷", StringComparison.Ordinal) < text.IndexOf("后章", StringComparison.Ordinal), "下卷标题顺序不正确");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("未来版本备份会被拒绝", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "future.json");
        File.WriteAllText(path, $$"""
            {
              "schemaVersion": {{DocumentSchema.CurrentVersion + 1}},
              "title": "未来作品",
              "activeChapterId": "future-chapter",
              "chapters": [
                { "id": "future-chapter", "title": "第一章", "content": "未来正文" }
              ]
            }
            """);

        try
        {
            _ = new ProjectStorage(directory).ImportBackupAsync(path).GetAwaiter().GetResult();
            throw new InvalidOperationException("未来版本备份不应被打开");
        }
        catch (InvalidDataException)
        {
        }
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("旧书库迁移后包含空回收站", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var storage = new ProjectStorage(directory);
        File.WriteAllText(storage.LibraryFilePath, """
            {
              "schemaVersion": 2,
              "activeProjectId": "legacy-project",
              "projects": [{
                "schemaVersion": 2,
                "id": "legacy-project",
                "title": "旧书库",
                "activeChapterId": "legacy-chapter",
                "chapters": [{ "id": "legacy-chapter", "title": "第一章", "content": "旧稿" }]
              }]
            }
            """);
        var library = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(library.SchemaVersion == DocumentSchema.CurrentVersion, "书库版本未迁移");
        Assert(library.ActiveProject.DeletedChapters.Count == 0, "旧书库应初始化空回收站");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("章节进入回收站后可按原位置恢复", () =>
{
    var project = ProjectDocument.CreateSample();
    var chapter = project.Chapters[1];
    project.ReviewByChapter[chapter.Id] = [new ReviewIssue { Title = "测试问题" }];
    var deleted = RecycleBinService.MoveChapter(project, chapter.Id);
    Assert(project.Chapters.Count == 2, "删除后章节数量不正确");
    Assert(project.DeletedChapters.Count == 1, "章节未进入回收站");
    Assert(!project.ReviewByChapter.ContainsKey(chapter.Id), "删除章节的审校结果未移除");
    Assert(deleted.ReviewIssues.Count == 1 && deleted.ReviewIssues[0].Title == "测试问题",
        "回收站没有保留章节的审校结果");

    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        storage.SaveLibrary(LibraryDocument.FromProject(project));
        var loadedProject = storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject;
        var persistedEntry = loadedProject.DeletedChapters.Single();
        Assert(persistedEntry.ReviewIssues.Single().Title == "测试问题",
            "重新启动后没有保留回收站中的审校结果");

        var restored = RecycleBinService.RestoreChapter(loadedProject, persistedEntry.Id);
        Assert(loadedProject.Chapters.Count == 3, "恢复后章节数量不正确");
        Assert(loadedProject.Chapters[1].Id == restored.Id, "章节没有恢复到原位置");
        Assert(restored.Content == chapter.Content, "恢复后的正文不一致");
        Assert(loadedProject.ReviewByChapter[restored.Id].Single().Title == "测试问题",
            "恢复章节时没有恢复审校结果");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("全书搜索替换覆盖标题正文和备注", () =>
{
    var project = ProjectDocument.CreateBlank("检索测试");
    project.Chapters[0].Title = "雾中来信";
    project.Chapters[0].Content = "雾里有一封信，雾里还有灯。";
    project.Chapters[0].Note = "保持雾的压迫感";
    project.ReviewByChapter[project.Chapters[0].Id] = [new ReviewIssue { Title = "旧审校" }];

    var matches = ProjectSearchService.Search(project, "雾");
    Assert(matches.Count == 4, $"搜索结果数量不正确：{matches.Count}");
    var result = ProjectSearchService.ReplaceAll(project, "雾", "雨");
    Assert(result.ReplacementCount == 4, $"替换数量不正确：{result.ReplacementCount}");
    Assert(project.Chapters[0].Content == "雨里有一封信，雨里还有灯。", "正文替换结果不正确");
    Assert(!project.ReviewByChapter.ContainsKey(project.Chapters[0].Id), "替换后应移除失效的审校定位");
});

Run("自动版本备份支持轮换和恢复", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.CreateSample();
        var backups = new LibraryBackupService(storage, retentionCount: 3, minimumInterval: TimeSpan.Zero);
        for (var index = 1; index <= 5; index++)
        {
            library.ActiveProject.Title = $"版本 {index}";
            _ = backups.CreateAsync(library, "test", force: true).GetAwaiter().GetResult();
        }

        var versions = backups.ListBackups();
        Assert(versions.Count == 3, $"应只保留 3 个版本，实际为 {versions.Count}");
        library.ActiveProject.Title = "损坏版本";
        storage.SaveLibrary(library);
        var restored = backups.RestoreAsync(versions[0]).GetAwaiter().GetResult();
        Assert(restored.ActiveProject.Title == "版本 5", "没有恢复到最新版本");
        Assert(storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject.Title == "版本 5", "恢复结果未写回书库");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("同步前安全版本恢复原书库身份", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var localDirectory = Path.Combine(root, "local");
    var peerDirectory = Path.Combine(root, "peer");
    var remoteDirectory = Path.Combine(root, "remote");
    try
    {
        var localStorage = new ProjectStorage(localDirectory);
        var localLibrary = LibraryDocument.FromProject(ProjectDocument.CreateBlank("本机书库"));
        localLibrary.ActiveProject.ActiveChapter.Content = "本机早期原稿";
        localStorage.SaveLibrary(localLibrary);
        CopyDirectory(localStorage.WorkspaceDirectory, Path.Combine(peerDirectory, "Workspace"));
        var peerSnapshot = new WorkspaceSyncService(new ProjectStorage(peerDirectory))
            .CreateSnapshotAsync().GetAwaiter().GetResult();

        localLibrary.ActiveProject.ActiveChapter.Content = "本机原稿";
        localStorage.SaveLibrary(localLibrary);
        var localSync = new WorkspaceSyncService(localStorage);
        var original = localSync.CreateSnapshotAsync().GetAwaiter().GetResult();
        var backups = new LibraryBackupService(
            localStorage, retentionCount: 3, minimumInterval: TimeSpan.Zero);
        var backup = backups.CreateAsync(
            localLibrary, "before-sync", force: true).GetAwaiter().GetResult();
        Assert(backup is not null, "同步前安全版本没有创建。");

        var remoteStorage = new ProjectStorage(remoteDirectory);
        var remoteLibrary = LibraryDocument.FromProject(ProjectDocument.CreateBlank("远端书库"));
        remoteLibrary.ActiveProject.ActiveChapter.Content = "远端原稿";
        remoteStorage.SaveLibrary(remoteLibrary);
        var remote = new WorkspaceSyncService(remoteStorage)
            .CreateSnapshotAsync().GetAwaiter().GetResult();

        var adopted = localSync.ApplySnapshotAsync(
            remote, adoptDifferentWorkspace: true).GetAwaiter().GetResult();
        Assert(adopted.Outcome == WorkspaceSyncOutcome.WorkspaceAdopted,
            "不同书库没有被明确接管。");
        Assert(localSync.CreateSnapshotAsync().GetAwaiter().GetResult().WorkspaceId == remote.WorkspaceId,
            "接管后没有切换到远端书库身份。");

        var restored = backups.RestoreAsync(backup!).GetAwaiter().GetResult();
        var restoredSnapshot = localSync.CreateSnapshotAsync().GetAwaiter().GetResult();
        Assert(restored.ActiveProject.Title == "本机书库"
               && restored.ActiveProject.ActiveChapter.Content == "本机原稿",
            "安全版本没有恢复本机书稿。");
        Assert(restoredSnapshot.WorkspaceId == original.WorkspaceId,
            "安全版本没有恢复原书库身份。");
        Assert(restoredSnapshot.ContentHash == original.ContentHash,
            "恢复后的书库内容没有回到原修订。");
        Assert(restoredSnapshot.RevisionContentHashes.SequenceEqual(original.RevisionContentHashes),
            "安全版本没有恢复完整修订链。");
        Assert(localSync.InspectSnapshotAsync(peerSnapshot).GetAwaiter().GetResult().Prediction
               == WorkspaceSyncPrediction.LocalAhead,
            "恢复后无法识别仍停留在父修订的同书库设备。");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("旧版安全版本可恢复为单点修订基线", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("旧版安全版本"));
        library.ActiveProject.ActiveChapter.Content = "第一版正文";
        storage.SaveLibrary(library);
        library.ActiveProject.ActiveChapter.Content = "第二版正文";
        storage.SaveLibrary(library);

        var sync = new WorkspaceSyncService(storage);
        var expected = sync.CreateSnapshotAsync().GetAwaiter().GetResult();
        var backups = new LibraryBackupService(
            storage, retentionCount: 3, minimumInterval: TimeSpan.Zero);
        var backup = backups.CreateAsync(
            library, "legacy-v1", force: true).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException("旧版兼容测试没有创建安全版本。");

        var document = JsonNode.Parse(File.ReadAllText(backup.Path))?.AsObject()
            ?? throw new InvalidDataException("安全版本 JSON 无效。");
        document["BackupFormatVersion"] = 1;
        document.Remove("Revisions");
        File.WriteAllText(
            backup.Path,
            document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        library.ActiveProject.ActiveChapter.Content = "恢复前的新正文";
        storage.SaveLibrary(library);
        var restored = backups.RestoreAsync(backup).GetAwaiter().GetResult();
        var restoredSnapshot = sync.CreateSnapshotAsync().GetAwaiter().GetResult();

        Assert(restored.ActiveProject.ActiveChapter.Content == "第二版正文",
            "旧版安全版本没有恢复正文。");
        Assert(restoredSnapshot.WorkspaceId == expected.WorkspaceId
               && restoredSnapshot.RevisionId == expected.RevisionId,
            "旧版安全版本没有恢复原书库和 head 身份。");
        Assert(restoredSnapshot.ParentRevisionId.Length == 0
               && restoredSnapshot.RevisionContentHashes.Count == 1,
            "缺少修订链的旧版安全版本没有恢复为单点基线。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("安全版本拒绝映射到同一路径的修订标识", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("修订路径校验"));
        storage.SaveLibrary(library);
        library.ActiveProject.ActiveChapter.Content = "第二个修订";
        storage.SaveLibrary(library);
        var backups = new LibraryBackupService(
            storage, retentionCount: 3, minimumInterval: TimeSpan.Zero);
        var backup = backups.CreateAsync(
            library, "revision-path", force: true).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException("修订路径测试没有创建安全版本。");

        var document = JsonNode.Parse(File.ReadAllText(backup.Path))?.AsObject()
            ?? throw new InvalidDataException("安全版本 JSON 无效。");
        var head = document["Head"]?.AsObject()
            ?? throw new InvalidDataException("安全版本缺少 head。");
        var revisions = document["Revisions"]?.AsArray()
            ?? throw new InvalidDataException("安全版本缺少修订链。");
        var first = revisions[0]?.AsObject()
            ?? throw new InvalidDataException("安全版本缺少 head 修订。");
        var second = revisions[1]?.AsObject()
            ?? throw new InvalidDataException("安全版本缺少父修订。");
        head["RevisionId"] = "case-collision";
        head["ParentRevisionId"] = "CASE-COLLISION";
        first["RevisionId"] = "case-collision";
        first["ParentRevisionId"] = "CASE-COLLISION";
        second["RevisionId"] = "CASE-COLLISION";
        second["ParentRevisionId"] = string.Empty;
        File.WriteAllText(
            backup.Path,
            document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var rejected = false;
        try { _ = backups.RestoreAsync(backup).GetAwaiter().GetResult(); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "大小写冲突的修订文件路径被安全版本恢复接受。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("恢复最旧版本时先保留目标并创建安全版本", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("版本 1"));
        storage.SaveLibrary(library);
        var backups = new LibraryBackupService(
            storage, retentionCount: 3, minimumInterval: TimeSpan.Zero);
        for (var index = 1; index <= 3; index++)
        {
            library.ActiveProject.Title = $"版本 {index}";
            storage.SaveLibrary(library);
            _ = backups.CreateAsync(library, "test", force: true).GetAwaiter().GetResult();
        }

        var oldest = backups.ListBackups().Last();
        library.ActiveProject.Title = "恢复前当前版本";
        storage.SaveLibrary(library);
        var restored = backups.RestoreWithSafetyBackupAsync(
            oldest,
            library).GetAwaiter().GetResult();

        Assert(restored.ActiveProject.Title == "版本 1", "没有恢复到选中的最旧版本。");
        Assert(File.Exists(oldest.Path), "创建恢复前安全版本时删除了选中的目标版本。");
        Assert(backups.ListBackups().Any(item => item.Reason == "before-restore"),
            "恢复前没有创建新的安全版本。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("原子导出在异常和取消后清理临时文件", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("临时文件清理"));
        var blockedTarget = Path.Combine(directory, "blocked-target.json");
        Directory.CreateDirectory(blockedTarget);

        var failed = false;
        try { storage.ExportLibraryBackupAsync(library, blockedTarget).GetAwaiter().GetResult(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
        Assert(failed, "目录目标没有触发原子导出失败。");
        Assert(!Directory.EnumerateFiles(
                directory, "blocked-target.json.*.tmp", SearchOption.TopDirectoryOnly).Any(),
            "原子导出异常后遗留了临时文件。");

        var cancelledTarget = Path.Combine(directory, "cancelled.json");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = false;
        try
        {
            storage.ExportLibraryBackupAsync(
                library, cancelledTarget, cancellation.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        Assert(cancelled, "原子导出没有传播用户取消。");
        Assert(!File.Exists(cancelledTarget)
               && !Directory.EnumerateFiles(
                   directory, "cancelled.json.*.tmp", SearchOption.TopDirectoryOnly).Any(),
            "原子导出取消后遗留了目标或临时文件。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Workspace stores projects as independently writable files", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var first = ProjectDocument.CreateBlank("First project");
        var second = ProjectDocument.CreateBlank("Second project");
        second.Chapters.Add(new Chapter { Title = "Second chapter", VolumeId = second.Volumes[0].Id, Content = "body" });
        second.ReviewByChapter[second.Chapters[0].Id] = [new ReviewIssue { Title = "review", Source = "ai" }];
        var recycled = RecycleBinService.MoveChapter(second, second.Chapters[1].Id);
        var library = new LibraryDocument { ActiveProjectId = second.Id, Projects = [first, second] };

        storage.SaveLibrary(library);
        Assert(File.Exists(storage.WorkspaceManifestPath), "Workspace manifest was not created.");
        Assert(!File.Exists(storage.LibraryFilePath), "A new workspace should not create a legacy monolithic library.");
        Assert(File.Exists(Path.Combine(storage.WorkspaceDirectory, "projects", second.Id, "project.json")), "Project metadata is missing.");
        Assert(File.Exists(Path.Combine(storage.WorkspaceDirectory, "projects", second.Id, "chapters", second.Chapters[0].Id + ".json")), "Chapter file is missing.");
        Assert(File.Exists(Path.Combine(storage.WorkspaceDirectory, "projects", second.Id, "reviews", second.Chapters[0].Id + ".json")), "Review file is missing.");
        Assert(File.Exists(Path.Combine(storage.WorkspaceDirectory, "projects", second.Id, "recycle", recycled.Id + ".json")), "Recycle file is missing.");

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(loaded.Projects.Count == 2 && loaded.ActiveProject.Id == second.Id, "Workspace project selection did not round-trip.");
        Assert(loaded.ActiveProject.ReviewByChapter[second.Chapters[0].Id].Count == 1, "Workspace reviews did not round-trip.");
        Assert(loaded.ActiveProject.DeletedChapters.Count == 1, "Workspace recycle bin did not round-trip.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Workspace does not rewrite unchanged chapters", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("Incremental save");
        project.Chapters.Add(new Chapter { Title = "Changed", VolumeId = project.Volumes[0].Id, Content = "before" });
        var library = LibraryDocument.FromProject(project);
        storage.SaveLibrary(library);

        var unchangedPath = Path.Combine(storage.WorkspaceDirectory, "projects", project.Id, "chapters", project.Chapters[0].Id + ".json");
        var marker = new DateTime(2004, 5, 6, 7, 8, 10, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(unchangedPath, marker);
        var timestampBefore = File.GetLastWriteTimeUtc(unchangedPath);

        project.Chapters[1].Content = "after";
        storage.SaveLibrary(library);
        Assert(File.GetLastWriteTimeUtc(unchangedPath) == timestampBefore, "An unchanged chapter was rewritten.");
        Assert(storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject.Chapters[1].Content == "after", "The changed chapter was not saved.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("同一规范化目录的多个存储实例串行提交", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var firstStorage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("并发基线");
        for (var index = 1; index <= 10; index++)
        {
            project.Chapters.Add(new Chapter
            {
                Title = $"章节 {index}",
                VolumeId = project.Volumes[0].Id,
                Content = "baseline",
            });
        }
        firstStorage.SaveLibrary(LibraryDocument.FromProject(project));

        var secondStorage = new ProjectStorage(Path.Combine(directory, "."));
        var firstLibrary = firstStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        var secondLibrary = secondStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        firstLibrary.ActiveProject.Title = "写入方 A";
        secondLibrary.ActiveProject.Title = "写入方 B";
        for (var index = 0; index < firstLibrary.ActiveProject.Chapters.Count; index++)
        {
            firstLibrary.ActiveProject.Chapters[index].Content =
                $"A-{index}:" + new string('A', 64 * 1024);
            secondLibrary.ActiveProject.Chapters[index].Content =
                $"B-{index}:" + new string('B', 64 * 1024);
        }

        using var ready = new CountdownEvent(2);
        using var start = new ManualResetEventSlim(false);
        var firstSave = Task.Run(async () =>
        {
            ready.Signal();
            start.Wait();
            await firstStorage.SaveLibraryAsync(firstLibrary);
        });
        var secondSave = Task.Run(async () =>
        {
            ready.Signal();
            start.Wait();
            await secondStorage.SaveLibraryAsync(secondLibrary);
        });
        ready.Wait();
        start.Set();
        Task.WhenAll(firstSave, secondSave).GetAwaiter().GetResult();

        var loaded = firstStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        var expectedPrefix = loaded.ActiveProject.Title == "写入方 A" ? "A-" : "B-";
        Assert(loaded.ActiveProject.Title is "写入方 A" or "写入方 B",
            "跨实例并发保存产生了未知书库状态。");
        Assert(loaded.ActiveProject.Chapters.Select((chapter, index) => (chapter, index))
                .All(item => item.chapter.Content.StartsWith(
                    $"{expectedPrefix}{item.index}:", StringComparison.Ordinal)),
            "跨实例并发保存混合了两个事务的章节。");
        Assert(!Directory.Exists(firstStorage.WorkspaceDirectory + ".transaction"),
            "跨实例并发保存后残留活动事务目录。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Workspace rolls back an interrupted multi-file commit", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Transactional save"));
        library.ActiveProject.ActiveChapter.Content = "stable chapter";
        storage.SaveLibrary(library);

        var chapterPath = Path.Combine(
            storage.WorkspaceDirectory,
            "projects",
            library.ActiveProject.Id,
            "chapters",
            library.ActiveProject.ActiveChapter.Id + ".json");
        var chapterRelativePath = Path.GetRelativePath(storage.WorkspaceDirectory, chapterPath);
        var uncommittedRelativePath = Path.Combine(
            "projects", library.ActiveProject.Id, "chapters", "uncommitted.json");
        var uncommittedPath = Path.Combine(storage.WorkspaceDirectory, uncommittedRelativePath);
        var transactionRoot = storage.WorkspaceDirectory + ".transaction";
        var chapterBackupPath = Path.Combine(transactionRoot, "files", chapterRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(chapterBackupPath)!);
        File.Copy(chapterPath, chapterBackupPath);
        File.WriteAllText(
            Path.Combine(transactionRoot, "journal.json"),
            JsonSerializer.Serialize(new
            {
                Entries = new[]
                {
                    new { RelativePath = chapterRelativePath, Existed = true },
                    new { RelativePath = uncommittedRelativePath, Existed = false },
                },
            }));

        File.WriteAllText(chapterPath, "{\"Id\":\"partially-written\"}");
        Directory.CreateDirectory(Path.GetDirectoryName(uncommittedPath)!);
        File.WriteAllText(uncommittedPath, "partial new file");

        var recovered = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(recovered.ActiveProject.ActiveChapter.Content == "stable chapter",
            "启动恢复没有回滚已覆盖的章节。");
        Assert(!File.Exists(uncommittedPath), "启动恢复没有移除未提交的新文件。");
        Assert(!Directory.Exists(transactionRoot), "完成回滚后仍残留事务目录。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Workspace never rolls back a committed transaction during cleanup", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Committed save"));
        library.ActiveProject.ActiveChapter.Content = "old content";
        storage.SaveLibrary(library);
        var chapterPath = Path.Combine(
            storage.WorkspaceDirectory,
            "projects",
            library.ActiveProject.Id,
            "chapters",
            library.ActiveProject.ActiveChapter.Id + ".json");
        var chapterRelativePath = Path.GetRelativePath(storage.WorkspaceDirectory, chapterPath);
        var oldChapter = File.ReadAllBytes(chapterPath);

        library.ActiveProject.ActiveChapter.Content = "committed content";
        storage.SaveLibrary(library);
        var transactionRoot = storage.WorkspaceDirectory + ".transaction";
        var backupPath = Path.Combine(transactionRoot, "files", chapterRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
        File.WriteAllBytes(backupPath, oldChapter);
        File.WriteAllText(
            Path.Combine(transactionRoot, "journal.json"),
            JsonSerializer.Serialize(new
            {
                Entries = new[]
                {
                    new { RelativePath = chapterRelativePath, Existed = true },
                },
            }));
        File.WriteAllText(Path.Combine(transactionRoot, "committed"), "committed");

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(loaded.ActiveProject.ActiveChapter.Content == "committed content",
            "清理残留导致已提交保存被错误回滚。");
        Assert(!Directory.Exists(transactionRoot), "已提交事务没有退出固定恢复路径。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Workspace rejects content that no longer matches its revision", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Hash validation"));
        library.ActiveProject.ActiveChapter.Content = "recorded content";
        storage.SaveLibrary(library);

        var chapterPath = Path.Combine(
            storage.WorkspaceDirectory,
            "projects",
            library.ActiveProject.Id,
            "chapters",
            library.ActiveProject.ActiveChapter.Id + ".json");
        var chapter = JsonNode.Parse(File.ReadAllText(chapterPath))?.AsObject()
            ?? throw new InvalidDataException("测试章节 JSON 无效。");
        chapter[nameof(Chapter.Content)] = "unrecorded content";
        File.WriteAllText(
            chapterPath,
            chapter.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var rejected = false;
        try { _ = storage.LoadLibraryAsync().GetAwaiter().GetResult(); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "修订哈希不匹配的工作区被当成正常书库载入。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Format 1 workspace migrates to a verified format 2 revision", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Legacy workspace"));
        library.ActiveProject.ActiveChapter.Content = "content recorded by the old writer";
        storage.SaveLibrary(library);

        var manifest = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject()
            ?? throw new InvalidDataException("测试工作区清单 JSON 无效。");
        var workspaceId = manifest["WorkspaceId"]?.GetValue<string>() ?? string.Empty;
        var oldHeadId = manifest["HeadRevisionId"]?.GetValue<string>() ?? string.Empty;
        var oldRevisionPath = Path.Combine(storage.WorkspaceDirectory, "changes", oldHeadId + ".json");
        var oldRevisionBytes = File.ReadAllBytes(oldRevisionPath);
        manifest["FormatVersion"] = 1;
        File.WriteAllText(
            storage.WorkspaceManifestPath,
            manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var chapterPath = Path.Combine(
            storage.WorkspaceDirectory,
            "projects",
            library.ActiveProject.Id,
            "chapters",
            library.ActiveProject.ActiveChapter.Id + ".json");
        var chapter = JsonNode.Parse(File.ReadAllText(chapterPath))?.AsObject()
            ?? throw new InvalidDataException("测试章节 JSON 无效。");
        chapter[nameof(Chapter.Content)] = "legacy content with an obsolete hash";
        File.WriteAllText(
            chapterPath,
            chapter.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var migrated = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(migrated.ActiveProject.ActiveChapter.Content == "legacy content with an obsolete hash",
            "Format 1 迁移丢失了旧工作区正文。");

        var upgradedManifest = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject()
            ?? throw new InvalidDataException("迁移后的工作区清单 JSON 无效。");
        var newHeadId = upgradedManifest["HeadRevisionId"]?.GetValue<string>() ?? string.Empty;
        Assert(upgradedManifest["FormatVersion"]?.GetValue<int>() == 2,
            "Format 1 工作区没有升级到 format 2。");
        Assert(upgradedManifest["WorkspaceId"]?.GetValue<string>() == workspaceId,
            "工作区格式迁移改变了同步身份。");
        Assert(newHeadId.Length > 0 && newHeadId != oldHeadId,
            "工作区格式迁移没有生成新的受校验修订。");
        Assert(File.Exists(oldRevisionPath) && File.ReadAllBytes(oldRevisionPath).SequenceEqual(oldRevisionBytes),
            "工作区格式迁移修改或删除了旧修订。");

        var newHead = JsonNode.Parse(File.ReadAllText(Path.Combine(
            storage.WorkspaceDirectory, "changes", newHeadId + ".json")))?.AsObject()
            ?? throw new InvalidDataException("迁移后的工作区修订 JSON 无效。");
        Assert(newHead["ParentRevisionId"]?.GetValue<string>() == oldHeadId,
            "迁移修订没有保留旧 head 作为父节点。");

        var reloaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(reloaded.ActiveProject.ActiveChapter.Content == migrated.ActiveProject.ActiveChapter.Content,
            "Format 2 工作区无法通过第二次严格加载。");
        var reloadedManifest = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject();
        Assert(reloadedManifest?["HeadRevisionId"]?.GetValue<string>() == newHeadId,
            "第二次严格加载意外生成了额外修订。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Format 2 missing compatibility files cannot bypass hash validation", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Strict workspace"));
        library.ActiveProject.ActiveChapter.Content = "recorded content";
        storage.SaveLibrary(library);

        File.Delete(Path.Combine(storage.WorkspaceDirectory, "ai-tasks.json"));
        var chapterPath = Path.Combine(
            storage.WorkspaceDirectory,
            "projects",
            library.ActiveProject.Id,
            "chapters",
            library.ActiveProject.ActiveChapter.Id + ".json");
        var chapter = JsonNode.Parse(File.ReadAllText(chapterPath))?.AsObject()
            ?? throw new InvalidDataException("测试章节 JSON 无效。");
        chapter[nameof(Chapter.Content)] = "unrecorded content";
        File.WriteAllText(
            chapterPath,
            chapter.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var rejected = false;
        try { _ = storage.LoadLibraryAsync().GetAwaiter().GetResult(); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Format 2 工作区通过删除兼容文件绕过了修订哈希校验。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Format 2 repairs hash-equivalent compatibility files without advancing head", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        storage.SaveLibrary(LibraryDocument.FromProject(ProjectDocument.CreateBlank("Repair defaults")));
        var before = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject()
            ?? throw new InvalidDataException("测试工作区清单 JSON 无效。");
        var headId = before["HeadRevisionId"]?.GetValue<string>() ?? string.Empty;
        var tasksPath = Path.Combine(storage.WorkspaceDirectory, "ai-tasks.json");
        File.Delete(tasksPath);

        _ = storage.LoadLibraryAsync().GetAwaiter().GetResult();

        var after = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject()
            ?? throw new InvalidDataException("修复后的工作区清单 JSON 无效。");
        Assert(File.Exists(tasksPath), "Format 2 没有补回内容等价的兼容文件。");
        Assert(after["HeadRevisionId"]?.GetValue<string>() == headId,
            "补回内容等价的兼容文件不应生成新修订。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Legacy library migration preserves its rollback source", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("Legacy library");
        project.ReviewByChapter[project.Chapters[0].Id] = [new ReviewIssue { Title = "legacy review" }];
        var library = LibraryDocument.FromProject(project);
        storage.ExportLibraryBackupAsync(library, storage.LibraryFilePath).GetAwaiter().GetResult();
        var legacyBytes = File.ReadAllBytes(storage.LibraryFilePath);

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(storage.LastMigrationError is null, "A valid legacy migration reported an error.");
        Assert(File.Exists(storage.WorkspaceManifestPath), "Legacy migration did not publish the workspace.");
        Assert(File.ReadAllBytes(storage.LibraryFilePath).SequenceEqual(legacyBytes), "Legacy rollback source was modified.");
        Assert(loaded.ActiveProject.Title == "Legacy library", "Legacy project data was lost during migration.");
        Assert(loaded.ActiveProject.ReviewByChapter[project.Chapters[0].Id].Count == 1, "Legacy review data was lost during migration.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Failed workspace publication falls back to the legacy library", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Rollback source"));
        storage.ExportLibraryBackupAsync(library, storage.LibraryFilePath).GetAwaiter().GetResult();
        File.WriteAllText(storage.WorkspaceDirectory, "blocks directory publication");

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(loaded.ActiveProject.Title == "Rollback source", "Migration failure did not return the legacy library.");
        Assert(storage.LastMigrationError is IOException, "Migration failure was not recorded.");
        Assert(File.Exists(storage.LibraryFilePath), "Migration failure removed the rollback source.");
        Assert(!Directory.EnumerateDirectories(directory, ".workspace-migrating-*", SearchOption.TopDirectoryOnly).Any(), "Migration staging directory was not cleaned up.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Workspace revisions advance only when story content changes", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Revision test"));
        storage.SaveLibrary(library);
        var first = new WorkspaceSyncService(storage).CreateSnapshotAsync().GetAwaiter().GetResult();

        storage.SaveLibrary(library);
        var unchanged = new WorkspaceSyncService(storage).CreateSnapshotAsync().GetAwaiter().GetResult();
        Assert(unchanged.RevisionId == first.RevisionId, "Metadata-only auto-save created a false revision.");

        library.ActiveProject.ActiveChapter.Content = "new story content";
        storage.SaveLibrary(library);
        var changed = new WorkspaceSyncService(storage).CreateSnapshotAsync().GetAwaiter().GetResult();
        Assert(changed.RevisionId != first.RevisionId, "Story content change did not create a revision.");
        Assert(changed.ParentRevisionId == first.RevisionId, "Revision parent relationship is incorrect.");
        Assert(changed.RevisionContentHashes.Contains(first.ContentHash), "Revision history does not include its base content.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Synchronization fast-forwards a device that has no local changes", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var firstDirectory = Path.Combine(root, "first");
    var secondDirectory = Path.Combine(root, "second");
    try
    {
        var firstStorage = new ProjectStorage(firstDirectory);
        var firstLibrary = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Shared story"));
        firstStorage.SaveLibrary(firstLibrary);

        CopyDirectory(firstStorage.WorkspaceDirectory, Path.Combine(secondDirectory, "Workspace"));
        var secondStorage = new ProjectStorage(secondDirectory);
        var secondLibrary = secondStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        secondLibrary.ActiveProject.ActiveChapter.Content = "written on device two";
        secondStorage.SaveLibrary(secondLibrary);
        var incoming = new WorkspaceSyncService(secondStorage).CreateSnapshotAsync().GetAwaiter().GetResult();

        var firstSync = new WorkspaceSyncService(firstStorage);
        var inspection = firstSync.InspectSnapshotAsync(incoming).GetAwaiter().GetResult();
        Assert(inspection.Prediction == WorkspaceSyncPrediction.FastForward, "Preflight did not predict a fast-forward.");
        Assert(inspection.IsSameWorkspace && !inspection.RequiresExplicitAdoption, "A shared workspace was misclassified.");
        Assert(inspection.ProjectCount == 1 && inspection.SourceDeviceId == incoming.SourceDeviceId,
            "Preflight package metadata is incomplete.");

        var result = firstSync.ApplySnapshotAsync(incoming).GetAwaiter().GetResult();
        Assert(result.Outcome == WorkspaceSyncOutcome.FastForward, "Unchanged device did not fast-forward.");
        Assert(result.Library.ActiveProject.ActiveChapter.Content == "written on device two", "Fast-forward lost remote story content.");
        Assert(result.Library.Projects.Count == 1, "Fast-forward created an unnecessary conflict copy.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("Synchronization preserves divergent edits as conflict copies", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var firstDirectory = Path.Combine(root, "first");
    var secondDirectory = Path.Combine(root, "second");
    try
    {
        var firstStorage = new ProjectStorage(firstDirectory);
        var firstLibrary = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Shared story"));
        firstStorage.SaveLibrary(firstLibrary);
        CopyDirectory(firstStorage.WorkspaceDirectory, Path.Combine(secondDirectory, "Workspace"));

        firstLibrary.ActiveProject.ActiveChapter.Content = "local ending";
        firstStorage.SaveLibrary(firstLibrary);

        var secondStorage = new ProjectStorage(secondDirectory);
        var secondLibrary = secondStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        secondLibrary.ActiveProject.ActiveChapter.Content = "remote ending";
        secondStorage.SaveLibrary(secondLibrary);
        var incoming = new WorkspaceSyncService(secondStorage).CreateSnapshotAsync().GetAwaiter().GetResult();

        var result = new WorkspaceSyncService(firstStorage).ApplySnapshotAsync(incoming).GetAwaiter().GetResult();
        Assert(result.Outcome == WorkspaceSyncOutcome.ConflictsPreserved, "Divergent edits were not classified as conflicts.");
        Assert(result.ConflictCopies == 1 && result.Library.Projects.Count == 2, "Divergent project was not copied.");
        Assert(result.Library.Projects[0].ActiveChapter.Content == "local ending", "Local edit was overwritten.");
        Assert(result.Library.Projects[1].ActiveChapter.Content == "remote ending", "Remote edit was not preserved.");
        Assert(result.Library.Projects[1].Title.Contains("sync conflict", StringComparison.OrdinalIgnoreCase), "Conflict copy is not visibly labeled.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("Synchronization requires explicit adoption for a different workspace", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var localDirectory = Path.Combine(root, "local");
    var remoteDirectory = Path.Combine(root, "remote");
    try
    {
        var localStorage = new ProjectStorage(localDirectory);
        localStorage.SaveLibrary(LibraryDocument.FromProject(ProjectDocument.CreateBlank("Local library")));
        var localDeviceId = File.ReadAllText(localStorage.DeviceIdFilePath);
        var profilePath = Path.Combine(localDirectory, "profile.json");
        File.WriteAllText(profilePath, "device-local-profile");

        var remoteStorage = new ProjectStorage(remoteDirectory);
        var remoteLibrary = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Remote library"));
        remoteLibrary.ActiveProject.ActiveChapter.Content = "remote manuscript";
        remoteStorage.SaveLibrary(remoteLibrary);
        var incoming = new WorkspaceSyncService(remoteStorage).CreateSnapshotAsync().GetAwaiter().GetResult();

        var localSync = new WorkspaceSyncService(localStorage);
        var inspection = localSync.InspectSnapshotAsync(incoming).GetAwaiter().GetResult();
        Assert(inspection.Prediction == WorkspaceSyncPrediction.DifferentWorkspace,
            "An unrelated workspace did not require adoption.");
        Assert(!inspection.IsSameWorkspace && inspection.RequiresExplicitAdoption,
            "Different-workspace preflight flags are incorrect.");
        Assert(inspection.DeviceDataPolicy == WorkspaceSyncDeviceDataPolicy.PreserveLocalFilesOutsideLibrary,
            "Device-local data policy is not explicit.");

        var rejected = false;
        try
        {
            _ = localSync.ApplySnapshotAsync(incoming).GetAwaiter().GetResult();
        }
        catch (InvalidDataException)
        {
            rejected = true;
        }
        Assert(rejected, "A different workspace was adopted without explicit consent.");
        Assert(localStorage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject.Title == "Local library",
            "Rejected adoption changed the local library.");

        var result = localSync.ApplySnapshotAsync(incoming, adoptDifferentWorkspace: true).GetAwaiter().GetResult();
        Assert(result.Outcome == WorkspaceSyncOutcome.WorkspaceAdopted, "Explicit adoption returned the wrong outcome.");
        Assert(result.Library.ActiveProject.Title == "Remote library", "Adoption did not replace the library.");
        Assert(result.DeviceDataPolicy == WorkspaceSyncDeviceDataPolicy.PreserveLocalFilesOutsideLibrary,
            "Adoption did not report its device-local data policy.");
        Assert(File.ReadAllText(localStorage.DeviceIdFilePath) == localDeviceId,
            "Adoption replaced the local device id.");
        Assert(File.ReadAllText(profilePath) == "device-local-profile",
            "Adoption modified a file outside the library workspace.");
        var adoptedSnapshot = localSync.CreateSnapshotAsync().GetAwaiter().GetResult();
        Assert(adoptedSnapshot.WorkspaceId == incoming.WorkspaceId,
            "Adoption did not pair the local workspace with the package workspace.");
        Assert(adoptedSnapshot.SourceDeviceId == localDeviceId,
            "A package exported after adoption did not identify the local exporting device.");
        Assert(adoptedSnapshot.RevisionDeviceId == incoming.RevisionDeviceId,
            "Adoption did not preserve the incoming head revision author.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("Synchronization preserves imported and conflicting series", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var localDirectory = Path.Combine(root, "local");
    var remoteDirectory = Path.Combine(root, "remote");
    try
    {
        var localStorage = new ProjectStorage(localDirectory);
        var project = ProjectDocument.CreateBlank("Shared series story");
        var library = LibraryDocument.FromProject(project);
        var series = SeriesLibraryService.CreateSeries(library, "Shared series", "common description");
        SeriesLibraryService.AddProject(library, series.Id, project.Id);
        localStorage.SaveLibrary(library);
        CopyDirectory(localStorage.WorkspaceDirectory, Path.Combine(remoteDirectory, "Workspace"));

        var localLibrary = localStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        localLibrary.Series.Single(item => item.Id == series.Id).Description = "local series notes";
        localLibrary.WritingStatistics.DailyGoal = 3100;
        localStorage.SaveLibrary(localLibrary);

        var remoteStorage = new ProjectStorage(remoteDirectory);
        var remoteLibrary = remoteStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        remoteLibrary.Series.Single(item => item.Id == series.Id).Description = "remote series notes";
        remoteLibrary.WritingStatistics.DailyGoal = 4700;
        var remoteOnlyProject = ProjectDocument.CreateBlank("Remote-only story");
        remoteLibrary.Projects.Add(remoteOnlyProject);
        var remoteOnlySeries = SeriesLibraryService.CreateSeries(remoteLibrary, "Remote-only series", "new on remote");
        SeriesLibraryService.AddProject(remoteLibrary, remoteOnlySeries.Id, remoteOnlyProject.Id);
        remoteStorage.SaveLibrary(remoteLibrary);
        var incoming = new WorkspaceSyncService(remoteStorage).CreateSnapshotAsync().GetAwaiter().GetResult();

        var localSync = new WorkspaceSyncService(localStorage);
        var inspection = localSync.InspectSnapshotAsync(incoming).GetAwaiter().GetResult();
        Assert(inspection.Prediction == WorkspaceSyncPrediction.Diverged, "Series divergence was not detected.");
        var result = localSync.ApplySnapshotAsync(incoming).GetAwaiter().GetResult();

        Assert(result.Outcome == WorkspaceSyncOutcome.ConflictsPreserved, "Series divergence returned the wrong outcome.");
        Assert(result.ImportedSeries == 1 && result.SeriesConflictCopies == 1,
            "Imported or conflicting series counts are incorrect.");
        Assert(result.ImportedProjects == 1 && result.ConflictCopies == 1,
            "Series member projects were not preserved.");
        Assert(result.DivergenceDataPolicy
                == WorkspaceSyncDivergenceDataPolicy.PreserveLocalStatisticsAndUsageMergeTaskHistory,
            "Divergence data policy is not explicit.");
        Assert(result.Library.WritingStatistics.DailyGoal == 3100,
            "Divergence overwrote local writing statistics.");

        var importedSeries = result.Library.Series.Single(item => item.Name == "Remote-only series");
        var importedProject = result.Library.Projects.Single(item => item.Title == "Remote-only story");
        Assert(importedProject.SeriesId == importedSeries.Id && importedSeries.ProjectIds.Contains(importedProject.Id),
            "A remote-only project lost its series membership.");

        var conflictSeries = result.Library.Series.Single(item => item.Name.Contains("sync conflict", StringComparison.OrdinalIgnoreCase));
        var conflictProject = result.Library.Projects.Single(item => item.Title.Contains("sync conflict", StringComparison.OrdinalIgnoreCase));
        Assert(conflictSeries.Description == "remote series notes", "The remote series conflict copy lost its content.");
        Assert(conflictProject.SeriesId == conflictSeries.Id && conflictSeries.ProjectIds.Contains(conflictProject.Id),
            "The conflicting series copy lost its member project.");
        Assert(result.Library.Series.Single(item => item.Id == series.Id).Description == "local series notes",
            "The local series was overwritten.");

        var reloaded = localStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(reloaded.Series.Count == 3 && reloaded.Projects.Count == 3,
            "Series conflict results did not round-trip.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("Synchronization interrupts imported active AI tasks", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var localDirectory = Path.Combine(root, "local");
    var remoteDirectory = Path.Combine(root, "remote");
    try
    {
        var localStorage = new ProjectStorage(localDirectory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("AI task sync"));
        localStorage.SaveLibrary(library);
        CopyDirectory(localStorage.WorkspaceDirectory, Path.Combine(remoteDirectory, "Workspace"));

        var remoteStorage = new ProjectStorage(remoteDirectory);
        var remoteLibrary = remoteStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        remoteLibrary.ActiveProject.ActiveChapter.Content = "remote edit with tasks";
        remoteLibrary.AiTasks.Add(new AiTaskRecord { Title = "Running review", Status = AiTaskStatus.Running });
        remoteLibrary.AiTasks.Add(new AiTaskRecord { Title = "Queued outline", Status = AiTaskStatus.Queued });
        remoteStorage.SaveLibrary(remoteLibrary);
        var incoming = new WorkspaceSyncService(remoteStorage).CreateSnapshotAsync().GetAwaiter().GetResult();

        var result = new WorkspaceSyncService(localStorage).ApplySnapshotAsync(incoming).GetAwaiter().GetResult();
        Assert(result.Outcome == WorkspaceSyncOutcome.FastForward, "AI task package did not fast-forward.");
        Assert(result.InterruptedTasks == 2, "Imported active AI task count is incorrect.");
        Assert(result.Library.AiTasks.All(task => task.Status == AiTaskStatus.Interrupted),
            "Imported active AI tasks were left runnable.");
        Assert(result.Library.AiTasks.All(task => task.CompletedAt.HasValue),
            "Interrupted AI tasks do not have a completion timestamp.");
        var reloaded = localStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(reloaded.AiTasks.All(task => task.Status == AiTaskStatus.Interrupted),
            "Interrupted AI task states were not saved.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("Synchronization fast-forwards past an imported AI task recovery", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var localDirectory = Path.Combine(root, "local");
    var remoteDirectory = Path.Combine(root, "remote");
    try
    {
        var localStorage = new ProjectStorage(localDirectory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Recovered task lineage"));
        localStorage.SaveLibrary(library);
        CopyDirectory(localStorage.WorkspaceDirectory, Path.Combine(remoteDirectory, "Workspace"));

        var remoteStorage = new ProjectStorage(remoteDirectory);
        var remoteLibrary = remoteStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        var remoteTask = new AiTaskRecord
        {
            ProjectId = remoteLibrary.ActiveProject.Id,
            ChapterId = remoteLibrary.ActiveProject.ActiveChapter.Id,
            Type = AiTaskType.Review,
            Status = AiTaskStatus.Running,
            Title = "Remote running review",
            StartedAt = DateTimeOffset.Parse("2026-08-08T09:00:00+08:00"),
        };
        remoteLibrary.AiTasks.Add(remoteTask);
        remoteStorage.SaveLibrary(remoteLibrary);

        var localSync = new WorkspaceSyncService(localStorage);
        var firstPackage = new WorkspaceSyncService(remoteStorage).CreateSnapshotAsync().GetAwaiter().GetResult();
        var firstResult = localSync.ApplySnapshotAsync(firstPackage).GetAwaiter().GetResult();
        Assert(firstResult.Outcome == WorkspaceSyncOutcome.FastForward, "Initial active-task package did not fast-forward.");
        Assert(firstResult.Library.AiTasks.Single(task => task.Id == remoteTask.Id).Status == AiTaskStatus.Interrupted,
            "The imported active task was not recovered locally.");

        remoteLibrary.ActiveProject.ActiveChapter.Content = "remote chapter completed after the review";
        AiTaskCenterService.Complete(
            remoteTask,
            "Remote review completed",
            DateTimeOffset.Parse("2026-08-08T09:10:00+08:00"));
        remoteStorage.SaveLibrary(remoteLibrary);
        var completedPackage = new WorkspaceSyncService(remoteStorage).CreateSnapshotAsync().GetAwaiter().GetResult();

        var inspection = localSync.InspectSnapshotAsync(completedPackage).GetAwaiter().GetResult();
        Assert(inspection.Prediction == WorkspaceSyncPrediction.FastForward,
            "A local imported-task recovery forced a later remote revision to diverge.");
        var completedResult = localSync.ApplySnapshotAsync(completedPackage).GetAwaiter().GetResult();
        Assert(completedResult.Outcome == WorkspaceSyncOutcome.FastForward,
            "The completed remote task revision did not fast-forward.");
        Assert(completedResult.Library.Projects.Count == 1,
            "Task recovery created an unnecessary project conflict copy.");
        Assert(completedResult.Library.ActiveProject.ActiveChapter.Content == "remote chapter completed after the review",
            "The later remote chapter change was not accepted.");
        Assert(completedResult.Library.AiTasks.Single(task => task.Id == remoteTask.Id).Status == AiTaskStatus.Completed,
            "The remote terminal task state was not accepted.");

        var localSnapshot = localSync.CreateSnapshotAsync().GetAwaiter().GetResult();
        Assert(localSnapshot.ContentHash == completedPackage.ContentHash,
            "The recovered device did not converge to the completed remote revision.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("Synchronization remaps AI tasks to divergent project copies", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var localDirectory = Path.Combine(root, "local");
    var remoteDirectory = Path.Combine(root, "remote");
    try
    {
        var localStorage = new ProjectStorage(localDirectory);
        var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("Task location conflict"));
        localStorage.SaveLibrary(library);
        CopyDirectory(localStorage.WorkspaceDirectory, Path.Combine(remoteDirectory, "Workspace"));

        var remoteStorage = new ProjectStorage(remoteDirectory);
        var remoteLibrary = remoteStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        var remoteProjectId = remoteLibrary.ActiveProject.Id;
        var remoteChapterId = remoteLibrary.ActiveProject.ActiveChapter.Id;
        var sharedTask = new AiTaskRecord
        {
            ProjectId = remoteProjectId,
            ChapterId = remoteChapterId,
            Type = AiTaskType.Outline,
            Status = AiTaskStatus.Running,
            Title = "Shared remote outline",
        };
        remoteLibrary.AiTasks.Add(sharedTask);
        remoteStorage.SaveLibrary(remoteLibrary);

        var localSync = new WorkspaceSyncService(localStorage);
        var activePackage = new WorkspaceSyncService(remoteStorage).CreateSnapshotAsync().GetAwaiter().GetResult();
        _ = localSync.ApplySnapshotAsync(activePackage).GetAwaiter().GetResult();

        var locallyEdited = localStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        locallyEdited.ActiveProject.ActiveChapter.Content = "local branch";
        localStorage.SaveLibrary(locallyEdited);

        remoteLibrary.ActiveProject.ActiveChapter.Content = "remote branch";
        AiTaskCenterService.Complete(sharedTask, "Remote outline completed");
        var remoteOnlyTask = new AiTaskRecord
        {
            ProjectId = remoteProjectId,
            ChapterId = remoteChapterId,
            Type = AiTaskType.Consistency,
            Status = AiTaskStatus.Completed,
            Title = "Remote-only consistency check",
            CompletedAt = DateTimeOffset.Parse("2026-08-08T10:00:00+08:00"),
        };
        remoteLibrary.AiTasks.Add(remoteOnlyTask);
        remoteStorage.SaveLibrary(remoteLibrary);
        var divergedPackage = new WorkspaceSyncService(remoteStorage).CreateSnapshotAsync().GetAwaiter().GetResult();

        var result = localSync.ApplySnapshotAsync(divergedPackage).GetAwaiter().GetResult();
        Assert(result.Outcome == WorkspaceSyncOutcome.ConflictsPreserved,
            "Independent story edits were not preserved as a conflict.");
        var conflictProject = result.Library.Projects.Single(project =>
            project.Title.Contains("sync conflict", StringComparison.OrdinalIgnoreCase));
        Assert(conflictProject.ActiveChapter.Content == "remote branch",
            "The remote conflict copy lost its chapter content.");

        var mergedSharedTask = result.Library.AiTasks.Single(task => task.Id == sharedTask.Id);
        Assert(mergedSharedTask.Status == AiTaskStatus.Completed,
            "The terminal version of a recovered task was ignored during divergence.");
        Assert(mergedSharedTask.ProjectId == conflictProject.Id
               && mergedSharedTask.ChapterId == conflictProject.ActiveChapter.Id,
            "The updated task was not remapped to the remote project copy.");
        var mergedRemoteOnlyTask = result.Library.AiTasks.Single(task => task.Id == remoteOnlyTask.Id);
        Assert(mergedRemoteOnlyTask.ProjectId == conflictProject.Id
               && mergedRemoteOnlyTask.ChapterId == conflictProject.ActiveChapter.Id,
            "A newly imported task was not remapped to the remote project copy.");

        var reloaded = localStorage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(reloaded.AiTasks.Single(task => task.Id == sharedTask.Id).ProjectId == conflictProject.Id,
            "The remapped task location did not round-trip through storage.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
});

Run("Synchronization preflight rejects corrupted packages", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        storage.SaveLibrary(LibraryDocument.FromProject(ProjectDocument.CreateBlank("Package validation")));
        var service = new WorkspaceSyncService(storage);
        var path = Path.Combine(directory, "corrupted-sync.json");
        File.WriteAllText(path, "{ not valid json");

        var invalidJsonRejected = false;
        try
        {
            _ = service.InspectSnapshotAsync(path).GetAwaiter().GetResult();
        }
        catch (InvalidDataException)
        {
            invalidJsonRejected = true;
        }
        Assert(invalidJsonRejected, "Invalid synchronization JSON was accepted.");

        var tampered = service.CreateSnapshotAsync().GetAwaiter().GetResult();
        Assert(tampered.FormatVersion == 1, "测试同步包不再覆盖 format 1 兼容路径。");
        tampered.Library.ActiveProject.ActiveChapter.Content = "tampered after hashing";
        var invalidHashRejected = false;
        try
        {
            _ = service.InspectSnapshotAsync(tampered).GetAwaiter().GetResult();
        }
        catch (InvalidDataException)
        {
            invalidHashRejected = true;
        }
        Assert(invalidHashRejected, "A synchronization package with a bad content hash was accepted.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Knowledge base entries migrate and round-trip independently", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("Knowledge story");
        project.KnowledgeEntries.Add(new KnowledgeEntry
        {
            Type = KnowledgeEntryType.Character,
            Name = "Lin Yan",
            Summary = "Keeper of the old lighthouse",
            Aliases = ["A-Yan", "Keeper"],
            Notes = "Afraid of deep water",
            RelatedChapterIds = [project.ActiveChapterId],
        });
        var library = LibraryDocument.FromProject(project);
        storage.SaveLibrary(library);

        var knowledgePath = Path.Combine(storage.WorkspaceDirectory, "projects", project.Id, "knowledge.json");
        Assert(File.Exists(knowledgePath), "Knowledge base was not written as an independent workspace file.");
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject.KnowledgeEntries.Single();
        Assert(loaded.Name == "Lin Yan" && loaded.Type == KnowledgeEntryType.Character, "Knowledge identity did not round-trip.");
        Assert(loaded.Aliases.SequenceEqual(["A-Yan", "Keeper"]), "Knowledge aliases did not round-trip.");
        Assert(loaded.RelatedChapterIds.Single() == project.ActiveChapterId, "Knowledge chapter relationship did not round-trip.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Long-book consistency analysis segments every chapter safely", () =>
{
    var project = ProjectDocument.CreateBlank("Long consistency story");
    project.ActiveChapter.Content = new string('A', 13000);
    var second = new Chapter
    {
        Title = "Second",
        VolumeId = project.ActiveVolumeId,
        Content = new string('B', 7400),
    };
    project.Chapters.Add(second);

    var segments = AiService.CreateConsistencySegments(project, 5000);
    Assert(segments.Count > 4, "Long story was not split into enough consistency segments.");
    Assert(segments.All(segment => segment.Text.Length <= 5000), "A consistency segment exceeded its size limit.");
    Assert(segments.SelectMany(segment => segment.ChapterIds).Contains(project.ActiveChapterId), "First chapter id was lost during segmentation.");
    Assert(segments.SelectMany(segment => segment.ChapterIds).Contains(second.Id), "Second chapter id was lost during segmentation.");
    Assert(segments.Sum(segment => segment.Text.Count(character => character == 'A')) == 13000, "First chapter content was lost during segmentation.");
    Assert(segments.Sum(segment => segment.Text.Count(character => character == 'B')) == 7400, "Second chapter content was lost during segmentation.");
});

Run("Consistency fingerprints detect story and knowledge changes", () =>
{
    var project = ProjectDocument.CreateBlank("Fingerprint story");
    var original = ProjectConsistencyService.ComputeFingerprint(project);
    project.LastConsistencyReport = new ConsistencyReport { SourceFingerprint = original };
    Assert(!ProjectConsistencyService.IsStale(project), "A new consistency report was incorrectly marked stale.");

    project.LastConsistencyReport.Issues.Add(new ConsistencyIssue { Title = "Result-only change" });
    Assert(ProjectConsistencyService.ComputeFingerprint(project) == original, "Consistency results changed the source fingerprint.");
    project.KnowledgeEntries.Add(new KnowledgeEntry { Name = "New person" });
    Assert(ProjectConsistencyService.IsStale(project), "Knowledge change did not mark the report stale.");
    project.KnowledgeEntries.Clear();
    project.ActiveChapter.Content = "Changed body";
    Assert(ProjectConsistencyService.IsStale(project), "Story change did not mark the report stale.");
});

Run("Consistency reports round-trip as independent workspace data", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("Consistency report story");
        project.LastConsistencyReport = new ConsistencyReport
        {
            SourceFingerprint = ProjectConsistencyService.ComputeFingerprint(project),
            Model = AiConfig.DefaultDeepSeekModel,
            Issues =
            [
                new ConsistencyIssue
                {
                    Type = ConsistencyIssueType.Timeline,
                    Severity = ConsistencySeverity.Critical,
                    Title = "Date conflict",
                    ChapterId = project.ActiveChapterId,
                },
            ],
        };
        storage.SaveLibrary(LibraryDocument.FromProject(project));

        var reportPath = Path.Combine(storage.WorkspaceDirectory, "projects", project.Id, "consistency.json");
        Assert(File.Exists(reportPath), "Consistency report was not stored independently.");
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject.LastConsistencyReport;
        Assert(loaded is not null && loaded.Issues.Count == 1, "Consistency report did not round-trip.");
        Assert(loaded!.Issues[0].Severity == ConsistencySeverity.Critical, "Consistency severity did not round-trip.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Million-character libraries save and reload without monolithic rewrites", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("Million character story");
        project.Chapters.Clear();
        for (var index = 0; index < 100; index++)
        {
            project.Chapters.Add(new Chapter
            {
                Title = $"Chapter {index + 1}",
                VolumeId = project.ActiveVolumeId,
                Content = new string((char)('A' + index % 20), 10000),
            });
        }
        project.ActiveChapterId = project.Chapters[0].Id;
        var library = LibraryDocument.FromProject(project);
        storage.SaveLibrary(library);

        var unchangedPath = Path.Combine(
            storage.WorkspaceDirectory,
            "projects",
            project.Id,
            "chapters",
            project.Chapters[0].Id + ".json");
        var marker = new DateTime(2006, 7, 8, 9, 10, 12, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(unchangedPath, marker);
        var timestampBefore = File.GetLastWriteTimeUtc(unchangedPath);
        project.Chapters[^1].Content = new string('Z', 10000);
        storage.SaveLibrary(library);

        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult().ActiveProject;
        Assert(loaded.Chapters.Count == 100, "Million-character library lost chapters.");
        Assert(loaded.Chapters.Sum(chapter => chapter.Content.Length) == 1_000_000, "Million-character library lost content.");
        Assert(loaded.Chapters[^1].Content[0] == 'Z', "Changed chapter was not persisted.");
        Assert(File.GetLastWriteTimeUtc(unchangedPath) == timestampBefore, "Saving one large chapter rewrote an unchanged chapter.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Custom dictionary and proofreading rule switches", () =>
{
    var proofreader = new ProofreadingService();
    var settings = new ProofreadingSettings
    {
        DetectPunctuation = false,
        DetectRepeatedWords = false,
        DetectExtraSpaces = false,
        DetectDeDiUsage = false,
        DetectLongSentences = false,
        Dictionary =
        [
            new CustomDictionaryEntry { Type = CustomDictionaryEntryType.Replacement, Term = "很象", Replacement = "很像" },
            new CustomDictionaryEntry { Type = CustomDictionaryEntryType.ProtectedTerm, Term = "玄针贬术" },
            new CustomDictionaryEntry { Type = CustomDictionaryEntryType.IgnoredTerm, Term = "既使" },
        ],
    };
    var issues = proofreader.Review("这很象玄针贬术，既使如此也继续。", settings);
    Assert(issues.Count == 1, $"Expected one custom replacement issue, got {issues.Count}.");
    Assert(issues[0].Excerpt == "很象" && issues[0].Suggestion == "很像", "Custom replacement did not produce a safe typo suggestion.");

    settings.DetectCommonTypos = false;
    Assert(proofreader.Review("很象", settings).Count == 0, "Disabling typo checks did not suppress custom replacements.");
    var aiIssues = new[]
    {
        new ReviewIssue { Type = ReviewIssueType.Typo, Title = "AI typo", Excerpt = "很象", Index = 0, Source = "ai" },
        new ReviewIssue { Type = ReviewIssueType.Style, Title = "长句提醒", Excerpt = "很象", Index = 0, Source = "ai" },
    };
    settings.DetectLongSentences = false;
    Assert(proofreader.FilterIssues("很象", aiIssues, settings).Count == 0, "Rule switches did not filter equivalent AI suggestions.");
});

Run("旧版章节自动迁移修订数据", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var project = ProjectDocument.CreateBlank("旧版修订数据");
        project.SchemaVersion = 11;
        project.ActiveChapter.Annotations = null!;
        project.ActiveChapter.RevisionTasks = null!;
        project.ActiveChapter.Snapshots = null!;
        project.ReviewByChapter[project.ActiveChapter.Id] =
        [
            new ReviewIssue { Id = "", Type = ReviewIssueType.Style, Title = "旧建议", Message = null!, Suggestion = null!, Excerpt = null!, Source = null! },
        ];
        File.WriteAllText(Path.Combine(directory, "project.json"), JsonSerializer.Serialize(project));

        var loaded = new ProjectStorage(directory).LoadProjectAsync().GetAwaiter().GetResult();
        Assert(loaded.SchemaVersion == DocumentSchema.CurrentVersion, "旧作品没有迁移到当前数据版本");
        Assert(loaded.ActiveChapter.Annotations is not null && loaded.ActiveChapter.RevisionTasks is not null && loaded.ActiveChapter.Snapshots is not null,
            "旧章节没有补齐修订数据列表");
        var issue = loaded.ReviewByChapter[loaded.ActiveChapter.Id].Single();
        Assert(issue.Id.Length > 0 && issue.Decision == ReviewIssueDecision.Pending, "旧审校建议没有补齐标识或决策状态");
        Assert(issue.Message.Length == 0 && issue.Suggestion.Length == 0 && issue.Excerpt.Length == 0 && issue.Source.Length > 0,
            "旧审校建议的空字段没有归一化");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("正文批注随编辑移动并保留待复核状态", () =>
{
    var chapter = new Chapter { Content = "甲乙丙丁" };
    var annotation = ChapterAnnotationService.Add(chapter, 1, 2, "确认措辞", "Amber");
    Assert(annotation is not null && annotation.Quote == "乙丙", "批注没有记录正文选区");

    ChapterAnnotationService.RebaseAfterEdit(chapter, "甲乙丙丁", "前甲乙丙丁");
    Assert(annotation!.Start == 2 && annotation.Length == 2 && annotation.Status == AnnotationStatus.Open, "选区前插入文字后批注没有正确移动");

    ChapterAnnotationService.RebaseAfterEdit(chapter, "前甲乙丙丁", "前甲乙改丁");
    Assert(annotation.Start == 3 && annotation.Length == 0 && annotation.Status == AnnotationStatus.NeedsReview,
        "覆盖批注范围后应保留批注并标记为待复核");
});

Run("修订任务支持状态和优先级流转", () =>
{
    var chapter = new Chapter { Content = "正文" };
    var task = RevisionTaskService.Add(chapter, "补写人物反应", "避免转折过快", 1, 1, RevisionTaskPriority.High);
    Assert(task is not null && task.Priority == RevisionTaskPriority.High && task.Status == RevisionTaskStatus.Todo, "修订任务创建失败");
    Assert(RevisionTaskService.SetStatus(chapter, task!.Id, RevisionTaskStatus.InProgress), "修订任务无法开始");
    Assert(RevisionTaskService.SetPriority(chapter, task.Id, RevisionTaskPriority.Normal), "修订任务无法修改优先级");
    Assert(task.Status == RevisionTaskStatus.InProgress && task.Priority == RevisionTaskPriority.Normal, "修订任务状态没有保存");
    Assert(RevisionTaskService.Remove(chapter, task.Id) && chapter.RevisionTasks.Count == 0, "修订任务删除失败");
});

Run("章节快照创建并比较正文差异", () =>
{
    var chapter = new Chapter { Title = "来信", Content = "雾从海面漫进来。" };
    var snapshot = ChapterSnapshotService.CreateAndAdd(chapter, "初稿");
    chapter.Content = "夜里，雾从海面漫进来。";
    var comparison = ChapterSnapshotService.Compare(snapshot, chapter);
    Assert(chapter.Snapshots.Count == 1 && snapshot.WordCount > 0, "章节快照没有保存");
    Assert(!comparison.IsIdentical && comparison.AddedText == "夜里，", "章节快照差异定位不正确");
    chapter.Content = snapshot.Content;
    Assert(ChapterSnapshotService.Compare(snapshot, chapter).IsIdentical, "恢复快照正文后仍被判定为不同");
});

Run("审校建议接受忽略和替换状态可追溯", () =>
{
    var chapter = new Chapter { Content = "他既使回来了，也没有开口。" };
    var issues = new List<ReviewIssue>
    {
        new() { Id = "typo", Type = ReviewIssueType.Typo, Title = "错字", Message = "建议改为即使", Excerpt = "既使", Suggestion = "即使", Index = 1 },
        new() { Id = "style", Type = ReviewIssueType.Style, Title = "补充反应", Message = "增加人物反应", Excerpt = "没有开口", Index = 9 },
        new() { Id = "skip", Type = ReviewIssueType.Punctuation, Title = "确认停顿", Excerpt = "，", Index = 6 },
    };
    var history = new ReviewUndoHistory();
    history.Remember("book", chapter.Id, chapter.Content, true, issues);
    var replacement = ReviewBatchReplacementService.ReplaceTypos(chapter.Content, issues, ["typo"]);
    Assert(replacement.AcceptedIssues.Single().Id == "typo" && replacement.AcceptedIssues[0].Decision == ReviewIssueDecision.Accepted,
        "安全替换没有保留已接受的审校记录");
    Assert(ReviewDecisionService.AcceptAsTask(chapter, issues, "style") && chapter.RevisionTasks.Count == 1,
        "表达建议没有转为修订任务");
    Assert(ReviewDecisionService.Reject(issues, "skip") && issues.Single(issue => issue.Id == "skip").Decision == ReviewIssueDecision.Rejected,
        "忽略建议没有保存决策状态");

    history.Remember("book", chapter.Id, replacement.Content, true, replacement.RemainingIssues.Concat(replacement.AcceptedIssues));
    Assert(history.TryRestore("book", chapter.Id, chapter.Content, out _, out var restored)
        && restored.All(issue => issue.Decision == ReviewIssueDecision.Pending), "撤销后没有恢复原审校决策状态");
});

Run("Current schema review settings, creative plan and AI tasks round-trip", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var storage = new ProjectStorage(directory);
        var project = ProjectDocument.CreateBlank("Planning story");
        project.ProofreadingSettings.Dictionary.Add(new CustomDictionaryEntry { Type = CustomDictionaryEntryType.ProtectedTerm, Term = "雾港" });
        project.ActiveChapter.DetailedOutline = new ChapterOutline
        {
            Purpose = "建立调查目标",
            Summary = "主角收到旧邮戳",
            PovCharacter = "林砚",
            StoryTime = "第一夜",
            Opening = "雾中来信",
            Development = "核对邮戳",
            TurningPoint = "日期来自明天",
            EndingHook = "决定前往旧邮局",
            Status = PlanningItemStatus.InProgress,
        };
        project.CreativePlan.Timeline.Add(new TimelineEvent { TimeLabel = "第一夜", Title = "来信", SortOrder = 1 });
        project.CreativePlan.Foreshadowing.Add(new ForeshadowingItem
        {
            Title = "旧邮戳",
            Purpose = "制造时间悖论",
            Setup = "出现",
            ReaderClue = "日期比当前晚一天",
            Payoff = "揭示来源",
            Notes = "回收前不要解释规则",
            SetupChapterId = project.ActiveChapterId,
        });
        project.CreativePlan.CharacterArcs.Add(new CharacterArc { CharacterName = "林砚", StartState = "逃避", EndState = "承担" });
        var library = LibraryDocument.FromProject(project);
        library.AiTasks.Add(new AiTaskRecord { ProjectId = project.Id, Type = AiTaskType.Review, Status = AiTaskStatus.Completed, Title = "Review" });
        storage.SaveLibrary(library);

        var projectRoot = Path.Combine(storage.WorkspaceDirectory, "projects", project.Id);
        Assert(File.Exists(Path.Combine(projectRoot, "review-settings.json")), "Review settings were not stored independently.");
        Assert(File.Exists(Path.Combine(projectRoot, "planning.json")), "Creative planning was not stored independently.");
        Assert(File.Exists(Path.Combine(storage.WorkspaceDirectory, "ai-tasks.json")), "AI tasks were not stored independently.");
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(loaded.SchemaVersion == DocumentSchema.CurrentVersion && loaded.ActiveProject.SchemaVersion == DocumentSchema.CurrentVersion, "Current schema was not applied.");
        Assert(loaded.ActiveProject.ProofreadingSettings.Dictionary.Single().Term == "雾港", "Custom dictionary did not round-trip.");
        Assert(loaded.ActiveProject.CreativePlan.Timeline.Count == 1 && loaded.ActiveProject.CreativePlan.Foreshadowing.Count == 1 && loaded.ActiveProject.CreativePlan.CharacterArcs.Count == 1, "Creative plan did not round-trip.");
        Assert(loaded.ActiveProject.ActiveChapter.DetailedOutline.TurningPoint == "日期来自明天"
            && loaded.ActiveProject.ActiveChapter.DetailedOutline.Status == PlanningItemStatus.InProgress,
            "Chapter detailed outline did not round-trip.");
        var loadedForeshadowing = loaded.ActiveProject.CreativePlan.Foreshadowing.Single();
        Assert(loadedForeshadowing.Purpose == "制造时间悖论"
            && loadedForeshadowing.ReaderClue == "日期比当前晚一天"
            && loadedForeshadowing.Notes == "回收前不要解释规则",
            "Enhanced foreshadowing fields did not round-trip.");
        Assert(loaded.AiTasks.Count == 1 && loaded.AiTasks[0].Status == AiTaskStatus.Completed, "AI task history did not round-trip.");

        var legacyManifest = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject()
            ?? throw new InvalidDataException("测试工作区清单 JSON 无效。");
        legacyManifest["FormatVersion"] = 1;
        File.WriteAllText(
            storage.WorkspaceManifestPath,
            legacyManifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Delete(Path.Combine(projectRoot, "review-settings.json"));
        File.Delete(Path.Combine(projectRoot, "planning.json"));
        File.Delete(Path.Combine(storage.WorkspaceDirectory, "ai-tasks.json"));
        var migrated = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        Assert(migrated.ActiveProject.ProofreadingSettings.DetectCommonTypos, "Old workspaces did not receive default proofreading rules.");
        Assert(migrated.ActiveProject.CreativePlan.Timeline.Count == 0 && migrated.AiTasks.Count == 0, "Old workspace defaults were not restored.");
        var migratedManifest = JsonNode.Parse(File.ReadAllText(storage.WorkspaceManifestPath))?.AsObject();
        Assert(migratedManifest?["FormatVersion"]?.GetValue<int>() == 2,
            "兼容字段补全后没有升级工作区格式。");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("AI task center recovers interrupted work and keeps retry context", () =>
{
    var tasks = new List<AiTaskRecord>();
    var config = new AiConfig { Provider = "DeepSeek", Model = AiConfig.DefaultDeepSeekModel };
    var task = AiTaskCenterService.Start(tasks, AiTaskType.Outline, "Outline", "book", string.Empty, config,
        new Dictionary<string, string> { ["genre"] = "悬疑" });
    AiTaskCenterService.ReportProgress(task, 2, 5, "Processing");
    Assert(task.ProgressCurrent == 2 && task.ProgressTotal == 5, "AI task progress was not recorded.");
    Assert(AiTaskCenterService.RecoverInterruptedTasks(tasks) == 1, "Running task was not recovered as interrupted.");
    Assert(task.Status == AiTaskStatus.Interrupted && task.Parameters["genre"] == "悬疑", "Retry context was lost during recovery.");
});

Run("Advanced export creates Markdown, DOCX and EPUB packages", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        var project = ProjectDocument.CreateBlank("Export story");
        project.ActiveChapter.Title = "Opening";
        project.ActiveChapter.Content = "First paragraph.\n\nSecond paragraph.";
        project.ActiveChapter.DetailedOutline = new ChapterOutline
        {
            Purpose = "建立故事问题",
            TurningPoint = "来信日期来自明天",
        };
        project.Outline.Add(new OutlineBeat("export-beat", OutlineStage.Setup, "收到来信", "主角收到一封不可能存在的信。"));
        project.CreativePlan.Foreshadowing.Add(new ForeshadowingItem
        {
            Title = "停摆的钟",
            Purpose = "暗示失踪发生的准确时刻",
            Setup = "旧邮局的钟停在六点十七分",
            ReaderClue = "其他钟表也在同一时刻停摆",
            Payoff = "对应渡船最后一次呼叫",
            Notes = "第二卷回收",
        });
        var options = new AdvancedExportOptions
        {
            IncludeTitle = true,
            IncludeEmptyChapters = true,
            IncludeOutline = true,
            IncludeCreativePlan = true,
        };

        var textPath = Path.Combine(directory, "story.txt");
        options.Format = AdvancedExportFormat.PlainText;
        AdvancedExportService.ExportAsync(project, textPath, options).GetAwaiter().GetResult();
        var plainText = File.ReadAllText(textPath);
        Assert(plainText.Contains("【总大纲】", StringComparison.Ordinal)
            && plainText.Contains("【章节细纲】", StringComparison.Ordinal)
            && plainText.Contains("其他钟表也在同一时刻停摆", StringComparison.Ordinal),
            "TXT export did not include outline planning content.");

        var markdownPath = Path.Combine(directory, "story.md");
        options.Format = AdvancedExportFormat.Markdown;
        AdvancedExportService.ExportAsync(project, markdownPath, options).GetAwaiter().GetResult();
        var markdown = File.ReadAllText(markdownPath);
        Assert(markdown.Contains("# Export story", StringComparison.Ordinal), "Markdown title was missing.");
        Assert(markdown.Contains("## 总大纲", StringComparison.Ordinal)
            && markdown.Contains("#### 章节细纲", StringComparison.Ordinal)
            && markdown.Contains("第二卷回收", StringComparison.Ordinal),
            "Markdown export did not include outline planning content.");

        var docxPath = Path.Combine(directory, "story.docx");
        options.Format = AdvancedExportFormat.Docx;
        AdvancedExportService.ExportAsync(project, docxPath, options).GetAwaiter().GetResult();
        using (var docx = ZipFile.OpenRead(docxPath))
        {
            Assert(docx.GetEntry("word/document.xml") is not null && docx.GetEntry("word/styles.xml") is not null, "DOCX package structure is incomplete.");
            using var documentReader = new StreamReader(docx.GetEntry("word/document.xml")!.Open());
            var documentXml = documentReader.ReadToEnd();
            Assert(documentXml.Contains("章节细纲", StringComparison.Ordinal)
                && documentXml.Contains("暗示失踪发生的准确时刻", StringComparison.Ordinal),
                "DOCX export did not include outline planning content.");
        }

        var epubPath = Path.Combine(directory, "story.epub");
        options.Format = AdvancedExportFormat.Epub;
        AdvancedExportService.ExportAsync(project, epubPath, options).GetAwaiter().GetResult();
        using var epub = ZipFile.OpenRead(epubPath);
        Assert(epub.GetEntry("mimetype") is not null && epub.GetEntry("OEBPS/content.opf") is not null && epub.GetEntry("OEBPS/nav.xhtml") is not null, "EPUB package structure is incomplete.");
        using (var reader = new StreamReader(epub.GetEntry("mimetype")!.Open()))
            Assert(reader.ReadToEnd() == "application/epub+zip", "EPUB mimetype is invalid.");
        var epubText = string.Join('\n', epub.Entries
            .Where(entry => entry.FullName.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase))
            .Select(entry =>
            {
                using var entryReader = new StreamReader(entry.Open());
                return entryReader.ReadToEnd();
            }));
        Assert(epubText.Contains("章节细纲", StringComparison.Ordinal)
            && epubText.Contains("其他钟表也在同一时刻停摆", StringComparison.Ordinal),
            "EPUB export did not include outline planning content.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("TXT 稿件导入识别分卷与章节", () =>
{
    var result = ManuscriptImportService.ParseText("""
        第一卷 雾起

        第一章 来信
        凌晨四点，雾从海面漫进来。

        第二章 灯塔
        灯塔在六点十七分停摆。

        第二卷 潮生

        序章 回声
        潮水把一只旧木箱推上岸。
        """, "雾港来信");
    Assert(result.DetectedChapterHeadings, "TXT 导入没有识别章节标题");
    Assert(result.Project.Volumes.Count == 2, "TXT 导入分卷数量不正确");
    Assert(result.Project.Chapters.Select(chapter => chapter.Title).SequenceEqual(["来信", "灯塔", "回声"]), $"TXT 导入章节标题不正确：{string.Join(" / ", result.Project.Chapters.Select(chapter => chapter.Title))}");
    Assert(result.Project.Chapters[2].VolumeId == result.Project.Volumes[1].Id, "TXT 导入章节没有归入第二卷");
    Assert(result.Project.Chapters[0].Content.Contains("凌晨四点", StringComparison.Ordinal), "TXT 导入正文丢失");
});

Run("Markdown 稿件导入识别标题与章节意图", () =>
{
    var result = ManuscriptImportService.ParseText("""
        # 雾港来信

        ## 第一卷

        ### 第一章 来信
        > 章节意图：让来信自然出现

        正文内容。
        """, "fallback", markdown: true);
    Assert(result.Project.Title == "雾港来信", "Markdown 标题没有回填作品名");
    Assert(result.Project.Volumes.Count == 1 && result.Project.Volumes[0].Title == "第一卷", $"Markdown 分卷没有识别：{string.Join(" / ", result.Project.Volumes.Select(volume => volume.Title))}");
    Assert(result.Project.Chapters.Count == 1 && result.Project.Chapters[0].Title == "来信", "Markdown 章节没有识别");
    Assert(result.Project.Chapters[0].Note == "让来信自然出现", "Markdown 章节意图没有识别");
    Assert(result.Project.Chapters[0].Content == "正文内容。", "Markdown 正文没有保留");
});

Run("DOCX 稿件导入读取标题样式和正文", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(directory, "雾港来信.docx");
    try
    {
        Directory.CreateDirectory(directory);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("word/document.xml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("""
                <?xml version="1.0" encoding="UTF-8"?>
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>雾港来信</w:t></w:r></w:p>
                <w:p><w:pPr><w:pStyle w:val="Heading2"/></w:pPr><w:r><w:t>第一章 来信</w:t></w:r></w:p>
                <w:p><w:r><w:t>凌晨四点，雾从海面漫进来。</w:t></w:r></w:p>
                </w:body></w:document>
                """);
        }
        var result = ManuscriptImportService.ImportAsync(path).GetAwaiter().GetResult();
        Assert(result.FormatLabel == "Word 文档" && result.EncodingLabel == "Office Open XML", "DOCX 格式信息不正确");
        Assert(result.Project.Title == "雾港来信", "DOCX 标题没有回填作品名");
        Assert(result.Project.Chapters.Single().Title == "来信", "DOCX 章节标题没有识别");
        Assert(result.Project.Chapters.Single().Content.Contains("凌晨四点", StringComparison.Ordinal), "DOCX 正文没有读取");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("稿件章节可加入当前小说并合并同名分卷", () =>
{
    var current = ProjectDocument.CreateBlank("当前小说");
    current.Volumes[0].Title = "第一卷";
    current.Chapters[0].Content = "原有正文";
    var import = ManuscriptImportService.ParseText("""
        第一卷
        第一章 新来信
        雾中送来一封新信。

        第二卷
        第二章 潮声
        潮声从旧码头传来。
        """, "外部稿件");
    var result = ManuscriptImportApplicationService.Apply(import, current, new ManuscriptImportPlan
    {
        Destination = ManuscriptImportDestination.CurrentProject,
        VolumePlacement = ManuscriptVolumePlacement.PreserveSourceVolumes,
        SelectedChapterIds = import.Project.Chapters.Select(chapter => chapter.Id).ToList(),
    });

    Assert(result.Project == current && result.ImportedChapterCount == 2,
        $"稿件章节没有加入当前小说：解析 {import.Project.Chapters.Count} 章，应用 {result.ImportedChapterCount} 章");
    Assert(current.Volumes.Count == 2 && result.CreatedVolumeCount == 1, "同名分卷没有合并或新分卷没有创建");
    Assert(current.Chapters.Count == 3 && current.ActiveChapter.Title == "新来信", "导入章节顺序或当前章节不正确");
    Assert(current.Chapters.Skip(1).All(chapter => import.Project.Chapters.All(source => source.Id != chapter.Id)),
        "导入章节沿用了源稿件 ID");
    Assert(current.Chapters.Single(chapter => chapter.Title == "潮声").VolumeId == current.Volumes[1].Id,
        "第二卷章节落入了错误分卷");
});

Run("稿件可追加或覆盖当前章节并维护审校定位", () =>
{
    var current = ProjectDocument.CreateBlank("当前小说");
    var chapter = current.ActiveChapter;
    chapter.Content = "旧正文";
    current.ReviewByChapter[chapter.Id] =
    [
        new ReviewIssue { Index = 0, Excerpt = "旧正文", Decision = ReviewIssueDecision.Pending },
    ];
    _ = ChapterAnnotationService.Add(chapter, 0, 3, "保留批注");
    var import = ManuscriptImportService.ParseText("新正文", "单章稿件");
    var selectedIds = import.Project.Chapters.Select(item => item.Id).ToList();

    var appended = ManuscriptImportApplicationService.Apply(import, current, new ManuscriptImportPlan
    {
        Destination = ManuscriptImportDestination.CurrentChapter,
        ChapterWriteMode = ManuscriptChapterWriteMode.Append,
        TargetChapterId = chapter.Id,
        SelectedChapterIds = selectedIds,
    });
    Assert(chapter.Content == $"旧正文{Environment.NewLine}{Environment.NewLine}新正文",
        "稿件正文没有按段落追加到当前章节");
    Assert(current.ReviewByChapter[chapter.Id].Count == 1 && chapter.Annotations.Single().Start == 0,
        "追加正文破坏了原有审校结果或批注定位");
    Assert(!appended.ReplacedChapterContent, "追加模式被错误标记为覆盖");

    var replaced = ManuscriptImportApplicationService.Apply(import, current, new ManuscriptImportPlan
    {
        Destination = ManuscriptImportDestination.CurrentChapter,
        ChapterWriteMode = ManuscriptChapterWriteMode.Replace,
        TargetChapterId = chapter.Id,
        SelectedChapterIds = selectedIds,
    });
    Assert(chapter.Content == "新正文" && replaced.ReplacedChapterContent, "当前章节正文没有被覆盖");
    Assert(current.ReviewByChapter[chapter.Id].Count == 0, "覆盖正文后仍保留了失效的审校定位");
    Assert(chapter.Annotations.Single().Status == AnnotationStatus.NeedsReview,
        "覆盖正文后没有标记受影响的批注");
});

Run("稿件可筛选章节后创建独立小说", () =>
{
    var current = ProjectDocument.CreateBlank("当前小说");
    var import = ManuscriptImportService.ParseText("""
        第一章 保留
        保留正文。

        第二章 排除
        排除正文。
        """, "外部稿件");
    var result = ManuscriptImportApplicationService.Apply(import, current, new ManuscriptImportPlan
    {
        Destination = ManuscriptImportDestination.NewProject,
        ProjectTitle = "筛选后的小说",
        SelectedChapterIds = [import.Project.Chapters[0].Id],
    });
    Assert(result.Project != current && result.Project.Title == "筛选后的小说", "没有创建独立小说");
    Assert(result.Project.Chapters.Count == 1 && result.Project.Chapters[0].Title == "保留",
        "未选择的章节仍被导入新小说");
    Assert(result.Project.Volumes.Count == 1 && result.Project.ActiveChapterId == result.Project.Chapters[0].Id,
        "新小说分卷或当前章节无效");
});

Run("Update manifest checks, downloads and verifies an installer", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var installerBytes = Encoding.UTF8.GetBytes("verified installer payload");
        var sha256 = Convert.ToHexString(SHA256.HashData(installerBytes));
        var manifest = new AppUpdateManifest
        {
            Version = "1.5.0",
            VersionCode = 15,
            ReleaseDate = new DateTimeOffset(2026, 8, 5, 0, 0, 0, TimeSpan.Zero),
            ReleaseNotes = "Update center and editing experience",
            InstallerUrl = "https://updates.example.test/Inkstone-Setup-1.5.0-win-x64.exe",
            Sha256 = sha256,
            InstallerSizeBytes = installerBytes.Length,
            MinimumSupportedVersion = "1.3.0",
            IsInstallerSigned = false,
        };
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri?.AbsolutePath.EndsWith(".json", StringComparison.Ordinal) == true)
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(installerBytes),
            };
        }));
        using var service = new AppUpdateService(httpClient);
        var check = service.CheckAsync(
            "https://updates.example.test/update.json", "1.4.0", 14).GetAwaiter().GetResult();
        Assert(check.IsUpdateAvailable && !check.IsMandatory, "Valid update was not detected.");
        var path = service.DownloadInstallerAsync(check.Manifest, directory).GetAwaiter().GetResult();
        Assert(File.Exists(path), "Verified installer was not retained.");
        Assert(File.ReadAllBytes(path).SequenceEqual(installerBytes), "Downloaded installer content changed.");
        Assert(AppUpdateService.VerifySha256Async(path, sha256).GetAwaiter().GetResult(), "Installer hash verification failed.");
        Assert(AppUpdateService.VerifyDownloadedPackageAsync(check.Manifest, path).GetAwaiter().GetResult(),
            "A complete cached installer was not reusable.");
        check.Manifest.InstallerSizeBytes++;
        Assert(!AppUpdateService.VerifyDownloadedPackageAsync(check.Manifest, path).GetAwaiter().GetResult(),
            "A cached installer with the wrong size was reused.");
        check.Manifest.InstallerSizeBytes--;
        var apkPath = service.DownloadPackageAsync(
            check.Manifest, directory, "Inkstone-Android-1.5.0.apk").GetAwaiter().GetResult();
        Assert(Path.GetFileName(apkPath) == "Inkstone-Android-1.5.0.apk", "Platform package name was not preserved.");
        Assert(File.ReadAllBytes(apkPath).SequenceEqual(installerBytes), "Platform package content changed.");

        var mandatory = AppUpdateService.CreateCheckResult(WithMinimumVersion("1.4.1"), "1.4.0");
        Assert(mandatory.IsMandatory, "Minimum supported version did not require an update.");
        var rejected = false;
        try { AppUpdateService.ValidateHttpsUri("http://updates.example.test/update.json", "feed"); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "An insecure HTTP update feed was accepted.");

        Assert(
            AppUpdateService.ValidateUpdateUri("http://127.0.0.1:8765/update.json", "feed").IsLoopback,
            "The adb reverse loopback feed was rejected.");
        Assert(
            AppUpdateService.ValidateUpdateUri("http://localhost:8765/update.json", "feed").IsLoopback,
            "The localhost update feed was rejected.");
        foreach (var insecureFeed in new[]
                 {
                     "http://updates.example.test/update.json",
                     "http://192.168.1.20/update.json",
                     "http://localhost.example.test/update.json",
                     "http://localhost@updates.example.test/update.json",
                 })
        {
            rejected = false;
            try { _ = AppUpdateService.ValidateUpdateUri(insecureFeed, "feed"); }
            catch (InvalidDataException) { rejected = true; }
            Assert(rejected, $"A non-loopback HTTP update feed was accepted: {insecureFeed}");
        }

        AppUpdateManifest WithMinimumVersion(string minimum) => new()
        {
            Version = manifest.Version,
            VersionCode = manifest.VersionCode,
            ReleaseDate = manifest.ReleaseDate,
            ReleaseNotes = manifest.ReleaseNotes,
            InstallerUrl = manifest.InstallerUrl,
            Sha256 = manifest.Sha256,
            InstallerSizeBytes = manifest.InstallerSizeBytes,
            MinimumSupportedVersion = minimum,
            IsInstallerSigned = manifest.IsInstallerSigned,
        };
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Update redirects cannot downgrade HTTPS or escape loopback HTTP", () =>
{
    var manifest = new AppUpdateManifest
    {
        Version = "1.5.0",
        VersionCode = 15,
        InstallerUrl = "https://updates.example.test/Inkstone-Android.apk",
        Sha256 = new string('A', 64),
    };
    var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    AssertRejectedRedirect(
        "https://updates.example.test/update.json",
        "http://127.0.0.1:8765/update.json",
        "An HTTPS feed redirect was allowed to downgrade to loopback HTTP.");
    AssertRejectedRedirect(
        "http://127.0.0.1:8765/update.json",
        "http://updates.example.test/update.json",
        "A loopback feed redirect escaped to external HTTP.");
    AssertRejectedRedirect(
        "http://127.0.0.1:8765/update.json",
        "https://updates.example.test/update.json",
        "A loopback feed redirect escaped the deterministic local channel.");

    void AssertRejectedRedirect(string source, string destination, string failureMessage)
    {
        using var client = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, destination),
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }));
        using var service = new AppUpdateService(client);
        var rejected = false;
        try { _ = service.CheckAsync(source, "1.4.0", 14).GetAwaiter().GetResult(); }
        catch (InvalidDataException) { rejected = true; }
        Assert(rejected, failureMessage);
    }
});

Run("Android update versions require versionName and versionCode to move together", () =>
{
    var manifest = CreateManifest("1.5.0", 15);
    var update = AppUpdateService.CreateCheckResult(manifest, "1.4.0", 14);
    Assert(update.IsUpdateAvailable, "A consistently newer Android update was not detected.");

    var current = AppUpdateService.CreateCheckResult(CreateManifest("1.4.0", 14), "1.4.0", 14);
    Assert(!current.IsUpdateAvailable, "The current Android build was incorrectly reported as an update.");

    var missingCodeRejected = false;
    try { _ = AppUpdateService.CreateCheckResult(CreateManifest("1.5.0", null), "1.4.0", 14); }
    catch (InvalidDataException) { missingCodeRejected = true; }
    Assert(missingCodeRejected, "An Android update without versionCode was accepted.");

    var staleCodeRejected = false;
    try { _ = AppUpdateService.CreateCheckResult(CreateManifest("1.5.0", 14), "1.4.0", 14); }
    catch (InvalidDataException) { staleCodeRejected = true; }
    Assert(staleCodeRejected, "A newer versionName with a stale versionCode was accepted.");

    var staleNameRejected = false;
    try { _ = AppUpdateService.CreateCheckResult(CreateManifest("1.4.0", 15), "1.4.0", 14); }
    catch (InvalidDataException) { staleNameRejected = true; }
    Assert(staleNameRejected, "A newer versionCode with a stale versionName was accepted.");

    var desktopCompatible = AppUpdateService.CreateCheckResult(CreateManifest("1.5.0", null), "1.4.0");
    Assert(desktopCompatible.IsUpdateAvailable, "A legacy Windows manifest without versionCode stopped working.");

    static AppUpdateManifest CreateManifest(string version, long? versionCode) => new()
    {
        Version = version,
        VersionCode = versionCode,
        InstallerUrl = "https://updates.example.test/Inkstone-Android.apk",
        Sha256 = new string('A', 64),
    };
});

Run("Update download times out only when network progress stalls", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    var manifest = new AppUpdateManifest
    {
        Version = "1.5.0",
        VersionCode = 15,
        InstallerUrl = "https://updates.example.test/Inkstone-Android.apk",
        Sha256 = new string('A', 64),
    };
    try
    {
        using var stalledClient = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingReadStream()),
        }));
        using var stalledService = new AppUpdateService(stalledClient);
        var timedOut = false;
        try
        {
            _ = stalledService.DownloadPackageAsync(
                manifest,
                directory,
                "Inkstone-Android-1.5.0.apk",
                inactivityTimeout: TimeSpan.FromMilliseconds(50)).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            timedOut = true;
        }
        Assert(timedOut, "A stalled update body did not hit the inactivity timeout.");
        Assert(!Directory.EnumerateFiles(directory, "*.download").Any(), "A timed-out partial update was not cleaned up.");

        using var userCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        var cancelledByUser = false;
        try
        {
            _ = stalledService.DownloadPackageAsync(
                manifest,
                directory,
                "Inkstone-Android-1.5.0.apk",
                cancellationToken: userCancellation.Token,
                inactivityTimeout: TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            cancelledByUser = true;
        }
        Assert(cancelledByUser, "User cancellation was incorrectly converted into a timeout.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Update request errors have actionable messages", () =>
{
    var notFound = AppUpdateService.GetFriendlyErrorMessage(
        new HttpRequestException("missing", null, HttpStatusCode.NotFound));
    Assert(notFound.Contains("404", StringComparison.Ordinal), "HTTP 404 was not identified.");

    var forbidden = AppUpdateService.GetFriendlyErrorMessage(
        new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden));
    Assert(forbidden.Contains("403", StringComparison.Ordinal), "HTTP 403 was not identified.");

    var timeout = AppUpdateService.GetFriendlyErrorMessage(new TimeoutException());
    Assert(timeout.Contains("超时", StringComparison.Ordinal), "Timeout was not identified.");

    var offline = AppUpdateService.GetFriendlyErrorMessage(new HttpRequestException("offline"));
    Assert(offline.Contains("网络不可用", StringComparison.Ordinal), "Unavailable network was not identified.");
});

Run("Global update and editor settings round-trip", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var updateStore = new AppUpdateSettingsStore(directory);
        updateStore.SaveAsync(new AppUpdateSettings
        {
            FeedUrl = "https://updates.example.test/update.json",
            AutomaticChecksEnabled = true,
            CheckIntervalHours = 24,
        }).GetAwaiter().GetResult();
        var update = updateStore.LoadAsync().GetAwaiter().GetResult();
        Assert(update.CheckIntervalHours == 24 && update.FeedUrl.StartsWith("https://", StringComparison.Ordinal), "Update settings did not round-trip.");

        var editorStore = new EditorPreferencesStore(directory);
        editorStore.SaveAsync(new EditorPreferences
        {
            FontFamily = "KaiTi",
            FontSize = 20,
            LineHeight = 40,
            ContentWidth = 840,
            TypewriterMode = true,
            AutoIndentNewParagraph = true,
        }).GetAwaiter().GetResult();
        var editor = editorStore.LoadAsync().GetAwaiter().GetResult();
        Assert(editor.FontFamily == "KaiTi" && editor.ContentWidth == 840, "Editor layout preferences did not round-trip.");
        Assert(editor.TypewriterMode && editor.AutoIndentNewParagraph, "Editor behavior preferences did not round-trip.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("Chapter find and replace keeps match boundaries stable", () =>
{
    const string text = "雾港来信。雾港无雨。雾港灯塔。";
    var matches = ChapterTextEditingService.FindAll(text, "雾港");
    Assert(matches.SequenceEqual([0, 5, 10]), "Chapter search returned incorrect match positions.");
    var replaced = ChapterTextEditingService.ReplaceAll(text, "雾港", "临川");
    Assert(replaced.ReplacementCount == 3 && replaced.Text == "临川来信。临川无雨。临川灯塔。", "Chapter replace-all changed incorrect text.");
});

Run("Editor preferences clamp unsafe mobile slider combinations", () =>
{
    var preferences = EditorPreferences.Normalize(new EditorPreferences
    {
        FontSize = 40,
        LineHeight = 22,
        ContentWidth = 2000,
        TypewriterMode = true,
        AutoIndentNewParagraph = true,
    });
    Assert(preferences.FontSize == 26, "Editor font size was not clamped to the supported maximum.");
    Assert(preferences.LineHeight == 32, "Line height must remain at least six points above font size.");
    Assert(preferences.ContentWidth == 980, "Editor content width was not clamped to the supported maximum.");
    Assert(preferences.TypewriterMode && preferences.AutoIndentNewParagraph, "Editor behavior flags changed during normalization.");
});

Run("v12 书库迁移到当前资料架构", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), $"inkstone-series-migration-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    try
    {
        var path = Path.Combine(directory, "library-v12.json");
        var project = ProjectDocument.CreateBlank("旧版作品");
        project.SchemaVersion = 12;
        project.KnowledgeEntries.Add(new KnowledgeEntry { Name = "旧人物" });
        var library = LibraryDocument.FromProject(project);
        library.SchemaVersion = 12;
        File.WriteAllText(path, JsonSerializer.Serialize(library));

        var migrated = new ProjectStorage(directory).ImportLibraryBackupAsync(path).GetAwaiter().GetResult();
        Assert(migrated.SchemaVersion == DocumentSchema.CurrentVersion
               && migrated.ActiveProject.SchemaVersion == DocumentSchema.CurrentVersion,
            $"v12 数据没有升级到 v{DocumentSchema.CurrentVersion}");
        Assert(migrated.Series.Count == 0, "迁移不应擅自创建系列");
        Assert(migrated.ActiveProject.KnowledgeEntries.Single().Tags.Count == 0, "旧资料没有补齐新字段");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("系列成员与共享资料提升", () =>
{
    var first = ProjectDocument.CreateBlank("第一部");
    var second = ProjectDocument.CreateBlank("第二部");
    var person = new KnowledgeEntry
    {
        Name = "林砚",
        Tags = ["主角", "雾港"],
        CustomFields = [new KnowledgeCustomField { Name = "年龄", Value = "24" }],
    };
    first.KnowledgeEntries.Add(person);
    var library = new LibraryDocument { ActiveProjectId = first.Id, Projects = [first, second] };
    var series = SeriesLibraryService.CreateSeries(library, "雾港纪事", "同一世界观");

    Assert(SeriesLibraryService.AddProject(library, series.Id, first.Id), "第一部加入系列失败");
    Assert(SeriesLibraryService.AddProject(library, series.Id, second.Id), "第二部加入系列失败");
    var promoted = SeriesLibraryService.PromoteProjectEntry(library, first.Id, person.Id);
    Assert(promoted == person && first.KnowledgeEntries.Count == 0, "资料没有从作品提升到系列");
    Assert(SeriesLibraryService.GetCombinedKnowledge(library, second).Single().Name == "林砚", "系列成员没有读取共享资料");
    Assert(SeriesLibraryService.Search(series, "24", tag: "主角").Single() == person, "标签或自定义字段筛选失败");
    var combined = SeriesLibraryService.GetCombinedKnowledge(library, second);
    var request = new InspirationGenerationRequest(InspirationMode.Character, "", false, false, true);
    var context = InspirationContextBuilder.Build(second, second.ActiveChapter, request, combined);
    Assert(context.Text.Contains("林砚", StringComparison.Ordinal) && context.KnowledgeEntryIds.Contains(person.Id),
        "AI 灵感上下文没有包含系列共享资料");
    second.LastConsistencyReport = new ConsistencyReport
    {
        SourceFingerprint = ProjectConsistencyService.ComputeFingerprint(second, combined),
    };
    Assert(!ProjectConsistencyService.IsStale(second, combined), "新生成的系列一致性指纹被误判为过期");
    person.Notes = "新增共享设定";
    Assert(ProjectConsistencyService.IsStale(second, combined), "共享设定变化没有使一致性报告过期");

    Assert(SeriesLibraryService.RemoveProject(library, series.Id, second.Id), "移出系列失败");
    Assert(second.SeriesId.Length == 0 && !series.ProjectIds.Contains(second.Id), "作品和系列成员关系不一致");
});

Run("系列人物关系阻止家谱循环并清理孤立关系", () =>
{
    var library = LibraryDocument.FromProject(ProjectDocument.CreateBlank("家谱测试"));
    var series = SeriesLibraryService.CreateSeries(library, "家族");
    var grandparent = new KnowledgeEntry { Name = "祖辈" };
    var parent = new KnowledgeEntry { Name = "父辈" };
    var child = new KnowledgeEntry { Name = "子辈" };
    series.KnowledgeEntries.AddRange([grandparent, parent, child]);
    SeriesLibraryService.AddRelationship(library, series.Id, grandparent.Id, parent.Id, KnowledgeRelationshipType.Parent);
    SeriesLibraryService.AddRelationship(library, series.Id, parent.Id, child.Id, KnowledgeRelationshipType.Parent);

    Assert(SeriesLibraryService.WouldCreateParentCycle(series, child.Id, grandparent.Id), "没有识别家谱循环");
    var rejected = false;
    try
    {
        SeriesLibraryService.AddRelationship(library, series.Id, child.Id, grandparent.Id, KnowledgeRelationshipType.Parent);
    }
    catch (InvalidOperationException)
    {
        rejected = true;
    }
    Assert(rejected, "循环家谱关系没有被拒绝");
    Assert(SeriesLibraryService.DeleteEntry(library, series.Id, parent.Id), "删除共享人物失败");
    Assert(series.Relationships.Count == 0, "删除人物后仍残留孤立关系");
});

Run("系列资料工作区拆分存储往返", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), $"inkstone-series-workspace-{Guid.NewGuid():N}");
    try
    {
        var project = ProjectDocument.CreateBlank("系列首部");
        var library = LibraryDocument.FromProject(project);
        var series = SeriesLibraryService.CreateSeries(library, "长夜系列", "跨作品资料");
        SeriesLibraryService.AddProject(library, series.Id, project.Id);
        var first = new KnowledgeEntry
        {
            Name = "沈灯",
            Tags = ["守夜人"],
            AvatarImageData = "AQID",
            AvatarImageMimeType = "image/png",
            CustomFields = [new KnowledgeCustomField { Name = "阵营", Value = "巡夜司" }],
        };
        var second = new KnowledgeEntry { Name = "沈岚" };
        series.KnowledgeEntries.AddRange([first, second]);
        SeriesLibraryService.AddRelationship(
            library, series.Id, first.Id, second.Id, KnowledgeRelationshipType.Sibling, "姐弟");

        var storage = new ProjectStorage(directory);
        storage.SaveLibrary(library);
        var loaded = storage.LoadLibraryAsync().GetAwaiter().GetResult();
        var loadedSeries = loaded.Series.Single();
        Assert(loadedSeries.ProjectIds.SequenceEqual([project.Id]) && loaded.ActiveProject.SeriesId == loadedSeries.Id,
            "系列成员关系没有往返");
        Assert(loadedSeries.KnowledgeEntries.Single(item => item.Id == first.Id).CustomFields.Single().Value == "巡夜司",
            "共享资料扩展字段没有往返");
        Assert(loadedSeries.Relationships.Single().Label == "姐弟", "人物关系没有往返");
        Assert(File.Exists(Path.Combine(directory, "Workspace", "series", series.Id, "relationships.json")),
            "系列关系没有独立写入工作区");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("番茄章节字数边界遵循公开规则", () =>
{
    var provider = new FanqieAssistedPublishingProvider();
    var project = ProjectDocument.CreateBlank("字数边界测试");
    var chapter = project.ActiveChapter;
    chapter.Title = "边界章节";

    chapter.Content = new string('字', 999);
    var tooShort = provider.ValidateChapter(project, chapter);
    Assert(!tooShort.CanContinue
           && tooShort.Issues.Any(issue => issue.Code == "fanqie.chapter.too-short"
                                           && issue.Severity == PublishingValidationSeverity.Error),
        "999 字章节应被番茄规则拒绝为过短");

    chapter.Content = new string('字', 1_000);
    var minimum = provider.ValidateChapter(project, chapter);
    Assert(minimum.CanContinue
           && minimum.Issues.All(issue => issue.Code != "fanqie.chapter.too-short"
                                           && issue.Code != "fanqie.chapter.too-long"),
        "1,000 字章节应通过番茄字数边界校验");

    chapter.Content = new string('字', 50_001);
    var tooLong = provider.ValidateChapter(project, chapter);
    Assert(!tooLong.CanContinue
           && tooLong.Issues.Any(issue => issue.Code == "fanqie.chapter.too-long"
                                           && issue.Severity == PublishingValidationSeverity.Error),
        "50,001 字章节应被番茄规则拒绝为过长");
});

Run("番茄发布稿件规范化不修改源章节", () =>
{
    var provider = new FanqieAssistedPublishingProvider();
    var project = ProjectDocument.CreateBlank("稿件规范化测试");
    var chapter = project.ActiveChapter;
    const string originalTitle = "  第一章  ";
    const string originalContent = "  第一段  \r\n\r\n  第二段 \n\n\n 第三段  ";
    chapter.Title = originalTitle;
    chapter.Content = originalContent;

    var prepared = provider.PrepareChapter(project, chapter, new PublishingTarget());
    var expectedContent = string.Join(
        Environment.NewLine + Environment.NewLine,
        "第一段", "第二段", "第三段");

    Assert(prepared.Title == "第一章" && prepared.Content == expectedContent,
        "发布稿件没有统一段落空行或清理首尾空白");
    Assert(chapter.Title == originalTitle && chapter.Content == originalContent,
        "准备发布稿件不应直接修改源章节");
});

Run("番茄辅助发布要求用户完成外部操作", () =>
{
    var provider = new FanqieAssistedPublishingProvider();
    var project = ProjectDocument.CreateBlank("辅助发布测试");
    project.ActiveChapter.Content = new string('字', 1_000);

    var result = provider.PublishChapterAsync(
        project,
        project.ActiveChapter,
        new PublishingTarget()).GetAwaiter().GetResult();

    Assert(result.Disposition == PublishingOperationDisposition.ExternalActionRequired,
        "番茄辅助发布不应伪装成已完成的直连发布");
    Assert(result.ActionUrl == FanqieAssistedPublishingProvider.AuthorPortalUrl,
        "辅助发布结果应指向番茄官方作者后台");
});

Run("发布平台目录覆盖国内外常用平台", () =>
{
    var registry = PublishingProviderRegistry.CreateDefault();
    var ids = registry.Providers
        .Select(provider => provider.Descriptor.Id)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    Assert(ids.IsSupersetOf([
            PublishingPlatformIds.Fanqie,
            PublishingPlatformIds.Qidian,
            PublishingPlatformIds.Jinjiang,
            PublishingPlatformIds.Zongheng,
            PublishingPlatformIds.SeventeenK,
            PublishingPlatformIds.RoyalRoad,
            PublishingPlatformIds.Wattpad,
            PublishingPlatformIds.ScribbleHub,
            PublishingPlatformIds.Tapas,
            PublishingPlatformIds.Webnovel,
        ]),
        "发布平台目录缺少要求的国内或国际平台");
    Assert(registry.Providers.All(provider =>
               provider.Descriptor.ConnectionMode == PublishingConnectionMode.Assisted
               && provider.Descriptor.Capabilities.HasFlag(PublishingProviderCapabilities.AssistedPreparation)
               && Uri.TryCreate(provider.Descriptor.AuthorPortalUrl, UriKind.Absolute, out var uri)
               && uri.Scheme == Uri.UriSchemeHttps),
        "没有公开发布 API 的内置平台必须保持为 HTTPS 辅助发布");
    Assert(registry.GetRequired(PublishingPlatformIds.RoyalRoad).Descriptor.CountUnit == PublishingCountUnit.Words,
        "国际平台应按词显示稿件长度");
});

Run("自定义辅助发布平台执行配置规则", () =>
{
    var definition = new PublishingPlatformDefinition
    {
        Id = "custom-test-platform",
        DisplayName = "测试平台",
        Region = "国际",
        AuthorPortalUrl = "https://publisher.example.test/dashboard",
        HelpUrl = "https://publisher.example.test/help",
        CountUnit = PublishingCountUnit.Words,
        MaximumTitleUnits = 2,
        MinimumContentUnits = 3,
        MaximumContentUnits = 5,
        RemindAboutSynopsis = false,
        RemindAboutCover = false,
    };
    var provider = new ConfigurableAssistedPublishingProvider(definition);
    var project = ProjectDocument.CreateBlank("自定义平台测试");
    project.ActiveChapter.Title = "One two three";
    project.ActiveChapter.Content = "one two";

    var invalid = provider.ValidateChapter(project, project.ActiveChapter);
    Assert(!invalid.CanContinue
           && invalid.Issues.Any(issue => issue.Code.EndsWith("title-too-long", StringComparison.Ordinal))
           && invalid.Issues.Any(issue => issue.Code.EndsWith("too-short", StringComparison.Ordinal)),
        "自定义标题上限或正文下限没有生效");

    project.ActiveChapter.Title = "One two";
    project.ActiveChapter.Content = "one two three";
    var prepared = provider.PrepareChapter(project, project.ActiveChapter, new PublishingTarget());
    var operation = provider.PublishChapterAsync(
        project, project.ActiveChapter, new PublishingTarget()).GetAwaiter().GetResult();
    Assert(prepared.Validation.CanContinue && prepared.CharacterCount == 3,
        "按词平台没有正确计算规范稿长度");
    Assert(operation.Disposition == PublishingOperationDisposition.ExternalActionRequired
           && operation.ActionUrl == definition.AuthorPortalUrl,
        "自定义平台不应伪装成直连发布");
});

Run("自定义发布平台配置安全往返", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-publishing-platforms", Guid.NewGuid().ToString("N"));
    try
    {
        var definition = new PublishingPlatformDefinition
        {
            Id = "custom-author-site",
            DisplayName = "作者站",
            Region = "自定义",
            AuthorPortalUrl = "https://author.example.test/works/",
            HelpUrl = "https://author.example.test/help/",
            CountUnit = PublishingCountUnit.Words,
            MinimumContentUnits = 600,
            MaximumContentUnits = 4_000,
            MaximumTitleUnits = 80,
        };
        var store = new PublishingPlatformSettingsStore(directory);
        store.SaveAsync([definition]).GetAwaiter().GetResult();
        var loaded = store.LoadAsync().GetAwaiter().GetResult().Single();
        var registry = PublishingProviderRegistry.CreateDefault([loaded]);
        var customProvider = registry.GetRequired(definition.Id);
        var json = File.ReadAllText(store.FilePath);

        Assert(loaded.Id == definition.Id
               && loaded.DisplayName == definition.DisplayName
               && loaded.MinimumContentUnits == 600
               && loaded.MaximumContentUnits == 4_000,
            "自定义平台字段没有完整往返");
        Assert(customProvider.Descriptor.IsCustom
               && customProvider.Descriptor.CountUnit == PublishingCountUnit.Words,
            "自定义平台没有注册为按词辅助发布适配器");
        Assert(!json.Contains("password", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("cookie", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("token", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("secret", StringComparison.OrdinalIgnoreCase),
            "自定义发布平台配置不应包含登录凭据字段");
        Assert(!PublishingPlatformSettingsStore.TryNormalizeWebUrl(
                   "https://author:password@author.example.test/", out _),
            "作者后台地址不应接受内嵌用户名或密码");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("发布状态可往返并识别发布后修改", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-publishing-state", Guid.NewGuid().ToString("N"));
    try
    {
        var project = ProjectDocument.CreateBlank("发布状态测试");
        project.ActiveChapter.Content = new string('字', 1_000);
        var provider = new FanqieAssistedPublishingProvider();
        var projectState = new PublishingProjectState { ProjectId = project.Id };
        var target = PublishingService.EnsureTarget(projectState, provider);
        PublishingService.UpdateTargetMapping(projectState, target, "作者账号", "book-42", "发布状态测试");
        PublishingService.MarkPublished(
            projectState,
            target,
            project.ActiveChapter,
            remoteChapterId: "chapter-7",
            publishedAt: new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(8)));

        var store = new PublishingStateStore(directory);
        store.SaveProjectAsync(projectState).GetAwaiter().GetResult();
        var loaded = store.LoadProjectAsync(project.Id).GetAwaiter().GetResult();
        var loadedTarget = loaded.Targets.Single();
        var loadedChapter = loadedTarget.Chapters.Single();

        Assert(loadedTarget.ProviderId == PublishingPlatformIds.Fanqie
               && loadedTarget.AccountLabel == "作者账号"
               && loadedTarget.RemoteBookId == "book-42",
            "发布平台映射没有完整往返");
        Assert(loadedChapter.Status == PublishingChapterStatus.Published
               && loadedChapter.RemoteChapterId == "chapter-7"
               && loadedChapter.PublishedContentHash.Length == 64,
            "章节发布状态或内容指纹没有完整往返");
        Assert(PublishingService.GetDisplayStatus(loadedTarget, project.ActiveChapter)
               == PublishingChapterDisplayStatus.Published,
            "未修改的已发布章节没有恢复为已发布状态");

        project.ActiveChapter.Content += "正文修改";
        Assert(PublishingService.GetDisplayStatus(loadedTarget, project.ActiveChapter)
               == PublishingChapterDisplayStatus.Changed,
            "已发布章节修改正文后没有派生为待同步状态");

        var json = File.ReadAllText(store.FilePath);
        Assert(!json.Contains("password", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("token", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("secret", StringComparison.OrdinalIgnoreCase),
            "发布状态文件不应包含密码、令牌或密钥字段");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("发布平台浏览器账号只保存备注和绑定状态", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-publishing-browser-account", Guid.NewGuid().ToString("N"));
    try
    {
        var store = new PublishingBrowserAccountStore(directory);
        store.SaveAsync(new PublishingBrowserAccount
        {
            ProviderId = PublishingPlatformIds.Fanqie,
            AccountLabel = "主笔账号",
            IsBound = true,
        }).GetAwaiter().GetResult();

        var loaded = store.LoadAsync(PublishingPlatformIds.Fanqie).GetAwaiter().GetResult();
        var json = File.ReadAllText(store.FilePath);
        Assert(loaded.IsBound
               && loaded.AccountLabel == "主笔账号"
               && loaded.BoundAt is not null,
            "番茄浏览器账号备注与绑定状态未往返保存");
        Assert(!json.Contains("password", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("cookie", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("token", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("secret", StringComparison.OrdinalIgnoreCase),
            "浏览器账号状态文件不应保存登录凭据");

        loaded.IsBound = false;
        store.SaveAsync(loaded).GetAwaiter().GetResult();
        var unbound = store.LoadAsync(PublishingPlatformIds.Fanqie).GetAwaiter().GetResult();
        Assert(!unbound.IsBound && unbound.BoundAt is null,
            "解除绑定后仍保留为已绑定状态");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("云备份设置往返且不写入敏感凭据", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-cloud-settings", Guid.NewGuid().ToString("N"));
    try
    {
        var store = new CloudBackupSettingsStore(directory);
        var settings = new CloudBackupSettings
        {
            Enabled = true,
            AutoUploadEnabled = true,
            ProviderId = CloudBackupProviderIds.WebDav,
            WebDavEndpoint = "https://dav.example.test/storage/",
            RemoteFolder = "Inkstone Backups/Novel",
            AccountLabel = "测试账号",
        };
        store.SaveAsync(settings).GetAwaiter().GetResult();
        var loaded = store.LoadAsync().GetAwaiter().GetResult();
        var json = File.ReadAllText(store.FilePath);

        Assert(loaded.Enabled
               && loaded.ProviderId == CloudBackupProviderIds.WebDav
               && loaded.RemoteFolder == "Inkstone Backups/Novel",
            "云备份设置没有完整往返");
        Assert(!json.Contains("accessToken", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("refreshToken", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("password", StringComparison.OrdinalIgnoreCase)
               && !json.Contains("userName", StringComparison.OrdinalIgnoreCase),
            "云备份设置文件不应包含令牌、密码或用户名");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

Run("OneDrive 设备码等待后连接并轮换刷新令牌", () =>
{
    var tokenCalls = 0;
    var progressEvents = new List<CloudBackupProgress>();
    using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
    {
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        if (path.EndsWith("/devicecode", StringComparison.Ordinal))
            return JsonResponse(HttpStatusCode.OK,
                """{"device_code":"device-1","user_code":"ABCD-EFGH","verification_uri":"https://microsoft.com/devicelogin","expires_in":900,"interval":1,"message":"请登录"}""");
        if (path.EndsWith("/token", StringComparison.Ordinal))
        {
            tokenCalls++;
            return tokenCalls == 1
                ? JsonResponse(HttpStatusCode.BadRequest, """{"error":"authorization_pending"}""")
                : JsonResponse(HttpStatusCode.OK,
                    """{"access_token":"access-2","refresh_token":"refresh-2","expires_in":3600}""");
        }
        if (path.EndsWith("/me", StringComparison.Ordinal))
            return JsonResponse(HttpStatusCode.OK, """{"displayName":"测试作者"}""");
        if (path.EndsWith("/me/drive/special/approot", StringComparison.Ordinal))
            return JsonResponse(HttpStatusCode.OK, """{"name":"Apps/Inkstone"}""");
        return JsonResponse(HttpStatusCode.NotFound, "{}");
    }));
    // Avoid a real delay while preserving cancellation behavior.
    using var fastProvider = new OneDriveCloudBackupProvider(
        httpClient,
        (_, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        },
        () => new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.Zero));
    var result = fastProvider.ConnectAsync(
        new CloudBackupConnectionOptions
        {
            ProviderId = CloudBackupProviderIds.OneDrive,
            ClientId = "client-id",
        },
        progress: new ImmediateProgress<CloudBackupProgress>(progressEvents.Add)).GetAwaiter().GetResult();

    Assert(result.IsSuccess && result.Value?.AccountDisplayName == "测试作者", "OneDrive 设备码登录没有完成");
    Assert(tokenCalls == 2, "authorization_pending 后应继续轮询令牌");
    Assert(progressEvents.Any(item => item.DeviceAuthorization?.UserCode == "ABCD-EFGH"),
        "设备码没有通过进度事件返回给界面");
    Assert(fastProvider.CurrentCredential?.RefreshToken == "refresh-2", "刷新令牌轮换没有保留");
});

Run("OneDrive 静默恢复失败时不请求设备码", () =>
{
    var requestedPaths = new List<string>();
    using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
    {
        requestedPaths.Add(request.RequestUri?.AbsolutePath ?? string.Empty);
        return JsonResponse(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
    }));
    using var provider = new OneDriveCloudBackupProvider(httpClient);
    var result = provider.ConnectAsync(
        new CloudBackupConnectionOptions
        {
            ProviderId = CloudBackupProviderIds.OneDrive,
            ClientId = "client-id",
            AllowInteractiveAuthentication = false,
        },
        new CloudBackupCredential { RefreshToken = "expired-refresh-token" }).GetAwaiter().GetResult();

    Assert(!result.IsSuccess && result.ErrorCode == CloudBackupErrorCode.AuthenticationRequired,
        "静默恢复失败应明确要求用户重新登录");
    Assert(requestedPaths.All(path => !path.EndsWith("/devicecode", StringComparison.Ordinal)),
        "启动时静默恢复不应触发设备码登录");
});

Run("WebDAV 只接受配置根目录内的同源版本", () =>
{
    var propFindCalls = 0;
    using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
    {
        if (request.Method.Method == "PROPFIND")
        {
            propFindCalls++;
            if (propFindCalls == 1)
                return XmlResponse(HttpStatusCode.MultiStatus, "<d:multistatus xmlns:d=\"DAV:\" />");
            const string xml = """
                <d:multistatus xmlns:d="DAV:">
                  <d:response><d:href>https://dav.example.test/storage/Inkstone%20Backups/library-good.json</d:href><d:propstat><d:prop><d:displayname>library-good.json</d:displayname><d:getcontentlength>128</d:getcontentlength><d:getlastmodified>Sun, 09 Aug 2026 04:00:00 GMT</d:getlastmodified></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                  <d:response><d:href>https://evil.example/storage/Inkstone%20Backups/library-evil.json</d:href><d:propstat><d:prop><d:displayname>library-evil.json</d:displayname></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                  <d:response><d:href>http://dav.example.test/storage/Inkstone%20Backups/library-downgrade.json</d:href><d:propstat><d:prop><d:displayname>library-downgrade.json</d:displayname></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                  <d:response><d:href>https://dav.example.test/storage-evil/Inkstone%20Backups/library-prefix.json</d:href><d:propstat><d:prop><d:displayname>library-prefix.json</d:displayname></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                </d:multistatus>
                """;
            return XmlResponse(HttpStatusCode.MultiStatus, xml);
        }
        if (request.Method.Method == "MKCOL") return new HttpResponseMessage(HttpStatusCode.Created);
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }));
    using var provider = new WebDavCloudBackupProvider(httpClient);
    var connected = provider.ConnectAsync(
        new CloudBackupConnectionOptions
        {
            ProviderId = CloudBackupProviderIds.WebDav,
            Endpoint = new Uri("https://dav.example.test/storage/"),
            RemoteFolder = "Inkstone Backups",
        },
        new CloudBackupCredential { UserName = "author", Password = "app-password" })
        .GetAwaiter().GetResult();
    var listed = provider.ListAsync().GetAwaiter().GetResult();

    Assert(connected.IsSuccess, "WebDAV 测试连接失败");
    Assert(listed.IsSuccess && listed.Value is { Count: 1 }
                            && listed.Value[0].Name == "library-good.json",
        "WebDAV 列表没有过滤跨主机、协议降级或相似路径前缀");

    using var insecureProvider = new WebDavCloudBackupProvider(httpClient);
    var insecure = insecureProvider.ConnectAsync(
        new CloudBackupConnectionOptions
        {
            ProviderId = CloudBackupProviderIds.WebDav,
            Endpoint = new Uri("http://dav.example.test/storage/"),
        },
        new CloudBackupCredential { UserName = "author", Password = "app-password" })
        .GetAwaiter().GetResult();
    Assert(!insecure.IsSuccess && insecure.ErrorCode == CloudBackupErrorCode.InvalidConfiguration,
        "WebDAV 不应默认允许明文 HTTP");
});

Run("云端下载失败后清理临时文件", () =>
{
    var directory = Path.Combine(Path.GetTempPath(), "inkstone-cloud-download", Guid.NewGuid().ToString("N"));
    try
    {
        var provider = new FailingDownloadCloudProvider();
        using var service = new CloudBackupService(
            new MemoryCloudBackupCredentialStore(),
            _ => provider);
        var settings = new CloudBackupSettings
        {
            Enabled = true,
            ProviderId = CloudBackupProviderIds.WebDav,
            WebDavEndpoint = "https://dav.example.test/",
        };
        var item = new CloudBackupItem(
            "library-20260809-test.json", "library-20260809-test.json", false, 16, DateTimeOffset.Now);
        var result = service.DownloadToDirectoryAsync(settings, item, directory).GetAwaiter().GetResult();

        Assert(!result.IsSuccess, "模拟失败的下载不应返回成功");
        Assert(!Directory.EnumerateFiles(directory).Any(), "下载失败后不应留下目标文件或 .download 临时文件");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
});

if (failures.Count > 0)
{
    Console.Error.WriteLine($"{failures.Count} 项测试失败：");
    failures.ForEach(Console.Error.WriteLine);
    return 1;
}

Console.WriteLine($"{total} 项核心测试全部通过。");
return 0;

void Run(string name, Action test)
{
    total++;
    try
    {
        test();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failures.Add($"FAIL {name}: {error.Message}");
    }
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) => new(statusCode)
{
    Content = new StringContent(json, Encoding.UTF8, "application/json"),
};

static HttpResponseMessage XmlResponse(HttpStatusCode statusCode, string xml) => new(statusCode)
{
    Content = new StringContent(xml, Encoding.UTF8, "application/xml"),
};

static void CopyDirectory(string source, string destination)
{
    foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
    Directory.CreateDirectory(destination);
    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
        var target = Path.Combine(destination, Path.GetRelativePath(source, file));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target, true);
    }
}

sealed class MemoryAiSecretStore : IAiSecretStore
{
    public string? Value { get; private set; }

    public Task<string?> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);

    public Task WriteAsync(string secret, CancellationToken cancellationToken = default)
    {
        Value = secret;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        Value = null;
        return Task.CompletedTask;
    }
}

sealed class StallingReadStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return 0;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(responseFactory(request));
    }
}

sealed class ImmediateProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

sealed class MemoryCloudBackupCredentialStore : ICloudBackupCredentialStore
{
    private CloudBackupCredential? _credential = new()
    {
        UserName = "test",
        Password = "test",
    };

    public Task<CloudBackupCredential?> ReadAsync(
        string providerId,
        CancellationToken cancellationToken = default) => Task.FromResult(_credential);

    public Task WriteAsync(
        string providerId,
        CloudBackupCredential credential,
        CancellationToken cancellationToken = default)
    {
        _credential = credential;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string providerId, CancellationToken cancellationToken = default)
    {
        _credential = null;
        return Task.CompletedTask;
    }
}

sealed class FailingDownloadCloudProvider : ICloudBackupProvider
{
    public CloudBackupProviderDescriptor Descriptor { get; } = new(
        CloudBackupProviderIds.WebDav,
        "Test WebDAV",
        CloudBackupProviderCapabilities.Download);

    public CloudBackupConnectionInfo? CurrentConnection { get; private set; }
    public CloudBackupCredential? CurrentCredential { get; private set; }
    public bool IsConnected => CurrentConnection is not null;

    public Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> ConnectAsync(
        CloudBackupConnectionOptions options,
        CloudBackupCredential? credential = null,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        CurrentCredential = credential;
        CurrentConnection = new CloudBackupConnectionInfo(
            Descriptor.Id, Descriptor.DisplayName, "test", "test", DateTimeOffset.Now);
        return Task.FromResult(CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(CurrentConnection));
    }

    public Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> TestConnectionAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(CurrentConnection!));

    public Task<CloudBackupOperationResult> EnsureDirectoryAsync(
        string remotePath,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(CloudBackupOperationResult.Success());

    public Task<CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>> ListAsync(
        string remoteDirectory = "",
        CancellationToken cancellationToken = default) =>
        Task.FromResult(CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Success([]));

    public Task<CloudBackupOperationResult<CloudBackupItem>> UploadAsync(
        string remotePath,
        Stream content,
        string contentType = "application/json",
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(CloudBackupOperationResult<CloudBackupItem>.Failure(
            CloudBackupErrorCode.NotSupported, "not used"));

    public async Task<CloudBackupOperationResult> DownloadAsync(
        string remotePath,
        Stream destination,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await destination.WriteAsync(Encoding.UTF8.GetBytes("partial"), cancellationToken);
        return CloudBackupOperationResult.Failure(CloudBackupErrorCode.NetworkError, "模拟下载中断");
    }

    public Task<CloudBackupOperationResult> DeleteAsync(
        string remotePath,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(CloudBackupOperationResult.Success());

    public void Disconnect()
    {
        CurrentConnection = null;
        CurrentCredential = null;
    }

    public void Dispose() => Disconnect();
}
