using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ResourceDesk.Core;

public sealed record ChatModel(string Id, string Name, string DefaultEffort, IReadOnlyList<string> Efforts)
{
    public override string ToString() => Name;
}
public sealed record ChatModelSettings(string Model, string? Effort, string? Provider);

/// <summary>Local Codex model metadata only. No prompts, credentials, global settings or model requests.</summary>
public static class ChatModels
{
    static readonly HashSet<string> Efforts = ["none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra"];
    public static bool ValidModel(string id) => Regex.IsMatch(id, @"\A[a-zA-Z0-9][a-zA-Z0-9._:/-]{0,159}\z");
    public static void Validate(string model, string effort)
    {
        if (!ValidModel(model) || !Efforts.Contains(effort)) throw new ArgumentException("Invalid model or thinking level.");
    }
    public static IReadOnlyList<ChatModel> Read(string? path = null)
    {
        path ??= Path.Combine(ChatCatalog.CodexHome, "models_cache.json");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 4 * 1024 * 1024) throw new IOException("Model catalog exceeds the size limit.");
        return Parse(JsonNode.Parse(stream)!.AsObject(), DateTimeOffset.UtcNow);
    }
    public static IReadOnlyList<ChatModel> Parse(JsonObject root, DateTimeOffset now)
    {
        if (!DateTimeOffset.TryParse(root["fetched_at"]?.ToString(), out var fetched) || now - fetched > TimeSpan.FromDays(1) || fetched - now > TimeSpan.FromMinutes(5))
            throw new IOException("Model catalog is stale. Refresh models in Codex, then reload here.");
        if (root["models"] is not JsonArray models) throw new IOException("Model catalog is unavailable.");
        var result = new List<ChatModel>();
        foreach (var model in models.Take(256).OfType<JsonObject>())
        {
            string id = model["slug"]?.ToString() ?? "";
            if (model["visibility"]?.ToString() != "list" || !ValidModel(id) || result.Any(m => m.Id == id)) continue;
            var efforts = (model["supported_reasoning_levels"] as JsonArray)?.Select(e => e?["effort"]?.ToString() ?? "").Where(Efforts.Contains).Distinct().ToArray() ?? [];
            string defaultEffort = model["default_reasoning_level"]?.ToString() ?? "";
            if (efforts.Length == 0 || !efforts.Contains(defaultEffort)) continue;
            string name = model["display_name"]?.ToString() ?? id;
            result.Add(new(id, name.Length is > 0 and <= 100 ? name : id, defaultEffort, efforts));
        }
        return result;
    }
}
