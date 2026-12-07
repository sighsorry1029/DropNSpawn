using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using Multipliers = (float Interval, decimal Cap, decimal Group);
using SpawnValues = (float Interval, int Cap, int Min, int Max);

namespace DropNSpawn;

internal static partial class SpawnSystemManager
{
    internal const double MinimumIntervalMultiplier = 0.01;

    // Candidate-only marker: the shared loader must defer, never commit unscaled rows.
    private sealed class WaitingForTweakBiomes : List<CanonicalSpawnSystemEntry>
    {
        internal WaitingForTweakBiomes(IEnumerable<CanonicalSpawnSystemEntry> entries) : base(entries) { }
    }

    private static string GlobalTweaksStem => PluginSettingsFacade.GetYamlDomainFilePrefix("spawnsystem") + ".globaltweaks";
    private static Multipliers GlobalMultipliers => (PluginBoundSettings.WorldSpawnIntervalMultiplier?.Value ?? 1f,
        (decimal)(PluginBoundSettings.WorldMaxSpawnedMultiplier?.Value ?? 1f),
        (decimal)(PluginBoundSettings.WorldGroupSizeMultiplier?.Value ?? 1f));

    private static string GlobalTweakConfigKey()
    {
        var factors = GlobalMultipliers;
        return FormattableString.Invariant($"{factors.Interval:R}|{factors.Cap}|{factors.Group}");
    }
    private static bool HasPolicyName(string? path, string stem)
    {
        string name = Path.GetFileName(path ?? "");
        return name.Equals(stem + ".yml", StringComparison.OrdinalIgnoreCase) ||
               name.Equals(stem + ".yaml", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLegacyIntervalPath(string? path) => HasPolicyName(path, PluginSettingsFacade.GetYamlDomainFilePrefix("spawnintervals"));
    private static bool IsTweakInput(string? path) => HasPolicyName(path, GlobalTweaksStem) || IsLegacyIntervalPath(path);
    private static IEnumerable<string> EnumerateTweakInputs() =>
        PluginSettingsFacade.EnumerateSupplementalOverrideConfigurationPaths("*.y*ml", IsTweakInput);

    private static void EnsureGlobalTweaksFileExists()
    {
        if (EnumerateTweakInputs().Any(path => !IsLegacyIntervalPath(path))) return;
        string path = Path.Combine(DropNSpawnPlugin.YamlConfigDirectoryPath, GlobalTweaksStem + ".yml");
        string template =
            "# Normal world spawns only. Uncomment a biome to override [5 - World Spawns].\n" +
            "# Order: [spawnInterval, maxSpawned, groupSize]. Use 1 to 3 numbers, left to right.\n" +
            "# Unlisted biomes and omitted trailing values follow the cfg. Use 1 for no scaling.\n" +
            "# Minimum interval multiplier: 0.01. Cap and group multipliers must be positive.\n\n" +
            $"# Vanilla biomes: {string.Join(", ", BiomeOutputOrder)}\n" +
            "# EWD custom biomes: use their registered names.\n\n" +
            "# Meadows: [0.5]           # Half the wait between spawn checks\n" +
            "# BlackForest: [0.5, 2]    # Half the wait and double the spawn cap\n" +
            "# MyCustomBiome: [1, 1, 2] # Keep the base interval and cap; double the group size\n";
        Directory.CreateDirectory(DropNSpawnPlugin.YamlConfigDirectoryPath);
        try { WriteSpawnYamlAtomically(path, null, template); }
        catch (IOException) when (File.Exists(path)) { return; } // A user's concurrent file wins.
        DropNSpawnPlugin.DropNSpawnLogger.LogInfo($"Created world spawn tweaks at {path}.");
    }

    private static Dictionary<string, Multipliers> ParseGlobalTweaks(string yaml, Multipliers global)
    {
        Dictionary<string, Multipliers> result = new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(yaml)) return result;
        YamlStream stream = new();
        using StringReader reader = new(yaml);
        stream.Load(reader);
        if (stream.Documents.Count == 0) return result;
        if (stream.Documents.Count != 1)
            throw new YamlException("Use one biome-to-multiplier mapping, not multiple YAML documents.");
        YamlNode root = stream.Documents[0].RootNode;
        if (root is YamlScalarNode empty && string.IsNullOrEmpty(empty.Value)) return result;
        if (root is not YamlMappingNode mapping)
            throw new YamlException(root.Start, root.End, "Expected a biome mapping, for example 'Meadows: [0.5, 2, 2]'.");
        foreach (KeyValuePair<YamlNode, YamlNode> pair in mapping.Children)
        {
            string name = pair.Key is YamlScalarNode key ? (key.Value ?? "").Trim() : "";
            if (name.Length == 0 || name.Contains(",") ||
                long.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
                name.Equals("All", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Land", StringComparison.OrdinalIgnoreCase))
                throw new YamlException(pair.Key.Start, pair.Key.End, "Use an individual biome name, not All/None/Land or a numeric/composite mask.");
            if (pair.Value is not YamlSequenceNode tuple || tuple.Style != SequenceStyle.Flow || tuple.Children.Count is < 1 or > 3)
                throw new YamlException(pair.Value.Start, pair.Value.End, $"Expected '{name}: [spawnInterval, maxSpawned, groupSize]' with 1 to 3 multipliers.");
            string? Scalar(int i) => (tuple.Children[i] as YamlScalarNode)?.Value;
            YamlException InvalidValue(int i, string field) => new(tuple.Children[i].Start, tuple.Children[i].End,
                $"'{name}' {field} multiplier must be a finite positive number. To use cfg defaults, omit trailing values; do not use null.");
            decimal CountFactor(int i, decimal fallback)
            {
                if (i >= tuple.Children.Count) return fallback;
                if (decimal.TryParse(Scalar(i), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal factor) && factor > 0) return factor;
                throw InvalidValue(i, i == 1 ? "maxSpawned" : "groupSize");
            }
            // Check the input before rounding it to the game's float (e.g. 0.0099999999).
            if (!double.TryParse(Scalar(0), NumberStyles.Float, CultureInfo.InvariantCulture, out double interval) ||
                !(interval >= MinimumIntervalMultiplier) || float.IsInfinity((float)interval))
                throw new YamlException(tuple.Children[0].Start, tuple.Children[0].End,
                    $"'{name}' spawnInterval multiplier must be a finite number of at least 0.01. Leave the biome unlisted to inherit all cfg values.");
            if (result.ContainsKey(name))
                throw new YamlException(pair.Key.Start, pair.Key.End, $"Duplicate biome '{name}'.");
            result.Add(name, ((float)interval, CountFactor(1, global.Cap), CountFactor(2, global.Group)));
        }
        return result;
    }

    private static Dictionary<Heightmap.Biome, Multipliers> ResolveGlobalTweaks(Dictionary<string, Multipliers> policy)
    {
        Dictionary<Heightmap.Biome, Multipliers> result = new();
        foreach (var pair in policy)
        {
            if (!BiomeResolutionSupport.TryResolveBiomeToken(pair.Key, out Heightmap.Biome biome))
                throw new YamlException($"Unknown biome '{pair.Key}' after biome registration. Check its EWD name and server configuration.");
            uint bits = unchecked((uint)(int)biome);
            if (bits == 0 || (bits & (bits - 1)) != 0)
                throw new YamlException($"'{pair.Key}' is not an individual biome.");
            if (result.ContainsKey(biome))
                throw new YamlException($"More than one key refers to biome '{pair.Key}'. Use only one name per biome.");
            result.Add(biome, pair.Value);
        }
        return result;
    }

    private static void ApplyLocalGlobalTweaks(LocalLoadResult<CanonicalSpawnSystemEntry> result,
        List<ConfigurationLoadSupport.LocalYamlDocument> documents)
    {
        if (result.Errors.Count > 0) return;
        try
        {
            foreach (var old in documents.Where(d => IsLegacyIntervalPath(d.Path)))
            {
                // The old generated file is comments + {}. Never migrate, delete or apply it.
                if (old.ReadError != null || !IsEmptyLegacyPolicy(old.Yaml ?? ""))
                    result.Warnings.Add($"Ignored retired policy '{old.Path}'. Move settings into {GlobalTweaksStem}.yml (e.g. Meadows: [0.5]); the old file is not applied.");
            }
            var current = documents.Where(d => !IsLegacyIntervalPath(d.Path)).ToList();
            if (current.Count > 1)
                throw new YamlException($"Only one {GlobalTweaksStem}.yml (or .yaml) is allowed, including subfolders.");
            var document = current.FirstOrDefault();
            if (document?.ReadError != null) throw new IOException(document.ReadError);
            var global = GlobalMultipliers;
            var policy = ParseGlobalTweaks(document?.Yaml ?? "", global);
            if (ShouldDeferForExpandWorldDataBiomeReady(result.Entries) ||
                (policy.Count > 0 && BiomeResolutionSupport.ShouldWaitForExpandWorldDataBiomeResolution(policy.Keys, null)))
            {
                result.Entries = new WaitingForTweakBiomes(result.Entries);
                return;
            }
            result.Entries = MaterializeGlobalTweaks(result.Entries, ResolveGlobalTweaks(policy), global);
            // Normalize the aggregate once: originals and generated children may have identical content.
            foreach (CanonicalSpawnSystemEntry entry in result.Entries) entry.RuleId = "";
            NormalizeConfiguration(result.Entries);
            result.ParsedEntryCount = result.Entries.Count;
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Failed to apply world spawn tweaks ({string.Join(", ", documents.Select(d => d.Path))}){FormatYamlExceptionLocation(ex)}. {ex.Message}");
        }
    }

    private static bool IsEmptyLegacyPolicy(string yaml)
    {
        using StringReader reader = new(yaml);
        var stream = new YamlStream();
        try { stream.Load(reader); }
        catch (YamlException) { return false; }
        return stream.Documents.Count == 0 || (stream.Documents.Count == 1 &&
            stream.Documents[0].RootNode is YamlMappingNode { Children.Count: 0 } or YamlScalarNode { Value: null or "" });
    }

    private static List<CanonicalSpawnSystemEntry> MaterializeGlobalTweaks(List<CanonicalSpawnSystemEntry> source,
        Dictionary<Heightmap.Biome, Multipliers> policy, Multipliers global)
    {
        // Local candidates only. Clients receive these detached, effective rows through the existing transport.
        Multipliers identity = (1f, 1m, 1m);
        if (global == identity && policy.Values.All(value => value == identity))
            return NetworkPayloadSyncSupport.CloneEntries(Descriptor, source);
        var cloneEntry = NetworkPayloadSyncSupport.GetEntryCloner(Descriptor);
        SpawnSystem.SpawnData defaults = new();
        List<CanonicalSpawnSystemEntry> result = new(source.Count);
        foreach (CanonicalSpawnSystemEntry entry in source)
        {
            SpawnSystemSpawnDefinition? spawn = entry.SpawnSystem;
            Heightmap.Biome mask = defaults.m_biome;
            if (spawn?.Biomes?.Count > 0 && !BiomeResolutionSupport.TryResolveBiomeMask(spawn.Biomes, out mask))
            {
                // Preserve the existing per-entry diagnostic/skip policy for invalid spawn rows.
                result.Add(cloneEntry(entry));
                continue;
            }
            SpawnValues baseline = (Math.Max(0.01f, spawn?.SpawnInterval ?? defaults.m_spawnInterval),
                Math.Max(0, spawn?.MaxSpawned ?? defaults.m_maxSpawned),
                Math.Max(1, spawn?.GroupSizeMin ?? defaults.m_groupSizeMin),
                Math.Max(1, spawn?.GroupSizeMax ?? defaults.m_groupSizeMax));
            Dictionary<SpawnValues, Heightmap.Biome> groups = new();
            uint bits = unchecked((uint)(int)mask);
            for (int i = 0; i < 32; i++)
            {
                uint bit = 1u << i;
                if ((bits & bit) == 0) continue;
                Heightmap.Biome biome = (Heightmap.Biome)unchecked((int)bit);
                SpawnValues values = baseline;
                var factors = policy.TryGetValue(biome, out var replacement) ? replacement : global;
                if (factors != identity)
                {
                    values.Interval = Math.Max(0.01f, baseline.Interval * factors.Interval);
                    if (float.IsNaN(values.Interval) || float.IsInfinity(values.Interval))
                        throw new YamlException($"Non-finite interval for '{entry.Prefab}' at {entry.SourcePath}:{entry.SourceLine}.");
                    if (factors.Cap != 1m) values.Cap = ScaleCount(baseline.Cap, factors.Cap, "maxSpawned", int.MaxValue);
                    if (factors.Group != 1m)
                    {
                        // Vanilla uses max + 1 for its random draw and target * 2 for placement attempts.
                        values.Min = ScaleCount(baseline.Min, factors.Group, "groupSize", int.MaxValue / 2);
                        values.Max = ScaleCount(baseline.Max, factors.Group, "groupSize", int.MaxValue / 2);
                    }
                }
                groups.TryGetValue(values, out Heightmap.Biome groupMask);
                groups[values] = groupMask | biome;
            }
            if (groups.Count == 0 || (groups.Count == 1 && groups.ContainsKey(baseline)))
            {
                result.Add(cloneEntry(entry));
                continue;
            }
            foreach (var group in groups.OrderBy(pair => pair.Key))
            {
                CanonicalSpawnSystemEntry child = cloneEntry(entry);
                child.SpawnSystem ??= new SpawnSystemSpawnDefinition();
                var effective = group.Key;
                if (effective.Interval != baseline.Interval) child.SpawnSystem.SpawnInterval = effective.Interval;
                if (effective.Cap != baseline.Cap) child.SpawnSystem.MaxSpawned = effective.Cap;
                if (effective.Min != baseline.Min || effective.Max != baseline.Max)
                {
                    child.SpawnSystem.GroupSize = RangeFormatting.From(effective.Min, effective.Max);
                    child.SpawnSystem.GroupSizeMin = effective.Min;
                    child.SpawnSystem.GroupSizeMax = effective.Max;
                }
                if (groups.Count > 1)
                {
                    // Never emit All/Land for a child: resolving that shorthand again could
                    // widen its mask to include custom biomes assigned to a different group.
                    List<string> names = new();
                    uint groupBits = unchecked((uint)(int)group.Value);
                    for (int i = 0; i < 32; i++)
                        if ((groupBits & (1u << i)) != 0)
                            names.Add(BiomeResolutionSupport.GetBiomeDisplayName((Heightmap.Biome)unchecked((int)(1u << i))));
                    child.SpawnSystem.Biomes = names.OrderBy(name => name, StringComparer.Ordinal).ToList();
                    child.SpawnSystem.ResolvedBiomeMask = group.Value;
                    child.LowTierGlobalKeySource = (mask & LowTierBiomeGlobalKeySpawnSystemFilter) != 0;
                }
                result.Add(child);
            }

            int ScaleCount(int count, decimal factor, string field, int limit)
            {
                if (count == 0) return 0; // Native maxSpawned: 0 means unlimited.
                if (factor <= limit + 1m)
                {
                    decimal rounded = decimal.Round(count * factor, 0, MidpointRounding.AwayFromZero);
                    if (rounded <= limit) return Math.Max(1, (int)rounded);
                }
                throw new YamlException($"Scaled {field} is too large for '{entry.Prefab}' at {entry.SourcePath}:{entry.SourceLine}.");
            }
        }
        return result;
    }
}
