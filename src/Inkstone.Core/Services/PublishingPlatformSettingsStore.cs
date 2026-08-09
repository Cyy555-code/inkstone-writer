using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class PublishingPlatformSettingsStore
{
    private const int MaximumRuleUnits = 10_000_000;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PublishingPlatformSettingsStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(Path.GetFullPath(dataDirectory), "publishing-platforms.json");
    }

    public string FilePath { get; }

    public async Task<IReadOnlyList<PublishingPlatformDefinition>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath)) return [];
            await using var stream = File.OpenRead(FilePath);
            PublishingPlatformSettings settings;
            try
            {
                settings = await JsonSerializer.DeserializeAsync<PublishingPlatformSettings>(
                               stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                           ?? new PublishingPlatformSettings();
            }
            catch (JsonException error)
            {
                throw new InvalidDataException("自定义发布平台配置已损坏。", error);
            }

            if (settings.SchemaVersion > PublishingPlatformSettings.CurrentSchemaVersion)
                throw new InvalidDataException(
                    $"发布平台配置版本 {settings.SchemaVersion} 高于当前支持版本。");

            return (settings.CustomPlatforms ?? [])
                .Where(definition => definition is not null)
                .Select(NormalizeCustomDefinition)
                .Where(definition => !string.IsNullOrWhiteSpace(definition.DisplayName)
                                     && TryNormalizeWebUrl(definition.AuthorPortalUrl, out _))
                .GroupBy(definition => definition.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last().Copy())
                .OrderBy(definition => definition.SortOrder)
                .ThenBy(definition => definition.DisplayName, StringComparer.CurrentCulture)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(
        IEnumerable<PublishingPlatformDefinition> customPlatforms,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customPlatforms);
        var normalized = customPlatforms
            .Where(definition => definition is not null)
            .Select(NormalizeCustomDefinition)
            .ToList();
        foreach (var definition in normalized)
        {
            if (string.IsNullOrWhiteSpace(definition.DisplayName))
                throw new InvalidDataException("自定义发布平台缺少名称。");
            if (!TryNormalizeWebUrl(definition.AuthorPortalUrl, out var portalUrl))
                throw new InvalidDataException($"“{definition.DisplayName}”缺少有效的作者后台地址。");
            definition.AuthorPortalUrl = portalUrl;
            if (!string.IsNullOrWhiteSpace(definition.HelpUrl))
            {
                if (!TryNormalizeWebUrl(definition.HelpUrl, out var helpUrl))
                    throw new InvalidDataException($"“{definition.DisplayName}”的规则帮助地址无效。");
                definition.HelpUrl = helpUrl;
            }
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var settings = new PublishingPlatformSettings
            {
                CustomPlatforms = normalized
                    .GroupBy(definition => definition.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.Last())
                    .ToList(),
            };
            var temporaryPath = FilePath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var json = JsonSerializer.Serialize(settings, JsonOptions);
                await File.WriteAllTextAsync(
                    temporaryPath, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                File.Move(temporaryPath, FilePath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public static PublishingPlatformDefinition NormalizeCustomDefinition(
        PublishingPlatformDefinition value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var minimum = Math.Clamp(value.MinimumContentUnits, 0, MaximumRuleUnits);
        var maximum = Math.Clamp(value.MaximumContentUnits, 0, MaximumRuleUnits);
        if (minimum > 0 && maximum > 0 && minimum > maximum)
            (minimum, maximum) = (maximum, minimum);

        return new PublishingPlatformDefinition
        {
            Id = NormalizeCustomId(value.Id),
            DisplayName = TrimTo(value.DisplayName, 60),
            Region = string.IsNullOrWhiteSpace(value.Region) ? "自定义" : TrimTo(value.Region, 24),
            AuthorPortalUrl = value.AuthorPortalUrl?.Trim() ?? string.Empty,
            HelpUrl = value.HelpUrl?.Trim() ?? string.Empty,
            CountUnit = Enum.IsDefined(value.CountUnit) ? value.CountUnit : PublishingCountUnit.Characters,
            MaximumTitleUnits = Math.Clamp(value.MaximumTitleUnits, 0, 10_000),
            MinimumContentUnits = minimum,
            MaximumContentUnits = maximum,
            RemindAboutSynopsis = value.RemindAboutSynopsis,
            RemindAboutCover = value.RemindAboutCover,
            IsBuiltIn = false,
            SortOrder = Math.Max(1_000, value.SortOrder),
        };
    }

    public static bool TryNormalizeWebUrl(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrWhiteSpace(uri.UserInfo))
            return false;
        normalized = uri.AbsoluteUri;
        return true;
    }

    private static string NormalizeCustomId(string? value)
    {
        var id = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return id.StartsWith("custom-", StringComparison.Ordinal)
               && id.Length <= 64
               && id.All(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            ? id
            : $"custom-{Guid.NewGuid():N}";
    }

    private static string TrimTo(string? value, int maximumLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length <= maximumLength ? trimmed : trimmed[..maximumLength];
    }
}
