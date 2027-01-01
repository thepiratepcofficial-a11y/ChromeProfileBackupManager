using System.Text;
using System.Text.Json.Nodes;

namespace ChromeProfileBackup.Core;

/// <summary>
/// Reads and merges Chrome's "Local State" file — the file that registers profiles
/// (profile.info_cache: directory -> name / user_name / avatar) so restored profiles
/// appear in Chrome's profile picker with their original names.
///
/// Merge rules (restore):
///  - Destination Local State exists: copy ONLY the info_cache entries of the restored
///    profiles into it. Everything else at the destination is preserved untouched,
///    especially os_crypt (the destination Windows user's encryption key) and the
///    registrations of profiles that already exist there. Same directory name =
///    same entry replaced, never a duplicate.
///  - Destination has no Local State (fresh Windows): use the backed-up Local State,
///    pruned so info_cache contains only the restored profiles.
/// </summary>
public static class LocalStateService
{
    public sealed record ProfileRegistration(string DirectoryName, string Name, string UserName, string AvatarIcon);

    // Compact JSON, like Chrome itself writes. (JsonNode.ToJsonString needs default options
    // in .NET 8 — a hand-made JsonSerializerOptions without a TypeInfoResolver throws.)

    public static Dictionary<string, ProfileRegistration> ReadRegistrations(string localStatePath)
    {
        var root = Parse(File.ReadAllBytes(localStatePath));
        return ReadRegistrations(root);
    }

    public static Dictionary<string, ProfileRegistration> ReadRegistrations(byte[] localStateBytes) =>
        ReadRegistrations(Parse(localStateBytes));

    private static Dictionary<string, ProfileRegistration> ReadRegistrations(JsonObject root)
    {
        var map = new Dictionary<string, ProfileRegistration>(StringComparer.OrdinalIgnoreCase);
        if (root["profile"] is JsonObject profile && profile["info_cache"] is JsonObject cache)
        {
            foreach (var (dir, node) in cache)
            {
                if (node is not JsonObject entry) continue;
                map[dir] = new ProfileRegistration(
                    dir,
                    GetString(entry, "name"),
                    GetString(entry, "user_name"),
                    GetString(entry, "avatar_icon"));
            }
        }
        return map;
    }

