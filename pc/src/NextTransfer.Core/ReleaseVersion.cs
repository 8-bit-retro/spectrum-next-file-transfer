namespace NextTransfer.Core;

/// <summary>Release tags (<c>v0.9.8</c> or <c>0.9.8</c>) compared with the running app's version. No I/O.</summary>
public static class ReleaseVersion
{
    /// <summary>Parses a tag of 2–4 dot-separated numbers, with an optional leading <c>v</c>; anything else
    /// (pre-release suffixes, build metadata, blanks) gives null. Missing parts read as 0.</summary>
    public static Version? Parse(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;
        var s = tag.Trim();
        if (s[0] is 'v' or 'V')
            s = s[1..];
        if (s.Length == 0 || !s.All(c => char.IsAsciiDigit(c) || c == '.'))
            return null;
        return Version.TryParse(s, out var v) ? Normalise(v) : null;
    }

    /// <summary>True if <paramref name="tag"/> parses and is newer than <paramref name="current"/>.</summary>
    public static bool IsNewer(string? tag, Version current) =>
        Parse(tag) is { } latest && latest > Normalise(current);

    /// <summary>Formats as major.minor.build, the form used in tags and shown to users.</summary>
    public static string Display(Version v) => Normalise(v).ToString(3);

    // Version treats undefined parts (-1) as lower than 0, so 0.9.8 < 0.9.8.0; fill them in.
    private static Version Normalise(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
}
