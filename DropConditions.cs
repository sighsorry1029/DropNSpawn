using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using YamlDotNet.Serialization;

namespace DropNSpawn;

internal sealed class ConditionsDefinition
{
    [YamlMember(Order = 1)]
    public List<string>? Biomes { get; set; }

    [YamlIgnore]
    public Heightmap.Biome? ResolvedBiomeMask { get; set; }

    [YamlMember(Order = 2)]
    public List<string>? Locations { get; set; }

    [YamlMember(Order = 3)]
    public TimeOfDayDefinition? TimeOfDay { get; set; }

    [YamlMember(Order = 4)]
    public List<string>? RequiredEnvironments { get; set; }

    [YamlMember(Order = 5)]
    public List<string>? States { get; set; }

    [YamlMember(Order = 6)]
    public List<string>? Factions { get; set; }

    [YamlMember(Order = 7)]
    public bool? InDungeon { get; set; }
}

internal static class DropConditionEvaluator
{
    private enum CachedLocationResolutionMode
    {
        Stable,
        Spatial
    }

    private sealed class CachedLocationResolution
    {
        public int Epoch { get; set; }
        public Vector2s Zone { get; set; }
        public Vector3 Position { get; set; }
        public string LocationName { get; set; } = "";
        public bool HasLocationName { get; set; }
        public CachedLocationResolutionMode Mode { get; set; }
    }

    private static readonly Dictionary<int, CachedLocationResolution> CachedLocationResolutionsByObjectId = new();
    private const int MaxCachedLocationResolutions = 4096;
    private const float SpatialResolutionReuseDistanceSqr = 1f;
    private static int _locationResolutionEpoch;
    private static int _lastLocationResolutionZoneSystemId;
    private static int _lastLocationResolutionLocationInstanceCount = -1;

    internal static bool HasConditions(ConditionsDefinition? conditions)
    {
        return HasStaticConditions(conditions) || HasDynamicConditions(conditions);
    }

    internal static bool HasDynamicConditions(ConditionsDefinition? conditions)
    {
        return conditions != null &&
               (conditions.TimeOfDay != null ||
                HasAnyValues(conditions.RequiredEnvironments));
    }

    internal static bool HasStaticConditions(ConditionsDefinition? conditions)
    {
        return conditions != null &&
               (conditions.ResolvedBiomeMask.HasValue ||
                HasAnyValues(conditions.Biomes) ||
                HasAnyValues(conditions.Locations) ||
                conditions.InDungeon.HasValue);
    }

    internal static bool HasCharacterConditions(ConditionsDefinition? conditions)
    {
        return HasConditions(conditions) ||
               HasAnyValues(conditions?.States) || HasAnyValues(conditions?.Factions);
    }

