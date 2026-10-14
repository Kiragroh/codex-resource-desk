using System.Text.Json.Nodes;

namespace ResourceDesk.Core;

public sealed record ChatMessage(string Role, string Text);
public sealed record ChatDetails(string Model, string Effort, string Speed, string SettingsSource,
    string Activity, string Summary, long? StartedAtMs);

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
    IEnumerable<JsonNode?> Turns()
    {
        IEnumerable<JsonNode?> turns = Data["turns"]?.AsArray() ?? [];
        var canonical = Data["turnHistory"]?["history"];
        if (canonical?["entitiesByKey"] is JsonObject entities && canonical["islands"] is JsonArray islands)
        {
            turns = islands.SelectMany(i => i?["entries"]?.AsArray() ?? []).Select(e => e?["value"]?.GetValue<string>()).Where(k => k != null).Distinct().Select(k => entities[k!]);
        }
        return turns;
    }
    public ChatDetails Details()
    {
        if (!Fresh || !FullHistory) return new("Not reported", "Not reported", "Turbo · unknown", "Waiting for a fresh chat snapshot", "Waiting for Codex", "", null);
        var running = Status is "Working" or "Needs attention";
        var turn = running ? Turns().LastOrDefault(t => t?["status"]?.ToString() == "inProgress") : null;
        var p = turn?["params"];
        var settings = Data["latestThreadSettings"];
        string? Value(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
        var model = Value(p?["collaborationMode"]?["settings"]?["model"]) ?? Value(p?["model"]);
        var effort = Value(turn?["requestedReasoningEffort"]) ?? Value(p?["collaborationMode"]?["settings"]?["reasoning_effort"]) ?? Value(p?["effort"]);
        var tier = Value(p?["serviceTierForTurn"]) ?? Value(p?["serviceTier"]);
        string source = running && (model != null || effort != null || tier != null) ? "Current turn; missing values use chat settings" : "Chat settings · execution speed is not measured";
        model ??= Value(settings?["model"]) ?? Value(Data["latestModel"]);
        effort ??= Value(settings?["effort"]) ?? Value(Data["latestReasoningEffort"]);
        tier ??= Value(settings?["serviceTier"]);
        string speed = tier?.ToLowerInvariant() switch
        {
            "priority" or "fast" => "Turbo · on (Fast)", "ultrafast" => "Turbo · on (Ultrafast)",
            "default" => "Turbo · off", "flex" => "Speed · Flex", _ => "Turbo · unknown"
        };
        source += ". Reported/requested mode, not guaranteed throughput.";
        string activity = Status == "Needs attention" ? "Your input is needed in Codex" : running ? "Working in Codex" : "Ready for your next message";
        string summary = "";
        if (turn?["items"] is JsonArray items)
        {
            // Only the published summary and commentary fields; never raw reasoning content or tool output.
            foreach (var item in items.Reverse())
            {
                if (item?["type"]?.ToString() == "reasoning" && item["summary"] is JsonArray parts)
                {
                    summary = string.Join("\n", parts.Select(n => Value(n) ?? (n is JsonObject ? Value(n["text"]) : null)).Where(s => s != null));
                    if (summary.Length > 0) break;
                }
                if (item?["type"]?.ToString() == "agentMessage" && item["phase"]?.ToString() == "commentary")
                { summary = Value(item["text"]) ?? ""; if (summary.Length > 0) break; }
            }
            var last = items.LastOrDefault(i => i?["type"]?.ToString() is not ("userMessage" or "steeringUserMessage"));
            if (Status == "Working") activity = last?["type"]?.ToString() switch
            {
                "reasoning" => "Thinking", "agentMessage" => "Writing a response",
                "commandExecution" when last["status"]?.ToString() == "inProgress" => "Running a command",
                "mcpToolCall" or "dynamicToolCall" when last["status"]?.ToString() == "inProgress" => "Using a tool",
                "webSearch" => "Researching", "fileChange" => "Updating files", _ => "Working in Codex"
            };
        }
        long? started = turn?["turnStartedAtMs"] is JsonValue time && time.TryGetValue<long>(out var ms) ? ms : null;
        return new(model ?? "Not reported", effort ?? "Not reported", speed, source, activity,
            summary.Length > 1600 ? summary[..1600] + "…" : summary, started);
    }
    public IReadOnlyList<ChatMessage> Messages()
    {
        if (!FullHistory) return [];
        var messages = new List<ChatMessage>();
        foreach (var turn in Turns().TakeLast(30))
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
