using System.IO;
using System.Net;
using System.Text;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;

namespace SptLauncherWpf.Services
{
    public sealed class RequiredModsPackService
    {
        private static RequiredModsPackService? _instance;
        public static RequiredModsPackService Instance => _instance ??= new RequiredModsPackService();

        public const int DefaultSptHttpsPort = 6969;
        public const int LanAgentHttpPort = 17865;
        public const string DefaultPackPath = "/mod-pack";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly HttpClient _http;

        private RequiredModsPackService()
        {
            // SPT Kestrel serves HTTPS with a self-signed cert — same trust model as talking to the game server.
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = static (_, _, _, _) => true
            };
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "SPTLauncher/4.2 (+https://github.com/bblair321/spt-launcher)");
        }

        /// <summary>
        /// Builds the pack fetch URL from Settings: explicit URL wins; otherwise derive from host.
        /// Bare host → https://{host}:6969/mod-pack. Port 17865 → http (LAN agent fallback).
        /// </summary>
        public static string GetConfiguredPackUrl()
        {
            var explicitUrl = SettingsService.Instance.RequiredModsPackUrl?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(explicitUrl))
            {
                return NormalizePackUrl(explicitUrl) ?? explicitUrl;
            }

            var host = SettingsService.Instance.RequiredModsServerHost?.Trim() ?? "";
            return TryResolvePackUrl(host) ?? "";
        }

        /// <summary>
        /// Accepts a full http(s) URL, or host / host:port, and returns a pack URL.
        /// </summary>
        public static string? TryResolvePackUrl(string? hostOrUrl)
        {
            if (string.IsNullOrWhiteSpace(hostOrUrl))
            {
                return null;
            }

            var input = hostOrUrl.Trim();

            if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizePackUrl(input);
            }

            // host or host:port (IPv4 / hostname; bracketed IPv6 with port also supported)
            string host;
            int? port = null;

            if (input.StartsWith('[') && input.Contains(']'))
            {
                var close = input.IndexOf(']');
                host = input[..(close + 1)];
                if (close + 1 < input.Length && input[close + 1] == ':' &&
                    int.TryParse(input[(close + 2)..], out var p6))
                {
                    port = p6;
                }
            }
            else
            {
                var colon = input.LastIndexOf(':');
                // Treat as host:port only when a single colon and numeric port (avoid IPv6 without brackets)
                if (colon > 0 && input.IndexOf(':') == colon &&
                    int.TryParse(input[(colon + 1)..], out var p))
                {
                    host = input[..colon];
                    port = p;
                }
                else
                {
                    host = input;
                }
            }

            if (string.IsNullOrWhiteSpace(host))
            {
                return null;
            }

            port ??= DefaultSptHttpsPort;

            // LAN agent fallback (plain HTTP on 17865)
            if (port == LanAgentHttpPort)
            {
                return $"http://{host}:{LanAgentHttpPort}{DefaultPackPath}";
            }

            return $"https://{host}:{port}{DefaultPackPath}";
        }

        /// <summary>
        /// SPT HTTPS (6969) may 404 pack mirrors while the LAN agent still has the zip.
        /// WAN join is :6969 only — do not hang on un-forwarded :17865.
        /// </summary>
        internal static string? AgentMirrorFallbackUrl(string zipUrl)
        {
            if (!Uri.TryCreate(zipUrl.Trim(), UriKind.Absolute, out var uri) ||
                !uri.AbsolutePath.StartsWith("/mod-pack/mirror/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (uri.Port == LanAgentHttpPort)
            {
                return null;
            }

            if (!IsPrivateLanDownloadHost(zipUrl))
            {
                return null;
            }

            return new UriBuilder(Uri.UriSchemeHttp, uri.Host, LanAgentHttpPort, uri.AbsolutePath)
                .Uri.ToString();
        }

        /// <summary>
        /// Host Combined Start zips plugins to <c>/mod-pack/mirror/{slug}</c>. Use that
        /// when Forge/GitHub for the pack version 404s (WTT CommonLib 3.0.0).
        /// </summary>
        internal static bool TryFillPackMirrorDownload(RequiredModEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.DownloadUrl))
            {
                return false;
            }

            // Only Forge-backed rows: slug-only extras must stay ManualFix.
            if (entry.ForgeModId is not > 0)
            {
                return false;
            }

            var slug = PackMirrorSlugCandidates(entry).FirstOrDefault();
            if (string.IsNullOrEmpty(slug))
            {
                return false;
            }

            entry.DownloadUrl = $"/mod-pack/mirror/{slug}";
            entry.DownloadKind = "direct";
            return true;
        }

        /// Host zips may use the Forge slug (<c>wtt-commonlib</c>) or the plugin
        /// folder (<c>WTT-ClientCommonLib</c>).
        internal static List<string> PackMirrorSlugCandidates(RequiredModEntry entry)
        {
            var slugs = new List<string>();
            void Add(string? raw)
            {
                var slug = (raw ?? "").Trim();
                if (string.IsNullOrEmpty(slug) ||
                    slug.Contains('/') ||
                    slug.Contains('\\') ||
                    slug.Contains("..") ||
                    slug.Contains('.') && slug.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    LooksLikeDisabledLeftoverPackEntry(new RequiredModEntry { Slug = slug, Name = slug }))
                {
                    return;
                }

                if (!slugs.Contains(slug, StringComparer.OrdinalIgnoreCase))
                {
                    slugs.Add(slug);
                }
            }

            Add(entry.Slug);
            foreach (var rel in entry.ClientFiles ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(rel))
                {
                    continue;
                }

                var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                var pluginsIdx = Array.FindIndex(
                    parts,
                    p => p.Equals("plugins", StringComparison.OrdinalIgnoreCase));
                if (pluginsIdx >= 0 && pluginsIdx + 1 < parts.Length)
                {
                    Add(parts[pluginsIdx + 1]);
                }
            }

            return slugs;
        }

        /// <summary>
        /// Dedicated-host packs stamp <c>http://192.168.x.x:17865/mod-pack/mirror/…</c>.
        /// That address is only reachable on the host LAN — WAN clients time out.
        /// </summary>
        internal static bool IsPrivateLanDownloadHost(string? url)
        {
            if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
                !IPAddress.TryParse(uri.Host, out var ip) ||
                ip.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }

            var b = ip.GetAddressBytes();
            return b[0] == 10
                || b[0] == 127
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168);
        }

        /// <summary>
        /// Ensures an absolute pack URL has a path (defaults to /mod-pack).
        /// </summary>
        public static string? NormalizePackUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return null;
            }

            if (string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/")
            {
                var builder = new UriBuilder(uri) { Path = DefaultPackPath };
                return builder.Uri.ToString().TrimEnd('/');
            }

            return uri.ToString();
        }

        public async Task<RequiredModsPack> FetchAsync(
            string url,
            string? agentToken = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new InvalidOperationException(
                    "No pack URL configured. Enter the game server host (→ https://host:6969/mod-pack) or a full pack URL.");
            }

            var normalized = NormalizePackUrl(url) ?? url.Trim();
            if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException(
                    "Pack URL must be an absolute http(s) address, e.g. https://SERVER:6969/mod-pack");
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (!string.IsNullOrWhiteSpace(agentToken))
                {
                    request.Headers.TryAddWithoutValidation("X-Agent-Token", agentToken.Trim());
                }

                using var response = await _http.SendAsync(request, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"Pack request to {uri} failed ({(int)response.StatusCode} {response.ReasonPhrase}). " +
                        "Confirm the server manager is publishing /mod-pack on the SPT HTTPS port.");
                }

                if (string.IsNullOrWhiteSpace(body))
                {
                    throw new InvalidOperationException($"Pack response from {uri} was empty.");
                }

                return Parse(body);
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    $"Timed out fetching pack from {uri}. Is the game server reachable on that host/port?",
                    ex);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    $"Could not reach pack at {uri}. " +
                    "Use HTTPS on port 6969 (self-signed SPT cert is accepted). " +
                    "LAN fallback: http://host:17865/mod-pack. " +
                    $"Details: {ex.Message}",
                    ex);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException)
            {
                throw new InvalidOperationException(
                    $"TLS/network error fetching pack from {uri}: {ex.Message}",
                    ex);
            }
        }

        public RequiredModsPack Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidOperationException("Pack JSON is empty.");
            }

            RequiredModsPack? pack;
            try
            {
                pack = JsonSerializer.Deserialize<RequiredModsPack>(json, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"Could not parse pack JSON: {ex.Message}", ex);
            }

            if (pack == null)
            {
                throw new InvalidOperationException("Pack JSON deserialized to null.");
            }

            pack.Mods ??= new List<RequiredModEntry>();
            foreach (var entry in pack.Mods)
            {
                TryFillKnownWorkshopDownload(entry);
                TryFillKnownGitHubDownload(entry);
                TryFillPackMirrorDownload(entry);
            }

            return pack;
        }

        /// <summary>
        /// Workshop-only mods (BattlePass, PatchCRC32) are not on Forge. Older host packs
        /// omit downloadUrl, which made every Check show "cannot auto-download" even when
        /// the launcher already knows the Workshop API.
        /// </summary>
        internal static bool TryFillKnownWorkshopDownload(RequiredModEntry entry)
        {
            TryFillKnownKeepMeAlive(entry);
            TryFillKnownKmaBodyDrag(entry);
            TryFillKnownProjectRefresh(entry);
            TryFillKnownRealismCommonLib(entry);

            if (entry.CanAutoInstall && !IsPrivateLanDownloadHost(entry.DownloadUrl))
            {
                return false;
            }

            var guid = (entry.Guid ?? "").Trim();
            var slug = (entry.Slug ?? "").Trim();
            var name = (entry.Name ?? "").Trim();
            var key = $"{guid} {slug} {name}".ToLowerInvariant();

            if (guid.Equals("com.bblai.battlepass", StringComparison.OrdinalIgnoreCase) ||
                slug.Equals("tarkov-battlepass", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("battlepass"))
            {
                entry.Guid = string.IsNullOrWhiteSpace(entry.Guid) ? "com.bblai.battlepass" : entry.Guid;
                // Version ids under /api/download/{id} go stale. /api/mods/{slug} always
                // returns the current latestVersion.downloadUrl.
                entry.DownloadUrl = "https://blairsworkshop.com/api/mods/tarkov-battlepass";
                entry.DownloadKind = "blairsWorkshopJson";
                entry.PageUrl ??= "https://blairsworkshop.com/mods/tarkov-battlepass";
                if (string.IsNullOrWhiteSpace(entry.Slug))
                {
                    entry.Slug = "tarkov-battlepass";
                }

                return true;
            }

            if (guid.Equals("com.s8.sptpatchcrc32", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("patchcrc32") ||
                key.Contains("crc32-patch"))
            {
                entry.Guid = string.IsNullOrWhiteSpace(entry.Guid) ? "com.s8.sptpatchcrc32" : entry.Guid;
                entry.DownloadUrl = "https://blairsworkshop.com/api/mods/crc32-patch";
                entry.DownloadKind = "blairsWorkshopJson";
                entry.PageUrl ??= "https://blairsworkshop.com/mods/crc32-patch";
                return true;
            }

            return false;
        }

        /// <summary>
        /// HUD / menu / QoL plugins that Fika must not require, and that the
        /// dedicated host disables when Headless is present. Pack file hashes from
        /// that host must not force player clients to reinstall forever.
        internal static bool IsPlayersOnlyPackEntry(RequiredModEntry entry)
        {
            if (EntryGuids(entry).Any(IsPlayersOnlyGuid))
            {
                return true;
            }

            // Host packs sometimes omit guid; name/slug/path still identify HUD mods
            // whose hashes were taken from a headless (disabled) copy.
            var key = $"{entry.Guid} {entry.Slug} {entry.Name}".ToLowerInvariant();
            if (key.Contains("allquestscheckmarks") ||
                key.Contains("all quests checkmarks") ||
                key.Contains("skilldistribution") ||
                key.Contains("skill distribution") ||
                key.Contains("realismcommon") ||
                key.Contains("realism-common") ||
                key.Contains("fovfix") ||
                key.Contains("fov-fix") ||
                key.Contains("bodydrag") ||
                key.Contains("adaptivetrader") ||
                key.Contains("adaptive-trader") ||
                key.Contains("adaptive trader"))
            {
                return true;
            }

            if (entry.ForgeModId is 2025 or 3377)
            {
                return true;
            }

            foreach (var path in (entry.ClientFiles ?? Enumerable.Empty<string>())
                         .Concat((entry.PluginFiles ?? Enumerable.Empty<PluginFileIdentity>())
                             .Select(f => f.Path ?? "")))
            {
                var p = path.Replace('\\', '/').ToLowerInvariant();
                if (p.Contains("allquestscheckmarks") ||
                    p.Contains("skilldistribution") ||
                    p.Contains("realismcommonlib") ||
                    p.Contains("fovfix") ||
                    p.Contains("kmabodydrag") ||
                    p.Contains("bodydrag") ||
                    p.Contains("adaptivetraderui") ||
                    p.Contains("hpt-adaptivetraderui"))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsPlayersOnlyGuid(string? guid)
        {
            var g = (guid ?? "").Trim().ToLowerInvariant();
            if (g.Length == 0)
            {
                return false;
            }

            if (g.Contains("sptvr") || g.Contains("spt-vr") || g.Contains("spt_vr"))
            {
                return true;
            }

            return g is "com.amanda.graphics"
                or "com.mpstark.dynamicmaps"
                or "com.tyfon.uifixes"
                or "com.fontaine.fovfix"
                or RealismCommonLibGuid
                or "com.keepmealive.bodydrag"
                or "com.gaylatea.uselooseloot"
                or "katrin0522.fastsellinflea"
                or "com.tarkin.huir"
                or "xyz.drakia.questtracker"
                or "xyz.drakia.tasklistfixes"
                or "xyz.drakia.quickmovetocontainer"
                or "xyz.drakia.searchopencontainers"
                or "mattexe.bossnotifier"
                or "com.borkel.nvgmasks"
                or "com.kaeno.traderscrolling"
                or "com.henryplaytime.adaptivetraderui"
                or "com.ruafcomehome.tacticaltoaster"
                or "com.terkoiz.flareeventnotifier"
                or "com.zgfuedkx.allquestscheckmarks"
                or "com.zgfuedkx.skilldistribution"
                or "com.wtt.commonlib"
                or "com.matsix.sptvr"
                or "com.matsix.sptvr.fikasync";
        }

        internal const string AdaptiveTraderSafeConfigRel =
            "BepInEx/config/com.henryplaytime.adaptivetraderui.cfg";

        /// Must match spt-server-manager ADAPTIVE_TRADER_SAFE_CONFIG bytes (LF).
        internal static readonly string AdaptiveTraderSafeConfig = string.Join("\n",
        [
            "## Settings file was created by plugin henryplaytime-AdaptiveTraderUI v5.0.0",
            "## Plugin GUID: com.henryplaytime.adaptivetraderui",
            "",
            "[Advanced]",
            "",
            "## Diagnostic Dump",
            "# Setting type: Boolean",
            "# Default value: false",
            "Diagnostic Dump = false",
            "",
            "## Debug Logging",
            "# Setting type: Boolean",
            "# Default value: false",
            "Debug Logging = false",
            "",
            "[Config]",
            "",
            "## Scroll Wheel Speed",
            "# Setting type: Single",
            "# Default value: 30",
            "# Acceptable value range: From 1 to 500",
            "Scroll Wheel Speed = 30",
            "",
            "## Trader Strip Scrolling",
            "# Setting type: Boolean",
            "# Default value: true",
            "Trader Strip Scrolling = false",
            "",
            "## Use Elastic",
            "# Setting type: Boolean",
            "# Default value: true",
            "Use Elastic = true",
            "",
            "## Enable Player Card Tweaks",
            "# Setting type: Boolean",
            "# Default value: true",
            "Enable Player Card Tweaks = false",
            "",
            "[Layout]",
            "",
            "## Merchants Layout Mode",
            "# Setting type: String",
            "# Default value: Wrap",
            "Merchants Layout Mode = None",
            "",
            "## Merchants Per Row",
            "# Setting type: Int32",
            "# Default value: 8",
            "# Acceptable value range: From 1 to 20",
            "Merchants Per Row = 8",
            "",
            "## Trader Columns",
            "# Setting type: Int32",
            "# Default value: 0",
            "# Acceptable value range: From 0 to 20",
            "Trader Columns = 0",
        ]) + "\n";

        internal static bool IsAdaptiveTraderPackEntry(RequiredModEntry entry)
        {
            if (entry.ForgeModId is 3377)
            {
                return true;
            }

            if (EntryGuids(entry).Any(g =>
                    g.Equals("com.henryplaytime.adaptivetraderui", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            var key = $"{entry.Slug} {entry.Name}".ToLowerInvariant();
            return key.Contains("adaptivetrader") || key.Contains("adaptive-trader") ||
                   key.Contains("adaptive trader");
        }

        internal static void WriteAdaptiveTraderSafeConfig(string sptRoot)
        {
            if (string.IsNullOrWhiteSpace(sptRoot))
            {
                return;
            }

            var path = Path.Combine(
                sptRoot,
                "BepInEx",
                "config",
                "com.henryplaytime.adaptivetraderui.cfg");
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(AdaptiveTraderSafeConfig));
        }

        internal const string FovStandaloneVersion = "4.1.0";
        internal const string FovStandaloneGitHubZip =
            "https://github.com/space-commits/SPT-FOV-Fix/releases/download/v4.1.0/Fontaine-FOV-Fix-v4.1.0-SPT-v4.1.x.zip";
        internal const int RealismCommonLibForgeModId = 3135;
        internal const string RealismCommonLibGuid = "com.fontaine.spt-realism-common-lib";

        internal static bool IsRealismCommonLibPackEntry(RequiredModEntry entry)
        {
            if (entry.ForgeModId == RealismCommonLibForgeModId)
            {
                return true;
            }

            if (EntryGuids(entry).Any(g =>
                    g.Equals(RealismCommonLibGuid, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            var key = $"{entry.Slug} {entry.Name}".ToLowerInvariant();
            return key.Contains("realism-common") ||
                   key.Contains("realismcommon") ||
                   key.Contains("spt-realism-common");
        }

        internal static RequiredModEntry CreateRealismCommonLibPackEntry() =>
            new()
            {
                Name = "SPT Realism Common Lib",
                Slug = "spt-realism-common-lib",
                Guid = RealismCommonLibGuid,
                ForgeModId = RealismCommonLibForgeModId,
                Version = "0.1.0",
                Enabled = true
            };

        internal static bool TryFillKnownRealismCommonLib(RequiredModEntry entry)
        {
            if (!IsRealismCommonLibPackEntry(entry))
            {
                return false;
            }

            entry.Guid = string.IsNullOrWhiteSpace(entry.Guid) ? RealismCommonLibGuid : entry.Guid;
            entry.ForgeModId = RealismCommonLibForgeModId;
            if (string.IsNullOrWhiteSpace(entry.Slug))
            {
                entry.Slug = "spt-realism-common-lib";
            }

            return true;
        }

        internal static bool IsFovPackEntry(RequiredModEntry entry)
        {
            if (entry.ForgeModId is 701)
            {
                return true;
            }

            if (EntryGuids(entry).Any(g =>
                    g.Equals("com.fontaine.fovfix", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            var key = $"{entry.Slug} {entry.Name}".ToLowerInvariant();
            return key.Contains("fov-fix") || key.Contains("fovfix");
        }

        internal static bool FovVersionNeedsRealismCommonLib(string? version)
        {
            var v = (version ?? "").Trim();
            return v.Length > 0 && CompareVersionRank(v, "5.0.0") >= 0;
        }

        internal static bool HasEnabledRealismCommonLib(IEnumerable<InstalledModInfo> installed)
        {
            foreach (var m in installed)
            {
                if (!m.IsEnabled)
                {
                    continue;
                }

                if ((m.ForgeGuid ?? "").Equals(
                        RealismCommonLibGuid,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var path = (m.Path ?? "").Replace('\\', '/').ToLowerInvariant();
                if (path.Contains("realismcommonlib") && !path.Contains(".disabled"))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool HasEnabledRealismCommonLib(string sptRoot)
        {
            if (string.IsNullOrWhiteSpace(sptRoot))
            {
                return false;
            }

            var plugins = Path.Combine(sptRoot, "BepInEx", "plugins");
            if (!Directory.Exists(plugins))
            {
                return false;
            }

            foreach (var file in Directory.EnumerateFiles(
                         plugins,
                         "RealismCommonLib.dll",
                         SearchOption.AllDirectories))
            {
                if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                    !file.Contains(".disabled", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// FOV 5.x is installed but RealismCommonLib is not — BepInEx will refuse to load it.
        /// Sidecar `"0"` / FileVersion 1.0.0.0 used to hide a live 5.0.0 DLL.
        internal static bool FovNeedsStandaloneFallback(
            RequiredModEntry entry,
            InstalledModInfo local,
            IEnumerable<InstalledModInfo> installed)
        {
            if (!IsFovPackEntry(entry) || HasEnabledRealismCommonLib(installed))
            {
                return false;
            }

            return FovVersionNeedsRealismCommonLib(local.VersionHint) ||
                   InstalledModsService.DllContainsAscii(local.Path, RealismCommonLibGuid);
        }

        internal static bool ShouldForceFovStandalone(RequiredModEntry entry)
        {
            if (!IsFovPackEntry(entry))
            {
                return false;
            }

            var ver = (entry.Version ?? "").Trim();
            return string.IsNullOrWhiteSpace(ver) ||
                   ver is "0" or "-" ||
                   FovVersionNeedsRealismCommonLib(ver);
        }

        internal static void StampFovStandaloneDownload(RequiredModEntry entry)
        {
            entry.Version = FovStandaloneVersion;
            entry.DownloadUrl = FovStandaloneGitHubZip;
            entry.DownloadKind = "direct";
            entry.ClientFiles = [];
            entry.PluginFiles = [];
            entry.PluginFileSize = null;
        }

        /// Pack may still say 5.0.1 while this client correctly runs standalone 4.1.0.
        internal static bool FovStandaloneVersionSatisfied(
            RequiredModEntry entry,
            InstalledModInfo local,
            IEnumerable<InstalledModInfo> installed)
        {
            if (!IsFovPackEntry(entry) || HasEnabledRealismCommonLib(installed))
            {
                return false;
            }

            var localVersion = (local.VersionHint ?? "").Trim();
            return localVersion.Length > 0 && !FovVersionNeedsRealismCommonLib(localVersion);
        }

        /// K.M.A. - Fika (Forge 3269). Live BepInPlugin is
        /// <c>com.keepmealive.fika</c>; Forge still lists
        /// <c>com.awnova.keepmealive.fika</c>.
        /// </summary>
        internal static bool TryFillKnownKeepMeAlive(RequiredModEntry entry)
        {
            var guid = (entry.Guid ?? "").Trim();
            var slug = (entry.Slug ?? "").Trim();
            var name = (entry.Name ?? "").Trim();
            var key = $"{guid} {slug} {name}".ToLowerInvariant();
            if (key.Contains("bodydrag") || key.Contains("solo"))
            {
                return false;
            }

            var isKma = entry.ForgeModId == 3269
                || guid.Equals("com.awnova.keepmealive.fika", StringComparison.OrdinalIgnoreCase)
                || guid.Equals("com.awnova.keepmealive", StringComparison.OrdinalIgnoreCase)
                || guid.Equals("com.keepmealive.fika", StringComparison.OrdinalIgnoreCase)
                || slug.Equals("kma-fika", StringComparison.OrdinalIgnoreCase)
                || slug.Equals("keepmealive", StringComparison.OrdinalIgnoreCase)
                || key.Contains("keepmealive")
                || key.Contains("keep me alive")
                || (key.Contains("k.m.a") && key.Contains("fika"));
            if (!isKma)
            {
                return false;
            }

            entry.Guid = "com.keepmealive.fika";
            if (entry.ForgeModId is null or <= 0)
            {
                entry.ForgeModId = 3269;
            }

            return true;
        }

        /// <summary>
        /// K.M.A. - BodyDrag (Forge 3308). GUID shares the KeepMeAlive prefix, so
        /// pack rows must not be rewritten to Fika 3269.
        /// </summary>
        internal static bool TryFillKnownKmaBodyDrag(RequiredModEntry entry)
        {
            var guid = (entry.Guid ?? "").Trim();
            var slug = (entry.Slug ?? "").Trim();
            var name = (entry.Name ?? "").Trim();
            var key = $"{guid} {slug} {name}".ToLowerInvariant();
            var isBodyDrag = entry.ForgeModId == 3308
                || guid.Equals("com.keepmealive.bodydrag", StringComparison.OrdinalIgnoreCase)
                || slug.Equals("kma-bodydrag", StringComparison.OrdinalIgnoreCase)
                || slug.Equals("kmabodydrag", StringComparison.OrdinalIgnoreCase)
                || key.Contains("bodydrag");
            if (!isBodyDrag)
            {
                return false;
            }

            entry.Guid = "com.keepmealive.bodydrag";
            if (entry.ForgeModId is null or <= 0)
            {
                entry.ForgeModId = 3308;
            }

            return true;
        }

        /// Project Refresh (Forge 3456) is a 3.5MB shader pack that ships
        /// <c>epic_aio_shaders.bundle</c>. Host packs have been stamped as
        /// Epic's All in One 1263 / 5.0.4, which makes Sync try a ~1.65GB zip.
        /// </summary>
        internal static bool TryFillKnownProjectRefresh(RequiredModEntry entry)
        {
            if (!LooksLikeStandaloneProjectRefresh(entry))
            {
                return false;
            }

            var guid = (entry.Guid ?? "").Trim();
            var mislabeledAio = entry.ForgeModId == 1263
                || guid.Equals("com.epicrangetime.aio", StringComparison.OrdinalIgnoreCase)
                || InstalledModsService.NormalizeModKey(entry.Name).Contains("epicsallinone")
                || InstalledModsService.NormalizeModKey(entry.Slug).Contains("epicsallinone");
            var alreadyCorrect = entry.ForgeModId == 3456
                && guid.Equals("com.epicrangetime.projectrefresh", StringComparison.OrdinalIgnoreCase);
            if (alreadyCorrect && !mislabeledAio)
            {
                return false;
            }

            entry.Guid = "com.epicrangetime.projectrefresh";
            entry.ForgeModId = 3456;
            entry.Name = "Project Refresh";
            if (string.IsNullOrWhiteSpace(entry.Slug)
                || InstalledModsService.NormalizeModKey(entry.Slug).Contains("epicsallinone"))
            {
                entry.Slug = "project-refresh";
            }

            if (mislabeledAio)
            {
                entry.Version = "1.0.0";
            }

            return true;
        }

        internal static bool LooksLikeStandaloneProjectRefresh(RequiredModEntry entry)
        {
            if (entry.ClientFiles is { Count: > 0 } files)
            {
                return files.All(rel =>
                    (rel ?? "").Replace('\\', '/').Contains("projectrefresh", StringComparison.OrdinalIgnoreCase));
            }

            var key = $"{entry.Guid} {entry.Slug} {entry.Name}".ToLowerInvariant();
            return key.Contains("projectrefresh", StringComparison.Ordinal)
                || key.Contains("project-refresh", StringComparison.Ordinal)
                || key.Contains("project refresh", StringComparison.Ordinal);
        }

        /// <summary>
        /// Weekend Drops (Forge 2747) 404s on the Forge API; 1.0.7+ ships on GitHub.
        /// </summary>
        internal static bool TryFillKnownGitHubDownload(RequiredModEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.DownloadUrl) ||
                !TryGetKnownGitHubRepo(entry, out var owner, out var repo))
            {
                return false;
            }

            // Prefer the public asset URL. api.github.com is unauthenticated and
            // often returns 403, which showed up as "GitHub release has no zip".
            var zip = GitHubDirectZipUrl(owner, repo, entry.Version);
            if (!string.IsNullOrWhiteSpace(zip))
            {
                entry.DownloadUrl = zip;
                entry.DownloadKind = "direct";
            }
            else
            {
                entry.DownloadUrl = GitHubReleaseApiUrl(owner, repo, entry.Version);
                entry.DownloadKind = "githubRelease";
            }

            if (string.IsNullOrWhiteSpace(entry.Slug))
            {
                entry.Slug = "weekend-drops";
            }

            if (string.IsNullOrWhiteSpace(entry.Guid))
            {
                entry.Guid = "com.20fpsguy.weekenddrops";
            }

            return true;
        }

        internal static bool IsWeekendDrops(RequiredModEntry entry)
        {
            if (entry.ForgeModId == 2747)
            {
                return true;
            }

            var guid = (entry.Guid ?? "").Trim();
            if (guid.Equals("com.20fpsguy.weekenddrops", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var slug = (entry.Slug ?? "").Trim();
            if (slug.Equals("weekend-drops", StringComparison.OrdinalIgnoreCase) ||
                slug.Equals("weekenddrops", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var name = InstalledModsService.NormalizeModKey(entry.Name);
            return name is "weekenddrops" or "weekenddrop";
        }

        /// Weekend Drops GitHub tags are 1.0.x. FileVersion / foreign Forge ids
        /// (3.0.0, 3.1.0, 1.76) must not become release URLs.
        internal static bool LooksLikeWeekendDropsReleaseTag(string? version)
        {
            var v = (version ?? "").Trim().TrimStart('v', 'V');
            var parts = v.Split('.');
            return parts.Length == 3 &&
                   parts[0] == "1" &&
                   parts[1] == "0" &&
                   uint.TryParse(parts[2], out var n) &&
                   n is > 0 and < 100;
        }

        internal static bool TryGetKnownGitHubRepo(RequiredModEntry entry, out string owner, out string repo)
        {
            if (IsWeekendDrops(entry))
            {
                owner = "diemitze";
                repo = "WeekendDrops";
                return true;
            }

            owner = "";
            repo = "";
            return false;
        }

        internal static string GitHubReleaseApiUrl(string owner, string repo, string? version)
        {
            var ver = (version ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(ver) &&
                !LooksLikePlaceholderVersion(ver) &&
                !(repo.Equals("WeekendDrops", StringComparison.OrdinalIgnoreCase) &&
                  !LooksLikeWeekendDropsReleaseTag(ver)))
            {
                return $"https://api.github.com/repos/{owner}/{repo}/releases/tags/{Uri.EscapeDataString(ver)}";
            }

            return $"https://api.github.com/repos/{owner}/{repo}/releases/latest";
        }

        /// <summary>
        /// WeekendDrops-1.0.7.zip on tag 1.0.7. Skips api.github.com.
        /// </summary>
        internal static string? GitHubDirectZipUrl(string owner, string repo, string? version)
        {
            var ver = (version ?? "").Trim().TrimStart('v', 'V');
            if (string.IsNullOrWhiteSpace(ver) || LooksLikePlaceholderVersion(ver))
            {
                return null;
            }

            if (repo.Equals("WeekendDrops", StringComparison.OrdinalIgnoreCase) &&
                !LooksLikeWeekendDropsReleaseTag(ver))
            {
                return null;
            }

            return $"https://github.com/{owner}/{repo}/releases/download/{ver}/{repo}-{ver}.zip";
        }

        internal static string? GitHubDirectZipUrlFromReleaseApi(string? apiUrl)
        {
            if (!TryParseGitHubReleaseApi(apiUrl, out var owner, out var repo, out var tag) ||
                string.IsNullOrWhiteSpace(tag))
            {
                return null;
            }

            return GitHubDirectZipUrl(owner, repo, tag);
        }

        internal static bool TryParseGitHubReleaseApi(
            string? url,
            out string owner,
            out string repo,
            out string? tag)
        {
            owner = "";
            repo = "";
            tag = null;
            if (!Uri.TryCreate(url?.Trim() ?? "", UriKind.Absolute, out var uri))
            {
                return false;
            }

            var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // api.github.com/repos/{owner}/{repo}/releases/tags/{tag}
            // github.com/{owner}/{repo}/releases/download/{tag}/{file}
            var reposIdx = Array.FindIndex(
                segs,
                s => s.Equals("repos", StringComparison.OrdinalIgnoreCase));
            var ownerIdx = reposIdx >= 0 ? reposIdx + 1 : 0;
            if (ownerIdx + 1 >= segs.Length)
            {
                return false;
            }

            owner = segs[ownerIdx];
            repo = segs[ownerIdx + 1];
            if (string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(repo))
            {
                return false;
            }

            var tagsIdx = Array.FindIndex(
                segs,
                s => s.Equals("tags", StringComparison.OrdinalIgnoreCase));
            if (tagsIdx >= 0 && tagsIdx + 1 < segs.Length)
            {
                tag = Uri.UnescapeDataString(segs[tagsIdx + 1]);
            }

            var downloadIdx = Array.FindIndex(
                segs,
                s => s.Equals("download", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(tag) && downloadIdx >= 0 && downloadIdx + 1 < segs.Length)
            {
                tag = Uri.UnescapeDataString(segs[downloadIdx + 1]);
            }

            return true;
        }

        internal static bool LooksLikeGitHubReleaseApi(string? url)
        {
            if (!Uri.TryCreate(url?.Trim() ?? "", UriKind.Absolute, out var uri) ||
                !uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return uri.AbsolutePath.Contains("/releases/", StringComparison.OrdinalIgnoreCase);
        }

        internal static string? GitHubLatestReleaseApiUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || !LooksLikeGitHubReleaseApi(url))
            {
                return null;
            }

            const string marker = "/releases/";
            var idx = url.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return null;
            }

            var latest = url[..(idx + marker.Length)] + "latest";
            return string.Equals(latest, url.Trim(), StringComparison.OrdinalIgnoreCase)
                ? null
                : latest;
        }

        internal static string? TryZipUrlFromGitHubReleaseJson(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("assets", out var assets) ||
                    assets.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                string? fallback = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameEl)
                        ? nameEl.GetString() ?? ""
                        : "";
                    var url = asset.TryGetProperty("browser_download_url", out var urlEl)
                        ? urlEl.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        continue;
                    }

                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        !name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (name.Contains("source", StringComparison.OrdinalIgnoreCase))
                    {
                        fallback ??= url;
                        continue;
                    }

                    return url;
                }

                return fallback;
            }
            catch
            {
                return null;
            }
        }

        public RequiredModsDiffResult Diff(RequiredModsPack pack, IEnumerable<InstalledModInfo> installedMods)
        {
            var clientMods = installedMods
                .Where(m => m.Kind == InstalledModKind.Client)
                .ToList();

            var items = new List<RequiredModDiffItem>();
            var matchedLocal = new HashSet<InstalledModInfo>();
            var packEntries = CanonicalPackEntries(pack.Mods);
            var packHasRealismLib = packEntries.Any(IsRealismCommonLibPackEntry);

            foreach (var entry in packEntries)
            {
                if (IsSptFikaCorePackEntry(entry))
                {
                    continue;
                }

                TryFillKnownWorkshopDownload(entry);
                TryFillKnownGitHubDownload(entry);
                TryFillPackMirrorDownload(entry);

                var copies = FindAllLocalMatches(entry, clientMods);
                foreach (var copy in copies)
                {
                    matchedLocal.Add(copy);
                }

                var local = FindLocalMatch(entry, clientMods) ?? copies.FirstOrDefault();
                if (local != null)
                {
                    matchedLocal.Add(local);
                }
                // HUD / player-only plugins are `.disabled` on dedicated headless
                // so Fika CRC does not require them of the host client. Player
                // PCs still need those zips (FOV Fix, NVGs, Dynamic Maps, …).
                if (!entry.IsEnabledOnHost && !IsPlayersOnlyPackEntry(entry))
                {
                    local ??= clientMods.FirstOrDefault(m => MatchesDisabledPackEntry(m, entry));
                    foreach (var copy in clientMods.Where(m => MatchesDisabledPackEntry(m, entry)))
                    {
                        matchedLocal.Add(copy);
                    }

                    if (local == null || !local.IsEnabled)
                    {
                        items.Add(new RequiredModDiffItem
                        {
                            Status = RequiredModDiffStatus.Ok,
                            PackEntry = entry,
                            Installed = local,
                            Message = local == null
                                ? $"{entry.DisplayName} — disabled on server (not installed)"
                                : $"{entry.DisplayName} — disabled on server"
                        });
                    }
                    else
                    {
                        items.Add(new RequiredModDiffItem
                        {
                            Status = RequiredModDiffStatus.ShouldDisable,
                            PackEntry = entry,
                            Installed = local,
                            Message = $"{entry.DisplayName} — disabled on server, disable locally"
                        });
                    }

                    continue;
                }

                if (local == null && !entry.CanAutoInstall)
                {
                    items.Add(new RequiredModDiffItem
                    {
                        Status = RequiredModDiffStatus.ManualFix,
                        PackEntry = entry,
                        Message =
                            $"{entry.DisplayName}: missing forgeModId and downloadUrl — cannot auto-download" +
                            (string.IsNullOrWhiteSpace(entry.Guid) ? "." : $" (guid {entry.Guid}).")
                    });
                    continue;
                }
                if (local == null)
                {
                    items.Add(new RequiredModDiffItem
                    {
                        Status = RequiredModDiffStatus.Missing,
                        PackEntry = entry,
                        Message = $"{entry.DisplayName} {entry.Version ?? ""}".Trim() + " — missing"
                    });
                    continue;
                }

                if (!PackPluginDllsPresent(entry, copies))
                {
                    var missing = MissingPackPluginDllNames(entry, copies);
                    items.Add(new RequiredModDiffItem
                    {
                        Status = RequiredModDiffStatus.WrongVersion,
                        PackEntry = entry,
                        Installed = local,
                        Message = $"{entry.DisplayName}: plugin DLL missing ({string.Join(", ", missing)}) — Fika will reject this client"
                    });
                    continue;
                }

                // Host pack SHA256 is the dedicated install (live or post-strip
                // `.dll.disabled`). Fika CRC-checks optional HUD if two clients
                // load it, so players must match those bytes — version strings
                // are not enough (Dynamic Maps 2.0.0 vs 1.3.0 BepInPlugin).
                // FOV 5.x hashes must not overwrite standalone 4.1.0 while
                // RealismCommonLib is still missing (BepInEx will not load 5.x).
                var skipFovHostBytes = IsFovPackEntry(entry) &&
                                       !HasEnabledRealismCommonLib(clientMods);
                if (!skipFovHostBytes &&
                    entry.PluginFileSize is long expectedSize and > 0 &&
                    LocalPrimaryPluginDllLength(entry, copies) is long localSize &&
                    localSize != expectedSize)
                {
                    items.Add(new RequiredModDiffItem
                    {
                        Status = RequiredModDiffStatus.WrongVersion,
                        PackEntry = entry,
                        Installed = local,
                        Message = $"{entry.DisplayName}: plugin file size {localSize} does not match host {expectedSize} — Fika will hash-mismatch"
                    });
                    continue;
                }

                if (!skipFovHostBytes && PluginFilesMismatch(entry, copies) is string mismatch)
                {
                    items.Add(new RequiredModDiffItem
                    {
                        Status = RequiredModDiffStatus.WrongVersion,
                        PackEntry = entry,
                        Installed = local,
                        Message = $"{entry.DisplayName}: {mismatch} — host bytes differ"
                    });
                    continue;
                }

                var localVersion = (local.VersionHint ?? "").Trim();
                if (FovNeedsStandaloneFallback(entry, local, clientMods) &&
                    !packHasRealismLib)
                {
                    items.Add(new RequiredModDiffItem
                    {
                        Status = RequiredModDiffStatus.WrongVersion,
                        PackEntry = entry,
                        Installed = local,
                        Message =
                            $"{entry.DisplayName}: 5.x needs RealismCommonLib (not on this pack). Sync will install 4.1.0"
                    });
                    continue;
                }

                var staleCopies = StaleLocalCopies(entry, local, copies);
                var leftover = staleCopies.Count > 0;
                if ((!IsLocalVersionSatisfied(entry, local) &&
                     !FovStandaloneVersionSatisfied(entry, local, clientMods)) || leftover)
                {
                    var requiredVersion = (entry.Version ?? "").Trim();
                    var message = leftover && IsLocalVersionSatisfied(entry, local)
                        ? $"{entry.DisplayName}: leftover older copy will be removed on sync"
                        : $"{entry.DisplayName}: have {localVersion.IfEmpty("unknown")}, need {requiredVersion}";
                    if (leftover && !IsLocalVersionSatisfied(entry, local))
                    {
                        message += " (leftover copies will be deleted)";
                    }

                    items.Add(new RequiredModDiffItem
                    {
                        Status = RequiredModDiffStatus.WrongVersion,
                        PackEntry = entry,
                        Installed = local,
                        Message = message
                    });
                    continue;
                }

                items.Add(new RequiredModDiffItem
                {
                    Status = RequiredModDiffStatus.Ok,
                    PackEntry = entry,
                    Installed = local,
                    Message = $"{entry.DisplayName} OK" +
                              (string.IsNullOrWhiteSpace(localVersion) ? "" : $" ({localVersion})")
                });
            }

            var fovNeedsRealismLib = InstalledFovRequiresRealismLib(clientMods);
            foreach (var local in clientMods.Where(m => !matchedLocal.Contains(m)))
            {
                if (IsPreservedUnpackedClientMod(local) ||
                    ExtraFolderHoldsMatchedPlugin(local, matchedLocal) ||
                    (fovNeedsRealismLib && IsInstalledRealismCommonLib(local)))
                {
                    continue;
                }

                items.Add(new RequiredModDiffItem
                {
                    Status = RequiredModDiffStatus.Extra,
                    Installed = local,
                    Message = $"{local.DisplayName} — not in the server pack; sync will delete it"
                });
            }

            return new RequiredModsDiffResult
            {
                Pack = pack,
                Items = items
            };
        }

        /// <summary>
        /// Diff messages already start with the mod name. Prefixing again produced
        /// "All Quests Checkmarks: All Quests Checkmarks: plugin file size…".
        /// A successful reinstall that still mismatches is a stale host mirror,
        /// not a locked DLL.
        /// </summary>
        internal static string FormatReinstallStillWrong(
            string displayName,
            string? detailMessage,
            string? retryError,
            bool retrySucceeded)
        {
            var name = string.IsNullOrWhiteSpace(displayName) ? "Mod" : displayName.Trim();
            if (!retrySucceeded && !string.IsNullOrWhiteSpace(retryError))
            {
                var err = retryError.Trim();
                return err.StartsWith(name + ":", StringComparison.Ordinal) ? err : $"{name}: {err}";
            }

            var reason = string.IsNullOrWhiteSpace(detailMessage)
                ? "version still mismatch"
                : detailMessage.Trim();
            if (!reason.StartsWith(name + ":", StringComparison.Ordinal))
            {
                reason = $"{name}: {reason}";
            }

            if (reason.Contains("file size", StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("SHA256", StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("host bytes", StringComparison.OrdinalIgnoreCase))
            {
                return reason +
                       " The host mirror zip does not match the published plugin bytes. Republish the pack from the server manager, then sync again.";
            }

            return reason +
                   " Close the game if it is running, then sync again so leftover DLLs can be deleted.";
        }

        internal static void AddSyncError(List<string> errors, string? line)
        {
            var text = (line ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (errors.Any(existing =>
                    existing.Equals(text, StringComparison.Ordinal) ||
                    existing.Contains(text, StringComparison.Ordinal)))
            {
                return;
            }

            errors.Add(text);
        }

        public async Task<RequiredModsSyncReport> SyncMissingAsync(
            RequiredModsPack pack,
            string sptRoot,
            IProgress<RequiredModsSyncProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var installed = InstalledModsService.ScanInstalledMods(sptRoot);
            var before = Diff(pack, installed);
            var toDisable = before.Items
                .Where(i => i.Status is RequiredModDiffStatus.ShouldDisable)
                .Where(i => i.Installed != null)
                .ToList();
            var toSync = before.Items
                .Where(i => i.Status is RequiredModDiffStatus.Missing or RequiredModDiffStatus.WrongVersion)
                .Where(i => i.PackEntry != null && !LooksLikeDisabledLeftoverPackEntry(i.PackEntry))
                .Select(i => i.PackEntry!)
                .ToList();
            var toRemove = before.Items
                .Where(i => i.Status == RequiredModDiffStatus.Extra)
                .Where(i => i.Installed != null && !IsPreservedUnpackedClientMod(i.Installed))
                .Select(i => i.Installed!)
                .ToList();

            if (toSync.Count == 0 && toDisable.Count == 0 && toRemove.Count == 0)
            {
                return new RequiredModsSyncReport
                {
                    Success = true,
                    Message = before.ManualFixCount > 0
                        ? "Nothing to auto-install. Some mods are missing forgeModId and need a manual fix."
                        : "All required client mods are already installed.",
                    DiffAfter = before
                };
            }

            var errors = new List<string>();
            var installedCount = 0;
            var disabledCount = 0;
            var prunedCount = 0;
            var removedOldCount = 0;
            var skippedServerOnly = 0;
            var failed = 0;
            var workTotal = toDisable.Count + toRemove.Count + toSync.Count;

            for (var i = 0; i < toDisable.Count; i++)
            {
                var item = toDisable[i];
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new RequiredModsSyncProgress
                {
                    Current = i + 1,
                    Total = workTotal,
                    Message = $"Disabling {item.PackEntry?.DisplayName ?? item.Installed!.DisplayName}…"
                });
                try
                {
                    InstalledModsService.SetEnabled(item.Installed!, enabled: false);
                    disabledCount++;
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"{item.PackEntry?.DisplayName ?? item.Installed!.DisplayName}: {ex.Message}");
                }
            }

            for (var i = 0; i < toRemove.Count; i++)
            {
                var extra = toRemove[i];
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new RequiredModsSyncProgress
                {
                    Current = toDisable.Count + i + 1,
                    Total = workTotal,
                    Message = $"Removing {extra.DisplayName} (not in the server pack)…"
                });
                try
                {
                    InstalledModsService.Uninstall(extra);
                    removedOldCount++;
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"{extra.DisplayName}: could not delete old client mod ({ex.Message})");
                }
            }

            if (removedOldCount > 0)
            {
                var afterRemoval = Diff(pack, InstalledModsService.ScanInstalledMods(sptRoot));
                toSync = afterRemoval.Items
                    .Where(i => i.Status is RequiredModDiffStatus.Missing or RequiredModDiffStatus.WrongVersion)
                    .Where(i => i.PackEntry != null && !LooksLikeDisabledLeftoverPackEntry(i.PackEntry))
                    .Select(i => i.PackEntry!)
                    .ToList();
                workTotal = toDisable.Count + toRemove.Count + toSync.Count;
            }

            for (var i = 0; i < toSync.Count; i++)
            {
                var entry = toSync[i];
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new RequiredModsSyncProgress
                {
                    Current = toDisable.Count + toRemove.Count + i + 1,
                    Total = workTotal,
                    Message = $"Syncing {entry.DisplayName} ({toDisable.Count + toRemove.Count + i + 1}/{workTotal})…"
                });

                try
                {
                    var clientMods = InstalledModsService.ScanInstalledMods(sptRoot)
                        .Where(m => m.Kind == InstalledModKind.Client)
                        .ToList();
                    var copies = FindAllLocalMatches(entry, clientMods);
                    var local = FindLocalMatch(entry, clientMods);
                    if (local != null &&
                        IsLocalVersionSatisfied(entry, local) &&
                        StaleLocalCopies(entry, local, copies).Count > 0)
                    {
                        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var copy in copies)
                        {
                            if (SameInstallFamily(copy, local) && IsLocalVersionSatisfied(entry, copy))
                            {
                                foreach (var path in KeepPaths(copy))
                                {
                                    keep.Add(path);
                                }
                            }
                        }

                        prunedCount += RemoveLocalCopies(sptRoot, entry, keep);
                        installedCount++;
                        continue;
                    }

                    // Replace leftover plugins (old folder vs new zip layout) before extract.
                    TryUninstallLocalMatch(sptRoot, entry);
                    var result = await InstallPackEntryAsync(entry, sptRoot, progress, cancellationToken);
                    if (result.SkippedServerOnly)
                    {
                        skippedServerOnly++;
                        errors.Add($"{entry.DisplayName}: server-only package — skipped for client sync.");
                    }
                    else if (result.Success)
                    {
                        PruneAfterPackInstall(sptRoot, entry, result.ExtractedFiles);
                        StampMatchedClientMarkers(
                            sptRoot,
                            entry,
                            forgeMod: null,
                            versionLabel: entry.Version,
                            versionId: null,
                            extractedFiles: result.ExtractedFiles);

                        var midScan = InstalledModsService.ScanInstalledMods(sptRoot);
                        var midDiff = Diff(pack, midScan);
                        var stillWrong = midDiff.Items.Any(item =>
                            ReferenceEquals(item.PackEntry, entry) &&
                            item.Status is RequiredModDiffStatus.Missing or RequiredModDiffStatus.WrongVersion);
                        if (ExtractedPluginsSatisfyDiff(midDiff, entry, result.ExtractedFiles))
                        {
                            stillWrong = false;
                        }

                        if (stillWrong)
                        {
                            TryUninstallLocalMatch(sptRoot, entry);
                            var retry = await InstallPackEntryAsync(entry, sptRoot, progress, cancellationToken);
                            if (retry.Success)
                            {
                                PruneAfterPackInstall(sptRoot, entry, retry.ExtractedFiles);
                                StampMatchedClientMarkers(
                                    sptRoot,
                                    entry,
                                    forgeMod: null,
                                    versionLabel: entry.Version,
                                    versionId: null,
                                    extractedFiles: retry.ExtractedFiles);
                            }

                            midScan = InstalledModsService.ScanInstalledMods(sptRoot);
                            midDiff = Diff(pack, midScan);
                            stillWrong = midDiff.Items.Any(item =>
                                ReferenceEquals(item.PackEntry, entry) &&
                                item.Status is RequiredModDiffStatus.Missing or RequiredModDiffStatus.WrongVersion);
                            if (ExtractedPluginsSatisfyDiff(midDiff, entry, retry.ExtractedFiles))
                            {
                                stillWrong = false;
                            }

                            if (!retry.Success || stillWrong)
                            {
                                failed++;
                                var detail = midDiff.Items.FirstOrDefault(item =>
                                    ReferenceEquals(item.PackEntry, entry) &&
                                    item.Status is RequiredModDiffStatus.Missing or RequiredModDiffStatus.WrongVersion);
                                AddSyncError(
                                    errors,
                                    FormatReinstallStillWrong(
                                        entry.DisplayName,
                                        detail?.Message,
                                        retry.Error,
                                        retry.Success));
                            }
                            else
                            {
                                installedCount++;
                            }
                        }
                        else
                        {
                            installedCount++;
                        }
                    }
                    else
                    {
                        failed++;
                        errors.Add($"{entry.DisplayName}: {result.Error}");
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"{entry.DisplayName}: {ex.Message}");
                }
            }

            var afterInstalled = InstalledModsService.ScanInstalledMods(sptRoot);
            var after = Diff(pack, afterInstalled);
            var success = !after.NeedsSync;

            var parts = new List<string>();
            if (installedCount > 0)
            {
                parts.Add($"Installed/updated {installedCount}");
            }

            if (disabledCount > 0)
            {
                parts.Add($"disabled {disabledCount} on this PC");
            }

            if (prunedCount > 0)
            {
                parts.Add($"removed {prunedCount} leftover cop{(prunedCount == 1 ? "y" : "ies")}");
            }

            if (removedOldCount > 0)
            {
                parts.Add($"deleted {removedOldCount} old client mod{(removedOldCount == 1 ? "" : "s")}");
            }

            if (skippedServerOnly > 0)
            {
                parts.Add($"skipped {skippedServerOnly} server-only");
            }

            if (failed > 0)
            {
                parts.Add($"{failed} failed");
            }

            if (after.NeedsSync)
            {
                parts.Add(
                    $"still missing {after.MissingCount}, wrong version {after.WrongVersionCount}" +
                    (after.ShouldDisableCount > 0 ? $", disable {after.ShouldDisableCount}" : "") +
                    (after.ExtraCount > 0 ? $", {after.ExtraCount} not in pack" : ""));
                foreach (var item in after.Items
                             .Where(i => i.Status is RequiredModDiffStatus.Missing
                                 or RequiredModDiffStatus.WrongVersion
                                 or RequiredModDiffStatus.ShouldDisable
                                 or RequiredModDiffStatus.Extra)
                             .Take(5))
                {
                    AddSyncError(errors, item.Message);
                }
            }
            else if (after.ManualFixCount > 0)
            {
                parts.Add($"{after.ManualFixCount} need manual install");
            }
            else
            {
                parts.Add("client pack ready");
            }

            return new RequiredModsSyncReport
            {
                Success = success,
                Message = string.Join(" · ", parts),
                InstalledCount = installedCount,
                DisabledCount = disabledCount,
                SkippedServerOnlyCount = skippedServerOnly,
                FailedCount = failed,
                Errors = errors,
                DiffAfter = after
            };
        }

        internal static bool DownloadErrorLooksGone(string? error)
        {
            if (string.IsNullOrWhiteSpace(error))
            {
                return false;
            }

            var l = error.ToLowerInvariant();
            return l.Contains("404 (not found)")
                   || l.Contains("410 (gone)")
                   || l.Contains("http 404")
                   || l.Contains("http 410")
                   || l.Contains("status: 404")
                   || l.Contains("status: 410")
                   || l.Contains("status code does not indicate success: 404")
                   || l.Contains("status code does not indicate success: 410")
                   || l.Contains("404 not found")
                   || l.Contains("410 gone")
                   || l.Contains("no published workshop mod")
                   || l.Contains("could not resolve latest hosted")
                   || l.Contains("isn't a supported")
                   || l.Contains("not a supported")
                   || l.Contains(".zip/.7z")
                   || l.Contains("could not determine where to install")
                   || l.Contains("no bepinex/managed client files")
                   || l.Contains("no files were extracted")
                   || l.Contains("archive layout mismatch");
        }

        internal static bool CanResolveForge(RequiredModEntry entry) =>
            entry.ForgeModId is > 0 ||
            !string.IsNullOrWhiteSpace(entry.Slug) ||
            !string.IsNullOrWhiteSpace(entry.Name);

        internal static bool IsKnownWorkshopOnly(RequiredModEntry entry)
        {
            var guid = (entry.Guid ?? "").Trim();
            var slug = (entry.Slug ?? "").Trim();
            var name = (entry.Name ?? "").Trim();
            var key = $"{guid} {slug} {name}".ToLowerInvariant();
            return guid.Equals("com.bblai.battlepass", StringComparison.OrdinalIgnoreCase) ||
                   guid.Equals("com.s8.sptpatchcrc32", StringComparison.OrdinalIgnoreCase) ||
                   slug.Equals("tarkov-battlepass", StringComparison.OrdinalIgnoreCase) ||
                   key.Contains("battlepass") ||
                   key.Contains("patchcrc32") ||
                   key.Contains("crc32-patch");
        }

        internal static bool ShouldFallbackHostedDownloadToForge(RequiredModEntry entry, string? hostedError) =>
            !IsKnownWorkshopOnly(entry) &&
            !IsWeekendDrops(entry) &&
            CanResolveForge(entry) &&
            DownloadErrorLooksGone(hostedError);

        internal static bool KeepExistingHostedInstall(string sptRoot, RequiredModEntry entry)
        {
            try
            {
                var scanned = InstalledModsService.ScanInstalledMods(sptRoot);
                var local = FindLocalMatch(
                    entry,
                    scanned.Where(m => m.Kind == InstalledModKind.Client).ToList());
                if (local == null)
                {
                    return false;
                }

                var required = (entry.Version ?? "").Trim();
                var have = (local.VersionHint ?? "").Trim();
                if (LooksLikePlaceholderVersion(required) || string.IsNullOrWhiteSpace(required))
                {
                    return true;
                }

                if (string.IsNullOrWhiteSpace(have) || LooksLikePlaceholderVersion(have))
                {
                    return false;
                }

                return VersionsEqual(required, have) || CompareVersionRank(have, required) >= 0;
            }
            catch
            {
                return false;
            }
        }

        /// Host plugin size/SHA256 is the Fika join contract. A newer Forge tag
        /// on the pack (1.4.2 while the host DLL is still the previous build)
        /// must not replace that zip.
        internal static bool ExtractedBytesMatchHostIdentity(
            RequiredModEntry entry,
            IReadOnlyList<string> extractedFiles)
        {
            var identities = (entry.PluginFiles ?? [])
                .Where(f => !string.IsNullOrWhiteSpace(f.Path) &&
                            (f.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                             f.Path.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (identities.Count == 0)
            {
                var expected = entry.PluginFileSize ?? 0;
                if (expected <= 0)
                {
                    return false;
                }

                var dll = extractedFiles.FirstOrDefault(p =>
                    p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(p));
                return dll != null && new FileInfo(dll).Length == expected;
            }

            foreach (var file in identities)
            {
                var name = Path.GetFileName((file.Path ?? "").Replace('/', Path.DirectorySeparatorChar));
                var match = extractedFiles.FirstOrDefault(p =>
                    File.Exists(p) &&
                    Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    return false;
                }

                if (file.Size > 0 && new FileInfo(match).Length != file.Size)
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool HostedInstallIsOlderThanPack(
            RequiredModEntry entry,
            IReadOnlyList<string> extractedFiles)
        {
            if (ExtractedBytesMatchHostIdentity(entry, extractedFiles))
            {
                return false;
            }

            var packVersion = (entry.Version ?? "").Trim();
            if (string.IsNullOrWhiteSpace(packVersion) || LooksLikePlaceholderVersion(packVersion))
            {
                return false;
            }

            var extractedVersion = ReadExtractedPluginVersion(entry, extractedFiles);
            if (string.IsNullOrWhiteSpace(extractedVersion) || LooksLikePlaceholderVersion(extractedVersion))
            {
                return false;
            }

            return CompareVersionRank(extractedVersion, packVersion) < 0;
        }

        internal static string? ReadExtractedPluginVersion(
            RequiredModEntry entry,
            IReadOnlyList<string> extractedFiles)
        {
            foreach (var path in extractedFiles)
            {
                if (string.IsNullOrWhiteSpace(path) ||
                    !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!PathStrictlyMatchesPackEntry(path, entry) &&
                    !PathBelongsToPackEntry(path, entry))
                {
                    continue;
                }

                var version = InstalledModsService.TryReadDllVersion(path);
                if (!string.IsNullOrWhiteSpace(version))
                {
                    return version;
                }
            }

            return null;
        }

        private readonly record struct PackInstallResult(
            bool Success,
            bool SkippedServerOnly,
            string Error,
            IReadOnlyList<string> ExtractedFiles)
        {
            public static PackInstallResult Ok(IReadOnlyList<string>? extracted = null) =>
                new(true, false, "", extracted ?? Array.Empty<string>());

            public static PackInstallResult Fail(string error) =>
                new(false, false, error ?? "", Array.Empty<string>());

            public static PackInstallResult SkipServer(string error) =>
                new(false, true, error ?? "", Array.Empty<string>());
        }

        private async Task<PackInstallResult> InstallPackEntryAsync(
            RequiredModEntry entry,
            string sptRoot,
            IProgress<RequiredModsSyncProgress>? progress,
            CancellationToken cancellationToken)
        {
            TryFillKnownGitHubDownload(entry);
            TryFillPackMirrorDownload(entry);

            if (IsAdaptiveTraderPackEntry(entry))
            {
                WriteAdaptiveTraderSafeConfig(sptRoot);
            }

            // Host Combined Start used to zip FOV 5.x (same byte size as 4.1.0).
            // Installing that without RealismCommonLib leaves BepInEx:
            // "missing dependencies: com.fontaine.spt-realism-common-lib".
            if (IsFovPackEntry(entry) && !HasEnabledRealismCommonLib(sptRoot))
            {
                StampFovStandaloneDownload(entry);
                progress?.Report(new RequiredModsSyncProgress
                {
                    Message = $"{entry.DisplayName}: installing standalone {FovStandaloneVersion} (no RealismCommonLib on this pack)…"
                });
            }

            if (!string.IsNullOrWhiteSpace(entry.DownloadUrl))
            {
                PackInstallResult hosted;
                try
                {
                    hosted = await InstallHostedPackEntryAsync(entry, sptRoot, progress, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    hosted = PackInstallResult.Fail(ex.Message);
                }

                if (hosted.Success || hosted.SkippedServerOnly)
                {
                    return hosted;
                }

                if (ShouldFallbackHostedDownloadToForge(entry, hosted.Error))
                {
                    progress?.Report(new RequiredModsSyncProgress
                    {
                        Message = $"{entry.DisplayName}: hosted download is gone — trying Forge…"
                    });
                    var forge = await InstallForgePackEntryAsync(entry, sptRoot, progress, cancellationToken);
                    if (forge.Success || forge.SkippedServerOnly)
                    {
                        return forge;
                    }

                    var github = await TryInstallKnownGitHubAsync(
                        entry, sptRoot, progress, cancellationToken);
                    if (github.Success || github.SkippedServerOnly)
                    {
                        return github;
                    }

                    return PackInstallResult.Fail($"{hosted.Error} Forge fallback: {forge.Error}");
                }

                var githubOnly = await TryInstallKnownGitHubAsync(
                    entry, sptRoot, progress, cancellationToken);
                return githubOnly.Success || githubOnly.SkippedServerOnly
                    ? githubOnly
                    : hosted;
            }

            var forgeOnly = await InstallForgePackEntryAsync(entry, sptRoot, progress, cancellationToken);
            if (forgeOnly.Success || forgeOnly.SkippedServerOnly)
            {
                return forgeOnly;
            }

            var githubFallback = await TryInstallKnownGitHubAsync(
                entry, sptRoot, progress, cancellationToken);
            return githubFallback.Success || githubFallback.SkippedServerOnly
                ? githubFallback
                : forgeOnly;
        }

        private async Task<PackInstallResult> TryInstallKnownGitHubAsync(
            RequiredModEntry entry,
            string sptRoot,
            IProgress<RequiredModsSyncProgress>? progress,
            CancellationToken cancellationToken)
        {
            if (!TryGetKnownGitHubRepo(entry, out var owner, out var repo))
            {
                return PackInstallResult.Fail("");
            }

            var zip = GitHubDirectZipUrl(owner, repo, entry.Version);
            var current = (entry.DownloadUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(zip) ||
                string.Equals(current, zip, StringComparison.OrdinalIgnoreCase))
            {
                zip = GitHubReleaseApiUrl(owner, repo, null);
                if (string.Equals(current, zip, StringComparison.OrdinalIgnoreCase))
                {
                    return PackInstallResult.Fail("");
                }
            }

            progress?.Report(new RequiredModsSyncProgress
            {
                Message = $"{entry.DisplayName}: Forge listing missing — trying GitHub…"
            });

            var previousUrl = entry.DownloadUrl;
            var previousKind = entry.DownloadKind;
            entry.DownloadUrl = zip;
            entry.DownloadKind = LooksLikeGitHubReleaseApi(zip) ? "githubRelease" : "direct";
            try
            {
                return await InstallHostedPackEntryAsync(entry, sptRoot, progress, cancellationToken);
            }
            finally
            {
                entry.DownloadUrl = previousUrl;
                entry.DownloadKind = previousKind;
            }
        }

        private async Task<PackInstallResult> InstallForgePackEntryAsync(
            RequiredModEntry entry,
            string sptRoot,
            IProgress<RequiredModsSyncProgress>? progress,
            CancellationToken cancellationToken)
        {
            var mod = await ResolveModAsync(entry, cancellationToken);
            if (mod == null)
            {
                return PackInstallResult.Fail(
                    entry.ForgeModId is int missingId && missingId > 0
                        ? $"Could not find Forge mod id {missingId} on sp-mod.com."
                        : $"Could not find \"{entry.DisplayName}\" on Forge. Install this client mod manually.");
            }

            var forgeId = mod.Id;

            // Always load the full versions list for installs. GetModAsync's include=versions
            // can be incomplete when `fields` omits version columns, which made exact picks
            // like 1.5.0 / 1.8.0 fail even though Forge has them.
            var versions = await ForgeApiService.Instance.GetModVersionsAsync(
                mod.Id,
                sptVersion: null,
                cancellationToken: cancellationToken);
            if (versions.Count == 0 && mod.Versions is { Count: > 0 })
            {
                versions = mod.Versions;
            }

            var toTry = ForgeVersionsToTry(versions, entry.Version, TryDetectSptVersion(sptRoot));
            if (IsFovPackEntry(entry) && !HasEnabledRealismCommonLib(sptRoot))
            {
                toTry = toTry
                    .Where(v => !FovVersionNeedsRealismCommonLib(v.Version))
                    .ToList();
            }
            if (toTry.Count == 0)
            {
                return PackInstallResult.Fail(
                    string.IsNullOrWhiteSpace(entry.Version)
                        ? "No downloadable version found on Forge."
                        : $"Version {entry.Version} not found on sp-mod.com for mod id {forgeId} " +
                          $"(Forge returned {versions.Count} version(s)).");
            }

            string? lastGone = null;
            foreach (var version in toTry)
            {
                EnsureVersionDownloadLink(mod, version);
                if (string.IsNullOrWhiteSpace(version.Link))
                {
                    continue;
                }

                if (lastGone != null)
                {
                    progress?.Report(new RequiredModsSyncProgress
                    {
                        Message = $"{entry.DisplayName}: {entry.Version} is gone — trying Forge {version.Version}…"
                    });
                }

                ForgeFileTree? tree = null;
                try
                {
                    tree = await ForgeApiService.Instance.GetFileTreeAsync(mod.Id, version.Id, cancellationToken);
                }
                catch
                {
                    tree = null;
                }

                var hasRuntime = Directory.Exists(Path.Combine(sptRoot, "SPT_Runtime"));
                // Don't reject on Forge file-tree alone — the real zip/DLL layout is authoritative.
                if (tree?.Files is { Count: > 0 })
                {
                    var classification = ModPathClassifier.Classify(tree.Files, hasRuntime);
                    if (classification.Kind == ModInstallKind.ServerOnly)
                    {
                        return PackInstallResult.SkipServer("Server-only package");
                    }
                }

                var installProgress = new Progress<ModInstallProgress>(p =>
                {
                    progress?.Report(new RequiredModsSyncProgress
                    {
                        Message = $"{entry.DisplayName}: {p.Message}"
                    });
                });

                var report = await ModInstallService.Instance.InstallAsync(
                    mod,
                    version,
                    sptRoot,
                    tree?.Files,
                    installProgress,
                    cancellationToken,
                    clientPathsOnly: true);

                if (report.Success)
                {
                    // Pack Diff keys off .forge-mod.json sidecars. Always stamp the matched
                    // local plugin(s) to the version we just installed so upgrades can't leave
                    // a stale "have 1.1.0, need 1.6.0" marker on an older DLL name.
                    StampMatchedClientMarkers(sptRoot, entry, mod, version.Version, version.Id);
                    return PackInstallResult.Ok(report.ExtractedFiles);
                }

                if (!DownloadErrorLooksGone(report.Message))
                {
                    return PackInstallResult.Fail(report.Message);
                }

                lastGone = report.Message;
            }

            return PackInstallResult.Fail(
                lastGone ?? $"Version {entry.Version} not found on sp-mod.com for mod id {forgeId}.");
        }

        private async Task<PackInstallResult> InstallHostedPackEntryAsync(
            RequiredModEntry entry,
            string sptRoot,
            IProgress<RequiredModsSyncProgress>? progress,
            CancellationToken cancellationToken)
        {
            progress?.Report(new RequiredModsSyncProgress
            {
                Message = $"{entry.DisplayName}: resolving hosted download…"
            });

            string zipUrl;
            try
            {
                zipUrl = await ResolveHostedDownloadUrlAsync(entry, cancellationToken);
            }
            catch (Exception ex)
            {
                return PackInstallResult.Fail(
                    $"Hosted download failed for {entry.DisplayName}: {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(zipUrl))
            {
                return PackInstallResult.Fail($"Hosted download URL resolved empty for {entry.DisplayName}.");
            }

            var mod = new ForgeModSummary
            {
                Id = entry.ForgeModId is > 0 ? entry.ForgeModId.Value : 0,
                Name = entry.DisplayName,
                Slug = entry.Slug ?? "",
                Guid = entry.Guid
            };
            var version = new ForgeModVersion
            {
                Id = 0,
                Version = string.IsNullOrWhiteSpace(entry.Version) ? "0" : entry.Version!.Trim(),
                Link = zipUrl
            };

            var installProgress = new Progress<ModInstallProgress>(p =>
            {
                progress?.Report(new RequiredModsSyncProgress
                {
                    Message = $"{entry.DisplayName}: {p.Message}"
                });
            });

            var report = await ModInstallService.Instance.InstallAsync(
                mod,
                version,
                sptRoot,
                preferredFileTree: entry.ClientFiles,
                installProgress,
                cancellationToken,
                clientPathsOnly: true);

            if (!report.Success)
            {
                var agentMirror = AgentMirrorFallbackUrl(zipUrl);
                if (!string.IsNullOrWhiteSpace(agentMirror))
                {
                    progress?.Report(new RequiredModsSyncProgress
                    {
                        Message = $"{entry.DisplayName}: SPT HTTPS mirror missing — trying agent…"
                    });
                    version.Link = agentMirror;
                    report = await ModInstallService.Instance.InstallAsync(
                        mod,
                        version,
                        sptRoot,
                        preferredFileTree: entry.ClientFiles,
                        installProgress,
                        cancellationToken,
                        clientPathsOnly: true);
                }
            }

            if (!report.Success && DownloadErrorLooksGone(report.Message))
            {
                foreach (var alt in PackMirrorSlugCandidates(entry))
                {
                    var current = entry.DownloadUrl ?? "";
                    if (current.EndsWith("/" + alt, StringComparison.OrdinalIgnoreCase) ||
                        current.Contains("/mirror/" + alt, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var previousUrl = entry.DownloadUrl;
                    var previousKind = entry.DownloadKind;
                    entry.DownloadUrl = $"/mod-pack/mirror/{alt}";
                    entry.DownloadKind = "direct";
                    try
                    {
                        progress?.Report(new RequiredModsSyncProgress
                        {
                            Message = $"{entry.DisplayName}: trying pack mirror {alt}…"
                        });
                        zipUrl = await ResolveHostedDownloadUrlAsync(entry, cancellationToken);
                        version.Link = zipUrl;
                        report = await ModInstallService.Instance.InstallAsync(
                            mod,
                            version,
                            sptRoot,
                            preferredFileTree: entry.ClientFiles,
                            installProgress,
                            cancellationToken,
                            clientPathsOnly: true);
                        if (report.Success)
                        {
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        report = new ModInstallReport
                        {
                            Success = false,
                            Message = ex.Message
                        };
                    }
                    finally
                    {
                        if (!report.Success)
                        {
                            entry.DownloadUrl = previousUrl;
                            entry.DownloadKind = previousKind;
                        }
                    }
                }
            }

            if (!report.Success)
            {
                if (DownloadErrorLooksGone(report.Message) &&
                    KeepExistingHostedInstall(sptRoot, entry))
                {
                    return PackInstallResult.Ok();
                }

                return PackInstallResult.Fail(report.Message);
            }

            if ((entry.PluginFiles is { Count: > 0 } || entry.PluginFileSize is > 0) &&
                !ExtractedBytesMatchHostIdentity(entry, report.ExtractedFiles))
            {
                return PackInstallResult.Fail(
                    $"{entry.DisplayName}: host mirror bytes do not match the published plugin size. Republish the pack from the server manager, then sync again.");
            }

            if (CanResolveForge(entry) &&
                !IsWeekendDrops(entry) &&
                HostedInstallIsOlderThanPack(entry, report.ExtractedFiles))
            {
                progress?.Report(new RequiredModsSyncProgress
                {
                    Message = $"{entry.DisplayName}: hosted zip is older than pack {entry.Version} — trying Forge…"
                });
                var forge = await InstallForgePackEntryAsync(entry, sptRoot, progress, cancellationToken);
                if (forge.Success || forge.SkippedServerOnly)
                {
                    return forge;
                }

                return PackInstallResult.Fail(
                    $"Hosted download is older than pack {entry.Version}. Forge fallback: {forge.Error}");
            }

            StampMatchedClientMarkers(sptRoot, entry, mod, version.Version, versionId: null);
            return PackInstallResult.Ok(report.ExtractedFiles);
        }

        private async Task<string> ResolveHostedDownloadUrlAsync(
            RequiredModEntry entry,
            CancellationToken cancellationToken)
        {
            var url = entry.DownloadUrl?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new InvalidOperationException("downloadUrl is empty.");
            }

            // Pack-relative mirrors: use the LAN agent (plain HTTP). SPT HTTPS 6969
            // is a self-signed cert and older listeners 404 /mod-pack/mirror/….
            if (url.StartsWith('/'))
            {
                var packUrl = GetConfiguredPackUrl();
                if (string.IsNullOrWhiteSpace(packUrl) ||
                    !Uri.TryCreate(packUrl, UriKind.Absolute, out var packUri))
                {
                    throw new InvalidOperationException(
                        "Relative downloadUrl requires a configured pack URL (server host).");
                }

                // Same host:port as /mod-pack (WAN 6969). 17865 is LAN-only and is
                // a fallback in InstallHostedPackEntryAsync when this HTTPS hop 404s.
                var builder = new UriBuilder(packUri.Scheme, packUri.Host, packUri.Port, url);
                url = builder.Uri.ToString();
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                throw new InvalidOperationException("downloadUrl must be an absolute http(s) URL.");
            }

            var kind = (entry.DownloadKind ?? "").Trim();
            if (LooksLikeGitHubReleaseApi(url) ||
                kind.Equals("githubRelease", StringComparison.OrdinalIgnoreCase))
            {
                return await ResolveGitHubReleaseZipUrlAsync(url, cancellationToken);
            }

            var looksLikeWorkshopApi =
                url.Contains("/api/download/", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("/api/mods/", StringComparison.OrdinalIgnoreCase) ||
                LooksLikeWorkshopModPage(url);
            if (string.IsNullOrWhiteSpace(kind))
            {
                kind = looksLikeWorkshopApi ? "blairsWorkshopJson" : "direct";
            }

            // Packs have stamped `direct` on Blair's JSON APIs. Treat those as a hop
            // or clients save `{"url":"..."}` and report "isn't a supported archive".
            if ((kind.Equals("direct", StringComparison.OrdinalIgnoreCase) ||
                kind.Equals("zip", StringComparison.OrdinalIgnoreCase)) &&
                !looksLikeWorkshopApi)
            {
                return url;
            }

            var modsApi = WorkshopModsApiUrl(entry, url);
            if (!string.IsNullOrWhiteSpace(modsApi))
            {
                var latest = await TryHopWorkshopModsApiAsync(modsApi, cancellationToken);
                if (!string.IsNullOrWhiteSpace(latest))
                {
                    return latest;
                }
            }

            return await HopWorkshopDownloadApiAsync(url, cancellationToken);
        }

        private async Task<string> ResolveGitHubReleaseZipUrlAsync(
            string url,
            CancellationToken cancellationToken)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                (uri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                 uri.AbsolutePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)))
            {
                return url;
            }

            var zip = await TryFetchGitHubReleaseZipAsync(url, cancellationToken);
            if (!string.IsNullOrWhiteSpace(zip))
            {
                return zip;
            }

            var latest = GitHubLatestReleaseApiUrl(url);
            if (!string.IsNullOrWhiteSpace(latest))
            {
                zip = await TryFetchGitHubReleaseZipAsync(latest, cancellationToken);
                if (!string.IsNullOrWhiteSpace(zip))
                {
                    return zip;
                }
            }

            var direct = GitHubDirectZipUrlFromReleaseApi(url);
            if (!string.IsNullOrWhiteSpace(direct))
            {
                return direct;
            }

            throw new InvalidOperationException(
                "GitHub release has no downloadable zip.");
        }

        private async Task<string?> TryFetchGitHubReleaseZipAsync(
            string apiUrl,
            CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return TryZipUrlFromGitHubReleaseJson(json);
        }

        internal static bool LooksLikeWorkshopModPage(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return false;
            }

            var host = uri.Host;
            if (string.IsNullOrWhiteSpace(host) ||
                !host.Contains("blairsworkshop.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var path = uri.AbsolutePath.Trim('/');
            return path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("api/mods/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// `/api/download/{slug}` 404s — slugs are not version ids. Resolve latest via
        /// `/api/mods/{slug}` instead.
        /// </summary>
        internal static string? WorkshopModsApiUrl(RequiredModEntry entry, string downloadUrl)
        {
            if (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri))
            {
                var segs = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length >= 2 &&
                    segs[0].Equals("api", StringComparison.OrdinalIgnoreCase) &&
                    segs[1].Equals("mods", StringComparison.OrdinalIgnoreCase))
                {
                    return downloadUrl;
                }

                if (segs.Length >= 2 && segs[0].Equals("mods", StringComparison.OrdinalIgnoreCase))
                {
                    return $"{uri.GetLeftPart(UriPartial.Authority)}/api/mods/{segs[1]}";
                }

                if (segs.Length >= 3 &&
                    segs[0].Equals("api", StringComparison.OrdinalIgnoreCase) &&
                    segs[1].Equals("download", StringComparison.OrdinalIgnoreCase) &&
                    segs[2].Contains('-'))
                {
                    return $"{uri.GetLeftPart(UriPartial.Authority)}/api/mods/{segs[2]}";
                }
            }

            var slug = (entry.Slug ?? "").Trim();
            if (slug.Equals("tarkov-battlepass", StringComparison.OrdinalIgnoreCase) ||
                (entry.Guid ?? "").Equals("com.bblai.battlepass", StringComparison.OrdinalIgnoreCase))
            {
                slug = "tarkov-battlepass";
            }
            else if ((entry.Guid ?? "").Equals("com.s8.sptpatchcrc32", StringComparison.OrdinalIgnoreCase) ||
                     slug.Contains("crc32", StringComparison.OrdinalIgnoreCase))
            {
                slug = string.IsNullOrWhiteSpace(slug) ? "crc32-patch" : slug;
            }

            if (string.IsNullOrWhiteSpace(slug))
            {
                return null;
            }

            return $"https://blairsworkshop.com/api/mods/{slug}";
        }

        internal static string? TryLatestDownloadUrlFromWorkshopModJson(string json)
        {
            try
            {
                var meta = JsonSerializer.Deserialize<BlairWorkshopModMeta>(json, JsonOptions);
                var hop = meta?.LatestVersion?.DownloadUrl?.Trim();
                return string.IsNullOrWhiteSpace(hop) ? null : hop;
            }
            catch
            {
                return null;
            }
        }

        private async Task<string?> TryHopWorkshopModsApiAsync(string modsApiUrl, CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(modsApiUrl, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var versionDownload = TryLatestDownloadUrlFromWorkshopModJson(json);
            if (string.IsNullOrWhiteSpace(versionDownload))
            {
                return null;
            }

            return await HopWorkshopDownloadApiAsync(versionDownload, cancellationToken);
        }

        private async Task<string> HopWorkshopDownloadApiAsync(string url, CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var payload = await JsonSerializer.DeserializeAsync<BlairWorkshopDownloadResponse>(
                stream,
                JsonOptions,
                cancellationToken);
            if (string.IsNullOrWhiteSpace(payload?.Url))
            {
                throw new InvalidOperationException(
                    "Download API did not return a zip url field.");
            }

            return payload.Url.Trim();
        }

        private sealed class BlairWorkshopDownloadResponse
        {
            public string? Url { get; set; }
            public int? ExpiresIn { get; set; }
        }

        private sealed class BlairWorkshopModMeta
        {
            public string? Slug { get; set; }
            public string? Title { get; set; }
            public BlairWorkshopLatestVersion? LatestVersion { get; set; }
        }

        private sealed class BlairWorkshopLatestVersion
        {
            public string? Id { get; set; }
            public string? Version { get; set; }
            public string? DownloadUrl { get; set; }
        }

        /// <summary>
        /// FOV-style path mismatches: extracted plugins exist but Diff is still
        /// Missing. Do not treat WrongVersion (size/hash) as satisfied —
        /// Forge 3.0.0 CommonLib is 154112 bytes, the host copy is 161792.
        /// </summary>
        internal static bool ExtractedPluginsSatisfyDiff(
            RequiredModsDiffResult? midDiff,
            RequiredModEntry entry,
            IReadOnlyList<string>? extractedFiles)
        {
            if (!ExtractedClientPluginsPresent(extractedFiles) || midDiff == null)
            {
                return false;
            }

            var item = midDiff.Items.FirstOrDefault(i =>
                ReferenceEquals(i.PackEntry, entry) &&
                i.Status is RequiredModDiffStatus.Missing or RequiredModDiffStatus.WrongVersion);
            return item?.Status == RequiredModDiffStatus.Missing;
        }

        internal static bool ExtractedClientPluginsPresent(IReadOnlyList<string>? extractedFiles)
        {
            if (extractedFiles is not { Count: > 0 })
            {
                return false;
            }

            foreach (var path in extractedFiles)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                try
                {
                    var full = Path.GetFullPath(path);
                    if (!File.Exists(full) && !Directory.Exists(full))
                    {
                        continue;
                    }

                    if (full.Replace('\\', '/')
                        .Contains("/BepInEx/plugins", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch
                {
                    // skip
                }
            }

            return false;
        }

        private static void StampMatchedClientMarkers(
            string sptRoot,
            RequiredModEntry entry,
            ForgeModSummary? forgeMod,
            string? versionLabel,
            int? versionId = null,
            IReadOnlyList<string>? extractedFiles = null)
        {
            var versionText = !string.IsNullOrWhiteSpace(versionLabel)
                ? versionLabel!.Trim()
                : (entry.Version ?? "").Trim();
            if (string.IsNullOrWhiteSpace(versionText))
            {
                return;
            }

            var marker = new ForgeModMarker
            {
                ForgeModId = forgeMod?.Id > 0
                    ? forgeMod.Id
                    : entry.ForgeModId ?? 0,
                Guid = !string.IsNullOrWhiteSpace(entry.Guid) ? entry.Guid : forgeMod?.Guid,
                Slug = !string.IsNullOrWhiteSpace(entry.Slug) ? entry.Slug : forgeMod?.Slug,
                Name = !string.IsNullOrWhiteSpace(entry.Name) ? entry.Name : forgeMod?.Name,
                Version = versionText,
                VersionId = versionId,
                InstalledAtUtc = DateTime.UtcNow
            };

            var scanned = InstalledModsService.ScanInstalledMods(sptRoot);
            var clientMods = scanned.Where(m => m.Kind == InstalledModKind.Client).ToList();

            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Only stamp paths that clearly belong to this pack entry (slug/name/clientFiles).
            // PathBelongsToPackEntry used to fall through to `true`, so K.M.A. Sync
            // wrote KeepMeAlive markers onto every plugin folder.
            foreach (var local in clientMods)
            {
                foreach (var path in local.AllPaths)
                {
                    if (PathStrictlyMatchesPackEntry(path, entry))
                    {
                        targets.Add(path);
                    }
                }
            }

            if (extractedFiles is { Count: > 0 })
            {
                foreach (var file in extractedFiles)
                {
                    if (string.IsNullOrWhiteSpace(file))
                    {
                        continue;
                    }

                    try
                    {
                        var full = Path.GetFullPath(file);
                        if (File.Exists(full) || Directory.Exists(full))
                        {
                            targets.Add(full);
                            var dir = Path.GetDirectoryName(full);
                            // BodyDrag extracts into KeepMeAlive/ — never stamp
                            // that folder as BodyDrag or the next sync deletes it.
                            if (!string.IsNullOrWhiteSpace(dir) &&
                                !IsPluginsRoot(sptRoot, dir) &&
                                Directory.Exists(dir) &&
                                PathStrictlyMatchesPackEntry(dir, entry) &&
                                (Directory.Exists(full) ||
                                 !InstalledModsService.IsForeignPluginDllInFolder(dir, full)))
                            {
                                targets.Add(dir);
                            }
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            if (targets.Count == 0 && entry.ClientFiles is { Count: > 0 })
            {
                foreach (var rel in entry.ClientFiles)
                {
                    if (string.IsNullOrWhiteSpace(rel))
                    {
                        continue;
                    }

                    var full = Path.GetFullPath(Path.Combine(
                        sptRoot,
                        rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                    if (File.Exists(full) || Directory.Exists(full))
                    {
                        targets.Add(full);
                    }
                }
            }

            foreach (var path in targets)
            {
                if (IsProtectedCorePluginPath(path))
                {
                    continue;
                }

                try
                {
                    if (Directory.Exists(path))
                    {
                        ForgeModMarker.Write(path, isDirectory: true, marker);
                    }
                    else if (File.Exists(path))
                    {
                        ForgeModMarker.Write(path, isDirectory: false, marker);
                    }
                }
                catch
                {
                    // best-effort
                }
            }
        }

        private static void TryUninstallLocalMatch(string sptRoot, RequiredModEntry entry)
        {
            try
            {
                RemoveLocalCopies(sptRoot, entry, keepPaths: null);
            }
            catch
            {
                // best-effort cleanup before retry install
            }
        }

        internal static IReadOnlyList<string> PackPluginDllFileNames(RequiredModEntry entry)
        {
            if (entry.ClientFiles is not { Count: > 0 })
            {
                return Array.Empty<string>();
            }

            return entry.ClientFiles
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => Path.GetFileName(f.Replace('/', Path.DirectorySeparatorChar)))
                .Where(n => n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static HashSet<string> PresentPluginDllFileNames(IReadOnlyList<InstalledModInfo> copies)
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var copy in copies)
            {
                foreach (var path in copy.AllPaths)
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    if (File.Exists(path))
                    {
                        if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                            path.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase))
                        {
                            present.Add(Path.GetFileName(path.Replace(".disabled", "", StringComparison.OrdinalIgnoreCase)));
                        }

                        continue;
                    }

                    if (!Directory.Exists(path))
                    {
                        continue;
                    }

                    try
                    {
                        foreach (var dll in Directory.EnumerateFiles(path, "*.dll", SearchOption.AllDirectories))
                        {
                            present.Add(Path.GetFileName(dll));
                        }
                    }
                    catch
                    {
                        // best-effort
                    }
                }
            }

            return present;
        }

        internal static bool PluginDllNamesPresent(
            InstalledModInfo mod,
            IReadOnlyList<string> dllNames)
        {
            if (dllNames.Count == 0)
            {
                return false;
            }

            foreach (var path in mod.AllPaths)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (File.Exists(path) &&
                    dllNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!Directory.Exists(path))
                {
                    continue;
                }

                try
                {
                    foreach (var name in dllNames)
                    {
                        var dll = Path.Combine(path, name);
                        if (File.Exists(dll) &&
                            !InstalledModsService.IsForeignPluginDllInFolder(path, dll))
                        {
                            return true;
                        }
                    }
                }
                catch
                {
                    // best-effort
                }
            }

            return false;
        }

        internal static bool PackPluginDllsPresent(
            RequiredModEntry entry,
            IReadOnlyList<InstalledModInfo> copies)
        {
            var required = PackPluginDllFileNames(entry);
            if (required.Count == 0)
            {
                return true;
            }

            var anyOnDisk = copies.SelectMany(c => c.AllPaths)
                .Any(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)));
            if (!anyOnDisk)
            {
                return true;
            }

            var present = PresentPluginDllFileNames(copies);
            return required.All(present.Contains);
        }

        internal static List<string> MissingPackPluginDllNames(
            RequiredModEntry entry,
            IReadOnlyList<InstalledModInfo> copies)
        {
            var present = PresentPluginDllFileNames(copies);
            return PackPluginDllFileNames(entry)
                .Where(n => !present.Contains(n))
                .ToList();
        }

        internal static long? LocalPrimaryPluginDllLength(
            RequiredModEntry entry,
            IReadOnlyList<InstalledModInfo> copies)
        {
            var names = PackPluginDllFileNames(entry);
            if (names.Count == 0)
            {
                return null;
            }

            foreach (var copy in copies)
            {
                foreach (var path in copy.AllPaths)
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    if (File.Exists(path) &&
                        names.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
                    {
                        return new FileInfo(path).Length;
                    }

                    if (!Directory.Exists(path))
                    {
                        continue;
                    }

                    try
                    {
                        foreach (var name in names)
                        {
                            foreach (var dll in Directory.EnumerateFiles(path, name, SearchOption.AllDirectories))
                            {
                                return new FileInfo(dll).Length;
                            }
                        }
                    }
                    catch
                    {
                        // best-effort
                    }
                }
            }

            return null;
        }

        internal static string? PluginFilesMismatch(
            RequiredModEntry entry,
            IReadOnlyList<InstalledModInfo> copies)
        {
            foreach (var file in entry.PluginFiles ?? Enumerable.Empty<PluginFileIdentity>())
            {
                var rel = (file.Path ?? "").Replace('\\', '/');
                if (string.IsNullOrWhiteSpace(rel) ||
                    !(rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                      rel.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var localPath = ResolvePackRelativeFile(copies, rel);
                if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
                {
                    return $"plugin DLL missing ({Path.GetFileName(rel)})";
                }

                var localLen = new FileInfo(localPath).Length;
                if (file.Size > 0 && localLen != file.Size)
                {
                    return $"plugin file size {localLen} does not match host {file.Size}";
                }

                var expected = (file.Sha256 ?? "").Trim();
                if (string.IsNullOrWhiteSpace(expected))
                {
                    continue;
                }

                var actual = Sha256Hex(localPath);
                if (actual == null)
                {
                    continue;
                }

                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    return "plugin SHA256 does not match host";
                }
            }

            return null;
        }

        internal static string? TrySptRootFromInstalled(IEnumerable<InstalledModInfo> copies)
        {
            foreach (var copy in copies)
            {
                foreach (var path in copy.AllPaths.Append(copy.Path))
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    var n = path.Replace('/', Path.DirectorySeparatorChar);
                    var idx = n.IndexOf(
                        $"{Path.DirectorySeparatorChar}BepInEx{Path.DirectorySeparatorChar}",
                        StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                    {
                        return n[..idx];
                    }
                }
            }

            return null;
        }

        internal static string? ResolvePackRelativeFile(
            IReadOnlyList<InstalledModInfo> copies,
            string relativePath)
        {
            var root = TrySptRootFromInstalled(copies);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var full = Path.GetFullPath(Path.Combine(
                    root,
                    relativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(full))
                {
                    return full;
                }
            }

            return FindLocalPluginFile(copies, relativePath);
        }

        internal static string? FindLocalPluginFile(IReadOnlyList<InstalledModInfo> copies, string relativePath)
        {
            var name = Path.GetFileName(relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            foreach (var copy in copies)
            {
                foreach (var path in copy.AllPaths)
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    if (File.Exists(path) &&
                        Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        return path;
                    }

                    if (!Directory.Exists(path))
                    {
                        continue;
                    }

                    try
                    {
                        foreach (var dll in Directory.EnumerateFiles(path, name, SearchOption.AllDirectories))
                        {
                            return dll;
                        }
                    }
                    catch
                    {
                        // best-effort
                    }
                }
            }

            return null;
        }

        internal static string? Sha256Hex(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                var hash = System.Security.Cryptography.SHA256.HashData(stream);
                return Convert.ToHexString(hash).ToLowerInvariant();
            }
            catch
            {
                return null;
            }
        }

        internal static bool IsLocalVersionSatisfied(RequiredModEntry entry, InstalledModInfo local)
        {
            var requiredVersion = (entry.Version ?? "").Trim();
            var localVersion = (local.VersionHint ?? "").Trim();

            // Re-download only when the install is known to be *older* than the pack.
            // Missing sidecars and DLL FileVersion ahead of the Forge tag used to
            // look like WrongVersion forever, so every launcher open re-synced.
            if (string.IsNullOrWhiteSpace(requiredVersion) ||
                LooksLikePlaceholderVersion(requiredVersion) ||
                string.IsNullOrWhiteSpace(localVersion) ||
                LooksLikePlaceholderVersion(localVersion))
            {
                return true;
            }

            // Weekend Drops tags are 1.0.x. A foreign Forge id stamped 3.1.0 on the
            // pack while the client FileVersion reads 3.0.0 — that is not a real upgrade.
            if (IsWeekendDrops(entry) && !LooksLikeWeekendDropsReleaseTag(requiredVersion))
            {
                return true;
            }

            return VersionsEqual(requiredVersion, localVersion) ||
                   CompareVersionRank(localVersion, requiredVersion) >= 0;
        }

        internal static IEnumerable<string> EntryGuids(RequiredModEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.Guid))
            {
                yield return entry.Guid.Trim();
            }

            if (entry.ExtraGuids == null)
            {
                yield break;
            }

            foreach (var guid in entry.ExtraGuids)
            {
                if (!string.IsNullOrWhiteSpace(guid))
                {
                    yield return guid.Trim();
                }
            }
        }

        internal static HashSet<string> KeepPaths(InstalledModInfo local)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in local.AllPaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    keep.Add(Path.GetFullPath(path));
                }
            }

            return keep;
        }

        internal static List<InstalledModInfo> FindAllLocalMatches(
            RequiredModEntry entry,
            IReadOnlyList<InstalledModInfo> clientMods)
        {
            var guids = new HashSet<string>(EntryGuids(entry), StringComparer.OrdinalIgnoreCase);
            var matches = new List<InstalledModInfo>();

            foreach (var mod in clientMods)
            {
                if (mod.Kind != InstalledModKind.Client)
                {
                    continue;
                }

                if (!IsReplaceTarget(mod, entry, guids))
                {
                    continue;
                }

                matches.Add(mod);
            }

            return matches
                .GroupBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        internal static List<InstalledModInfo> StaleLocalCopies(
            RequiredModEntry entry,
            InstalledModInfo primary,
            IReadOnlyList<InstalledModInfo> copies)
        {
            return copies
                .Where(copy =>
                    !string.Equals(copy.Path, primary.Path, StringComparison.OrdinalIgnoreCase) &&
                    (!SameInstallFamily(copy, primary) || !IsLocalVersionSatisfied(entry, copy)))
                .ToList();
        }

        /// <summary>
        /// True when two installs are the same mod layout (folder + files inside, or
        /// companion DLLs sitting together). False for an old folder next to a new one,
        /// or a leftover loose DLL beside a replacement folder.
        /// </summary>
        internal static bool SameInstallFamily(InstalledModInfo a, InstalledModInfo b)
        {
            if (string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (a.IsDirectory && b.AllPaths.Any(p => IsSameOrUnder(p, a.Path)))
            {
                return true;
            }

            if (b.IsDirectory && a.AllPaths.Any(p => IsSameOrUnder(p, b.Path)))
            {
                return true;
            }

            if (!a.IsDirectory && !b.IsDirectory)
            {
                var dirA = Path.GetDirectoryName(a.Path) ?? "";
                var dirB = Path.GetDirectoryName(b.Path) ?? "";
                return string.Equals(dirA, dirB, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        /// <summary>
        /// Paths that should be deleted when replacing this pack mod.
        /// Tighter than <see cref="FindLocalMatch"/>: core GUIDs like com.fika.core
        /// must not delete Fika.Core when CommonLib was mis-tagged.
        /// </summary>
        internal static bool IsReplaceTarget(
            InstalledModInfo mod,
            RequiredModEntry entry,
            HashSet<string>? guids = null)
        {
            if (IsProtectedCorePluginPath(mod.Path) ||
                mod.AllPaths.Any(IsProtectedCorePluginPath))
            {
                return false;
            }

            guids ??= new HashSet<string>(EntryGuids(entry), StringComparer.OrdinalIgnoreCase);

            bool PathOk(string path) =>
                PathBelongsToPackEntry(path, entry) &&
                !IsCoreGuidOnlyCollision(path, entry);

            var anyPathOk = PathOk(mod.Path) || mod.AllPaths.Any(PathOk);
            if (!anyPathOk)
            {
                return false;
            }

            if (mod.AllPaths.Any(p => PathStrictlyMatchesPackEntry(p, entry)) ||
                PathStrictlyMatchesPackEntry(mod.Path, entry))
            {
                return !IsCoreGuidOnlyCollision(mod.Path, entry);
            }

            if (entry.ForgeModId is int id and > 0 && mod.ForgeModId == id)
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(entry.Slug) &&
                string.Equals(mod.ForgeSlug, entry.Slug, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(mod.ForgeGuid) && guids.Contains(mod.ForgeGuid) &&
                entry.ForgeModId is > 0 && mod.ForgeModId == entry.ForgeModId)
            {
                return true;
            }

            return false;
        }

        internal static bool IsCoreGuidOnlyCollision(string path, RequiredModEntry entry)
        {
            var guid = (entry.Guid ?? "").Trim();
            if (!IsCorePluginGuid(guid))
            {
                return false;
            }

            var leaf = PathMatchLeaf(path);
            if (InstalledModsService.IdentityOverlapsPath(leaf, entry.Slug, entry.Name))
            {
                return false;
            }

            if (entry.ClientFiles is { Count: > 0 })
            {
                foreach (var rel in entry.ClientFiles)
                {
                    if (string.IsNullOrWhiteSpace(rel))
                    {
                        continue;
                    }

                    var relLeaf = PathMatchLeaf(rel.Replace('\\', '/'));
                    if (!string.IsNullOrWhiteSpace(relLeaf) &&
                        (leaf == relLeaf || leaf.Contains(relLeaf) || relLeaf.Contains(leaf)))
                    {
                        return false;
                    }
                }
            }

            return InstalledModsService.IdentityOverlapsPath(leaf, guid);
        }

        internal static bool IsCorePluginGuid(string? guid)
        {
            var g = (guid ?? "").Trim().ToLowerInvariant();
            return g is "com.fika.core"
                or "fika.core"
                or "com.fika.dedicated"
                or "com.fika.headless"
                or "com.spt.core"
                or "com.spt.custom"
                or "com.spt.singleplayer"
                or "com.spt.debugging"
                or "com.spt.reflection";
        }

        /// <summary>
        /// Fika/SPT cores must never be pack-sync targets. A host pack row named
        /// "Project Fika" with Fika.Core.dll made launchers reinstall and then
        /// report the DLL missing.
        /// </summary>
        internal static bool IsSptFikaCorePackEntry(RequiredModEntry entry)
        {
            if (IsCorePluginGuid(entry.Guid))
            {
                return true;
            }

            var name = (entry.Name ?? "").Trim().ToLowerInvariant();
            var slug = (entry.Slug ?? "").Trim().ToLowerInvariant();
            static string Compact(string s) =>
                new string(s.Where(char.IsLetterOrDigit).ToArray());
            var nameC = Compact(name);
            var slugC = Compact(slug);
            if (name is "fika" or "project fika"
                || name.StartsWith("project fika", StringComparison.Ordinal)
                || nameC is "projectfika" or "fikacore"
                || slug is "fika" or "project-fika" or "fika-core"
                || slugC is "projectfika" or "fikacore")
            {
                return true;
            }

            foreach (var rel in entry.ClientFiles ?? Enumerable.Empty<string>())
            {
                if (IsFikaOrSptCoreFileName(rel))
                {
                    return true;
                }
            }

            foreach (var file in entry.PluginFiles ?? Enumerable.Empty<PluginFileIdentity>())
            {
                if (IsFikaOrSptCoreFileName(file.Path))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Pack sync must never delete Fika/SPT cores. Companion GUIDs like
        /// <c>com.20fpsguy.LootNet.fika</c> otherwise match a folder named <c>Fika</c>.
        /// </summary>
        internal static bool IsProtectedCorePluginPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var file = Path.GetFileName(
                path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (IsFikaOrSptCoreFileName(file))
            {
                return true;
            }

            var leaf = PathMatchLeaf(path);
            return leaf is "fika"
                or "fikacore"
                or "fikacoop"
                or "fikaserver"
                or "fikadedicated"
                or "fikaheadless"
                or "spt"
                or "sptcore"
                or "sptcustom"
                or "sptsingleplayer"
                or "sptreflection"
                or "configurationmanager";
        }

        /// <summary>
        /// Mods that are not in the server pack get deleted on sync. SPT, Fika,
        /// and BepInEx Configuration Manager stay even when the pack omits them.
        /// </summary>
        internal static bool ExtraFolderHoldsMatchedPlugin(
            InstalledModInfo extra,
            IEnumerable<InstalledModInfo> matched)
        {
            if (!extra.IsDirectory || string.IsNullOrWhiteSpace(extra.Path))
            {
                return false;
            }

            var prefix = extra.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            foreach (var mod in matched)
            {
                if (ReferenceEquals(mod, extra))
                {
                    continue;
                }

                foreach (var path in mod.AllPaths)
                {
                    if (!string.IsNullOrWhiteSpace(path) &&
                        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal static bool IsInstalledRealismCommonLib(InstalledModInfo mod)
        {
            if ((mod.ForgeGuid ?? "").Equals(RealismCommonLibGuid, StringComparison.OrdinalIgnoreCase) ||
                mod.ForgeModId == RealismCommonLibForgeModId)
            {
                return true;
            }

            var path = (mod.Path ?? "").Replace('\\', '/');
            return path.Contains("realismcommon", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool InstalledFovRequiresRealismLib(IEnumerable<InstalledModInfo> installed)
        {
            foreach (var mod in installed)
            {
                if (!mod.IsEnabled)
                {
                    continue;
                }

                var guid = (mod.ForgeGuid ?? "").Trim();
                var leaf = PathMatchLeaf(mod.Path ?? "");
                var isFov = guid.Equals("com.fontaine.fovfix", StringComparison.OrdinalIgnoreCase)
                    || leaf is "fovfix" or "fontainefovfix";
                if (!isFov || LooksLikePlaceholderVersion(mod.VersionHint))
                {
                    continue;
                }

                if (CompareVersionRank(mod.VersionHint ?? "", "5.0.0") >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsPreservedUnpackedClientMod(InstalledModInfo mod)
        {
            var paths = mod.AllPaths.Count > 0
                ? mod.AllPaths
                : new[] { mod.Path };
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (IsProtectedCorePluginPath(path) || PathLivesInPreservedPluginFolder(path))
                {
                    return true;
                }
            }

            var guid = (mod.ForgeGuid ?? "").Trim();
            return guid.StartsWith("com.spt.", StringComparison.OrdinalIgnoreCase)
                || guid.StartsWith("com.fika.", StringComparison.OrdinalIgnoreCase)
                || guid.Equals(
                    "com.bepis.bepinex.configurationmanager",
                    StringComparison.OrdinalIgnoreCase);
        }

        internal static bool PathLivesInPreservedPluginFolder(string path)
        {
            var parts = path.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                if (PathMatchLeaf(parts[i]) is not "plugins" || i + 1 >= parts.Length)
                {
                    continue;
                }

                var child = parts[i + 1];
                var leaf = PathMatchLeaf(child);
                if (leaf is "spt" or "fika" or "configurationmanager")
                {
                    return true;
                }

                if (IsFikaOrSptCoreFileName(child))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsFikaOrSptCoreFileName(string? fileName)
        {
            var name = Path.GetFileName(fileName ?? "");
            if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^".disabled".Length];
            }

            return name.Equals("Fika.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Fika.Core.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Fika.Dedicated.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Fika.Server.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("spt-core.dll", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Last meaningful GUID segment, skipping generic suffixes like fika/kills/core.
        /// </summary>
        internal static string? IdentifyingGuidToken(string? guid)
        {
            if (string.IsNullOrWhiteSpace(guid))
            {
                return null;
            }

            string[] generic =
            [
                "com", "eft", "spt", "mod", "mods", "plugin", "plugins", "client", "server",
                "core", "main", "fika", "kills", "communitytab", "dedicated", "headless"
            ];

            var parts = guid.Split('.', StringSplitOptions.RemoveEmptyEntries);
            for (var i = parts.Length - 1; i >= 0; i--)
            {
                var token = InstalledModsService.NormalizeModKey(parts[i]);
                if (token.Length >= 4 && !generic.Contains(token))
                {
                    return token;
                }
            }

            return null;
        }

        internal static int RemoveLocalCopies(
            string sptRoot,
            RequiredModEntry entry,
            IReadOnlyCollection<string>? keepPaths)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (keepPaths != null)
            {
                foreach (var path in keepPaths)
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    try
                    {
                        keep.Add(Path.GetFullPath(path));
                    }
                    catch
                    {
                        keep.Add(path);
                    }
                }
            }

            var scanned = InstalledModsService.ScanInstalledMods(sptRoot);
            var matches = FindAllLocalMatches(
                entry,
                scanned.Where(m => m.Kind == InstalledModKind.Client).ToList());

            var removed = 0;
            foreach (var match in matches)
            {
                if (ShouldKeepInstall(match, keep))
                {
                    continue;
                }

                try
                {
                    InstalledModsService.Uninstall(match);
                    removed++;
                }
                catch
                {
                    // continue removing other copies
                }
            }

            return removed;
        }

        internal static void PruneAfterPackInstall(
            string sptRoot,
            RequiredModEntry entry,
            IReadOnlyList<string>? extractedFiles)
        {
            try
            {
                if (extractedFiles is { Count: > 0 })
                {
                    PruneUnlistedPluginFiles(sptRoot, entry, extractedFiles);
                    var keep = extractedFiles
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Select(p =>
                        {
                            try
                            {
                                return Path.GetFullPath(p);
                            }
                            catch
                            {
                                return p;
                            }
                        })
                        .ToList();
                    foreach (var file in keep.ToList())
                    {
                        var dir = Path.GetDirectoryName(file);
                        if (!string.IsNullOrWhiteSpace(dir) &&
                            !IsPluginsRoot(sptRoot, dir))
                        {
                            keep.Add(dir);
                        }
                    }

                    RemoveLocalCopies(sptRoot, entry, keep);
                }
                else
                {
                    var local = FindLocalMatch(
                        entry,
                        InstalledModsService.ScanInstalledMods(sptRoot)
                            .Where(m => m.Kind == InstalledModKind.Client)
                            .ToList());
                    if (local != null)
                    {
                        RemoveLocalCopies(sptRoot, entry, KeepPaths(local));
                    }
                }
            }
            catch
            {
                // best-effort
            }
        }

        internal static int PruneUnlistedPluginFiles(
            string sptRoot,
            RequiredModEntry entry,
            IReadOnlyList<string> extractedFiles)
        {
            var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in extractedFiles)
            {
                if (string.IsNullOrWhiteSpace(file))
                {
                    continue;
                }

                try
                {
                    extracted.Add(Path.GetFullPath(file));
                }
                catch
                {
                    extracted.Add(file);
                }
            }

            if (extracted.Count == 0)
            {
                return 0;
            }

            var removed = 0;
            var dirs = extracted
                .Select(f => Path.GetDirectoryName(f))
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                var pluginsRoot = IsPluginsRoot(sptRoot, dir!);
                if (!pluginsRoot && !PathStrictlyMatchesPackEntry(dir!, entry))
                {
                    continue;
                }

                foreach (var dll in SafePluginFilesIn(dir!))
                {
                    string full;
                    try
                    {
                        full = Path.GetFullPath(dll);
                    }
                    catch
                    {
                        full = dll;
                    }

                    if (extracted.Contains(full))
                    {
                        continue;
                    }

                    if (IsProtectedCorePluginPath(full))
                    {
                        continue;
                    }

                    // BodyDrag extracts into KeepMeAlive/; never delete KeepMeAlive.dll.
                    if (InstalledModsService.IsForeignPluginDllInFolder(dir!, full))
                    {
                        continue;
                    }

                    var folderLeaf = PathMatchLeaf(dir!);
                    var dllLeaf = PathMatchLeaf(full);
                    var entryWantsDll =
                        ClientFileLeafMatches(entry, dllLeaf) || GuidTokenAgrees(dllLeaf, entry);
                    if (!string.IsNullOrWhiteSpace(folderLeaf) &&
                        folderLeaf == dllLeaf &&
                        !entryWantsDll)
                    {
                        continue;
                    }

                    if (!pluginsRoot && !PathStrictlyMatchesPackEntry(full, entry) &&
                        !entryWantsDll)
                    {
                        continue;
                    }

                    if (pluginsRoot && !PathStrictlyMatchesPackEntry(full, entry))
                    {
                        continue;
                    }

                    if (pluginsRoot && IsCoreGuidOnlyCollision(full, entry))
                    {
                        continue;
                    }

                    try
                    {
                        InstalledModsService.Uninstall(new InstalledModInfo
                        {
                            DisplayName = entry.DisplayName,
                            Path = full,
                            Kind = InstalledModKind.Client,
                            IsDirectory = false
                        });
                        removed++;
                    }
                    catch
                    {
                        // best-effort
                    }
                }
            }

            return removed;
        }

        private static bool IsPluginsRoot(string sptRoot, string directory)
        {
            try
            {
                var plugins = Path.GetFullPath(Path.Combine(sptRoot, "BepInEx", "plugins"));
                return string.Equals(
                    Path.GetFullPath(directory),
                    plugins,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static IEnumerable<string> SafePluginFilesIn(string directory)
        {
            try
            {
                return Directory.GetFiles(directory)
                    .Where(f =>
                    {
                        var name = Path.GetFileName(f);
                        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                               name.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase);
                    });
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private static bool ShouldKeepInstall(InstalledModInfo match, HashSet<string> keep)
        {
            if (keep.Count == 0)
            {
                return false;
            }

            foreach (var path in match.AllPaths)
            {
                string full;
                try
                {
                    full = Path.GetFullPath(path);
                }
                catch
                {
                    full = path;
                }

                if (keep.Contains(full))
                {
                    return true;
                }

                foreach (var kept in keep)
                {
                    if (IsSameOrUnder(full, kept) || IsSameOrUnder(kept, full))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsSameOrUnder(string path, string root)
        {
            var trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var trimmedPath = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(trimmedPath, trimmedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var prefix = trimmedRoot + Path.DirectorySeparatorChar;
            return (trimmedPath + Path.DirectorySeparatorChar)
                .StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<ForgeModSummary?> ResolveModAsync(
            RequiredModEntry entry,
            CancellationToken cancellationToken)
        {
            foreach (var id in ForgeIdsToTry(entry))
            {
                try
                {
                    return await ForgeApiService.Instance.GetModAsync(id, cancellationToken);
                }
                catch
                {
                    // try search next
                }
            }

            var queries = new List<string>();
            void Offer(string? value)
            {
                var q = (value ?? "").Trim();
                if (q.Length == 0)
                {
                    return;
                }

                if (!queries.Exists(existing => string.Equals(existing, q, StringComparison.OrdinalIgnoreCase)))
                {
                    queries.Add(q);
                }
            }

            Offer(entry.Slug);
            Offer(entry.Name);

            foreach (var query in queries)
            {
                try
                {
                    var page = await ForgeApiService.Instance.SearchModsAsync(
                        query: query,
                        sptVersion: null,
                        page: 1,
                        perPage: 25,
                        cancellationToken: cancellationToken);

                    var match = MatchSearchedMod(entry, page.Mods);
                    if (match != null)
                    {
                        return match;
                    }
                }
                catch
                {
                    // try the next query
                }
            }

            return null;
        }

        internal static IEnumerable<int> ForgeIdsToTry(RequiredModEntry entry)
        {
            if (entry.ForgeModId is int packId and > 0)
            {
                yield return packId;
            }

            var fromPage = TryParseForgeModIdFromPageUrl(entry.PageUrl);
            if (fromPage is int pageId && pageId > 0 && pageId != entry.ForgeModId)
            {
                yield return pageId;
            }
        }

        internal static int? TryParseForgeModIdFromPageUrl(string? pageUrl)
        {
            if (string.IsNullOrWhiteSpace(pageUrl) ||
                !Uri.TryCreate(pageUrl.Trim(), UriKind.Absolute, out var uri))
            {
                return null;
            }

            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i].Equals("mod", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(parts[i + 1], out var id) &&
                    id > 0)
                {
                    return id;
                }
            }

            return null;
        }

        internal static ForgeModSummary? MatchSearchedMod(
            RequiredModEntry entry,
            IEnumerable<ForgeModSummary> mods)
        {
            var slug = (entry.Slug ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(slug))
            {
                var bySlug = mods.FirstOrDefault(m =>
                    string.Equals(m.Slug, slug, StringComparison.OrdinalIgnoreCase));
                if (bySlug != null)
                {
                    return bySlug;
                }
            }

            var nameKey = InstalledModsService.NormalizeModKey(entry.Name);
            if (!string.IsNullOrWhiteSpace(nameKey))
            {
                var byName = mods.FirstOrDefault(m =>
                    InstalledModsService.NormalizeModKey(m.Name) == nameKey);
                if (byName != null)
                {
                    return byName;
                }
            }

            return null;
        }

        private static ForgeModVersion? PickVersion(IReadOnlyList<ForgeModVersion> versions, string? required)
        {
            if (versions.Count == 0)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(required))
            {
                return PickNewestVersion(versions);
            }

            var exact = versions.FirstOrDefault(v =>
                string.Equals(v.Version?.Trim(), required.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return exact;
            }

            var normalizedRequired = NormalizeVersionLabel(required);
            return versions.FirstOrDefault(v =>
                       NormalizeVersionLabel(v.Version) == normalizedRequired);
        }

        private static ForgeModVersion? PickNewestVersion(IReadOnlyList<ForgeModVersion> versions)
        {
            if (versions.Count == 0)
            {
                return null;
            }

            return versions
                .OrderByDescending(v => ParseVersionRank(v.Version))
                .ThenByDescending(v => v.Id)
                .FirstOrDefault();
        }

        /// <summary>
        /// Pack version first, then newer Forge builds — but when the install's SPT version
        /// is known, skip builds tagged for a different minor line (Armory 2.1.1 is ~4.0.13;
        /// SPT 4.1.5 needs 3.0.0 ~4.1.5).
        /// </summary>
        internal static List<ForgeModVersion> ForgeVersionsToTry(
            IReadOnlyList<ForgeModVersion> versions,
            string? required,
            string? installedSpt = null)
        {
            IReadOnlyList<ForgeModVersion> pool = versions;
            if (!string.IsNullOrWhiteSpace(installedSpt))
            {
                var compatible = versions
                    .Where(v => SptConstraintAllows(v.SptVersionConstraint, installedSpt))
                    .ToList();
                if (compatible.Count > 0)
                {
                    pool = compatible;
                }
            }

            var usable = pool
                .Where(v => !LooksLikePlaceholderVersion(v.Version))
                .ToList();
            if (usable.Count > 0)
            {
                pool = usable;
            }

            var packVersion = LooksLikePlaceholderVersion(required) ? null : required;

            var result = new List<ForgeModVersion>();
            var primary = PickVersion(pool, packVersion) ?? PickNewestVersion(pool);
            if (primary == null)
            {
                return result;
            }

            result.Add(primary);
            foreach (var newer in pool
                         .Where(v => v.Id != primary.Id)
                         .Where(v => CompareVersionRank(v.Version ?? "", primary.Version ?? "") > 0)
                         .OrderBy(v => ParseVersionRank(v.Version))
                         .ThenBy(v => v.Id))
            {
                result.Add(newer);
            }

            return result;
        }

        /// <summary>
        /// SPT 4.1.x builds are compatible with each other. A ~4.0.13 / &lt;4.1.0 tag is not.
        /// </summary>
        internal static bool SptConstraintAllows(string? constraint, string? installedSpt)
        {
            if (string.IsNullOrWhiteSpace(installedSpt) || string.IsNullOrWhiteSpace(constraint))
            {
                return true;
            }

            if (!TryParseSptVersion(installedSpt, out var installed))
            {
                return true;
            }

            foreach (var raw in constraint.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!SptConstraintTokenAllows(raw.Trim(), installed))
                {
                    return false;
                }
            }

            return true;
        }

        internal static string? TryDetectSptVersion(string sptRoot)
        {
            if (string.IsNullOrWhiteSpace(sptRoot) || !Directory.Exists(sptRoot))
            {
                return null;
            }

            foreach (var relative in new[]
                     {
                         Path.Combine("SPT_Runtime", "SPT.Launcher.exe"),
                         "SPT.Launcher.exe"
                     })
            {
                var path = Path.Combine(sptRoot, relative);
                if (!File.Exists(path))
                {
                    continue;
                }

                var version = SptDetectionService.Instance.GetSptVersion(path);
                if (!string.IsNullOrWhiteSpace(version) &&
                    !version.Equals("Not detected", StringComparison.OrdinalIgnoreCase) &&
                    !version.StartsWith("Error", StringComparison.OrdinalIgnoreCase))
                {
                    return version;
                }
            }

            return null;
        }

        private static bool SptConstraintTokenAllows(string token, Version installed)
        {
            if (token.StartsWith("~", StringComparison.Ordinal))
            {
                if (!TryParseSptVersion(token[1..], out var tilde))
                {
                    return true;
                }

                return installed.Major == tilde.Major && installed.Minor == tilde.Minor;
            }

            if (token.StartsWith("^", StringComparison.Ordinal))
            {
                if (!TryParseSptVersion(token[1..], out var caret))
                {
                    return true;
                }

                return installed.Major == caret.Major;
            }

            if (token.StartsWith("<=", StringComparison.Ordinal))
            {
                return TryParseSptVersion(token[2..], out var max) && CompareSpt3(installed, max) <= 0;
            }

            if (token.StartsWith(">=", StringComparison.Ordinal))
            {
                return TryParseSptVersion(token[2..], out var min) && CompareSpt3(installed, min) >= 0;
            }

            if (token.StartsWith("<", StringComparison.Ordinal))
            {
                return TryParseSptVersion(token[1..], out var max) && CompareSpt3(installed, max) < 0;
            }

            if (token.StartsWith(">", StringComparison.Ordinal))
            {
                return TryParseSptVersion(token[1..], out var min) && CompareSpt3(installed, min) > 0;
            }

            if (TryParseSptVersion(token, out var exact))
            {
                // Forge authors often tag "4.1.5" without ~. SPT hotfixes (4.1.6)
                // still need that 4.1.x build — same rule as ~4.1.5.
                return installed.Major == exact.Major && installed.Minor == exact.Minor;
            }

            return true;
        }

        private static bool TryParseSptVersion(string? value, out Version version)
        {
            var normalized = VersionStringHelper.Normalize(value ?? "");
            if (Version.TryParse(normalized, out version!))
            {
                return true;
            }

            if (Version.TryParse(normalized + ".0", out version!))
            {
                return true;
            }

            version = new Version(0, 0);
            return false;
        }

        private static int CompareSpt3(Version a, Version b)
        {
            var left = new Version(a.Major, a.Minor, Math.Max(a.Build, 0));
            var right = new Version(b.Major, b.Minor, Math.Max(b.Build, 0));
            return left.CompareTo(right);
        }

        /// <summary>
        /// Some Forge version rows omit `link`; the download route is still predictable.
        /// </summary>
        private static void EnsureVersionDownloadLink(ForgeModSummary mod, ForgeModVersion version)
        {
            if (!string.IsNullOrWhiteSpace(version.Link))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(mod.Slug) || string.IsNullOrWhiteSpace(version.Version))
            {
                return;
            }

            version.Link =
                $"{ForgeApiService.WebsiteBaseUrl}/mod/download/{mod.Id}/{mod.Slug.Trim()}/{version.Version.Trim()}";
        }

        /// Host-disabled pack rows must still find the player's copy by GUID/name
        /// even when clientFiles no longer exist on the dedicated host.
        internal static bool MatchesDisabledPackEntry(InstalledModInfo mod, RequiredModEntry entry)
        {
            if (mod.Kind != InstalledModKind.Client)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(entry.Guid) &&
                string.Equals(mod.ForgeGuid, entry.Guid, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (entry.ForgeModId is int id and > 0 && mod.ForgeModId == id)
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(entry.Slug) &&
                string.Equals(mod.ForgeSlug, entry.Slug, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return InstalledModsService.FolderAgreesWithDistinctiveTokens(
                       Path.GetFileName(mod.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                       entry.Name,
                       entry.Slug)
                   || InstalledModsService.FolderAgreesWithDistinctiveTokens(
                       mod.DisplayName,
                       entry.Name,
                       entry.Slug);
        }

        internal static InstalledModInfo? FindLocalMatch(
            RequiredModEntry entry,
            IReadOnlyList<InstalledModInfo> clientMods)
        {
            var candidates = new List<InstalledModInfo>();

            if (!string.IsNullOrWhiteSpace(entry.Guid))
            {
                candidates.AddRange(clientMods.Where(m =>
                    string.Equals(m.ForgeGuid, entry.Guid, StringComparison.OrdinalIgnoreCase)));
            }

            foreach (var extra in EntryGuids(entry).Skip(string.IsNullOrWhiteSpace(entry.Guid) ? 0 : 1))
            {
                if (IsCorePluginGuid(extra))
                {
                    continue;
                }

                candidates.AddRange(clientMods.Where(m =>
                    string.Equals(m.ForgeGuid, extra, StringComparison.OrdinalIgnoreCase)));
            }

            if (entry.ForgeModId is int id and > 0)
            {
                candidates.AddRange(clientMods.Where(m => m.ForgeModId == id));
            }

            if (!string.IsNullOrWhiteSpace(entry.Slug))
            {
                candidates.AddRange(clientMods.Where(m =>
                    string.Equals(m.ForgeSlug, entry.Slug, StringComparison.OrdinalIgnoreCase)));
            }

            candidates.AddRange(clientMods.Where(m =>
                PathStrictlyMatchesPackEntry(m.Path, entry) ||
                m.AllPaths.Any(p => PathStrictlyMatchesPackEntry(p, entry))));

            // Name matching is a last resort only when the pack entry has no id/guid/slug.
            // Otherwise "LootNET" / "Use Loose Loot" style collisions can pick the wrong mod
            // and stamp the wrong version onto its sidecar.
            var hasStrongId = entry.ForgeModId is > 0 ||
                              !string.IsNullOrWhiteSpace(entry.Guid) ||
                              !string.IsNullOrWhiteSpace(entry.Slug);
            if (!hasStrongId)
            {
                var nameKey = InstalledModsService.NormalizeModKey(entry.Name);
                candidates.AddRange(clientMods.Where(m =>
                {
                    var displayKey = InstalledModsService.NormalizeModKey(m.DisplayName);
                    var folderKey = InstalledModsService.NormalizeModKey(
                        Path.GetFileName(m.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
                    return !string.IsNullOrEmpty(nameKey) && (displayKey == nameKey || folderKey == nameKey);
                }));
            }

            // Drop path mismatches (e.g. Gaylatea-UseLooseLoot.dll wrongly tagged as LootNET).
            // Hosted pack entries (no Forge id) must match strictly — otherwise a bad sidecar
            // GUID on every DLL would make one hosted mod "match" the whole plugins folder.
            var beforePathFilter = candidates
                .GroupBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            // Keep guid/Forge-id hits even when the folder name is generic ("IdMod").
            // Do not use PathBelongsToPackEntry here — its old generic `true`
            // fallback made K.M.A. match every plugin folder.
            candidates = beforePathFilter.Where(m =>
            {
                if (PathStrictlyMatchesPackEntry(m.Path, entry) ||
                    m.AllPaths.Any(p => PathStrictlyMatchesPackEntry(p, entry)))
                {
                    return true;
                }

                // BodyDrag sidecar/GUID on KeepMeAlive/ — Uninstall would
                // delete KeepMeAlive.dll with the folder.
                if (m.IsDirectory &&
                    (ClientFilesAreNestedForeignDll(entry, PathMatchLeaf(m.Path)) ||
                     (!InstalledModsService.FolderAgreesWithDistinctiveTokens(
                          Path.GetFileName(m.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                          entry.Name,
                          entry.Slug) &&
                      !ClientFileLeafMatches(entry, PathMatchLeaf(m.Path)) &&
                      !GuidTokenAgrees(PathMatchLeaf(m.Path), entry))))
                {
                    return false;
                }

                return (entry.ForgeModId is int fid && fid > 0 && m.ForgeModId == fid) ||
                       (!string.IsNullOrWhiteSpace(entry.Guid) &&
                        string.Equals(m.ForgeGuid, entry.Guid, StringComparison.OrdinalIgnoreCase));
            }).ToList();

            // FOV Fix zips as FOVFix.dll; pack slug is fontaines-fov-fix. Trust the
            // BepInPlugin GUID when the path filter would drop a real install.
            if (candidates.Count == 0 &&
                !string.IsNullOrWhiteSpace(entry.Guid) &&
                !IsCorePluginGuid(entry.Guid))
            {
                candidates = beforePathFilter
                    .Where(m =>
                        string.Equals(m.ForgeGuid, entry.Guid, StringComparison.OrdinalIgnoreCase) &&
                        !IsProtectedCorePluginPath(m.Path) &&
                        !m.AllPaths.Any(IsProtectedCorePluginPath) &&
                        !(m.IsDirectory && ClientFilesAreNestedForeignDll(entry, PathMatchLeaf(m.Path))))
                    .ToList();
            }

            // Host/Forge zips may land as a folder Scan sees but slug matching
            // missed (WTT-ClientCommonLib vs wtt-commonlib). DLL names are unique.
            if (candidates.Count == 0)
            {
                var dllNames = PackPluginDllFileNames(entry);
                if (dllNames.Count > 0)
                {
                    candidates = clientMods
                        .Where(m =>
                            !IsProtectedCorePluginPath(m.Path) &&
                            !m.AllPaths.Any(IsProtectedCorePluginPath) &&
                            PluginDllNamesPresent(m, dllNames))
                        .ToList();
                }
            }

            var unique = candidates
                .GroupBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .Where(m => IsSptFikaCorePackEntry(entry) ||
                            (!IsProtectedCorePluginPath(m.Path) &&
                             !m.AllPaths.Any(IsProtectedCorePluginPath)))
                .ToList();
            if (unique.Count == 0)
            {
                return null;
            }

            var required = (entry.Version ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(required))
            {
                var exact = unique.FirstOrDefault(m =>
                    !string.IsNullOrWhiteSpace(m.VersionHint) &&
                    VersionsEqual(required, m.VersionHint!));
                if (exact != null)
                {
                    return exact;
                }
            }

            return unique
                .OrderByDescending(m => ParseVersionRank(m.VersionHint))
                .ThenByDescending(m => m.IsEnabled)
                .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
                .First();
        }

        /// <summary>
        /// Last path segment for pack matching. Do not use GetFileNameWithoutExtension on
        /// plugin folders — <c>com.bblai.battlepass</c> would become <c>com.bblai</c>.
        /// </summary>
        internal static string PathMatchLeaf(string path)
        {
            var name = Path.GetFileName(
                path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
            {
                return "";
            }

            while (true)
            {
                if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                {
                    name = name[..^".disabled".Length];
                    continue;
                }

                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    name = name[..^4];
                    continue;
                }

                break;
            }

            return InstalledModsService.NormalizeModKey(name);
        }

        internal static bool LooksLikeDisabledLeftoverPackEntry(RequiredModEntry entry)
        {
            var slug = entry.Slug ?? "";
            var name = entry.Name ?? "";
            if (slug.Contains("disabled", StringComparison.OrdinalIgnoreCase) ||
                name.Contains(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (entry.ClientFiles == null)
            {
                return false;
            }

            foreach (var rel in entry.ClientFiles)
            {
                if (string.IsNullOrWhiteSpace(rel))
                {
                    continue;
                }

                foreach (var part in rel.Replace('\\', '/').Split('/'))
                {
                    if (part.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase) &&
                        !part.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal static List<RequiredModEntry> CanonicalPackEntries(IEnumerable<RequiredModEntry>? mods)
        {
            var list = mods?.Where(e => e != null).ToList() ?? [];
            var liveGuids = new HashSet<string>(
                list.Where(e => !LooksLikeDisabledLeftoverPackEntry(e) && !string.IsNullOrWhiteSpace(e.Guid))
                    .Select(e => e.Guid!.Trim()),
                StringComparer.OrdinalIgnoreCase);
            var liveForge = new HashSet<int>(
                list.Where(e => !LooksLikeDisabledLeftoverPackEntry(e) && e.ForgeModId is > 0)
                    .Select(e => e.ForgeModId!.Value));

            var kept = new List<RequiredModEntry>();
            var seenGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenForge = new HashSet<int>();
            foreach (var entry in list.OrderBy(e => LooksLikeDisabledLeftoverPackEntry(e) ? 1 : 0))
            {
                if (LooksLikeDisabledLeftoverPackEntry(entry) &&
                    ((entry.Guid is string g && liveGuids.Contains(g)) ||
                     (entry.ForgeModId is int id && id > 0 && liveForge.Contains(id))))
                {
                    continue;
                }

                if (entry.Guid is string guid && !string.IsNullOrWhiteSpace(guid))
                {
                    if (!seenGuids.Add(guid))
                    {
                        continue;
                    }
                }
                else if (entry.ForgeModId is int forgeId and > 0)
                {
                    if (!seenForge.Add(forgeId))
                    {
                        continue;
                    }
                }

                if (entry.ForgeModId is int fid and > 0)
                {
                    seenForge.Add(fid);
                }

                kept.Add(entry);
            }

            return ClampFovToStandaloneWhenLibAbsent(kept);
        }

        /// FOV 5.x hard-requires RealismCommonLib, which Forge does not ship
        /// for SPT 4.1. Do not auto-install that lib — rewrite the pack row to
        /// standalone 4.1.0 so Sync cannot pull host 5.x bytes.
        internal static List<RequiredModEntry> ClampFovToStandaloneWhenLibAbsent(
            List<RequiredModEntry> mods)
        {
            if (mods.Any(e =>
                    IsRealismCommonLibPackEntry(e) &&
                    !LooksLikeDisabledLeftoverPackEntry(e)))
            {
                return mods;
            }

            foreach (var entry in mods.Where(IsFovPackEntry))
            {
                if (ShouldForceFovStandalone(entry))
                {
                    StampFovStandaloneDownload(entry);
                }
            }

            return mods;
        }

        internal static bool GuidTokenAgrees(string leaf, RequiredModEntry entry)
        {
            var token = IdentifyingGuidToken(entry.Guid);
            if (string.IsNullOrWhiteSpace(token) || token.Length < 4 || string.IsNullOrWhiteSpace(leaf))
            {
                return false;
            }

            return leaf == token || leaf.Contains(token) || token.Contains(leaf);
        }

        /// BodyDrag lists <c>KeepMeAlive/KMABodyDrag.dll</c>. That folder is
        /// K.M.A. - Fika, not BodyDrag.
        internal static bool ClientFilesAreNestedForeignDll(RequiredModEntry entry, string folderLeaf)
        {
            if (string.IsNullOrWhiteSpace(folderLeaf) || entry.ClientFiles is not { Count: > 0 })
            {
                return false;
            }

            foreach (var rel in entry.ClientFiles)
            {
                if (string.IsNullOrWhiteSpace(rel))
                {
                    continue;
                }

                var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                var pluginsIdx = Array.FindIndex(
                    parts,
                    p => p.Equals("plugins", StringComparison.OrdinalIgnoreCase));
                if (pluginsIdx < 0 || pluginsIdx + 2 >= parts.Length)
                {
                    continue;
                }

                var pluginFolderName = parts[pluginsIdx + 1];
                if (PathMatchLeaf(pluginFolderName) != folderLeaf)
                {
                    continue;
                }

                var nestedFile = parts[^1];
                if (nestedFile.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                    InstalledModsService.IsForeignPluginDllInFolder(pluginFolderName, nestedFile))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool ClientFileLeafMatches(RequiredModEntry entry, string leaf)
        {
            if (string.IsNullOrWhiteSpace(leaf) || entry.ClientFiles is not { Count: > 0 })
            {
                return false;
            }

            foreach (var rel in entry.ClientFiles)
            {
                if (string.IsNullOrWhiteSpace(rel))
                {
                    continue;
                }

                if (PathMatchLeaf(rel.Replace('\\', '/')) == leaf)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when the install path is allowed to represent this pack entry.
        /// Same as <see cref="PathStrictlyMatchesPackEntry"/> — a generic `true`
        /// fallback used to retag every plugin folder as K.M.A. - Fika.
        /// </summary>
        internal static bool PathBelongsToPackEntry(string path, RequiredModEntry entry) =>
            PathStrictlyMatchesPackEntry(path, entry);

        /// <summary>
        /// Hosted / no-Forge-id installs must only touch paths that clearly match the entry
        /// name, slug, or listed clientFiles — never every DLL under BepInEx/plugins.
        /// </summary>
        internal static bool PathStrictlyMatchesPackEntry(string path, RequiredModEntry entry)
        {
            if (IsProtectedCorePluginPath(path) && !IsSptFikaCorePackEntry(entry))
            {
                return false;
            }

            var normalizedPath = path.Replace('\\', '/');
            var leaf = PathMatchLeaf(path);
            if (string.IsNullOrWhiteSpace(leaf))
            {
                return false;
            }

            var namesAgree = InstalledModsService.FolderAgreesWithDistinctiveTokens(
                leaf, entry.Name, entry.Slug);

            if (!IsCorePluginGuid(entry.Guid) &&
                GuidTokenAgrees(leaf, entry) &&
                !ClientFilesAreNestedForeignDll(entry, leaf))
            {
                return true;
            }

            if (namesAgree &&
                InstalledModsService.IdentityOverlapsPath(leaf, entry.Slug, entry.Name, entry.Guid) &&
                !ClientFilesAreNestedForeignDll(entry, leaf))
            {
                return true;
            }

            if (namesAgree && entry.ExtraGuids is { Count: > 0 })
            {
                foreach (var extra in entry.ExtraGuids)
                {
                    // Use the identifying token (LootNet), not the full GUID.
                    // "...LootNet.fika" contains "fika" and would delete BepInEx/plugins/Fika.
                    var extraToken = IdentifyingGuidToken(extra);
                    if (string.IsNullOrWhiteSpace(extraToken))
                    {
                        continue;
                    }

                    if (InstalledModsService.IdentityOverlapsPath(leaf, extraToken))
                    {
                        return true;
                    }
                }
            }

            if (entry.ClientFiles is { Count: > 0 })
            {
                foreach (var rel in entry.ClientFiles)
                {
                    if (string.IsNullOrWhiteSpace(rel))
                    {
                        continue;
                    }

                    var normRel = rel.Replace('\\', '/').Trim('/');
                    var fullRel = "/" + normRel;
                    if (normalizedPath.EndsWith(fullRel, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    var relLeaf = PathMatchLeaf(normRel);
                    if (!string.IsNullOrWhiteSpace(relLeaf) && leaf == relLeaf)
                    {
                        return true;
                    }

                    // BepInEx/plugins/<folder>/... matches that plugin folder only —
                    // never a short prefix like BepInEx/plugins, and never another
                    // mod's folder that happens to contain this file (KeepMeAlive /
                    // KMABodyDrag.dll).
                    var parts = normRel.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    var pluginsIdx = Array.FindIndex(
                        parts,
                        p => p.Equals("plugins", StringComparison.OrdinalIgnoreCase));
                    if (pluginsIdx >= 0 && pluginsIdx + 1 < parts.Length)
                    {
                        var pluginFolderPart = parts[pluginsIdx + 1];
                        var pluginFolder = PathMatchLeaf(pluginFolderPart);
                        if (string.IsNullOrWhiteSpace(pluginFolder))
                        {
                            pluginFolder = InstalledModsService.NormalizeModKey(pluginFolderPart);
                        }

                        if (!string.IsNullOrWhiteSpace(pluginFolder) &&
                            pluginFolder == leaf &&
                            InstalledModsService.FolderAgreesWithDistinctiveTokens(
                                leaf, entry.Name, entry.Slug))
                        {
                            var nestedFile = parts[^1];
                            if (nestedFile.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                                InstalledModsService.IsForeignPluginDllInFolder(
                                    pluginFolderPart, nestedFile))
                            {
                                continue;
                            }

                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// csproj / BepInPlugin template leftover. Semver treats 1.0.0 as newer than 0.2.3.
        /// </summary>
        internal static bool LooksLikePlaceholderVersion(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return false;
            }

            var n = NormalizeVersionLabel(version);
            var cut = n.IndexOfAny(new[] { '-', '+' });
            if (cut >= 0)
            {
                n = n[..cut];
            }

            return n is "1.0.0" or "1.0.0.0" or "1.0" or "0.1.0" or "0.0.1";
        }

        private static int ParseVersionRank(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return -1;
            }

            var trimmed = NormalizeVersionLabel(version);
            var cut = trimmed.IndexOfAny(new[] { '-', '+' });
            if (cut >= 0)
            {
                trimmed = trimmed[..cut];
            }

            return Version.TryParse(trimmed, out var parsed)
                ? (parsed.Major * 1_000_000) + (parsed.Minor * 1_000) + Math.Max(parsed.Build, 0)
                : 0;
        }

        public static bool VersionsEqual(string a, string b)
        {
            if (string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var na = NormalizeVersionLabel(a);
            var nb = NormalizeVersionLabel(b);
            if (string.Equals(na, nb, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return CompareVersionRank(na, nb) == 0 && ParseVersionRank(na) >= 0;
        }

        /// <summary>Negative if a is older than b. Equal trailing zeros (2.0.1 vs 2.0.1.0).</summary>
        internal static int CompareVersionRank(string a, string b) =>
            ParseVersionRank(a).CompareTo(ParseVersionRank(b));

        private static string NormalizeVersionLabel(string? value)
        {
            var v = (value ?? "").Trim();
            if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                v = v[1..].Trim();
            }

            return v;
        }
    }

    internal static class RequiredModsStringExtensions
    {
        public static string IfEmpty(this string value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
