using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChromeProfileBackup.Core;

/// <summary>
/// Merges Chrome "Account Bookmarks" into the local "Bookmarks" file on restore.
///
/// Owner-confirmed trap (2027-01-01, 2nd PC): when a profile is signed in,
/// Chrome keeps its bookmarks in a separate "Account Bookmarks" file that is
/// only shown while signed in. The local "Bookmarks" file can be empty or
/// missing, so after restore the bookmarks bar looks empty until the user
/// signs in — then everything appears. Nothing was lost, but the owner wants
/// everything imported except the login itself, so on restore the account
/// tree is merged into the local file and bookmarks show WITHOUT signing in.
///
/// Safety: originals are never destroyed. A modified local Bookmarks keeps a
/// "Bookmarks.before-merge" copy; a corrupt account file leaves the local
/// file untouched; a corrupt local file is preserved as .before-merge and
/// rebuilt from the account tree. The top-level "checksum" is removed from
/// the merged file: Chrome's checksum is an MD5 over the tree in its own
/// codec order, and Chrome accepts a Bookmarks file without a checksum and
/// regenerates it on next save, whereas a wrong checksum can make Chrome
/// distrust the file. Added nodes get fresh sequential ids and fresh guids
/// when theirs collide with existing ones.
/// </summary>
public static class BookmarksMerge
{
    public sealed record Result(
        bool AccountFilePresent,
        int AccountCount,
        int LocalCountBefore,
        int Added,
        int DuplicatesSkipped,
        int FinalCount,
        bool Modified,
        string? Error)
    {
        public string Summary =>
            Error != null ? $"account bookmarks merge failed: {Error}" :
            !AccountFilePresent ? "no Account Bookmarks file" :
            AccountCount == 0 ? "Account Bookmarks present but empty" :
            Added > 0
                ? $"{Added} account bookmark(s) merged into local Bookmarks " +
                  $"({DuplicatesSkipped} duplicate(s) skipped) — bookmarks now show without login"
                : $"all {AccountCount} account bookmark(s) already in local Bookmarks";
    }

    private static readonly string[] RootNames = { "bookmark_bar", "other", "synced" };

