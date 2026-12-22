using System;
using System.Collections.Generic;
using System.Linq;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Definition = PersistentEventSystem.PersistentEvent;
using Effects = PersistentEventSystem.EventGraphicalEffects;

namespace DropNSpawn;

// Sparse changes to existing definitions. The native index, map token, location
// and object placement settings are deliberately not part of the YAML contract.
internal sealed class PersistentEventRule
{
    public string Event { get; set; } = "";
    public bool? Enabled { get; set; }
    public FloatRangeDefinition? Radius { get; set; }
    public int? MaxConcurrent { get; set; }
    public FloatRangeDefinition? Duration { get; set; }
    public float[]? Standalone { get; set; }
    public Placement? Conditions { get; set; }
    public string? ForceEnvironment { get; set; }
    public bool? PerBiomeEnvironments { get; set; }
    public string? GraphicalEffects { get; set; }

    internal sealed class Placement
    {
        public List<string>? Biomes { get; set; }
        public FloatRangeDefinition? DistanceFromCenter { get; set; }
        public FloatRangeDefinition? Altitude { get; set; }
        public float? MaxSlope { get; set; }
        public float? MinDistanceFromSimilar { get; set; }
        public List<string>? RequiredGlobalKeys { get; set; }
        public List<string>? ForbiddenGlobalKeys { get; set; }
    }

    internal double NextRoll;

    internal bool CanRoll(double now, Func<string, bool> hasKey)
    {
        if (Enabled == false || Standalone == null || Standalone[0] == 0 || Standalone[1] == 0 || now < NextRoll)
            return false;
        // A reload or world change starts a fresh interval. No catch-up bursts.
        bool first = NextRoll == 0;
        NextRoll = now + Standalone[0];
        return !first && Conditions?.RequiredGlobalKeys?.TrueForAll(key => hasKey(key)) != false &&
               Conditions?.ForbiddenGlobalKeys?.Exists(key => hasKey(key)) != true;
    }

