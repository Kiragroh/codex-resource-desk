using System.Text.Json.Nodes;
using ResourceDesk.Core;

namespace ResourceDesk.Tests;

public static class ChatTests
{
    static JsonObject Json(string value) => JsonNode.Parse(value)!.AsObject();
    static void Check(bool value) { if (!value) throw new Exception("Chat fixture failed"); }
    public static int Run()
    {
        var state = new ChatState();
        const string snapshot = """{"type":"snapshot","revision":1,"conversationState":{"threadRuntimeStatus":{"type":"idle"},"requests":[],"turnHistory":{"history":{"islands":[{"entries":[{"value":"a"}]}],"entitiesByKey":{"a":{"items":[{"type":"userMessage","content":[{"type":"text","text":"Hello"}]},{"type":"agentMessage","text":"Hi"},{"type":"reasoning","summary":["not shown"]}]}}}}}}""";
        Check(state.Apply(Json(snapshot), true) && state.Status == "Ready" && state.Messages().Count == 2);
        Check(state.Apply(Json("""{"type":"patches","baseRevision":1,"revision":2,"patches":[{"op":"replace","path":["threadRuntimeStatus","type"],"value":"active"}]}"""), true) && state.Status == "Working");
        Check(state.Apply(Json("""{"type":"patches","baseRevision":2,"revision":3,"patches":[{"op":"add","path":["requests",0],"value":{"id":"approval"}}]}"""), true) && state.Status == "Needs attention");
        Check(!state.Apply(Json("""{"type":"patches","baseRevision":2,"revision":4,"patches":[]}"""), true) && state.Status == "Unknown");
        Check(state.Apply(Json(snapshot), false) && !state.FullHistory && state.Messages().Count == 0 && state.Data["turnHistory"] == null);
        Check(state.Apply(Json("""{"type":"patches","baseRevision":1,"revision":2,"patches":[{"op":"replace","path":["turnHistory","huge tool output"],"value":"ignored"}]}"""), false));
        Check(!state.Apply(Json("""{"type":"patches","baseRevision":2,"revision":3,"patches":[{"op":"copy","path":["requests"]}]}"""), false) && state.Status == "Unknown");
        Check(DesktopChatConnection.ThreadUri("11111111-1111-1111-1111-111111111111").Scheme == "codex");
        try { DesktopChatConnection.ThreadUri("../other?prompt=bad"); throw new Exception("URI validation missing"); } catch (ArgumentException) { }
        var rows = new[] { new ChatEntry("a", "A", "No project", "", 2, ""), new ChatEntry("b", "B", "New project", "", 1, ""), new ChatEntry("c", "C", "No project", "", 0, "") };
        var mapped = ChatCatalog.ApplyLegacyProjects(rows, """{"local-projects":{"p":{"name":"Legacy project"}},"thread-project-assignments":{"a":{"projectKind":"local","projectId":"p"},"b":{"projectKind":"local","projectId":"p"},"c":{"projectKind":"local","projectId":"p"}},"projectless-thread-ids":["c"]}""");
        Check(mapped[0].Project == "Legacy project" && mapped[1].Project == "New project" && mapped[2].Project == "No project");
        var activity = new ChatActivityTracker();
        activity.Observe("a", "Ready"); Check(activity.TotalFinished == 0);
        activity.Observe("a", "Working"); activity.Observe("a", "Ready"); activity.Observe("a", "Ready");
        Check(activity.TotalFinished == 1 && activity.Unseen.Count == 1);
        activity.Seen("a"); Check(activity.Unseen.Count == 0 && activity.TotalFinished == 1);
        activity.Observe("a", "Working"); activity.Observe("a", "Offline"); activity.Observe("a", "Ready"); Check(activity.TotalFinished == 1);
        activity.Observe("a", "Working"); activity.Observe("a", "Ready"); activity.Retain(new HashSet<string>());
        Check(activity.Unseen.Count == 0 && activity.TotalFinished == 2);
        return 12 + DetailsTests() + OutboxTests();
    }
    static int OutboxTests()
    {
        const string id = "11111111-1111-1111-1111-111111111111";
        var box = new ChatOutbox(); box.Add(id, "owner", "User explicitly queued this");
        Check(!box.Reserve(id));
        try { box.Add(id, "owner", "Do not overwrite"); throw new Exception("Duplicate queue allowed"); } catch (InvalidOperationException) { }
        Check(box.Get(id)!.Text == "User explicitly queued this");
        box.Observe(id, "Working", "owner"); Check(!box.Reserve(id));
        box.Observe(id, "Needs attention", "owner"); Check(!box.Reserve(id));
        box.Observe(id, "Ready", "owner"); Check(box.Reserve(id) && !box.Reserve(id) && !box.Remove(id));
        box.Hold(id, "Delivery unconfirmed"); box.Observe(id, "Ready", "owner"); Check(!box.Reserve(id));
        Check(box.Remove(id)); box.Add(id, "owner", "New queued message");
        box.Observe(id, "Offline", "owner"); box.Observe(id, "Ready", "owner"); Check(!box.Reserve(id) && box.Get(id)!.Held);
        box.Remove(id); box.Add(id, "owner", "Another queued message");
        box.Observe(id, "Ready", "new-owner"); Check(!box.Reserve(id));
        box.Remove(id); box.Add(id, "owner", "Final queued message"); box.Observe(id, "Ready", "owner");
        Check(box.Reserve(id)); box.Accepted(id); Check(box.Messages.Count == 0);
        return 8;
    }
    static int DetailsTests()
    {
        var data = Json("""{"threadRuntimeStatus":{"type":"active"},"latestModel":"fallback-model","latestReasoningEffort":"low","latestThreadSettings":{"model":"chat-model","effort":"medium","serviceTier":"default"},"turns":[{"status":"completed","params":{"model":"old-model","serviceTier":"priority"}},{"status":"inProgress","turnStartedAtMs":1000,"params":{"model":"turn-model","effort":"high","serviceTier":"default","serviceTierForTurn":"fast"},"items":[{"type":"reasoning","summary":["A published summary",{"text":"Another summary"}],"content":["PRIVATE RAW REASONING"]}]}]}""");
        var state = new ChatState();
        void Apply() => Check(state.Apply(new JsonObject { ["type"] = "snapshot", ["revision"] = 1L, ["conversationState"] = data.DeepClone() }, true));
        Apply(); var d = state.Details();
        Check(d.Model == "turn-model" && d.Effort == "high" && d.Speed == "Turbo · on (Fast)" && d.StartedAtMs == 1000);
        Check(d.Summary == "A published summary\nAnother summary" && d.Activity == "Thinking" && !d.ToString().Contains("PRIVATE"));
        var turn = data["turns"]![1]!; var p = turn["params"]!.AsObject();
        p["collaborationMode"] = Json("""{"settings":{"model":"collaboration-model","reasoning_effort":"xhigh"}}"""); turn["requestedReasoningEffort"] = "max";
        Apply(); Check(state.Details().Model == "collaboration-model" && state.Details().Effort == "max");
        p.Clear(); turn.AsObject().Remove("requestedReasoningEffort"); Apply();
        Check(state.Details().Model == "chat-model" && state.Details().Speed == "Turbo · off" && state.Details().SettingsSource.StartsWith("Chat settings"));
        data["latestThreadSettings"]!.AsObject().Clear(); Apply();
        Check(state.Details().Model == "fallback-model" && state.Details().Speed == "Turbo · unknown");
        turn["items"]!.AsArray().Add(Json("""{"type":"commandExecution","status":"inProgress","command":"PRIVATE COMMAND","aggregatedOutput":"PRIVATE OUTPUT"}"""));
        Apply(); Check(state.Details().Activity == "Running a command" && !state.Details().ToString().Contains("PRIVATE"));
        data["threadRuntimeStatus"]!["type"] = "idle"; Apply();
        Check(state.Details().StartedAtMs == null && state.Details().Summary == "" && state.Details().Model == "fallback-model");
        state.Stale(); Check(state.Details().Model == "Not reported" && state.Details().Speed == "Turbo · unknown");
        Apply(); state.Trim(); Check(state.Details().Model == "Not reported" && state.Data["latestThreadSettings"] == null);
        return 9;
    }
    public static async Task Probe()
    {
        var catalog = ChatCatalog.Read();
        Check(catalog.Count > 0 && catalog.Zip(catalog.Skip(1)).All(p => p.First.UpdatedAt >= p.Second.UpdatedAt));
        using var connection = new DesktopChatConnection();
        var snapshot = new TaskCompletionSource<ChatState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new ChatState(); int patches = 0, gaps = 0;
        string id = catalog[0].Id;
        connection.Broadcast += message =>
        {
            if (message["method"]?.ToString() != "thread-stream-state-changed" || message["params"]?["conversationId"]?.ToString() != id) return;
            if (message["params"]?["change"] is JsonObject change)
            {
                bool applied = observed.Apply(change, true);
                if (change["type"]?.ToString() == "snapshot" && applied) snapshot.TrySetResult(observed);
                else if (applied) Interlocked.Increment(ref patches); else Interlocked.Increment(ref gaps);
            }
        };
        await connection.ConnectAsync();
        var owner = await connection.FindOwnerAsync(id); await connection.FollowAsync(id, owner, true);
        var received = await snapshot.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await Task.Delay(4000);
        await connection.FollowAsync(id, owner, false);
        Check(gaps == 0);
        Console.WriteLine($"PASS: read-only desktop probe: {catalog.Count} local chats, project labels {catalog.Count(c => c.Project != "No project")}, sorted recency, existing owner, status {received.Status}, {received.Messages().Count} visible messages, {patches} streamed patches, {gaps} gaps. No prompts sent.");
    }
}
