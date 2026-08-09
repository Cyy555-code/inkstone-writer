using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class AiUsageStatisticsService
{
    public static void Normalize(AiUsageStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        statistics.Days ??= [];
        statistics.Days = statistics.Days
            .Where(day => day is not null && day.Date != default)
            .GroupBy(day => day.Date)
            .Select(group => NormalizeDay(group.OrderByDescending(day => day.UpdatedAt).First()))
            .OrderByDescending(day => day.Date)
            .ToList();
    }

    public static void Record(AiUsageStatistics statistics, AiTokenUsageReportedEventArgs usage)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(usage);
        statistics.Days ??= [];
        var date = DateOnly.FromDateTime(usage.OccurredAt.LocalDateTime);
        var day = statistics.Days.FirstOrDefault(item => item.Date == date);
        if (day is null)
        {
            day = new AiUsageDayRecord { Date = date };
            statistics.Days.Insert(0, day);
        }

        day.Breakdowns ??= [];
        var provider = string.IsNullOrWhiteSpace(usage.Provider) ? "未知服务" : usage.Provider.Trim();
        var model = string.IsNullOrWhiteSpace(usage.Model) ? "未知模型" : usage.Model.Trim();
        var estimatedCost = usage.Usage.IsReported ? usage.EstimatedCost : null;
        var billingCurrency = estimatedCost is null
            ? string.Empty
            : AiPricingConfig.NormalizeCurrency(estimatedCost.Currency);
        var breakdown = day.Breakdowns.FirstOrDefault(item =>
            string.Equals(item.Provider, provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.Model, model, StringComparison.OrdinalIgnoreCase)
            && item.Feature == usage.Feature
            && string.Equals(item.BillingCurrency, billingCurrency, StringComparison.OrdinalIgnoreCase));
        if (breakdown is null)
        {
            breakdown = new AiUsageBreakdownRecord
            {
                Provider = provider,
                Model = model,
                Feature = usage.Feature,
                BillingCurrency = billingCurrency,
            };
            day.Breakdowns.Add(breakdown);
        }

        day.RequestCount++;
        breakdown.RequestCount++;
        if (usage.Usage.IsReported)
        {
            day.InputTokens += usage.Usage.InputTokens;
            day.OutputTokens += usage.Usage.OutputTokens;
            day.TotalTokens += usage.Usage.TotalTokens;
            day.CachedInputTokens += usage.Usage.CachedInputTokens;
            day.ReasoningTokens += usage.Usage.ReasoningTokens;
            breakdown.InputTokens += usage.Usage.InputTokens;
            breakdown.OutputTokens += usage.Usage.OutputTokens;
            breakdown.TotalTokens += usage.Usage.TotalTokens;
            breakdown.CachedInputTokens += usage.Usage.CachedInputTokens;
            breakdown.ReasoningTokens += usage.Usage.ReasoningTokens;
            if (estimatedCost is not null)
            {
                breakdown.PricedRequestCount++;
                breakdown.EstimatedCost += Math.Max(0, estimatedCost.Amount);
            }
        }
        else
        {
            day.UnreportedRequestCount++;
            breakdown.UnreportedRequestCount++;
        }

        day.UpdatedAt = usage.OccurredAt;
        breakdown.LastUsedAt = usage.OccurredAt;
    }

    public static AiCostEstimate? EstimateCost(AiPricingConfig? pricing, AiTokenUsage usage)
    {
        pricing = AiPricingConfig.Normalize(pricing);
        if (!usage.IsReported || !pricing.HasCompleteRates) return null;

        var cachedInput = Math.Clamp(usage.CachedInputTokens, 0, usage.InputTokens);
        var nonCachedInput = Math.Max(0, usage.InputTokens - cachedInput);
        var amount = (
            (nonCachedInput * pricing.NonCachedInputPricePerMillion!.Value)
            + (cachedInput * pricing.CachedInputPricePerMillion!.Value)
            + (usage.OutputTokens * pricing.OutputPricePerMillion!.Value)) / 1000000m;
        return new AiCostEstimate(
            decimal.Round(Math.Max(0, amount), 8, MidpointRounding.AwayFromZero),
            pricing.Currency);
    }

    public static AiUsageSummary GetSummary(AiUsageStatistics statistics, DateOnly localDate)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        statistics.Days ??= [];
        var today = statistics.Days.FirstOrDefault(day => day.Date == localDate);
        var breakdowns = statistics.Days.SelectMany(day => day.Breakdowns ?? []).ToList();
        var todayBreakdowns = today?.Breakdowns ?? [];
        var latest = breakdowns.OrderByDescending(item => item.LastUsedAt).FirstOrDefault();
        return new AiUsageSummary(
            today?.InputTokens ?? 0,
            today?.OutputTokens ?? 0,
            today?.TotalTokens ?? 0,
            today?.CachedInputTokens ?? 0,
            today?.ReasoningTokens ?? 0,
            today?.RequestCount ?? 0,
            today?.UnreportedRequestCount ?? 0,
            statistics.Days.Sum(day => day.InputTokens),
            statistics.Days.Sum(day => day.OutputTokens),
            statistics.Days.Sum(day => day.TotalTokens),
            statistics.Days.Sum(day => day.RequestCount),
            statistics.Days.Sum(day => day.UnreportedRequestCount),
            CountUnpricedRequests(todayBreakdowns),
            CountUnpricedRequests(breakdowns),
            SumCosts(todayBreakdowns),
            SumCosts(breakdowns),
            latest?.Provider ?? string.Empty,
            latest?.Model ?? string.Empty);
    }

    private static AiUsageDayRecord NormalizeDay(AiUsageDayRecord day)
    {
        day.InputTokens = Math.Max(0, day.InputTokens);
        day.OutputTokens = Math.Max(0, day.OutputTokens);
        day.TotalTokens = Math.Max(0, day.TotalTokens);
        day.CachedInputTokens = Math.Max(0, day.CachedInputTokens);
        day.ReasoningTokens = Math.Max(0, day.ReasoningTokens);
        day.RequestCount = Math.Max(0, day.RequestCount);
        day.UnreportedRequestCount = Math.Clamp(day.UnreportedRequestCount, 0, day.RequestCount);
        day.Breakdowns ??= [];
        day.Breakdowns = day.Breakdowns.Where(item => item is not null).ToList();
        foreach (var item in day.Breakdowns)
        {
            item.Provider = string.IsNullOrWhiteSpace(item.Provider) ? "未知服务" : item.Provider.Trim();
            item.Model = string.IsNullOrWhiteSpace(item.Model) ? "未知模型" : item.Model.Trim();
            item.InputTokens = Math.Max(0, item.InputTokens);
            item.OutputTokens = Math.Max(0, item.OutputTokens);
            item.TotalTokens = Math.Max(0, item.TotalTokens);
            item.CachedInputTokens = Math.Max(0, item.CachedInputTokens);
            item.ReasoningTokens = Math.Max(0, item.ReasoningTokens);
            item.RequestCount = Math.Max(0, item.RequestCount);
            item.UnreportedRequestCount = Math.Clamp(item.UnreportedRequestCount, 0, item.RequestCount);
            var reportedRequestCount = item.RequestCount - item.UnreportedRequestCount;
            item.PricedRequestCount = Math.Clamp(item.PricedRequestCount, 0, reportedRequestCount);
            item.BillingCurrency = string.IsNullOrWhiteSpace(item.BillingCurrency)
                ? string.Empty
                : AiPricingConfig.NormalizeCurrency(item.BillingCurrency);
            item.EstimatedCost = Math.Max(0, item.EstimatedCost);
        }
        return day;
    }

    private static int CountUnpricedRequests(IEnumerable<AiUsageBreakdownRecord> breakdowns) =>
        breakdowns.Sum(item => Math.Max(0,
            item.RequestCount - item.UnreportedRequestCount - item.PricedRequestCount));

    private static IReadOnlyDictionary<string, decimal> SumCosts(IEnumerable<AiUsageBreakdownRecord> breakdowns) =>
        breakdowns
            .Where(item => item.PricedRequestCount > 0 && !string.IsNullOrWhiteSpace(item.BillingCurrency))
            .GroupBy(item => item.BillingCurrency, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key.ToUpperInvariant(),
                group => group.Sum(item => item.EstimatedCost),
                StringComparer.OrdinalIgnoreCase);
}

public sealed record AiUsageSummary(
    long TodayInputTokens,
    long TodayOutputTokens,
    long TodayTotalTokens,
    long TodayCachedInputTokens,
    long TodayReasoningTokens,
    int TodayRequestCount,
    int TodayUnreportedRequestCount,
    long TotalInputTokens,
    long TotalOutputTokens,
    long TotalTokens,
    int TotalRequestCount,
    int TotalUnreportedRequestCount,
    int TodayUnpricedRequestCount,
    int TotalUnpricedRequestCount,
    IReadOnlyDictionary<string, decimal> TodayEstimatedCosts,
    IReadOnlyDictionary<string, decimal> TotalEstimatedCosts,
    string LastProvider,
    string LastModel);
