using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using ServerSync;
using UnityEngine;
using Definition = PersistentEventSystem.PersistentEvent;
using ActiveEvent = PersistentEventSystem.ActivePersistentEvent;
using Plugin = DropNSpawn.DropNSpawnPlugin;

namespace DropNSpawn;

internal static class PersistentEventOverrides
{
    private const string Domain = "persistentevents";
    private static string PathOf(string suffix) => Path.Combine(Plugin.YamlConfigDirectoryPath,
        PluginSettingsFacade.GetYamlDomainFilePrefix(Domain) + suffix);

    private static PersistentEventSystem? _world;
    private static List<Definition>? _baseline, _observed;
    private static Dictionary<int, PersistentEventRule> _rules = new();
    private static Func<bool>? _ewdHasData;
    private static bool _ewdActive, _syncChanged;
    private static CustomSyncedValue<string>? _visuals;
    private static string _published = "";
    private static Func<string, bool>? _hasKey;
    private static double _nextCheck;

    internal static void Initialize(ConfigSync sync)
    {
        _visuals ??= new CustomSyncedValue<string>(sync, "DNS_PersistentEventVisuals_v1", "");
        _visuals.ValueChanged += OnVisualsChanged;
        try
        {
            _ewdHasData = BindEwdOwnership();
        }
        catch (Exception ex)
        {
            _ewdHasData = () => true;
            Plugin.DropNSpawnLogger.LogWarning("Cannot determine EWD persistent event ownership; DNS will not override it. " + ex.Message);
        }
    }

    internal static Func<bool>? BindEwdOwnership()
    {
        var manager = ExpandWorldDataCompatibility.FindType("ExpandWorldData.PersistentEvents.PersistentEventManager");
        if (manager == null) return null; // Absent or predates this domain.
        var getter = manager.GetProperty("HasData", BindingFlags.Static | BindingFlags.Public)?.GetGetMethod()
            ?? throw new MissingMemberException(manager.FullName, "HasData");
        return (Func<bool>)getter.CreateDelegate(typeof(Func<bool>));
    }

    internal static void Dispose()
    {
        if (_visuals != null) _visuals.ValueChanged -= OnVisualsChanged;
        ResetWorld();
        _ewdHasData = null;
    }

    internal static void ResetWorld()
    {
        if (_world != null && _baseline != null && ReferenceEquals(_world.m_possibleEvents, _observed))
            _world.m_possibleEvents = _baseline;
        _world = null;
        _baseline = _observed = null;
        _rules.Clear();
        _hasKey = null;
        _ewdActive = _syncChanged = false;
        _nextCheck = double.PositiveInfinity;
    }

    internal static void StartWorld()
    {
        var world = PersistentEventSystem.instance;
        if (world == null || ReferenceEquals(_world, world)) return;
        ResetWorld();
        _world = world;
        _hasKey = ZoneSystem.instance.GetGlobalKey;
        if (Plugin.CanAutoRefreshReferences)
        {
            // A failed load in the next world must not publish the last world's visuals.
            Publish("");
            try
            {
                if (!File.Exists(PathOf(".yml")) && !File.Exists(PathOf(".yaml")))
                    GeneratedArtifactWriter.WriteTextAlways(PathOf(".yml"), PersistentEventRule.Template);
            }
            catch (Exception ex) { Plugin.DropNSpawnLogger.LogWarning("Cannot create persistent event template: " + ex.Message); }
        }
        Reload();
    }

    internal static bool Matches(string path) =>
        DomainConfigurationFileSupport.IsOverrideConfigurationFileName(Domain, Path.GetFileName(path));

    private static void OnVisualsChanged()
    {
        if (!Plugin.IsSourceOfTruth)
        {
            // Wait until the whole initial package (including any reset) has been handled.
            _syncChanged = true;
        }
        else if (_visuals!.Value != _published)
        {
            // A client-originated ServerSync edit is never authoritative for this YAML.
            _visuals.AssignLocalValue(_published);
        }
    }

