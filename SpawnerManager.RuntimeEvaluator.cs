using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DropNSpawn;

internal static partial class SpawnerManager
{
    internal static bool PrepareSpawnAreaForUpdate(SpawnArea spawnArea)
    {
        ReconcileSpawnAreaRuntimeCore(spawnArea);
        return PrepareSpawnAreaTotalSpawnLimit(spawnArea);
    }

    internal static bool PrepareCreatureSpawnerForUpdate(CreatureSpawner creatureSpawner)
    {
        return PrepareCreatureSpawnerForUpdateCore(creatureSpawner);
    }

    private static void ReconcileSpawnAreaRuntimeCore(SpawnArea? spawnArea)
    {
        if (spawnArea == null)
        {
            return;
        }

        if (!ShouldApplyLocally())
        {
            ClearSpawnAreaDynamicRuntimeState(spawnArea);
            return;
        }

        SpawnerRuntimeConfigurationSnapshot runtimeConfigurationSnapshot = GetRuntimeConfigurationSnapshot();
        if (!TryGetTrackedOrCurrentSpawnAreaEligibility(
                spawnArea,
                runtimeConfigurationSnapshot,
                out string configPrefabName,
                out _,
                out bool runtimeEligible) ||
            !runtimeEligible)
        {
            ClearSpawnAreaDynamicRuntimeState(spawnArea);
            return;
        }

        TrackSpawnAreaInstanceInternal(spawnArea);

        if (!IsGameDataReady())
        {
            return;
        }

        if (!TryGetActiveSpawnAreaEntryCache(
                spawnArea,
                runtimeConfigurationSnapshot,
                out MatchingEntryCache? entryCache,
                out _))
        {
            ClearSpawnAreaDynamicRuntimeState(spawnArea, clearMatchingCache: true);
            return;
        }

        if (entryCache!.Template.RuntimeEntries.Count == 0)
        {
            ClearSpawnAreaDynamicRuntimeState(spawnArea, clearMatchingCache: true);
            return;
        }

        LocalRuntimeState localRuntimeState = RuntimeStateStore.GetOrCreateLocalRuntimeState(spawnArea);
        RuntimeContextSnapshot runtimeContext = GetRuntimeContextSnapshot();
        if (!ShouldEvaluateRuntimeState(entryCache, localRuntimeState, runtimeContext) &&
            RuntimeStateStore.HasRuntimeSignature(spawnArea))
        {
            return;
        }

        ArmNextRuntimeEvaluationWindow(localRuntimeState, runtimeContext);
        int runtimeSignature = ComputeRuntimeConditionSignature(entryCache.Template, runtimeContext);
        if (RuntimeStateStore.TryGetRuntimeSignature(spawnArea, out int previousSignature) &&
            previousSignature == runtimeSignature)
        {
            return;
        }

        SpawnerRuntimeEntry? winningEntry = SelectWinningSpawnerEntryForRuntime(entryCache, runtimeContext, runtimeSignature);
        if (HasMatchingAppliedWinningEntry(localRuntimeState, entryCache, configPrefabName, winningEntry))
        {
            RuntimeStateStore.SetRuntimeSignature(spawnArea, runtimeSignature);
            return;
        }

        ReconcileSpawnAreaInstanceInternal(
            spawnArea,
            entries: null,
            entryCache,
            usePreselectedWinner: true,
            winningEntry);
        RecordAppliedWinningEntry(localRuntimeState, entryCache, configPrefabName, winningEntry);
    }

    private static void ReconcileCreatureSpawnerRuntimeCore(CreatureSpawner? creatureSpawner)
    {
        if (creatureSpawner == null)
        {
            return;
        }

        if (!ShouldApplyLocally())
        {
            ClearCreatureSpawnerDynamicRuntimeState(creatureSpawner);
            return;
        }

        SpawnerRuntimeConfigurationSnapshot runtimeConfigurationSnapshot = GetRuntimeConfigurationSnapshot();
        if (!TryGetTrackedOrCurrentCreatureSpawnerEligibility(
                creatureSpawner,
                runtimeConfigurationSnapshot,
                out string configPrefabName,
                out _,
                out bool runtimeEligible) ||
            !runtimeEligible)
        {
            ClearCreatureSpawnerDynamicRuntimeState(creatureSpawner);
            return;
        }

        TrackCreatureSpawnerInstanceInternal(creatureSpawner);

        if (!IsGameDataReady())
        {
            return;
        }

        if (!TryGetActiveCreatureSpawnerEntryCache(
                creatureSpawner,
                runtimeConfigurationSnapshot,
                out MatchingEntryCache? entryCache,
                out _))
        {
            ClearCreatureSpawnerDynamicRuntimeState(creatureSpawner, clearMatchingCache: true);
            return;
        }

        if (entryCache!.Template.RuntimeEntries.Count == 0)
        {
            ClearCreatureSpawnerDynamicRuntimeState(creatureSpawner, clearMatchingCache: true);
            return;
        }

        LocalRuntimeState localRuntimeState = RuntimeStateStore.GetOrCreateLocalRuntimeState(creatureSpawner);
        RuntimeContextSnapshot runtimeContext = GetRuntimeContextSnapshot();
        if (!ShouldEvaluateRuntimeState(entryCache, localRuntimeState, runtimeContext) &&
            RuntimeStateStore.HasRuntimeSignature(creatureSpawner))
        {
            return;
        }

        ArmNextRuntimeEvaluationWindow(localRuntimeState, runtimeContext);
        int runtimeSignature = ComputeRuntimeConditionSignature(entryCache.Template, runtimeContext);
        if (RuntimeStateStore.TryGetRuntimeSignature(creatureSpawner, out int previousSignature) &&
            previousSignature == runtimeSignature)
        {
            return;
        }

        SpawnerRuntimeEntry? winningEntry = SelectWinningSpawnerEntryForRuntime(entryCache, runtimeContext, runtimeSignature);
        if (HasMatchingAppliedWinningEntry(localRuntimeState, entryCache, configPrefabName, winningEntry))
        {
            RuntimeStateStore.SetRuntimeSignature(creatureSpawner, runtimeSignature);
            return;
        }

        ReconcileCreatureSpawnerInstanceInternal(
            creatureSpawner,
            entries: null,
            entryCache,
            usePreselectedWinner: true,
            winningEntry);
        RecordAppliedWinningEntry(localRuntimeState, entryCache, configPrefabName, winningEntry);
    }

