using System.IO;
using SptLauncherWpf.Services;

namespace SptLauncherWpf.Tests;

public class InstalledModsServiceTests
{
    [Theory]
    [InlineData("MyMod", false)]
    [InlineData("MyMod.disabled", true)]
    [InlineData("Cool.dll.disabled", true)]
    [InlineData("Cool.dll", false)]
    public void IsDisabledName_detects_suffix(string name, bool expected)
    {
        Assert.Equal(expected, InstalledModsService.IsDisabledName(name));
    }

    [Theory]
    [InlineData("MyMod.disabled", "MyMod")]
    [InlineData("MyMod", "MyMod")]
    [InlineData("Cool.dll.disabled", "Cool.dll")]
    public void StripDisabledSuffix_removes_marker(string name, string expected)
    {
        Assert.Equal(expected, InstalledModsService.StripDisabledSuffix(name));
    }

    [Fact]
    public void GetDisabledPath_appends_suffix()
    {
        var path = Path.Combine(Path.GetTempPath(), "MyMod");
        var disabled = InstalledModsService.GetDisabledPath(path);
        Assert.Equal(Path.GetFullPath(path + InstalledModsService.DisabledSuffix), disabled);
    }

    [Fact]
    public void GetEnabledPath_removes_suffix()
    {
        var path = Path.Combine(Path.GetTempPath(), "MyMod.disabled");
        var enabled = InstalledModsService.GetEnabledPath(path);
        Assert.Equal(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "MyMod")), enabled);
    }

    [Fact]
    public void ScanInstalledMods_finds_server_and_client_including_disabled()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-mods-" + Guid.NewGuid().ToString("N"));
        var serverMods = Path.Combine(root, "SPT_Runtime", "user", "mods");
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        Directory.CreateDirectory(Path.Combine(serverMods, "ServerModA"));
        Directory.CreateDirectory(Path.Combine(serverMods, "ServerModB.disabled"));
        Directory.CreateDirectory(plugins);
        Directory.CreateDirectory(Path.Combine(plugins, "ClientFolder"));
        File.WriteAllText(Path.Combine(plugins, "LooseClient.dll"), "x");
        File.WriteAllText(Path.Combine(plugins, "LooseOff.dll.disabled"), "x");
        File.WriteAllText(Path.Combine(serverMods, "ServerModA", "package.json"),
            """{"name":"ServerModA","version":"1.2.3"}""");

        try
        {
            var mods = InstalledModsService.ScanInstalledMods(root);

            Assert.Contains(mods, m =>
                m.DisplayName == "ServerModA" &&
                m.Kind == InstalledModKind.Server &&
                m.IsEnabled &&
                m.VersionHint == "1.2.3");

            Assert.Contains(mods, m =>
                m.DisplayName == "ServerModB" &&
                m.Kind == InstalledModKind.Server &&
                !m.IsEnabled);

            Assert.Contains(mods, m =>
                m.DisplayName == "ClientFolder" &&
                m.Kind == InstalledModKind.Client &&
                m.IsEnabled &&
                m.IsDirectory);

            Assert.Contains(mods, m =>
                m.DisplayName == "LooseClient" &&
                m.Kind == InstalledModKind.Client &&
                m.IsEnabled &&
                !m.IsDirectory);

            Assert.Contains(mods, m =>
                m.DisplayName == "LooseOff" &&
                m.Kind == InstalledModKind.Client &&
                !m.IsEnabled);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SetEnabled_renames_folder_to_disabled_and_back()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-toggle-" + Guid.NewGuid().ToString("N"));
        var modDir = Path.Combine(root, "user", "mods", "ToggleMe");
        Directory.CreateDirectory(modDir);
        File.WriteAllText(Path.Combine(modDir, "package.json"), "{}");

        try
        {
            var mod = new InstalledModInfo
            {
                DisplayName = "ToggleMe",
                Path = modDir,
                Kind = InstalledModKind.Server,
                IsEnabled = true,
                IsDirectory = true
            };

            var disabled = InstalledModsService.SetEnabled(mod, enabled: false);
            Assert.False(disabled.IsEnabled);
            Assert.True(Directory.Exists(disabled.Path));
            Assert.False(Directory.Exists(modDir));
            Assert.EndsWith(".disabled", disabled.Path, StringComparison.OrdinalIgnoreCase);

            var enabled = InstalledModsService.SetEnabled(disabled, enabled: true);
            Assert.True(enabled.IsEnabled);
            Assert.True(Directory.Exists(enabled.Path));
            Assert.Equal(Path.GetFullPath(modDir), Path.GetFullPath(enabled.Path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SetEnabled_client_folder_disables_inner_dlls_for_bepinex()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-orbit-dll-" + Guid.NewGuid().ToString("N"));
        var modDir = Path.Combine(root, "BepInEx", "plugins", "ORBIT");
        Directory.CreateDirectory(modDir);
        var dll = Path.Combine(modDir, "ORBIT.dll");
        File.WriteAllBytes(dll, [1, 2, 3]);

        try
        {
            var disabled = InstalledModsService.SetEnabled(
                new InstalledModInfo
                {
                    DisplayName = "ORBIT",
                    Path = modDir,
                    Kind = InstalledModKind.Client,
                    IsEnabled = true,
                    IsDirectory = true
                },
                enabled: false);

            Assert.False(File.Exists(Path.Combine(disabled.Path, "ORBIT.dll")));
            Assert.True(File.Exists(Path.Combine(disabled.Path, "ORBIT.dll.disabled")));

            var enabled = InstalledModsService.SetEnabled(disabled, enabled: true);
            Assert.True(File.Exists(Path.Combine(enabled.Path, "ORBIT.dll")));
            Assert.False(File.Exists(Path.Combine(enabled.Path, "ORBIT.dll.disabled")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ScanInstalledMods_heals_disabled_folder_that_still_has_live_dlls()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-heal-dll-" + Guid.NewGuid().ToString("N"));
        var modDir = Path.Combine(root, "BepInEx", "plugins", "ORBIT.disabled");
        Directory.CreateDirectory(modDir);
        File.WriteAllBytes(Path.Combine(modDir, "ORBIT.dll"), [1, 2, 3]);

        try
        {
            InstalledModsService.ScanInstalledMods(root);
            Assert.False(File.Exists(Path.Combine(modDir, "ORBIT.dll")));
            Assert.True(File.Exists(Path.Combine(modDir, "ORBIT.dll.disabled")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ScanInstalledMods_collapses_multi_dll_forge_package()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-mods-group-" + Guid.NewGuid().ToString("N"));
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);

        var dllA = Path.Combine(plugins, "Tyfon.UIFixes.dll");
        var dllB = Path.Combine(plugins, "Tyfon.UIFixes.Net.dll");
        File.WriteAllText(dllA, "a");
        File.WriteAllText(dllB, "b");

        var marker = new ForgeModMarker
        {
            ForgeModId = 321,
            Guid = "tyfon.uifixes",
            Name = "UI Fixes",
            Version = "6.0.1",
            Slug = "ui-fixes"
        };
        ForgeModMarker.Write(dllA, isDirectory: false, marker);
        ForgeModMarker.Write(dllB, isDirectory: false, marker);

        try
        {
            var mods = InstalledModsService.ScanInstalledMods(root);
            var uiFixes = Assert.Single(mods, m => m.DisplayName == "UI Fixes");
            Assert.Equal(2, uiFixes.AllPaths.Count);
            Assert.Contains(dllA, uiFixes.AllPaths);
            Assert.Contains(dllB, uiFixes.AllPaths);
            Assert.Equal("6.0.1", uiFixes.VersionHint);
            Assert.Equal(321, uiFixes.ForgeModId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Scan_fov_sidecar_zero_reads_bepinplugin_version()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-fov-scan-" + Guid.NewGuid().ToString("N"));
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        var dll = Path.Combine(plugins, "FOVFix.dll");
        File.WriteAllBytes(
            dll,
            System.Text.Encoding.ASCII.GetBytes(
                "MZ\0com.fontaine.fovfix\0Fontaine-FOVFix\05.0.0\0com.fontaine.spt-realism-common-lib"));
        ForgeModMarker.Write(dll, isDirectory: false, new ForgeModMarker
        {
            ForgeModId = 701,
            Guid = "com.fontaine.fovfix",
            Name = "Fontaine's FOV Fix",
            Slug = "fontaines-fov-fix",
            Version = "0"
        });

        try
        {
            var mod = Assert.Single(
                InstalledModsService.ScanInstalledMods(root)
                    .Where(m => m.Kind == InstalledModKind.Client));
            Assert.Equal("5.0.0", mod.VersionHint);
            Assert.True(InstalledModsService.DllContainsAscii(
                dll, "com.fontaine.spt-realism-common-lib"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Scan_keeps_sidecar_when_plugin_folder_does_not_contain_slug()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-mods-sidecar-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "BepInEx", "plugins", "MoreBotsPlugin");
        Directory.CreateDirectory(dir);
        ForgeModMarker.Write(dir, isDirectory: true, new ForgeModMarker
        {
            ForgeModId = 2426,
            Name = "MoreBotsAPI",
            Slug = "morebotsapi",
            Guid = "com.morebotsapi.tacticaltoaster",
            Version = "2.1.1"
        });

        try
        {
            var mod = Assert.Single(
                InstalledModsService.ScanInstalledMods(root).Where(m => m.Kind == InstalledModKind.Client));
            Assert.Equal("2.1.1", mod.VersionHint);
            Assert.Equal(2426, mod.ForgeModId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Uninstall_removes_all_related_loose_plugins()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-mods-rm-" + Guid.NewGuid().ToString("N"));
        var plugins = Path.Combine(root, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        var dllA = Path.Combine(plugins, "A.dll");
        var dllB = Path.Combine(plugins, "B.dll");
        File.WriteAllText(dllA, "a");
        File.WriteAllText(dllB, "b");
        var marker = new ForgeModMarker { ForgeModId = 1, Name = "Pack", Version = "1.0.0" };
        ForgeModMarker.Write(dllA, isDirectory: false, marker);
        ForgeModMarker.Write(dllB, isDirectory: false, marker);

        try
        {
            var mod = Assert.Single(InstalledModsService.ScanInstalledMods(root));
            InstalledModsService.Uninstall(mod);
            Assert.False(File.Exists(dllA));
            Assert.False(File.Exists(dllB));
            Assert.False(File.Exists(ForgeModMarker.GetMarkerPathForFile(dllA)));
            Assert.False(File.Exists(ForgeModMarker.GetMarkerPathForFile(dllB)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Scan_does_not_list_content_backport_mainmenu_as_its_own_mod()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-backport-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "BepInEx", "plugins", "WTT-ContentBackportClient");
        Directory.CreateDirectory(dir);
        var marker = """
            {"forgeModId":2512,"guid":"com.wtt.contentbackport","slug":"wtt-content-backport","name":"WTT - Content Backport","version":"2.0.7"}
            """;
        File.WriteAllText(Path.Combine(dir, ".forge-mod.json"), marker);
        File.WriteAllText(Path.Combine(dir, "WTT-ContentBackportClient.dll"), "client");
        File.WriteAllText(Path.Combine(dir, "WTT-ContentBackportClient.dll.forge-mod.json"), marker);
        File.WriteAllText(Path.Combine(dir, "WTT-ContentBackport-MainMenu.dll"), "menu");
        File.WriteAllText(Path.Combine(dir, "WTT-ContentBackport-MainMenu.dll.forge-mod.json"), marker);
        try
        {
            Assert.False(InstalledModsService.IsForeignPluginDllInFolder(
                dir, Path.Combine(dir, "WTT-ContentBackport-MainMenu.dll")));
            var mods = InstalledModsService.ScanInstalledMods(root)
                .Where(m => m.Kind == InstalledModKind.Client)
                .ToList();
            Assert.Single(mods);
            Assert.True(mods[0].IsDirectory);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void ScanInstalledMods_lists_bodydrag_dll_inside_keepmealive_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "spt-kma-nested-" + Guid.NewGuid().ToString("N"));
        var kma = Path.Combine(root, "BepInEx", "plugins", "KeepMeAlive");
        var fika = Path.Combine(root, "BepInEx", "plugins", "Fika");
        Directory.CreateDirectory(kma);
        Directory.CreateDirectory(fika);
        File.WriteAllText(Path.Combine(kma, "KeepMeAlive.dll"), "kma");
        File.WriteAllText(Path.Combine(kma, "KMABodyDrag.dll"), "drag");
        File.WriteAllText(Path.Combine(fika, "Fika.Core.dll"), "fika");

        try
        {
            var mods = InstalledModsService.ScanInstalledMods(root)
                .Where(m => m.Kind == InstalledModKind.Client)
                .ToList();
            Assert.Contains(mods, m => m.IsDirectory && m.Path == kma);
            Assert.Contains(mods, m =>
                !m.IsDirectory &&
                m.Path.EndsWith("KMABodyDrag.dll", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(mods, m =>
                !m.IsDirectory &&
                m.Path.EndsWith("KeepMeAlive.dll", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(mods, m =>
                !m.IsDirectory &&
                m.Path.EndsWith("Fika.Core.dll", StringComparison.OrdinalIgnoreCase));
            Assert.True(InstalledModsService.IsForeignPluginDllInFolder(
                kma, Path.Combine(kma, "KMABodyDrag.dll")));
            Assert.False(InstalledModsService.IsForeignPluginDllInFolder(
                kma, Path.Combine(kma, "KeepMeAlive.dll")));
            Assert.False(InstalledModsService.MarkerBelongsToInstall(
                new ForgeModMarker
                {
                    Name = "KeepMeAlive BodyDrag",
                    Slug = "kma-bodydrag",
                    Guid = "com.keepmealive.bodydrag",
                    Version = "1.2.1"
                },
                kma));
            Assert.True(InstalledModsService.MarkerBelongsToInstall(
                new ForgeModMarker
                {
                    Name = "K.M.A. - Fika",
                    Slug = "kma-fika",
                    Guid = "com.keepmealive.fika",
                    Version = "1.2.1"
                },
                kma));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
