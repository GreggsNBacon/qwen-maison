using System.Configuration;
using System.Data;
using System.Windows;

namespace Maison;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// --pool-host: run only the AI pool service, with no window (for testing several AI PCs on one machine; use
    /// MAISON_CONFIG_DIR and MAISON_POOL_PORT per instance). Stops when the process is ended.
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        Services.AirLlm.AirLlmSidecar.Stop();
        // An update staged earlier takes over as maison exits.
        if (Services.SelfUpdater.Pending is not null) Services.SelfUpdater.LaunchHelper();
        base.OnExit(e);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 4 && e.Args[0] == Services.SelfUpdater.ApplyArg)
        {
            // The updater: swaps maison's exe once the old process has ended. No window. (Optional 5th+ args are for tests.)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            int.TryParse(e.Args[3], out var oldPid);
            Environment.Exit(Services.SelfUpdater.RunHelper(e.Args[1], e.Args[2], oldPid, e.Args.Skip(4).ToArray()));
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == Services.SelfUpdater.ProbeExitArg)
            Environment.Exit(int.TryParse(e.Args[1], out var probe) ? probe : 0);   // test stand-in for "the new exe started"
        if (e.Args.Contains(Services.ReaderMcp.Arg))
        {
            // Qwen Code starts this as its web-page reader (an MCP server on stdin/stdout); no window.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            try { await Services.ReaderMcp.RunAsync(); } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            Shutdown(0);
            return;
        }
        if (e.Args.Contains("--pool-host"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Services.StatsService.Start();   // GPU figures for the Pool page on other PCs
            try { await Services.Pool.PoolHost.StartAsync(); }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); Shutdown(1); }
            return;
        }
        base.OnStartup(e);
        var main = new MainWindow();
        main.Show();
        if (e.Args.Contains(Services.AutoStart.MinimizedArg)) main.WindowState = WindowState.Minimized;   // started with Windows
    }
}