    /// <summary>Merge &lt;profileFolder&gt;\Account Bookmarks into
    /// &lt;profileFolder&gt;\Bookmarks in place. Never throws.</summary>
    public static Result MergeAccountIntoLocal(string profileFolder)
    {
        var accountPath = Path.Combine(profileFolder, "Account Bookmarks");
        var localPath = Path.Combine(profileFolder, "Bookmarks");
        if (!File.Exists(accountPath))
        {
            var localOnly = BookmarksCounter.CountInProfileFolder(profileFolder);
            return new Result(false, 0, localOnly.Count, 0, 0, localOnly.Count, false, null);
        }

        JsonObject? account;
        try
        {
            account = ParseBookmarksFile(accountPath);
        }
        catch (Exception ex)
        {
            // Corrupt account file: leave the local file exactly as restored.
            var localCount = BookmarksCounter.CountInProfileFolder(profileFolder).Count;
            return new Result(true, 0, localCount, 0, 0, localCount, false,
                "Account Bookmarks is not valid JSON (" + ex.Message +
                "); local Bookmarks left untouched, original files kept");
        }
        int accountCount = CountTree(account);
        if (accountCount == 0)
        {
            var localCount = BookmarksCounter.CountInProfileFolder(profileFolder).Count;
            return new Result(true, 0, localCount, 0, 0, localCount, false, null);
        }

        JsonObject local;
        int localBefore = 0;
        bool localExisted = File.Exists(localPath);
        bool localCorrupt = false;
        if (localExisted)
        {
            try
            {
                local = ParseBookmarksFile(localPath);
                localBefore = CountTree(local);
            }
            catch
            {
                // Preserve the corrupt original as .before-merge below and
                // rebuild local bookmarks from the account tree.
                local = NewEmptyBookmarks();
                localCorrupt = true;
            }
        }
        else
        {
            local = NewEmptyBookmarks();
        }

        var idAllocator = new IdAllocator(local);
        int added = 0, duplicates = 0;
        var localRoots = EnsureRoots(local);
        var accountRoots = GetRoots(account);
        foreach (var rootName in RootNames)
        {
            if (accountRoots?[rootName] is not JsonObject accountRoot) continue;
            var localRoot = EnsureRoot(localRoots, rootName);
            MergeChildren(accountRoot, localRoot, rootName, idAllocator,
                          ref added, ref duplicates);
        }

        if (added == 0 && !localCorrupt)
            return new Result(true, accountCount, localBefore, 0, duplicates,
                              localBefore, false, null);

        try
        {
            if (localExisted)
                File.Copy(localPath, localPath + ".before-merge", overwrite: true);
            local.Remove("checksum"); // Chrome regenerates it; a wrong one is worse than none
            if (local["version"] == null) local["version"] = 1;
            var tmp = localPath + ".merge-tmp";
            File.WriteAllText(tmp, local.ToJsonString(new JsonSerializerOptions { WriteIndented = false }),
                              new System.Text.UTF8Encoding(false));
            File.Move(tmp, localPath, overwrite: true);
        }
        catch (Exception ex)
        {
            return new Result(true, accountCount, localBefore, 0, duplicates,
                              localBefore, false,
                              "merged bookmarks could not be written (" + ex.Message +
                              "); original files kept");
        }

        int finalCount = BookmarksCounter.CountInProfileFolder(profileFolder).Count;
        return new Result(true, accountCount, localBefore, added, duplicates,
                          finalCount, true,
                          localCorrupt
                              ? "local Bookmarks was corrupt; original kept as " +
                                "Bookmarks.before-merge and rebuilt from Account Bookmarks"
                              : null);
    }

    // ---------- tree merge ----------

    private static void MergeChildren(JsonObject accountParent, JsonObject localParent,
        string folderPath, IdAllocator ids, ref int added, ref int duplicates)
    {
        if (accountParent["children"] is not JsonArray accountChildren) return;
        var localChildren = EnsureChildren(localParent);

        foreach (var childNode in accountChildren)
        {
            if (childNode is not JsonObject child) continue;
            string type = child["type"]?.GetValue<string>() ?? "";
            string name = child["name"]?.GetValue<string>() ?? "";

            if (type.Equals("folder", StringComparison.OrdinalIgnoreCase) ||
                child["children"] is JsonArray)
            {
                var existingFolder = localChildren.OfType<JsonObject>().FirstOrDefault(n =>
                    (n["type"]?.GetValue<string>() ?? "").Equals("folder", StringComparison.OrdinalIgnoreCase) &&
                    (n["name"]?.GetValue<string>() ?? "").Equals(name, StringComparison.OrdinalIgnoreCase));
                if (existingFolder == null)
                {
                    existingFolder = new JsonObject
                    {
                        ["name"] = name,
                        ["type"] = "folder",
                        ["children"] = new JsonArray(),
                    };
                    CopyMeta(child, existingFolder);
                    ids.AssignFresh(existingFolder);
                    localChildren.Add(existingFolder);
                }
                MergeChildren(child, existingFolder, folderPath + "/" + name,
                              ids, ref added, ref duplicates);
            }
            else
            {
                string url = child["url"]?.GetValue<string>() ?? "";
                bool duplicate = localChildren.OfType<JsonObject>().Any(n =>
                    (n["url"]?.GetValue<string>() ?? "").Equals(url, StringComparison.Ordinal) &&
                    (n["name"]?.GetValue<string>() ?? "").Equals(name, StringComparison.Ordinal));
                if (duplicate)
                {
                    duplicates++;
                    continue;
                }
                var clone = (JsonObject)child.DeepClone();
                ids.AssignFresh(clone);
                localChildren.Add(clone);
                if (url.Length > 0) added++;
            }
        }
    }

