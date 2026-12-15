namespace Pinmeld.Domain.Settings;

/// <summary>An instance-wide setting changed by instance administrators. A missing row means "use the server's configuration".</summary>
public sealed class InstanceSetting
{
    /// <summary>The networks Pinmeld answers from, one entry per line (see <c>IpAllowList</c>). Empty: every network.</summary>
    public const string AllowedNetworks = "network.allowed";

    /// <summary>Features an administrator turned on or off, as JSON (<c>{"docs":false}</c>). Features not listed follow the server's configuration.</summary>
    public const string Features = "features";

    /// <summary>OpenID Connect sign-in providers administrators added, as JSON. Client secrets are encrypted. Configured providers aren't in it.</summary>
    public const string SignInProviders = "auth.providers";

    /// <summary>Tracker OAuth apps administrators added, as JSON. Client secrets are encrypted. Trackers set up in the configuration aren't in it.</summary>
    public const string TrackerApps = "trackers.oauth";

    /// <summary>Storage caps administrators set, as JSON (<c>{"totalBytes":…,"defaultOrgBytes":…}</c>). Missing: the server's configuration.</summary>
    public const string StorageLimits = "storage.limits";

    /// <summary>The instance's look, as JSON (<c>{"accent":"#7c3aed","docs":{…}}</c>): the apps' accent colour and the default docs look. Missing: the built-in look.</summary>
    public const string Appearance = "appearance";

    /// <summary>Set once every file already in the media store has a <c>StoredObject</c> row.</summary>
    public const string StorageBackfilled = "storage.backfilled";

    /// <summary>Set once the demo organisation's sample data is all in, and removed when a reset wipes it: without it, the demo is only partly built.</summary>
    public const string DemoBuilt = "demo.built";

    /// <summary>Updates of Pinmeld itself, as JSON: whether they install automatically, the newest release seen, and the last install (see <c>UpdateService</c>).</summary>
    public const string Updates = "updates";

    /// <summary>The first-run setup guide, as JSON (<c>{"state":"dismissed","step":"email"}</c>). Missing: never opened.</summary>
    public const string Setup = "setup";

    /// <summary>The server's AI model, as JSON (<c>{"enabled":true,"baseUrl":…,"model":…,"protectedApiKey":…}</c>). Missing: the server's configuration.</summary>
    public const string Assistant = "assistant";

    public required string Key { get; init; }

    public required string Value { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid? UpdatedByUserId { get; set; }
}