    private static string GetString(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static JsonObject Parse(byte[] bytes)
    {
        // Chrome writes Local State as plain UTF-8 JSON (sometimes with a BOM).
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        var node = JsonNode.Parse(text) ?? throw new InvalidDataException("Local State is empty.");
        return node as JsonObject ?? throw new InvalidDataException("Local State root is not a JSON object.");
    }

    /// <summary>
    /// Registers <paramref name="restoredDirectories"/> in the destination Local State.
    /// Returns a human-readable description of exactly what was done (for the restore report).
    /// Caller is responsible for the safety backup of the previous destination Local State.
    /// </summary>
    public static string MergeForRestore(
        string destinationUserDataPath,
        byte[] backupLocalStateBytes,
        IReadOnlyList<string> restoredDirectories,
        bool keepBackupOsCryptWhenNoDestination)
    {
        Directory.CreateDirectory(destinationUserDataPath);
        var destPath = Path.Combine(destinationUserDataPath, "Local State");
        var backupRoot = Parse(backupLocalStateBytes);
        var backupCache = GetInfoCache(backupRoot, create: false);

        JsonObject destRoot;
        string action;
        if (File.Exists(destPath))
        {
            try
            {
                destRoot = Parse(File.ReadAllBytes(destPath));
                action = "Merged restored profile registrations into the existing destination Local State " +
                         "(destination settings and encryption key preserved).";
            }
            catch (Exception ex)
            {
                // Never silently destroy a destination file we cannot parse: keep a copy beside it.
                var aside = destPath + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(destPath, aside, overwrite: false);
                destRoot = PrunedCopy(backupRoot, restoredDirectories, keepBackupOsCryptWhenNoDestination);
                action = $"Destination Local State could not be parsed ({ex.Message}); it was kept as " +
                         $"'{Path.GetFileName(aside)}' and the backed-up Local State (pruned to restored profiles) was used instead.";
                WriteAtomic(destPath, destRoot);
                return action;
            }

            var destCache = GetInfoCache(destRoot, create: true)!;
            foreach (var dir in restoredDirectories)
            {
                if (backupCache != null && TryGetEntry(backupCache, dir, out var entry))
                    destCache[dir] = entry!.DeepClone();   // replace same-dir entry: no duplicates
                else if (!destCache.ContainsKey(dir))
                    destCache[dir] = MinimalEntry(dir);    // folder restored but no registration in backup: register it so Chrome shows it
            }
            FixLastUsedAndOrder(destRoot, destCache, restoredDirectories);
        }
        else
        {
            destRoot = PrunedCopy(backupRoot, restoredDirectories, keepBackupOsCryptWhenNoDestination);
            action = "No Local State at the destination (fresh Chrome data): the backed-up Local State was restored, " +
                     "pruned to the restored profiles" +
                     (keepBackupOsCryptWhenNoDestination
                         ? ", keeping the backed-up encryption key (same Windows user restore)."
                         : ", with the old encryption key removed so Chrome creates a fresh one for this Windows user.");
        }

        WriteAtomic(destPath, destRoot);
        return action;
    }

    private static JsonObject PrunedCopy(JsonObject backupRoot, IReadOnlyList<string> dirs, bool keepOsCrypt)
    {
        var root = (JsonObject)backupRoot.DeepClone();
        var cache = GetInfoCache(root, create: true)!;
        var keep = new HashSet<string>(dirs, StringComparer.OrdinalIgnoreCase);
        foreach (var key in cache.Select(kv => kv.Key).ToList())
            if (!keep.Contains(key)) cache.Remove(key);
        foreach (var dir in dirs)
            if (!cache.ContainsKey(dir)) cache[dir] = MinimalEntry(dir);

        if (!keepOsCrypt && root["os_crypt"] is JsonObject osCrypt)
            osCrypt.Remove("encrypted_key");   // DPAPI blob from another Windows user can never decrypt here

        FixLastUsedAndOrder(root, cache, dirs);
        return root;
    }

    private static void FixLastUsedAndOrder(JsonObject root, JsonObject cache, IReadOnlyList<string> restored)
    {
        if (root["profile"] is not JsonObject profile) return;

        // last_used must point at a profile that exists, or Chrome may open a blank one.
        var lastUsed = profile["last_used"]?.GetValue<string>();
        if (string.IsNullOrEmpty(lastUsed) || !cache.ContainsKey(lastUsed))
            profile["last_used"] = restored.FirstOrDefault(d => cache.ContainsKey(d))
                                   ?? cache.Select(kv => kv.Key).FirstOrDefault() ?? "Default";

        // profiles_order (when present) must not reference profiles that do not exist,
        // and restored profiles should be listed.
        if (profile["profiles_order"] is JsonArray order)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cleaned = new JsonArray();
            foreach (var item in order)
            {
                var s = item?.GetValue<string>();
                if (!string.IsNullOrEmpty(s) && cache.ContainsKey(s) && seen.Add(s))
                    cleaned.Add(s);
            }
            foreach (var dir in restored)
                if (cache.ContainsKey(dir) && seen.Add(dir)) cleaned.Add(dir);
            profile["profiles_order"] = cleaned;
        }
    }

    private static JsonObject? GetInfoCache(JsonObject root, bool create)
    {
        if (root["profile"] is not JsonObject profile)
        {
            if (!create) return null;
            profile = new JsonObject();
            root["profile"] = profile;
        }
        if (profile["info_cache"] is not JsonObject cache)
        {
            if (!create) return null;
            cache = new JsonObject();
            profile["info_cache"] = cache;
        }
        return cache;
    }

    private static bool TryGetEntry(JsonObject cache, string dir, out JsonNode? entry)
    {
        if (cache.TryGetPropertyValue(dir, out entry)) return true;
        foreach (var (key, value) in cache)
            if (key.Equals(dir, StringComparison.OrdinalIgnoreCase)) { entry = value; return true; }
        entry = null;
        return false;
    }

    private static JsonObject MinimalEntry(string dir) => new()
    {
        ["name"] = dir,
        ["avatar_icon"] = "chrome://theme/IDR_PROFILE_AVATAR_0",
        ["is_using_default_name"] = true,
        ["is_using_default_avatar"] = true,
    };

    private static void WriteAtomic(string path, JsonObject root)
    {
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, root.ToJsonString(), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
