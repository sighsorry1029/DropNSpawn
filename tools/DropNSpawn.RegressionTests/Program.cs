using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Exercise the built mod's managed contracts without starting Unity or changing a game profile.
// Reflection keeps test-only access out of the shipped assembly.
internal static partial class Program
{
    private static readonly BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static int _checks;

    private static readonly (string Domain, string Type, string Json)[] Fixtures =
    {
        ("Object", "PrefabConfigurationEntry", """
        {"Prefab":"TestObject","RuleId":"object-rule","SourcePath":"local.yml","SourceLine":12,
         "Conditions":{"Biomes":["Meadows"],"ResolvedBiomeMask":1,"InDungeon":false},
         "Container":{"Rolls":{"Min":1,"Max":2},"DropChance":0.75,"Drops":[{"Item":"Wood","Stack":{"Min":2,"Max":5},"Weight":1}]},
         "PickableItem":{"Drop":{"Item":"Stone","Stack":2},"RandomDrops":[]}}
        """),
        ("Character", "CharacterDropPrefabEntry", """
        {"Prefab":"TestCreature","RuleId":"character-rule","SourcePath":"local.yml","SourceColumn":4,
         "Conditions":{"States":["Tamed"],"TimeOfDay":{"Values":["day"]}},
         "CharacterDrop":{"Drops":[{"Item":"Resin","Amount":{"Min":1,"Max":4},"Chance":0.5,"LevelMultiplierNotAmount":true,"AmountLimit":3,"DropInStack":true}]}}
        """),
        ("Spawner", "SpawnerConfigurationEntry", """
        {"Prefab":"TestSpawner","RuleId":"spawner-rule","SourcePath":"local.yml","Locations":["Crypt"],
         "Conditions":{"RequiredEnvironments":["Rain"],"InDungeon":true},
         "SpawnArea":{"MaxTotalSpawns":7,"Creatures":[{"Creature":"Skeleton","Weight":2,"Level":{"Min":1,"Max":3},"Fields":{"health":"20"},"Objects":["Wood,0,0,0,1"]}]},
         "CreatureSpawner":{"Creature":"Skeleton","RequiredGlobalKey":"start","BlockingGlobalKey":"stop","RespawnTimeMinutes":4,"MaxTotalSpawns":100,"TimeOfDay":{"Values":[]},"Fields":{}}}
        """),
        ("SpawnSystem", "CanonicalSpawnSystemEntry", """
        {"Prefab":"TestWorldSpawn","RuleId":"world-rule","SourcePath":"local.yml","ReferenceOwnerName":"A mod",
         "SpawnSystem":{"Name":"A row","SpawnInterval":12,"Biomes":["Meadows"],"ResolvedBiomeMask":1,
         "RequiredGlobalKey":"key","Fields":{"health":"40"},"Objects":["Wood,0,0,0,1"],"TimeOfDay":{"Values":["night"]}}}
        """),
        ("Event", "EventDefinition", """
        {"Event":"test_event","Settings":["true","30","60"],"Standalone":[10,20],"SpawnerDelay":2,
         "Messages":["start","end"],"ForceEnvironment":"","StartCommands":["command"],"EndCommands":[],
         "Conditions":{"RequiredGlobalKeys":["key"]},
         "Spawns":[{"Prefab":"Skeleton","SpawnSystem":{"SpawnInterval":5,"Fields":{"health":"60"},"Objects":[]}}]}
        """)
    };

