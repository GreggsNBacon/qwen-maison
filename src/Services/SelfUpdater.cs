using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Maison.Models;

namespace Maison.Services;

/// <summary>
/// Installs a newer maison from its GitHub release. The download is checked against the SHA-256 in the release notes (this
/// catches broken downloads; it is not a signature). The new exe is staged, then swapped in after maison exits by a helper
/// (the new exe itself, started with <c>--apply-update</c>), which puts the old exe back if the new one fails to start.
/// </summary>
public static class SelfUpdater
{
    public const string ApplyArg = "--apply-update";
    public const string ProbeExitArg = "--probe-exit";
    private static readonly Regex Sha = new(@"\b([0-9a-fA-F]{64})\b", RegexOptions.Compiled);

    public static string UpdatesDir => Path.Combine(AppConfig.Folder, "updates");
    private static string PendingFile => Path.Combine(UpdatesDir, "pending.txt");

    /// <summary>A verified new exe waiting to replace this one when maison next exits.</summary>
    public static string? Pending { get; private set; }

    public static string? ShaFromNotes(string? notes) => notes is null ? null : Sha.Match(notes) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    /// <summary>True when the release carries what's needed to install it without the browser.</summary>
    public static bool CanInstall(UpdateInfo u) => u.DownloadUrl is not null && ShaFromNotes(u.Notes) is not null;

    /// <summary>Downloads, verifies and stages the update. Throws with a plain message on any problem.</summary>
    public static async Task<string> StageAsync(UpdateInfo u, IProgress<double>? progress, CancellationToken ct)
    {
        var want = ShaFromNotes(u.Notes) ?? throw new InvalidOperationException("This release has no checksum, so maison won't install it by itself.");
        var url = u.DownloadUrl ?? throw new InvalidOperationException("This release has no maison.exe to download.");
        Directory.CreateDirectory(UpdatesDir);
        var final = Path.Combine(UpdatesDir, $"maison-{u.Version}.exe");
        var part = final + ".part";
        using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("maison-update");
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? 0;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            var buf = new byte[1 << 20];
            long done = 0; int n; var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0 && (DateTime.Now - last).TotalMilliseconds > 250) { progress?.Report(100.0 * done / total); last = DateTime.Now; }
            }
        }
        string got;
        await using (var fs = File.OpenRead(part)) got = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
        if (got != want)
        {
            try { File.Delete(part); } catch { }
            throw new InvalidOperationException("The download didn't match its checksum, so it was thrown away. Try again later.");
        }
        File.Move(part, final, true);
        await File.WriteAllTextAsync(PendingFile, final, ct);
        Pending = final;
        progress?.Report(100);
        return final;
    }

    /// <summary>At start-up: pick up an update staged earlier (and clean up one that is no longer newer).</summary>
    public static void LoadPending()
    {
        try
        {
            if (!File.Exists(PendingFile)) return;
            var path = File.ReadAllText(PendingFile).Trim();
            var m = Regex.Match(Path.GetFileName(path), @"maison-(.+)\.exe$");
            if (File.Exists(path) && m.Success && UpdateCheck.IsNewer(m.Groups[1].Value, AppInfo.Version)) Pending = path;
            else { File.Delete(PendingFile); if (File.Exists(path)) File.Delete(path); }
        }
        catch { /* leave it for next time */ }
    }

    /// <summary>Starts the helper that swaps the exe once this process has ended. Call as maison exits (or right before it does).</summary>
    public static bool LaunchHelper(string? pending = null, string? target = null, int? pid = null)
    {
        pending ??= Pending;
        target ??= Environment.ProcessPath;
        if (pending is null || target is null || !File.Exists(pending)) return false;
        try
        {
            var psi = new ProcessStartInfo(pending) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add(ApplyArg);
            psi.ArgumentList.Add(pending);
            psi.ArgumentList.Add(target);
            psi.ArgumentList.Add((pid ?? Environment.ProcessId).ToString());
            Process.Start(psi);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// The helper: wait for the old maison to exit, keep it as <c>.old</c>, copy the new exe in and start it. If the new one
    /// ends within 30 seconds with an error, put the old one back. Returns the process exit code.
    /// <paramref name="startArgs"/> is for tests (what the new exe is started with).
    /// </summary>
    public static int RunHelper(string staged, string target, int pid, string[]? startArgs = null)
    {
        try
        {
            try { Process.GetProcessById(pid).WaitForExit(60_000); } catch (ArgumentException) { /* already gone */ }
            var old = target + ".old";
            for (int i = 0; i < 20 && File.Exists(target); i++)   // the exe can stay locked for a moment
            {
                try { File.Move(target, old, true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
            }
            if (File.Exists(target)) return 2;
            for (int i = 0; ; i++)   // antivirus can hold a fresh exe for a moment
            {
                try { File.Copy(staged, target, true); break; }
                catch (Exception ex) when (i < 20 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
            }

            var psi = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target)! };
            foreach (var a in startArgs ?? []) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            bool failed = false;
            if (p is not null && p.WaitForExit(30_000) && p.ExitCode != 0) failed = true;
            if (failed || p is null)
            {
                try { File.Delete(Path.Combine(Path.GetDirectoryName(staged)!, "pending.txt")); } catch { }
                try { File.Delete(target); File.Move(old, target, true); if (startArgs is not { Length: > 0 }) Process.Start(new ProcessStartInfo(target) { UseShellExecute = false }); } catch { }
                return 3;
            }
            try { File.Delete(staged); } catch { }
            try { File.Delete(Path.Combine(Path.GetDirectoryName(staged)!, "pending.txt")); } catch { }
            return 0;
        }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; return 1; }
    }

    /// <summary>Why the last <see cref="RunHelper"/> gave up (for the self-test).</summary>
    public static string? LastError { get; private set; }
}
