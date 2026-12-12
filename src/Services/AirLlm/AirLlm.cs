using System.Diagnostics;
using Maison.Models;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;

namespace Maison.Services.AirLlm;

/// <summary>A big model Chat can use through AirLLM (a Hugging Face repo; needs the original, uncompressed weights).</summary>
public sealed record BigModel(string Repo, double SizeGb, string Title, string Description)
{
    /// <summary>Original download plus the layer-by-layer copy AirLLM makes of it.</summary>
    public double DiskGb => SizeGb * 2;
}

public static class AirLlmCatalog
{
    public static readonly BigModel[] All =
    [
        new("Qwen/Qwen2.5-72B-Instruct", 145, "Qwen 2.5 · 72B", "Large and capable. Needs about 300 GB of disk. Very slow: seconds per word."),
        new("Qwen/Qwen3-32B", 66, "Qwen 3 · 32B", "Dense 32B with thinking. About 130 GB of disk."),
        new("Qwen/Qwen3-235B-A22B-Instruct-2507", 470, "Qwen 3 · 235B", "Biggest Qwen on offer. About 950 GB of disk. Extremely slow."),
        new("Qwen/Qwen2.5-0.5B-Instruct", 1, "Qwen 2.5 · 0.5B (test)", "Tiny. Only to check that big models work on this PC."),
    ];

