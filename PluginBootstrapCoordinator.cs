using System;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;

namespace DropNSpawn;

/// <summary>
/// Startup coordinator that binds configuration, creates platform coordinators, and brings runtime systems online.
/// It does not own reload or per-domain runtime state after bootstrap completes.
/// </summary>
internal sealed class PluginBootstrapCoordinator
{
    private readonly DropNSpawnPlugin _host;

    internal PluginBootstrapCoordinator(DropNSpawnPlugin host)
    {
        _host = host;
    }

    internal void Run()
    {
        ExpandWorldDataCompatibility.DetectDependency();
        PluginManifestCoordinator.Initialize(DropNSpawnPlugin.ConfigSync);
        PersistentEventOverrides.Initialize(DropNSpawnPlugin.ConfigSync);

        bool saveOnSet = _host.Config.SaveOnConfigSet;
        _host.Config.SaveOnConfigSet = false;
        try
        {
            BindConfigurationEntries();
            InitializeCoordinators();
            AttachReloadAndManifestHandlers();
            PathOfValheimanSpawnCompatibility.Initialize(_host.HarmonyInstance);
            InitializeRuntimeSystems();
            ApplyPatchesAndWatchers();
            _host.Config.Save();
        }
        finally
        {
            if (saveOnSet)
            {
                _host.Config.SaveOnConfigSet = saveOnSet;
            }
        }
    }

    private void BindConfigurationEntries()
    {
        PluginBoundSettings.ServerConfigLocked = _host.BindConfigEntry(
            "1 - General",
            "Lock Configuration",
            DropNSpawnPlugin.Toggle.On,
            "If on, the configuration is locked and can be changed by server admins only.",
            configManagerOrder: 800);
        PluginBoundSettings.DisableGlobalKeySpawnSystemEntriesInLowTierBiomes = _host.BindConfigEntry(
            "1 - General",
            "Disable global key SpawnSystem entries in low tier biomes",
            DropNSpawnPlugin.Toggle.Off,
            "If on, SpawnSystem entries with requiredGlobalKey in Meadows, BlackForest, Swamp, Mountain, or Plains are disabled globally. This prevents global keys from making high tier monsters appear in low tier biomes.",
            synchronizedSetting: true,
            configManagerOrder: 700);
        SpawnerGlobalConfig.Bind(_host);
        PluginBoundSettings.DungeonSpawnDiagnostics = _host.BindConfigEntry(
            "1 - General",
            "Dungeon spawn diagnostics",
            DropNSpawnPlugin.Toggle.Off,
            "Log bounded dungeon spawn diagnostics every 30 seconds. Local only: enable separately on the server and the clients reproducing the issue. Does not change spawn rules. Includes limited position/collider samples; turn off after testing.",
            synchronizedSetting: false,
            configManagerOrder: -100);
        CharacterDropGlobalConfig.Bind(_host);
        PluginBoundSettings.StackResourceDrops = _host.BindConfigEntry(
            "3 - Object",
            "Stack resource drops",
            DropNSpawnPlugin.Toggle.Off,
            "Stack matching items from one felled tree, split log, mined section or broken object (such as a barrel or stump). Does not change drop rolls or stack picked crops. Requires Enable Object Overrides.",
            synchronizedSetting: true,
            configManagerOrder: 200);
        PluginBoundSettings.StackHarvestDrops = _host.BindConfigEntry(
            "3 - Object",
            "Stack harvest drops",
            DropNSpawnPlugin.Toggle.Off,
            "Stack matching items from one picked plant, including its extra drops. Does not change harvest rolls, combine different plants or collect nearby items. Requires Enable Object Overrides.",
            synchronizedSetting: true,
            configManagerOrder: 100);
        PluginBoundSettings.ObjectStackItemBlacklist = _host.BindConfigEntry(
            "3 - Object",
            "Stack item blacklist",
            "",
            "Dropped item prefab names that keep their original drop quantities and are never grouped by Stack resource drops or Stack harvest drops. Use item names (e.g. Wood, Carrot), not tree, rock or plant names. Comma-separated, case-insensitive. Empty excludes nothing. Does not affect character loot.",
            synchronizedSetting: true,
            configManagerOrder: 90);
        EventGlobalConfig.Bind(_host);
        PluginBoundSettings.WorldSpawnIntervalMultiplier = BindSpawnMultiplier("Spawn interval multiplier", "Scale the time between spawn checks. 0.5 halves the wait; 2 doubles it. Values below 0.01 are ignored. This does not change spawn chance.", 300, new IntervalMultiplierRange());
        PluginBoundSettings.WorldMaxSpawnedMultiplier = BindSpawnMultiplier("Max spawned multiplier", "Scale each rule's nearby prefab cap. Positive caps round to at least 1; an unlimited cap (0) stays unlimited.", 200);
        PluginBoundSettings.WorldGroupSizeMultiplier = BindSpawnMultiplier("Group size multiplier", "Scale both ends of the group size range per attempt. Counts round to nearest, halves up, with a minimum of 1.", 100);
        BindDomainConfigurationEntries();
    }