    private static bool PrepareCreatureSpawnerForUpdateCore(CreatureSpawner? creatureSpawner)
    {
        ReconcileCreatureSpawnerRuntimeCore(creatureSpawner);
        if (creatureSpawner == null)
        {
            return true;
        }

        bool timeOfDayAllowed =
            !LiveReconcilerState.TryGetAppliedCreatureSpawnerTimeOfDay(creatureSpawner, out TimeOfDayDefinition timeOfDay) ||
            TimeOfDayFormatting.MatchesCurrentTime(timeOfDay);
        if (!timeOfDayAllowed)
        {
            return false;
        }

        return PrepareCreatureSpawnerTotalSpawnLimit(creatureSpawner, out _);
    }

    private static void ClearRuntimeReconcileState()
    {
        RuntimeStateStore.ClearDynamicCaches();
        SelectorCacheStore.ClearSharedMatchingEntryTemplates();
    }

    private static void UpdateSpawnAreaRuntimeSignature(SpawnArea spawnArea, IEnumerable<SpawnerRuntimeEntry>? entries, MatchingEntryCache? entryCache = null)
    {
        var runtimeEntries = GetRuntimeEntries(entries, entryCache);
        if (runtimeEntries.Count == 0)
        {
            ClearSpawnAreaDynamicRuntimeState(spawnArea);
            return;
        }

        RuntimeStateStore.SetRuntimeSignature(spawnArea, entryCache != null
            ? ComputeRuntimeConditionSignature(entryCache.Template, GetRuntimeContextSnapshot())
            : ComputeRuntimeConditionSignature(spawnArea.gameObject, runtimeEntries));
    }

    private static void UpdateCreatureSpawnerRuntimeSignature(CreatureSpawner creatureSpawner, IEnumerable<SpawnerRuntimeEntry>? entries, MatchingEntryCache? entryCache = null)
    {
        var runtimeEntries = GetRuntimeEntries(entries, entryCache);
        if (runtimeEntries.Count == 0)
        {
            ClearCreatureSpawnerDynamicRuntimeState(creatureSpawner);
            return;
        }

        RuntimeStateStore.SetRuntimeSignature(creatureSpawner, entryCache != null
            ? ComputeRuntimeConditionSignature(entryCache.Template, GetRuntimeContextSnapshot())
            : ComputeRuntimeConditionSignature(creatureSpawner.gameObject, runtimeEntries));
    }

    private static IReadOnlyList<SpawnerRuntimeEntry> GetRuntimeEntries(
        IEnumerable<SpawnerRuntimeEntry>? entries, MatchingEntryCache? entryCache) =>
        entryCache?.Template.RuntimeEntries ?? entries?.Where(entry => entry.RuntimeReconcile).ToList() ?? new();

    private static int ComputeRuntimeConditionSignature(GameObject gameObject, IReadOnlyList<SpawnerRuntimeEntry> entries)
    {
        int signature = 17;
        foreach (SpawnerRuntimeEntry entry in entries)
        {
            signature = CombineRuntimeSignature(signature, entry.RuleId);
            signature = CombineRuntimeSignature(signature, DropConditionEvaluator.AreSatisfied(gameObject, entry.Conditions));
        }

        return signature;
    }

    private static int ComputeRuntimeConditionSignature(
        SharedMatchingEntryTemplate template,
        RuntimeContextSnapshot runtimeContext)
    {
        int signature = 17;
        foreach (SpawnerRuntimeEntry entry in template.RuntimeEntries)
        {
            signature = CombineRuntimeSignature(signature, entry.RuleId);
        }

        if (template.UsesTimeOfDay)
        {
            signature = CombineRuntimeSignature(signature, runtimeContext.TimeOfDayPhaseMarker);
        }

        if (template.UsesRequiredEnvironments)
        {
            signature = CombineRuntimeSignature(signature, runtimeContext.EnvironmentName);
        }

        return signature;
    }

