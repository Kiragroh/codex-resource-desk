namespace ResourceDesk.Core;

public static class ChatSearch
{
    public static bool Matches(ChatEntry entry, string query, bool includeArchived)
    {
        if (entry.Archived && !includeArchived) return false;
        static string Normalize(string value) => value.Replace('\\', '/').ToUpperInvariant();
        string text = Normalize(entry.Title + "\n" + entry.Project + "\n" + entry.Cwd);
        return Normalize(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(text.Contains);
    }
}
