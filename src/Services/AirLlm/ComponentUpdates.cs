using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Maison.Models;

namespace Maison.Services.AirLlm;

/// <summary>A newer AirLLM release on GitHub, and whether maison may install it by itself.</summary>
public sealed record ComponentUpdate(string Installed, string Latest, bool InTestedRange, string PageUrl);

/// <summary>
/// Compares the AirLLM installed in maison's private environment with the latest release of its GitHub repository.
/// Only the public releases API is contacted, with a generic user agent. Installing is limited to the tested range and
/// is undone if the engine doesn't start afterwards.
/// </summary>
public static class ComponentUpdates
{
    private static string ApiUrl => Environment.GetEnvironmentVariable("MAISON_AIRLLM_UPDATE_URL") is { Length: > 0 } u
        ? u : $"https://api.github.com/repos/{AirLlm.GitHubRepo}/releases/latest";

    /// <summary>The newer release, or null when up to date (or AirLLM isn't installed). Throws when GitHub can't be reached.</summary>
    public static async Task<ComponentUpdate?> CheckAsync(CancellationToken ct = default)
    {
        var mine = AppConfig.Current.AirLlmInstalledVersion;
        if (mine.Length == 0) return null;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("maison-update-check");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        var r = await http.GetFromJsonAsync<JsonElement>(ApiUrl, ct);
        var tag = r.GetProperty("tag_name").GetString() ?? "";
        if (!UpdateCheck.IsNewer(tag, mine)) return null;
        var latest = tag.Trim().TrimStart('v', 'V');
        var page = r.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        return new ComponentUpdate(mine, latest, InRange(latest), page);
    }

    public static bool InRange(string version) =>
        Version.TryParse(version, out var v) && v >= AirLlm.Min && v < AirLlm.MaxExclusive;

    /// <summary>
    /// Installs <paramref name="u"/>, then checks the engine still starts and answers. On any failure the old version
    /// goes back. Returns a plain message for the user.
    /// </summary>
    public static async Task<(bool Ok, string Message)> ApplyAsync(ComponentUpdate u, Action<string> log, CancellationToken ct)
    {
        if (!u.InTestedRange) return (false, $"AirLLM {u.Latest} is newer than the versions this maison was tested with, so it isn't installed automatically.");
        AirLlmSidecar.Stop();
        log($"Updating AirLLM {u.Installed} → {u.Latest}…");
        bool ok = await AirLlmInstaller.InstallVersionAsync(u.Latest, log, ct);
        if (ok)
        {
            try { await AirLlmSidecar.EnsureStartedAsync(ct); ok = await AirLlmSidecar.StatusAsync(ct) is not null; }
            catch (Exception ex) { log(ex.Message); ok = false; }
            AirLlmSidecar.Stop();
        }
        if (ok) return (true, $"AirLLM is now {u.Latest}.");
        log($"The new version didn't work. Putting AirLLM {u.Installed} back…");
        bool back = await AirLlmInstaller.InstallVersionAsync(u.Installed, log, ct);
        return (false, back ? $"AirLLM {u.Latest} didn't work here, so {u.Installed} was put back." : $"AirLLM {u.Latest} didn't work and {u.Installed} couldn't be restored. Use Repair in Settings.");
    }
}
