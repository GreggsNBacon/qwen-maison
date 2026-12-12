using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Maison.Models;
using Maison.Services.Chat;

namespace Maison.Services.AirLlm;

/// <summary>
/// maison.exe --airllm &lt;python.exe&gt; (with MAISON_CONFIG_DIR set to a scratch folder): exercises the big-model plumbing with the
/// sidecar's --stub mode (no torch, no download), the update logic against a local server, and the self-update swap and rollback.
/// Run it from the published exe: the swap test starts copies of it.
/// </summary>
public static class AirLlmSelfTest
{
    public static async Task<string> RunAsync(string python, string dir)
    {
        var r = new List<string>();
        void Add(string name, bool ok, string extra = "") => r.Add($"{name}={(ok ? "ok" : "FAIL")}{(extra.Length > 0 ? " (" + extra + ")" : "")}");
        var cfg = AppConfig.Current;
        Environment.SetEnvironmentVariable("MAISON_AIRLLM_PYTHON", python);
        try
        {
            // --- sidecar + chat backend
            cfg.AirLlmEnabled = true; cfg.AirLlmActiveModel = "Qwen/Test-Model"; cfg.AirLlmContext = 2048;
            var url = await AirLlmSidecar.EnsureStartedAsync();
            Add("sidecarStarts", url.StartsWith("http://127.0.0.1:"));
            var content = new StringBuilder(); var thinking = new StringBuilder(); StreamDone? done = null;
            await foreach (var ev in new OllamaChatBackend().StreamAsync(url, cfg.AirLlmActiveModel, [new BackendMessage("user", "hello big model", [])], CancellationToken.None))
            {
                if (ev is ContentDelta c) content.Append(c.Text);
                else if (ev is ThinkingDelta t) thinking.Append(t.Text);
                else if (ev is StreamDone d) done = d;
            }
            Add("streamContent", content.ToString().Contains("stub reply to: hello big model"), content.ToString());
            Add("streamThinking", thinking.ToString() == "stub thinking", thinking.ToString());
            Add("streamDone", done is { ReplyTokens: > 0 });
            var whole = await new OllamaChatBackend().CompleteAsync(url, cfg.AirLlmActiveModel, "ping", CancellationToken.None);
            Add("complete", whole.Contains("stub reply to: ping"), whole);
            using (var http = new HttpClient())
            {
                var show = await http.PostAsync(url + "/api/show", new StringContent("{}", Encoding.UTF8, "application/json"));
                var body = await show.Content.ReadAsStringAsync();
                Add("showContext", body.Contains("\"airllm.context_length\": 2048"), body.Length > 120 ? body[..120] : body);
            }

            // --- routing
            var inner = new ChatEnvironment(
                () => Task.FromResult<(string, string, int)?>(("http://inner", "inner-model", 1000)),
                _ => Task.FromResult(true), () => false, _ => "http://inner");
            var wrapped = AirLlmRouting.Wrap(inner);
            var m = await wrapped.Model();
            Add("routeBig", m is { } mm && mm.Item2 == "Qwen/Test-Model" && mm.Item1 == url && mm.Item3 == 2048, m?.ToString() ?? "null");
            Add("routeUrl", wrapped.PoolUrlFor("c1") == url);
            Add("routeNoVision", !await wrapped.HasVision("Qwen/Test-Model") && await wrapped.HasVision("other"));
            cfg.AirLlmActiveModel = "";
            var m2 = await wrapped.Model();
            Add("routeOllamaWhenNone", m2 is { } x && x.Item1 == "http://inner" && wrapped.PoolUrlFor("c1") == "http://inner");
            cfg.AirLlmActiveModel = "Qwen/Test-Model";
            cfg.AirLlmEnabled = false;
            Add("routeOffWhenDisabled", (await wrapped.Model()) is { } y && y.Item1 == "http://inner");
            AirLlmSidecar.Stop();
            Add("sidecarStops", AirLlmSidecar.BaseUrl is null);

            // --- AirLLM update logic against a local "GitHub"
            Add("rangeRules", ComponentUpdates.InRange("4.0.1") && ComponentUpdates.InRange("3.0.0") && !ComponentUpdates.InRange("2.9.9") && !ComponentUpdates.InRange("5.0.0"));
            cfg.AirLlmInstalledVersion = "4.0.1";
            await using (var fake = new FakeServer())
            {
                fake.Routes["/release-new"] = ("application/json", Encoding.UTF8.GetBytes("{\"tag_name\":\"v4.2.0\",\"html_url\":\"https://example.test/r\"}"));
                fake.Routes["/release-big"] = ("application/json", Encoding.UTF8.GetBytes("{\"tag_name\":\"v9.0.0\",\"html_url\":\"https://example.test/r\"}"));
                fake.Routes["/release-same"] = ("application/json", Encoding.UTF8.GetBytes("{\"tag_name\":\"v4.0.1\"}"));
                Environment.SetEnvironmentVariable("MAISON_AIRLLM_UPDATE_URL", fake.Url + "/release-new");
                var u1 = await ComponentUpdates.CheckAsync();
                Add("updateFound", u1 is { Latest: "4.2.0", InTestedRange: true });
                Environment.SetEnvironmentVariable("MAISON_AIRLLM_UPDATE_URL", fake.Url + "/release-big");
                var u2 = await ComponentUpdates.CheckAsync();
                Add("updateOutOfRange", u2 is { Latest: "9.0.0", InTestedRange: false });
                var (applied, msg) = await ComponentUpdates.ApplyAsync(u2!, _ => { }, CancellationToken.None);
                Add("updateOutOfRangeNotApplied", !applied && cfg.AirLlmInstalledVersion == "4.0.1", msg);
                Environment.SetEnvironmentVariable("MAISON_AIRLLM_UPDATE_URL", fake.Url + "/release-same");
                Add("updateNoneWhenSame", await ComponentUpdates.CheckAsync() is null);

                // --- maison self-update: download, checksum, swap, rollback
                var payload = RandomNumberGenerator.GetBytes(300_000);
                var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
                fake.Routes["/maison-9.9.9.exe"] = ("application/octet-stream", payload);
                var info = new UpdateInfo("9.9.9", "https://example.test", fake.Url + "/maison-9.9.9.exe", "notes\nSHA-256: " + sha);
                var bad = new UpdateInfo("9.9.8", "https://example.test", fake.Url + "/maison-9.9.9.exe", "notes\nSHA-256: " + new string('a', 64));
                var none = new UpdateInfo("9.9.7", "https://example.test", fake.Url + "/maison-9.9.9.exe", "no hash here");
                Add("canInstallRules", SelfUpdater.CanInstall(info) && !SelfUpdater.CanInstall(none) && SelfUpdater.ShaFromNotes(info.Notes) == sha);
                var staged = await SelfUpdater.StageAsync(info, null, CancellationToken.None);
                Add("stageOk", File.Exists(staged) && SHA256.HashData(File.ReadAllBytes(staged)).SequenceEqual(SHA256.HashData(payload)) && SelfUpdater.Pending == staged);
                string? badMsg = null;
                try { await SelfUpdater.StageAsync(bad, null, CancellationToken.None); } catch (InvalidOperationException ex) { badMsg = ex.Message; }
                Add("stageRejectsBadHash", badMsg is not null && !File.Exists(Path.Combine(SelfUpdater.UpdatesDir, "maison-9.9.8.exe")) && !File.Exists(Path.Combine(SelfUpdater.UpdatesDir, "maison-9.9.8.exe.part")), badMsg ?? "no error");
                File.Delete(staged);
            }

            // swap: staged = this exe (a real, startable maison), target = a stand-in "old" file
            var self = Environment.ProcessPath!;
            var work = Path.Combine(dir, "swap"); Directory.CreateDirectory(work);
            var stagedExe = Path.Combine(work, "maison-new.exe"); File.Copy(self, stagedExe, true);
            using var dummy = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
            dummy.WaitForExit();
            var target = Path.Combine(work, "maison.exe");
            File.WriteAllText(target, "OLD");
            int ok = SelfUpdater.RunHelper(stagedExe, target, dummy.Id, ["--probe-exit", "0"]);
            Add("swapOk", ok == 0 && SHA256.HashData(File.ReadAllBytes(target)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(self))) && File.ReadAllText(target + ".old") == "OLD", $"code={ok}");
            await Task.Delay(1500);   // let antivirus finish with the copy
            File.Copy(self, stagedExe, true);   // a successful swap deletes the staged exe
            File.WriteAllText(target, "OLD"); try { File.Delete(target + ".old"); } catch { }
            int bad2 = SelfUpdater.RunHelper(stagedExe, target, dummy.Id, ["--probe-exit", "3"]);
            Add("swapRollsBack", bad2 == 3 && File.ReadAllText(target) == "OLD", $"code={bad2} {SelfUpdater.LastError}");
        }
        catch (Exception ex) { r.Add($"error={ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            AirLlmSidecar.Stop();
            Environment.SetEnvironmentVariable("MAISON_AIRLLM_PYTHON", null);
            Environment.SetEnvironmentVariable("MAISON_AIRLLM_UPDATE_URL", null);
        }
        return "AIRLLM: " + string.Join(" ", r);
    }

    private sealed class FakeServer : IAsyncDisposable
    {
        private readonly HttpListener _l = new();
        public readonly Dictionary<string, (string Type, byte[] Body)> Routes = [];
        public string Url { get; }
        public FakeServer()
        {
            var tmp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); tmp.Start();
            int port = ((IPEndPoint)tmp.LocalEndpoint).Port; tmp.Stop();
            Url = $"http://127.0.0.1:{port}";
            _l.Prefixes.Add(Url + "/");
            _l.Start();
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _l.GetContextAsync(); } catch { return; }
                    if (Routes.TryGetValue(c.Request.Url!.AbsolutePath, out var route))
                    {
                        c.Response.ContentType = route.Type;
                        c.Response.ContentLength64 = route.Body.Length;
                        await c.Response.OutputStream.WriteAsync(route.Body);
                    }
                    else c.Response.StatusCode = 404;
                    c.Response.Close();
                }
            });
        }
        public ValueTask DisposeAsync() { _l.Close(); return ValueTask.CompletedTask; }
    }
}