    private static void Publish(string data)
    {
        _published = data;
        if (_visuals!.Value != data) _visuals.AssignLocalValue(data);
    }

    internal static void Reload()
    {
        var world = _world;
        if (world == null || ZoneSystem.instance == null || ZNet.instance == null) return;
        bool server = ZNet.instance.IsServer();
        _syncChanged = false;
        if (server != Plugin.IsSourceOfTruth) return;
        try
        {
            bool changed = !ReferenceEquals(world.m_possibleEvents, _observed);
            // EWD switches tables on successful Set, including Automatic -> On and
            // restoration. Never put our previous list back over someone else's.
            if (changed)
            {
                _observed = world.m_possibleEvents;
                _baseline = null;
                _rules.Clear();
                _nextCheck = double.PositiveInfinity;
            }
            bool owned;
            try { owned = _ewdHasData?.Invoke() == true; }
            catch (Exception ex)
            {
                // An unreadable ownership signal must not leave a scheduler running.
                _ewdHasData = () => true;
                owned = true;
                Plugin.DropNSpawnLogger.LogWarning("Cannot read EWD persistent event state. " + ex.Message);
            }
            if (owned)
            {
                if (!_ewdActive && server)
                    Plugin.DropNSpawnLogger.LogWarning("DNS persistent event overrides are suspended for EWD. Set EWD 'Persistent event data' to Off to use DNS instead.");
                _ewdActive = true;
                _rules.Clear();
                _nextCheck = double.PositiveInfinity;
                if (_baseline != null) world.m_possibleEvents = _observed = _baseline;
                if (server) Publish("");
                return;
            }
            _ewdActive = false;
            _baseline ??= world.m_possibleEvents;
            float waterLevel = ZoneSystem.instance.m_waterLevel;
            List<PersistentEventRule> entries = new();
            if (server)
            {
                if (changed) WriteReference(_baseline, waterLevel);
                var paths = DomainConfigurationFileSupport.EnumerateOverrideConfigurationPaths(Domain, PathOf(".yml"), PathOf(".yaml"));
                foreach (var path in paths)
                {
                    try { entries.AddRange(PersistentEventRule.Parse(File.ReadAllText(path))); }
                    catch (Exception ex) { throw new FormatException($"{path}: {ex.Message}", ex); }
                }
            }
            else
            {
                if (!Plugin.ConfigSync.InitialSyncDone || _visuals!.LocalBaseValue == null) return;
                entries = PersistentEventRule.Parse(_visuals.Value);
            }

            var table = PersistentEventRule.Prepare(_baseline, entries, waterLevel, out var rules);
            string data = server ? PersistentEventRule.Visuals(entries) : "";
            world.m_possibleEvents = _observed = table;
            _rules = rules;
            _nextCheck = server && entries.Exists(r => r.Enabled != false && r.Standalone is [> 0, > 0])
                ? 0 : double.PositiveInfinity;
            if (server)
            {
                Publish(data);
                Plugin.DropNSpawnLogger.LogInfo($"Loaded {entries.Count} persistent event override(s).");
            }
        }
        catch (Exception ex)
        {
            Plugin.DropNSpawnLogger.LogWarning($"Persistent event reload failed; keeping current definitions. {ex.Message}");
        }
    }

    private static void WriteReference(List<Definition> originals, float waterLevel)
    {
        try { GeneratedArtifactWriter.WriteText(PathOf(".reference.yml"), PersistentEventRule.Reference(originals, waterLevel)); }
        catch (Exception ex) { Plugin.DropNSpawnLogger.LogWarning("Cannot write persistent event reference: " + ex.Message); }
    }

