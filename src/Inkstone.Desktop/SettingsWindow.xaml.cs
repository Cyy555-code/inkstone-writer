using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class SettingsWindow : Window
{
    private readonly AiService _aiService;
    private readonly IAiConfigStore _configStore;
    private readonly AiUsageStatistics _usageStatistics;
    private readonly AiOfficialPricingService _officialPricingService = new();
    private AiPricingConfig _originalPricing = new();
    private AiOfficialPricingQuote? _pendingOfficialPricing;
    private AiOfficialPricingQuote? _acceptedOfficialPricing;
    private bool _isLoading = true;
    private bool _isBusy;
    private AiTaskProfiles _taskProfiles = new();

    public SettingsWindow(
        AiConfig current,
        AiService aiService,
        IAiConfigStore configStore,
        AiUsageStatistics usageStatistics)
    {
        InitializeComponent();
        _aiService = aiService;
        _configStore = configStore;
        _usageStatistics = usageStatistics;
        ProviderCombo.SelectedIndex = current.Provider switch
        {
            "OpenAI" => 1,
            "Custom" => 2,
            _ => 0,
        };
        BaseUrlBox.Text = current.BaseUrl;
        ApiKeyBox.Password = current.ApiKey;
        ModelCombo.Text = string.IsNullOrWhiteSpace(current.Model) && current.Provider == "DeepSeek"
            ? AiConfig.DefaultDeepSeekModel
            : current.Model;
        _taskProfiles = AiTaskProfiles.Normalize(current.TaskProfiles).Copy();
        RefreshTaskProfilesSummary();
        AutoReviewSwitch.IsChecked = current.AutoReviewEnabled;
        AutoReviewIntervalBox.Text = AiConfig.NormalizeAutoReviewInterval(current.AutoReviewIntervalMinutes).ToString();
        var pricing = AiPricingConfig.Normalize(current.Pricing);
        _originalPricing = pricing.Copy();
        PricingCurrencyCombo.SelectedIndex = string.Equals(pricing.Currency, "USD", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        NonCachedInputPriceBox.Text = FormatPrice(pricing.NonCachedInputPricePerMillion);
        CachedInputPriceBox.Text = FormatPrice(pricing.CachedInputPricePerMillion);
        OutputPriceBox.Text = FormatPrice(pricing.OutputPricePerMillion);
        RefreshPricingSource(pricing);
        _isLoading = false;
        UpdateAutoReviewControls();
        RefreshTokenUsage();
    }

    public AiConfig? Result { get; private set; }

    private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ProviderCombo.SelectedItem is not ComboBoxItem item) return;
        ModelCombo.ItemsSource = null;
        switch (item.Tag?.ToString())
        {
            case "DeepSeek":
                BaseUrlBox.Text = "https://api.deepseek.com/v1";
                ModelCombo.Text = AiConfig.DefaultDeepSeekModel;
                break;
            case "OpenAI":
                BaseUrlBox.Text = "https://api.openai.com/v1";
                ModelCombo.Text = "gpt-4.1-mini";
                break;
        }
    }

    private void AutoReviewSwitch_Changed(object sender, RoutedEventArgs e) => UpdateAutoReviewControls();

    private void TaskProfiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AiTaskProfilesWindow(_taskProfiles) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        _taskProfiles = dialog.Result;
        RefreshTaskProfilesSummary();
    }

    private void RefreshTaskProfilesSummary()
    {
        var customModels = new[] { _taskProfiles.Review, _taskProfiles.Consistency, _taskProfiles.Outline, _taskProfiles.Inspiration }
            .Count(profile => !string.IsNullOrWhiteSpace(profile.Model));
        var customPrompts = new[] { _taskProfiles.Review, _taskProfiles.Consistency, _taskProfiles.Outline, _taskProfiles.Inspiration }
            .Count(profile => !string.IsNullOrWhiteSpace(profile.CustomInstructions));
        TaskProfilesSummaryText.Text = customModels == 0 && customPrompts == 0
            ? "全部任务使用默认模型与内置提示词"
            : $"{customModels} 个独立模型 · {customPrompts} 个附加提示词";
    }

    private async void OfficialPricing_Click(object sender, RoutedEventArgs e)
    {
        var provider = (ProviderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        if (!string.Equals(provider, "DeepSeek", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("官网价格读取目前仅支持 DeepSeek。", "AccentBrush");
            return;
        }

        var model = ModelCombo.Text.Trim();
        if (string.IsNullOrWhiteSpace(model))
        {
            SetStatus("请先填写需要匹配的模型名称。", "AccentBrush");
            ModelCombo.Focus();
            return;
        }

        OfficialPricingPreviewPanel.Visibility = Visibility.Collapsed;
        _pendingOfficialPricing = null;
        SetBusy(true);
        SetStatus("正在读取 DeepSeek 官网价格…", "AmberBrush");
        try
        {
            var quote = await _officialPricingService.GetDeepSeekPricingAsync(model);
            _pendingOfficialPricing = quote;
            var version = string.IsNullOrWhiteSpace(quote.ModelVersion) ? quote.Model : quote.ModelVersion;
            OfficialPricingPreviewText.Text =
                $"{version} · 普通输入 ${FormatPrice(quote.Pricing.NonCachedInputPricePerMillion)} · "
                + $"缓存输入 ${FormatPrice(quote.Pricing.CachedInputPricePerMillion)} · "
                + $"输出 ${FormatPrice(quote.Pricing.OutputPricePerMillion)} / 百万 Token";
            OfficialPricingWarningText.Visibility = quote.HasUpcomingPeakPricingNotice
                ? Visibility.Visible
                : Visibility.Collapsed;
            OfficialPricingWarningText.Text = quote.HasUpcomingPeakPricingNotice
                ? "官网提示未来可能启用峰时 2 倍价格；本次读取的是当前常规价。"
                : string.Empty;
            OfficialPricingPreviewPanel.Visibility = Visibility.Visible;
            SetStatus("已读取官网价格，请确认后采用。", "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"官网价格读取失败：{error.Message}", "AccentBrush");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void AcceptOfficialPricing_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingOfficialPricing is null) return;
        _acceptedOfficialPricing = _pendingOfficialPricing;
        var pricing = _pendingOfficialPricing.Pricing;
        PricingCurrencyCombo.SelectedIndex = string.Equals(pricing.Currency, "USD", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        NonCachedInputPriceBox.Text = FormatPrice(pricing.NonCachedInputPricePerMillion);
        CachedInputPriceBox.Text = FormatPrice(pricing.CachedInputPricePerMillion);
        OutputPriceBox.Text = FormatPrice(pricing.OutputPricePerMillion);
        RefreshPricingSource(pricing);
        OfficialPricingPreviewPanel.Visibility = Visibility.Collapsed;
        SetStatus("已填入官网价格，点击保存后生效。", "TealBrush");
    }

    private void CancelOfficialPricing_Click(object sender, RoutedEventArgs e)
    {
        _pendingOfficialPricing = null;
        OfficialPricingPreviewPanel.Visibility = Visibility.Collapsed;
        SetStatus("已保留当前单价。", "InkFaintBrush");
    }

    private void UpdateAutoReviewControls() =>
        AutoReviewIntervalPanel.IsEnabled = !_isBusy && AutoReviewSwitch.IsChecked == true;

    private async void DetectModels_Click(object sender, RoutedEventArgs e)
    {
        var config = ReadConfig(requireModel: false);
        if (config is null) return;

        SetBusy(true);
        SetStatus("正在读取可用模型…", "AmberBrush");
        try
        {
            var currentModel = ModelCombo.Text.Trim();
            var models = await _aiService.GetAvailableModelsAsync(config);
            ModelCombo.ItemsSource = models;
            var matchedModel = models.FirstOrDefault(model =>
                string.Equals(model, currentModel, StringComparison.OrdinalIgnoreCase));
            if (matchedModel is not null)
                ModelCombo.SelectedItem = matchedModel;
            else if (string.IsNullOrEmpty(currentModel))
                ModelCombo.SelectedIndex = 0;
            else
                ModelCombo.Text = currentModel;

            var suffix = matchedModel is null && !string.IsNullOrEmpty(currentModel)
                ? "；当前名称不在列表中，可展开选择"
                : "；可展开模型框选择";
            SetStatus($"检测到 {models.Count} 个可用模型{suffix}。", "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"检测失败：{error.Message}", "AccentBrush");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        var config = ReadConfig(requireModel: true);
        if (config is null) return;

        SetBusy(true);
        SetStatus("正在测试连接…", "AmberBrush");
        try
        {
            await _aiService.TestConnectionAsync(config);
            RefreshTokenUsage();
            SetStatus("连接成功，当前模型可以正常调用。", "TealBrush");
        }
        catch (Exception error)
        {
            SetStatus($"连接失败：{error.Message}", "AccentBrush");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var config = ReadConfig(requireModel: true);
        if (config is null) return;

        SetBusy(true);
        try
        {
            await _configStore.SaveAsync(config);
            Result = config;
            DialogResult = true;
        }
        catch (Exception error)
        {
            SetStatus($"保存失败：{error.Message}", "AccentBrush");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private AiConfig? ReadConfig(bool requireModel)
    {
        if (!int.TryParse(AutoReviewIntervalBox.Text.Trim(), out var intervalMinutes)
            || intervalMinutes is < AiConfig.MinAutoReviewIntervalMinutes or > AiConfig.MaxAutoReviewIntervalMinutes)
        {
            SetStatus($"自动审校间隔需要设置为 {AiConfig.MinAutoReviewIntervalMinutes}–{AiConfig.MaxAutoReviewIntervalMinutes} 分钟。", "AccentBrush");
            AutoReviewIntervalBox.Focus();
            AutoReviewIntervalBox.SelectAll();
            return null;
        }

        if (!TryReadPricing(out var pricing)) return null;

        var config = new AiConfig
        {
            Provider = (ProviderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Custom",
            BaseUrl = BaseUrlBox.Text.Trim().TrimEnd('/'),
            ApiKey = ApiKeyBox.Password.Trim(),
            Model = ModelCombo.Text.Trim(),
            AutoReviewEnabled = AutoReviewSwitch.IsChecked == true,
            AutoReviewIntervalMinutes = intervalMinutes,
            Pricing = pricing,
            TaskProfiles = _taskProfiles.Copy(),
        };
        if (string.IsNullOrWhiteSpace(config.BaseUrl)
            || string.IsNullOrWhiteSpace(config.ApiKey)
            || (requireModel && string.IsNullOrWhiteSpace(config.Model)))
        {
            SetStatus(requireModel
                ? "请完整填写 API 地址、密钥和模型名称。"
                : "请先填写 API 地址和密钥。", "AccentBrush");
            return null;
        }

        try
        {
            _ = AiService.NormalizeChatEndpoint(config.BaseUrl);
            return config;
        }
        catch (ArgumentException error)
        {
            SetStatus(error.Message, "AccentBrush");
            return null;
        }
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        ProviderCombo.IsEnabled = !isBusy;
        BaseUrlBox.IsEnabled = !isBusy;
        ApiKeyBox.IsEnabled = !isBusy;
        ModelCombo.IsEnabled = !isBusy;
        TaskProfilesButton.IsEnabled = !isBusy;
        AutoReviewSwitch.IsEnabled = !isBusy;
        PricingCurrencyCombo.IsEnabled = !isBusy;
        NonCachedInputPriceBox.IsEnabled = !isBusy;
        CachedInputPriceBox.IsEnabled = !isBusy;
        OutputPriceBox.IsEnabled = !isBusy;
        OfficialPricingButton.IsEnabled = !isBusy;
        AcceptOfficialPricingButton.IsEnabled = !isBusy;
        CancelOfficialPricingButton.IsEnabled = !isBusy;
        UpdateAutoReviewControls();
        DetectModelsButton.IsEnabled = !isBusy;
        TestButton.IsEnabled = !isBusy;
        SaveButton.IsEnabled = !isBusy;
    }

    private void SetStatus(string message, string brushResource)
    {
        TestStatusText.Text = message;
        TestStatusText.Foreground = (Brush)FindResource(brushResource);
    }

    private void RefreshTokenUsage()
    {
        var summary = AiUsageStatisticsService.GetSummary(
            _usageStatistics,
            DateOnly.FromDateTime(DateTime.Now));
        TokenInputText.Text = CompactTokens(summary.TodayInputTokens);
        TokenOutputText.Text = CompactTokens(summary.TodayOutputTokens);
        TokenTodayText.Text = CompactTokens(summary.TodayTotalTokens);
        TokenTotalText.Text = CompactTokens(summary.TotalTokens);
        TodayCostText.Text = FormatCosts(summary.TodayEstimatedCosts);
        TotalCostText.Text = FormatCosts(summary.TotalEstimatedCosts);
        TokenUsageModelText.Text = string.IsNullOrWhiteSpace(summary.LastModel)
            ? "尚无调用"
            : $"{summary.LastProvider} · {summary.LastModel}";
        TokenUsageMetaText.Text = $"今日 {summary.TodayRequestCount:N0} 次请求 · 累计 {summary.TotalRequestCount:N0} 次";
        CostCoverageText.Visibility = summary.TotalUnpricedRequestCount > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        CostCoverageText.Text = summary.TotalUnpricedRequestCount > 0
            ? $"另有 {summary.TotalUnpricedRequestCount:N0} 次请求未设置单价，未计入费用。"
            : string.Empty;
        TokenUsageNoticeText.Visibility = summary.TotalUnreportedRequestCount > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        TokenUsageNoticeText.Text = summary.TotalUnreportedRequestCount > 0
            ? $"另有 {summary.TotalUnreportedRequestCount:N0} 次成功请求未返回 usage，未计入 Token 合计。"
            : string.Empty;
    }

    private static string CompactTokens(long value) => value switch
    {
        >= 1000000 => $"{value / 1000000d:0.##}m",
        >= 10000 => $"{value / 1000d:0.#}k",
        _ => value.ToString("N0"),
    };

    private bool TryReadPricing(out AiPricingConfig pricing)
    {
        var currency = (PricingCurrencyCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "CNY";
        var boxes = new[] { NonCachedInputPriceBox, CachedInputPriceBox, OutputPriceBox };
        if (boxes.All(box => string.IsNullOrWhiteSpace(box.Text)))
        {
            pricing = new AiPricingConfig { Currency = currency };
            return true;
        }

        foreach (var box in boxes)
        {
            if (!TryParsePrice(box.Text, out _))
            {
                SetStatus($"请完整填写三项单价，数值范围为 0–{AiPricingConfig.MaxUnitPrice:N0}。", "AccentBrush");
                box.Focus();
                box.SelectAll();
                pricing = new AiPricingConfig();
                return false;
            }
        }

        _ = TryParsePrice(NonCachedInputPriceBox.Text, out var nonCachedInputPrice);
        _ = TryParsePrice(CachedInputPriceBox.Text, out var cachedInputPrice);
        _ = TryParsePrice(OutputPriceBox.Text, out var outputPrice);
        pricing = new AiPricingConfig
        {
            Currency = currency,
            NonCachedInputPricePerMillion = nonCachedInputPrice,
            CachedInputPricePerMillion = cachedInputPrice,
            OutputPricePerMillion = outputPrice,
        };
        AttachPricingSource(pricing);
        return true;
    }

    private void AttachPricingSource(AiPricingConfig pricing)
    {
        if (_acceptedOfficialPricing is not null && PricingMatches(pricing, _acceptedOfficialPricing.Pricing))
        {
            pricing.SourceUrl = _acceptedOfficialPricing.SourceUrl;
            pricing.SourceRetrievedAt = _acceptedOfficialPricing.RetrievedAt;
        }
        else if (PricingMatches(pricing, _originalPricing))
        {
            pricing.SourceUrl = _originalPricing.SourceUrl;
            pricing.SourceRetrievedAt = _originalPricing.SourceRetrievedAt;
        }
    }

    private static bool PricingMatches(AiPricingConfig left, AiPricingConfig right) =>
        string.Equals(left.Currency, right.Currency, StringComparison.OrdinalIgnoreCase)
        && left.NonCachedInputPricePerMillion == right.NonCachedInputPricePerMillion
        && left.CachedInputPricePerMillion == right.CachedInputPricePerMillion
        && left.OutputPricePerMillion == right.OutputPricePerMillion;

    private void RefreshPricingSource(AiPricingConfig pricing)
    {
        if (!pricing.HasCompleteRates)
        {
            PricingSourceText.Text = "价格来源：未设置";
            return;
        }

        PricingSourceText.Text = !string.IsNullOrWhiteSpace(pricing.SourceUrl) && pricing.SourceRetrievedAt.HasValue
            ? $"价格来源：DeepSeek 官网 · {pricing.SourceRetrievedAt.Value.ToLocalTime():yyyy-MM-dd HH:mm}"
            : "价格来源：手动设置";
    }

    private static bool TryParsePrice(string text, out decimal value)
    {
        var styles = NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        var parsed = decimal.TryParse(text, styles, CultureInfo.CurrentCulture, out value)
            || decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out value);
        return parsed && value is >= 0 and <= AiPricingConfig.MaxUnitPrice;
    }

    private static string FormatPrice(decimal? value) =>
        value?.ToString("0.########", CultureInfo.CurrentCulture) ?? string.Empty;

    private static string FormatCosts(IReadOnlyDictionary<string, decimal> costs)
    {
        if (costs.Count == 0) return "未计价";
        return string.Join(" + ", costs.Select(item =>
        {
            var symbol = item.Key.ToUpperInvariant() switch
            {
                "CNY" => "¥",
                "USD" => "$",
                _ => item.Key.ToUpperInvariant() + " ",
            };
            var format = item.Value switch
            {
                >= 1000m => "N2",
                >= 1m => "N3",
                _ => "N4",
            };
            return symbol + item.Value.ToString(format, CultureInfo.CurrentCulture);
        }));
    }
}
