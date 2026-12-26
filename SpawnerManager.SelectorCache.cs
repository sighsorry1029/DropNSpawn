using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace DropNSpawn;

internal static partial class SpawnerManager
{
    private static bool TryGetActiveSpawnAreaEntryCache(SpawnArea? spawnArea, out MatchingEntryCache? entryCache, out string configPrefabName)
    {
        return TryGetActiveSpawnAreaEntryCache(
            spawnArea,
            GetRuntimeConfigurationSnapshot(),
            out entryCache,
            out configPrefabName);
    }

    private static bool TryGetActiveSpawnAreaEntryCache(
        SpawnArea? spawnArea,
        SpawnerRuntimeConfigurationSnapshot runtimeConfigurationSnapshot,
        out MatchingEntryCache? entryCache,
        out string configPrefabName)
    {
        entryCache = null;
        configPrefabName = "";
        if (spawnArea == null || spawnArea.gameObject == null)
        {
            return false;
        }

        configPrefabName = LiveRegistryStore.TryGetTrackedPrefabName(spawnArea, out string trackedPrefabName)
            ? trackedPrefabName
            : GetConfigPrefabName(spawnArea.gameObject, nameof(SpawnArea));
        if (configPrefabName.Length == 0)
        {
            return false;
        }

        if (SelectorCacheStore.TryGetSpawnAreaEntryCache(spawnArea, out entryCache) &&
            IsMatchingEntryCacheValid(spawnArea.gameObject, configPrefabName, entryCache))
        {
            if (!ShouldPersistMatchingEntryCache(entryCache))
            {
                SelectorCacheStore.RemoveSpawnAreaEntryCache(spawnArea);
                ClearSpawnAreaDynamicRuntimeState(spawnArea);
            }

            return entryCache.Entries.Count > 0;
        }

        entryCache = BuildMatchingEntryCache(spawnArea.gameObject, configPrefabName, runtimeConfigurationSnapshot, forSpawnArea: true);
        if (ShouldPersistMatchingEntryCache(entryCache))
        {
            SelectorCacheStore.SetSpawnAreaEntryCache(spawnArea, entryCache);
        }
        else
        {
            SelectorCacheStore.RemoveSpawnAreaEntryCache(spawnArea);
            ClearSpawnAreaDynamicRuntimeState(spawnArea);
        }

        return entryCache.Entries.Count > 0;
    }

    private static bool TryGetActiveCreatureSpawnerEntryCache(CreatureSpawner? creatureSpawner, out MatchingEntryCache? entryCache, out string configPrefabName)
    {
        return TryGetActiveCreatureSpawnerEntryCache(
            creatureSpawner,
            GetRuntimeConfigurationSnapshot(),
            out entryCache,
            out configPrefabName);
    }

    private static bool TryGetActiveCreatureSpawnerEntryCache(
        CreatureSpawner? creatureSpawner,
        SpawnerRuntimeConfigurationSnapshot runtimeConfigurationSnapshot,
        out MatchingEntryCache? entryCache,
        out string configPrefabName)
    {
        entryCache = null;
        configPrefabName = "";
        if (creatureSpawner == null || creatureSpawner.gameObject == null)
        {
            return false;
        }

        configPrefabName = LiveRegistryStore.TryGetTrackedPrefabName(creatureSpawner, out string trackedPrefabName)
            ? trackedPrefabName
            : GetConfigPrefabName(creatureSpawner.gameObject, nameof(CreatureSpawner));
        if (configPrefabName.Length == 0)
        {
            return false;
        }

        if (SelectorCacheStore.TryGetCreatureSpawnerEntryCache(creatureSpawner, out entryCache) &&
            IsMatchingEntryCacheValid(creatureSpawner.gameObject, configPrefabName, entryCache))
        {
            if (!ShouldPersistMatchingEntryCache(entryCache))
            {
                SelectorCacheStore.RemoveCreatureSpawnerEntryCache(creatureSpawner);
                ClearCreatureSpawnerDynamicRuntimeState(creatureSpawner);
            }

            return entryCache.Entries.Count > 0;
        }

        entryCache = BuildMatchingEntryCache(creatureSpawner.gameObject, configPrefabName, runtimeConfigurationSnapshot, forSpawnArea: false);
        if (ShouldPersistMatchingEntryCache(entryCache))
        {
            SelectorCacheStore.SetCreatureSpawnerEntryCache(creatureSpawner, entryCache);
        }
        else
        {
            SelectorCacheStore.RemoveCreatureSpawnerEntryCache(creatureSpawner);
            ClearCreatureSpawnerDynamicRuntimeState(creatureSpawner);
        }

        return entryCache.Entries.Count > 0;
    }

