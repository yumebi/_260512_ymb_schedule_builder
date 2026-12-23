using System.Text.RegularExpressions;

namespace ScheduleBuilder.Core;

/// <summary>更新確認(GitHub の公開済みリリースを見る)。取れない・版番号として読めない場合は「更新なし」。</summary>
public static class UpdateCheck
{
    private static readonly Regex VersionPattern = new(@"^[vV]?(\d+(?:\.\d+){0,3})$", RegexOptions.Compiled);

    public static int[]? ParseVersion(string? text)
    {
        var m = VersionPattern.Match((text ?? "").Trim());
        return m.Success ? m.Groups[1].Value.Split('.').Select(int.Parse).ToArray() : null;
    }

    public static bool IsNewer(string? latest, string? current)
    {
        var a = ParseVersion(latest);
        var b = ParseVersion(current);
        if (a is null || b is null) return false;
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var diff = (i < a.Length ? a[i] : 0) - (i < b.Length ? b[i] : 0);
            if (diff != 0) return diff > 0;
        }
        return false;
    }

    public static bool IsAllowedUrl(string? url, string repo) =>
        url is not null && url.StartsWith($"https://github.com/{repo}/", StringComparison.Ordinal);

    public sealed record Release(string Version, string Url);

    public static async Task<Release?> FetchLatestAsync(string repo, HttpClient http, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.UserAgent.ParseAdd("YMB-UpdateCheck");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var res = await http.SendAsync(req, cts.Token);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await System.Text.Json.JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(cts.Token), cancellationToken: cts.Token);
            var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var version = ParseVersion(tag);
            if (version is null) return null;
            var url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            return new Release(string.Join('.', version), IsAllowedUrl(url, repo) ? url! : "");
        }
        catch (Exception)
        {
            return null;
        }
    }
}
