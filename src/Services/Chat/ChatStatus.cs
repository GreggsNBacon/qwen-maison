namespace Maison.Services.Chat;

/// <summary>What the chat page shows about the AI: the pill in the header, the footer line, whether it can answer, and a warning banner.</summary>
public sealed record ChatStatusInfo(string Pill, string Footer, bool Ready, string? Warning);

/// <summary>The privacy and readiness wording. Always computed from live state, never hard-coded in the page.</summary>
public static class ChatStatus
{
    public const string LocalFooter = "Nothing you type leaves this PC";
    public const string PoolFooter = "Nothing you type leaves your home";

    /// <param name="ready">The AI engine is running and can answer.</param>
    /// <param name="pool">The AI pool is on, so the AI runs on other PCs at home.</param>
    /// <param name="poolWhere">Where the pool's AI runs, as the Dashboard names it.</param>
    /// <param name="warning">e.g. another app is using the graphics card; shown as a banner.</param>
    public static ChatStatusInfo Describe(bool ready, bool pool, string poolWhere, string? warning)
    {
        var footer = pool ? PoolFooter : LocalFooter;
        if (!ready) return new ChatStatusInfo("AI isn't running", footer, false, warning);
        var pill = pool ? $"Ready · on {poolWhere}, at home" : "Ready · private · on your PC";
        return new ChatStatusInfo(pill, footer, true, warning);
    }
}
