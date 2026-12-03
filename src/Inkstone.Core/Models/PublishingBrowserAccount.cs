namespace Inkstone.Core.Models;

/// <summary>
/// Local, non-secret metadata for a publishing account attached to an embedded browser profile.
/// Authentication cookies remain in the browser profile and are never loaded into this model.
/// </summary>
public sealed class PublishingBrowserAccount
{
    public string ProviderId { get; set; } = PublishingPlatformIds.Fanqie;
    public string AccountLabel { get; set; } = string.Empty;
    public bool IsBound { get; set; }
    public DateTimeOffset? BoundAt { get; set; }

    public PublishingBrowserAccount Copy() => new()
    {
        ProviderId = ProviderId,
        AccountLabel = AccountLabel,
        IsBound = IsBound,
        BoundAt = BoundAt,
    };
}

public sealed class PublishingBrowserAccountLibrary
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<PublishingBrowserAccount> Accounts { get; set; } = [];
}
