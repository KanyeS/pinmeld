namespace Pinmeld.Api.Features.Updates;

/// <summary>
/// <c>Pinmeld:Updates</c>: checking for new releases of Pinmeld, and the updater service that installs them (an opt-in
/// container in docker compose; see deploy/updater/updater.sh).
/// </summary>
public sealed class UpdateOptions
{
    public const string SectionName = "Pinmeld:Updates";

    /// <summary>
    /// Ask GitHub for the newest release, twice a day. Off: the server never contacts GitHub, and admins learn of releases
    /// elsewhere. Development builds never check, as they aren't releases.
    /// </summary>
    public bool Check { get; set; } = true;

    /// <summary>The GitHub repository releases come from (owner/name).</summary>
    public string Repository { get; set; } = "KanyeS/pinmeld";

    /// <summary>GitHub's API (tests point it elsewhere).</summary>
    public string ApiUrl { get; set; } = "https://api.github.com";

    /// <summary>With automatic updates on, the hour (in the server's time zone, UTC unless TZ is set) they install in.</summary>
    public int InstallHour { get; set; } = 3;

    /// <summary>
    /// The key the updater sends (<c>X-Pinmeld-Updater-Key</c>): at least 32 characters. Usually left empty and made by
    /// the server in <see cref="UpdaterKeyFile"/>, a volume only it and the updater share.
    /// </summary>
    public string UpdaterKey { get; set; } = "";

    /// <summary>A file the server keeps the updater's key in, making it on first start. Readable by the server's group only.</summary>
    public string UpdaterKeyFile { get; set; } = "";

    public bool UpdaterEnabled => UpdaterKey.Length >= 32;
}

/// <summary>A release's version, as <c>major.minor.patch</c>. Pre-releases and development builds have none.</summary>
public readonly record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    /// <summary>
    /// Reads <c>1.2.3</c>, <c>v1.2.3</c> or <c>1.2.3+commit</c> (build details are ignored). Pre-releases
    /// (<c>0.0.0-edge.12</c>) aren't releases: null. Unit-tested.
    /// </summary>
    public static ReleaseVersion? Parse(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        var plus = value.IndexOf('+');
        if (plus >= 0)
        {
            value = value[..plus];
        }

        var parts = value.Split('.');
        if (parts.Length != 3 || value.Contains('-'))
        {
            return null;
        }

        return int.TryParse(parts[0], out var major) && int.TryParse(parts[1], out var minor) && int.TryParse(parts[2], out var patch)
            && major >= 0 && minor >= 0 && patch >= 0
            ? new ReleaseVersion(major, minor, patch)
            : null;
    }

    public int CompareTo(ReleaseVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major)
        : Minor != other.Minor ? Minor.CompareTo(other.Minor)
        : Patch.CompareTo(other.Patch);

    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;

    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;

    public static bool operator >=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) >= 0;

    public static bool operator <=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
