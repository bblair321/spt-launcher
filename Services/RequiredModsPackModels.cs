using System.Text.Json.Serialization;

namespace SptLauncherWpf.Services
{
    public sealed class RequiredModsPack
    {
        [JsonPropertyName("sptVersion")]
        public string? SptVersion { get; set; }

        [JsonPropertyName("fikaVersion")]
        public string? FikaVersion { get; set; }

        [JsonPropertyName("updatedAt")]
        public string? UpdatedAt { get; set; }

        [JsonPropertyName("instanceId")]
        public string? InstanceId { get; set; }

        [JsonPropertyName("mods")]
        public List<RequiredModEntry> Mods { get; set; } = new();

        [JsonPropertyName("fikaConfigPath")]
        public string? FikaConfigPath { get; set; }

        [JsonPropertyName("fikaSynced")]
        public bool? FikaSynced { get; set; }

        [JsonPropertyName("fikaMessage")]
        public string? FikaMessage { get; set; }

        [JsonPropertyName("packPath")]
        public string? PackPath { get; set; }

        [JsonPropertyName("sptPackUrlPath")]
        public string? SptPackUrlPath { get; set; }

        [JsonPropertyName("sptHttpModInstalled")]
        public bool? SptHttpModInstalled { get; set; }

        [JsonPropertyName("sptHttpModMessage")]
        public string? SptHttpModMessage { get; set; }
    }

    public sealed class RequiredModEntry
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("slug")]
        public string? Slug { get; set; }

        [JsonPropertyName("forgeModId")]
        public int? ForgeModId { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("guid")]
        public string? Guid { get; set; }

        /// <summary>Companion BepInPlugin GUIDs in the same zip (LootNet.fika, …).</summary>
        [JsonPropertyName("extraGuids")]
        public List<string>? ExtraGuids { get; set; }

        [JsonPropertyName("clientFiles")]
        public List<string>? ClientFiles { get; set; }

        [JsonPropertyName("downloadUrl")]
        public string? DownloadUrl { get; set; }

        [JsonPropertyName("pageUrl")]
        public string? PageUrl { get; set; }

        /// <summary>direct | blairsWorkshopJson</summary>
        [JsonPropertyName("downloadKind")]
        public string? DownloadKind { get; set; }

        /// <summary>Host primary plugin DLL size. Sync when local file length differs.</summary>
        [JsonPropertyName("pluginFileSize")]
        public long? PluginFileSize { get; set; }

        /// <summary>Host plugin DLL identities (path/size/sha256). Prefer over pluginFileSize.</summary>
        [JsonPropertyName("pluginFiles")]
        public List<PluginFileIdentity>? PluginFiles { get; set; }

        /// <summary>
        /// Host enabled flag. Missing/null in older packs means enabled.
        /// False = launcher should disable the local install, not download it.
        /// </summary>
        [JsonPropertyName("enabled")]
        public bool? Enabled { get; set; }

        public bool IsEnabledOnHost => Enabled != false;

        public string DisplayName =>
            !string.IsNullOrWhiteSpace(Name) ? Name! :
            !string.IsNullOrWhiteSpace(Slug) ? Slug! :
            ForgeModId is int id ? $"Mod {id}" :
            !string.IsNullOrWhiteSpace(Guid) ? Guid! :
            "Unknown mod";

        /// <summary>Auto-sync needs Forge id or a hosted downloadUrl.</summary>
        public bool CanAutoInstall =>
            ForgeModId is > 0 ||
            !string.IsNullOrWhiteSpace(DownloadUrl);
    }

    public sealed class PluginFileIdentity
    {
        [JsonPropertyName("path")]
        public string? Path { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("sha256")]
        public string? Sha256 { get; set; }
    }

    public enum RequiredModDiffStatus
    {
        Ok,
        Missing,
        WrongVersion,
        ShouldDisable,
        ManualFix,
        Extra
    }

    public sealed class RequiredModDiffItem
    {
        public RequiredModDiffStatus Status { get; init; }
        public RequiredModEntry? PackEntry { get; init; }
        public InstalledModInfo? Installed { get; init; }
        public string Message { get; init; } = "";
    }

    public sealed class RequiredModsDiffResult
    {
        public RequiredModsPack Pack { get; init; } = new();
        public IReadOnlyList<RequiredModDiffItem> Items { get; init; } = Array.Empty<RequiredModDiffItem>();

        public int OkCount => Items.Count(i => i.Status == RequiredModDiffStatus.Ok);
        public int MissingCount => Items.Count(i => i.Status == RequiredModDiffStatus.Missing);
        public int WrongVersionCount => Items.Count(i => i.Status == RequiredModDiffStatus.WrongVersion);
        public int ShouldDisableCount => Items.Count(i => i.Status == RequiredModDiffStatus.ShouldDisable);
        public int ManualFixCount => Items.Count(i => i.Status == RequiredModDiffStatus.ManualFix);
        public int ExtraCount => Items.Count(i => i.Status == RequiredModDiffStatus.Extra);

        public bool NeedsSync =>
            MissingCount > 0 || WrongVersionCount > 0 || ShouldDisableCount > 0 || ExtraCount > 0;
        public bool IsReady => !NeedsSync && ManualFixCount == 0;
        public bool HasBlockingIssues => NeedsSync;
    }

    public sealed class RequiredModsSyncProgress
    {
        public string Message { get; init; } = "";
        public int Current { get; init; }
        public int Total { get; init; }
    }

    public sealed class RequiredModsSyncReport
    {
        public bool Success { get; init; }
        public string Message { get; init; } = "";
        public int InstalledCount { get; init; }
        public int DisabledCount { get; init; }
        public int SkippedServerOnlyCount { get; init; }
        public int FailedCount { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public RequiredModsDiffResult? DiffAfter { get; init; }
    }
}
