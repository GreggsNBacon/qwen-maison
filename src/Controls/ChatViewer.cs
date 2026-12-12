using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Maison.Services.Chat;

namespace Maison.Controls;

/// <summary>
/// The chat page in WebView2. Each viewer has its own <see cref="ChatLink"/> onto the shared <see cref="ChatHub"/>, so the
/// chat can be shown in several places (simple view, Advanced page) and keeps going when one of them goes away.
/// </summary>
public sealed class ChatViewer : Grid, IDisposable
{
    private static Task<CoreWebView2Environment>? _env;

    private readonly WebView2 _web;
    private Func<ChatLink> _makeLink;
    private ChatLink? _link;
    private bool _disposed;

    /// <param name="makeLink">Creates the link when the page starts. Its <c>send</c> argument should call <see cref="Post"/> on this viewer.</param>
    public ChatViewer(Func<ChatLink> makeLink)
    {
        _makeLink = makeLink;
        _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x1f, 0x1f, 0x1f) };
        Children.Add(_web);
    }

    /// <summary>Same, for callers that don't have the viewer yet: <paramref name="makeLink"/> is given the page's send function.</summary>
    public ChatViewer(Func<Action<string>, ChatLink> makeLink) : this((Func<ChatLink>)null!)
    {
        _makeLink = () => makeLink(Post);
    }

    /// <summary>Sends one JSON message to the page. Safe to call from any thread.</summary>
    public void Post(string json) =>
        Dispatcher.BeginInvoke(() => { if (!_disposed && _web.CoreWebView2 is not null) _web.CoreWebView2.PostWebMessageAsJson(json); });

    public ChatLink? Link => _link;

    public async Task StartAsync()
    {
        _env ??= CoreWebView2Environment.CreateAsync(null,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Maison", "WebView2"));
        await _web.EnsureCoreWebView2Async(await _env);
        var s = _web.CoreWebView2.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;

        // The page never navigates away; links in replies open in the user's own browser.
        _web.CoreWebView2.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenInBrowser(e.Uri);
        };
        _web.CoreWebView2.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            if (e.IsUserInitiated) OpenInBrowser(e.Uri);
        };

        _link = _makeLink();
        _web.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try { _link?.Receive(e.WebMessageAsJson); } catch { /* malformed message */ }
        };
        // Served from a made-up https host rather than NavigateToString: the microphone needs a secure origin.
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Maison", "chatpage");
        Directory.CreateDirectory(folder);
        WritePage(Path.Combine(folder, "chat.html"), ChatPage.Build("webview"));
        _web.CoreWebView2.SetVirtualHostNameToFolderMapping(Host, folder, CoreWebView2HostResourceAccessKind.DenyCors);
        _web.CoreWebView2.PermissionRequested += (_, e) =>
        {
            e.State = e.PermissionKind == CoreWebView2PermissionKind.Microphone && e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        _web.CoreWebView2.Navigate(Origin + "chat.html");
    }

    private const string Host = "chat.maison.internal";
    private const string Origin = "https://" + Host + "/";

    /// <summary>Another viewer may be reading the same file, so only rewrite it when it would differ.</summary>
    private static void WritePage(string file, string html)
    {
        try
        {
            if (File.Exists(file) && File.ReadAllText(file) == html) return;
            File.WriteAllText(file, html);
        }
        catch (IOException) { /* in use by another viewer with the same content */ }
    }

    private static void OpenInBrowser(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return;
        try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { /* no browser */ }
    }

    public void PushTheme() => _link?.PushTheme();
    public void PushStatus() => _link?.PushStatus();

    /// <summary>Moves the keyboard focus into the page.</summary>
    public void FocusChat()
    {
        _web.Focus();
        _ = EvalAsync("document.getElementById('input') && document.getElementById('input').focus()");
    }

    /// <summary>Runs script in the page and returns its JSON result (self-test).</summary>
    public async Task<string> EvalAsync(string js) => await _web.CoreWebView2.ExecuteScriptAsync(js);

    /// <summary>PNG snapshot of the page (WebView2 content isn't captured by RenderTargetBitmap).</summary>
    public async Task CaptureAsync(string file)
    {
        await Task.Delay(400);
        await using var f = File.Create(file);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _link?.Dispose();
        _web.Dispose();
    }
}
