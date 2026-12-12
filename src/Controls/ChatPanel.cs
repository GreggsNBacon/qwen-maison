using System.Windows;
using System.Windows.Controls;
using Maison.Services.Chat;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Maison.Controls;

/// <summary>A place in the app that shows the chat. The page (WebView2) is created the first time it becomes visible.</summary>
public sealed class ChatPanel : Grid
{
    private ChatViewer? _viewer;
    private bool _starting;

    public ChatPanel()
    {
        IsVisibleChanged += async (_, _) => { if (IsVisible) await ShowChatAsync(focus: false); };
        ChatService.Changed += () => Dispatcher.BeginInvoke(() => { _viewer?.PushTheme(); _viewer?.PushStatus(); });
    }

    public ChatViewer? Viewer => _viewer;

    public async Task ShowChatAsync(bool focus)
    {
        if (_viewer is null)
        {
            if (_starting || ChatService.LinkFactory is not { } make) return;
            _starting = true;
            try
            {
                _viewer = new ChatViewer(make);
                Children.Add(_viewer);
                await _viewer.StartAsync();
            }
            catch (Exception ex)
            {
                _viewer = null;
                Children.Clear();
                Children.Add(new TextBlock { Text = "Chat couldn't open: " + ex.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20) });
                return;
            }
            finally { _starting = false; }
        }
        if (focus) _viewer.FocusChat();
    }
}
