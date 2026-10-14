namespace ResourceDesk.Core;

/// <summary>Counts observed endings, not successful model results. No inference across lost connections.</summary>
public sealed class ChatActivityTracker
{
    readonly Dictionary<string, string> _status = [];
    readonly HashSet<string> _unseen = [];
    public int TotalFinished { get; private set; }
    public IReadOnlyCollection<string> Unseen => _unseen;
    public void Observe(string id, string status)
    {
        if (_status.GetValueOrDefault(id) is "Working" or "Needs attention" && status == "Ready")
        { TotalFinished++; _unseen.Add(id); }
        _status[id] = status;
    }
    public void Seen(string id) => _unseen.Remove(id);
    public void Retain(ISet<string> ids)
    {
        _unseen.RemoveWhere(id => !ids.Contains(id));
        foreach (var id in _status.Keys.Where(id => !ids.Contains(id)).ToArray()) _status.Remove(id);
    }
}
