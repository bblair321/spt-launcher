using System.Diagnostics;
using System.IO;
using System.Text;

namespace SptLauncherWpf.Services
{
    public enum InstalledModKind
    {
        Server,
        Client
    }

    public sealed class InstalledModInfo
    {
        public string DisplayName { get; init; } = "";
        public string Path { get; init; } = "";
        public InstalledModKind Kind { get; init; }
        public bool IsEnabled { get; init; } = true;
        public bool IsDirectory { get; init; } = true;
        public string? VersionHint { get; init; }
        public int? ForgeModId { get; init; }
        public string? ForgeGuid { get; init; }
        public string? ForgeSlug { get; init; }
        public string? ForgeName { get; init; }
        public ForgeRecommendedVersion? AvailableUpdate { get; set; }

        /// <summary>
        /// All plugin files in this install unit (multi-DLL Forge packages).
        /// Empty means only <see cref="Path"/> applies.
        /// </summary>
        public IReadOnlyList<string> RelatedPaths { get; init; } = Array.Empty<string>();

        public IReadOnlyList<string> AllPaths =>
            RelatedPaths.Count > 0 ? RelatedPaths : new[] { Path };
    }

    /// <summary>
    /// Scans and manages installed SPT server/client mods under an install root.
    /// Disable/enable uses a ".disabled" name suffix (folders and loose plugin files).
    /// </summary>
    public static class InstalledModsService
    {
        public const string DisabledSuffix = ".disabled";

        public static IReadOnlyList<string> GetServerModsDirectories(string sptRoot)
        {
            var dirs = new List<string>();
            if (string.IsNullOrWhiteSpace(sptRoot) || !Directory.Exists(sptRoot))
            {
                return dirs;
            }

            var runtimeMods = Path.Combine(sptRoot, "SPT_Runtime", "user", "mods");
            var rootMods = Path.Combine(sptRoot, "user", "mods");

            if (Directory.Exists(runtimeMods))
            {
                dirs.Add(runtimeMods);
            }

            // Avoid listing the same folder twice when layouts overlap.
            if (Directory.Exists(rootMods) &&
                !dirs.Any(d => string.Equals(d, rootMods, StringComparison.OrdinalIgnoreCase)))
            {
                dirs.Add(rootMods);
            }

            return dirs;
        }

        public static IReadOnlyList<string> GetClientPluginDirectories(string sptRoot)
        {
            var dirs = new List<string>();
            if (string.IsNullOrWhiteSpace(sptRoot) || !Directory.Exists(sptRoot))
            {
                return dirs;
            }

            var plugins = Path.Combine(sptRoot, "BepInEx", "plugins");
            if (Directory.Exists(plugins))
            {
                dirs.Add(plugins);
            }

            return dirs;
        }

        public static List<InstalledModInfo> ScanInstalledMods(string sptRoot)
        {
            var results = new List<InstalledModInfo>();
            if (string.IsNullOrWhiteSpace(sptRoot) || !Directory.Exists(sptRoot))
            {
                return results;
            }

            foreach (var modsDir in GetServerModsDirectories(sptRoot))
            {
                foreach (var dir in SafeEnumerateDirectories(modsDir))
                {
                    var name = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(name) || IsIgnoredServerFolder(name))
                    {
                        continue;
                    }

                    var enabled = !IsDisabledName(name);
                    var marker = ForgeModMarker.TryRead(dir, isDirectory: true);
                    results.Add(new InstalledModInfo
                    {
                        DisplayName = marker?.Name ?? StripDisabledSuffix(name),
                        Path = dir,
                        Kind = InstalledModKind.Server,
                        IsEnabled = enabled,
                        IsDirectory = true,
                        VersionHint = marker?.Version ?? TryReadServerModVersion(dir),
                        ForgeModId = marker is { ForgeModId: > 0 } ? marker.ForgeModId : null,
                        ForgeGuid = marker?.Guid,
                        ForgeSlug = marker?.Slug,
                        ForgeName = marker?.Name
                    });
                }
            }

