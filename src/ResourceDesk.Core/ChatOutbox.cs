namespace ResourceDesk.Core;

public sealed class QueuedChatMessage(string threadId, string owner, string text)
{
    public string ThreadId { get; } = threadId;
    public string Owner { get; } = owner;
    public string Text { get; } = text;
    public string MessageId { get; } = Guid.NewGuid().ToString();
    public string State { get; internal set; } = "Waiting for the current work to finish";
    public bool Held { get; internal set; }
    public bool Dispatching { get; internal set; }
    public bool Ready { get; internal set; }
}

/// <summary>Session-only outbox. An explicit Queue click authorizes one send; uncertain sends never retry.</summary>
public sealed class ChatOutbox
{
    readonly Dictionary<string, QueuedChatMessage> _messages = [];
    public IReadOnlyCollection<QueuedChatMessage> Messages => _messages.Values;
    public QueuedChatMessage? Get(string id) => _messages.GetValueOrDefault(id);
    public void Add(string id, string owner, string text)
    {
        if (!Guid.TryParseExact(id, "D", out _) || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(text) || text.Length > 32000) throw new ArgumentException("Invalid queued message.");
        if (!_messages.TryAdd(id, new(id, owner, text))) throw new InvalidOperationException("This chat already has a queued message.");
    }
    public void Observe(string id, string status, string? owner)
    {
        if (Get(id) is not { Held: false, Dispatching: false } message) return;
        if (owner != message.Owner || status is not ("Working" or "Needs attention" or "Ready"))
        { Hold(id, "Paused: chat state or connection changed. Remove and queue again when ready."); return; }
        message.Ready = status == "Ready";
        message.State = status == "Needs attention" ? "Waiting: answer the request in Codex first" : message.Ready ? "Ready to send" : "Waiting for the current work to finish";
    }
    public bool Reserve(string id)
    {
        if (Get(id) is not { Held: false, Dispatching: false, Ready: true } message) return false;
        message.Dispatching = true; message.Ready = false; message.State = "Sending once…"; return true;
    }
    public void Hold(string id, string reason)
    {
        if (Get(id) is not { } message) return;
        message.Held = true; message.Dispatching = false; message.Ready = false; message.State = reason;
    }
    public bool Remove(string id) => Get(id)?.Dispatching != true && _messages.Remove(id);
    public void Accepted(string id) => _messages.Remove(id);
}