    internal static bool AreSatisfied(GameObject gameObject, ConditionsDefinition? conditions)
    {
        if (conditions == null) return true;
        if (!AreStaticConditionsSatisfied(gameObject, conditions)) return false;

        if (conditions.TimeOfDay != null && !MatchesTimeOfDay(conditions.TimeOfDay))
        {
            return false;
        }

        if (HasAnyValues(conditions.RequiredEnvironments))
        {
            string? currentEnvironment = EnvMan.instance?.GetCurrentEnvironment()?.m_name;
            if (string.IsNullOrWhiteSpace(currentEnvironment))
            {
                return false;
            }

            string resolvedEnvironment = currentEnvironment!;
            if (!conditions.RequiredEnvironments!.Any(name => MatchesName(resolvedEnvironment, name)))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool AreStaticConditionsSatisfied(GameObject gameObject, ConditionsDefinition? conditions, string? resolvedLocationName = null)
    {
        if (!HasStaticConditions(conditions))
        {
            return true;
        }

        ConditionsDefinition activeConditions = conditions!;
        Vector3 position = gameObject.transform.position;

        if (HasBiomeCondition(activeConditions))
        {
            Heightmap.Biome currentBiome = WorldGenerator.instance?.GetBiome(position) ?? Heightmap.FindBiome(position);
            if (!MatchesBiomeCondition(currentBiome, activeConditions))
            {
                return false;
            }
        }

        if (HasAnyValues(activeConditions.Locations))
        {
            string? currentLocation = ResolveLocationName(gameObject, position, resolvedLocationName);
            if (string.IsNullOrWhiteSpace(currentLocation))
            {
                return false;
            }

            string resolvedLocation = currentLocation!;
            if (!activeConditions.Locations!.Any(name => MatchesName(resolvedLocation, name)))
            {
                return false;
            }
        }

        if (activeConditions.InDungeon.HasValue)
        {
            bool isInDungeon = Character.InInterior(position);
            if (isInDungeon != activeConditions.InDungeon.Value)
            {
                return false;
            }
        }

        return true;
    }

    internal static string? GetResolvedLocationNameForConditions(GameObject gameObject)
    {
        if (gameObject == null)
        {
            return null;
        }

        return ResolveLocationName(gameObject, gameObject.transform.position, null);
    }

    internal static bool AreDynamicConditionsSatisfied(
        ConditionsDefinition? conditions,
        int timeOfDayPhaseMarker,
        string? environmentName)
    {
        if (conditions == null)
        {
            return true;
        }

        if (conditions.TimeOfDay != null && !MatchesTimeOfDay(conditions.TimeOfDay, timeOfDayPhaseMarker))
        {
            return false;
        }

        if (HasAnyValues(conditions.RequiredEnvironments))
        {
            string resolvedEnvironment = (environmentName ?? "").Trim();
            if (resolvedEnvironment.Length == 0 ||
                !conditions.RequiredEnvironments!.Any(name => MatchesName(resolvedEnvironment, name)))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool AreSatisfied(Character character, ConditionsDefinition? conditions)
    {
        if (!HasCharacterConditions(conditions))
        {
            return true;
        }

        if (character == null)
        {
            return false;
        }

        if (!AreSatisfied(character.gameObject, conditions))
        {
            return false;
        }

        ConditionsDefinition activeConditions = conditions!;
        if (HasAnyValues(activeConditions.Factions))
        {
            Character.Faction currentFaction = character.GetFaction();
            if (!activeConditions.Factions!.Any(name => MatchesFaction(currentFaction, name)))
            {
                return false;
            }
        }

        if (HasAnyValues(activeConditions.States))
        {
            if (!activeConditions.States!.Any(name => MatchesCreatureState(character, name)))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool HasAnyValues(List<string>? values)
    {
        return values != null && values.Any(value => !string.IsNullOrWhiteSpace(value));
    }

    private static bool HasBiomeCondition(ConditionsDefinition? conditions)
    {
        return conditions != null &&
               (conditions.ResolvedBiomeMask.HasValue || HasAnyValues(conditions.Biomes));
    }

    private static bool MatchesBiomeCondition(Heightmap.Biome currentBiome, ConditionsDefinition? conditions)
    {
        if (conditions?.ResolvedBiomeMask.HasValue == true)
        {
            return (currentBiome & conditions.ResolvedBiomeMask.Value) != 0;
        }

        return conditions?.Biomes?.Any(name => MatchesBiome(currentBiome, name)) == true;
    }

    private static bool MatchesBiome(Heightmap.Biome currentBiome, string configuredBiome)
    {
        return BiomeResolutionSupport.MatchesBiome(currentBiome, configuredBiome);
    }

    private static bool MatchesName(string currentValue, string configuredValue)
    {
        string trimmedName = (configuredValue ?? "").Trim();
        return trimmedName.Length > 0 && string.Equals(currentValue, trimmedName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesTimeOfDay(TimeOfDayDefinition configuredTimeOfDay)
    {
        return TimeOfDayFormatting.MatchesCurrentTime(configuredTimeOfDay);
    }

    private static bool MatchesTimeOfDay(TimeOfDayDefinition configuredTimeOfDay, int phaseMarker)
    {
        if (!configuredTimeOfDay.HasValues())
        {
            return false;
        }

        return configuredTimeOfDay.Values.Any(value => MatchesTimeOfDayToken(value, phaseMarker));
    }

    private static bool MatchesTimeOfDayToken(string token, int phaseMarker)
    {
        string normalized = (token ?? "").Trim().ToLowerInvariant();
        return normalized switch
        {
            "day" => phaseMarker == 1,
            "night" => phaseMarker == 0,
            _ => false
        };
    }

    private static bool MatchesFaction(Character.Faction currentFaction, string configuredFaction)
    {
        return FactionIntegration.Matches(currentFaction, configuredFaction);
    }

    private static bool MatchesCreatureState(Character character, string configuredState)
    {
        string normalizedState = (configuredState ?? "").Trim().ToLowerInvariant();
        if (normalizedState.Length == 0)
        {
            return false;
        }

        bool isTamed = character.IsTamed();
        MonsterAI? monsterAI = character.GetComponent<MonsterAI>();
        bool isEvent = monsterAI != null && monsterAI.IsEventCreature();

        return normalizedState switch
        {
            "default" => !isTamed && !isEvent,
            "tamed" => isTamed,
            "event" => isEvent,
            _ => false
        };
    }

    private static string? ResolveLocationName(GameObject? gameObject, Vector3 position, string? explicitLocationName)
    {
        string trimmedExplicitName = (explicitLocationName ?? "").Trim();
        if (trimmedExplicitName.Length > 0)
        {
            return trimmedExplicitName;
        }

        EnsureLocationResolutionCacheState();

        if (SpawnerManager.TryGetResolvedLocationNameForConditions(gameObject, out string resolvedSpawnerLocation) &&
            !string.IsNullOrWhiteSpace(resolvedSpawnerLocation))
        {
            CacheResolvedLocationName(gameObject, position, resolvedSpawnerLocation, CachedLocationResolutionMode.Stable);
            return resolvedSpawnerLocation;
        }

        string? parentLocationName = GetOwningLocationName(gameObject);
        if (!string.IsNullOrWhiteSpace(parentLocationName))
        {
            CacheResolvedLocationName(gameObject, position, parentLocationName, CachedLocationResolutionMode.Stable);
            return parentLocationName;
        }

        if (TryGetCachedLocationResolution(gameObject, position, out string? cachedLocationName))
        {
            return cachedLocationName;
        }

        string? zoneLocationName = GetZoneMatchedLocationName(position);
        if (!string.IsNullOrWhiteSpace(zoneLocationName))
        {
            CacheResolvedLocationName(gameObject, position, zoneLocationName, CachedLocationResolutionMode.Spatial);
            return zoneLocationName;
        }

        string? spatialLocationName = GetLocationName(position);
        CacheResolvedLocationName(gameObject, position, spatialLocationName, CachedLocationResolutionMode.Spatial);
        return spatialLocationName;
    }

    private static string? GetOwningLocationName(GameObject? gameObject)
    {
        if (gameObject == null)
        {
            return null;
        }

        Location? location = gameObject.GetComponentInParent<Location>(true);
        if (location != null &&
            TryResolveLocationPrefabName(location, out string resolvedPrefabName) &&
            !string.IsNullOrWhiteSpace(resolvedPrefabName))
        {
            return resolvedPrefabName;
        }

        return location != null ? GetLocationName(location) : null;
    }

    private static string? GetLocationName(Vector3 position)
    {
        Location? location = Location.GetLocation(position);
        if (location != null &&
            TryResolveLocationPrefabName(location, out string resolvedPrefabName) &&
            !string.IsNullOrWhiteSpace(resolvedPrefabName))
        {
            return resolvedPrefabName;
        }

        return location != null ? GetLocationName(location) : null;
    }

    private static string? GetZoneMatchedLocationName(Vector3 position)
    {
        if (ZoneSystem.instance == null)
        {
            return null;
        }

        Vector2s zone = ZoneSystem.GetZone(position);
        if (!ZoneSystem.instance.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance locationInstance))
        {
            return null;
        }

        float radius = Mathf.Max(locationInstance.m_location.m_exteriorRadius, locationInstance.m_location.m_interiorRadius);
        if (radius <= 0f || Utils.DistanceXZ(locationInstance.m_position, position) > radius)
        {
            return null;
        }

        Location? liveZoneLocation = Location.GetZoneLocation(position);
        if (liveZoneLocation != null &&
            TryResolveLocationPrefabName(liveZoneLocation, out string resolvedPrefabName) &&
            !string.IsNullOrWhiteSpace(resolvedPrefabName))
        {
            return resolvedPrefabName;
        }

        string prefabName = GetZoneLocationPrefabName(locationInstance.m_location);
        return prefabName.Length > 0 ? prefabName : null;
    }

    private static void EnsureLocationResolutionCacheState()
    {
        int zoneSystemId = ZoneSystem.instance != null ? ZoneSystem.instance.GetInstanceID() : 0;
        int locationInstanceCount = ZoneSystem.instance?.m_locationInstances.Count ?? 0;
        if (_lastLocationResolutionZoneSystemId == zoneSystemId &&
            _lastLocationResolutionLocationInstanceCount == locationInstanceCount)
        {
            return;
        }

        _locationResolutionEpoch++;
        CachedLocationResolutionsByObjectId.Clear();
        _lastLocationResolutionZoneSystemId = zoneSystemId;
        _lastLocationResolutionLocationInstanceCount = locationInstanceCount;
    }

    private static bool TryGetCachedLocationResolution(GameObject? gameObject, Vector3 position, out string? locationName)
    {
        locationName = null;
        if (gameObject == null)
        {
            return false;
        }

        if (!CachedLocationResolutionsByObjectId.TryGetValue(gameObject.GetInstanceID(), out CachedLocationResolution? cachedResolution))
        {
            return false;
        }

        Vector2s currentZone = ZoneSystem.GetZone(position);
        if (cachedResolution.Epoch != _locationResolutionEpoch || cachedResolution.Zone != currentZone)
        {
            return false;
        }

        if (cachedResolution.Mode == CachedLocationResolutionMode.Spatial)
        {
            Vector3 delta = position - cachedResolution.Position;
            float distanceSqr = (delta.x * delta.x) + (delta.z * delta.z);
            if (distanceSqr > SpatialResolutionReuseDistanceSqr)
            {
                return false;
            }
        }

        locationName = cachedResolution.HasLocationName ? cachedResolution.LocationName : null;
        return true;
    }

    private static void CacheResolvedLocationName(GameObject? gameObject, Vector3 position, string? locationName, CachedLocationResolutionMode mode)
    {
        if (gameObject == null)
        {
            return;
        }

        if (CachedLocationResolutionsByObjectId.Count >= MaxCachedLocationResolutions)
        {
            CachedLocationResolutionsByObjectId.Clear();
            _locationResolutionEpoch++;
        }

        CachedLocationResolutionsByObjectId[gameObject.GetInstanceID()] = new CachedLocationResolution
        {
            Epoch = _locationResolutionEpoch,
            Zone = ZoneSystem.GetZone(position),
            Position = position,
            LocationName = (locationName ?? "").Trim(),
            HasLocationName = !string.IsNullOrWhiteSpace(locationName),
            Mode = mode
        };
    }

    private static string? GetLocationName(Location location)
    {
        if (TryResolveLocationPrefabName(location, out string resolvedPrefabName) &&
            !string.IsNullOrWhiteSpace(resolvedPrefabName))
        {
            return resolvedPrefabName;
        }

        if (ZoneSystem.instance != null)
        {
            Vector2s zone = ZoneSystem.GetZone(location.transform.position);
            if (ZoneSystem.instance.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance locationInstance))
            {
                string prefabName = GetZoneLocationPrefabName(locationInstance.m_location);
                if (prefabName.Length > 0)
                {
                    return prefabName;
                }
            }
        }

        return TrimCloneSuffix(location.gameObject.name);
    }

    private static bool TryResolveLocationPrefabName(Location? location, out string prefabName)
    {
        prefabName = "";
        if (location == null)
        {
            return false;
        }

        if (TryGetZoneLocationPrefabName(location.transform.position, out prefabName))
        {
            return true;
        }

        prefabName = TrimCloneSuffix(location.gameObject.name).Trim();
        return prefabName.Length > 0;
    }

    private static bool TryGetZoneLocationPrefabName(Vector3 position, out string prefabName)
    {
        prefabName = "";
        if (ZoneSystem.instance == null)
        {
            return false;
        }

        Vector2s zone = ZoneSystem.GetZone(position);
        if (!ZoneSystem.instance.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance locationInstance))
        {
            return false;
        }

        float radius = Mathf.Max(locationInstance.m_location.m_exteriorRadius, locationInstance.m_location.m_interiorRadius);
        if (radius > 0f && Utils.DistanceXZ(locationInstance.m_position, position) > radius)
        {
            return false;
        }

        string candidate = GetZoneLocationPrefabName(locationInstance.m_location);
        if (candidate.Length == 0)
        {
            return false;
        }

        prefabName = candidate;
        return true;
    }

    private static string GetZoneLocationPrefabName(ZoneSystem.ZoneLocation? location)
    {
        return (location?.m_prefabName ?? location?.m_prefab.name ?? "").Trim();
    }

    private static string TrimCloneSuffix(string name)
    {
        const string cloneSuffix = "(Clone)";
        return name.EndsWith(cloneSuffix, StringComparison.Ordinal)
            ? name.Substring(0, name.Length - cloneSuffix.Length)
            : name;
    }

}
