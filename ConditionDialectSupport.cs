using System;

namespace DropNSpawn;

internal static class ConditionDialectSupport
{
    internal static void StripCharacterOnlyFields(ConditionsDefinition? conditions, string context, Action<string> warn)
    {
        if (conditions == null) return;

        if (conditions.States is { Count: > 0 })
        {
            Warn("states", "state filters are only valid for character-drop conditions", context, warn);
            conditions.States = null;
        }

        if (conditions.Factions is { Count: > 0 })
        {
            Warn("factions", "faction filters are only valid for character-drop conditions", context, warn);
            conditions.Factions = null;
        }
    }

    internal static void StripUnsupportedSpawnerTargetFields(
        ConditionsDefinition? conditions,
        string context,
        bool isCreatureSpawner,
        Action<string> warn)
    {
        if (conditions == null) return;

        if (conditions.Locations is { Count: > 0 })
        {
            Warn("locations", "spawner entries use the top-level locations selector", context, warn);
            conditions.Locations = null;
        }

        StripCharacterOnlyFields(conditions, context, warn);
        if (isCreatureSpawner && conditions.TimeOfDay != null)
        {
            Warn("timeOfDay", "creatureSpawner uses creatureSpawner.timeOfDay for runtime time-of-day gating", context, warn);
            conditions.TimeOfDay = null;
        }
    }

    private static void Warn(string fieldName, string reason, string context, Action<string> warn) =>
        warn($"Entry '{context}' uses conditions.{fieldName}, but {reason}. The key was ignored.");
}
