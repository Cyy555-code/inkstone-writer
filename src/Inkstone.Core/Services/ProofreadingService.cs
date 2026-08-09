using System.Text.RegularExpressions;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed partial class ProofreadingService
{
    private static readonly Dictionary<string, string> CommonTypos = new()
    {
        ["既使"] = "即使",
        ["在次"] = "再次",
        ["迫不急待"] = "迫不及待",
        ["按步就班"] = "按部就班",
        ["一愁莫展"] = "一筹莫展",
        ["震憾"] = "震撼",
        ["必竟"] = "毕竟",
        ["甘败下风"] = "甘拜下风",
        ["不径而走"] = "不胫而走",
        ["针贬"] = "针砭",
        ["明查秋毫"] = "明察秋毫",
        ["按耐不住"] = "按捺不住",
        ["出奇不意"] = "出其不意",
        ["再接再励"] = "再接再厉",
        ["走头无路"] = "走投无路",
        ["世外桃园"] = "世外桃源",
        ["一诺千斤"] = "一诺千金",
        ["悬梁刺骨"] = "悬梁刺股",
        ["黄梁美梦"] = "黄粱美梦",
        ["谈笑风声"] = "谈笑风生",
        ["名列前矛"] = "名列前茅",
        ["默守成规"] = "墨守成规",
        ["无精打彩"] = "无精打采",
    };

    public IReadOnlyList<ReviewIssue> Review(string text) => Review(text, new ProofreadingSettings());

    public IReadOnlyList<ReviewIssue> Review(string text, ProofreadingSettings? settings)
    {
        settings ??= new ProofreadingSettings();
        var issues = new List<ReviewIssue>();
        if (string.IsNullOrWhiteSpace(text)) return issues;

        if (settings.DetectCommonTypos)
        {
            var typoDictionary = new Dictionary<string, string>(CommonTypos, StringComparer.Ordinal);
            foreach (var entry in settings.Dictionary.Where(entry =>
                         entry.Type == CustomDictionaryEntryType.Replacement
                         && !string.IsNullOrWhiteSpace(entry.Term)
                         && !string.IsNullOrWhiteSpace(entry.Replacement)))
                typoDictionary[entry.Term.Trim()] = entry.Replacement.Trim();

            foreach (var (wrong, correct) in typoDictionary)
            {
                var start = 0;
                while ((start = text.IndexOf(wrong, start, StringComparison.Ordinal)) >= 0)
                {
                    issues.Add(CreateIssue(
                        ReviewIssueType.Typo,
                        $"“{wrong}”可能有误",
                        $"这里可能想表达“{correct}”。",
                        correct,
                        start,
                        wrong));
                    start += wrong.Length;
                }
            }
        }

        if (settings.DetectPunctuation)
        {
            foreach (Match match in RepeatedPunctuationRegex().Matches(text))
            {
                issues.Add(CreateIssue(
                    ReviewIssueType.Punctuation,
                    "标点重复",
                    $"“{match.Value}”出现了连续重复。",
                    match.Groups[1].Value,
                    match.Index,
                    match.Value));
            }

            foreach (Match match in HalfWidthPunctuationRegex().Matches(text))
            {
                var symbol = match.Groups[1].Value;
                var replacement = symbol switch
                {
                    "," => "，",
                    "!" => "！",
                    "?" => "？",
                    ";" => "；",
                    ":" => "：",
                    _ => symbol,
                };
                issues.Add(CreateIssue(
                    ReviewIssueType.Punctuation,
                    "中英文标点混用",
                    $"中文句子中使用了半角标点“{symbol}”。",
                    replacement,
                    match.Groups[1].Index,
                    symbol));
            }

            AddUnbalancedPairIssues(issues, text, '“', '”');
            AddUnbalancedPairIssues(issues, text, '‘', '’');
            AddUnbalancedPairIssues(issues, text, '《', '》');
            AddUnbalancedPairIssues(issues, text, '（', '）');
            AddUnbalancedPairIssues(issues, text, '【', '】');
        }

        if (settings.DetectDeDiUsage)
        {
            foreach (Match match in DeDiUsageRegex().Matches(text))
            {
                var wrongIndex = match.Index + match.Value.IndexOf('的');
                issues.Add(CreateIssue(
                    ReviewIssueType.Typo,
                    "“的 / 地”用法",
                    "状语修饰动作时通常使用“地”。",
                    "地",
                    wrongIndex,
                    "的"));
            }
        }

        if (settings.DetectRepeatedWords)
        {
            foreach (Match match in RepeatedWordRegex().Matches(text))
            {
                issues.Add(CreateIssue(
                    ReviewIssueType.Style,
                    "词语重复",
                    $"“{match.Value}”可能造成不必要的重复。",
                    "保留一次，或换成更具体的动作描写",
                    match.Index,
                    match.Value));
            }
        }

        if (settings.DetectExtraSpaces)
        {
            foreach (Match match in ExtraSpaceRegex().Matches(text))
            {
                issues.Add(CreateIssue(
                    ReviewIssueType.Punctuation,
                    "多余空格",
                    "这里有连续的空格。",
                    "删除多余空格",
                    match.Index,
                    match.Value));
            }
        }

        if (settings.DetectLongSentences)
        {
            var sentenceStart = 0;
            var threshold = ProofreadingSettings.NormalizeLongSentenceThreshold(settings.LongSentenceThreshold);
            foreach (Match match in SentenceRegex().Matches(text))
            {
                var sentence = match.Value.Trim();
                if (CountWords(sentence) > threshold)
                {
                    issues.Add(CreateIssue(
                        ReviewIssueType.Style,
                        "句子较长",
                        $"这个句子超过 {threshold} 字，可能影响阅读节奏。",
                        "考虑在动作或转折处拆成两句",
                        text.IndexOf(sentence, sentenceStart, StringComparison.Ordinal),
                        sentence[..Math.Min(24, sentence.Length)]));
                }
                sentenceStart = match.Index + match.Length;
            }
        }

        return FilterIssues(text, issues, settings);
    }

    public IReadOnlyList<ReviewIssue> FilterIssues(
        string text,
        IEnumerable<ReviewIssue> issues,
        ProofreadingSettings? settings)
    {
        settings ??= new ProofreadingSettings();
        var protectedTerms = settings.Dictionary
            .Where(entry => entry.Type == CustomDictionaryEntryType.ProtectedTerm)
            .Select(entry => entry.Term.Trim())
            .Where(term => term.Length > 0)
            .ToList();
        var ignoredTerms = settings.Dictionary
            .Where(entry => entry.Type == CustomDictionaryEntryType.IgnoredTerm)
            .Select(entry => entry.Term.Trim())
            .Where(term => term.Length > 0)
            .ToList();

        return issues
            .Where(issue =>
                IsEnabledByRules(issue, settings)
                && !OverlapsAnyTerm(text, issue, protectedTerms)
                && !MatchesIgnoredTerm(text, issue, ignoredTerms))
            .GroupBy(issue => (issue.Type, issue.Title, issue.Index, issue.Excerpt, issue.Suggestion))
            .Select(group => group.First())
            .OrderBy(issue => issue.Index < 0 ? int.MaxValue : issue.Index)
            .ThenBy(issue => issue.Type)
            .ThenBy(issue => issue.Title, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsEnabledByRules(ReviewIssue issue, ProofreadingSettings settings)
    {
        var label = $"{issue.Title} {issue.Message}";
        if (label.Contains("的 / 地", StringComparison.Ordinal) || label.Contains("的地", StringComparison.Ordinal))
            return settings.DetectDeDiUsage;
        if (label.Contains("重复词", StringComparison.Ordinal) || label.Contains("词语重复", StringComparison.Ordinal))
            return settings.DetectRepeatedWords;
        if (label.Contains("空格", StringComparison.Ordinal))
            return settings.DetectExtraSpaces;
        if (label.Contains("长句", StringComparison.Ordinal) || label.Contains("句子较长", StringComparison.Ordinal))
            return settings.DetectLongSentences;
        return issue.Type switch
        {
            ReviewIssueType.Typo => settings.DetectCommonTypos,
            ReviewIssueType.Punctuation => settings.DetectPunctuation,
            _ => true,
        };
    }

    private static bool OverlapsAnyTerm(string text, ReviewIssue issue, IEnumerable<string> terms)
    {
        if (issue.Index < 0) return false;
        var issueLength = Math.Max(1, issue.Excerpt?.Length ?? 0);
        foreach (var term in terms)
        {
            var searchIndex = 0;
            while ((searchIndex = text.IndexOf(term, searchIndex, StringComparison.Ordinal)) >= 0)
            {
                if (issue.Index < searchIndex + term.Length && searchIndex < issue.Index + issueLength)
                    return true;
                searchIndex += term.Length;
            }
        }
        return false;
    }

    private static bool MatchesIgnoredTerm(string text, ReviewIssue issue, IEnumerable<string> terms)
    {
        foreach (var term in terms)
        {
            if (string.Equals(issue.Excerpt, term, StringComparison.Ordinal)
                || issue.Title.Contains(term, StringComparison.Ordinal)
                || issue.Message.Contains(term, StringComparison.Ordinal)
                || OverlapsAnyTerm(text, issue, [term]))
                return true;
        }
        return false;
    }

    public static int CountWords(string? text) =>
        string.IsNullOrEmpty(text) ? 0 : WordRegex().Matches(text).Count;

    private static ReviewIssue CreateIssue(
        ReviewIssueType type,
        string title,
        string message,
        string suggestion,
        int index,
        string excerpt) => new()
        {
            Type = type,
            Title = title,
            Message = message,
            Suggestion = suggestion,
            Index = index,
            Excerpt = excerpt,
        };

    private static void AddUnbalancedPairIssues(List<ReviewIssue> issues, string text, char open, char close)
    {
        var unmatchedOpenings = new Stack<int>();
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == open)
            {
                unmatchedOpenings.Push(index);
                continue;
            }

            if (text[index] != close) continue;
            if (unmatchedOpenings.Count > 0)
            {
                unmatchedOpenings.Pop();
                continue;
            }

            issues.Add(CreateIssue(
                ReviewIssueType.Punctuation,
                "成对标点未闭合",
                $"“{close}”前缺少对应的“{open}”。",
                $"补全缺少的“{open}”",
                index,
                close.ToString()));
        }

        foreach (var index in unmatchedOpenings.OrderBy(value => value))
        {
            issues.Add(CreateIssue(
                ReviewIssueType.Punctuation,
                "成对标点未闭合",
                $"“{open}”后缺少对应的“{close}”。",
                $"补全缺少的“{close}”",
                index,
                open.ToString()));
        }
    }

    [GeneratedRegex(@"([，。！？；：])\1+")]
    private static partial Regex RepeatedPunctuationRegex();

    [GeneratedRegex(@"(?<=[\u3400-\u9fff])([,!?;:])(?=[\u3400-\u9fff])")]
    private static partial Regex HalfWidthPunctuationRegex();

    [GeneratedRegex(@"(?:飞快|缓慢|轻轻|重重|悄悄|认真|迅速)的(?:跑|走|说|问|看|转身|关上|推开)")]
    private static partial Regex DeDiUsageRegex();

    [GeneratedRegex(@"非常(?:地)?非常|真的(?:是)?真的|慢慢地慢慢")]
    private static partial Regex RepeatedWordRegex();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex ExtraSpaceRegex();

    [GeneratedRegex(@"[^。！？]*[。！？]|[^。！？]+$")]
    private static partial Regex SentenceRegex();

    [GeneratedRegex(@"[\u3400-\u9fff]|[A-Za-z0-9]+(?:['’-][A-Za-z0-9]+)*")]
    private static partial Regex WordRegex();
}
