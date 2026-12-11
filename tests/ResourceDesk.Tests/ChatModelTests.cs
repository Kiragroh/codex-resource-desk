using System.Text.Json.Nodes;
using ResourceDesk.Core;

namespace ResourceDesk.Tests;

public static class ChatModelTests
{
    public static int Run()
    {
        var now = DateTimeOffset.UtcNow;
        var root = JsonNode.Parse("""{"models":[{"slug":"fixture-a","display_name":"A","visibility":"list","default_reasoning_level":"low","supported_reasoning_levels":[{"effort":"low"},{"effort":"high"},{"effort":"invented"}]},{"slug":"hidden","visibility":"hide","default_reasoning_level":"low","supported_reasoning_levels":[{"effort":"low"}]}]}""")!.AsObject();
        root["fetched_at"] = now.ToString("O");
        var models = ChatModels.Parse(root, now);
        if (models.Count != 1 || models[0].Id != "fixture-a" || !models[0].Efforts.SequenceEqual(new[] { "low", "high" })) throw new Exception("Model catalog visibility/effort filtering failed.");
        root["models"]!.AsArray().Add(root["models"]![0]!.DeepClone());
        if (ChatModels.Parse(root, now).Count != 1) throw new Exception("Duplicate models retained.");
        root["fetched_at"] = now.AddDays(-2).ToString("O");
        try { ChatModels.Parse(root, now); throw new Exception("Stale model catalog accepted."); } catch (IOException) { }
        root["fetched_at"] = now.AddHours(1).ToString("O");
        try { ChatModels.Parse(root, now); throw new Exception("Future model catalog accepted."); } catch (IOException) { }
        foreach (var pair in new[] { ("bad model", "low"), ("fixture", "invented"), ("", "high") })
            try { ChatModels.Validate(pair.Item1, pair.Item2); throw new Exception("Invalid model choice accepted."); } catch (ArgumentException) { }
        ChatModels.Validate("gpt-6.1-sol", "ultra");
        return 8;
    }
}
