using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using JetBrains.Annotations;
using ServerSync;

namespace DropNSpawn;

[BepInPlugin(ModGUID, ModName, ModVersion)]
[BepInDependency("expand_world_data", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PathOfValheimanSpawnCompatibility.Guid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("sighsorry.CreatureManager", BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(RagdollSetupMonsterInstantLootDropPatch.EpicLootGuid, BepInDependency.DependencyFlags.SoftDependency)]
/// <summary>
/// Unity entrypoint and top-level wiring for the runtime platform.
/// Owns lifecycle delegation only; coordinators and domain runtimes own the actual mutable platform state.
/// </summary>
public class DropNSpawnPlugin : BaseUnityPlugin
{
    [Flags]
    internal enum ReloadDomain
    {
        None = 0,
        Object = 1 << 0,
        Character = 1 << 1,
        Spawner = 1 << 2,
        SpawnSystem = 1 << 3,
        Event = 1 << 4,
        Dungeon = 1 << 5,
        PersistentEvent = 1 << 6,
        All = Object | Character | Spawner | SpawnSystem | Event | Dungeon | PersistentEvent
    }

    internal const string ModName = "DropNSpawn";
    internal const string YamlFilePrefix = "DNS";
    internal const string ModVersion = "1.5.4";
    internal const string Author = "sighsorry";
    private const string ModGUID = $"{Author}.{ModName}";
    private static string ConfigFileName = $"{ModGUID}.cfg";
    private static string ConfigFileFullPath = Paths.ConfigPath + Path.DirectorySeparatorChar + ConfigFileName;
    internal static string YamlConfigDirectoryPath => Path.Combine(Paths.ConfigPath, ModName);
    internal static string YamlRulesWatcherPattern => $"{YamlFilePrefix}_*.*";
    internal static string CurrentConfigFileName => ConfigFileName;
    internal static string CurrentConfigFileFullPath => ConfigFileFullPath;
    internal static DropNSpawnPlugin? Instance { get; private set; }
    private readonly Harmony _harmony = new(ModGUID);
    public static readonly ManualLogSource DropNSpawnLogger = BepInEx.Logging.Logger.CreateLogSource(ModName);
    private static ConfigSync? _configSync;
    internal static ConfigSync ConfigSync => _configSync ?? throw new InvalidOperationException("ServerSync has not been initialized yet.");
    private PluginReloadCoordinator? _reloadCoordinator;
    private PluginRuntimeWorkCoordinator? _runtimeWorkCoordinator;

    public enum Toggle
    {
        On = 1,
        Off = 0
    }

    public void Awake()
    {
        EnsureServerSyncInitialized();
        Instance = this;
        new PluginBootstrapCoordinator(this).Run();
    }

    private void Update()
    {
        _runtimeWorkCoordinator?.ProcessUpdateFrame();
        DungeonSpawnManager.Tick();
        PersistentEventOverrides.Tick();
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }

        try
        {
            SaveWithRespectToConfigSet();
        }
        finally
        {
            PluginBootstrapCoordinator.DetachReloadAndManifestHandlers(this);
            PathOfValheimanSpawnCompatibility.Shutdown(_harmony);
            VneiCompatibility.Shutdown(this);
            _runtimeWorkCoordinator?.Dispose();
            _runtimeWorkCoordinator = null;
            _reloadCoordinator?.Dispose();
            _reloadCoordinator = null;
            CharacterDropManager.ResetWorldRuntimeState();
            SpawnerGlobalConfig.Dispose();
            PluginBoundSettings.Clear();

            EventManager.Dispose();
            DungeonSpawnManager.Dispose();
            PersistentEventOverrides.Dispose();
            NetworkPayloadSyncSupport.Shutdown();
        }
    }

    private static void EnsureServerSyncInitialized()
    {
        if (_configSync != null)
        {
            return;
        }

        ConfigSync configSync = new(ModGUID)
        {
            DisplayName = ModName,
            CurrentVersion = ModVersion,
            MinimumRequiredVersion = ModVersion
        };

        _configSync = configSync;
    }

    internal void SaveWithRespectToConfigSet(bool reload = false, bool save = true)
    {
        bool originalSaveOnSet = Config.SaveOnConfigSet;
        Config.SaveOnConfigSet = false;
        try
        {
            if (reload)
            {
                Config.Reload();
            }

            if (save)
            {
                Config.Save();
            }
        }
        finally
        {
            Config.SaveOnConfigSet = originalSaveOnSet;
        }
    }

    internal static bool IsSourceOfTruth => ConfigSync.IsSourceOfTruth;

    // ServerSync also reports local authority on a joining client until the first sync.
    internal static bool CanAutoRefreshReferences => IsRuntimeServer() && IsSourceOfTruth;

    internal static bool IsRuntimeServer()
    {
        return ZNet.instance != null && ZNet.instance.IsServer();
    }

    internal static void QueueGameDataRefresh(ReloadDomain domains, string source)
    {
        Instance?._runtimeWorkCoordinator?.QueueGameDataRefresh(domains, source);
    }

    internal static bool IsGameDataRefreshDeferred(ReloadDomain domain)
    {
        return Instance?._runtimeWorkCoordinator?.IsGameDataRefreshDeferred(domain) == true;
    }

    internal Harmony HarmonyInstance => _harmony;

    internal PluginReloadCoordinator? ReloadCoordinator
    {
        get => _reloadCoordinator;
        set => _reloadCoordinator = value;
    }

    internal PluginRuntimeWorkCoordinator? RuntimeWorkCoordinator
    {
        get => _runtimeWorkCoordinator;
        set => _runtimeWorkCoordinator = value;
    }

    #region ConfigOptions

    internal ConfigEntry<T> BindConfigEntry<T>(string group, string name, T value, ConfigDescription description, bool synchronizedSetting = true, int? configManagerOrder = null, string? displayName = null)
    {
        ConfigDescription extendedDescription = new(
            description.Description + (synchronizedSetting ? " [Synced with Server]" : " [Not Synced with Server]"),
            description.AcceptableValues,
            BuildConfigDescriptionTags(group, description.Tags, configManagerOrder, displayName));
        ConfigEntry<T> configEntry = Config.Bind(group, name, value, extendedDescription);
        //var configEntry = Config.Bind(group, name, value, description);

        SyncedConfigEntry<T> syncedConfigEntry = ConfigSync.AddConfigEntry(configEntry);
        syncedConfigEntry.SynchronizedConfig = synchronizedSetting;

        return configEntry;
    }

    internal ConfigEntry<T> BindConfigEntry<T>(string group, string name, T value, string description, bool synchronizedSetting = true, int? configManagerOrder = null, string? displayName = null)
    {
        return BindConfigEntry(group, name, value, new ConfigDescription(description), synchronizedSetting, configManagerOrder, displayName);
    }

    private class ConfigurationManagerAttributes
    {
        [UsedImplicitly] public int? CategoryOrder;
        [UsedImplicitly] public int? Order = null!;
        [UsedImplicitly] public bool? Browsable = null!;
        [UsedImplicitly] public string? Category = null!;
        [UsedImplicitly] public string? DispName;
        [UsedImplicitly] public Action<ConfigEntryBase>? CustomDrawer = null!;
    }

    private static object[] BuildConfigDescriptionTags(string group, object[]? existingTags, int? configManagerOrder, string? displayName)
    {
        // ConfigManager sorts categories by descending priority, independently of entry Order.
        int separator = group.IndexOf(" - ", StringComparison.Ordinal);
        int? categoryOrder = separator > 0 && int.TryParse(group.Substring(0, separator), out int number) && number > 0
            ? -number : null;
        if (!categoryOrder.HasValue && !configManagerOrder.HasValue && displayName == null)
        {
            return existingTags ?? Array.Empty<object>();
        }

        return (existingTags ?? Array.Empty<object>())
            .Concat(new object[]
            {
                new ConfigurationManagerAttributes
                {
                    CategoryOrder = categoryOrder,
                    Order = configManagerOrder,
                    DispName = displayName
                }
            })
            .ToArray();
    }

    #endregion
}

public static class ToggleExtentions
{
    extension(DropNSpawnPlugin.Toggle value)
    {
        public bool IsOn()
        {
            return value == DropNSpawnPlugin.Toggle.On;
        }

        public bool IsOff()
        {
            return value == DropNSpawnPlugin.Toggle.Off;
        }
    }
}
