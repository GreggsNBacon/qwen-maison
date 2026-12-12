using System.IO;
using Maison.Services.AirLlm;

namespace Maison.Services.Chat;

/// <summary>
/// The one <see cref="ChatHub"/> the whole app shares, so every viewer (simple view, Advanced page, phone) sees the same
/// chats and replies. The app supplies the environment (how to find the model) once at start-up.
/// </summary>
public static class ChatService
{
    private static ChatHub? _hub;

    public static ChatHub Hub => _hub ?? throw new InvalidOperationException("ChatService.Start hasn't been called.");

    /// <summary>Creates the hub over the saved chats. Big-model routing is added to <paramref name="env"/> here. Later calls do nothing.</summary>
    public static ChatHub Start(ChatEnvironment env) => _hub ??= new ChatHub(
        new ChatStore(ChatStore.DefaultRoot),
        new WaterMeter(Path.Combine(ChatStore.DefaultRoot, "water.json")),
        new OllamaChatBackend(),
        AirLlmRouting.Wrap(env));

    /// <summary>Stops any reply being written and saves it. Call on app exit.</summary>
    public static void Stop() => _hub?.Dispose();
}