    private static MatchingEntryCache BuildMatchingEntryCache(
        GameObject gameObject,
        string configPrefabName,
        SpawnerRuntimeConfigurationSnapshot runtimeConfigurationSnapshot,
        bool forSpawnArea)
    {
        var configuredPrefabs = forSpawnArea
            ? runtimeConfigurationSnapshot.ConfiguredSpawnAreaPrefabs
            : runtimeConfigurationSnapshot.ConfiguredCreatureSpawnerPrefabs;
        if (gameObject == null || string.IsNullOrWhiteSpace(configPrefabName) || !configuredPrefabs.Contains(configPrefabName) ||
            !runtimeConfigurationSnapshot.PlansByPrefab.TryGetValue(configPrefabName, out CompiledSpawnerPrefabPlan? prefabPlan))
        {
            return new MatchingEntryCache(new SharedMatchingEntryTemplate { ConfigPrefabName = configPrefabName });
        }

        List<SpawnerRuntimeEntry> entries = forSpawnArea ? prefabPlan.SpawnAreaEntries : prefabPlan.CreatureSpawnerEntries;
        bool usesSelector = false;
        bool usesConditionLocation = false;
        bool usesBiome = false;
        bool usesInDungeon = false;

        foreach (SpawnerRuntimeEntry entry in entries)
        {
            usesSelector |= HasLocationSelector(entry);
            ConditionsDefinition? conditions = entry.Conditions;
            usesConditionLocation |= DropConditionEvaluator.HasAnyValues(conditions?.Locations);
            usesBiome |= conditions?.ResolvedBiomeMask.HasValue == true || DropConditionEvaluator.HasAnyValues(conditions?.Biomes);
            usesInDungeon |= conditions?.InDungeon.HasValue == true;
        }

        string resolvedLocationPrefab = "";
        bool hasResolvedLocation = !usesSelector || TryGetLiveLocationContextForSelector(gameObject, out resolvedLocationPrefab);
        string resolvedLocationKey = hasResolvedLocation
            ? NormalizeSelectorLocationCacheKey(resolvedLocationPrefab)
            : UnresolvedSelectorLocationCacheKey;
        StaticSelectorContextSnapshot contextSnapshot = GetOrBuildStaticSelectorContextSnapshot(
            gameObject,
            usesSelector,
            usesConditionLocation,
            usesBiome,
            usesInDungeon,
            hasResolvedLocation);

        StringBuilder builder = new(configPrefabName.Length + 64);
        builder.Append(forSpawnArea ? "spawnarea|" : "creaturespawner|");
        builder.Append(configPrefabName);
        builder.Append("|selector:");
        builder.Append(usesSelector ? resolvedLocationKey : "<none>");

        if (usesConditionLocation)
        {
            builder.Append("|condloc:");
            builder.Append(contextSnapshot.ConditionLocationName);
        }

        if (usesBiome)
        {
            builder.Append("|biome:");
            builder.Append((int)contextSnapshot.Biome!.Value);
        }

        if (usesInDungeon)
        {
            builder.Append("|dungeon:");
            builder.Append(contextSnapshot.InDungeon!.Value ? '1' : '0');
        }

        string cacheKey = builder.ToString();
        if (!SelectorCacheStore.TryGetSharedMatchingEntryTemplate(cacheKey, out var template))
        {
            template = BuildSharedMatchingEntryTemplate(gameObject, configPrefabName, entries, usesSelector, hasResolvedLocation,
                resolvedLocationPrefab, resolvedLocationKey, contextSnapshot);
            SelectorCacheStore.SetSharedMatchingEntryTemplate(cacheKey, template);
        }

        MatchingEntryCache matches = new(template);
        CaptureRecordedLocationProvenanceEpoch(gameObject, matches);
        return matches;
    }

