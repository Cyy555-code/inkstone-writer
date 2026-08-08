using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed record AiOfficialPricingQuote(
    string Provider,
    string Model,
    string ModelVersion,
    AiPricingConfig Pricing,
    string SourceUrl,
    DateTimeOffset RetrievedAt,
    bool HasUpcomingPeakPricingNotice);

public sealed class AiOfficialPricingService
{
    public const string DeepSeekPricingUrl = "https://api-docs.deepseek.com/quick_start/pricing";
    private const int MaximumPageLength = 2_000_000;
    private static readonly HttpClient Client = new();
    private static readonly Regex RowPattern = new("<tr\\b[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CellPattern = new("<t[dh]\\b[^>]*>(.*?)</t[dh]>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TagPattern = new("<[^>]+>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex PricePattern = new("(?<symbol>[$¥￥])?\\s*(?<amount>\\d+(?:\\.\\d+)?)", RegexOptions.Compiled);
    private static readonly Regex WhiteSpacePattern = new("\\s+", RegexOptions.Compiled);

    public async Task<AiOfficialPricingQuote> GetDeepSeekPricingAsync(
        string model,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DeepSeekPricingUrl);
        request.Headers.UserAgent.ParseAdd("Inkstone/1.0 (+https://api-docs.deepseek.com)");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (html.Length > MaximumPageLength)
            throw new InvalidDataException("DeepSeek 官网定价页内容异常，已停止读取。");
        return ParseDeepSeekPricing(html, model, DateTimeOffset.Now);
    }

    public static AiOfficialPricingQuote ParseDeepSeekPricing(
        string html,
        string model,
        DateTimeOffset? retrievedAt = null)
    {
        if (string.IsNullOrWhiteSpace(html)) throw new InvalidDataException("DeepSeek 官网定价页为空。");
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("请先填写模型名称。", nameof(model));

        var rows = ExtractRows(html);
        var header = rows.FirstOrDefault(row =>
            row.Count >= 2 && string.Equals(row[0], "MODEL", StringComparison.OrdinalIgnoreCase));
        if (header is null)
            throw new InvalidDataException("DeepSeek 官网定价表结构已变化，未找到模型表头。");

        var normalizedModel = model.Trim();
        var modelColumn = header.FindIndex(cell =>
            string.Equals(cell, normalizedModel, StringComparison.OrdinalIgnoreCase));
        if (modelColumn < 1)
            throw new InvalidDataException($"DeepSeek 官网定价表未列出模型“{normalizedModel}”，未修改当前单价。");

        var modelVersion = ReadTextValue(rows, "MODEL VERSION", modelColumn) ?? string.Empty;
        var cacheHit = ReadPrice(rows, "CACHE HIT", modelColumn);
        var cacheMiss = ReadPrice(rows, "CACHE MISS", modelColumn);
        var output = ReadPrice(rows, "OUTPUT TOKENS", modelColumn);
        if (!string.Equals(cacheHit.Currency, cacheMiss.Currency, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(cacheHit.Currency, output.Currency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("DeepSeek 官网同一模型的计价币种不一致，未修改当前单价。");

        var plainText = NormalizeText(html);
        var hasPeakPricingNotice = plainText.Contains("peak/off-peak pricing", StringComparison.OrdinalIgnoreCase)
            && plainText.Contains("2x", StringComparison.OrdinalIgnoreCase);
        return new AiOfficialPricingQuote(
            "DeepSeek",
            normalizedModel,
            modelVersion,
            new AiPricingConfig
            {
                Currency = cacheHit.Currency,
                NonCachedInputPricePerMillion = cacheMiss.Amount,
                CachedInputPricePerMillion = cacheHit.Amount,
                OutputPricePerMillion = output.Amount,
                SourceUrl = DeepSeekPricingUrl,
                SourceRetrievedAt = retrievedAt ?? DateTimeOffset.Now,
            },
            DeepSeekPricingUrl,
            retrievedAt ?? DateTimeOffset.Now,
            hasPeakPricingNotice);
    }

    private static List<List<string>> ExtractRows(string html) =>
        RowPattern.Matches(html)
            .Select(match => CellPattern.Matches(match.Groups[1].Value)
                .Select(cell => NormalizeText(cell.Groups[1].Value))
                .Where(cell => cell.Length > 0)
                .ToList())
            .Where(row => row.Count > 0)
            .ToList();

    private static string? ReadTextValue(IReadOnlyList<List<string>> rows, string label, int modelColumn)
    {
        var row = rows.FirstOrDefault(item =>
            item.Count > 0 && item[0].Contains(label, StringComparison.OrdinalIgnoreCase));
        return row is not null && modelColumn < row.Count ? row[modelColumn] : null;
    }

    private static (decimal Amount, string Currency) ReadPrice(
        IReadOnlyList<List<string>> rows,
        string label,
        int modelColumn)
    {
        foreach (var row in rows)
        {
            var labelColumn = row.FindIndex(cell => cell.Contains(label, StringComparison.OrdinalIgnoreCase));
            if (labelColumn < 0) continue;
            var priceColumn = modelColumn + labelColumn;
            if (priceColumn >= row.Count) break;
            var match = PricePattern.Match(row[priceColumn]);
            if (!match.Success
                || !decimal.TryParse(match.Groups["amount"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
                break;
            var currency = match.Groups["symbol"].Value switch
            {
                "$" => "USD",
                "¥" or "￥" => "CNY",
                _ => throw new InvalidDataException($"DeepSeek 官网“{label}”缺少可识别的计价币种。"),
            };
            return (amount, currency);
        }
        throw new InvalidDataException($"DeepSeek 官网定价表结构已变化，未找到“{label}”价格。");
    }

    private static string NormalizeText(string value)
    {
        var withoutTags = TagPattern.Replace(value, " ");
        return WhiteSpacePattern.Replace(WebUtility.HtmlDecode(withoutTags), " ").Trim();
    }
}
