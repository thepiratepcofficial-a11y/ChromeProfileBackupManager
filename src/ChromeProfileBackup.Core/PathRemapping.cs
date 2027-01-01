namespace ChromeProfileBackup.Core;

/// <summary>
/// Rewrites absolute Windows paths inside profile text/JSON files when a backup is
/// restored on a different Windows install / different Windows username / remapped
/// profile folder. Example: C:\Users\Isaac PC\...\User Data\Default on the source PC
/// becomes C:\Users\Ahmed\...\User Data\Profile 2 on the destination PC.
///
/// Every mapping is applied in all spellings Chrome writes paths in:
///   plain backslash        C:\Users\Isaac PC\...
///   JSON-escaped           C:\\Users\\Isaac PC\\...   (inside Preferences JSON)
///   forward slash          C:/Users/Isaac PC/...
///   JSON-escaped forward   C:\/Users\/Isaac PC\/...  (rare)
/// Matching is case-insensitive (Windows paths are), and a mapping only matches at a
/// path boundary (next char is a separator, quote, or end) so "Profile 1" never
/// rewrites inside "Profile 12".
///
/// Only known text/JSON files are touched. Binary stores (LevelDB, SQLite) are never
/// rewritten — Chrome stores profile data relative to the profile folder and tolerates
/// stale absolute paths in binary stores.
/// </summary>
public static class PathRemapper
{
    public sealed record Mapping(string From, string To);

