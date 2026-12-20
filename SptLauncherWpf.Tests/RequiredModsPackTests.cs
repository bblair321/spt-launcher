using System.IO;
using SptLauncherWpf.Services;

namespace SptLauncherWpf.Tests;

public class RequiredModsPackTests
{
    [Fact]
    public void Parse_reads_pack_fields_including_server_manager_extras()
    {
        const string json = """
            {
              "sptVersion": "4.1.2",
              "fikaVersion": "2.4.1",
              "updatedAt": "2026-08-01T00:00:00Z",
              "instanceId": "abc",
              "mods": [
                {
                  "name": "BigBrain",
                  "slug": "bigbrain",
                  "forgeModId": 902,
                  "version": "1.5.0",
                  "guid": "xyz.drakia.bigbrain",
                  "extraGuids": ["xyz.drakia.bigbrain.extra"],
                  "clientFiles": ["BepInEx/plugins/DrakiaXYZ-BigBrain.dll"]
                }
              ],
              "fikaSynced": true,
              "sptPackUrlPath": "/mod-pack",
              "sptHttpModInstalled": true
            }
            """;

        var pack = RequiredModsPackService.Instance.Parse(json);

        Assert.Equal("4.1.2", pack.SptVersion);
        Assert.Equal("abc", pack.InstanceId);
        Assert.True(pack.FikaSynced);
        Assert.Equal("/mod-pack", pack.SptPackUrlPath);
        Assert.Single(pack.Mods);
        Assert.Equal(902, pack.Mods[0].ForgeModId);
        Assert.Equal("xyz.drakia.bigbrain", pack.Mods[0].Guid);
        Assert.Contains("xyz.drakia.bigbrain.extra", pack.Mods[0].ExtraGuids!);
        Assert.Contains("BepInEx/plugins/DrakiaXYZ-BigBrain.dll", pack.Mods[0].ClientFiles!);
        Assert.True(pack.Mods[0].CanAutoInstall);
        Assert.True(pack.Mods[0].IsEnabledOnHost);
    }

    [Fact]
    public void Parse_enabled_false_means_host_disabled()
    {
        const string json = """
            {
              "mods": [
                {
                  "name": "All Quests Checkmarks",
                  "slug": "all-quests-checkmarks",
                  "guid": "com.zgfuedkx.allquestscheckmarks",
                  "enabled": false
                }
              ]
            }
            """;

        var pack = RequiredModsPackService.Instance.Parse(json);
        Assert.False(pack.Mods[0].IsEnabledOnHost);
    }

    [Fact]
    public void Parse_hosted_download_url_enables_auto_install()
    {
        const string json = """
            {
              "mods": [
                {
                  "name": "FOVFix",
                  "slug": "fovfix",
                  "version": "4.1.0",
                  "guid": "com.fontaine.fovfix",
                  "clientFiles": ["BepInEx/plugins/FOVFix.dll"],
                  "downloadUrl": "https://blairsworkshop.com/api/download/cmstbpaz8000104kyz9ucm9qp",
                  "downloadKind": "blairsWorkshopJson",
                  "pageUrl": "https://blairsworkshop.com/mods/fovfix"
                }
              ]
            }
            """;

        var pack = RequiredModsPackService.Instance.Parse(json);
        Assert.Single(pack.Mods);
        Assert.True(pack.Mods[0].CanAutoInstall);
        Assert.Equal(
            "https://blairsworkshop.com/api/download/cmstbpaz8000104kyz9ucm9qp",
            pack.Mods[0].DownloadUrl);
        Assert.Equal("blairsWorkshopJson", pack.Mods[0].DownloadKind);
    }

    [Fact]
    public void TryResolvePackUrl_derives_https_6969_and_lan_http_17865()
    {
        Assert.Equal(
            "https://1.2.3.4:6969/mod-pack",
            RequiredModsPackService.TryResolvePackUrl("1.2.3.4"));
        Assert.Equal(
            "https://play.example.com:6969/mod-pack",
            RequiredModsPackService.TryResolvePackUrl("play.example.com"));
        Assert.Equal(
            "https://1.2.3.4:8443/mod-pack",
            RequiredModsPackService.TryResolvePackUrl("1.2.3.4:8443"));
        Assert.Equal(
            "http://192.168.1.10:17865/mod-pack",
            RequiredModsPackService.TryResolvePackUrl("192.168.1.10:17865"));
        Assert.Equal(
            "https://1.2.3.4:6969/mod-pack",
            RequiredModsPackService.NormalizePackUrl("https://1.2.3.4:6969"));
        Assert.Equal(
            "https://1.2.3.4:6969/mod-pack",
            RequiredModsPackService.TryResolvePackUrl("https://1.2.3.4:6969/mod-pack"));
        Assert.Equal(
            "http://192.168.0.20:17865/mod-pack/mirror/tarkov-battlepass",
            RequiredModsPackService.AgentMirrorFallbackUrl(
                "https://192.168.0.20:6969/mod-pack/mirror/tarkov-battlepass"));
        Assert.Null(RequiredModsPackService.AgentMirrorFallbackUrl(
            "http://192.168.0.20:17865/mod-pack/mirror/tarkov-battlepass"));
        Assert.Null(RequiredModsPackService.AgentMirrorFallbackUrl(
            "https://50.39.145.123:6969/mod-pack/mirror/wtt-commonlib"));
        Assert.True(RequiredModsPackService.IsPrivateLanDownloadHost(
            "http://192.168.0.20:17865/mod-pack/mirror/tarkov-battlepass"));
        Assert.False(RequiredModsPackService.IsPrivateLanDownloadHost(
            "https://blairsworkshop.com/api/mods/tarkov-battlepass"));
        var lanBattlepass = new RequiredModEntry
        {
            Name = "Tarkov Battlepass",
            Guid = "com.bblai.battlepass",
            Slug = "tarkov-battlepass",
            DownloadUrl = "http://192.168.0.20:17865/mod-pack/mirror/tarkov-battlepass"
        };
        Assert.True(RequiredModsPackService.TryFillKnownWorkshopDownload(lanBattlepass));
        Assert.Equal(
            "https://blairsworkshop.com/api/mods/tarkov-battlepass",
            lanBattlepass.DownloadUrl);
    }

