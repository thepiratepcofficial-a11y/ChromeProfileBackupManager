using System.Text.Json;

namespace ChromeProfileBackup.Core;

/// <summary>
/// Counts bookmarks in a Chrome profile's Bookmarks JSON file, so backup and
/// restore can prove per profile how many bookmarks were carried over
/// ("128 bookmarks restored" vs "0 bookmarks — none in backup"). Owner test:
/// tabs restored but bookmarks seemed missing; the source profile's Bookmarks
/// file had in fact been missing at backup time. Counting removes the doubt.
/// Bookmarks are plain JSON (not DPAPI-encrypted) and show without signing in.
/// </summary>
public static class BookmarksCounter
{
    public sealed record Result(int Count, bool FilePresent, string? Error)
    {
        public bool Ok => FilePresent && Error == null;
    }

    /// <summary>Count URL nodes under roots.bookmark_bar / other / synced,
    /// recursing into nested folders.</summary>
    public static Result CountInJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("roots", out var roots) ||
                roots.ValueKind != JsonValueKind.Object)
                return new Result(0, true, "Bookmarks file has no roots object");
            int count = 0;
            foreach (var rootName in new[] { "bookmark_bar", "other", "synced" })
                if (roots.TryGetProperty(rootName, out var root))
                    count += CountNode(root);
            return new Result(count, true, null);
        }
        catch (JsonException ex)
        {
            return new Result(0, true, "Bookmarks file is not valid JSON: " + ex.Message);
        }
    }

    private static int CountNode(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object) return 0;
        int count = 0;
        bool isUrl = (node.TryGetProperty("type", out var type) &&
                      type.ValueKind == JsonValueKind.String &&
                      type.GetString() == "url") ||
                     node.TryGetProperty("url", out var url) &&
                     url.ValueKind == JsonValueKind.String &&
                     !string.IsNullOrEmpty(url.GetString());
        if (isUrl) count++;
        if (node.TryGetProperty("children", out var children) &&
            children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray())
                count += CountNode(child);
        return count;
    }

    /// <summary>Count bookmarks in &lt;profileFolder&gt;\Bookmarks. Missing file =
    /// 0 with FilePresent false (profile genuinely had no local bookmarks file).
    /// Reads with shared access so a running Chrome does not block counting.</summary>
    public static Result CountInProfileFolder(string profileFolder) =>
        CountInFile(Path.Combine(profileFolder, "Bookmarks"));

    /// <summary>Count bookmarks in Chrome's signed-in "Account Bookmarks" file.
    /// Those bookmarks only show while signed in; restore merges them into the
    /// local Bookmarks file (BookmarksMerge) so they show without login.</summary>
    public static Result CountAccountInProfileFolder(string profileFolder) =>
        CountInFile(Path.Combine(profileFolder, "Account Bookmarks"));

    public static Result CountInFile(string path)
    {
        if (!File.Exists(path)) return new Result(0, false, null);
        try
        {
            var json = System.Text.Encoding.UTF8.GetString(LiveCopy.ReadAllBytesShared(path));
            return CountInJson(json);
        }
        catch (Exception ex)
        {
            return new Result(0, true, "Bookmarks file could not be read: " + ex.Message);
        }
    }

    /// <summary>Plain-words note shown after restore so missing-looking bookmarks
    /// are not confused with data loss or login state.</summary>
    public const string VisibilityNote =
        "Bookmarks show WITHOUT signing in (account bookmarks are merged into " +
        "the local Bookmarks file on restore). If you do not see them: press " +
        "Ctrl+Shift+B to show the bookmarks bar, and check chrome://bookmarks " +
        "(look in \"Other bookmarks\" too). Signing in with Chrome Sync may " +
        "merge cloud bookmarks with the restored ones.";
}
