using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using NextTransfer.Core;

namespace NextTransfer.App.Services;

/// <summary>Asks GitHub once for the latest release. Every failure (offline, rate limit, bad JSON) is silent.</summary>
public static class UpdateChecker
{
    public const string RepoSlug = "8-bit-retro/spectrum-next-file-transfer";
    private const string LatestUrl = $"https://api.github.com/repos/{RepoSlug}/releases/latest";

    /// <summary>The running app's version (from <c>Directory.Build.props</c>).</summary>
    public static Version CurrentVersion { get; } =
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0);

    /// <summary>Returns the newer release's version and page, or null if there is none or the check failed.</summary>
    public static async Task<(string Version, string Url)?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NXFT-UpdateCheck", ReleaseVersion.Display(CurrentVersion)));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.GetAsync(LatestUrl, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var url = root.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            if (url is null || !url.StartsWith("https://github.com/", StringComparison.Ordinal)
                || !ReleaseVersion.IsNewer(tag, CurrentVersion))
                return null;
            return (ReleaseVersion.Display(ReleaseVersion.Parse(tag)!), url);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
                                   or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