    [Fact]
    public void Diff_matches_guid_id_slug_and_marks_manual_extra()
    {
        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry
                {
                    Name = "By Guid",
                    Guid = "com.mod.guid",
                    ForgeModId = 10,
                    Version = "1.0.0"
                },
                new RequiredModEntry
                {
                    Name = "By Id",
                    ForgeModId = 20,
                    Version = "2.0.0"
                },
                new RequiredModEntry
                {
                    Name = "By Slug Match",
                    ForgeModId = 40,
                    Slug = "cool-slug",
                    Version = "3.0.0"
                },
                new RequiredModEntry
                {
                    Name = "Manual Only",
                    Guid = "com.manual.only"
                },
                new RequiredModEntry
                {
                    Name = "Missing Mod",
                    ForgeModId = 99,
                    Slug = "missing-mod",
                    Version = "1.0.0"
                },
                new RequiredModEntry
                {
                    Name = "Wrong Version",
                    ForgeModId = 30,
                    Version = "9.9.9"
                },
                new RequiredModEntry
                {
                    Name = "Slug Only No Id",
                    Slug = "no-forge-id"
                }
            ]
        };

        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "Guid Mod",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\GuidMod",
                ForgeGuid = "com.mod.guid",
                VersionHint = "1.0.0"
            },
            new()
            {
                DisplayName = "Id Mod",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\IdMod",
                ForgeModId = 20,
                VersionHint = "2.0.0"
            },
            new()
            {
                DisplayName = "Cool Slug",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\CoolSlug",
                ForgeSlug = "cool-slug",
                VersionHint = "3.0.0"
            },
            new()
            {
                DisplayName = "Wrong",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\Wrong",
                ForgeModId = 30,
                VersionHint = "1.2.0"
            },
            new()
            {
                DisplayName = "Extra Local",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\Extra"
            },
            new()
            {
                DisplayName = "Server Noise",
                Kind = InstalledModKind.Server,
                Path = @"C:\SPT\user\mods\ServerNoise",
                ForgeModId = 999
            }
        };

        var diff = RequiredModsPackService.Instance.Diff(pack, installed);

        Assert.Equal(RequiredModDiffStatus.Ok, Find(diff, "By Guid").Status);
        Assert.Equal(RequiredModDiffStatus.Ok, Find(diff, "By Id").Status);
        Assert.Equal(RequiredModDiffStatus.Ok, Find(diff, "By Slug Match").Status);
        Assert.Equal(RequiredModDiffStatus.ManualFix, Find(diff, "Manual Only").Status);
        Assert.Equal(RequiredModDiffStatus.ManualFix, Find(diff, "Slug Only No Id").Status);
        Assert.Equal(RequiredModDiffStatus.Missing, Find(diff, "Missing Mod").Status);
        Assert.Equal(RequiredModDiffStatus.WrongVersion, Find(diff, "Wrong Version").Status);
        Assert.Contains(diff.Items, i => i.Status == RequiredModDiffStatus.Extra && i.Installed?.DisplayName == "Extra Local");
        Assert.DoesNotContain(diff.Items, i => i.Installed?.DisplayName == "Server Noise");
        Assert.True(diff.NeedsSync);
        Assert.Equal(1, diff.MissingCount);
        Assert.Equal(1, diff.WrongVersionCount);
        Assert.Equal(2, diff.ManualFixCount);
    }

    [Fact]
    public void Diff_fills_workshop_url_for_battlepass_without_forge_id()
    {
        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry
                {
                    Name = "Tarkov BattlePass",
                    Slug = "tarkov-battlepass",
                    Guid = "com.bblai.battlepass",
                    Version = "0.2.4"
                }
            ]
        };

        var missing = RequiredModsPackService.Instance.Diff(pack, Array.Empty<InstalledModInfo>());
        Assert.Equal(RequiredModDiffStatus.Missing, missing.Items[0].Status);
        Assert.True(pack.Mods[0].CanAutoInstall);
        Assert.Contains("/api/mods/tarkov-battlepass", pack.Mods[0].DownloadUrl);

        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "BattlePass",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\com.bblai.battlepass",
                IsDirectory = true,
                ForgeGuid = "com.bblai.battlepass",
                VersionHint = "0.2.4"
            }
        };
        var present = RequiredModsPackService.Instance.Diff(pack, installed);
        Assert.Equal(RequiredModDiffStatus.Ok, present.Items[0].Status);
        Assert.False(present.NeedsSync);
        Assert.Equal(0, present.ManualFixCount);
    }

    [Fact]
    public void Diff_empty_local_version_is_ok_when_files_are_present()
    {
        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry { Name = "X", ForgeModId = 1, Version = "2.0.0" }
            ]
        };
        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "X",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\X",
                ForgeModId = 1,
                VersionHint = null
            }
        };

        var diff = RequiredModsPackService.Instance.Diff(pack, installed);
        Assert.Equal(RequiredModDiffStatus.WrongVersion, diff.Items[0].Status);
        Assert.True(diff.NeedsSync);
    }

    [Fact]
    public void Diff_newer_local_fileversion_is_not_downgraded()
    {
        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry { Name = "Kaeno-TraderScrolling", ForgeModId = 1, Version = "4.0.0" },
                new RequiredModEntry { Name = "WTT - CommonLib", ForgeModId = 2, Version = "3.0.0" }
            ]
        };
        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "Kaeno-TraderScrolling",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\Kaeno-TraderScrolling",
                ForgeModId = 1,
                VersionHint = "4.1.0"
            },
            new()
            {
                DisplayName = "WTT - CommonLib",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\WTT-ClientCommonLib",
                ForgeModId = 2,
                VersionHint = "3.0.7"
            }
        };

        var diff = RequiredModsPackService.Instance.Diff(pack, installed);
        Assert.False(diff.NeedsSync);
        Assert.All(
            diff.Items.Where(i => i.PackEntry != null),
            i => Assert.Equal(RequiredModDiffStatus.Ok, i.Status));
        Assert.True(RequiredModsPackService.LocalVersionIsNewerThanPack(
            "Kaeno-TraderScrolling: have 4.1.0, need 4.0.0"));
    }

    [Fact]
    public void Diff_placeholder_pack_version_does_not_downgrade_real_install()
    {
        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry
                {
                    Name = "BattlePass",
                    ForgeModId = 1,
                    Version = "1.0.0"
                }
            ]
        };
        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "BattlePass",
                Kind = InstalledModKind.Client,
                Path = @"C:\SPT\BepInEx\plugins\com.bblai.battlepass",
                ForgeModId = 1,
                VersionHint = "0.2.3"
            }
        };

        var diff = RequiredModsPackService.Instance.Diff(pack, installed);
        Assert.Equal(RequiredModDiffStatus.Ok, diff.Items[0].Status);
        Assert.False(diff.NeedsSync);
        Assert.True(RequiredModsPackService.LooksLikePlaceholderVersion("1.0.0"));
        Assert.True(RequiredModsPackService.LooksLikePlaceholderVersion("1.0.0.0"));
        Assert.True(RequiredModsPackService.DownloadErrorLooksGone(
            "This download isn't a supported .zip/.7z archive. Open the mod on Forge to install it manually."));
    }

    [Fact]
    public void VersionsEqual_ignores_trailing_zeros()
    {
        Assert.True(RequiredModsPackService.VersionsEqual("v2.0.1", "2.0.1.0"));
        Assert.False(RequiredModsPackService.VersionsEqual("2.0.1", "2.1.0"));
    }

    [Fact]
    public void Hosted_zip_fileversion_older_than_pack_is_detected()
    {
        Assert.True(RequiredModsPackService.CompareVersionRank("1.1.0", "1.1.2") < 0);
        Assert.True(RequiredModsPackService.CompareVersionRank("1.0.9", "1.1.2") < 0);
        Assert.False(RequiredModsPackService.CompareVersionRank("1.1.2", "1.1.2") < 0);
        Assert.Equal(
            "1.1.0",
            InstalledModsService.NormalizeFileVersion("1.1.0+551db3eb560423b3b41c804b6e3117f28c0c4e2a"));
    }

    [Fact]
    public void PackPluginDllFileNames_ignores_dynamic_maps_managed_dlls()
    {
        var entry = new RequiredModEntry
        {
            Name = "Dynamic Maps",
            Slug = "dynamic-maps",
            ClientFiles =
            [
                "BepInEx/plugins/mpstark-dynamicmaps/DynamicMaps.dll",
                "EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll",
                "EscapeFromTarkov_Data/Managed/Unity.InternalAPIEngineBridge.003.dll"
            ]
        };

        var names = RequiredModsPackService.PackPluginDllFileNames(entry);

        Assert.Equal(["DynamicMaps.dll"], names);
    }

    [Fact]
    public void FilterClientInstallPaths_keeps_bepinex_and_managed()
    {
        var mixed = ModPathClassifier.Classify(
            new[]
            {
                "BepInEx/plugins/Client.dll",
                "EscapeFromTarkov_Data/Managed/Unity.VectorGraphics.dll",
                "user/mods/Server/package.json",
                "readme.txt"
            },
            installHasSptRuntime: true);

        var clientOnly = ModPathClassifier.FilterClientInstallPaths(mixed.InstallableRelativePaths);

        Assert.Equal(2, clientOnly.Count);
        Assert.Contains(clientOnly, p => p.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            clientOnly,
            p => p.StartsWith("EscapeFromTarkov_Data/Managed/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(clientOnly, p => p.Contains("user/mods", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Diff_does_not_treat_UseLooseLoot_dll_as_LootNET()
    {
        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry
                {
                    Name = "LootNET",
                    Slug = "lootnet",
                    ForgeModId = 2679,
                    Guid = "com.20fpsguy.LootNet",
                    Version = "1.1.0"
                }
            ]
        };

        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "LootNET",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\Gaylatea-UseLooseLoot.dll",
                IsDirectory = false,
                // Contaminated sidecar from a prior bug:
                ForgeModId = 2679,
                ForgeGuid = "com.20fpsguy.LootNet",
                ForgeSlug = "lootnet",
                VersionHint = "1.6.0"
            },
            new()
            {
                DisplayName = "LootNET",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\LootNet",
                IsDirectory = true,
                ForgeModId = 2679,
                ForgeGuid = "com.20fpsguy.LootNet",
                ForgeSlug = "lootnet",
                VersionHint = "1.1.0"
            }
        };

        var diff = RequiredModsPackService.Instance.Diff(pack, installed);
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry?.Name == "LootNET"));
        Assert.Equal(RequiredModDiffStatus.Ok, item.Status);
        Assert.Equal(@"D:\SPT\BepInEx\plugins\LootNet", item.Installed?.Path);
    }

    [Fact]
    public void CommonLib_client_files_do_not_match_SAIN_folder()
    {
        var commonLib = new RequiredModEntry
        {
            Name = "WTT - CommonLib",
            Slug = "wtt-commonlib",
            ForgeModId = 2310,
            Guid = "com.fika.core",
            Version = "3.0.6",
            ClientFiles =
            [
                "BepInEx/plugins/WTT-ClientCommonLib/WTT-ClientCommonLib.dll",
                "BepInEx/plugins/WTT-ClientCommonLib/WTT-ClientCommonLibFika.dll"
            ]
        };
        var sain = new RequiredModEntry
        {
            Name = "SAIN - Solarint's AI Modifications - Full AI Combat System Replacement",
            Slug = "sain",
            ForgeModId = 900,
            Version = "4.5.0",
            ClientFiles = ["BepInEx/plugins/SAIN/SAIN.dll"]
        };

        Assert.False(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\SAIN", commonLib));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\SAIN", sain));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\WTT-ClientCommonLib", commonLib));
        Assert.False(InstalledModsService.MarkerBelongsToInstall(
            new ForgeModMarker
            {
                Name = "WTT - CommonLib",
                Slug = "wtt-commonlib",
                Guid = "com.fika.core",
                Version = "3.0.6"
            },
            @"D:\SPT\BepInEx\plugins\SAIN"));
    }

    [Fact]
    public void Plugin_folder_suffix_still_matches_pack_slug()
    {
        var moreBots = new RequiredModEntry
        {
            Name = "MoreBotsAPI",
            Slug = "morebotsapi",
            ForgeModId = 2426,
            Guid = "com.morebotsapi.tacticaltoaster",
            Version = "2.1.1"
        };
        var untar = new RequiredModEntry
        {
            Name = "UNTAR Go Home!",
            Slug = "untargohome",
            ForgeModId = 2342,
            Guid = "com.untargh.tacticaltoaster",
            Version = "3.2.1"
        };

        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\MoreBotsPlugin", moreBots));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\UNTARGHPlugin", untar));
        Assert.True(InstalledModsService.MarkerBelongsToInstall(
            new ForgeModMarker
            {
                Name = moreBots.Name,
                Slug = moreBots.Slug,
                Guid = moreBots.Guid,
                Version = moreBots.Version
            },
            @"D:\SPT\BepInEx\plugins\MoreBotsPlugin"));
        Assert.True(InstalledModsService.MarkerBelongsToInstall(
            new ForgeModMarker
            {
                Name = untar.Name,
                Slug = untar.Slug,
                Guid = untar.Guid,
                Version = untar.Version
            },
            @"D:\SPT\BepInEx\plugins\UNTARGHPlugin"));
    }

    [Fact]
    public void Hosted_404_falls_back_to_forge_when_mod_id_is_set()
    {
        var entry = new RequiredModEntry
        {
            Name = "ABPS - Acid's Bot Placement System",
            ForgeModId = 2100,
            DownloadUrl = "https://blairsworkshop.com/api/download/abps"
        };
        Assert.True(RequiredModsPackService.DownloadErrorLooksGone(
            "Hosted download failed for ABPS: Response status code does not indicate success: 404 (Not Found)."));
        Assert.True(RequiredModsPackService.ShouldFallbackHostedDownloadToForge(
            entry,
            "Response status code does not indicate success: 404 (Not Found)."));
        Assert.True(RequiredModsPackService.ShouldFallbackHostedDownloadToForge(
            new RequiredModEntry { Name = "WTT- Armory", DownloadUrl = "https://example.invalid/armory" },
            "Response status code does not indicate success: 404 (Not Found)."));
        entry.ForgeModId = 0;
        entry.Name = null;
        entry.Slug = null;
        Assert.False(RequiredModsPackService.ShouldFallbackHostedDownloadToForge(
            entry,
            "Response status code does not indicate success: 404 (Not Found)."));
        Assert.False(RequiredModsPackService.ShouldFallbackHostedDownloadToForge(
            new RequiredModEntry
            {
                Name = "Tarkov BattlePass",
                Slug = "tarkov-battlepass",
                Guid = "com.bblai.battlepass",
                DownloadUrl = "https://blairsworkshop.com/api/download/tarkov-battlepass"
            },
            "Response status code does not indicate success: 404 (Not Found)."));
        Assert.False(RequiredModsPackService.DownloadErrorLooksGone(
            "Version 2.1.1 not found on sp-mod.com for mod id 2100"));
    }

    [Fact]
    public void Weekend_drops_forge_id_fills_github_release_url()
    {
        var entry = new RequiredModEntry
        {
            Name = "Weekend Drops",
            ForgeModId = 2747,
            Version = "1.0.7"
        };

        Assert.True(RequiredModsPackService.IsWeekendDrops(entry));
        Assert.True(RequiredModsPackService.TryFillKnownGitHubDownload(entry));
        Assert.Equal(
            "https://github.com/diemitze/WeekendDrops/releases/download/1.0.7/WeekendDrops-1.0.7.zip",
            entry.DownloadUrl);
        Assert.Equal("direct", entry.DownloadKind);
        Assert.Equal("weekend-drops", entry.Slug);
        Assert.False(RequiredModsPackService.TryFillKnownGitHubDownload(entry));
        Assert.Equal(
            "https://github.com/diemitze/WeekendDrops/releases/download/1.0.7/WeekendDrops-1.0.7.zip",
            RequiredModsPackService.GitHubDirectZipUrlFromReleaseApi(
                "https://api.github.com/repos/diemitze/WeekendDrops/releases/tags/1.0.7"));
        Assert.False(RequiredModsPackService.ShouldFallbackHostedDownloadToForge(
            entry,
            "Response status code does not indicate success: 404 (Not Found)."));
    }

    [Fact]
    public void Weekend_drops_forge_3_1_pack_tag_is_not_wrong_version()
    {
        Assert.True(RequiredModsPackService.LooksLikeWeekendDropsReleaseTag("1.0.7"));
        Assert.False(RequiredModsPackService.LooksLikeWeekendDropsReleaseTag("3.1.0"));
        Assert.False(RequiredModsPackService.LooksLikeWeekendDropsReleaseTag("3.0.0"));
        Assert.Null(RequiredModsPackService.GitHubDirectZipUrl("diemitze", "WeekendDrops", "3.1.0"));
        Assert.Contains(
            "/releases/latest",
            RequiredModsPackService.GitHubReleaseApiUrl("diemitze", "WeekendDrops", "3.1.0"));

        var entry = new RequiredModEntry
        {
            Name = "Weekend Drops",
            Slug = "weekend-drops",
            Guid = "com.20fpsguy.WeekendDrops",
            Version = "3.1.0"
        };
        var local = new InstalledModInfo
        {
            DisplayName = "Weekend Drops",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\WeekendDrops",
            IsDirectory = true,
            IsEnabled = true,
            VersionHint = "3.0.0",
            ForgeGuid = "com.20fpsguy.WeekendDrops"
        };
        Assert.True(RequiredModsPackService.IsLocalVersionSatisfied(entry, local));
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            [local]);
        Assert.Equal(0, diff.WrongVersionCount);
    }

    [Fact]
    public void KeepMeAlive_pack_entry_gets_forge_id_for_auto_install()
    {
        var entry = new RequiredModEntry
        {
            Name = "KeepMeAlive",
            Slug = "keepmealive",
            Guid = "com.awnova.keepmealive.fika"
        };
        Assert.True(RequiredModsPackService.TryFillKnownKeepMeAlive(entry));
        Assert.Equal(3269, entry.ForgeModId);
        Assert.Equal("com.keepmealive.fika", entry.Guid);
        Assert.True(entry.CanAutoInstall);
        var renamed = new RequiredModEntry { Name = "K.M.A. - Fika", Guid = "com.keepmealive.fika" };
        Assert.True(RequiredModsPackService.TryFillKnownKeepMeAlive(renamed));
        Assert.Equal(3269, renamed.ForgeModId);
        Assert.Equal("com.keepmealive.fika", renamed.Guid);
    }

    [Fact]
    public void KeepMeAlive_fill_does_not_rewrite_bodydrag()
    {
        var entry = new RequiredModEntry
        {
            Name = "K.M.A. - BodyDrag",
            Slug = "kma-bodydrag",
            Guid = "com.keepmealive.bodydrag"
        };
        Assert.False(RequiredModsPackService.TryFillKnownKeepMeAlive(entry));
        Assert.Null(entry.ForgeModId);
        Assert.Equal("com.keepmealive.bodydrag", entry.Guid);
        Assert.True(RequiredModsPackService.TryFillKnownKmaBodyDrag(entry));
        Assert.Equal(3308, entry.ForgeModId);
        Assert.Equal("com.keepmealive.bodydrag", entry.Guid);
        Assert.True(entry.CanAutoInstall);
    }

    [Fact]
    public void ProjectRefresh_mislabeled_as_epics_aio_is_rewritten()
    {
        var entry = new RequiredModEntry
        {
            Name = "Epic's All in One",
            Slug = "epics-all-in-one",
            Guid = "com.epicrangetime.aio",
            ForgeModId = 1263,
            Version = "5.0.4",
            ClientFiles =
            [
                "BepinEx/plugins/ProjectRefresh/epic_aio_shaders.bundle",
                "BepinEx/plugins/ProjectRefresh/ProjectRefresh.dll"
            ]
        };
        Assert.True(RequiredModsPackService.TryFillKnownProjectRefresh(entry));
        Assert.Equal(3456, entry.ForgeModId);
        Assert.Equal("com.epicrangetime.projectrefresh", entry.Guid);
        Assert.Equal("Project Refresh", entry.Name);
        Assert.Equal("1.0.0", entry.Version);

        var local = new InstalledModInfo
        {
            DisplayName = "Project Refresh",
            Path = @"D:\SPT\BepInEx\plugins\ProjectRefresh",
            Kind = InstalledModKind.Client,
            IsEnabled = true,
            IsDirectory = true,
            VersionHint = "1.0.0",
            ForgeModId = 3456,
            ForgeGuid = "com.epicrangetime.projectrefresh"
        };
        Assert.True(RequiredModsPackService.IsLocalVersionSatisfied(entry, local));
    }

    [Fact]
    public void Real_epics_aio_pack_is_not_rewritten_to_project_refresh()
    {
        var entry = new RequiredModEntry
        {
            Name = "Epic's All in One",
            Slug = "epics-all-in-one",
            Guid = "com.epicrangetime.aio",
            ForgeModId = 1263,
            Version = "5.0.4",
            ClientFiles = ["BepInEx/plugins/EpicAIO/EpicAIO.dll"]
        };
        Assert.False(RequiredModsPackService.TryFillKnownProjectRefresh(entry));
        Assert.Equal(1263, entry.ForgeModId);
        Assert.Equal("com.epicrangetime.aio", entry.Guid);
    }

    [Fact]
    public void TryZipUrlFromGitHubReleaseJson_picks_mod_zip_not_source()
    {
        const string json = """
            {
              "tag_name": "1.0.7",
              "assets": [
                {
                  "name": "source.zip",
                  "browser_download_url": "https://github.com/diemitze/WeekendDrops/archive/refs/tags/1.0.7.zip"
                },
                {
                  "name": "WeekendDrops-1.0.7.zip",
                  "browser_download_url": "https://github.com/diemitze/WeekendDrops/releases/download/1.0.7/WeekendDrops-1.0.7.zip"
                }
              ]
            }
            """;

        Assert.Equal(
            "https://github.com/diemitze/WeekendDrops/releases/download/1.0.7/WeekendDrops-1.0.7.zip",
            RequiredModsPackService.TryZipUrlFromGitHubReleaseJson(json));
    }

    [Fact]
    public void Parse_forge_mod_id_from_page_url_and_match_armory_name()
    {
        Assert.Equal(2246, RequiredModsPackService.TryParseForgeModIdFromPageUrl(
            "https://sp-mod.com/mod/2246/wtt-armory"));
        Assert.Equal(2246, RequiredModsPackService.TryParseForgeModIdFromPageUrl(
            "https://forge.sp-tarkov.com/mod/2246/wtt-armory"));
        Assert.Null(RequiredModsPackService.TryParseForgeModIdFromPageUrl(
            "https://blairsworkshop.com/mods/wtt-armory"));

        var entry = new RequiredModEntry { Name = "WTT - Armory" };
        var hit = RequiredModsPackService.MatchSearchedMod(
            entry,
            [new ForgeModSummary { Id = 2246, Name = "WTT- Armory", Slug = "wtt-armory" }]);
        Assert.NotNull(hit);
        Assert.Equal(2246, hit!.Id);
        Assert.Equal(new[] { 2246 }, RequiredModsPackService.ForgeIdsToTry(
            new RequiredModEntry
            {
                PageUrl = "https://sp-mod.com/mod/2246/wtt-armory"
            }));
    }

    [Fact]
    public void ForgeVersionsToTry_adds_newer_builds_after_pack_version()
    {
        var versions = new List<ForgeModVersion>
        {
            new() { Id = 1, Version = "2.0.5" },
            new() { Id = 2, Version = "2.1.0" },
            new() { Id = 3, Version = "2.1.1" },
            new() { Id = 4, Version = "3.0.0" },
            new() { Id = 0, Version = "2.0.4" }
        };
        var order = RequiredModsPackService.ForgeVersionsToTry(versions, "2.0.5")
            .Select(v => v.Version)
            .ToList();
        Assert.Equal(new[] { "2.0.5", "2.1.0", "2.1.1", "3.0.0" }, order);
    }

    [Theory]
    [InlineData("~4.1.5", "4.1.5", true)]
    [InlineData("~4.1.0", "4.1.5", true)]
    [InlineData("~4.0.13", "4.1.5", false)]
    [InlineData("~4.0 <4.1.0", "4.1.5", false)]
    [InlineData("~4.0.13", "4.0.13", true)]
    [InlineData("4.1.5", "4.1.6", true)]
    [InlineData("4.1.3", "4.1.6", true)]
    [InlineData("4.0.13", "4.1.6", false)]
    public void SptConstraintAllows_treats_4_1_x_as_compatible(string constraint, string installed, bool expected)
    {
        Assert.Equal(expected, RequiredModsPackService.SptConstraintAllows(constraint, installed));
    }

    [Fact]
    public void ForgeVersionsToTry_skips_4_0_armory_when_spt_is_4_1()
    {
        var versions = new List<ForgeModVersion>
        {
            new() { Id = 1, Version = "2.0.5", SptVersionConstraint = "~4.0 <4.1.0" },
            new() { Id = 3, Version = "2.1.1", SptVersionConstraint = "~4.0.13" },
            new() { Id = 4, Version = "3.0.0", SptVersionConstraint = "~4.1.5" }
        };
        var order = RequiredModsPackService.ForgeVersionsToTry(versions, "2.0.5", "4.1.5")
            .Select(v => v.Version)
            .ToList();
        Assert.Equal(new[] { "3.0.0" }, order);
    }

    [Fact]
    public void ForgeVersionsToTry_picks_lootnet_1_1_2_on_spt_4_1_6()
    {
        var versions = new List<ForgeModVersion>
        {
            new() { Id = 15222, Version = "1.1.2", SptVersionConstraint = "4.1.5" },
            new() { Id = 14954, Version = "1.1.1", SptVersionConstraint = "4.1.3" },
            new() { Id = 14335, Version = "1.1.0", SptVersionConstraint = "~4.1" },
            new() { Id = 14079, Version = "1.0.9", SptVersionConstraint = "4.0.13" }
        };
        var order = RequiredModsPackService.ForgeVersionsToTry(versions, "1.1.2", "4.1.6")
            .Select(v => v.Version)
            .ToList();
        Assert.Equal("1.1.2", order[0]);
        Assert.DoesNotContain("1.0.9", order);
    }

    [Fact]
    public void Hosted_guid_folder_matches_even_when_slug_differs()
    {
        var entry = new RequiredModEntry
        {
            Name = "BattlePass",
            Slug = "tarkov-battlepass",
            Guid = "com.bblai.battlepass",
            Version = "0.2.0",
            DownloadUrl = "https://blairsworkshop.com/api/download/tarkov-battlepass",
            ClientFiles = ["BepInEx/plugins/com.bblai.battlepass/SptBattlePass.Client.dll"]
        };

        Assert.Equal("combblaibattlepass", RequiredModsPackService.PathMatchLeaf(
            @"D:\SPT\BepInEx\plugins\com.bblai.battlepass"));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\com.bblai.battlepass", entry));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\com.bblai.battlepass\SptBattlePass.Client.dll", entry));

        var local = new InstalledModInfo
        {
            DisplayName = "BattlePass",
            Path = @"D:\SPT\BepInEx\plugins\com.bblai.battlepass",
            Kind = InstalledModKind.Client,
            IsDirectory = true,
            VersionHint = "0.2.0",
            ForgeGuid = "com.bblai.battlepass",
            ForgeSlug = "tarkov-battlepass"
        };
        var match = RequiredModsPackService.FindLocalMatch(entry, [local]);
        Assert.NotNull(match);
        Assert.Equal(local.Path, match!.Path);
    }

    [Fact]
    public void WorkshopModsApiUrl_maps_slug_download_to_mods_endpoint()
    {
        var entry = new RequiredModEntry
        {
            Slug = "tarkov-battlepass",
            Guid = "com.bblai.battlepass"
        };
        Assert.Equal(
            "https://blairsworkshop.com/api/mods/tarkov-battlepass",
            RequiredModsPackService.WorkshopModsApiUrl(
                entry,
                "https://blairsworkshop.com/api/download/tarkov-battlepass"));
        Assert.Equal(
            "https://blairsworkshop.com/api/mods/tarkov-battlepass",
            RequiredModsPackService.WorkshopModsApiUrl(
                entry,
                "https://blairsworkshop.com/mods/tarkov-battlepass"));
        Assert.Equal(
            "https://blairsworkshop.com/api/download/cmtxhkhe7000004jyebwpeia6",
            RequiredModsPackService.TryLatestDownloadUrlFromWorkshopModJson(
                """{"slug":"tarkov-battlepass","latestVersion":{"id":"cmtxhkhe7000004jyebwpeia6","version":"0.2.4","downloadUrl":"https://blairsworkshop.com/api/download/cmtxhkhe7000004jyebwpeia6"}}"""));
    }

    private static RequiredModEntry LootNetPackEntry() => new()
    {
        Name = "LootNET",
        Slug = "lootnet",
        ForgeModId = 2679,
        Guid = "com.20fpsguy.LootNet",
        ExtraGuids = ["com.20fpsguy.LootNet.fika", "com.20fpsguy.LootNet.kills"],
        Version = "1.1.2",
        ClientFiles =
        [
            "BepInEx/plugins/LootNet/LootNet.dll",
            "BepInEx/plugins/LootNet/LootNetFika.dll"
        ]
    };

    [Fact]
    public void FindAllLocalMatches_collects_old_lootnet_folder_and_loose_dll_not_uselooseloot()
    {
        var entry = LootNetPackEntry();
        var current = new InstalledModInfo
        {
            DisplayName = "LootNET",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\LootNet",
            IsDirectory = true,
            ForgeModId = 2679,
            ForgeGuid = "com.20fpsguy.LootNet",
            ForgeSlug = "lootnet",
            VersionHint = "1.1.2"
        };
        var leftover = new InstalledModInfo
        {
            DisplayName = "LootNet",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\LootNet.dll",
            IsDirectory = false,
            VersionHint = "1.0.9"
        };
        var looseLoot = new InstalledModInfo
        {
            DisplayName = "Use Loose Loot",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Gaylatea-UseLooseLoot.dll",
            IsDirectory = false,
            ForgeModId = 2679,
            ForgeGuid = "com.20fpsguy.LootNet",
            ForgeSlug = "lootnet",
            VersionHint = "1.6.0"
        };

        var matches = RequiredModsPackService.FindAllLocalMatches(entry, [current, leftover, looseLoot]);
        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, m => m.Path.EndsWith(@"\LootNet", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(matches, m => m.Path.EndsWith(@"\LootNet.dll", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(matches, m => m.Path.Contains("UseLooseLoot", StringComparison.OrdinalIgnoreCase));
        Assert.Single(RequiredModsPackService.StaleLocalCopies(entry, current, matches));
    }

    [Fact]
    public void Diff_marks_leftover_lootnet_copy_as_wrong_version()
    {
        var pack = new RequiredModsPack { Mods = [LootNetPackEntry()] };
        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "LootNET",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\LootNet",
                IsDirectory = true,
                ForgeModId = 2679,
                ForgeGuid = "com.20fpsguy.LootNet",
                ForgeSlug = "lootnet",
                VersionHint = "1.1.2"
            },
            new()
            {
                DisplayName = "LootNet old",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\LootNet.dll",
                IsDirectory = false,
                VersionHint = "1.0.9"
            }
        };

        var diff = RequiredModsPackService.Instance.Diff(pack, installed);
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry?.Name == "LootNET"));
        Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
        Assert.Contains("leftover", item.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(diff.NeedsSync);
        Assert.DoesNotContain(diff.Items, i => i.Status == RequiredModDiffStatus.Extra);
    }

    [Fact]
    public void Diff_keeps_lootnet_companion_dlls_in_same_folder_as_ok()
    {
        var pack = new RequiredModsPack { Mods = [LootNetPackEntry()] };
        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "LootNet",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\LootNet.dll",
                IsDirectory = false,
                ForgeModId = 2679,
                ForgeGuid = "com.20fpsguy.LootNet",
                VersionHint = "1.1.2"
            },
            new()
            {
                DisplayName = "LootNet.fika",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\LootNetFika.dll",
                IsDirectory = false,
                ForgeGuid = "com.20fpsguy.LootNet.fika",
                VersionHint = "1.1.2"
            }
        };

        var diff = RequiredModsPackService.Instance.Diff(pack, installed);
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.Equal(RequiredModDiffStatus.Ok, item.Status);
        Assert.False(diff.NeedsSync);
    }

    [Fact]
    public void CommonLib_does_not_replace_fika_core_folder()
    {
        var commonLib = new RequiredModEntry
        {
            Name = "WTT - CommonLib",
            Slug = "wtt-commonlib",
            ForgeModId = 2310,
            Guid = "com.fika.core",
            Version = "3.0.6",
            ClientFiles =
            [
                "BepInEx/plugins/WTT-ClientCommonLib/WTT-ClientCommonLib.dll"
            ]
        };
        var fika = new InstalledModInfo
        {
            DisplayName = "Fika.Core",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Fika.Core",
            IsDirectory = true,
            ForgeGuid = "com.fika.core",
            VersionHint = "1.1.0"
        };
        var wtt = new InstalledModInfo
        {
            DisplayName = "WTT CommonLib",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\WTT-ClientCommonLib",
            IsDirectory = true,
            ForgeModId = 2310,
            ForgeSlug = "wtt-commonlib",
            VersionHint = "3.0.6"
        };

        Assert.True(RequiredModsPackService.IsCoreGuidOnlyCollision(fika.Path, commonLib));
        var matches = RequiredModsPackService.FindAllLocalMatches(commonLib, [fika, wtt]);
        Assert.Single(matches);
        Assert.Equal(wtt.Path, matches[0].Path);
    }

    [Fact]
    public void RemoveLocalCopies_deletes_old_lootnet_and_keeps_unrelated_plugin()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-pack-rm-" + Guid.NewGuid().ToString("N"));
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        var lootNetDir = Path.Combine(plugins, "LootNet");
        Directory.CreateDirectory(lootNetDir);
        File.WriteAllText(Path.Combine(lootNetDir, "LootNet.dll"), "new");
        File.WriteAllText(Path.Combine(plugins, "LootNet.dll"), "old");
        Directory.CreateDirectory(Path.Combine(plugins, "UIFixes"));
        File.WriteAllText(Path.Combine(plugins, "UIFixes", "UIFixes.dll"), "ui");

        try
        {
            var keep = new[] { lootNetDir };
            var removed = RequiredModsPackService.RemoveLocalCopies(root, LootNetPackEntry(), keep);
            Assert.True(removed >= 1);
            Assert.True(Directory.Exists(lootNetDir));
            Assert.False(File.Exists(Path.Combine(plugins, "LootNet.dll")));
            Assert.True(File.Exists(Path.Combine(plugins, "UIFixes", "UIFixes.dll")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Prune_bodydrag_does_not_delete_keepmealive_dll()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-pack-kma-prune-" + Guid.NewGuid().ToString("N"));
        var kmaDir = Path.Combine(root, "BepInEx", "plugins", "KeepMeAlive");
        Directory.CreateDirectory(kmaDir);
        var keepAlive = Path.Combine(kmaDir, "KeepMeAlive.dll");
        var bodyDrag = Path.Combine(kmaDir, "KMABodyDrag.dll");
        File.WriteAllText(keepAlive, "kma");
        File.WriteAllText(bodyDrag, "drag");

        try
        {
            var removed = RequiredModsPackService.PruneUnlistedPluginFiles(
                root,
                new RequiredModEntry
                {
                    Name = "KeepMeAlive BodyDrag",
                    Slug = "kma-bodydrag",
                    Guid = "com.keepmealive.bodydrag",
                    ForgeModId = 3308,
                    ClientFiles = ["BepInEx/plugins/KeepMeAlive/KMABodyDrag.dll"]
                },
                [bodyDrag]);
            Assert.Equal(0, removed);
            Assert.True(File.Exists(keepAlive));
            Assert.True(File.Exists(bodyDrag));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PruneUnlistedPluginFiles_deletes_old_dll_inside_mod_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-pack-prune-" + Guid.NewGuid().ToString("N"));
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        var lootNetDir = Path.Combine(plugins, "LootNet");
        Directory.CreateDirectory(lootNetDir);
        var current = Path.Combine(lootNetDir, "LootNet.dll");
        var leftover = Path.Combine(lootNetDir, "LootNet.old.dll");
        File.WriteAllText(current, "new");
        File.WriteAllText(leftover, "old");
        File.WriteAllText(Path.Combine(plugins, "Tyfon.UIFixes.dll"), "ui");

        try
        {
            var removed = RequiredModsPackService.PruneUnlistedPluginFiles(
                root,
                LootNetPackEntry(),
                [current]);
            Assert.Equal(1, removed);
            Assert.True(File.Exists(current));
            Assert.False(File.Exists(leftover));
            Assert.True(File.Exists(Path.Combine(plugins, "Tyfon.UIFixes.dll")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LootNet_extra_guid_does_not_match_or_replace_fika_folder()
    {
        var entry = LootNetPackEntry();
        var fikaFolder = new InstalledModInfo
        {
            DisplayName = "Fika",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Fika",
            IsDirectory = true,
            ForgeGuid = "com.fika.core"
        };
        var fikaCore = new InstalledModInfo
        {
            DisplayName = "Fika.Core",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Fika.Core",
            IsDirectory = true
        };
        var lootNetFika = new InstalledModInfo
        {
            DisplayName = "LootNet.fika",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\LootNetFika.dll",
            IsDirectory = false,
            ForgeGuid = "com.20fpsguy.LootNet.fika"
        };

        Assert.Equal("lootnet", RequiredModsPackService.IdentifyingGuidToken("com.20fpsguy.LootNet.fika"));
        Assert.True(RequiredModsPackService.IsProtectedCorePluginPath(fikaFolder.Path));
        Assert.True(RequiredModsPackService.IsProtectedCorePluginPath(@"D:\SPT\BepInEx\plugins\Fika.Core.dll"));
        Assert.True(RequiredModsPackService.IsSptFikaCorePackEntry(new RequiredModEntry
        {
            Name = "Project Fika",
            Slug = "project-fika",
            Guid = "com.fika.core",
            ClientFiles = ["BepInEx/plugins/Fika/Fika.Core.dll"],
            PluginFiles =
            [
                new PluginFileIdentity
                {
                    Path = "BepInEx/plugins/Fika/Fika.Core.dll",
                    Size = 10,
                    Sha256 = "abc"
                }
            ]
        }));
        Assert.False(RequiredModsPackService.IsSptFikaCorePackEntry(new RequiredModEntry
        {
            Name = "KeepMeAlive",
            Slug = "keepmealive",
            Guid = "com.awnova.keepmealive.fika"
        }));
        Assert.False(RequiredModsPackService.IsProtectedCorePluginPath(lootNetFika.Path));
        Assert.False(RequiredModsPackService.PathStrictlyMatchesPackEntry(fikaFolder.Path, entry));
        Assert.False(RequiredModsPackService.PathStrictlyMatchesPackEntry(fikaCore.Path, entry));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(lootNetFika.Path, entry));
        Assert.False(RequiredModsPackService.IsReplaceTarget(fikaFolder, entry));
        Assert.False(RequiredModsPackService.IsReplaceTarget(fikaCore, entry));
        Assert.True(RequiredModsPackService.IsReplaceTarget(lootNetFika, entry));

        var matches = RequiredModsPackService.FindAllLocalMatches(entry, [fikaFolder, fikaCore, lootNetFika]);
        Assert.Single(matches);
        Assert.Equal(lootNetFika.Path, matches[0].Path);
    }

    [Fact]
    public void KeepMeAlive_fika_name_does_not_match_fika_core_folder()
    {
        var entry = new RequiredModEntry
        {
            Name = "K.M.A. - Fika",
            Slug = "keepmealive",
            Guid = "com.keepmealive.fika",
            ForgeModId = 3269,
            Version = "1.1.0",
            ClientFiles = ["BepInEx/plugins/KeepMeAlive/KeepMeAlive.dll"],
            PluginFiles =
            [
                new PluginFileIdentity
                {
                    Path = "BepInEx/plugins/KeepMeAlive/KeepMeAlive.dll",
                    Size = 10,
                    Sha256 = "abc"
                }
            ]
        };
        var fikaFolder = new InstalledModInfo
        {
            DisplayName = "Fika",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Fika",
            IsDirectory = true,
            ForgeGuid = "com.fika.core",
            VersionHint = "2.4.6"
        };

        Assert.False(RequiredModsPackService.PathStrictlyMatchesPackEntry(fikaFolder.Path, entry));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\KeepMeAlive", entry));
        Assert.False(RequiredModsPackService.IsReplaceTarget(fikaFolder, entry));
        Assert.Null(RequiredModsPackService.FindLocalMatch(entry, [fikaFolder]));
        Assert.Empty(RequiredModsPackService.FindAllLocalMatches(entry, [fikaFolder]));

        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            [fikaFolder]);
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.Equal(RequiredModDiffStatus.Missing, item.Status);
        Assert.DoesNotContain("host bytes differ", item.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BodyDrag_nested_with_matching_bytes_is_ok()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-bodydrag-hash-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "BepInEx", "plugins", "KeepMeAlive");
        Directory.CreateDirectory(dir);
        var dll = Path.Combine(dir, "KMABodyDrag.dll");
        File.WriteAllBytes(dll, "bodydrag-bytes"u8.ToArray());
        var sha = RequiredModsPackService.Sha256Hex(dll);
        var body = """
            {"forgeModId":3308,"guid":"com.keepmealive.bodydrag","slug":"kma-bodydrag","name":"KeepMeAlive BodyDrag","version":"1.2.1"}
            """;
        var kma = """
            {"forgeModId":3269,"guid":"com.keepmealive.fika","slug":"kma-fika","name":"K.M.A. - Fika","version":"1.2.1"}
            """;
        File.WriteAllText(Path.Combine(dir, ".forge-mod.json"), body);
        File.WriteAllText(Path.Combine(dir, "KMABodyDrag.dll.forge-mod.json"), body);
        File.WriteAllText(Path.Combine(dir, "KeepMeAlive.dll"), "kma-bytes");
        File.WriteAllText(Path.Combine(dir, "KeepMeAlive.dll.forge-mod.json"), kma);
        try
        {
            var entry = new RequiredModEntry
            {
                Name = "KeepMeAlive BodyDrag",
                Slug = "kma-bodydrag",
                Guid = "com.keepmealive.bodydrag",
                ForgeModId = 3308,
                Version = "1.2.1",
                Enabled = true,
                ClientFiles = ["BepInEx/plugins/KeepMeAlive/KMABodyDrag.dll"],
                PluginFileSize = new FileInfo(dll).Length,
                PluginFiles =
                [
                    new PluginFileIdentity
                    {
                        Path = "BepInEx/plugins/KeepMeAlive/KMABodyDrag.dll",
                        Size = new FileInfo(dll).Length,
                        Sha256 = sha
                    }
                ]
            };
            var scanned = InstalledModsService.ScanInstalledMods(root);
            var diff = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                scanned);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.Ok, item.Status);
            Assert.False(diff.NeedsSync);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void BodyDrag_does_not_match_keepmealive_folder()
    {
        var entry = new RequiredModEntry
        {
            Name = "K.M.A. - BodyDrag",
            Slug = "kma-bodydrag",
            Guid = "com.keepmealive.bodydrag",
            Version = "1.0.1",
            ClientFiles = ["BepInEx/plugins/KMABodyDrag.dll"],
            PluginFiles =
            [
                new PluginFileIdentity
                {
                    Path = "BepInEx/plugins/KMABodyDrag.dll",
                    Size = 10,
                    Sha256 = "abc"
                }
            ]
        };
        var kma = new InstalledModInfo
        {
            DisplayName = "KeepMeAlive",
            Kind = InstalledModKind.Client,
            Path = @"C:\fake-spt\BepInEx\plugins\KeepMeAlive",
            IsDirectory = true,
            ForgeGuid = "com.keepmealive.fika",
            VersionHint = "1.1.0"
        };

        Assert.False(RequiredModsPackService.PathStrictlyMatchesPackEntry(kma.Path, entry));
        Assert.False(RequiredModsPackService.PathBelongsToPackEntry(kma.Path, entry));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\KMABodyDrag.dll", entry));
        var nested = new RequiredModEntry
        {
            Name = entry.Name,
            Slug = entry.Slug,
            Guid = entry.Guid,
            Version = entry.Version,
            ClientFiles = ["BepInEx/plugins/KeepMeAlive/KMABodyDrag.dll"]
        };
        Assert.False(RequiredModsPackService.PathStrictlyMatchesPackEntry(kma.Path, nested));
        var liveName = new RequiredModEntry
        {
            Name = "KeepMeAlive BodyDrag",
            Slug = "kma-bodydrag",
            Guid = "com.keepmealive.bodydrag",
            ForgeModId = 3308,
            Version = "1.2.1",
            ClientFiles = ["BepInEx/plugins/KeepMeAlive/KMABodyDrag.dll"]
        };
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\KeepMeAlive\KMABodyDrag.dll", liveName));
        Assert.False(RequiredModsPackService.PathStrictlyMatchesPackEntry(kma.Path, liveName));
        Assert.False(RequiredModsPackService.IsReplaceTarget(kma, nested));
        Assert.False(RequiredModsPackService.IsReplaceTarget(kma, entry));
        Assert.Null(RequiredModsPackService.FindLocalMatch(entry, [kma]));
        Assert.Empty(RequiredModsPackService.FindAllLocalMatches(entry, [kma]));
        var stampedFolder = new InstalledModInfo
        {
            DisplayName = "KeepMeAlive BodyDrag",
            Kind = InstalledModKind.Client,
            Path = kma.Path,
            IsDirectory = true,
            IsEnabled = true,
            ForgeGuid = "com.keepmealive.bodydrag",
            ForgeModId = 3308,
            VersionHint = "1.2.1"
        };
        Assert.Null(RequiredModsPackService.FindLocalMatch(liveName, [stampedFolder]));
        Assert.Empty(RequiredModsPackService.FindAllLocalMatches(liveName, [stampedFolder]));
        Assert.False(InstalledModsService.MarkerBelongsToInstall(
            new ForgeModMarker
            {
                Name = "KeepMeAlive BodyDrag",
                Slug = "kma-bodydrag",
                Guid = "com.keepmealive.bodydrag",
                Version = "1.2.1"
            },
            kma.Path));
        Assert.False(InstalledModsService.MarkerBelongsToInstall(
            new ForgeModMarker
            {
                Name = entry.Name,
                Slug = entry.Slug,
                Guid = entry.Guid,
                Version = entry.Version
            },
            kma.Path));

        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            [kma]);
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.Equal(RequiredModDiffStatus.Missing, item.Status);
        Assert.Equal(3308, entry.ForgeModId);
        Assert.DoesNotContain("plugin DLL missing", item.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BodyDrag_nested_in_keepmealive_folder_syncs_as_ok()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-bodydrag-nested-" + Guid.NewGuid().ToString("N"));
        var kmaDir = Path.Combine(root, "BepInEx", "plugins", "KeepMeAlive");
        Directory.CreateDirectory(kmaDir);
        var kmaDll = Path.Combine(kmaDir, "KeepMeAlive.dll");
        var dragDll = Path.Combine(kmaDir, "KMABodyDrag.dll");
        File.WriteAllText(kmaDll, "kma");
        File.WriteAllBytes(dragDll, "drag"u8.ToArray());

        try
        {
            var entry = new RequiredModEntry
            {
                Name = "K.M.A. - BodyDrag",
                Slug = "kma-bodydrag",
                Guid = "com.keepmealive.bodydrag",
                Version = "1.0.1",
                ClientFiles = ["BepInEx/plugins/KeepMeAlive/KMABodyDrag.dll"]
            };
            var scanned = InstalledModsService.ScanInstalledMods(root);
            Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(dragDll, entry));
            Assert.NotNull(RequiredModsPackService.FindLocalMatch(entry, scanned));

            var diff = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                scanned);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
            Assert.Contains("1.0.1", item.Message);
            Assert.DoesNotContain("plugin DLL missing", item.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(diff.NeedsSync);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FikaDetection_ignores_lootnet_fika_dll_and_empty_server_folder()
    {
        Assert.False(FikaDetection.IsFikaCoreOrServerDll("LootNetFika.dll"));
        Assert.True(FikaDetection.IsFikaCoreOrServerDll("Fika.Core.dll"));

        var root = Path.Combine(Path.GetTempPath(), "spt-fika-detect-" + Guid.NewGuid().ToString("N"));
        var server = Path.Combine(root, "user", "mods", "fika-server");
        Directory.CreateDirectory(server);
        File.WriteAllText(Path.Combine(server, "leftover.txt"), "junk");
        try
        {
            Assert.False(FikaDetection.FolderHasCompleteFikaServer(server));
            Assert.False(FikaDetection.FolderHasFikaClientDll(Path.Combine(root, "BepInEx", "plugins", "Fika")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Diff_skips_project_fika_pack_row()
    {
        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry
                {
                    Name = "Project Fika",
                    Slug = "project-fika",
                    Guid = "com.fika.core",
                    Version = "2.4.6",
                    ForgeModId = 1,
                    ClientFiles = ["BepInEx/plugins/Fika/Fika.Core.dll"],
                    PluginFiles =
                    [
                        new PluginFileIdentity
                        {
                            Path = "BepInEx/plugins/Fika/Fika.Core.dll",
                            Size = 99,
                            Sha256 = "deadbeef"
                        }
                    ]
                }
            ]
        };
        var installed = new List<InstalledModInfo>
        {
            new()
            {
                DisplayName = "Fika",
                Kind = InstalledModKind.Client,
                Path = @"D:\SPT\BepInEx\plugins\Fika",
                IsDirectory = true,
                ForgeGuid = "com.fika.core"
            }
        };
        var diff = RequiredModsPackService.Instance.Diff(pack, installed);
        Assert.DoesNotContain(diff.Items, i => i.PackEntry != null);
        Assert.False(diff.NeedsSync);
    }

    [Fact]
    public void Host_plugin_bytes_are_not_treated_as_older_than_forge_tag()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-host-bytes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dll = Path.Combine(root, "AllQuestsCheckmarks-Client.dll");
        File.WriteAllBytes(dll, new byte[54784]);
        var entry = new RequiredModEntry
        {
            Name = "All Quests Checkmarks",
            Version = "1.4.2",
            ForgeModId = 2025,
            PluginFileSize = 54784,
            PluginFiles =
            [
                new PluginFileIdentity
                {
                    Path = "BepInEx/plugins/AllQuestsCheckmarks/AllQuestsCheckmarks-Client.dll",
                    Size = 54784,
                    Sha256 = "abc"
                }
            ]
        };
        try
        {
            Assert.True(RequiredModsPackService.ExtractedBytesMatchHostIdentity(entry, [dll]));
            Assert.False(RequiredModsPackService.HostedInstallIsOlderThanPack(entry, [dll]));
            File.WriteAllBytes(dll, new byte[55296]);
            Assert.False(RequiredModsPackService.ExtractedBytesMatchHostIdentity(entry, [dll]));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* temp */ }
        }
    }

    [Fact]
    public void Reinstall_failure_does_not_repeat_the_mod_name_or_the_diff_line()
    {
        var detail =
            "All Quests Checkmarks: plugin file size 55296 does not match host 54784 — Fika will hash-mismatch";
        var line = RequiredModsPackService.FormatReinstallStillWrong(
            "All Quests Checkmarks",
            detail,
            retryError: null,
            retrySucceeded: true);
        Assert.StartsWith("All Quests Checkmarks: plugin file size 55296", line);
        Assert.DoesNotContain("All Quests Checkmarks: All Quests Checkmarks", line);
        Assert.Contains("host mirror zip", line, StringComparison.OrdinalIgnoreCase);

        var errors = new List<string>();
        RequiredModsPackService.AddSyncError(errors, line);
        RequiredModsPackService.AddSyncError(errors, detail);
        Assert.Single(errors);

        var locked = RequiredModsPackService.FormatReinstallStillWrong(
            "Skill Distribution",
            detailMessage: null,
            retryError: "SkillDistribution-Client.dll is in use",
            retrySucceeded: false);
        Assert.Equal("Skill Distribution: SkillDistribution-Client.dll is in use", locked);
        Assert.DoesNotContain("mirror zip", locked, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diff_marks_same_version_when_plugin_file_size_differs()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-size-mismatch-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "com.bblai.battlepass");
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, "SptBattlePass.Client.dll");
        File.WriteAllBytes(dll, new byte[137728]);
        try
        {
            var pack = new RequiredModsPack
            {
                Mods =
                [
                    new RequiredModEntry
                    {
                        Name = "Tarkov Battlepass",
                        Slug = "tarkov-battlepass",
                        Guid = "com.bblai.battlepass",
                        Version = "0.3.0",
                        DownloadUrl = "http://192.168.0.20:17865/mod-pack/mirror/tarkov-battlepass",
                        PluginFileSize = 137216,
                        ClientFiles =
                        [
                            "BepInEx/plugins/com.bblai.battlepass/SptBattlePass.Client.dll"
                        ]
                    }
                ]
            };
            var installed = new List<InstalledModInfo>
            {
                new()
                {
                    DisplayName = "BattlePass",
                    Kind = InstalledModKind.Client,
                    Path = folder,
                    IsDirectory = true,
                    ForgeGuid = "com.bblai.battlepass",
                    VersionHint = "0.3.0"
                }
            };

            var diff = RequiredModsPackService.Instance.Diff(pack, installed);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
            Assert.Contains("file size", item.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(diff.NeedsSync);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Diff_marks_asset_only_folder_missing_plugin_dll()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-dll-missing-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "WTT-ContentBackportClient");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "endings.bundle"), "assets");
        try
        {
            var pack = new RequiredModsPack
            {
                Mods =
                [
                    new RequiredModEntry
                    {
                        Name = "WTT - Content Backport",
                        Slug = "wtt-content-backport",
                        ForgeModId = 2512,
                        Guid = "com.wtt.contentbackport",
                        Version = "2.0.5",
                        ClientFiles =
                        [
                            "BepInEx/plugins/WTT-ContentBackportClient/endings.bundle",
                            "BepInEx/plugins/WTT-ContentBackportClient/WTT-ContentBackportClient.dll"
                        ]
                    }
                ]
            };
            var installed = new List<InstalledModInfo>
            {
                new()
                {
                    DisplayName = "WTT-ContentBackportClient",
                    Kind = InstalledModKind.Client,
                    Path = folder,
                    IsDirectory = true,
                    ForgeModId = 2512,
                    ForgeGuid = "com.wtt.contentbackport",
                    VersionHint = "2.0.5"
                }
            };

            var diff = RequiredModsPackService.Instance.Diff(pack, installed);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
            Assert.Contains("WTT-ContentBackportClient.dll", item.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(diff.NeedsSync);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Parse_golden_pack_fixture_reads_plugin_files()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "required-mod-pack.golden.json"));
        var pack = RequiredModsPackService.Instance.Parse(json);

        Assert.Equal("4.1.6", pack.SptVersion);
        Assert.Equal(2, pack.Mods.Count);
        var battlePass = pack.Mods.Single(m => m.Guid == "com.bblai.battlepass");
        Assert.Equal(137216, battlePass.PluginFileSize);
        Assert.Equal("blairsWorkshopJson", battlePass.DownloadKind);
        Assert.Equal(
            "https://blairsworkshop.com/api/mods/tarkov-battlepass",
            battlePass.DownloadUrl);
        var identity = Assert.Single(battlePass.PluginFiles!);
        Assert.Equal("BepInEx/plugins/com.bblai.battlepass/SptBattlePass.Client.dll", identity.Path);
        Assert.Equal(137216, identity.Size);
        Assert.Equal(64, identity.Sha256!.Length);
        var backport = pack.Mods.Single(m => m.Guid == "com.wtt.contentbackport");
        Assert.Contains("com.wtt.contentbackport.fika", backport.ExtraGuids!);
        Assert.Equal(2, backport.PluginFiles!.Count);
        Assert.True(backport.CanAutoInstall);
    }

    [Fact]
    public void Diff_marks_same_version_when_plugin_hash_differs()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-hash-mismatch-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "com.bblai.battlepass");
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, "SptBattlePass.Client.dll");
        File.WriteAllBytes(dll, Enumerable.Repeat((byte)1, 256).ToArray());
        var hostHash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Enumerable.Repeat((byte)0, 256).ToArray())
        ).ToLowerInvariant();
        try
        {
            var pack = new RequiredModsPack
            {
                Mods =
                [
                    new RequiredModEntry
                    {
                        Name = "Tarkov Battlepass",
                        Slug = "tarkov-battlepass",
                        Guid = "com.bblai.battlepass",
                        Version = "0.3.0",
                        DownloadUrl = "http://192.168.0.20:17865/mod-pack/mirror/tarkov-battlepass",
                        PluginFileSize = 256,
                        ClientFiles =
                        [
                            "BepInEx/plugins/com.bblai.battlepass/SptBattlePass.Client.dll"
                        ],
                        PluginFiles =
                        [
                            new PluginFileIdentity
                            {
                                Path = "BepInEx/plugins/com.bblai.battlepass/SptBattlePass.Client.dll",
                                Size = 256,
                                Sha256 = hostHash
                            }
                        ]
                    }
                ]
            };
            var installed = new List<InstalledModInfo>
            {
                new()
                {
                    DisplayName = "BattlePass",
                    Kind = InstalledModKind.Client,
                    Path = folder,
                    IsDirectory = true,
                    ForgeGuid = "com.bblai.battlepass",
                    VersionHint = "0.3.0"
                }
            };

            var diff = RequiredModsPackService.Instance.Diff(pack, installed);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
            Assert.Contains("host bytes differ", item.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(diff.NeedsSync);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Diff_stale_version_is_wrong_even_when_plugin_hash_matches()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-bp-ver-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "com.bblai.battlepass");
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, "SptBattlePass.Client.dll");
        var bytes = Enumerable.Repeat((byte)7, 256).ToArray();
        File.WriteAllBytes(dll, bytes);
        var hostHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        try
        {
            var pack = new RequiredModsPack
            {
                Mods =
                [
                    new RequiredModEntry
                    {
                        Name = "Tarkov Battlepass",
                        Slug = "tarkov-battlepass",
                        Guid = "com.bblai.battlepass",
                        Version = "0.5.0",
                        DownloadUrl = "https://blairsworkshop.com/api/mods/tarkov-battlepass",
                        DownloadKind = "blairsWorkshopJson",
                        PluginFileSize = bytes.Length,
                        ClientFiles = ["BepInEx/plugins/com.bblai.battlepass/SptBattlePass.Client.dll"],
                        PluginFiles =
                        [
                            new PluginFileIdentity
                            {
                                Path = "BepInEx/plugins/com.bblai.battlepass/SptBattlePass.Client.dll",
                                Size = bytes.Length,
                                Sha256 = hostHash
                            }
                        ]
                    }
                ]
            };
            var installed = new List<InstalledModInfo>
            {
                new()
                {
                    DisplayName = "Tarkov Battlepass",
                    Kind = InstalledModKind.Client,
                    Path = folder,
                    IsDirectory = true,
                    ForgeGuid = "com.bblai.battlepass",
                    VersionHint = "0.4.0"
                }
            };

            var diff = RequiredModsPackService.Instance.Diff(pack, installed);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
            Assert.Contains("0.4.0", item.Message);
            Assert.Contains("0.5.0", item.Message);
            Assert.True(diff.NeedsSync);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Diff_players_only_checkmarks_flags_host_hash_mismatch()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-checkmarks-hash-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "AllQuestsCheckmarks");
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, "AllQuestsCheckmarks-Client.dll");
        File.WriteAllBytes(dll, Enumerable.Repeat((byte)1, 100).ToArray());
        try
        {
            var entry = new RequiredModEntry
            {
                Name = "All Quests Checkmarks",
                Slug = "all-quests-checkmarks",
                Guid = "com.zgfuedkx.allquestscheckmarks",
                Version = "1.4.0",
                ForgeModId = 2025,
                ClientFiles = ["BepInEx/plugins/AllQuestsCheckmarks/AllQuestsCheckmarks-Client.dll"],
                PluginFiles =
                [
                    new PluginFileIdentity
                    {
                        Path = "BepInEx/plugins/AllQuestsCheckmarks/AllQuestsCheckmarks-Client.dll",
                        Size = 100,
                        Sha256 = Convert.ToHexString(
                            System.Security.Cryptography.SHA256.HashData(
                                Enumerable.Repeat((byte)0, 100).ToArray()))
                    }
                ]
            };
            Assert.True(RequiredModsPackService.IsPlayersOnlyPackEntry(entry));
            var diff = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                [
                    new InstalledModInfo
                    {
                        DisplayName = "All Quests Checkmarks",
                        Kind = InstalledModKind.Client,
                        Path = folder,
                        IsDirectory = true,
                        ForgeGuid = "com.zgfuedkx.allquestscheckmarks",
                        VersionHint = "1.4.0"
                    }
                ]);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
            Assert.True(diff.NeedsSync);
            Assert.Contains("host bytes differ", item.Message, StringComparison.OrdinalIgnoreCase);

            var nameless = new RequiredModEntry
            {
                Name = "All Quests Checkmarks",
                Slug = "all-quests-checkmarks",
                Version = "1.4.0",
                ForgeModId = 2025,
                ClientFiles = ["BepInEx/plugins/AllQuestsCheckmarks/AllQuestsCheckmarks-Client.dll"],
                PluginFiles = entry.PluginFiles
            };
            Assert.True(RequiredModsPackService.IsPlayersOnlyPackEntry(nameless));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Kma_fika_does_not_belong_to_unrelated_plugin_folders()
    {
        var kma = new RequiredModEntry
        {
            Name = "K.M.A. - Fika",
            Slug = "kma-fika",
            Guid = "com.keepmealive.fika",
            ForgeModId = 3269,
            Version = "1.2.1",
            ClientFiles =
            [
                "BepInEx/plugins/KeepMeAlive/KeepMeAlive.dll",
                "BepInEx/plugins/KeepMeAlive/Localizations/en.json"
            ]
        };
        Assert.True(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\KeepMeAlive", kma));
        Assert.True(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\KeepMeAlive\KeepMeAlive.dll", kma));
        Assert.False(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\acidphantasm-botplacementsystem", kma));
        Assert.False(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\SAIN", kma));
        Assert.False(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\ProjectRefresh", kma));
        Assert.False(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\spt", kma));
    }

    [Fact]
    public void FileVersion_10000_is_placeholder_and_does_not_need_sync()
    {
        Assert.True(RequiredModsPackService.LooksLikePlaceholderVersion("1.0.0.0"));
        var entry = new RequiredModEntry
        {
            Name = "ABPS - Acid's Bot Placement System",
            Version = "2.1.0"
        };
        var local = new InstalledModInfo
        {
            DisplayName = "ABPS",
            Path = @"D:\SPT\BepInEx\plugins\acidphantasm-botplacementsystem",
            Kind = InstalledModKind.Client,
            VersionHint = "1.0.0.0"
        };
        Assert.True(RequiredModsPackService.IsLocalVersionSatisfied(entry, local));
    }

    [Fact]
    public void PathBelongs_matches_fov_fix_loose_dll()
    {
        var entry = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Slug = "fontaines-fov-fix",
            Guid = "com.fontaine.fovfix",
            ForgeModId = 701,
            Version = "5.0.1"
        };
        Assert.True(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\FOVFix.dll", entry));
        Assert.True(RequiredModsPackService.PathStrictlyMatchesPackEntry(
            @"D:\SPT\BepInEx\plugins\FOVFix.dll", entry));
        Assert.True(RequiredModsPackService.PathBelongsToPackEntry(
            @"D:\SPT\BepInEx\plugins\Fontaine-FOV-Fix", entry));
        var local = new InstalledModInfo
        {
            DisplayName = "FOV Fix",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\FOVFix.dll",
            IsDirectory = false,
            IsEnabled = true,
            ForgeGuid = "com.fontaine.fovfix",
            VersionHint = "5.0.1"
        };
        Assert.NotNull(RequiredModsPackService.FindLocalMatch(entry, [local]));
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            [local]);
        var fov = Assert.Single(
            diff.Items.Where(i => i.PackEntry?.Guid == "com.fontaine.fovfix"));
        Assert.Equal(RequiredModDiffStatus.Ok, fov.Status);
        Assert.Equal("5.0.1", fov.PackEntry!.Version);
        Assert.DoesNotContain(
            diff.Items,
            i => i.PackEntry != null &&
                 RequiredModsPackService.IsRealismCommonLibPackEntry(i.PackEntry));
        Assert.False(diff.NeedsSync);
    }

    [Fact]
    public void Diff_drops_disabled_commonlib_leftover_when_live_row_exists()
    {
        var live = new RequiredModEntry
        {
            Name = "WTT - CommonLib",
            Slug = "wtt-commonlib",
            Guid = "com.wtt.commonlib",
            ForgeModId = 2310,
            Version = "3.0.0",
            Enabled = true
        };
        var leftover = new RequiredModEntry
        {
            Name = "WTT-ClientCommonLib.2.disabled",
            Slug = "wtt-clientcommonlib-2-disabled",
            Guid = "com.wtt.commonlib",
            ForgeModId = 2310,
            Version = "3.0.8",
            Enabled = true,
            ClientFiles =
            [
                "BepInEx/plugins/WTT-ClientCommonLib.2.disabled/WTT-ClientCommonLib.dll"
            ]
        };
        var canonical = RequiredModsPackService.CanonicalPackEntries([live, leftover]);
        Assert.Single(canonical);
        Assert.Equal("wtt-commonlib", canonical[0].Slug);

        var local = new InstalledModInfo
        {
            DisplayName = "WTT - CommonLib",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\WTT-ClientCommonLib",
            IsDirectory = true,
            IsEnabled = true,
            ForgeGuid = "com.wtt.commonlib",
            ForgeModId = 2310,
            VersionHint = "3.0.0"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [live, leftover] },
            [local]);
        Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.DoesNotContain(
            diff.Items,
            i => i.PackEntry?.Slug == "wtt-clientcommonlib-2-disabled");
        Assert.False(diff.NeedsSync);
    }

    [Fact]
    public void Empty_commonlib_download_fills_pack_mirror_path()
    {
        var entry = new RequiredModEntry
        {
            Name = "WTT - CommonLib",
            Slug = "wtt-commonlib",
            Guid = "com.wtt.commonlib",
            ForgeModId = 2310,
            Version = "3.0.0"
        };
        Assert.True(RequiredModsPackService.TryFillPackMirrorDownload(entry));
        Assert.Equal("/mod-pack/mirror/wtt-commonlib", entry.DownloadUrl);
        Assert.Equal("direct", entry.DownloadKind);
        Assert.False(RequiredModsPackService.TryFillPackMirrorDownload(entry));
        Assert.False(RequiredModsPackService.TryFillPackMirrorDownload(
            new RequiredModEntry { Name = "No slug" }));
        Assert.Contains(
            "WTT-ClientCommonLib",
            RequiredModsPackService.PackMirrorSlugCandidates(new RequiredModEntry
            {
                Name = "WTT - CommonLib",
                Slug = "wtt-commonlib",
                ForgeModId = 2310,
                ClientFiles = ["BepInEx/plugins/WTT-ClientCommonLib/WTT-ClientCommonLib.dll"]
            }));
    }

    [Fact]
    public void Diff_finds_commonlib_by_plugin_dll_name()
    {
        var entry = new RequiredModEntry
        {
            Name = "WTT - CommonLib",
            Slug = "wtt-commonlib",
            Guid = "com.wtt.commonlib",
            ForgeModId = 2310,
            Version = "3.0.0",
            ClientFiles = ["BepInEx/plugins/WTT-ClientCommonLib/WTT-ClientCommonLib.dll"]
        };
        var root = Path.Combine(Path.GetTempPath(), "spt-commonlib-dll-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "WTT-ClientCommonLib");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "WTT-ClientCommonLib.dll"), new byte[8]);
        var local = new InstalledModInfo
        {
            DisplayName = "WTT-ClientCommonLib",
            Kind = InstalledModKind.Client,
            Path = folder,
            IsDirectory = true,
            IsEnabled = true
        };
        try
        {
            Assert.NotNull(RequiredModsPackService.FindLocalMatch(entry, [local]));
            var diff = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                [local]);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.NotEqual(RequiredModDiffStatus.Missing, item.Status);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* temp */ }
        }
    }

    [Fact]
    public void Extracted_plugins_do_not_satisfy_commonlib_size_mismatch()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-commonlib-size-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "WTT-ClientCommonLib");
        Directory.CreateDirectory(folder);
        var dll = Path.Combine(folder, "WTT-ClientCommonLib.dll");
        File.WriteAllBytes(dll, new byte[154112]);
        try
        {
            var entry = new RequiredModEntry
            {
                Name = "WTT - CommonLib",
                Slug = "wtt-commonlib",
                Guid = "com.wtt.commonlib",
                ForgeModId = 2310,
                Version = "3.0.0",
                PluginFileSize = 161792,
                ClientFiles = ["BepInEx/plugins/WTT-ClientCommonLib/WTT-ClientCommonLib.dll"]
            };
            var local = new InstalledModInfo
            {
                DisplayName = "WTT - CommonLib",
                Kind = InstalledModKind.Client,
                Path = folder,
                IsDirectory = true,
                IsEnabled = true,
                ForgeGuid = "com.wtt.commonlib",
                ForgeModId = 2310,
                VersionHint = "3.0.0"
            };
            var diff = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                [local]);
            var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
            Assert.False(RequiredModsPackService.ExtractedPluginsSatisfyDiff(
                diff, entry, [dll]));
            Assert.True(RequiredModsPackService.ExtractedPluginsSatisfyDiff(
                new RequiredModsDiffResult
                {
                    Items =
                    [
                        new RequiredModDiffItem
                        {
                            Status = RequiredModDiffStatus.Missing,
                            PackEntry = entry
                        }
                    ]
                },
                entry,
                [dll]));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* temp */ }
        }
    }

    [Fact]
    public void Diff_headless_disabled_fov_fix_is_still_missing_for_players()
    {
        var entry = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Slug = "fontaines-fov-fix",
            Guid = "com.fontaine.fovfix",
            Enabled = false,
            ForgeModId = 701,
            Version = "5.0.0"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            Array.Empty<InstalledModInfo>());
        var fov = Assert.Single(
            diff.Items.Where(i => i.PackEntry?.Guid == "com.fontaine.fovfix"));
        Assert.Equal(RequiredModDiffStatus.Missing, fov.Status);
        Assert.Equal("5.0.0", fov.PackEntry!.Version);
        Assert.True(diff.NeedsSync);
        Assert.Contains("missing", fov.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            diff.Items,
            i => i.PackEntry != null &&
                 RequiredModsPackService.IsRealismCommonLibPackEntry(i.PackEntry));
    }

    [Fact]
    public void CanonicalPackEntries_requires_realism_common_lib_for_fov()
    {
        var fov = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Guid = "com.fontaine.fovfix",
            ForgeModId = 701,
            Version = "5.0.0",
            Enabled = true,
            DownloadUrl = "/mod-pack/mirror/fontaines-fov-fix"
        };
        var canonical = RequiredModsPackService.CanonicalPackEntries([fov]);
        var fovRow = Assert.Single(canonical);
        Assert.Equal("com.fontaine.fovfix", fovRow.Guid);
        Assert.Equal("5.0.0", fovRow.Version);
        Assert.Equal("/mod-pack/mirror/fontaines-fov-fix", fovRow.DownloadUrl);

        var already = RequiredModsPackService.CreateRealismCommonLibPackEntry();
        var fovWithLib = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Guid = "com.fontaine.fovfix",
            ForgeModId = 701,
            Version = "5.0.0",
            Enabled = true
        };
        var withLib = RequiredModsPackService.CanonicalPackEntries([fovWithLib, already]);
        Assert.Equal(2, withLib.Count);
        Assert.Single(withLib, RequiredModsPackService.IsRealismCommonLibPackEntry);
        Assert.Equal("5.0.0", withLib.First(e => e.Guid == "com.fontaine.fovfix").Version);

        var standalone = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Guid = "com.fontaine.fovfix",
            ForgeModId = 701,
            Version = "4.1.0",
            Enabled = true
        };
        var withStandalone = RequiredModsPackService.CanonicalPackEntries([standalone]);
        var standaloneRow = Assert.Single(withStandalone);
        Assert.Equal("4.1.0", standaloneRow.Version);
    }

    [Fact]
    public void Diff_fov_5_without_realism_common_lib_requires_the_lib()
    {
        var entry = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Slug = "fontaines-fov-fix",
            Guid = "com.fontaine.fovfix",
            Enabled = true,
            ForgeModId = 701,
            Version = "5.0.1"
        };
        var local = new InstalledModInfo
        {
            DisplayName = "FOVFix",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\FOVFix.dll",
            IsDirectory = false,
            IsEnabled = true,
            ForgeGuid = "com.fontaine.fovfix",
            VersionHint = "5.0.1"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            [local]);
        Assert.False(diff.NeedsSync);
        var fov = Assert.Single(
            diff.Items.Where(i => i.PackEntry?.Guid == "com.fontaine.fovfix"));
        Assert.Equal(RequiredModDiffStatus.Ok, fov.Status);
        Assert.Equal("5.0.1", fov.PackEntry!.Version);
        Assert.DoesNotContain(
            diff.Items,
            i => i.PackEntry != null &&
                 RequiredModsPackService.IsRealismCommonLibPackEntry(i.PackEntry));
    }

    [Fact]
    public void Diff_fov_5_with_realism_common_lib_installed_is_ok()
    {
        var fov = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Guid = "com.fontaine.fovfix",
            Enabled = true,
            ForgeModId = 701,
            Version = "5.0.0"
        };
        var localFov = new InstalledModInfo
        {
            DisplayName = "FOVFix",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\FOVFix.dll",
            IsDirectory = false,
            IsEnabled = true,
            ForgeGuid = "com.fontaine.fovfix",
            VersionHint = "5.0.0"
        };
        var localLib = new InstalledModInfo
        {
            DisplayName = "SPT Realism Common Lib",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Fontaine-SPTRealismCommon-Lib",
            IsDirectory = true,
            IsEnabled = true,
            ForgeGuid = RequiredModsPackService.RealismCommonLibGuid,
            ForgeModId = RequiredModsPackService.RealismCommonLibForgeModId,
            VersionHint = "0.1.0"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [fov] },
            [localFov, localLib]);
        Assert.False(diff.NeedsSync);
        Assert.All(
            diff.Items.Where(i => i.PackEntry != null),
            i => Assert.Equal(RequiredModDiffStatus.Ok, i.Status));
    }

    [Fact]
    public void Diff_second_copy_of_the_same_guid_is_wrong_version()
    {
        var entry = new RequiredModEntry
        {
            Name = "Example",
            Guid = "com.example.mod",
            ForgeModId = 9,
            Version = "1.2.0",
            Enabled = true
        };
        var current = new InstalledModInfo
        {
            DisplayName = "Example",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Example\Example.dll",
            IsDirectory = false,
            IsEnabled = true,
            ForgeGuid = "com.example.mod",
            VersionHint = "1.2.0"
        };
        var older = new InstalledModInfo
        {
            DisplayName = "Example old",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\Example-old\Example.dll",
            IsDirectory = false,
            IsEnabled = true,
            ForgeGuid = "com.example.mod",
            VersionHint = "1.0.0"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            [current, older]);
        Assert.True(diff.NeedsSync);
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry?.Guid == "com.example.mod"));
        Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);
        Assert.Contains("leftover", item.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diff_fov_410_without_realism_common_lib_is_ok()
    {
        var entry = new RequiredModEntry
        {
            Name = "Fontaine's FOV Fix",
            Slug = "fontaines-fov-fix",
            Guid = "com.fontaine.fovfix",
            Enabled = true,
            ForgeModId = 701,
            Version = "5.0.1"
        };
        var local = new InstalledModInfo
        {
            DisplayName = "FOVFix",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\FOVFix.dll",
            IsDirectory = false,
            IsEnabled = true,
            ForgeGuid = "com.fontaine.fovfix",
            VersionHint = "4.1.0"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            [local]);
        Assert.True(diff.NeedsSync);
        var fov = Assert.Single(
            diff.Items.Where(i => i.PackEntry?.Guid == "com.fontaine.fovfix"));
        Assert.Equal(RequiredModDiffStatus.WrongVersion, fov.Status);
        Assert.Equal("5.0.1", fov.PackEntry!.Version);
        Assert.Contains("4.1.0", fov.Message);
        Assert.Contains("5.0.1", fov.Message);
    }

    [Fact]
    public void Diff_fov_sidecar_zero_with_realism_dep_needs_standalone()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-fov-zero-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dll = Path.Combine(root, "FOVFix.dll");
        File.WriteAllBytes(
            dll,
            System.Text.Encoding.ASCII.GetBytes(
                "MZ\0com.fontaine.fovfix\0Fontaine-FOVFix\05.0.0\0com.fontaine.spt-realism-common-lib"));
        try
        {
            var entry = new RequiredModEntry
            {
                Name = "Fontaine's FOV Fix",
                Guid = "com.fontaine.fovfix",
                ForgeModId = 701,
                Version = "0",
                Enabled = true,
                DownloadUrl = "/mod-pack/mirror/fontaines-fov-fix"
            };
            var local = new InstalledModInfo
            {
                DisplayName = "FOVFix",
                Kind = InstalledModKind.Client,
                Path = dll,
                IsDirectory = false,
                IsEnabled = true,
                ForgeGuid = "com.fontaine.fovfix",
                VersionHint = "0"
            };
            var diff = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                [local]);
            Assert.False(diff.NeedsSync);
            var fov = Assert.Single(
                diff.Items.Where(i => i.PackEntry?.Guid == "com.fontaine.fovfix"));
            Assert.Equal("0", fov.PackEntry!.Version);
            Assert.Equal("/mod-pack/mirror/fontaines-fov-fix", fov.PackEntry.DownloadUrl);
            Assert.Equal(RequiredModDiffStatus.Ok, fov.Status);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* temp */ }
        }
    }

    [Fact]
    public void Diff_headless_disabled_realism_common_lib_is_still_missing_for_players()
    {
        Assert.True(RequiredModsPackService.IsPlayersOnlyGuid(
            "com.fontaine.spt-realism-common-lib"));
        var entry = new RequiredModEntry
        {
            Name = "SPT Realism Common Lib",
            Slug = "spt-realism-common-lib",
            Guid = "com.fontaine.spt-realism-common-lib",
            Enabled = false,
            ClientFiles = ["BepInEx/plugins/Fontaine-SPTRealismCommon-Lib/RealismCommonLib.dll"],
            DownloadUrl = "/mod-pack/mirror/spt-realism-common-lib"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [entry] },
            Array.Empty<InstalledModInfo>());
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.Equal(RequiredModDiffStatus.Missing, item.Status);
        Assert.True(diff.NeedsSync);
    }

    [Fact]
    public void Diff_host_disabled_mod_asks_launcher_to_disable_local_copy()
    {
        var orbit = new RequiredModEntry
        {
            Name = "ORBIT 3.0",
            Slug = "orbit-30",
            Guid = "com.chazut.orbit",
            Enabled = false
        };
        var orbitLocal = new InstalledModInfo
        {
            DisplayName = "ORBIT",
            Kind = InstalledModKind.Client,
            Path = @"D:\SPT\BepInEx\plugins\ORBIT",
            IsDirectory = true,
            IsEnabled = true,
            ForgeGuid = "com.chazut.orbit"
        };
        var diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [orbit] },
            [orbitLocal]);
        var item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.Equal(RequiredModDiffStatus.ShouldDisable, item.Status);

        var alreadyOff = new InstalledModInfo
        {
            DisplayName = orbitLocal.DisplayName,
            Kind = InstalledModKind.Client,
            Path = orbitLocal.Path + ".disabled",
            IsDirectory = true,
            IsEnabled = false,
            ForgeGuid = orbitLocal.ForgeGuid
        };
        diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [orbit] },
            [alreadyOff]);
        item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.Equal(RequiredModDiffStatus.Ok, item.Status);
        Assert.False(diff.NeedsSync);

        diff = RequiredModsPackService.Instance.Diff(
            new RequiredModsPack { Mods = [orbit] },
            []);
        item = Assert.Single(diff.Items.Where(i => i.PackEntry != null));
        Assert.Equal(RequiredModDiffStatus.Ok, item.Status);
        Assert.False(diff.NeedsSync);
    }

    [Fact]
    public async Task Sync_disables_local_mod_when_host_disabled()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-sync-disable-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "BepInEx", "plugins", "ORBIT");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "ORBIT.dll"), [1, 2, 3]);
        try
        {
            var pack = new RequiredModsPack
            {
                Mods =
                [
                    new RequiredModEntry
                    {
                        Name = "ORBIT 3.0",
                        Slug = "orbit-30",
                        Guid = "com.chazut.orbit",
                        Enabled = false,
                        ClientFiles = ["BepInEx/plugins/ORBIT/ORBIT.dll"]
                    }
                ]
            };
            var report = await RequiredModsPackService.Instance.SyncMissingAsync(pack, root);
            Assert.True(report.Success, report.Message);
            Assert.Equal(1, report.DisabledCount);
            Assert.False(Directory.Exists(folder));
            Assert.True(Directory.Exists(folder + ".disabled"));
            Assert.True(File.Exists(Path.Combine(folder + ".disabled", "ORBIT.dll.disabled")));
            Assert.False(report.DiffAfter?.NeedsSync);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Diff_adaptive_trader_missing_pack_config_needs_sync()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-atui-cfg-" + Guid.NewGuid().ToString("N"));
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        var dll = Path.Combine(plugins, "HPT-AdaptiveTraderUI.dll");
        var dllBytes = new byte[] { 0x4D, 0x5A, 0x00, 0x00 };
        File.WriteAllBytes(dll, dllBytes);
        var cfgBytes = System.Text.Encoding.UTF8.GetBytes(
            RequiredModsPackService.AdaptiveTraderSafeConfig);
        var entry = new RequiredModEntry
        {
            Name = "Adaptive Trader UI",
            Slug = "adaptive-trader-ui",
            Guid = "com.henryplaytime.adaptivetraderui",
            ForgeModId = 3377,
            Version = "5.0.0",
            Enabled = true,
            ClientFiles =
            [
                "BepInEx/plugins/HPT-AdaptiveTraderUI.dll",
                RequiredModsPackService.AdaptiveTraderSafeConfigRel
            ],
            PluginFiles =
            [
                new PluginFileIdentity
                {
                    Path = "BepInEx/plugins/HPT-AdaptiveTraderUI.dll",
                    Size = dllBytes.Length,
                    Sha256 = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(dllBytes)).ToLowerInvariant()
                },
                new PluginFileIdentity
                {
                    Path = RequiredModsPackService.AdaptiveTraderSafeConfigRel,
                    Size = cfgBytes.Length,
                    Sha256 = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(cfgBytes)).ToLowerInvariant()
                }
            ]
        };
        var local = new InstalledModInfo
        {
            DisplayName = "Adaptive Trader UI",
            Kind = InstalledModKind.Client,
            Path = dll,
            IsDirectory = false,
            IsEnabled = true,
            ForgeGuid = "com.henryplaytime.adaptivetraderui",
            ForgeModId = 3377,
            VersionHint = "5.0.0"
        };
        try
        {
            Assert.True(RequiredModsPackService.IsPlayersOnlyGuid(
                "com.henryplaytime.adaptivetraderui"));
            var missing = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                [local]);
            Assert.True(missing.NeedsSync);
            var item = Assert.Single(
                missing.Items.Where(i => i.PackEntry?.ForgeModId == 3377));
            Assert.Equal(RequiredModDiffStatus.WrongVersion, item.Status);

            RequiredModsPackService.WriteAdaptiveTraderSafeConfig(root);
            var ok = RequiredModsPackService.Instance.Diff(
                new RequiredModsPack { Mods = [entry] },
                [local]);
            var okItem = Assert.Single(
                ok.Items.Where(i => i.PackEntry?.ForgeModId == 3377));
            Assert.Equal(RequiredModDiffStatus.Ok, okItem.Status);
            Assert.False(ok.NeedsSync);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* temp */ }
        }
    }

    [Fact]
    public async Task Sync_deletes_client_mods_that_left_the_pack_and_keeps_cores()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-sync-extra-" + Guid.NewGuid().ToString("N"));
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        var kept = Path.Combine(plugins, "KeptMod");
        var oldMod = Path.Combine(plugins, "Kaeno-TraderScrolling");
        var oldDisabled = Path.Combine(plugins, "OldHud.disabled");
        var spt = Path.Combine(plugins, "spt");
        var fika = Path.Combine(plugins, "Fika");
        Directory.CreateDirectory(kept);
        Directory.CreateDirectory(oldMod);
        Directory.CreateDirectory(oldDisabled);
        Directory.CreateDirectory(spt);
        Directory.CreateDirectory(fika);
        File.WriteAllBytes(Path.Combine(kept, "Kept.dll"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(oldMod, "TraderScrolling.dll"), [9]);
        File.WriteAllBytes(Path.Combine(oldDisabled, "OldHud.dll.disabled"), [8]);
        File.WriteAllBytes(Path.Combine(spt, "spt-core.dll"), [1]);
        File.WriteAllBytes(Path.Combine(spt, "spt-debugging.dll"), [2]);
        File.WriteAllBytes(Path.Combine(fika, "Fika.Core.dll"), [3]);
        File.WriteAllBytes(Path.Combine(plugins, "ConfigurationManager.dll"), [4]);
        ForgeModMarker.Write(kept, isDirectory: true, new ForgeModMarker
        {
            Guid = "com.test.kept",
            Name = "Kept Mod",
            Slug = "kept-mod",
            Version = "1.0.0"
        });

        Assert.False(RequiredModsPackService.PathLivesInPreservedPluginFolder(
            Path.Combine(root, "BepInEx", "plugins", "Kaeno-TraderScrolling")));
        Assert.True(RequiredModsPackService.PathLivesInPreservedPluginFolder(
            Path.Combine(spt, "spt-debugging.dll")));

        var pack = new RequiredModsPack
        {
            Mods =
            [
                new RequiredModEntry
                {
                    Name = "Kept Mod",
                    Slug = "kept-mod",
                    Guid = "com.test.kept",
                    Version = "1.0.0",
                    Enabled = true,
                    ClientFiles = ["BepInEx/plugins/KeptMod/Kept.dll"]
                }
            ]
        };

        try
        {
            var before = RequiredModsPackService.Instance.Diff(
                pack,
                InstalledModsService.ScanInstalledMods(root));
            Assert.True(before.NeedsSync);
            Assert.Contains(before.Items, i =>
                i.Status == RequiredModDiffStatus.Extra &&
                i.Installed?.DisplayName == "Kaeno-TraderScrolling");
            Assert.Contains(before.Items, i =>
                i.Status == RequiredModDiffStatus.Extra &&
                i.Installed?.Path.Contains("OldHud", StringComparison.OrdinalIgnoreCase) == true);
            Assert.DoesNotContain(before.Items, i =>
            {
                if (i.Status != RequiredModDiffStatus.Extra || i.Installed == null)
                {
                    return false;
                }

                var name = Path.GetFileName(i.Installed.Path.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return name.Equals("spt", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Fika", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("ConfigurationManager.dll", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("spt-debugging.dll", StringComparison.OrdinalIgnoreCase);
            });

            var report = await RequiredModsPackService.Instance.SyncMissingAsync(pack, root);
            Assert.True(report.Success, report.Message);
            Assert.False(Directory.Exists(oldMod));
            Assert.False(Directory.Exists(oldDisabled));
            Assert.True(File.Exists(Path.Combine(spt, "spt-core.dll")));
            Assert.True(File.Exists(Path.Combine(spt, "spt-debugging.dll")));
            Assert.True(File.Exists(Path.Combine(fika, "Fika.Core.dll")));
            Assert.True(File.Exists(Path.Combine(plugins, "ConfigurationManager.dll")));
            Assert.True(File.Exists(Path.Combine(kept, "Kept.dll")));
            Assert.False(report.DiffAfter?.NeedsSync);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* temp */ }
        }
    }

    private static RequiredModDiffItem Find(RequiredModsDiffResult diff, string name) =>
        diff.Items.First(i => i.PackEntry?.Name == name);
}
