using System;
using System.Collections.Generic;
using UnityEngine;

namespace DropNSpawn;

internal static partial class SpawnerManager
{
    private static bool IsMatchingEntryCacheValid(GameObject gameObject, string configPrefabName, MatchingEntryCache? entryCache)
    {
        if (gameObject == null || entryCache == null)
        {
            return false;
        }

        if (!string.Equals(entryCache.Template.ConfigPrefabName, configPrefabName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!entryCache.Template.UsesLocationSelector)
        {
            return true;
        }

        if (TryGetRecordedLocationProvenanceEpoch(gameObject, out int currentRecordedProvenanceEpoch))
        {
            return entryCache.HasRecordedLocationProvenanceEpoch &&
                   entryCache.RecordedLocationProvenanceEpoch == currentRecordedProvenanceEpoch;
        }

        if (entryCache.HasRecordedLocationProvenanceEpoch)
        {
            return false;
        }

        return string.Equals(
            entryCache.Template.ResolvedLocationKey,
            BuildSelectorLocationCacheKey(gameObject),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildSelectorLocationCacheKey(GameObject gameObject)
    {
        return TryGetLiveLocationContextForSelector(gameObject, out string locationPrefab)
            ? NormalizeSelectorLocationCacheKey(locationPrefab)
            : UnresolvedSelectorLocationCacheKey;
    }

    private static string NormalizeSelectorLocationCacheKey(string? locationPrefab)
    {
        string normalized = (locationPrefab ?? "").Trim();
        return normalized.Length > 0 ? normalized : UnresolvedSelectorLocationCacheKey;
    }

    private static bool HasRuntimeEntryConditions(SpawnerRuntimeEntry? entry)
    {
        return entry != null && DropConditionEvaluator.HasConditions(entry.Conditions);
    }

    private static SpawnerRuntimeEntry? SelectWinningSpawnerEntryForRuntime(
        MatchingEntryCache entryCache,
        RuntimeContextSnapshot runtimeContext,
        int runtimeSignature)
    {
        if (entryCache.WinningEntriesByRuntimeSignature.TryGetValue(runtimeSignature, out SpawnerRuntimeEntry? winningEntry))
        {
            return winningEntry;
        }

        int winningSpecificity = -1;
        foreach (SpawnerRuntimeEntry entry in entryCache.Entries)
        {
            if (entry.RuntimeReconcile &&
                !DropConditionEvaluator.AreDynamicConditionsSatisfied(
                    entry.Conditions, runtimeContext.TimeOfDayPhaseMarker, runtimeContext.EnvironmentName))
            {
                continue;
            }

            int specificity = HasLocationSelector(entry) ? 1 : 0;
            if (specificity < winningSpecificity)
            {
                continue;
            }

            winningEntry = entry;
            winningSpecificity = specificity;
        }

        if (entryCache.WinningEntriesByRuntimeSignature.Count >= 16)
        {
            entryCache.WinningEntriesByRuntimeSignature.Clear();
        }

        entryCache.WinningEntriesByRuntimeSignature[runtimeSignature] = winningEntry;
        return winningEntry;
    }

    private static bool TrySelectWinningSpawnerEntry(
        GameObject gameObject,
        IEnumerable<SpawnerRuntimeEntry>? entries,
        bool forSpawnArea,
        out SpawnerRuntimeEntry? winningEntry)
    {
        winningEntry = null;
        if (gameObject == null || entries == null)
        {
            return false;
        }

        bool locationContextEvaluated = false;
        bool hasResolvedLocation = false;
        string resolvedLocationPrefab = "";
        int winningSpecificity = -1;
        foreach (SpawnerRuntimeEntry entry in entries)
        {
            if (entry == null)
            {
                continue;
            }

            if (forSpawnArea)
            {
                if (entry.SpawnArea == null || !HasSpawnAreaOverride(entry.SpawnArea))
                {
                    continue;
                }
            }
            else if (entry.CreatureSpawner == null || !HasCreatureSpawnerOverride(entry.CreatureSpawner))
            {
                continue;
            }

            if (!locationContextEvaluated && HasLocationSelector(entry))
            {
                hasResolvedLocation = TryGetLiveLocationContextForSelector(gameObject, out resolvedLocationPrefab);
                locationContextEvaluated = true;
            }

            if (!TryGetLocationMatchSpecificity(
                    gameObject,
                    entry.Locations,
                    hasResolvedLocation,
                    hasResolvedLocation ? resolvedLocationPrefab : null,
                    out int specificity))
            {
                continue;
            }

            if (HasRuntimeEntryConditions(entry) &&
                !DropConditionEvaluator.AreSatisfied(gameObject, entry.Conditions))
            {
                continue;
            }

            if (specificity < winningSpecificity)
            {
                continue;
            }

            winningEntry = entry;
            winningSpecificity = specificity;
        }

        return winningEntry != null;
    }

    private static bool TryGetLocationMatchSpecificity(
        GameObject gameObject,
        List<string>? locations,
        bool hasResolvedLocation,
        string? resolvedLocationPrefab,
        out int specificity)
    {
        specificity = 0;
        if (gameObject == null)
        {
            return false;
        }

        bool hasLocationSelector = HasLocationSelector(locations);
        if (!hasLocationSelector)
        {
            return true;
        }

        if (!hasResolvedLocation)
        {
            return false;
        }

        if (!MatchesLocationSelector(locations, resolvedLocationPrefab))
        {
            return false;
        }

        specificity = 1;
        return true;
    }

    private static bool TryGetLiveLocationContextForSelector(GameObject gameObject, out string locationPrefab)
    {
        locationPrefab = "";
        if (gameObject == null)
        {
            return false;
        }

        if (TryGetRecordedLocationContext(gameObject, out locationPrefab, out _))
        {
            return locationPrefab.Length > 0;
        }

        if (TryGetActiveLocationSpawnContextPrefab(out locationPrefab))
        {
            return locationPrefab.Length > 0;
        }

        if (TryGetLiveLocationProxyPrefab(gameObject, out locationPrefab))
        {
            return locationPrefab.Length > 0;
        }

        if (TryGetClonedZoneLocationContext(gameObject, out locationPrefab))
        {
            return true;
        }

        if (TryGetPersistedSpawnerLocationContext(gameObject, out locationPrefab, out _))
        {
            return true;
        }

        if (TryGetDungeonGeneratorLocationContext(gameObject, out locationPrefab))
        {
            return true;
        }

        if (TryGetDirectLocationContext(gameObject, out locationPrefab, out _))
        {
            return locationPrefab.Length > 0;
        }

        if (TryGetStaticLocationContext(gameObject, out locationPrefab, out _))
        {
            return locationPrefab.Length > 0;
        }

        if (TryGetZoneLocationContext(gameObject, out locationPrefab))
        {
            return locationPrefab.Length > 0;
        }

        if (TryPromoteSpatialContextToRecordedProvenance(gameObject, out locationPrefab, out _))
        {
            return locationPrefab.Length > 0;
        }

        return false;
    }

    private static bool TryGetLiveLocationProxyPrefab(GameObject gameObject, out string locationPrefab)
    {
        locationPrefab = "";
        if (gameObject == null)
        {
            return false;
        }

        Transform? contextRoot = GetLocationContextRootTransform(gameObject);
        if (contextRoot == null)
        {
            return false;
        }

        return ProvenanceRegistry.TryGetRecordedRootLocationPrefab(contextRoot, out locationPrefab);
    }
}