    private static SharedMatchingEntryTemplate BuildSharedMatchingEntryTemplate(
        GameObject gameObject,
        string configPrefabName,
        List<SpawnerRuntimeEntry> entries,
        bool usesSelector,
        bool hasResolvedLocation,
        string? resolvedLocationPrefab,
        string resolvedLocationKey,
        StaticSelectorContextSnapshot contextSnapshot)
    {
        SharedMatchingEntryTemplate template = new()
        {
            ConfigPrefabName = configPrefabName,
            UsesLocationSelector = usesSelector,
            ResolvedLocationKey = resolvedLocationKey
        };

        foreach (SpawnerRuntimeEntry candidate in entries)
        {
            if (!TryGetLocationMatchSpecificity(
                    gameObject,
                    candidate.Locations,
                    hasResolvedLocation,
                    hasResolvedLocation ? resolvedLocationPrefab : null,
                    out _))
            {
                continue;
            }

            if (!DropConditionEvaluator.AreStaticConditionsSatisfied(gameObject, candidate.Conditions, contextSnapshot.ConditionLocationName))
            {
                continue;
            }

            template.Entries.Add(candidate);
            if (candidate.RuntimeReconcile)
            {
                template.RuntimeEntries.Add(candidate);
                if (candidate.Conditions is not { } conditions) continue;
                template.UsesTimeOfDay |= conditions.TimeOfDay != null;
                template.UsesRequiredEnvironments |= DropConditionEvaluator.HasAnyValues(conditions.RequiredEnvironments);
            }
        }

        return template;
    }

    private static StaticSelectorContextSnapshot GetOrBuildStaticSelectorContextSnapshot(
        GameObject gameObject,
        bool usesSelector,
        bool usesConditionLocation,
        bool usesBiome,
        bool usesInDungeon,
        bool hasResolvedLocation)
    {
        bool usesLocationFields = usesSelector || usesConditionLocation;
        bool reused = SelectorCacheStore.TryGetReusableStaticSelectorContext(gameObject, usesLocationFields, out var snapshot);
        if (!reused)
        {
            snapshot = new StaticSelectorContextSnapshot { Position = gameObject.transform.position };
            if (usesSelector && !hasResolvedLocation)
            {
                _ = TryGetLiveLocationContextForSelector(gameObject, out _);
            }
        }

        // SpawnArea and CreatureSpawner on one object can request different conditions.
        if (usesConditionLocation && snapshot.ConditionLocationName == null)
        {
            snapshot.ConditionLocationName = TryGetResolvedLocationNameForConditions(gameObject, out string conditionLocationName)
                ? conditionLocationName
                : "";
        }

        if (usesBiome) snapshot.Biome ??= WorldGenerator.instance?.GetBiome(snapshot.Position) ?? Heightmap.FindBiome(snapshot.Position);
        if (usesInDungeon) snapshot.InDungeon ??= Character.InInterior(snapshot.Position);
        if (reused) return snapshot;

        if (usesLocationFields &&
            TryGetRecordedLocationProvenanceEpoch(gameObject, out int provenanceEpoch))
        {
            snapshot.HasRecordedLocationProvenanceEpoch = true;
            snapshot.RecordedLocationProvenanceEpoch = provenanceEpoch;
        }

        SelectorCacheStore.StoreReusableStaticSelectorContext(gameObject, snapshot, storeForLocationFields: usesLocationFields);
        return snapshot;
    }

    private static bool ShouldPersistMatchingEntryCache(MatchingEntryCache? entryCache)
    {
        return entryCache != null && entryCache.Entries.Count > 0;
    }

    private static void CaptureRecordedLocationProvenanceEpoch(GameObject gameObject, MatchingEntryCache cache)
    {
        if (!cache.Template.UsesLocationSelector)
        {
            return;
        }

        if (!TryGetRecordedLocationProvenanceEpoch(gameObject, out int provenanceEpoch))
        {
            return;
        }

        cache.HasRecordedLocationProvenanceEpoch = true;
        cache.RecordedLocationProvenanceEpoch = provenanceEpoch;
    }

    private static bool TryGetRecordedLocationProvenanceEpoch(GameObject gameObject, out int provenanceEpoch)
    {
        provenanceEpoch = 0;
        if (gameObject == null)
        {
            return false;
        }

        if (gameObject.TryGetComponent(out SpawnArea spawnArea) &&
            ProvenanceRegistry.TryGetSpawnAreaProvenance(spawnArea, out SpawnerLocationProvenance spawnAreaProvenance))
        {
            provenanceEpoch = spawnAreaProvenance.Epoch;
            return provenanceEpoch != 0;
        }

        if (gameObject.TryGetComponent(out CreatureSpawner creatureSpawner) &&
            ProvenanceRegistry.TryGetCreatureSpawnerProvenance(creatureSpawner, out SpawnerLocationProvenance creatureSpawnerProvenance))
        {
            provenanceEpoch = creatureSpawnerProvenance.Epoch;
            return provenanceEpoch != 0;
        }

        return false;
    }
}