    public static BigModel? Find(string repo) => All.FirstOrDefault(m => string.Equals(m.Repo, repo, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Where AirLLM lives on disk and the version window maison has been written for.</summary>
public static class AirLlm
{
    /// <summary>Tested range: newer releases outside it are shown but never installed automatically.</summary>
    public static readonly Version Min = new(3, 0, 0);
    public static readonly Version MaxExclusive = new(5, 0, 0);
    public const string UvVersion = "0.13.7";
    public const string PythonVersion = "3.12";
    public const string TorchIndex = "https://download.pytorch.org/whl/cu128";
    public const string GitHubRepo = "lyogavin/airllm";

    public static string Root => Path.Combine(AppConfig.Folder, "airllm");
    public static string UvExe => Path.Combine(Root, "bin", "uv.exe");
    public static string VenvDir => Path.Combine(Root, "venv");
    public static string PythonExe => Path.Combine(VenvDir, "Scripts", "python.exe");
    public static string SidecarPy => Path.Combine(Root, "sidecar.py");
    public static string ModelsDir => AppConfig.Current.AirLlmModelsFolder is { Length: > 0 } f ? f : Path.Combine(Root, "models");
    public static string HfHome => Path.Combine(ModelsDir, "hf");

    public static bool Installed => AirLlmSidecar.StubPython is not null || (AppConfig.Current.AirLlmInstalledVersion.Length > 0 && File.Exists(PythonExe));
    /// <summary>Graphics cards under 8 GB (nvidia-smi reports an 8 GB card as just under 8, hence 7.5).</summary>
    public static bool Recommended(GpuInfo? gpu) => gpu is { TotalGb: > 0 and < 7.5 };

    /// <summary>Big models are on, installed and one is picked for Chat.</summary>
    public static bool ChatActive => AppConfig.Current is { AirLlmEnabled: true, AirLlmActiveModel.Length: > 0 } && Installed;

    /// <summary>Environment for every Python/uv process: caches stay inside maison's folder, nothing leaks to the user's own setup.</summary>
    public static Dictionary<string, string> Env() => new()
    {
        ["UV_CACHE_DIR"] = Path.Combine(Root, "uv-cache"),
        ["UV_PYTHON_INSTALL_DIR"] = Path.Combine(Root, "python"),
        ["UV_NO_CONFIG"] = "1",
        ["HF_HOME"] = HfHome,
        ["HF_HUB_DISABLE_TELEMETRY"] = "1",
        ["HF_HUB_DISABLE_SYMLINKS_WARNING"] = "1",
        ["PYTHONUNBUFFERED"] = "1",
        ["PYTHONIOENCODING"] = "utf-8",
    };

    public static void ExtractSidecar()
    {
        Directory.CreateDirectory(Root);
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("airllm/sidecar.py")
            ?? throw new InvalidOperationException("sidecar.py is missing from this build.");
        using var d = File.Create(SidecarPy);
        s.CopyTo(d);
    }

    /// <summary>"4.0.1" from an installed airllm, or null.</summary>
    public static async Task<string?> InstalledVersionAsync(CancellationToken ct = default)
    {
        if (!File.Exists(PythonExe)) return null;
        string? v = null;
        int code = await Installer.RunAsync(PythonExe, ["-c", "import importlib.metadata as m;print('V='+m.version('airllm'))"],
            l => { if (l.StartsWith("V=")) v = l[2..].Trim(); }, ct, Env());
        return code == 0 ? v : null;
    }
}

/// <summary>Installs and removes maison's private Python environment (uv + Python + torch + airllm). Never touches the user's own Python.</summary>
public static class AirLlmInstaller
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task InstallAsync(Action<string> log, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(AirLlm.Root);
        AirLlm.ExtractSidecar();

        // 1. uv (one small exe that fetches Python and makes the environment)
        if (!File.Exists(AirLlm.UvExe))
        {
            log($"Downloading uv {AirLlm.UvVersion} (Python environment tool)…");
            var baseUrl = $"https://github.com/astral-sh/uv/releases/download/{AirLlm.UvVersion}/uv-x86_64-pc-windows-msvc.zip";
            var zip = Path.Combine(AirLlm.Root, "uv.zip.part");
            await DownloadAsync(baseUrl, zip, progress, ct);
            var want = (await Http.GetStringAsync(baseUrl + ".sha256", ct)).Split(' ', '\t', '\r', '\n')[0].Trim().ToLowerInvariant();
            string got;
            await using (var fs = File.OpenRead(zip)) got = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            if (want.Length != 64 || got != want) { File.Delete(zip); throw new InvalidOperationException("The uv download didn't match its checksum. Try again."); }
            Directory.CreateDirectory(Path.GetDirectoryName(AirLlm.UvExe)!);
            using (var z = ZipFile.OpenRead(zip))
                z.GetEntry("uv.exe")?.ExtractToFile(AirLlm.UvExe, true);
            File.Delete(zip);
            if (!File.Exists(AirLlm.UvExe)) throw new InvalidOperationException("uv.exe wasn't found in the download.");
        }
        progress.Report(100);

        // 2. Python environment
        log($"Creating the Python {AirLlm.PythonVersion} environment…");
        var env = AirLlm.Env();
        if (await Installer.RunAsync(AirLlm.UvExe, ["venv", "--python", AirLlm.PythonVersion, "--clear", AirLlm.VenvDir], log, ct, env) != 0)
            throw new InvalidOperationException("Couldn't create the Python environment (see the log).");

        // 3. torch: the CUDA build when there is an NVIDIA GPU, the plain build otherwise
        bool gpu = await SystemProbe.QueryGpuAsync() is not null;
        log(gpu ? "Installing PyTorch with NVIDIA GPU support (about 3 GB)…" : "No NVIDIA GPU found: installing PyTorch for the CPU. Big models will be extremely slow.");
        List<string> torch = ["pip", "install", "--python", AirLlm.PythonExe, "torch"];
        if (gpu) torch.AddRange(["--index-url", AirLlm.TorchIndex, "--extra-index-url", "https://pypi.org/simple", "--index-strategy", "unsafe-best-match"]);
        if (await Installer.RunAsync(AirLlm.UvExe, torch, log, ct, env) != 0)
            throw new InvalidOperationException("Couldn't install PyTorch (see the log).");

        // 4. airllm itself, inside the tested range
        log("Installing AirLLM…");
        var spec = $"airllm>={AirLlm.Min},<{AirLlm.MaxExclusive}";
        if (await Installer.RunAsync(AirLlm.UvExe, ["pip", "install", "--python", AirLlm.PythonExe, spec], log, ct, env) != 0)
            throw new InvalidOperationException("Couldn't install AirLLM (see the log).");
        var ver = await AirLlm.InstalledVersionAsync(ct) ?? throw new InvalidOperationException("AirLLM installed but can't be imported.");
        AppConfig.Current.AirLlmInstalledVersion = ver;
        AppConfig.Current.Save();
        log($"AirLLM {ver} is ready.");
    }

    /// <summary>Installs exactly this airllm version (an update, or a rollback).</summary>
    public static async Task<bool> InstallVersionAsync(string version, Action<string> log, CancellationToken ct)
    {
        int code = await Installer.RunAsync(AirLlm.UvExe, ["pip", "install", "--python", AirLlm.PythonExe, $"airllm=={version}"], log, ct, AirLlm.Env());
        if (code != 0) return false;
        var v = await AirLlm.InstalledVersionAsync(ct);
        if (v is null) return false;
        AppConfig.Current.AirLlmInstalledVersion = v;
        AppConfig.Current.Save();
        return true;
    }

    /// <summary>Removes the environment and downloaded models.</summary>
    public static void Remove(bool keepModels)
    {
        AirLlmSidecar.Stop();
        foreach (var d in new[] { AirLlm.VenvDir, Path.Combine(AirLlm.Root, "python"), Path.Combine(AirLlm.Root, "uv-cache"), Path.Combine(AirLlm.Root, "bin") })
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { /* in use: left for next time */ }
        if (!keepModels)
        {
            try { if (Directory.Exists(AirLlm.ModelsDir)) Directory.Delete(AirLlm.ModelsDir, true); } catch { }
            AppConfig.Current.AirLlmModels.Clear();
            AppConfig.Current.AirLlmActiveModel = "";
        }
        AppConfig.Current.AirLlmInstalledVersion = "";
        AppConfig.Current.Save();
    }

    private static async Task DownloadAsync(string url, string path, IProgress<double> progress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(path);
        var buf = new byte[1 << 20];
        long done = 0; int n; var last = DateTime.MinValue;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if (total > 0 && (DateTime.Now - last).TotalMilliseconds > 250) { progress.Report(100.0 * done / total); last = DateTime.Now; }
        }
    }

    /// <summary>Downloads a big model's weights into the models folder (huggingface-hub inside the environment).</summary>
    public static async Task<bool> DownloadModelAsync(string repo, Action<string> log, CancellationToken ct)
    {
        var script = "import sys\nfrom huggingface_hub import snapshot_download\nprint('PATH='+snapshot_download(sys.argv[1]))";
        int code = await Installer.RunAsync(AirLlm.PythonExe, ["-c", script, repo], log, ct, AirLlm.Env());
        if (code != 0) return false;
        var cfg = AppConfig.Current;
        if (!cfg.AirLlmModels.Contains(repo, StringComparer.OrdinalIgnoreCase)) cfg.AirLlmModels.Add(repo);
        cfg.Save();
        return true;
    }

    public static void DeleteModel(string repo)
    {
        var cfg = AppConfig.Current;
        cfg.AirLlmModels.RemoveAll(m => string.Equals(m, repo, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(cfg.AirLlmActiveModel, repo, StringComparison.OrdinalIgnoreCase)) cfg.AirLlmActiveModel = "";
        cfg.Save();
        // HF cache folders are "models--<org>--<name>"; AirLLM keeps its layer shards inside the snapshot, so this removes both.
        var hf = Path.Combine(AirLlm.HfHome, "hub", "models--" + repo.Replace("/", "--"));
        try { if (Directory.Exists(hf)) Directory.Delete(hf, true); } catch { }
    }
}
