using System.Text.Json.Nodes;

namespace ResourceDesk.Core;

public sealed record ChatMessage(string Role, string Text);

public sealed class ChatState
{
    static readonly HashSet<string> SummaryFields = ["threadRuntimeStatus", "requests", "title", "updatedAt", "recencyAt", "resumeState"];
    public JsonObject Data { get; private set; } = new();
    public long Revision { get; private set; } = -1;
    public bool FullHistory { get; private set; }
    public bool Fresh { get; private set; }
    public string Owner { get; set; } = "";
    public string Status
    {
        get
        {
            if (!Fresh) return "Unknown";
            if (Data["requests"] is JsonArray { Count: > 0 }) return "Needs attention";
            var runtime = Data["threadRuntimeStatus"];
            string flags = runtime?["activeFlags"]?.ToJsonString().ToLowerInvariant() ?? "";
            if (flags.Contains("approval") || flags.Contains("input")) return "Needs attention";
            return runtime?["type"]?.GetValue<string>() switch { "active" => "Working", "idle" => "Ready", "systemError" => "Error", "notLoaded" => "Not loaded", _ => "Unknown" };
        }
    }
    public void Stale() => Fresh = false;
    public void Trim()
    {
        Data = Project(Data); FullHistory = false;
    }
    static JsonObject Project(JsonObject data)
    {
        var result = new JsonObject();
        foreach (var key in SummaryFields) if (data.TryGetPropertyValue(key, out var value)) result[key] = value?.DeepClone();
        return result;
    }
    public bool Apply(JsonObject change, bool keepHistory)
    {
        try
        {
            string? type = change["type"]?.GetValue<string>();
            long revision = change["revision"]!.GetValue<long>();
            if (type == "snapshot")
            {
                var data = change["conversationState"]!.AsObject();
                Data = keepHistory ? (JsonObject)data.DeepClone() : Project(data);
                FullHistory = keepHistory;
            }
            else if (type == "patches")
            {
                if (!Fresh || change["baseRevision"]?.GetValue<long>() != Revision) { Stale(); return false; }
                // Apply atomically; a gap or unknown operation invalidates the displayed status.
                var next = (JsonObject)Data.DeepClone();
                foreach (var patch in change["patches"]!.AsArray())
                {
                    var path = patch!["path"]!.AsArray().Select(n => n!.ToString()).ToArray();
                    if (path.Length == 0) throw new InvalidOperationException("Root patch requires a new snapshot.");
                    if (!FullHistory && !SummaryFields.Contains(path[0])) continue;
                    ApplyPatch(next, path, patch["op"]!.GetValue<string>(), patch["value"]);
                }
                Data = next;
            }
            else { Stale(); return false; }
            Revision = revision; Fresh = true; return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or NullReferenceException or IndexOutOfRangeException)
        { Stale(); return false; }
    }
    public static void ApplyPatch(JsonObject root, string[] path, string op, JsonNode? value)
    {
        JsonNode parent = root;
        foreach (var key in path[..^1]) parent = parent is JsonArray array ? array[int.Parse(key)]! : parent[key]!;
        string leaf = path[^1];
        if (parent is JsonArray list)
        {
            int index = int.Parse(leaf);
            if (op == "remove") list.RemoveAt(index);
            else if (op == "add") list.Insert(index, value?.DeepClone());
            else if (op == "replace") list[index] = value?.DeepClone();
            else throw new InvalidOperationException("Unsupported patch.");
        }
        else if (parent is JsonObject obj)
        {
            if (op == "remove") obj.Remove(leaf);
            else if (op is "add" or "replace") obj[leaf] = value?.DeepClone();
            else throw new InvalidOperationException("Unsupported patch.");
        }
        else throw new InvalidOperationException("Invalid patch path.");
    }
    public IReadOnlyList<ChatMessage> Messages()
    {
        if (!FullHistory) return [];
        IEnumerable<JsonNode?> turns = Data["turns"]?.AsArray() ?? [];
        var canonical = Data["turnHistory"]?["history"];
        if (canonical?["entitiesByKey"] is JsonObject entities && canonical["islands"] is JsonArray islands)
        {
            turns = islands.SelectMany(i => i?["entries"]?.AsArray() ?? []).Select(e => e?["value"]?.GetValue<string>()).Where(k => k != null).Distinct().Select(k => entities[k!]);
        }
        var messages = new List<ChatMessage>();
        foreach (var turn in turns.TakeLast(30))
        {
            var items = turn?["items"]?.AsArray() ?? [];
            if (!items.Any(i => i?["type"]?.ToString() == "userMessage")) Add("You", Input(turn?["params"]?["input"]));
            foreach (var item in items)
                switch (item?["type"]?.ToString())
                {
                    case "userMessage": Add("You", Input(item["content"])); break;
                    case "steeringUserMessage": Add("You", Input(item["input"])); break;
                    case "agentMessage": Add(item["phase"]?.ToString() == "commentary" ? "Codex · update" : "Codex", item["text"]?.ToString() ?? ""); break;
                }
        }
        return messages.TakeLast(100).ToArray();
        void Add(string role, string text) { if (!string.IsNullOrWhiteSpace(text)) messages.Add(new(role, text.Length > 16000 ? text[..16000] + "\n[Open Codex for the full message]" : text)); }
    }
    static string Input(JsonNode? content) => content is JsonArray array ? string.Join("\n", array.Where(n => n?["type"]?.ToString() is "text" or "inputText").Select(n => n?["text"]?.ToString())) : "";
}
