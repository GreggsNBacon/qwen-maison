using System.IO;
using Maison.Services.AirLlm;

namespace Maison.Services.Chat;

/// <summary>
/// The one <see cref="ChatHub"/> the whole app shares, so every viewer (simple view, Advanced page, phone) sees the same
/// chats and replies. The app supplies the environment (how to find the model) and how to make a viewer's link once at start-up.
/// </summary>
public static class ChatService
{
    private static ChatHub? _hub;

    public static ChatHub Hub => _hub ?? throw new InvalidOperationException("ChatService.Start hasn't been called.");

    /// <summary>A link for one viewer, given how to send a message to it. Null until the app has started the chat.</summary>
    public static Func<Action<string>, ChatLink>? LinkFactory { get; set; }

    /// <summary>The look or the AI's state changed: viewers push theme and status to their page again.</summary>
    public static event Action? Changed;

    public static void RaiseChanged() => Changed?.Invoke();

    /// <summary>Creates the hub over the saved chats. Big-model routing is added to <paramref name="env"/> here. Later calls do nothing.</summary>
    public static ChatHub Start(ChatEnvironment env) => _hub ??= new ChatHub(
        new ChatStore(ChatStore.DefaultRoot),
        new WaterMeter(Path.Combine(ChatStore.DefaultRoot, "water.json")),
        new OllamaChatBackend(),
        AirLlmRouting.Wrap(env));

    /// <summary>Stops any reply being written and saves it. Call on app exit.</summary>
    public static void Stop() => _hub?.Dispose();
}