            foreach (var pluginsDir in GetClientPluginDirectories(sptRoot))
            {
                foreach (var dir in SafeEnumerateDirectories(pluginsDir))
                {
                    var name = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(name) || IsIgnoredClientFolder(name))
                    {
                        continue;
                    }

                    var marker = TryReadOwnedClientFolderMarker(dir);

                    // BepInEx still loads Foo.disabled\Bar.dll. Suffix inner DLLs
                    // so a folder rename actually unloads the plugin.
                    if (IsDisabledName(name))
                    {
                        DisableLoadablePluginDlls(dir);
                    }

                    results.Add(new InstalledModInfo
                    {
                        DisplayName = marker?.Name ?? StripDisabledSuffix(name),
                        Path = dir,
                        Kind = InstalledModKind.Client,
                        IsEnabled = !IsDisabledName(name),
                        IsDirectory = true,
                        VersionHint = PreferReportedVersion(marker?.Version, dir),
                        ForgeModId = marker is { ForgeModId: > 0 } ? marker.ForgeModId : null,
                        ForgeGuid = marker?.Guid,
                        ForgeSlug = marker?.Slug,
                        ForgeName = marker?.Name
                    });

                    // BodyDrag ships as KeepMeAlive/KMABodyDrag.dll. That nested DLL
                    // must be its own install row or pack Diff stays Missing after Sync.
                    foreach (var nested in SafeEnumerateFiles(dir))
                    {
                        var nestedName = Path.GetFileName(nested);
                        if (string.IsNullOrWhiteSpace(nestedName) ||
                            !IsPluginFile(nestedName) ||
                            !IsForeignPluginDllInFolder(dir, nested))
                        {
                            continue;
                        }

                        results.Add(ClientPluginFileInfo(nested));
                    }
                }

                foreach (var file in SafeEnumerateFiles(pluginsDir))
                {
                    var name = Path.GetFileName(file);
                    if (string.IsNullOrWhiteSpace(name) || !IsPluginFile(name))
                    {
                        continue;
                    }

                    results.Add(ClientPluginFileInfo(file));
                }
            }

            return CollapseLinkedClientPlugins(results)
                .OrderBy(m => m.Kind)
                .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Multi-DLL Forge installs write the same marker beside each loose plugin
        /// (e.g. Tyfon.UIFixes.dll + Tyfon.UIFixes.Net.dll). Collapse those into one row.
        /// </summary>
        internal static List<InstalledModInfo> CollapseLinkedClientPlugins(List<InstalledModInfo> mods)
        {
            var keep = new List<InstalledModInfo>();
            var loose = new List<InstalledModInfo>();

            foreach (var mod in mods)
            {
                if (mod.Kind == InstalledModKind.Client && !mod.IsDirectory)
                {
                    loose.Add(mod);
                }
                else
                {
                    keep.Add(mod);
                }
            }

            var groups = new Dictionary<string, List<InstalledModInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in loose)
            {
                var key = ClientPluginGroupKey(mod);
                if (key == null)
                {
                    keep.Add(WithRelatedPaths(mod, new[] { mod.Path }));
                    continue;
                }

                if (!groups.TryGetValue(key, out var list))
                {
                    list = new List<InstalledModInfo>();
                    groups[key] = list;
                }

                list.Add(mod);
            }

