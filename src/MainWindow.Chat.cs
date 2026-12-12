using System.Collections.Concurrent;
using Maison.Services;
using Maison.Services.AirLlm;
using Maison.Services.Chat;

namespace Maison;

/// <summary>What Chat needs from the app: which model to use, where to send it, the status wording and the voice engine.</summary>
public partial class MainWindow
{
    private bool _aiUp;
    private string _chatStatusKey = "";
    private readonly ConcurrentDictionary<string, string> _chatRoutes = new();
    private readonly SemaphoreSlim _speechLock = new(1, 1);

    private void StartChat()
    {
        ChatService.Start(new ChatEnvironment(
            Model: () => Dispatcher.InvokeAsync(ChatPlanAsync).Task.Unwrap(),
            HasVision: OllamaClient.HasVisionAsync,
            ReadLinks: () => _config.ChatReadLinks,
            PoolUrlFor: conv => OllamaClient.IsRemote
                // one relay address per chat, so its requests stay on the same AI PC
                ? _chatRoutes.GetOrAdd(conv, _ => Services.Pool.PoolRelay.SessionUrl(Services.Pool.PoolRelay.Register("chat", "Chat")))
                : OllamaClient.BaseUrl));

        ChatService.LinkFactory = send => new ChatLink(ChatService.Hub, send,
            () => Dispatcher.Invoke(ChatStatusNow),
            TranscribeAsync,
            () => _config.ChatSidebarOpen,
            open => { _config.ChatSidebarOpen = open; _config.Save(); },
            () => ChatLink.DefaultTheme() with { TextSize = _config.ChatTextSize });
    }

    /// <summary>The model Chat talks to right now, or null when the AI engine isn't ready. UI thread.</summary>
    private async Task<(string BaseUrl, string Model, int Ctx)?> ChatPlanAsync()
    {
        if (BaseMain.Length == 0) return null;
        if (await OllamaClient.GetVersionAsync(3) is null && (OllamaClient.IsRemote || !await SystemProbe.StartOllamaAsync())) return null;
        var p = await PlanAsync();
        MarkUsed(BaseMain);
        return (p.Url, p.Main, p.Ctx);
    }

    private ChatStatusInfo ChatStatusNow()
    {
        bool big = AirLlm.ChatActive;   // the big-model engine runs on this PC and starts when asked
        bool pool = OllamaClient.IsRemote && !big;
        var warning = big || _stats is not { } s ? null : HealthAdvice.VramWarning(s);
        return ChatStatus.Describe(big || (_aiUp && BaseMain.Length > 0), pool, pool ? PoolWhere() : "", warning);
    }

    /// <summary>Tells every chat viewer when the wording it shows would be different.</summary>
    private void ChatStatusMayHaveChanged()
    {
        var s = ChatStatusNow();
        var key = $"{s.Pill}|{s.Ready}|{s.Warning is null}";
        if (key == _chatStatusKey) return;
        _chatStatusKey = key;
        SimplePage.ShowChatStatus(s);
        ChatService.RaiseChanged();
    }

    private async Task<string> TranscribeAsync(byte[] wav, IProgress<double> progress)
    {
        await _speechLock.WaitAsync();
        try
        {
            if (!Speech.ModelReady) await Speech.EnsureModelAsync(progress, CancellationToken.None);
            return await Task.Run(() => Speech.TranscribeAsync(wav, CancellationToken.None));
        }
        finally { _speechLock.Release(); }
    }
}