    private static int Main(string[] args)
    {
        try
        {
            var options = ParseOptions(args);
            string assemblyPath = Required(options, "--assembly");
            string gamePath = Required(options, "--game-dir");
            string projectPath = options.TryGetValue("--project-dir", out string? configuredProject) ? configuredProject : Directory.GetCurrentDirectory();
            options.TryGetValue("--managed-dir", out string? managedPath);
            options.TryGetValue("--ewd-dll", out string? ewdPath);
            using var current = new ModContract(assemblyPath, gamePath, projectPath, managedPath, ewdPath);
            CheckGameContracts(current);
            // CoreCLR cannot JIT the internal-call wrapper itself; use its managed caller.
            HeadlessZdoFixture.Initialize(current.LoadGameAssembly("assembly_valheim").GetType("ZDO", true)!,
                current.LoadGameAssembly("UnityEngine.CoreModule").GetType("UnityEngine.Quaternion", true)!.GetProperty("eulerAngles")!.GetMethod!);
            Dictionary<string, string> actual = CheckTransportContracts(current);
            if (options.TryGetValue("--baseline", out string? baselinePath))
            {
                using var baseline = new ModContract(baselinePath, gamePath, projectPath, managedPath, ewdPath);
                Dictionary<string, string> expected = CheckTransportContracts(baseline);
                foreach (var domain in expected.GroupBy(pair => pair.Key.Split(':')[0]))
                {
                    if (CheckKnownSchemaUpgrade(current, baseline, domain.Key)) continue;
                    foreach (var pair in domain)
                        Check(actual[pair.Key] == pair.Value, $"wire/signature compatibility: {pair.Key}");
                }
            }
            CheckPayloadLifetime(current);
            CheckNetworkContracts(current);
            CheckCharacterContracts(current);
            CheckInstantLootBlacklistContracts(current);
            CheckEventCompatibilityContracts(current);
            CheckPersistentEventContracts(current);
            CheckLocationReferenceContracts(current, options.GetValueOrDefault("--mwl-manifest"));
            CheckConfigReloadContracts(current);
            CheckEwdCompatibilityContracts(current);
            CheckOptionalEwdContracts(current);
            CheckCreatureSpawnerLimitContracts(current);
            CheckConditionYaml(current);
            CheckSpawnAreaConditions(current);
            CheckDungeonSpawnContracts(current);
            CheckSpawnSystemTimers(current);
            CheckSpawnIntervalPolicies(current);
            CheckPersistentOverrides(current);
            CheckSpawnPrefabImports(current);
            CheckProvenanceCache(current);
            Console.WriteLine($"PASS: {_checks} managed contract checks. Unity gameplay and network execution are not covered.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void CheckConditionYaml(ModContract mod)
    {
        foreach (var (manager, sample) in new[]
        {
            ("ObjectDropManager", "ObjectConditionContent"),
            ("CharacterDropManager", "CharacterConditionContent"),
            ("SpawnerManager", "SpawnerConditionContent")
        })
        {
            string content = (string)mod.Type("ExampleContentWriter").GetField(sample, All)!.GetRawConstantValue()!;
            object parsed = Invoke(mod.Type(manager), null, "ParseConfiguration", content, sample)!;
            var warnings = (List<string>)Property(parsed, "Warnings")!;
            Check(((IList)Property(parsed, "Configuration")!).Count > 0 && warnings.Count == 0,
                $"{sample}: sample must parse without skips; {string.Join("; ", warnings)}");
        }

        string[] removed =
        {
            "level: 2~3", "altitude: 1~10", "distanceFromCenter: 0~500", "inForest: false", "insidePlayerBase: true", "level: null",
            "requiredGlobalKeys: [start]", "forbiddenGlobalKeys: [stop]", "requiredGlobalKeys: null",
            "forbiddenGlobalKeys: stop", "requiredGlobalKeys: [], forbiddenGlobalKeys: [stop]"
        };
        foreach (var (manager, payload) in new[]
        {
            ("ObjectDropManager", "container: { drops: [] }"),
            ("CharacterDropManager", "characterDrop: { drops: [{ item: Wood, levelMultiplier: true }] }"),
            ("SpawnerManager", "spawnArea: { spawnInterval: 30 }"),
            ("SpawnerManager", "creatureSpawner: { creature: Wolf, level: 2~3, allowInsidePlayerBase: true, requiredGlobalKey: start, blockingGlobalKey: stop }")
        })
        {
            string Row(string prefab, string condition) => $"- prefab: {prefab}\n  conditions: {{ {condition} }}\n  {payload}\n";
            string yaml = Row("Empty", "requiredGlobalKeys: [], forbiddenGlobalKeys: []") +
                string.Concat(removed.Select(key => Row("Invalid", key))) +
                Row("Valid", "inDungeon: false, requiredGlobalKeys: [], forbiddenGlobalKeys: []");
            object parsed = Invoke(mod.Type(manager), null, "ParseConfiguration", yaml, "rules.yml")!;
            var entries = (IList)Property(parsed, "Configuration")!;
            var warnings = (List<string>)Property(parsed, "Warnings")!;
            Check(entries.Count == 2 && Property(entries[0]!, "Prefab") is "Empty" &&
                  Property(entries[1]!, "Prefab") is "Valid" && Property(Property(entries[1]!, "Conditions")!, "InDungeon") is false,
                $"{manager}: removed conditions must skip only their own entries; {string.Join("; ", warnings)}");
            Check(warnings.Count == removed.Length && removed.Zip(warnings).All(pair =>
                    pair.Second.Contains(pair.First.Split(", ")[^1].Split(':')[0], StringComparison.OrdinalIgnoreCase)),
                $"{manager}: identify each unsupported key in the warning; {string.Join("; ", warnings)}");
            if (payload.StartsWith("creatureSpawner:", StringComparison.Ordinal))
            {
                object spawner = Property(entries[1]!, "CreatureSpawner")!;
                Check(Property(spawner, "AllowInsidePlayerBase") is true && Property(Property(spawner, "Level")!, "Max") is 3,
                    "Spawner: runtime level and player-base fields remain valid");
                Check(Property(spawner, "RequiredGlobalKey") is "start" && Property(spawner, "BlockingGlobalKey") is "stop",
                    "Spawner: native CreatureSpawner key gates remain valid");
            }
        }
    }

    private static Dictionary<string, string> CheckTransportContracts(ModContract mod)
    {
        Dictionary<string, string> snapshots = new(StringComparer.Ordinal);
        Type network = mod.Type("NetworkPayloadSyncSupport");
        foreach ((string domain, string typeName, string json) in Fixtures)
        {
            Type entryType = mod.Type(typeName);
            object schema = Invoke(network, null, $"Create{domain}EntrySchema")!;
            var entries = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(entryType))!;
            entries.Add(JsonSerializer.Deserialize(json, entryType, JsonOptions)!);
            entries.Add(Activator.CreateInstance(entryType)!);
            byte[] bytes = (byte[])Call(schema, "SerializeEntries", entries)!;
            object restored = Call(schema, "DeserializeEntries", bytes)!;
            Check(bytes.SequenceEqual((byte[])Call(schema, "SerializeEntries", restored)!), $"{domain}: wire roundtrip");
            var cloned = (IList)Call(schema, "CloneEntries", entries)!;
            AssertDetached(entries, cloned, new HashSet<object>(ReferenceEqualityComparer.Instance));
            Check(bytes.SequenceEqual((byte[])Call(schema, "SerializeEntries", cloned)!), $"{domain}: clone payload");
            string signature = (string)Call(schema, "ComputePayloadSignature", entries)!;
            Check(signature == (string)Call(schema, "ComputePayloadSignature", cloned)!, $"{domain}: clone signature");
            snapshots[domain + ":bytes"] = Hash(bytes);
            snapshots[domain + ":signature"] = signature;

            PropertyInfo? source = entryType.GetProperty("SourcePath");
            if (source != null)
            {
                Check((string?)source.GetValue(cloned[0]) == "local.yml", $"{domain}: clone retains provenance");
                Check(source.GetValue(((IList)restored)[0]) == null, $"{domain}: wire omits provenance");
            }
            byte[] invalidVersion = (byte[])bytes.Clone();
            invalidVersion[0] ^= 0x7f;
            ExpectFailure(() => Call(schema, "DeserializeEntries", invalidVersion), $"{domain}: invalid DTO version");
            ExpectFailure(() => Call(schema, "DeserializeEntries", bytes.Take(bytes.Length - 1).ToArray()), $"{domain}: truncated payload");
        }

        object characterSchema = Invoke(network, null, "CreateCharacterEntrySchema")!;
        Type characterType = mod.Type("CharacterDropPrefabEntry");
        byte[][] emptyShapes = new[] { "null", "[]" }.Select(shape =>
        {
            var entries = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(characterType))!;
            entries.Add(JsonSerializer.Deserialize("{\"Prefab\":\"Boar\",\"CharacterDrop\":{\"Drops\":" + shape + "}}", characterType, JsonOptions)!);
            object clone = Call(characterSchema, "CloneEntries", entries)!;
            byte[] bytes = (byte[])Call(characterSchema, "SerializeEntries", clone)!;
            Check(bytes.SequenceEqual((byte[])Call(characterSchema, "SerializeEntries", Call(characterSchema, "DeserializeEntries", bytes)!)!), $"Character drops {shape}: preserved roundtrip");
            return bytes;
        }).ToArray();
        Check(!emptyShapes[0].SequenceEqual(emptyShapes[1]), "Character: null and explicit empty remain distinct on wire");
        snapshots["Character:null"] = Hash(emptyShapes[0]);
        snapshots["Character:empty"] = Hash(emptyShapes[1]);
        return snapshots;
    }

    private static void CheckPayloadLifetime(ModContract mod)
    {
        Type support = mod.Type("SpawnSystemCustomDataSupport");
        Type spawnType = mod.LoadGameAssembly("assembly_valheim").GetType("SpawnSystem+SpawnData", throwOnError: true)!;
        object source = Activator.CreateInstance(spawnType)!;
        Type payloadType = support.GetNestedType("PreparedPayload", All)!;
        object payload = Activator.CreateInstance(payloadType, nonPublic: true)!;
        PropertyInfo objectsProperty = payloadType.GetProperty("CustomObjects")!;
        var objects = new ArrayList { new object() };
        objectsProperty.SetValue(payload, objects);
        Invoke(support, null, "ApplyPreparedPayload", source, payload);
        object liveClone = Activator.CreateInstance(spawnType)!;
        Invoke(support, null, "CopyPreparedPayload", source, liveClone);
        Invoke(support, null, "ApplyPreparedPayload", source, null);
        Check(!(bool)Invoke(support, null, "HasPreparedPayload", source)!, "source payload can be removed independently");
        Check((bool)Invoke(support, null, "HasPreparedPayload", liveClone)!, "live clone retains its payload after source removal");
        WeakReference deadClone = CreateUnownedClone(support, spawnType, liveClone);
        for (int i = 0; i < 5 && deadClone.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Check(!deadClone.IsAlive, "unowned clone is not retained by payload metadata");
        Check((bool)Invoke(support, null, "HasPreparedPayload", liveClone)!, "owned clone remains valid after GC");
        GC.KeepAlive(liveClone);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateUnownedClone(Type support, Type spawnType, object source)
    {
        object clone = Activator.CreateInstance(spawnType)!;
        Invoke(support, null, "CopyPreparedPayload", source, clone);
        return new WeakReference(clone);
    }

    private static void AssertDetached(object? source, object? clone, HashSet<object> seen)
    {
        if (source == null || source is string || source.GetType().IsValueType)
        {
            // Required identifier fields canonicalize null to empty; optional strings are
            // checked separately by byte-for-byte payload equality below.
            Check(Equals(source, clone) || (source == null && clone is string { Length: 0 }), "clone preserves scalar");
            return;
        }
        Check(clone != null && !ReferenceEquals(source, clone), "clone owns mutable node");
        if (!seen.Add(source)) return;
        if (source is IDictionary dictionary)
        {
            foreach (DictionaryEntry pair in dictionary)
                AssertDetached(pair.Value, ((IDictionary)clone!)[pair.Key], seen);
        }
        else if (source is IList list)
        {
            Check(list.Count == ((IList)clone!).Count, "clone preserves list length");
            for (int i = 0; i < list.Count; i++) AssertDetached(list[i], ((IList)clone)[i], seen);
        }
        else
        {
            foreach (PropertyInfo property in source.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (property.GetIndexParameters().Length == 0 && property.CanRead)
                    AssertDetached(property.GetValue(source), property.GetValue(clone), seen);
        }
    }

    internal static object? Call(object instance, string method, params object?[] args) => Invoke(instance.GetType(), instance, method, args);
    internal static object? Invoke(Type type, object? instance, string method, params object?[] args)
    {
        MethodInfo target = type.GetMethods(All).Single(m => m.Name == method && !m.IsGenericMethod && m.GetParameters().Length == args.Length);
        return target.Invoke(instance, args);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        _checks++;
    }

    private static void ExpectFailure(Action action, string name)
    {
        try { action(); }
        catch (TargetInvocationException ex) when (ex.InnerException is IOException or InvalidDataException or ArgumentException)
        { _checks++; return; }
        throw new InvalidOperationException("FAIL: " + name);
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        if (args.Length % 2 != 0) throw new ArgumentException("Options require values.");
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2) result.Add(args[i], args[i + 1]);
        return result;
    }

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out string? value) ? value : throw new ArgumentException($"Required: {name}. Usage: --assembly <merged DLL> --game-dir <Valheim> [--baseline <previous merged DLL>] [--project-dir <repo>]");

    private static string Hash(byte[] bytes)
    {
        using SHA256 hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
    }

    private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
    {
        internal static readonly ReferenceEqualityComparer Instance = new();
        public new bool Equals(object? left, object? right) => ReferenceEquals(left, right);
        public int GetHashCode(object value) => RuntimeHelpers.GetHashCode(value);
    }

    private sealed class ModContract : AssemblyLoadContext, IDisposable
    {
        private readonly string[] _searchPaths;
        private readonly string? _ewdPath;
        private readonly bool _ewdFromMemory;
        internal bool WithoutEwd { get; }
        private readonly Assembly _assembly;
        internal Assembly Assembly => _assembly;
        internal string[] SearchPaths => _searchPaths;
        internal ModContract(string assemblyPath, string gamePath, string projectPath, string? managedPath = null, string? ewdPath = null, bool ewdFromMemory = false) : base(isCollectible: true)
        {
            // Resolve game types only from original assemblies, never stale output
            // copies or publicized references. --managed-dir also supports server snapshots.
            WithoutEwd = ewdPath == "none";
            _ewdPath = ewdPath == null || WithoutEwd ? null : Path.GetFullPath(ewdPath);
            _ewdFromMemory = ewdFromMemory;
            if (_ewdPath != null && !File.Exists(_ewdPath)) throw new FileNotFoundException("Requested EWD test input was not found.", _ewdPath);
            _searchPaths = new[] { Path.GetFullPath(managedPath ?? Path.Combine(gamePath, "valheim_Data", "Managed")),
                Path.Combine(gamePath, "BepInEx", "core"),
                _ewdPath == null ? Path.Combine(projectPath, "Libs") : Path.GetDirectoryName(_ewdPath)!,
                Path.Combine(projectPath, "Libs"), Path.GetDirectoryName(Path.GetFullPath(assemblyPath))! };
            _assembly = LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
            Type("ExpandWorldDataCompatibility").GetMethod("ConfigureDependency", Program.All)?.Invoke(null,
                new object?[] { WithoutEwd ? null : LoadGameAssembly("ExpandWorldData") });
        }
        internal Type Type(string name) => _assembly.GetType("DropNSpawn." + name, throwOnError: true)!;
        internal Assembly LoadGameAssembly(string name) => LoadFromAssemblyName(new AssemblyName(name));
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == "0Harmony") return typeof(HarmonyLib.AccessTools).Assembly;
            if (name.Name == "ExpandWorldData" && WithoutEwd) throw new FileNotFoundException("EWD deliberately unavailable in standalone test.");
            if (name.Name == "ExpandWorldData" && _ewdPath != null)
            {
                if (!_ewdFromMemory) return LoadFromAssemblyPath(_ewdPath);
                // Mutable contract fixtures must not stay memory-mapped/locked on Windows.
                using var stream = File.OpenRead(_ewdPath);
                return LoadFromStream(stream);
            }
            if (name.Name is null || name.Name is "mscorlib" or "netstandard" || name.Name.StartsWith("System", StringComparison.Ordinal)) return null;
            foreach (string directory in _searchPaths)
                foreach (string filename in new[] { name.Name + ".dll" })
                {
                    string path = Path.Combine(directory, filename);
                    if (File.Exists(path)) return LoadFromAssemblyPath(Path.GetFullPath(path));
                }
            return null;
        }
        public void Dispose() => Unload();
    }
}