    private static void ClearSpawnAreaDynamicRuntimeState(SpawnArea? spawnArea, bool clearMatchingCache = false)
    {
        if (spawnArea == null)
        {
            return;
        }

        RuntimeStateStore.RemoveRuntimeSignature(spawnArea);
        RuntimeStateStore.RemoveLocalRuntimeState(spawnArea);
        if (clearMatchingCache)
        {
            SelectorCacheStore.RemoveSpawnAreaEntryCache(spawnArea);
        }
    }

    private static void ClearCreatureSpawnerDynamicRuntimeState(CreatureSpawner? creatureSpawner, bool clearMatchingCache = false)
    {
        if (creatureSpawner == null)
        {
            return;
        }

        RuntimeStateStore.RemoveRuntimeSignature(creatureSpawner);
        RuntimeStateStore.RemoveLocalRuntimeState(creatureSpawner);
        if (clearMatchingCache)
        {
            SelectorCacheStore.RemoveCreatureSpawnerEntryCache(creatureSpawner);
        }
    }

    private static bool HasMatchingAppliedWinningEntry(
        LocalRuntimeState localRuntimeState,
        MatchingEntryCache entryCache,
        string configPrefabName,
        SpawnerRuntimeEntry? winningEntry)
    {
        if (!localRuntimeState.HasAppliedWinningEntrySelection)
        {
            return false;
        }

        if (!string.Equals(localRuntimeState.LastAppliedConfigPrefabName, configPrefabName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(localRuntimeState.LastAppliedResolvedLocationKey, entryCache.Template.ResolvedLocationKey, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string currentRuleId = winningEntry?.RuleId ?? "";
        return string.Equals(localRuntimeState.LastAppliedWinningEntryRuleId, currentRuleId, StringComparison.Ordinal);
    }

    private static void RecordAppliedWinningEntry(
        LocalRuntimeState localRuntimeState,
        MatchingEntryCache entryCache,
        string configPrefabName,
        SpawnerRuntimeEntry? winningEntry)
    {
        localRuntimeState.HasAppliedWinningEntrySelection = true;
        localRuntimeState.LastAppliedConfigPrefabName = configPrefabName ?? "";
        localRuntimeState.LastAppliedResolvedLocationKey = entryCache.Template.ResolvedLocationKey ?? "";
        localRuntimeState.LastAppliedWinningEntryRuleId = winningEntry?.RuleId ?? "";
    }

    private static int CombineRuntimeSignature(int current, bool value)
    {
        unchecked
        {
            return (current * 31) + (value ? 1 : 0);
        }
    }

    private static int CombineRuntimeSignature(int current, int value)
    {
        unchecked
        {
            return (current * 31) + value;
        }
    }

    private static int CombineRuntimeSignature(int current, string value)
    {
        unchecked
        {
            return (current * 31) + (value?.GetHashCode() ?? 0);
        }
    }

    private static RuntimeContextSnapshot GetRuntimeContextSnapshot()
    {
        int currentFrame = Time.frameCount;
        if (RuntimeStateStore.TryGetRuntimeContextSnapshot(currentFrame, out RuntimeContextSnapshot cachedSnapshot))
        {
            return cachedSnapshot;
        }

        RuntimeContextSnapshot snapshot = new RuntimeContextSnapshot
        {
            Frame = currentFrame,
            TimeOfDayPhaseMarker = TimeOfDayFormatting.GetCurrentRuntimePhaseMarker(),
            EnvironmentName = EnvMan.instance?.GetCurrentEnvironment()?.m_name ?? ""
        };

        return RuntimeStateStore.SetRuntimeContextSnapshot(snapshot);
    }

    private static bool ShouldEvaluateRuntimeState(
        MatchingEntryCache entryCache,
        LocalRuntimeState localRuntimeState,
        RuntimeContextSnapshot runtimeContext)
    {
        if (localRuntimeState.NextRuntimeEvaluationTime == float.NegativeInfinity)
        {
            return true;
        }

        if (entryCache.Template.UsesTimeOfDay &&
            localRuntimeState.LastObservedTimeOfDayPhaseMarker != runtimeContext.TimeOfDayPhaseMarker)
        {
            return true;
        }

        if (entryCache.Template.UsesRequiredEnvironments &&
            !string.Equals(localRuntimeState.LastObservedEnvironmentName, runtimeContext.EnvironmentName, StringComparison.Ordinal))
        {
            return true;
        }

        return Time.realtimeSinceStartup >= localRuntimeState.NextRuntimeEvaluationTime;
    }

    private static void ArmNextRuntimeEvaluationWindow(
        LocalRuntimeState localRuntimeState,
        RuntimeContextSnapshot runtimeContext)
    {
        localRuntimeState.LastObservedTimeOfDayPhaseMarker = runtimeContext.TimeOfDayPhaseMarker;
        localRuntimeState.LastObservedEnvironmentName = runtimeContext.EnvironmentName;
        localRuntimeState.NextRuntimeEvaluationTime = Time.realtimeSinceStartup + RuntimeEvaluationIntervalSeconds;
    }
}