    /// <summary>
    /// Derives the Windows user-profile root (C:\Users\&lt;name&gt;) from a Chrome User Data
    /// path (...&lt;user&gt;\AppData\Local\Google\Chrome\User Data). Works with either
    /// separator and with spaces/Unicode in the username. Returns "" when the shape
    /// is not recognised (custom User Data location).
    /// </summary>
    public static string UserProfileRootOf(string userDataPath)
    {
        if (string.IsNullOrWhiteSpace(userDataPath)) return "";
        var parts = userDataPath.TrimEnd('\\', '/')
            .Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Equals("AppData", StringComparison.OrdinalIgnoreCase) && i >= 1)
            {
                // Rebuild with the original separator style of the input.
                char sep = userDataPath.Contains('\\') ? '\\' : '/';
                var root = string.Join(sep, parts.Take(i));
                // Drive letter "C:" needs its separator back: C:\Users\Name
                if (parts[0].EndsWith(':')) root = parts[0] + sep + string.Join(sep, parts.Skip(1).Take(i - 1));
                return root;
            }
        }
        return "";
    }

    public static string UserNameOf(string userDataPath)
    {
        var root = UserProfileRootOf(userDataPath);
        if (root.Length == 0) return "";
        var parts = root.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : "";
    }

    /// <summary>
    /// Builds the ordered mapping set for one restored profile, longest/most specific
    /// first so a profile-folder mapping wins over the User Data / user-root mappings.
    /// </summary>
    public static List<Mapping> BuildMappings(
        string sourceUserDataPath, string originalDir,
        string destinationUserDataPath, string destDir,
        string sourceUserProfilePath = "", string destinationUserProfilePath = "")
    {
        var mappings = new List<Mapping>();
        void Add(string from, string to)
        {
            from = (from ?? "").TrimEnd('\\', '/');
            to = (to ?? "").TrimEnd('\\', '/');
            if (from.Length == 0 || to.Length == 0) return;
            if (from.Equals(to, StringComparison.OrdinalIgnoreCase)) return;
            if (mappings.Any(m => m.From.Equals(from, StringComparison.OrdinalIgnoreCase))) return;
            mappings.Add(new Mapping(from, to));
        }

        if (!string.IsNullOrWhiteSpace(sourceUserDataPath))
        {
            Add(JoinLike(sourceUserDataPath, originalDir),
                JoinLike(destinationUserDataPath, destDir));
            Add(sourceUserDataPath, destinationUserDataPath);
        }
        var srcRoot = !string.IsNullOrWhiteSpace(sourceUserProfilePath)
            ? sourceUserProfilePath : UserProfileRootOf(sourceUserDataPath);
        var dstRoot = !string.IsNullOrWhiteSpace(destinationUserProfilePath)
            ? destinationUserProfilePath : UserProfileRootOf(destinationUserDataPath);
        Add(srcRoot, dstRoot);
        return mappings;
    }

    private static string JoinLike(string basePath, string child)
    {
        char sep = basePath.Contains('\\') ? '\\' : '/';
        return basePath.TrimEnd('\\', '/') + sep + child;
    }

    /// <summary>All spellings of one mapping: (from, to) pairs in the same spelling.</summary>
    public static IEnumerable<(string From, string To)> Variants(Mapping mapping)
    {
        string Back(string p) => p.Replace('/', '\\');
        string Fwd(string p) => p.Replace('\\', '/');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in new[]
        {
            // JSON-escaped first: the plain form is a substring pattern of the escaped
            // form's start, so escaped must be consumed before plain is tried.
            (Back(mapping.From).Replace("\\", "\\\\"), Back(mapping.To).Replace("\\", "\\\\")),
            (Back(mapping.From), Back(mapping.To)),
            (Fwd(mapping.From).Replace("/", "\\/"), Fwd(mapping.To).Replace("/", "\\/")),
            (Fwd(mapping.From), Fwd(mapping.To)),
        })
        {
            if (from.Length > 0 && seen.Add(from)) yield return (from, to);
        }
    }

    /// <summary>
    /// Rewrites every mapping in <paramref name="text"/>. Returns the new text and how
    /// many path references were rewritten. Pure function — unit-tested with Windows
    /// paths on Linux.
    /// </summary>
    public static (string Text, int Count) RewriteText(string text, IReadOnlyList<Mapping> mappings)
    {
        int total = 0;
        foreach (var mapping in mappings)
        {
            foreach (var (from, to) in Variants(mapping))
            {
                var (updated, count) = ReplaceAtBoundary(text, from, to);
                text = updated;
                total += count;
            }
        }
        return (text, total);
    }

    private static (string, int) ReplaceAtBoundary(string text, string from, string to)
    {
        int count = 0;
        int index = 0;
        while (true)
        {
            int found = text.IndexOf(from, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;
            int after = found + from.Length;
            // Boundary: end of text, a path separator (either spelling, incl. escaped),
            // or a quote/punctuation that ends the JSON string value.
            bool boundary = after >= text.Length ||
                            text[after] is '\\' or '/' or '"' or '\'' or ' ' or '\t' or '\r' or '\n'
                                or ',' or '}' or ']' or ';' or ')';
            if (!boundary)
            {
                index = found + 1;
                continue;
            }
            text = text[..found] + to + text[after..];
            count++;
            index = found + to.Length;
        }
        return (text, count);
    }

    /// <summary>
    /// Known text/JSON files inside a profile that can contain absolute paths.
    /// Everything else (LevelDB, SQLite, caches) is binary and never rewritten.
    /// </summary>
    public static readonly string[] ProfileTextFiles =
    {
        "Preferences", "Secure Preferences", "Bookmarks", "Account Bookmarks",
    };

    /// <summary>
    /// Rewrites paths in the known text files of one restored profile folder, plus any
    /// small *.json files under it (extension manifests/settings are JSON). Files with
    /// NUL bytes are treated as binary and skipped. Returns (filesChanged, pathsRewritten).
    /// A failed rewrite never fails the restore.
    /// </summary>
    public static (int FilesChanged, int PathsRewritten) RewriteProfileFolder(
        string profileFolder, IReadOnlyList<Mapping> mappings)
    {
        if (mappings.Count == 0 || !Directory.Exists(profileFolder)) return (0, 0);
        int filesChanged = 0, paths = 0;

        var candidates = new List<string>();
        foreach (var name in ProfileTextFiles)
        {
            var p = Path.Combine(profileFolder, name);
            if (File.Exists(p)) candidates.Add(p);
        }
        try
        {
            foreach (var json in Directory.EnumerateFiles(profileFolder, "*.json",
                         SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(json);
                    if (info.Length is > 0 and <= 10 * 1024 * 1024 &&
                        !candidates.Contains(json, StringComparer.OrdinalIgnoreCase))
                        candidates.Add(json);
                }
                catch { /* unreadable candidate: skip */ }
            }
        }
        catch { /* enumeration failure: known files above still processed */ }

        foreach (var file in candidates)
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                if (bytes.Contains((byte)0)) continue;   // binary: never rewrite
                var text = System.Text.Encoding.UTF8.GetString(bytes);
                var (updated, count) = RewriteText(text, mappings);
                if (count == 0 || updated.Equals(text, StringComparison.Ordinal)) continue;
                File.WriteAllText(file, updated, new System.Text.UTF8Encoding(false));
                filesChanged++;
                paths += count;
            }
            catch { /* a failed rewrite must not fail the restore */ }
        }
        return (filesChanged, paths);
    }

    /// <summary>Rewrites paths inside a single text file (e.g. destination Local State).</summary>
    public static int RewriteFile(string filePath, IReadOnlyList<Mapping> mappings)
    {
        if (mappings.Count == 0 || !File.Exists(filePath)) return 0;
        try
        {
            var bytes = File.ReadAllBytes(filePath);
            if (bytes.Contains((byte)0)) return 0;
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            var (updated, count) = RewriteText(text, mappings);
            if (count == 0 || updated.Equals(text, StringComparison.Ordinal)) return 0;
            var tmp = filePath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, updated, new System.Text.UTF8Encoding(false));
            File.Move(tmp, filePath, overwrite: true);
            return count;
        }
        catch { return 0; }
    }
}
