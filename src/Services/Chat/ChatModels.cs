namespace Maison.Services.Chat;

/// <summary>A file or link attached to a chat message. <see cref="File"/> is the stored filename under the conversation's folder.</summary>
public sealed class ChatAttachment
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"image", "document" or "link".</summary>
    public string Kind { get; set; } = "document";
    public string? File { get; set; }
    public string? Text { get; set; }
    public int Pages { get; set; }
    public int Tokens { get; set; }
    public string? Note { get; set; }
    public string? Url { get; set; }
}

/// <summary>One message in a conversation.</summary>
public sealed class ChatMessage
{
    public string Id { get; set; } = "";
    /// <summary>"user", "assistant" or "note".</summary>
    public string Role { get; set; } = "user";
    public string Text { get; set; } = "";
    public string? Thinking { get; set; }
    public List<ChatAttachment> Attachments { get; set; } = new();
    public int Tokens { get; set; }
    public DateTime Created { get; set; }
    public bool Stopped { get; set; }
    public string? Error { get; set; }
}

/// <summary>A saved chat.</summary>
public sealed class Conversation
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "New chat";
    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }
    public List<ChatMessage> Messages { get; set; } = new();
    public bool TrimNoted { get; set; }
}

/// <summary>Light-weight row for the conversation list.</summary>
public sealed record ConversationSummary(string Id, string Title, DateTime Updated);
