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
///  - AddAsNew remapping: a restored profile may land in a different directory than in
///    the backup (original -> destination map). Its backed-up info_cache entry (name /
///    user_name / avatar / account fields) is registered under the NEW directory key;
///    existing destination entries are never touched. Directory references
///    (last_used / last_active_profiles / profiles_order) are remapped only where they
///    point at restored profiles, cleaned of profiles that no longer exist, and — when
///    merging into an existing destination — the destination's own last_used /
///    last_active_profiles are kept (restored profiles are appended to profiles_order
///    only, so Chrome does not suddenly open every restored profile on next launch).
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
        bool keepBackupOsCryptWhenNoDestination) =>
        MergeForRestore(destinationUserDataPath, backupLocalStateBytes,
            restoredDirectories.ToDictionary(d => d, d => d, StringComparer.OrdinalIgnoreCase),
            keepBackupOsCryptWhenNoDestination);

    /// <summary>
    /// Mapping form: <paramref name="restoredMap"/> is original directory (in the backup)
    /// -> destination directory actually restored as (differs for AddAsNew remapping).
    /// </summary>
    public static string MergeForRestore(
        string destinationUserDataPath,
        byte[] backupLocalStateBytes,
        IReadOnlyDictionary<string, string> restoredMap,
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
                // Corrupt destination Local State: never crash, never silently destroy it.
                // Keep it beside the new one as "Local State.corrupt-<time>" and register
                // the restored profiles in a fresh Local State from the backup.
                var aside = destPath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(destPath, aside, overwrite: false);
                destRoot = PrunedCopy(backupRoot, restoredMap, keepBackupOsCryptWhenNoDestination);
                action = $"Destination Local State was CORRUPT and could not be parsed ({ex.Message}); " +
                         $"it was kept as '{Path.GetFileName(aside)}' and a fresh Local State registering " +
                         "the restored profiles was created from the backup. Existing profile folders " +
                         "were not touched, but Chrome may not list profiles that were only registered " +
                         "in the corrupt file.";
                WriteAtomic(destPath, destRoot);
                return action;
            }

            var destCache = GetInfoCache(destRoot, create: true)!;
            foreach (var (originalDir, destDir) in restoredMap)
            {
                // Register the backed-up entry (name/avatar/account) under the directory it
                // was actually restored as. For AddAsNew that is a fresh key, so the existing
                // profile's entry is untouched; for Overwrite it replaces the same key —
                // never a duplicate either way.
                if (backupCache != null && TryGetEntry(backupCache, originalDir, out var entry))
                    destCache[destDir] = entry!.DeepClone();
                else if (!destCache.ContainsKey(destDir))
                    destCache[destDir] = MinimalEntry(destDir);   // folder restored but no registration in backup: register it so Chrome shows it
            }
            FixReferences(destRoot, destCache, restoredMap, isPrunedBackupCopy: false);
        }
        else
        {
            destRoot = PrunedCopy(backupRoot, restoredMap, keepBackupOsCryptWhenNoDestination);
            action = "No Local State at the destination (fresh Chrome data): the backed-up Local State was restored, " +
                     "pruned to the restored profiles" +
                     (keepBackupOsCryptWhenNoDestination
                         ? ", keeping the backed-up encryption key (same Windows user restore)."
                         : ", with the old encryption key removed so Chrome creates a fresh one for this Windows user.");
        }

        WriteAtomic(destPath, destRoot);
        return action;
    }

    private static JsonObject PrunedCopy(JsonObject backupRoot,
        IReadOnlyDictionary<string, string> restoredMap, bool keepOsCrypt)
    {
        var root = (JsonObject)backupRoot.DeepClone();
        var oldCache = GetInfoCache(root, create: true)!;
        // Rebuild info_cache with only the restored profiles, keyed by the directory each
        // was restored as (AddAsNew remapping included), entries cloned from the backup.
        var cache = new JsonObject();
        foreach (var (originalDir, destDir) in restoredMap)
        {
            cache[destDir] = TryGetEntry(oldCache, originalDir, out var entry)
                ? entry!.DeepClone()
                : MinimalEntry(destDir);
        }
        ((JsonObject)root["profile"]!)["info_cache"] = cache;

        if (!keepOsCrypt && root["os_crypt"] is JsonObject osCrypt)
            osCrypt.Remove("encrypted_key");   // DPAPI blob from another Windows user can never decrypt here

        FixReferences(root, cache, restoredMap, isPrunedBackupCopy: true);
        return root;
    }

    /// <summary>
    /// Repairs directory references in profile.* after a restore:
    ///  - last_used: in a pruned backup copy it is remapped when it pointed at a restored
    ///    profile; when merging into an existing destination the destination's own
    ///    last_used is kept. Either way it must point at a registered profile.
    ///  - last_active_profiles: pruned copy -> remapped to restored directories only;
    ///    merge -> destination list cleaned, restored profiles NOT added (Chrome would
    ///    open a window for each on next launch).
    ///  - profiles_order: cleaned of unknown/duplicate entries; restored profiles appended
    ///    (remapped in a pruned copy) so the picker lists them.
    /// </summary>
    private static void FixReferences(JsonObject root, JsonObject cache,
        IReadOnlyDictionary<string, string> restoredMap, bool isPrunedBackupCopy)
    {
        if (root["profile"] is not JsonObject profile) return;
        var restoredDestDirs = restoredMap.Values.ToList();

        string? Remap(string? dir) =>
            dir != null && restoredMap.TryGetValue(dir, out var dest) ? dest : dir;

        // last_used must point at a profile that exists, or Chrome may open a blank one.
        var lastUsed = profile["last_used"]?.GetValue<string>();
        if (isPrunedBackupCopy) lastUsed = Remap(lastUsed);
        if (string.IsNullOrEmpty(lastUsed) || !cache.ContainsKey(lastUsed))
            lastUsed = restoredDestDirs.FirstOrDefault(d => cache.ContainsKey(d))
                       ?? cache.Select(kv => kv.Key).FirstOrDefault() ?? "Default";
        profile["last_used"] = lastUsed;

        if (profile["last_active_profiles"] is JsonArray active)
        {
            var cleaned = CleanDirList(active, cache,
                isPrunedBackupCopy ? Remap : null, append: Array.Empty<string>());
            // A pruned copy whose active list ends up empty should still open something.
            if (isPrunedBackupCopy && cleaned.Count == 0) cleaned.Add(lastUsed);
            profile["last_active_profiles"] = cleaned;
        }

        if (profile["profiles_order"] is JsonArray order)
        {
            profile["profiles_order"] = CleanDirList(order, cache,
                isPrunedBackupCopy ? Remap : null, append: restoredDestDirs);
        }
    }

    private static JsonArray CleanDirList(JsonArray source, JsonObject cache,
        Func<string?, string?>? remap, IReadOnlyList<string> append)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new JsonArray();
        foreach (var item in source)
        {
            var s = item?.GetValue<string>();
            if (remap != null) s = remap(s);
            if (!string.IsNullOrEmpty(s) && cache.ContainsKey(s) && seen.Add(s))
                cleaned.Add(s);
        }
        foreach (var dir in append)
            if (cache.ContainsKey(dir) && seen.Add(dir)) cleaned.Add(dir);
        return cleaned;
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