    private ConfigEntry<float> BindSpawnMultiplier(string key, string description, int order, AcceptableValueRange<float>? range = null) =>
        _host.BindConfigEntry("5 - World Spawns", key, 1f, new ConfigDescription(description +
            " Requires Enable SpawnSystem Overrides. DNS_spawnsystem.globaltweaks.yml can replace this multiplier per biome.",
            range ?? new AcceptableValueRange<float>(0.1f, 10f)), synchronizedSetting: true, configManagerOrder: order);

    private sealed class IntervalMultiplierRange : AcceptableValueRange<float>
    {
        public IntervalMultiplierRange() : base((float)SpawnSystemManager.MinimumIntervalMultiplier, 10f) { }

        public override object Clamp(object value)
        {
            if ((float)value >= MinValue) return base.Clamp(value);
            // BepInEx normally substitutes the minimum here, silently selecting the fastest rate.
            float previous = PluginBoundSettings.WorldSpawnIntervalMultiplier?.Value ?? 1f;
            DropNSpawnPlugin.DropNSpawnLogger.LogWarning($"Ignored Spawn interval multiplier {value}; minimum is 0.01. Keeping {previous}.");
            return previous;
        }
    }

    private void BindDomainConfigurationEntries()
    {
        PluginBoundSettings.EnableCharacterOverrides = _host.BindConfigEntry(
            "99 - Domains",
            "Enable Character Overrides",
            DropNSpawnPlugin.Toggle.On,
            "Apply DNS creature-drop YAML. Off removes DNS overrides and keeps your YAML files; DNS stacking and nearby OnePerPlayer adjustments also stop.\n" +
            "Use Off if Drop That! or MonsterDB manages creature drops. MonsterDB stat or appearance edits alone do not require Off.\n" +
            "Global loot scaling, instant loot and the recent player-aligned damage requirement have their own settings under 2 - Character.",
            synchronizedSetting: true,
            configManagerOrder: 700);
        PluginBoundSettings.EnableObjectOverrides = _host.BindConfigEntry(
            "99 - Domains",
            "Enable Object Overrides",
            DropNSpawnPlugin.Toggle.On,
            "Apply DNS YAML to chests, pickables, trees, rocks and other objects. Off removes DNS overrides and keeps your YAML files.\n" +
            "Use Off if Drop That! manages object loot. You can keep Character Overrides on if DNS still manages creature drops.",
            synchronizedSetting: true,
            configManagerOrder: 600);
        PluginBoundSettings.EnableSpawnerOverrides = _host.BindConfigEntry(
            "99 - Domains",
            "Enable Spawner Overrides",
            DropNSpawnPlugin.Toggle.On,
            "Apply DNS SpawnArea and CreatureSpawner settings. Off removes DNS overrides and keeps your YAML files.\n" +
            "Use Off if Spawn That! or MonsterDB manages these local spawners. Normal world spawns have a separate switch: Enable SpawnSystem Overrides.",
            synchronizedSetting: true,
            configManagerOrder: 500);
        PluginBoundSettings.EnableSpawnSystemOverrides = _host.BindConfigEntry(
            "99 - Domains",
            "Enable SpawnSystem Overrides",
            DropNSpawnPlugin.Toggle.On,
            "Use DNS YAML for normal world spawns. Off restores the captured spawn lists and disables world spawn multipliers (5 - World Spawns and biome YAML), extended global key checks and natural spawn limit correction. Your YAML files stay on disk.\n" +
            "Use Off if Spawn That! or MonsterDB manages world spawns.\n" +
            "With Path of Valheiman, On suppresses its natural spawn density adjustment; Off allows it. Restart the server and game clients after switching control.\n" +
            "Keep On if DNS manages world spawns alongside Expand World Data. Off does not turn EWD's overlapping spawn feature back on.",
            synchronizedSetting: true,
            configManagerOrder: 300);
        PluginBoundSettings.AutoImportUnconfiguredSpawnPrefabs = _host.BindConfigEntry(
            "99 - Domains",
            "Auto-import missing SpawnSystem prefabs",
            DropNSpawnPlugin.Toggle.On,
            "On the host/server, import original world spawn rules for prefabs missing from all active SpawnSystem YAML. A row with enabled: false prevents import. Removing a prefab's last row lets it return, except when the entire table is explicitly empty ([]). Off does not remove previously imported rows. Requires Enable SpawnSystem Overrides.",
            synchronizedSetting: true,
            configManagerOrder: 290);
        PluginBoundSettings.EnableEventOverrides = _host.BindConfigEntry(
            "99 - Domains",
            "Enable Event Overrides",
            DropNSpawnPlugin.Toggle.On,
            "Apply DNS raid definitions from YAML. Off removes DNS YAML overrides and keeps your files. Use Off if Custom Raids manages raids.\n" +
            "Settings under 4 - Events still apply: with Custom Raids, use Vanilla scheduling, Default event player base = Off, Event duration multiplier = 1, and matching chance/interval settings.\n" +
            "Expand World Data users do not need to turn this off for DNS raids. Off does not re-enable EWD events.",
            synchronizedSetting: true,
            configManagerOrder: 200);
    }

