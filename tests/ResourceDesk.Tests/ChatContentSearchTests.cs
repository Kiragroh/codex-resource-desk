using System.Text.Json;
using ResourceDesk.Core;

namespace ResourceDesk.Tests;

public static class ChatContentSearchTests
{
    public static int Run()
    {
        int count = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception("Message search: " + name); count++; }
        string file = Path.Combine(Path.GetTempPath(), "ResourceDesk.Messages." + Guid.NewGuid().ToString("N") + ".jsonl");
        string Event(string type, string message) => JsonSerializer.Serialize(new { type = "event_msg", payload = new { type, message } });
        string Message(string role, string channel, string text) => JsonSerializer.Serialize(new { type = "response_item", payload = new { type = "message", role, channel, content = new[] { new { type = "output_text", text } } } });
        var entry = new ChatEntry("fixture", "Surface work", "Physics", @"C:\Projects\Alpha", 1, "", false, file);
        ChatContentResult Search(string q, bool archive = false) => ChatContentSearch.Search([entry], q, archive);
        try
        {
            File.WriteAllLines(file, [Event("user_message", "Where are the VisionRT SQL surfaces?"), Message("assistant", "final", "The Oberflächen decoder needs vendor DLLs."),
                Message("assistant", "analysis", "private_reasoning_needle"), Message("developer", "", "developer_needle"),
                Event("agent_reasoning", "reasoning_event_needle"),
                JsonSerializer.Serialize(new { type = "response_item", payload = new { type = "function_call_output", output = "tool_output_needle" } })]);
            Check(Search("visionrt sql").Hits.Single().Excerpt.StartsWith("You ·"), "visible user messages");
            var delivered = new List<ChatContentHit>();
            ChatContentSearch.Search([entry], "visionrt", false, matched: delivered.Add);
            Check(delivered.Count == 1 && delivered[0].Id == entry.Id, "incremental hit delivery");
            Check(Search("oberflächen dlls").Hits.Single().Excerpt.StartsWith("Codex ·"), "escaped Unicode and assistant messages");
            Check(Search("physics decoder").Hits.Count == 1, "metadata and same-message terms combine");
            Check(Search("sql dlls").Hits.Count == 0, "terms in separate messages are not combined");
            Check(Search("private_reasoning_needle").Hits.Count == 0 && Search("developer_needle").Hits.Count == 0 && Search("reasoning_event_needle").Hits.Count == 0 && Search("tool_output_needle").Hits.Count == 0, "exclude reasoning, instructions and tools");
            Check(Search("  ").Progress.Total == 0, "empty queries do not scan");
            entry = entry with { Archived = true };
            Check(Search("visionrt").Progress.Total == 0 && Search("visionrt", true).Hits.Count == 1, "archive scope");
            entry = entry with { Archived = false };
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            bool cancelled = false;
            try { ChatContentSearch.Search([entry], "visionrt", false, cancellation.Token); } catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "cancellation before opening history");
            using var midway = new CancellationTokenSource(); bool stopped = false;
            try { ChatContentSearch.Search([entry, entry with { Id = "later" }], "visionrt", false, midway.Token, matched: _ => midway.Cancel()); }
            catch (OperationCanceledException) { stopped = true; }
            Check(stopped, "cancellation between files after a delivered hit");
            File.WriteAllText(file, new string('x', ChatContentSearch.MaxRecordCharacters + 1) + "\n{broken\n" + Event("agent_message", "recovery needle"));
            var partial = Search("recovery");
            Check(partial.Hits.Count == 1 && partial.Progress.Incomplete == 1, "bounded oversized line and malformed recovery");
            File.WriteAllText(file, Event("user_message", new string('x', 500) + " targetneedle " + new string('y', 500)));
            var excerpt = Search("targetneedle").Hits.Single().Excerpt;
            Check(excerpt.Length < 290 && excerpt.Contains("targetneedle"), "bounded excerpt near match");
            File.WriteAllText(file, "{\"type\":\"event_msg\",\"payload\":[]}");
            Check(Search("needle").Hits.Count == 0, "unexpected shapes ignored");
            File.Delete(file);
            Check(Search("needle").Progress.Unavailable == 1, "missing history reported");
            Check(Search("physics").Progress.Unavailable == 0, "metadata matches do not open history");
            var progress = new List<ChatContentProgress>();
            ChatContentSearch.Search([entry, entry with { Id = "second" }], "needle", false, progress: progress.Add);
            Check(progress.Count == 2 && progress.Last().Checked == 2 && progress.Last().Unavailable == 2, "progress counts");
        }
        finally { if (File.Exists(file)) File.Delete(file); }
        return count;
    }
}