    private static void CopyMeta(JsonObject from, JsonObject to)
    {
        foreach (var key in new[] { "date_added", "date_modified", "date_last_used" })
            if (from[key] != null) to[key] = from[key]!.DeepClone();
    }

    /// <summary>Fresh sequential numeric ids + collision-free guids for added nodes.</summary>
    private sealed class IdAllocator
    {
        private long _nextId;
        private readonly HashSet<string> _guids = new(StringComparer.OrdinalIgnoreCase);

        public IdAllocator(JsonObject local)
        {
            long max = 0;
            Walk(local, node =>
            {
                if (long.TryParse(node["id"]?.GetValue<string>(), out var id) && id > max) max = id;
                var guid = node["guid"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(guid)) _guids.Add(guid);
            });
            _nextId = max + 1;
        }

        public void AssignFresh(JsonObject node)
        {
            node["id"] = (_nextId++).ToString();
            var guid = node["guid"]?.GetValue<string>();
            if (string.IsNullOrEmpty(guid) || _guids.Contains(guid))
            {
                guid = Guid.NewGuid().ToString();
                node["guid"] = guid;
            }
            _guids.Add(guid);
        }
    }

    private static void Walk(JsonNode? node, Action<JsonObject> visit)
    {
        if (node is JsonObject obj)
        {
            visit(obj);
            foreach (var kv in obj) Walk(kv.Value, visit);
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr) Walk(item, visit);
        }
    }

    // ---------- parsing / structure helpers ----------

    private static JsonObject ParseBookmarksFile(string path)
    {
        var json = System.Text.Encoding.UTF8.GetString(LiveCopy.ReadAllBytesShared(path));
        var node = JsonNode.Parse(json) as JsonObject
            ?? throw new JsonException("root is not a JSON object");
        if (node["roots"] is not JsonObject)
            throw new JsonException("no roots object");
        return node;
    }

    private static JsonObject NewEmptyBookmarks() => new()
    {
        ["roots"] = new JsonObject(),
        ["version"] = 1,
    };

    private static JsonObject? GetRoots(JsonObject bookmarks) =>
        bookmarks["roots"] as JsonObject;

    private static JsonObject EnsureRoots(JsonObject local)
    {
        if (local["roots"] is not JsonObject roots)
        {
            roots = new JsonObject();
            local["roots"] = roots;
        }
        return roots;
    }

    private static JsonObject EnsureRoot(JsonObject roots, string rootName)
    {
        if (roots[rootName] is not JsonObject root)
        {
            root = new JsonObject
            {
                ["name"] = rootName switch
                {
                    "bookmark_bar" => "Bookmarks bar",
                    "other" => "Other bookmarks",
                    _ => "Mobile bookmarks",
                },
                ["type"] = "folder",
                ["children"] = new JsonArray(),
            };
            roots[rootName] = root;
        }
        EnsureChildren(root);
        return root;
    }

    private static JsonArray EnsureChildren(JsonObject folder)
    {
        if (folder["children"] is not JsonArray children)
        {
            children = new JsonArray();
            folder["children"] = children;
        }
        return children;
    }

    private static int CountTree(JsonObject bookmarks)
    {
        var roots = GetRoots(bookmarks);
        if (roots == null) return 0;
        int count = 0;
        foreach (var rootName in RootNames)
            if (roots[rootName] is JsonObject root)
                count += CountNode(root);
        return count;
    }

    private static int CountNode(JsonObject node)
    {
        int count = 0;
        string url = node["url"]?.GetValue<string>() ?? "";
        string type = node["type"]?.GetValue<string>() ?? "";
        if (type.Equals("url", StringComparison.OrdinalIgnoreCase) || url.Length > 0) count++;
        if (node["children"] is JsonArray children)
            foreach (var child in children.OfType<JsonObject>())
                count += CountNode(child);
        return count;
    }
}