    private void InitializeCoordinators()
    {
        _host.RuntimeWorkCoordinator = new PluginRuntimeWorkCoordinator(_host);
        _host.ReloadCoordinator = new PluginReloadCoordinator(
            _host,
            PluginBoundSettings.EnableObjectOverrides!,
            PluginBoundSettings.EnableCharacterOverrides!,
            PluginBoundSettings.EnableSpawnerOverrides!,
            PluginBoundSettings.EnableSpawnSystemOverrides!,
            PluginBoundSettings.EnableEventOverrides!);
    }

    private void AttachReloadAndManifestHandlers()
    {
        _ = DropNSpawnPlugin.ConfigSync.AddLockingConfigEntry(PluginBoundSettings.ServerConfigLocked!);
        DropNSpawnPlugin.ConfigSync.SourceOfTruthChanged += _host.ReloadCoordinator!.HandleSourceOfTruthChanged;
        _host.ReloadCoordinator.AttachDomainToggleHandlers();
        PluginBoundSettings.WorldSpawnIntervalMultiplier!.SettingChanged += QueueWorldSpawnReload;
        PluginBoundSettings.WorldMaxSpawnedMultiplier!.SettingChanged += QueueWorldSpawnReload;
        PluginBoundSettings.WorldGroupSizeMultiplier!.SettingChanged += QueueWorldSpawnReload;
        PluginBoundSettings.AutoImportUnconfiguredSpawnPrefabs!.SettingChanged += HandleSpawnImportSettingChanged;
        PluginBoundSettings.DisableGlobalKeySpawnSystemEntriesInLowTierBiomes!.SettingChanged += HandleSpawnSystemGlobalFilterSettingChanged;
        PluginManifestCoordinator.AttachRuntimeDomainHandlers();
    }

    internal static void DetachReloadAndManifestHandlers(DropNSpawnPlugin host)
    {
        if (host.ReloadCoordinator is PluginReloadCoordinator reloadCoordinator)
        {
            DropNSpawnPlugin.ConfigSync.SourceOfTruthChanged -= reloadCoordinator.HandleSourceOfTruthChanged;
            reloadCoordinator.DetachDomainToggleHandlers();
            PluginBoundSettings.WorldSpawnIntervalMultiplier?.SettingChanged -= QueueWorldSpawnReload;
            PluginBoundSettings.WorldMaxSpawnedMultiplier?.SettingChanged -= QueueWorldSpawnReload;
            PluginBoundSettings.WorldGroupSizeMultiplier?.SettingChanged -= QueueWorldSpawnReload;
            PluginBoundSettings.AutoImportUnconfiguredSpawnPrefabs?.SettingChanged -= HandleSpawnImportSettingChanged;
            PluginBoundSettings.DisableGlobalKeySpawnSystemEntriesInLowTierBiomes?.SettingChanged -= HandleSpawnSystemGlobalFilterSettingChanged;
        }

        PluginManifestCoordinator.DetachRuntimeDomainHandlers();
    }

    private static void HandleSpawnImportSettingChanged(object? sender, EventArgs e)
    {
        if (PluginBoundSettings.AutoImportUnconfiguredSpawnPrefabs?.Value == DropNSpawnPlugin.Toggle.On)
            QueueWorldSpawnReload(sender, e);
    }

    private static void QueueWorldSpawnReload(object? sender, EventArgs e)
    {
        // Debounced even for Config.Reload(): read the final three settings together, on the authority only.
        if (DropNSpawnPlugin.IsSourceOfTruth && DropNSpawnPlugin.IsRuntimeServer())
            DropNSpawnPlugin.Instance?.ReloadCoordinator?.QueueRuleReload(DropNSpawnPlugin.ReloadDomain.SpawnSystem);
    }

    internal static void HandleSpawnSystemGlobalFilterSettingChanged(object? sender, EventArgs e)
    {
        SpawnSystemManager.ReloadConfiguration();
    }

    private void InitializeRuntimeSystems()
    {
        Directory.CreateDirectory(DropNSpawnPlugin.YamlConfigDirectoryPath);
        NetworkPayloadSyncSupport.Initialize(_host);
        ExampleContentWriter.EnsureDefaultExampleFiles();
        DomainRegistry.InitializeRuntimeDomains();
        DungeonSpawnManager.Initialize();
        DropNSpawnConsoleCommands.Register();
    }

    private void ApplyPatchesAndWatchers()
    {
        ExpandWorldDataCompatibility.Initialize(_host.HarmonyInstance);
        Assembly assembly = Assembly.GetExecutingAssembly();
        _host.HarmonyInstance.PatchAll(assembly);
        RagdollSetupMonsterInstantLootDropPatch.InitializeEpicLootCompatibility(_host.HarmonyInstance);
        EspSpawnSystemCompatibility.Initialize(_host.HarmonyInstance);
        VneiCompatibility.Initialize(_host.HarmonyInstance);
        _host.ReloadCoordinator!.InitializeWatchers();
    }
}
