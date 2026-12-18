using System.Net.Http.Headers;
using FasCertManager.Protocol;

namespace FasCertManager.Core;

public sealed record UpdateInfo(string Tag, string Name, string Url, Version? Latest, Version Current, bool IsNewer);

/// <summary>Checks GitHub (releases/latest of AppInfo.UpdateRepo) for a newer version.</summary>
public sealed class UpdateChecker
{
    private readonly HttpClient _http;

    public UpdateChecker(HttpMessageHandler? handler = null)
    {
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FasCertManager", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(tag, @"\d+(\.\d+){0,3}");
        if (!m.Success) return null;
        var parts = m.Value.Split('.').ToList();
        while (parts.Count < 2) parts.Add("0");
        return Version.TryParse(string.Join('.', parts), out var v) ? v : null;
    }

    public async Task<UpdateInfo> CheckAsync(string repo, Version current, CancellationToken ct = default)
    {
        if (!AppInfo.IsUpdateRepoConfigured(repo)) throw new InvalidOperationException("Update source is not configured (AppInfo.UpdateRepo = owner/repo).");
        using var resp = await _http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest", ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) throw new InvalidOperationException($"No releases found for {repo}. The repository must be public and have a published (not draft or pre-release) release.");
        resp.EnsureSuccessStatusCode();
        return Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false), current);
    }

    public static UpdateInfo Parse(string json, Version current)
    {
        var d = MiniJson.ParseObject(json);
        string tag = MiniJson.Str(d, "tag_name");
        var latest = ParseVersion(tag);
        return new UpdateInfo(tag, MiniJson.Str(d, "name", tag), MiniJson.Str(d, "html_url"), latest, current, latest != null && latest > current);
    }
}