    private static readonly IDeserializer Reader = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).WithDuplicateKeyChecking().Build();
    private static readonly ISerializer Writer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).WithQuotingNecessaryStrings()
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();

    internal static List<PersistentEventRule> Parse(string yaml) =>
        Reader.Deserialize<List<PersistentEventRule>>(yaml) ?? new();

    internal static List<Definition> Prepare(List<Definition> originals, List<PersistentEventRule> rules,
        float waterLevel, out Dictionary<int, PersistentEventRule> byIndex)
    {
        byIndex = new();
        if (rules.Count == 0) return originals;
        List<Definition> candidate = new(originals);
        foreach (var rule in rules)
        {
            if (rule == null || string.IsNullOrWhiteSpace(rule.Event))
                throw new FormatException("Each persistent event override requires an event name.");
            string name = rule.Event.Trim();
            bool Matches(Definition item) => string.Equals(item?.internalName, name, StringComparison.OrdinalIgnoreCase);
            int index = originals.FindIndex(Matches);
            if (index < 0 || originals.FindLastIndex(Matches) != index)
                throw new FormatException($"Unknown or ambiguous persistent event '{name}'. Check DNS_persistentevents.reference.yml.");
            if (byIndex.ContainsKey(index))
                throw new FormatException($"Duplicate persistent event override '{name}'.");
            byIndex.Add(index, rule);
            candidate[index] = rule.Apply(originals[index], waterLevel);
        }
        return candidate;
    }

    private Definition Apply(Definition source, float waterLevel)
    {
        FormatException Invalid(string field) => new($"Invalid {field} for persistent event '{Event}'.");
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        (float min, float max) Range(FloatRangeDefinition? range, float low, float high, string name)
        {
            if (range == null) return (low, high);
            float min = range.Min ?? low, max = range.Max ?? high;
            if (!range.HasValues() || !Finite(min) || !Finite(max) || min > max) throw Invalid(name);
            return (min, max);
        }

        var c = Conditions;
        var radius = Range(Radius, source.minRadius, source.maxRadius, "radius");
        if (Radius != null && radius.min <= 0) throw Invalid("radius (must be positive)");
        var distance = Range(c?.DistanceFromCenter, source.minDistanceFromCenter, source.maxDistanceFromCenter, "distanceFromCenter");
        if (c?.DistanceFromCenter != null && distance.min < 0) throw Invalid("distanceFromCenter");
        var altitude = Range(c?.Altitude, source.minHeight - waterLevel, source.maxHeight - waterLevel, "altitude");
        var duration = Range(Duration, source.hasDuration ? source.minDurationInSeconds : 0,
            source.hasDuration ? source.maxDurationInSeconds : 0, "duration");
        if (Duration != null && (duration.min < 0 || duration.min == 0 && duration.max != 0))
            throw Invalid("duration (0 or positive seconds)");
        if (MaxConcurrent is < -1 or 0) throw Invalid("maxConcurrent (-1 or a positive integer)");
        if (c?.MaxSlope is float slope && (!Finite(slope) || slope < 0 || slope > 90)) throw Invalid("maxSlope");
        if (c?.MinDistanceFromSimilar is float spacing && (!Finite(spacing) || spacing < 0))
            throw Invalid("minDistanceFromSimilar");
        if (Standalone != null && (Standalone.Length != 2 || !Finite(Standalone[0]) || (Standalone[0] != 0 && Standalone[0] < 1) ||
            !Finite(Standalone[1]) || Standalone[1] < 0 || Standalone[1] > 100))
            throw Invalid("standalone [seconds (0 or >= 1), chance 0..100]");
        if (c?.RequiredGlobalKeys?.Exists(string.IsNullOrWhiteSpace) == true ||
            c?.ForbiddenGlobalKeys?.Exists(string.IsNullOrWhiteSpace) == true) throw Invalid("global keys");

        var biomes = source.biomes;
        if (c?.Biomes is { } names)
        {
            if (names.Count == 0) biomes = BiomeResolutionSupport.GetKnownBiomeMask();
            else if (names.Exists(string.IsNullOrWhiteSpace) || !BiomeResolutionSupport.TryResolveBiomeMask(names, out biomes))
                throw Invalid("biomes");
        }
        Effects effects = source.graphicalEffects;
        if (GraphicalEffects != null)
        {
            string value = GraphicalEffects.Trim();
            if (value.Equals("All", StringComparison.OrdinalIgnoreCase)) effects = (Effects)(-1);
            else if (value.Equals("None", StringComparison.OrdinalIgnoreCase)) effects = 0;
            else if (!Enum.TryParse(value, true, out effects) || !Enum.IsDefined(typeof(Effects), effects))
                throw Invalid("graphicalEffects (All, None or Snow)");
        }

        return new Definition
        {
            internalName = source.internalName, mapTokenString = source.mapTokenString,
            locationToSpawn = source.locationToSpawn, objectsToSpawn = source.objectsToSpawn,
            minRadius = radius.min, maxRadius = radius.max, maxConcurrent = MaxConcurrent ?? source.maxConcurrent,
            hasDuration = Duration == null ? source.hasDuration : duration.max > 0,
            minDurationInSeconds = Duration == null ? source.minDurationInSeconds : duration.min,
            maxDurationInSeconds = Duration == null ? source.maxDurationInSeconds : duration.max,
            biomes = biomes, minDistanceFromCenter = distance.min, maxDistanceFromCenter = distance.max,
            minHeight = c?.Altitude?.Min == null ? source.minHeight : altitude.min + waterLevel,
            maxHeight = c?.Altitude?.Max == null ? source.maxHeight : altitude.max + waterLevel,
            maxSlope = c?.MaxSlope ?? source.maxSlope,
            minDistanceFromSimilar = c?.MinDistanceFromSimilar ?? source.minDistanceFromSimilar,
            environmentOverride = ForceEnvironment ?? source.environmentOverride,
            perBiomeEnvironments = PerBiomeEnvironments ?? source.perBiomeEnvironments,
            graphicalEffects = effects
        };
    }

    // Placement, triggers and expiration are authoritative on the server. The game
    // already transmits active positions, radii and durations, but not these visuals.
    internal static string Visuals(List<PersistentEventRule> rules)
    {
        var visuals = rules.Where(r => r.ForceEnvironment != null || r.PerBiomeEnvironments != null || r.GraphicalEffects != null)
            .Select(r => new PersistentEventRule
            {
                Event = r.Event, ForceEnvironment = r.ForceEnvironment, PerBiomeEnvironments = r.PerBiomeEnvironments,
                GraphicalEffects = r.GraphicalEffects
            }).ToList();
        return visuals.Count == 0 ? "" : Writer.Serialize(visuals);
    }

    internal static string Reference(List<Definition> originals, float waterLevel)
    {
        var rules = originals.Where(ev => !string.IsNullOrWhiteSpace(ev?.internalName)).Select(ev => new PersistentEventRule
        {
            Event = ev.internalName, Enabled = true, Radius = RangeFormatting.From(ev.minRadius, ev.maxRadius),
            MaxConcurrent = ev.maxConcurrent > 0 ? ev.maxConcurrent : -1,
            Duration = ev.hasDuration ? RangeFormatting.From(ev.minDurationInSeconds, ev.maxDurationInSeconds) : RangeFormatting.From(0f, 0f),
            Standalone = new[] { 0f, 100f },
            Conditions = new Placement
            {
                Biomes = ev.biomes == Heightmap.Biome.None ? new() { "None" } : BiomeResolutionSupport.ConvertBiomeMaskToNames(ev.biomes),
                DistanceFromCenter = RangeFormatting.From(ev.minDistanceFromCenter, ev.maxDistanceFromCenter),
                Altitude = RangeFormatting.From(ev.minHeight - waterLevel, ev.maxHeight - waterLevel),
                MaxSlope = ev.maxSlope, MinDistanceFromSimilar = ev.minDistanceFromSimilar,
                RequiredGlobalKeys = new(), ForbiddenGlobalKeys = new()
            },
            ForceEnvironment = ev.environmentOverride, PerBiomeEnvironments = ev.perBiomeEnvironments,
            GraphicalEffects = (int)ev.graphicalEffects switch { -1 => "All", 0 => "None", _ => ev.graphicalEffects.ToString() }
        }).ToList();
        return "# Generated reference only. Edit DNS_persistentevents.yml instead.\n" + Writer.Serialize(rules);
    }

    internal const string Template = """
# Persistent world events, not raids. Host/server only. Edit only the fields you want to change.
# See DNS_persistentevents.reference.yml. Use one row per existing event across all files.
# Active EWD Persistent event data takes precedence. Objects and locations are never replaced.
# enabled: false blocks new starts only. maxConcurrent: -1 means unlimited. Distances are meters.
# duration: 0 means no timed end. Time limits affect new starts only and do not remove objects.
# standalone: [seconds, chance %] adds automatic attempts; use 0 to disable or at least 1 second.
# Global keys apply only to automatic attempts. For enemies use spawnSystem.requiredPersistentEvent.
#
# - event: jotun_invasion
#   enabled: true
#   radius: 100~300
#   maxConcurrent: 3
#   duration: 0
#   standalone: [0, 100]
#   conditions:
#     biomes: [Meadows, BlackForest, Swamp, Mountain, Plains]
#     distanceFromCenter: 1000~12000
#     altitude: 5~970
#     maxSlope: 25
#     minDistanceFromSimilar: 400
#     requiredGlobalKeys: []
#     forbiddenGlobalKeys: []
#   forceEnvironment: JotunInvasion
#   perBiomeEnvironments: true
#   graphicalEffects: All # All, None, Snow

""";
}
