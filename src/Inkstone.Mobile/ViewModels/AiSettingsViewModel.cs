using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class AiSettingsViewModel(
    IAiConfigStore configStore,
    AiService aiService,
    MobileAutoReviewService autoReviewService,
    IAuthService authService,
    EditorPreferencesStore editorPreferencesStore,
    WorkspaceViewModel workspace) : ObservableObject
{
    private bool _suppressProviderDefaults = true;
    private AiPricingConfig _pricing = new();
    private AiTaskProfiles _taskProfiles = new();

    public IReadOnlyList<AiProviderOption> ProviderChoices { get; } =
    [
        new("DeepSeek", "DeepSeek"),
        new("OpenAI", "OpenAI"),
        new("其他兼容服务", "Custom"),
    ];

    public ObservableCollection<AiModelOption> AvailableModels { get; } = [];
    public string AppVersionSummary =>
        $"当前版本 {Microsoft.Maui.ApplicationModel.AppInfo.Current.VersionString} ({Microsoft.Maui.ApplicationModel.AppInfo.Current.BuildString})";

    [ObservableProperty] private bool isInitialized;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canRun = true;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool hasModels;
    [ObservableProperty] private bool hasStoredKey;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string configurationState = "尚未配置";
    [ObservableProperty] private AiProviderOption? selectedProvider;
    [ObservableProperty] private string baseUrl = string.Empty;
    [ObservableProperty] private string apiKey = string.Empty;
    [ObservableProperty] private string model = string.Empty;
    [ObservableProperty] private bool autoReviewEnabled;
    [ObservableProperty] private string autoReviewIntervalText = AiConfig.DefaultAutoReviewIntervalMinutes.ToString();
    [ObservableProperty] private string profileName = "本地作者";
    [ObservableProperty] private string profileInitial = "本";
    [ObservableProperty] private string dailyGoalText = WritingStatisticsService.DefaultDailyGoal.ToString();
    [ObservableProperty] private string todayWritingSummary = "今日 0 / 2,000 字";
    [ObservableProperty] private string writingStreakSummary = "今天开始";
    [ObservableProperty] private double editorFontSize = EditorPreferences.DefaultFontSize;
    [ObservableProperty] private double editorLineHeight = EditorPreferences.DefaultLineHeight;
    [ObservableProperty] private double editorContentWidth = EditorPreferences.DefaultContentWidth;
    [ObservableProperty] private bool typewriterMode;
    [ObservableProperty] private bool autoIndentNewParagraph;
    [ObservableProperty] private string todayTokenSummary = "0 Token";
    [ObservableProperty] private string totalTokenSummary = "0 Token";
    [ObservableProperty] private string todayRequestSummary = "0 次请求";
    [ObservableProperty] private string totalRequestSummary = "0 次请求";
    [ObservableProperty] private string todayCostSummary = "未计价";
    [ObservableProperty] private string totalCostSummary = "未计价";
    [ObservableProperty] private string usageModelSummary = "尚无调用记录";

    public async Task RefreshProfileAsync()
    {
        try
        {
            var session = await authService.GetCurrentSessionAsync();
            if (session is null) return;
            ProfileName = session.DisplayName;
            ProfileInitial = session.DisplayName.Length == 0 ? "本" : session.DisplayName[..1];
        }
        catch
        {
            ProfileName = "本地身份";
            ProfileInitial = "本";
        }
    }

    public async Task InitializeAsync()
    {
        if (IsInitialized || IsBusy)
        {
            RefreshStatistics();
            return;
        }

        IsBusy = true;
        HasStatus = false;
        try
        {
            await workspace.InitializeAsync();
            EditorPreferences preferences;
            try
            {
                preferences = await editorPreferencesStore.LoadAsync();
            }
            catch (InvalidDataException)
            {
                preferences = new EditorPreferences();
            }
            EditorFontSize = preferences.FontSize;
            EditorLineHeight = preferences.LineHeight;
            EditorContentWidth = preferences.ContentWidth;
            TypewriterMode = preferences.TypewriterMode;
            AutoIndentNewParagraph = preferences.AutoIndentNewParagraph;

            var config = await configStore.LoadAsync();
            _suppressProviderDefaults = true;
            SelectedProvider = ProviderChoices.FirstOrDefault(option => option.Value == config.Provider)
                ?? ProviderChoices[^1];
            BaseUrl = config.BaseUrl;
            ApiKey = config.ApiKey;
            Model = config.Model;
            AutoReviewEnabled = config.AutoReviewEnabled;
            AutoReviewIntervalText = AiConfig.NormalizeAutoReviewInterval(config.AutoReviewIntervalMinutes).ToString();
            _pricing = AiPricingConfig.Normalize(config.Pricing).Copy();
            _taskProfiles = AiTaskProfiles.Normalize(config.TaskProfiles).Copy();
            HasStoredKey = !string.IsNullOrWhiteSpace(config.ApiKey);
            ConfigurationState = config.IsComplete ? "已配置" : "尚未配置";
            RefreshStatistics();
            IsInitialized = true;
        }
        catch (Exception error)
        {
            SetStatus($"读取设置失败：{FriendlyError(error)}", true);
        }
        finally
        {
            _suppressProviderDefaults = false;
            IsBusy = false;
        }
    }

    public void RefreshStatistics()
    {
        var writing = workspace.GetWritingSummary();
        DailyGoalText = writing.DailyGoal.ToString();
        TodayWritingSummary = $"今日 {writing.TodayWords:N0} / {writing.DailyGoal:N0} 字";
        WritingStreakSummary = writing.CurrentStreak > 0
            ? $"连续写作 {writing.CurrentStreak} 天"
            : "今天开始";

        var usage = workspace.GetAiUsageSummary();
        TodayTokenSummary = $"{usage.TodayTotalTokens:N0} Token";
        TotalTokenSummary = $"{usage.TotalTokens:N0} Token";
        TodayRequestSummary = RequestSummary(usage.TodayRequestCount, usage.TodayUnreportedRequestCount);
        TotalRequestSummary = RequestSummary(usage.TotalRequestCount, usage.TotalUnreportedRequestCount);
        TodayCostSummary = CostSummary(usage.TodayEstimatedCosts, usage.TodayUnpricedRequestCount);
        TotalCostSummary = CostSummary(usage.TotalEstimatedCosts, usage.TotalUnpricedRequestCount);
        UsageModelSummary = string.IsNullOrWhiteSpace(usage.LastModel)
            ? "尚无调用记录"
            : $"最近使用 {usage.LastProvider} · {usage.LastModel}";
    }

    partial void OnSelectedProviderChanged(AiProviderOption? value)
    {
        if (_suppressProviderDefaults || value is null) return;
        AvailableModels.Clear();
        HasModels = false;
        switch (value.Value)
        {
            case "DeepSeek":
                BaseUrl = "https://api.deepseek.com/v1";
                Model = AiConfig.DefaultDeepSeekModel;
                break;
            case "OpenAI":
                BaseUrl = "https://api.openai.com/v1";
                Model = "gpt-4.1-mini";
                break;
        }
    }

    partial void OnIsBusyChanged(bool value) => CanRun = !value;

    [RelayCommand]
    private void SelectModel(AiModelOption? option)
    {
        if (option is not null) Model = option.Name;
    }

    [RelayCommand]
    private async Task DetectModelsAsync()
    {
        if (IsBusy) return;
        var config = ReadConfig(requireModel: false);
        if (config is null) return;

        IsBusy = true;
        SetStatus("正在读取可用模型…");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var models = await aiService.GetAvailableModelsAsync(config, timeout.Token);
            AvailableModels.Clear();
            foreach (var name in models) AvailableModels.Add(new AiModelOption(name));
            HasModels = AvailableModels.Count > 0;
            var match = models.FirstOrDefault(name =>
                string.Equals(name, Model, StringComparison.OrdinalIgnoreCase));
            if (match is not null) Model = match;
            else if (string.IsNullOrWhiteSpace(Model) && models.Count > 0) Model = models[0];
            SetStatus($"检测到 {models.Count} 个可用模型。", false);
        }
        catch (Exception error)
        {
            SetStatus($"检测失败：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (IsBusy) return;
        var config = ReadConfig(requireModel: true);
        if (config is null) return;

        IsBusy = true;
        SetStatus("正在测试连接…");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await aiService.TestConnectionAsync(config, timeout.Token);
            RefreshStatistics();
            SetStatus("连接成功，当前模型可以正常调用。", false);
        }
        catch (Exception error)
        {
            SetStatus($"连接失败：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy) return;
        var dailyGoal = ReadDailyGoal();
        if (dailyGoal is null) return;
        var preferences = ReadEditorPreferences();
        var shouldSaveAi = HasStoredKey || !string.IsNullOrWhiteSpace(ApiKey);
        var config = shouldSaveAi ? ReadConfig(requireModel: true) : null;
        if (shouldSaveAi && config is null) return;

        IsBusy = true;
        try
        {
            await workspace.UpdateEditorPreferencesAsync(preferences);
            await workspace.UpdateDailyGoalAsync(dailyGoal.Value);
            EditorFontSize = preferences.FontSize;
            EditorLineHeight = preferences.LineHeight;
            EditorContentWidth = preferences.ContentWidth;
            if (config is not null)
            {
                await configStore.SaveAsync(config);
                await autoReviewService.RefreshAsync();
                HasStoredKey = true;
                ConfigurationState = "已配置";
            }
            RefreshStatistics();
            SetStatus(config is null
                ? "写作目标与编辑体验已保存。"
                : "写作与 AI 设置已安全保存。", false);
        }
        catch (Exception error)
        {
            SetStatus($"保存失败：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearKeyAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        try
        {
            ApiKey = string.Empty;
            await configStore.SaveAsync(new AiConfig
            {
                Provider = SelectedProvider?.Value ?? "Custom",
                BaseUrl = BaseUrl.Trim().TrimEnd('/'),
                Model = Model.Trim(),
                ApiKey = string.Empty,
                AutoReviewEnabled = AutoReviewEnabled,
                AutoReviewIntervalMinutes = ReadAutoReviewInterval() ?? AiConfig.DefaultAutoReviewIntervalMinutes,
                Pricing = _pricing.Copy(),
                TaskProfiles = _taskProfiles.Copy(),
            });
            await autoReviewService.RefreshAsync();
            HasStoredKey = false;
            ConfigurationState = "尚未配置";
            SetStatus("已清除本机保存的 API 密钥。", false);
        }
        catch (Exception error)
        {
            SetStatus($"清除失败：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private int? ReadDailyGoal()
    {
        if (int.TryParse(DailyGoalText.Trim(), out var goal)
            && goal is >= WritingStatisticsService.MinimumDailyGoal
                and <= WritingStatisticsService.MaximumDailyGoal)
            return goal;

        SetStatus(
            $"每日目标需要设置为 {WritingStatisticsService.MinimumDailyGoal:N0}–{WritingStatisticsService.MaximumDailyGoal:N0} 字。",
            true);
        return null;
    }

    private EditorPreferences ReadEditorPreferences() => EditorPreferences.Normalize(new EditorPreferences
    {
        FontFamily = workspace.GetEditorPreferences().FontFamily,
        FontSize = EditorFontSize,
        LineHeight = EditorLineHeight,
        ContentWidth = EditorContentWidth,
        TypewriterMode = TypewriterMode,
        AutoIndentNewParagraph = AutoIndentNewParagraph,
    });

    private static string RequestSummary(int requests, int unreported) => unreported > 0
        ? $"{requests:N0} 次请求 · {unreported:N0} 次无 Token"
        : $"{requests:N0} 次请求";

    private static string CostSummary(IReadOnlyDictionary<string, decimal> costs, int unpricedRequests)
    {
        var priced = string.Join(" + ", costs
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => pair.Key.ToUpperInvariant() switch
            {
                "CNY" => $"¥{pair.Value:0.######}",
                "USD" => $"${pair.Value:0.######}",
                _ => $"{pair.Key.ToUpperInvariant()} {pair.Value:0.######}",
            }));
        if (priced.Length == 0)
            return unpricedRequests > 0 ? $"{unpricedRequests:N0} 次未计价" : "未计价";
        return unpricedRequests > 0
            ? $"{priced} · {unpricedRequests:N0} 次未计价"
            : priced;
    }

    private AiConfig? ReadConfig(bool requireModel)
    {
        var interval = ReadAutoReviewInterval();
        if (interval is null) return null;
        var config = new AiConfig
        {
            Provider = SelectedProvider?.Value ?? "Custom",
            BaseUrl = BaseUrl.Trim().TrimEnd('/'),
            ApiKey = ApiKey.Trim(),
            Model = Model.Trim(),
            AutoReviewEnabled = AutoReviewEnabled,
            AutoReviewIntervalMinutes = interval.Value,
            Pricing = _pricing.Copy(),
            TaskProfiles = _taskProfiles.Copy(),
        };
        if (string.IsNullOrWhiteSpace(config.BaseUrl)
            || string.IsNullOrWhiteSpace(config.ApiKey)
            || (requireModel && string.IsNullOrWhiteSpace(config.Model)))
        {
            SetStatus(requireModel
                ? "请完整填写 API 地址、密钥和模型名称。"
                : "请先填写 API 地址和密钥。", true);
            return null;
        }

        try
        {
            _ = AiService.NormalizeChatEndpoint(config.BaseUrl);
            return config;
        }
        catch (ArgumentException error)
        {
            SetStatus(error.Message, true);
            return null;
        }
    }

    private int? ReadAutoReviewInterval()
    {
        if (int.TryParse(AutoReviewIntervalText.Trim(), out var interval)
            && interval is >= AiConfig.MinAutoReviewIntervalMinutes and <= AiConfig.MaxAutoReviewIntervalMinutes)
            return interval;
        SetStatus(
            $"自动审校间隔需要设置为 {AiConfig.MinAutoReviewIntervalMinutes}–{AiConfig.MaxAutoReviewIntervalMinutes} 分钟。",
            true);
        return null;
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        HasError = isError;
        HasStatus = true;
    }

    private static string FriendlyError(Exception error) => error is OperationCanceledException
        ? "请求超时，请检查网络后重试。"
        : error.Message;
}

public sealed record AiProviderOption(string Label, string Value);
public sealed record AiModelOption(string Name);