    internal static void Tick()
    {
        var world = _world;
        if (world == null) return;
        if (_syncChanged || !ReferenceEquals(_observed, world.m_possibleEvents)) Reload();
        if (double.IsPositiveInfinity(_nextCheck)) return;
        double now = Time.timeAsDouble;
        if (now < _nextCheck || !Plugin.IsRuntimeServer() || !Plugin.IsSourceOfTruth ||
            ZoneSystem.instance == null || !ZoneSystem.instance.LocationsGenerated) return;
        _nextCheck = double.PositiveInfinity;
        foreach (var entry in _rules)
        {
            var rule = entry.Value;
            bool eligible = rule.CanRoll(now, _hasKey!);
            if (rule.NextRoll > 0) _nextCheck = Math.Min(_nextCheck, rule.NextRoll);
            if (!eligible || (rule.Standalone![1] < 100f && UnityEngine.Random.value * 100f >= rule.Standalone[1])) continue;
            var active = world.m_activePersistentEvents.list;
            int count = active.Count;
            string name = world.m_possibleEvents[entry.Key].internalName;
            world.TriggerEvent(name);
            if (active.Count > count && active[active.Count - 1].sourceEventId == entry.Key)
            {
                var started = active[active.Count - 1];
                Plugin.DropNSpawnLogger.LogInfo($"Started persistent event '{name}' automatically (id={started.eventId}, radius={started.radius}, duration={started.duration}s).");
            }
        }
    }

    // The native start RPC does not copy hasDuration into the new active event.
    // Scope the override to the actual append and stamp it before the first JSON
    // broadcast. A failed placement or a list request cannot retime an old event.
    [HarmonyPatch(typeof(PersistentEventSystem), "RPC_RequestStartEvent", typeof(long), typeof(int))]
    private static class StartPatch
    {
        [ThreadStatic] internal static PendingStart? Pending;

        private static bool Prefix(PersistentEventSystem __instance, int sourceEventId, int ___m_eventIdCounter,
            out PendingStart? __state)
        {
            __state = Pending;
            Pending = null;
            if (!ReferenceEquals(__instance, _world) || !ReferenceEquals(_observed, __instance.m_possibleEvents) ||
                _ewdActive || !_rules.TryGetValue(sourceEventId, out var rule) || !Plugin.IsRuntimeServer()) return true;
            if (rule.Enabled == false) return false;
            if (rule.Duration != null)
                Pending = new PendingStart(__instance, sourceEventId, ___m_eventIdCounter);
            return true;
        }

        private static void Finalizer(PendingStart? __state) => Pending = __state;
    }

    private sealed class PendingStart
    {
        internal readonly PersistentEventSystem World;
        internal readonly int Index, Id;

        internal PendingStart(PersistentEventSystem world, int index, int id)
        {
            World = world;
            Index = index;
            Id = id;
        }
    }

    [HarmonyPatch(typeof(PersistentEventSystem), "UpdateClientEventsList", typeof(long))]
    private static class BroadcastPatch
    {
        private static void Prefix(PersistentEventSystem __instance, long target)
        {
            var pending = StartPatch.Pending;
            if (pending == null || target != 0L || !ReferenceEquals(pending.World, __instance) ||
                !ReferenceEquals(_observed, __instance.m_possibleEvents)) return;
            var active = __instance.m_activePersistentEvents.list;
            if (active.Count == 0) return;
            var ev = active[active.Count - 1];
            if (ev.sourceEventId != pending.Index || ev.eventId != pending.Id) return;
            StartPatch.Pending = null;
            StampDuration(ev, __instance.m_possibleEvents[pending.Index], ZNet.instance.GetTimeSeconds(), UnityEngine.Random.Range);
        }
    }

    internal static void StampDuration(ActiveEvent ev, Definition source, double now, Func<float, float, float> roll)
    {
        if (!source.hasDuration)
        {
            ev.duration = -1;
            return;
        }
        ev.startTime = now;
        ev.duration = roll(source.minDurationInSeconds, source.maxDurationInSeconds);
    }
}