            foreach (var group in groups.Values)
            {
                var ordered = group
                    .OrderByDescending(BestVersionRank)
                    .ThenByDescending(m => m.IsEnabled)
                    .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var primary = ordered[0];
                var paths = ordered.Select(m => m.Path).ToList();
                keep.Add(new InstalledModInfo
                {
                    DisplayName = primary.DisplayName,
                    Path = primary.Path,
                    Kind = InstalledModKind.Client,
                    // Mixed enable state is rare; show enabled if any member is enabled.
                    IsEnabled = ordered.Any(m => m.IsEnabled),
                    IsDirectory = false,
                    VersionHint = ordered
                                      .Select(m => m.VersionHint)
                                      .Where(v => !string.IsNullOrWhiteSpace(v))
                                      .OrderByDescending(ParseVersionRank)
                                      .FirstOrDefault()
                                  ?? primary.VersionHint,
                    ForgeModId = primary.ForgeModId ?? ordered.Select(m => m.ForgeModId).FirstOrDefault(id => id is > 0),
                    ForgeGuid = primary.ForgeGuid ?? ordered.Select(m => m.ForgeGuid).FirstOrDefault(g => !string.IsNullOrWhiteSpace(g)),
                    ForgeSlug = primary.ForgeSlug ?? ordered.Select(m => m.ForgeSlug).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)),
                    ForgeName = primary.ForgeName ?? ordered.Select(m => m.ForgeName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
                    AvailableUpdate = primary.AvailableUpdate,
                    RelatedPaths = paths
                });
            }

            return keep;
        }

        private static int BestVersionRank(InstalledModInfo mod) =>
            ParseVersionRank(mod.VersionHint);

        private static int ParseVersionRank(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return -1;
            }

            var trimmed = version.Trim();
            if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[1..].Trim();
            }

            var cut = trimmed.IndexOfAny(new[] { '-', '+' });
            if (cut >= 0)
            {
                trimmed = trimmed[..cut];
            }

            return Version.TryParse(trimmed, out var parsed)
                ? (parsed.Major * 1_000_000) + (parsed.Minor * 1_000) + Math.Max(parsed.Build, 0)
                : 0;
        }

        private static string? ClientPluginGroupKey(InstalledModInfo mod)
        {
            // Only collapse multi-DLL Forge installs that share a real Forge id.
            // Never group by GUID alone — a bad/hosted stamp (e.g. FOVFix guid written onto
            // every plugin) would merge unrelated DLLs into one Mods-page row.
            if (mod.ForgeModId is int id and > 0)
            {
                return "id:" + id;
            }

            return null;
        }

        private static InstalledModInfo WithRelatedPaths(InstalledModInfo mod, IReadOnlyList<string> paths) =>
            new()
            {
                DisplayName = mod.DisplayName,
                Path = mod.Path,
                Kind = mod.Kind,
                IsEnabled = mod.IsEnabled,
                IsDirectory = mod.IsDirectory,
                VersionHint = mod.VersionHint,
                ForgeModId = mod.ForgeModId,
                ForgeGuid = mod.ForgeGuid,
                ForgeSlug = mod.ForgeSlug,
                ForgeName = mod.ForgeName,
                AvailableUpdate = mod.AvailableUpdate,
                RelatedPaths = paths
            };

        public static bool IsInstalledMatch(InstalledModInfo installed, ForgeModSummary forge)
        {
            if (installed.ForgeModId is int id && id == forge.Id)
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(installed.ForgeGuid) &&
                !string.IsNullOrWhiteSpace(forge.Guid) &&
                string.Equals(installed.ForgeGuid, forge.Guid, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(installed.ForgeSlug) &&
                string.Equals(installed.ForgeSlug, forge.Slug, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var installedKey = NormalizeModKey(installed.DisplayName);
            var forgeNameKey = NormalizeModKey(forge.Name);
            var forgeSlugKey = NormalizeModKey(forge.Slug.Replace('-', ' '));
            var folderKey = NormalizeModKey(Path.GetFileName(installed.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

            return (!string.IsNullOrEmpty(installedKey) && installedKey == forgeNameKey)
                   || (!string.IsNullOrEmpty(folderKey) && (folderKey == forgeNameKey || folderKey == forgeSlugKey));
        }

        public static string NormalizeModKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "";
            }

            var chars = value
                .Where(ch => char.IsLetterOrDigit(ch))
                .Select(char.ToLowerInvariant)
                .ToArray();
            return new string(chars);
        }

        /// <summary>
        /// Folder <c>.forge-mod.json</c> is ignored when it belongs to another mod
        /// (K.M.A. stamped onto ABPS). Prefer the plugin DLL sidecar in that case.
        /// </summary>
        internal static ForgeModMarker? TryReadOwnedClientFolderMarker(string dir)
        {
            var folder = ForgeModMarker.TryRead(dir, isDirectory: true);
            if (folder != null && MarkerBelongsToInstall(folder, dir))
            {
                return folder;
            }

            try
            {
                if (!Directory.Exists(dir))
                {
                    return null;
                }

                foreach (var dll in Directory.GetFiles(dir, "*.dll"))
                {
                    if (IsForeignPluginDllInFolder(dir, dll))
                    {
                        continue;
                    }

                    var dllMarker = ForgeModMarker.TryRead(dll, isDirectory: false);
                    if (dllMarker != null && MarkerBelongsToInstall(dllMarker, dir))
                    {
                        return dllMarker;
                    }
                }
            }
            catch
            {
                // ignore unreadable folders
            }

            return null;
        }

        internal static bool MarkerBelongsToInstall(ForgeModMarker marker, string installPath)
        {
            var leaf = NormalizeModKey(Path.GetFileName(
                installPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            if (string.IsNullOrEmpty(leaf))
            {
                return false;
            }

            // MoreBotsPlugin vs slug morebotsapi, UNTARGHPlugin vs guid com.untargh.* —
            // BepInEx folders often add "Plugin" and never contain the Forge slug.
            // K.M.A. BodyDrag's GUID shares keepmealive and must not claim that folder.
            if (!FolderAgreesWithDistinctiveTokens(leaf, marker.Name, marker.Slug))
            {
                return false;
            }

            // "KeepMeAlive BodyDrag" matches KeepMeAlive/ via the shared token.
            // Reject when a GUID identity (bodydrag) is in the name but not the folder.
            var guidParts = GuidIdentityParts(marker.Guid).ToList();
            if (guidParts.Count > 0)
            {
                var specific = guidParts[^1];
                var unmatched = DistinctiveIdentityTokens(marker.Name, marker.Slug)
                    .Where(t =>
                        !IdentityOverlapsPath(leaf, t) &&
                        !FolderAgreesWithDistinctiveTokens(leaf, t, null))
                    .ToList();
                if (unmatched.Any(t =>
                        t == specific || t.Contains(specific) || specific.Contains(t)))
                {
                    return false;
                }
            }

            if (IdentityOverlapsPath(leaf, marker.Slug, marker.Name, marker.Guid))
            {
                return true;
            }

            foreach (var part in GuidIdentityParts(marker.Guid))
            {
                if (IdentityOverlapsPath(leaf, part))
                {
                    return true;
                }
            }

            return string.IsNullOrEmpty(NormalizeModKey(marker.Slug)) &&
                   string.IsNullOrEmpty(NormalizeModKey(marker.Name)) &&
                   string.IsNullOrEmpty(marker.Guid);
        }

        /// <summary>
        /// Folder names like MoreBotsPlugin should still match slug/guid tokens
        /// (morebotsapi, untargh) after stripping a trailing "plugin(s)" suffix.
        /// </summary>
        internal static bool IdentityOverlapsPath(string pathLeaf, params string?[] identities)
        {
            var cores = FolderIdentityCores(pathLeaf).ToArray();
            foreach (var raw in identities)
            {
                var token = NormalizeModKey(raw);
                if (token.Length < 4)
                {
                    continue;
                }

                foreach (var core in cores)
                {
                    if (core.Length < 4)
                    {
                        continue;
                    }

                    if (core == token)
                    {
                        return true;
                    }

                    // "K.M.A. - Fika" (kmafika) must not match BepInEx/plugins/Fika.
                    if (IsGenericIdentityToken(core) || IsGenericIdentityToken(token))
                    {
                        continue;
                    }

                    if (core.Contains(token) || token.Contains(core))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Name/slug words like "BodyDrag" must appear on the folder when present.
        /// Empty (K.M.A. - Fika) means GUID matching is still allowed.
        /// </summary>
        internal static bool FolderAgreesWithDistinctiveTokens(
            string pathLeaf,
            string? name,
            string? slug)
        {
            var leaf = NormalizeModKey(pathLeaf);
            var cores = FolderIdentityCores(leaf).ToArray();
            var tokens = DistinctiveIdentityTokens(name, slug);
            if (tokens.Count == 0)
            {
                return true;
            }

            return tokens.Any(token =>
                cores.Any(core =>
                    core == token ||
                    (!IsGenericIdentityToken(core) &&
                     !IsGenericIdentityToken(token) &&
                     (core.Contains(token) || token.Contains(core)))));
        }

        internal static List<string> DistinctiveIdentityTokens(params string?[] identities)
        {
            var tokens = new List<string>();
            foreach (var raw in identities)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var piece = new List<char>();
                void Flush()
                {
                    if (piece.Count < 4)
                    {
                        piece.Clear();
                        return;
                    }

                    var token = new string(piece.ToArray()).ToLowerInvariant();
                    piece.Clear();
                    if (!IsGenericIdentityToken(token) && !tokens.Contains(token))
                    {
                        tokens.Add(token);
                    }
                }

                foreach (var ch in raw)
                {
                    if (char.IsLetterOrDigit(ch))
                    {
                        piece.Add(ch);
                    }
                    else
                    {
                        Flush();
                    }
                }

                Flush();
            }

            return tokens;
        }

        /// <summary>
        /// True when a DLL inside a plugin folder is a different mod (KMABodyDrag.dll
        /// in KeepMeAlive) rather than the folder's own plugin or companion.
        /// </summary>
        internal static bool IsForeignPluginDllInFolder(string folderPath, string dllPath)
        {
            var folderName = StripDisabledSuffix(Path.GetFileName(
                folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            var dllName = Path.GetFileName(dllPath);
            if (IsDisabledName(dllName))
            {
                dllName = StripDisabledSuffix(dllName);
            }

            var dllLeaf = NormalizeModKey(Path.GetFileNameWithoutExtension(dllName));
            if (dllLeaf.Length < 4)
            {
                return false;
            }

            if (FolderAgreesWithDistinctiveTokens(dllLeaf, folderName, null) ||
                IdentityOverlapsPath(dllLeaf, folderName) ||
                IdentityOverlapsPath(NormalizeModKey(folderName), dllLeaf))
            {
                return false;
            }

            // WTT-ContentBackport-MainMenu.dll sits in WTT-ContentBackportClient/.
            // The names do not contain each other, but the installer stamps the
            // same Forge id on every file in the zip.
            if (MarkersAreSameMod(folderPath, dllPath))
            {
                return false;
            }

            return true;
        }

        static bool MarkersAreSameMod(string folderPath, string dllPath)
        {
            var folder = ForgeModMarker.TryRead(folderPath, isDirectory: true);
            // Sync can stamp a nested mod onto the parent folder (BodyDrag's
            // marker on KeepMeAlive/). That stamp does not make the DLL part
            // of the parent mod.
            if (folder != null && !MarkerBelongsToInstall(folder, folderPath))
            {
                folder = null;
            }

            var dll = ForgeModMarker.TryRead(dllPath, isDirectory: false);
            if (folder == null || dll == null)
            {
                return false;
            }

            if (folder.ForgeModId is int folderId and > 0 &&
                dll.ForgeModId is int dllId and > 0 &&
                folderId == dllId)
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(folder.Guid) &&
                   string.Equals(folder.Guid, dll.Guid, StringComparison.OrdinalIgnoreCase);
        }

        private static InstalledModInfo ClientPluginFileInfo(string file)
        {
            var name = Path.GetFileName(file);
            var marker = ForgeModMarker.TryRead(file, isDirectory: false);
            var display = marker?.Name;
            if (string.IsNullOrWhiteSpace(display))
            {
                var baseName = IsDisabledName(name) ? StripDisabledSuffix(name) : name;
                display = Path.GetFileNameWithoutExtension(baseName);
            }

            return new InstalledModInfo
            {
                DisplayName = display!,
                Path = file,
                Kind = InstalledModKind.Client,
                IsEnabled = !IsDisabledName(name),
                IsDirectory = false,
                VersionHint = PreferReportedVersion(marker?.Version, file),
                ForgeModId = marker is { ForgeModId: > 0 } ? marker.ForgeModId : null,
                ForgeGuid = marker?.Guid,
                ForgeSlug = marker?.Slug,
                ForgeName = marker?.Name
            };
        }

        /// Sidecar `"0"` / `"-"` is pack-empty, not BepInPlugin 5.0.0.
        internal static bool IsUnusableSidecarVersion(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return true;
            }

            var n = version.Trim();
            return n is "0" or "-" or "0.0" or "0.0.0";
        }

        internal static string? PreferReportedVersion(string? reported, string? path)
        {
            var fromDisk = ReadInstalledVersion(path);
            if (IsUnusableSidecarVersion(reported))
            {
                return fromDisk;
            }

            var sidecar = reported!.Trim();
            if (IsUnusableSidecarVersion(fromDisk) ||
                RequiredModsPackService.LooksLikePlaceholderVersion(fromDisk))
            {
                return sidecar;
            }

            // A leftover sidecar (BattlePass 0.4.0) must not hide the DLL the
            // server just shipped (0.5.0). Default FileVersion 1.0.0.0 is ignored above.
            if (RequiredModsPackService.CompareVersionRank(fromDisk!, sidecar) > 0 &&
                !RequiredModsPackService.LooksLikePlaceholderVersion(sidecar))
            {
                return fromDisk;
            }

            return sidecar;
        }

        static string? ReadInstalledVersion(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            if (Directory.Exists(path))
            {
                return TryReadFolderPluginVersion(path);
            }

            return TryReadBepInPluginVersion(path) ?? TryReadDllVersion(path);
        }

        internal static bool DllContainsAscii(string? path, string ascii)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(ascii))
            {
                return false;
            }

            try
            {
                if (File.Exists(path) &&
                    path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = File.ReadAllBytes(path);
                    return Encoding.ASCII.GetString(bytes)
                        .Contains(ascii, StringComparison.Ordinal);
                }

                if (!Directory.Exists(path))
                {
                    return false;
                }

                foreach (var dll in Directory.GetFiles(path, "*.dll"))
                {
                    if (DllContainsAscii(dll, ascii))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // unreadable plugin
            }

            return false;
        }

        internal static string? TryReadBepInPluginVersion(string path)
        {
            try
            {
                if (!File.Exists(path) ||
                    !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return TryParseBepInPluginVersion(File.ReadAllBytes(path));
            }
            catch
            {
                return null;
            }
        }

        internal static string? TryParseBepInPluginVersion(byte[] bytes)
        {
            var ascii = Encoding.ASCII.GetString(bytes);
            foreach (var name in new[] { "Fontaine-FOVFix", "FOVFix" })
            {
                var i = ascii.IndexOf(name, StringComparison.Ordinal);
                if (i < 0)
                {
                    continue;
                }

                var after = i + name.Length;
                while (after < ascii.Length && (ascii[after] < 32 || ascii[after] > 126))
                {
                    after++;
                }

                var end = after;
                while (end < ascii.Length &&
                       end - after < 16 &&
                       (char.IsDigit(ascii[end]) || ascii[end] == '.'))
                {
                    end++;
                }

                if (end > after)
                {
                    var version = ascii[after..end];
                    if (version.Contains('.'))
                    {
                        return version;
                    }
                }
            }

            return null;
        }

        internal static bool IsGenericIdentityToken(string token) =>
            token is "fika" or "core" or "plugin" or "plugins" or "client" or "server"
                or "mod" or "mods" or "main" or "spt" or "eft";

        internal static IEnumerable<string> FolderIdentityCores(string normalizedLeaf)
        {
            if (string.IsNullOrEmpty(normalizedLeaf))
            {
                yield break;
            }

            yield return normalizedLeaf;
            foreach (var suffix in new[] { "plugins", "plugin" })
            {
                if (normalizedLeaf.Length > suffix.Length + 3 &&
                    normalizedLeaf.EndsWith(suffix, StringComparison.Ordinal))
                {
                    yield return normalizedLeaf[..^suffix.Length];
                }
            }
        }

        private static IEnumerable<string> GuidIdentityParts(string? guid)
        {
            if (string.IsNullOrWhiteSpace(guid))
            {
                yield break;
            }

            string[] generic =
            [
                "com", "eft", "spt", "mod", "mods", "plugin", "plugins", "client", "server",
                "core", "main", "fika"
            ];
            foreach (var part in guid.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var l = NormalizeModKey(part);
                if (l.Length >= 4 && !generic.Contains(l))
                {
                    yield return l;
                }
            }
        }

        internal static string? TryReadFolderPluginVersion(string dir)
        {
            try
            {
                if (!Directory.Exists(dir))
                {
                    return null;
                }

                var folder = NormalizeModKey(Path.GetFileName(dir));
                var dlls = Directory.GetFiles(dir, "*.dll");
                var preferred = dlls
                    .OrderByDescending(p => NormalizeModKey(Path.GetFileNameWithoutExtension(p)) == folder)
                    .ThenBy(p => Path.GetFileName(p).Length)
                    .FirstOrDefault();
                if (preferred == null)
                {
                    return null;
                }

                return TryReadBepInPluginVersion(preferred) ??
                       NormalizeFileVersion(
                           FileVersionInfo.GetVersionInfo(preferred).ProductVersion
                           ?? FileVersionInfo.GetVersionInfo(preferred).FileVersion);
            }
            catch
            {
                return null;
            }
        }

        internal static string? TryReadDllVersion(string path)
        {
            try
            {
                if (!File.Exists(path) ||
                    !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                var info = FileVersionInfo.GetVersionInfo(path);
                return NormalizeFileVersion(info.ProductVersion ?? info.FileVersion);
            }
            catch
            {
                return null;
            }
        }

        internal static string? NormalizeFileVersion(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var trimmed = raw.Trim();
            var plus = trimmed.IndexOf('+');
            return plus > 0 ? trimmed[..plus] : trimmed;
        }

        public static IEnumerable<string> BuildUpdateQueryPairs(IEnumerable<InstalledModInfo> mods)
        {
            foreach (var mod in mods)
            {
                if (string.IsNullOrWhiteSpace(mod.VersionHint))
                {
                    continue;
                }

                if (mod.ForgeModId is int id and > 0)
                {
                    yield return $"{id}:{mod.VersionHint}";
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(mod.ForgeGuid))
                {
                    yield return $"{mod.ForgeGuid}:{mod.VersionHint}";
                }
            }
        }

        public static bool IsDisabledName(string name) =>
            !string.IsNullOrWhiteSpace(name) &&
            name.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);

        public static string StripDisabledSuffix(string name)
        {
            if (IsDisabledName(name))
            {
                return name[..^DisabledSuffix.Length];
            }

            return name;
        }

        /// BepInEx loads every `*.dll` under plugins/, including
        /// `ORBIT.disabled\ORBIT.dll`. Folder `.disabled` is not enough.
        internal static void DisableLoadablePluginDlls(string directory)
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (var file in SafeEnumerateFilesRecursive(directory))
            {
                var name = Path.GetFileName(file);
                if (!name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var destination = GetDisabledPath(file);
                if (string.Equals(file, destination, StringComparison.OrdinalIgnoreCase) ||
                    File.Exists(destination))
                {
                    continue;
                }

                try
                {
                    File.Move(file, destination);
                }
                catch
                {
                    // locked by a running game — next Check heals it
                }
            }
        }

        internal static void RestoreLoadablePluginDlls(string directory)
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (var file in SafeEnumerateFilesRecursive(directory))
            {
                var name = Path.GetFileName(file);
                if (!name.EndsWith(".dll" + DisabledSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var destination = GetEnabledPath(file);
                if (string.Equals(file, destination, StringComparison.OrdinalIgnoreCase) ||
                    File.Exists(destination))
                {
                    continue;
                }

                try
                {
                    File.Move(file, destination);
                }
                catch
                {
                    // locked by a running game
                }
            }
        }

        public static string GetDisabledPath(string path)
        {
            var full = Path.GetFullPath(path);
            var name = Path.GetFileName(full);
            if (IsDisabledName(name))
            {
                return full;
            }

            var parent = Path.GetDirectoryName(full) ?? "";
            return Path.Combine(parent, name + DisabledSuffix);
        }

        public static string GetEnabledPath(string path)
        {
            var full = Path.GetFullPath(path);
            var name = Path.GetFileName(full);
            if (!IsDisabledName(name))
            {
                return full;
            }

            var parent = Path.GetDirectoryName(full) ?? "";
            return Path.Combine(parent, StripDisabledSuffix(name));
        }

        public static InstalledModInfo SetEnabled(InstalledModInfo mod, bool enabled)
        {
            if (mod.IsEnabled == enabled)
            {
                return mod;
            }

            if (mod.IsDirectory || mod.AllPaths.Count <= 1)
            {
                var source = mod.Path;
                var destination = enabled ? GetEnabledPath(source) : GetDisabledPath(source);
                if (mod.Kind == InstalledModKind.Client && enabled && Directory.Exists(source))
                {
                    RestoreLoadablePluginDlls(source);
                }

                MoveInstalledPath(mod.IsDirectory, source, destination, mod.DisplayName, enabled);
                if (mod.Kind == InstalledModKind.Client && !enabled && Directory.Exists(destination))
                {
                    DisableLoadablePluginDlls(destination);
                }

                return CloneWithPath(mod, destination, enabled, new[] { destination });
            }

            // Multi-DLL package: enable/disable every related loose plugin together.
            var moved = new List<string>();
            foreach (var source in mod.AllPaths)
            {
                var destination = enabled ? GetEnabledPath(source) : GetDisabledPath(source);
                MoveInstalledPath(isDirectory: false, source, destination, mod.DisplayName, enabled);
                moved.Add(destination);
            }

            moved.Sort(StringComparer.OrdinalIgnoreCase);
            return CloneWithPath(mod, moved[0], enabled, moved);
        }

        private static void MoveInstalledPath(
            bool isDirectory,
            string source,
            string destination,
            string displayName,
            bool enabled)
        {
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (File.Exists(destination) || Directory.Exists(destination))
            {
                throw new IOException(
                    $"Cannot {(enabled ? "enable" : "disable")} \"{displayName}\" because \"{Path.GetFileName(destination)}\" already exists.");
            }

            if (isDirectory)
            {
                Directory.Move(source, destination);
                return;
            }

            File.Move(source, destination);
            MoveLoosePluginMarker(source, destination);
        }

        private static void MoveLoosePluginMarker(string sourceFile, string destinationFile)
        {
            var srcMarker = ForgeModMarker.GetMarkerPathForFile(sourceFile);
            if (!File.Exists(srcMarker))
            {
                return;
            }

            var dstMarker = ForgeModMarker.GetMarkerPathForFile(destinationFile);
            try
            {
                if (File.Exists(dstMarker))
                {
                    File.Delete(dstMarker);
                }

                File.Move(srcMarker, dstMarker);
            }
            catch
            {
                // Best-effort; plugin rename already succeeded.
            }
        }

        private static InstalledModInfo CloneWithPath(
            InstalledModInfo mod,
            string path,
            bool enabled,
            IReadOnlyList<string> relatedPaths) =>
            new()
            {
                DisplayName = mod.DisplayName,
                Path = path,
                Kind = mod.Kind,
                IsEnabled = enabled,
                IsDirectory = mod.IsDirectory,
                VersionHint = mod.VersionHint,
                ForgeModId = mod.ForgeModId,
                ForgeGuid = mod.ForgeGuid,
                ForgeSlug = mod.ForgeSlug,
                ForgeName = mod.ForgeName,
                AvailableUpdate = mod.AvailableUpdate,
                RelatedPaths = relatedPaths
            };

        public static void Uninstall(InstalledModInfo mod)
        {
            if (mod.IsDirectory)
            {
                if (Directory.Exists(mod.Path))
                {
                    Directory.Delete(mod.Path, recursive: true);
                }

                return;
            }

            foreach (var path in mod.AllPaths)
            {
                TryDeleteLoosePlugin(path);
            }
        }

        private static void TryDeleteLoosePlugin(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            var markerPath = ForgeModMarker.GetMarkerPathForFile(path);
            if (File.Exists(markerPath))
            {
                try
                {
                    File.Delete(markerPath);
                }
                catch
                {
                    // Best-effort; the plugin itself is already gone.
                }
            }
        }

        public static void OpenInExplorer(InstalledModInfo mod)
        {
            if (!mod.IsDirectory && mod.AllPaths.Count > 1)
            {
                var dir = Path.GetDirectoryName(mod.Path);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{dir}\"",
                        UseShellExecute = true
                    });
                    return;
                }
            }

            var target = mod.Path;
            if (mod.IsDirectory)
            {
                if (!Directory.Exists(target))
                {
                    throw new DirectoryNotFoundException(target);
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{target}\"",
                    UseShellExecute = true
                });
                return;
            }

            if (!File.Exists(target))
            {
                throw new FileNotFoundException("Mod file not found.", target);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{target}\"",
                UseShellExecute = true
            });
        }

        private static bool IsPluginFile(string fileName)
        {
            var working = IsDisabledName(fileName) ? StripDisabledSuffix(fileName) : fileName;
            return working.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsIgnoredServerFolder(string name) =>
            name.Equals("node_modules", StringComparison.OrdinalIgnoreCase);

        private static bool IsIgnoredClientFolder(string name) =>
            name.Equals("cache", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<string> SafeEnumerateDirectories(string path)
        {
            try
            {
                return Directory.EnumerateDirectories(path);
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private static IEnumerable<string> SafeEnumerateFiles(string path)
        {
            try
            {
                return Directory.EnumerateFiles(path);
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private static IEnumerable<string> SafeEnumerateFilesRecursive(string path)
        {
            try
            {
                return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories);
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private static string? TryReadServerModVersion(string modDir)
        {
            try
            {
                var packageJson = Path.Combine(modDir, "package.json");
                if (!File.Exists(packageJson))
                {
                    return null;
                }

                var text = File.ReadAllText(packageJson);
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("version", out var versionElement))
                {
                    var version = versionElement.GetString();
                    return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
                }
            }
            catch
            {
                // ignore version probe failures
            }

            return null;
        }
    }
}
