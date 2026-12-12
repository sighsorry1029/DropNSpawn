using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using HarmonyLib;

namespace DropNSpawn.Tests
{
    // Scene-free registration and reload-boundary fixtures; production parsing, splitting,
    // validation/commit orchestration, DTOs and timer identities execute unchanged.
    internal static class SpawnIntervalProbe
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static bool ready;
        private static Heightmap.Biome customBit = (Heightmap.Biome)(1 << 20);
        private static bool Skip() => false;
        private static bool Yes(ref bool __result) { __result = true; return false; }
        private static bool Ready(ref bool __result) { __result = ready; return false; }
        private static bool Resolve(string configuredBiome, ref Heightmap.Biome biome, ref bool __result)
        {
            __result = ready && configuredBiome == "FixtureCustomBiome";
            biome = __result ? customBit : Heightmap.Biome.None;
            return false;
        }
        private static bool Display(Heightmap.Biome biome, ref string displayName, ref bool __result)
        {
            __result = ready && biome == customBit;
            displayName = __result ? "FixtureCustomBiome" : "";
            return false;
        }
        private static bool Known(ref Heightmap.Biome __result) { __result = Heightmap.Biome.All | customBit; return false; }
        private static bool SceneReady(object[] __args, ref bool __result)
        { __result = __args[0].GetType().Name != "WaitingForTweakBiomes"; return false; }
        private static bool ValidationKey(ref string __result) { __result = "interval-fixture:" + ready; return false; }
        private static bool Compile(ref bool __result) { __result = true; return false; }
        private static UnityEngine.GameObject importPrefab;
        private static IEnumerable<SpawnSystem.SpawnData> seedSource;
        private static Action onSeedRead;
        private static int publications;
        private static bool SeedSource(ref IEnumerable<SpawnSystem.SpawnData> __result) { onSeedRead?.Invoke(); __result = seedSource; return false; }
        private static bool CountPublish() { publications++; return false; }
        private static bool OwnerName(ref string __result) { __result = "Valheim"; return false; }
        private static bool ImportLookup(ref UnityEngine.GameObject __result) { __result = importPrefab; return false; }
        private static string ImportName(UnityEngine.Object obj) => "ImportFixture";
        private static bool ImportEqual(UnityEngine.Object a, UnityEngine.Object b) => ReferenceEquals(a, b);
        private static bool ImportDifferent(UnityEngine.Object a, UnityEngine.Object b) => !ReferenceEquals(a, b);
        private static IEnumerable<CodeInstruction> IsolateImportScene(IEnumerable<CodeInstruction> code)
        {
            foreach (var il in code)
            {
                if (il.operand is MethodInfo method && method.DeclaringType == typeof(UnityEngine.Object) &&
                    (method.Name == "get_name" || method.Name == "op_Equality" || method.Name == "op_Inequality"))
                {
                    il.opcode = OpCodes.Call;
                    il.operand = typeof(SpawnIntervalProbe).GetMethod(method.Name == "get_name" ? nameof(ImportName) :
                        method.Name == "op_Equality" ? nameof(ImportEqual) : nameof(ImportDifferent), All);
                }
                yield return il;
            }
        }
        private static object Read(object target, string property) => target.GetType().GetProperty(property, All).GetValue(target);

        internal static int Run(Assembly mod)
        {
            int count = 0;
            void Check(bool condition, string message)
            { if (!condition) throw new InvalidOperationException(message); count++; }
            Type manager = mod.GetType("DropNSpawn.SpawnSystemManager", true);
            Type biomes = mod.GetType("DropNSpawn.BiomeResolutionSupport", true);
            Type plugin = mod.GetType("DropNSpawn.DropNSpawnPlugin", true);
            Type settings = mod.GetType("DropNSpawn.PluginSettingsFacade", true);
            Type timers = mod.GetType("DropNSpawn.SpawnSystemTimers", true);
            object runtime = manager.GetField("ConfigurationRuntime", All).GetValue(null);
            object load = Read(runtime, "LoadState");
            object state = manager.GetField("RuntimeState", All).GetValue(null);
            var restore = new List<Action>();
            foreach (object target in new[] { load, state })
                foreach (PropertyInfo property in target.GetType().GetProperties(All).Where(p => p.CanWrite))
                {
                    object previous = property.GetValue(target);
                    restore.Add(() => property.SetValue(target, previous));
                }
            var fixture = new Harmony("DropNSpawn.isolated.spawn.intervals");
            string folder = Path.Combine(Path.GetTempPath(), "dns-intervals-" + Guid.NewGuid().ToString("N"));
            string yamlDir = Directory.CreateDirectory(Path.Combine(folder, "DropNSpawn")).FullName;
            var configPath = typeof(BepInEx.Paths).GetProperty("ConfigPath", All);
            object previousPath = configPath.GetValue(null);
            string rows = Path.Combine(yamlDir, "DNS_spawnsystem.yml"), policy = Path.Combine(yamlDir, "DNS_spawnsystem.globaltweaks.yml");
            var waiting = manager.GetField("_waitingForPrimaryOverride", All);
            object previousWaiting = waiting.GetValue(null);
            try
            {
                configPath.SetValue(null, folder);
                void Patch(Type type, string method, string prefix) => fixture.Patch(type.GetMethod(method, All),
                    prefix: new HarmonyMethod(typeof(SpawnIntervalProbe), prefix));
                // Exercise the production writer, reader, normalizer and native field comparison.
                // Only the prefab lookup and Unity object identity/name need a scene substitute.
                importPrefab = (UnityEngine.GameObject)FormatterServices.GetUninitializedObject(typeof(UnityEngine.GameObject));
                Patch(manager, "ResolvePrefab", nameof(ImportLookup));
                foreach (string method in new[] { "ApplyEntry", "NormalizeReferencePrefabName", "MatchesImportField" })
                    fixture.Patch(manager.GetMethod(method, All), transpiler: new HarmonyMethod(typeof(SpawnIntervalProbe), nameof(IsolateImportScene)));
                var day = new SpawnSystem.SpawnData { m_prefab = importPrefab, m_biome = Heightmap.Biome.Meadows, m_spawnAtNight = false, m_spawnInterval = 60 };
                var night = new SpawnSystem.SpawnData { m_prefab = importPrefab, m_biome = Heightmap.Biome.Meadows, m_spawnAtDay = false, m_spawnInterval = 30, m_enabled = false };
                var gate = mod.GetType("DropNSpawn.PathOfValheimanSpawnCompatibility", true);
                var domain = mod.GetType("DropNSpawn.PluginBoundSettings", true).GetProperty("EnableSpawnSystemOverrides", All);
                var priorDomain = domain.GetValue(null);
                var toggleType = domain.PropertyType.GetGenericArguments()[0];
                var off = Enum.Parse(toggleType, "Off");
                var on = Enum.Parse(toggleType, "On");
                var gateCfg = new BepInEx.Configuration.ConfigFile(Path.Combine(folder, "pov.cfg"), false) { SaveOnConfigSet = false };
                var bindToggle = gateCfg.GetType().GetMethods().Single(m => m.Name == "Bind" && m.IsGenericMethodDefinition &&
                    m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(string) && m.GetParameters()[3].ParameterType == typeof(string));
                var gateOption = (BepInEx.Configuration.ConfigEntryBase)bindToggle.MakeGenericMethod(toggleType)
                    .Invoke(gateCfg, new object[] { "99 - Domains", "Enable SpawnSystem Overrides", off, "" });
                Check(!(bool)gate.GetMethod("IsDensityAdjustment", All).Invoke(null, new object[] {
                    typeof(PassiveTree.SpawnDensity).GetMethod("DensityPlusUnrelatedState") }), "do not suppress unrelated provider side effects");
                bool Accepts(string name) => (bool)gate.GetMethod("IsDensityAdjustment", All).Invoke(null,
                    new object[] { typeof(PassiveTree.SpawnDensity).GetMethod(name) });
                Check(Accepts("WithBiomeCurve"), "accept a read-only biome level curve");
                Check(!Accepts("WithBiomeTableWrite") && !Accepts("WithExternalOut"),
                    "do not suppress biome table edits or a lookup writing into shared storage");
                gate.GetMethod("InitializePresent", All).Invoke(null, new object[] { fixture, typeof(SpawnIntervalProbe).Assembly });
                try
                {
                    domain.SetValue(null, null);
                    var r = day.Clone();
                    PassiveTree.SpawnDensity.Apply(r);
                    Check(r.m_spawnInterval == 40, "unbound domain lets the provider run");
                    domain.SetValue(null, gateOption);
                    gateOption.BoxedValue = on;
                    r = day.Clone();
                    r.m_maxSpawned = 7;
                    r.m_groupSizeMin = 1;
                    r.m_groupSizeMax = 9;
                    PassiveTree.SpawnDensity.Apply(r);
                    PassiveTree.SpawnDensity.Apply(r);
                    Check(r.m_spawnInterval == 60 && r.m_maxSpawned == 7 && r.m_groupSizeMin == 1 && r.m_groupSizeMax == 9,
                        "domain On preserves all four provider input fields on initial apply and reapply");
                    gateOption.BoxedValue = off;
                    PassiveTree.SpawnDensity.Apply(r);
                    Check(r.m_spawnInterval == 40 && r.m_maxSpawned == 5 && r.m_groupSizeMin == 2 && r.m_groupSizeMax == 3,
                        "domain Off permits all four original writes");
                    gateOption.BoxedValue = on;
                    gate.GetMethod("Shutdown", All).Invoke(null, new object[] { fixture });
                    r = day.Clone();
                    PassiveTree.SpawnDensity.Apply(r);
                    Check(r.m_spawnInterval == 40, "unloading restores original provider even when the switch is On");
                }
                finally
                {
                    gate.GetMethod("Shutdown", All).Invoke(null, new object[] { fixture });
                    domain.SetValue(null, priorDomain);
                }
                string povDll = Path.Combine(Path.GetDirectoryName(typeof(SpawnIntervalProbe).Assembly.Location), "PathOfValheiman.dll");
                if (File.Exists(povDll))
                {
                    var pov = Assembly.LoadFrom(povDll);
                    var apply = (Action<SpawnSystem.SpawnData>)pov.GetType("PassiveTree.SpawnDensity", true)
                        .GetMethod("Apply", All, null, new[] { typeof(SpawnSystem.SpawnData) }, null)
                        .CreateDelegate(typeof(Action<SpawnSystem.SpawnData>));
                    // Even for a null prefab PoV caches and then restores the original four fields.
                    // A second call on the same row reveals whether the first call actually ran.
                    var row = new SpawnSystem.SpawnData { m_maxSpawned = 3, m_spawnInterval = 60 };
                    try
                    {
                        gate.GetMethod("InitializePresent", All).Invoke(null, new object[] { fixture, pov });
                        // In headless Mono even comparing two Unity nulls needs a native runtime.
                        // Substitute that comparison only; leave the real cache and density logic intact.
                        fixture.Patch(apply.Method, transpiler: new HarmonyMethod(typeof(SpawnIntervalProbe), nameof(IsolateImportScene)));
                        domain.SetValue(null, gateOption);
                        gateOption.BoxedValue = on;
                        apply(row);
                        gateOption.BoxedValue = off;
                        row.m_maxSpawned = 7;
                        apply(row);
                        Check(row.m_maxSpawned == 7, "DNS On did not seed the installed PoV cache");
                        row.m_maxSpawned = 11;
                        apply(row);
                        Check(row.m_maxSpawned == 7, "DNS Off lets installed PoV restore its own baseline");
                        gateOption.BoxedValue = on;
                        row.m_maxSpawned = 13;
                        apply(row);
                        Check(row.m_maxSpawned == 13, "DNS On skips reapplying an existing PoV baseline");
                        gate.GetMethod("Shutdown", All).Invoke(null, new object[] { fixture });
                        apply(row);
                        Check(row.m_maxSpawned == 7, "unpatch restores installed PoV even with DNS On");
                        System.Console.WriteLine("PASS: installed PoV density gate " + pov.ManifestModule.ModuleVersionId);
                    }
                    finally
                    {
                        gate.GetMethod("Shutdown", All).Invoke(null, new object[] { fixture });
                        domain.SetValue(null, priorDomain);
                    }
                }
                string Import(params SpawnSystem.SpawnData[] group) => (string)manager.GetMethod("RenderImportGroup", All)
                    .Invoke(null, new object[] { "ImportFixture", group });
                string generated = Import(day, night, day);
                Check(generated != null && generated.Split(new[] { "- prefab:" }, StringSplitOptions.None).Length == 4 &&
                    generated.Contains("enabled: false"), "real source import preserves duplicate, day/night and disabled native rows");
                // Observe the imported YAML itself, not just the importer's equality verdict.
                float defaultInterval = new SpawnSystem.SpawnData().m_spawnInterval;
                float nextInterval = BitConverter.ToSingle(BitConverter.GetBytes(BitConverter.ToInt32(BitConverter.GetBytes(defaultInterval), 0) + 1), 0);
                var fractional = day.Clone();
                foreach (float interval in new[] { 2000f / 1.38f, 1600f / 1.38f, nextInterval })
                {
                    fractional.m_spawnInterval = interval;
                    string yaml = Import(fractional);
                    Check(yaml != null, "exactly representable source interval must import: " + interval);
                    var parsed = manager.GetMethod("ParseConfiguration", All).Invoke(null, new object[] { yaml, "exact-interval.yml" });
                    var entry = ((IList)Read(parsed, "Configuration"))[0];
                    Check((float?)Read(Read(entry, "SpawnSystem"), "SpawnInterval") == interval,
                        "saved YAML retains the observed interval exactly, without applying a density multiplier again");
                }
                fractional.m_spawnInterval = defaultInterval;
                Check(!Import(fractional).Contains("spawnInterval:"), "the exact native default can still be omitted");
                fractional.m_spawnInterval = 0.005f;
                Check(Import(day, fractional) == null, "a genuinely unrepresentable interval below the DNS floor still rejects the entire group");
                night.m_inForest = night.m_outsideForest = false;
                Check(Import(day, night) == null, "unsupported native forest flag pair rejects the whole prefab, not just its night row");
                night.m_inForest = night.m_outsideForest = true;
                Patch(biomes, "IsExpandWorldDataPresent", nameof(Yes));
                Patch(biomes, "IsExpandWorldDataReadyOrUnavailable", nameof(Ready));
                Patch(biomes, "TryResolveExpandWorldDataBiome", nameof(Resolve));
                Patch(biomes, "TryGetExpandWorldDataBiomeDisplayName", nameof(Display));
                Patch(biomes, "GetKnownBiomeMask", nameof(Known));
                Patch(manager, "CanStrictlyValidateLocalConfigurationNow", nameof(SceneReady));
                Patch(manager, "BuildStrictLocalValidationEnvironmentKey", nameof(ValidationKey));
                Patch(manager, "ApplyEntry", nameof(Compile));
                Patch(manager, "PublishSyncedConfigurationOrDeferLocked", nameof(CountPublish));
                Patch(manager, "GetOriginalSpawnRowsForYaml", nameof(SeedSource));
                Patch(mod.GetType("DropNSpawn.PrefabOwnerCatalog", true), "EnsureMappingsLoaded", nameof(Skip)); // Native asset bundles
                Patch(mod.GetType("DropNSpawn.PrefabProvenanceRegistry", true), "EnsureMappingsLoaded", nameof(Skip));
                Patch(mod.GetType("DropNSpawn.PrefabOwnerResolver+OwnerSnapshot", true), "GetOwnerName", nameof(OwnerName)); // No native prefab registry
                Patch(plugin, "get_IsSourceOfTruth", nameof(Yes));
                Patch(settings, "ShouldDisableLowTierBiomeGlobalKeySpawnSystemEntries", nameof(Yes));
                object Reload(bool includePolicy = true) => runtime.GetType().GetMethod("ReloadSourceOfTruth", All)
                    .Invoke(runtime, new object[] { includePolicy ? new List<string> { rows, policy } : new List<string> { rows } });
                string worldCfg = Path.Combine(folder, "world.cfg");
                File.WriteAllText(worldCfg, "[5 - World Spawns]\nSpawn interval multiplier = 0.005\n");
                var cfg = new BepInEx.Configuration.ConfigFile(worldCfg, false) { SaveOnConfigSet = false };
                BepInEx.Configuration.ConfigEntry<float> Factor(string name, string key = null, BepInEx.Configuration.AcceptableValueBase range = null)
                {
                    var slot = mod.GetType("DropNSpawn.PluginBoundSettings", true).GetProperty(name, All);
                    var original = slot.GetValue(null);
                    restore.Add(() => slot.SetValue(null, original));
                    slot.SetValue(null, null);
                    var setting = cfg.Bind("5 - World Spawns", key ?? name, 1f, new BepInEx.Configuration.ConfigDescription("", range));
                    slot.SetValue(null, setting);
                    return setting;
                }
                var intervalRange = (BepInEx.Configuration.AcceptableValueRange<float>)Activator.CreateInstance(
                    mod.GetType("DropNSpawn.PluginBootstrapCoordinator+IntervalMultiplierRange", true), true);
                var cfgInterval = Factor("WorldSpawnIntervalMultiplier", "Spawn interval multiplier", intervalRange);
                Check(intervalRange.MinValue == 0.01f && intervalRange.MaxValue == 10f && cfgInterval.Value == 1f,
                    "cfg advertises 0.01 to 10 and ignores an out-of-range startup value rather than selecting the fastest rate");
                cfgInterval.SetSerializedValue("0.01");
                Check(cfgInterval.Value == 0.01f, "cfg accepts its interval lower bound");
                cfgInterval.SetSerializedValue("0.5");
                cfgInterval.SetSerializedValue("0.005");
                Check(cfgInterval.Value == 0.5f, "out-of-range cfg edit preserves the previously accepted interval multiplier");
                cfgInterval.Value = 1f;
                var cfgCap = Factor("WorldMaxSpawnedMultiplier");
                var cfgGroup = Factor("WorldGroupSizeMultiplier");
                IList Entries() => (IList)Read(state, "Configuration");
                Array Ids() => (Array)timers.GetMethod("CreateIds", All).Invoke(null, new[] { Read(state, "Configuration") });
                object Spawn(object row) => Read(row, "SpawnSystem");
                void Load() => manager.GetMethod("LoadConfiguration", All).Invoke(null, null);
                // No live zone. Only substitute the native source and publication sink; run the
                // actual disk enumeration, seed renderer/writer, loader and Awake retry.
                ready = true;
                publications = 0;
                seedSource = null;
                string oldPolicy = Path.Combine(yamlDir, "DNS_spawnintervals.yml");
                File.WriteAllText(oldPolicy, "Meadows: 0.5");
                void EnsureTweaks() => manager.GetMethod("EnsureGlobalTweaksFileExists", All).Invoke(null, null);
                EnsureTweaks();
                string template = File.ReadAllText(policy);
                IDictionary ParseTemplate(string text) => (IDictionary)manager.GetMethod("ParseGlobalTweaks", All)
                    .Invoke(null, new object[] { text, (0.75f, 3m, 4m) });
                Check(template.Split('\n').All(line => string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) &&
                    ParseTemplate(template).Count == 0 && File.ReadAllText(oldPolicy) == "Meadows: 0.5",
                    "new comments-only template has no active biome overrides and leaves the legacy file unchanged");
                foreach (var example in new[] { ("Meadows", (0.5f, 3m, 4m)), ("BlackForest", (0.5f, 2m, 4m)), ("MyCustomBiome", (1f, 1m, 2m)) })
                {
                    var parsed = ParseTemplate(template.Replace("# " + example.Item1 + ": ", example.Item1 + ": "));
                    Check(parsed.Count == 1 && Equals(parsed[example.Item1], example.Item2),
                        "uncommenting only the " + example.Item1 + " example applies its multipliers without removing another line");
                }
                File.WriteAllText(policy, "# custom comment\n{}");
                EnsureTweaks();
                Check(File.ReadAllText(policy) == "# custom comment\n{}", "never overwrite existing tweaks");
                Load();
                Check(!File.Exists(rows) && !(bool)Read(state, "ConfigurationReady") && publications == 0,
                    "interval file alone does not commit or publish an empty normal spawn table");
                seedSource = new[] { day, night, day };
                manager.GetMethod("HandleSourceOfTruthSpawnSystemAwake", All).Invoke(null, null);
                Check(File.Exists(rows) && (bool)Read(state, "ConfigurationReady") && Entries().Count == 3 && publications == 1 &&
                      Entries().Cast<object>().Count(r => !(bool)Read(r, "Enabled")) == 1,
                    "first source-ready Awake seeds and commits the upstream rules including duplicates without toggling");
                const string explicitlyEmpty = "# deliberately no spawns\n[]\n";
                File.WriteAllText(rows, explicitlyEmpty);
                Load();
                Check((bool)Read(state, "ConfigurationReady") && Entries().Count == 0 && publications == 2 && File.ReadAllText(rows) == explicitlyEmpty,
                    "an explicit empty table is committed and published, never reseeded");
                File.Delete(rows); seedSource = null;
                Load();
                Check(!(bool)Read(state, "ConfigurationReady") && publications == 2, "deleting all active files returns to baseline pending seed without publishing zero");
                string alternate = Path.ChangeExtension(rows, ".yaml");
                onSeedRead = () => File.WriteAllText(alternate, explicitlyEmpty);
                seedSource = new[] { day };
                Load();
                onSeedRead = null;
                Check(!File.Exists(rows) && File.ReadAllText(alternate) == explicitlyEmpty && publications == 3 &&
                      (bool)Read(state, "ConfigurationReady") && Entries().Count == 0,
                    "manual .yaml created while seeding wins and is loaded in the same call");
                File.Delete(alternate);
                importPrefab = null;
                File.WriteAllText(rows, "- prefab: Wolf\n  spawnSystem:\n    spawnInterval: 60\n    biomes: [Meadows, DeepNorth]\n    requiredGlobalKey: fixture\n");
                File.WriteAllText(policy, "FixtureCustomBiome: [2]\nMeadows: [0.5, 2, 1.5]");
                ready = false;
                object before = Read(state, "Configuration");
                Check(Reload().ToString() == "DeferredStrictValidation" && ReferenceEquals(before, Read(state, "Configuration")),
                    "policy-only custom name defers before committing unscaled rows");
                ready = true;
                Check(Reload().ToString() == "Loaded" && Entries().Count == 2, "same pending payload retries after biome registration");
                var native = new SpawnSystem.SpawnData();
                object meadow = Spawn(Entries().Cast<object>().Single(e => ((List<string>)Read(Spawn(e), "Biomes")).Contains("Meadows")));
                Check((float)Read(meadow, "SpawnInterval") == 30 && (int)Read(meadow, "MaxSpawned") == native.m_maxSpawned * 2 &&
                      (int)Read(meadow, "GroupSizeMax") == (int)Math.Round(native.m_groupSizeMax * 1.5, MidpointRounding.AwayFromZero),
                    "omitted cap and group are scaled from real native defaults in the committed candidate");
                object high = Entries().Cast<object>().Single(e => ((List<string>)Read(Spawn(e), "Biomes")).Contains("DeepNorth"));
                var highData = new SpawnSystem.SpawnData { m_biome = Heightmap.Biome.DeepNorth, m_requiredGlobalKey = "fixture" };
                Check((bool)manager.GetMethod("ShouldSkipLowTierBiomeGlobalKeySpawnSystemEntry", All)
                    .Invoke(null, new[] { (object)highData, Read(high, "LowTierGlobalKeySource") }),
                    "high-biome child still obeys original mixed-row global-key filter");
                object accepted = Read(state, "Configuration"), active = manager.GetField("_activeCompiledTable", All).GetValue(null);
                string payload = (string)Read(load, "LastLoadedPayload");
                foreach (string invalid in new[] { "Meadows: [0]", "Meadows: [0.005]", "UnknownBiome: [2]", "Meadows: [.inf]", "Meadows: [1, 0]", "Meadows: [1, 1, 2e20]", "Meadows: [null, 2]" })
                {
                    File.WriteAllText(policy, invalid);
                    Check(Reload().ToString() == "Rejected" && ReferenceEquals(accepted, Read(state, "Configuration")) &&
                        (string)Read(load, "LastLoadedPayload") == payload && ReferenceEquals(active, manager.GetField("_activeCompiledTable", All).GetValue(null)),
                        "invalid policy preserves accepted payload, configuration and active table");
                }
                Check(Reload(false).ToString() == "Loaded" && Entries().Count == 1 && (float)Read(Spawn(Entries()[0]), "SpawnInterval") == 60,
                    "policy removal restores base intervals on actual reload");
                File.WriteAllText(policy, "Meadows: [1, 1]");
                Reload();
                cfgInterval.Value = 0.75f;
                cfgCap.Value = 2f;
                cfgGroup.Value = 1.5f;
                Check(Reload().ToString() == "Loaded" && Entries().Count == 2, "cfg-only edits invalidate unchanged YAML");
                object RowFor(string biome) => Spawn(Entries().Cast<object>().Single(e => ((List<string>)Read(Spawn(e), "Biomes")).Contains(biome)));
                Check((float)Read(RowFor("Meadows"), "SpawnInterval") == 60 && (float)Read(RowFor("DeepNorth"), "SpawnInterval") == 45 &&
                    ((int?)Read(RowFor("Meadows"), "MaxSpawned") ?? native.m_maxSpawned) == native.m_maxSpawned &&
                    (int)Read(RowFor("DeepNorth"), "MaxSpawned") == native.m_maxSpawned * 2 &&
                    (int)Read(RowFor("Meadows"), "GroupSizeMax") == (int)Math.Round(native.m_groupSizeMax * 1.5, MidpointRounding.AwayFromZero) &&
                    Reload().ToString() == "NoChange", "cfg inheritance and neutral override use base values exactly once");
                cfgInterval.Value = cfgCap.Value = cfgGroup.Value = 1f;
                Check(Reload().ToString() == "Loaded" && Entries().Count == 1 && (float)Read(Spawn(Entries()[0]), "SpawnInterval") == 60,
                    "cfg-only reset recombines rules and restores original interval");
                File.WriteAllText(policy, "Meadows: [0.5]");
                Check(Reload().ToString() == "Loaded" && Entries().Count == 2, "policy-only file change reapplies without editing spawn YAML");
                accepted = Read(state, "Configuration");
                File.WriteAllText(rows, "- spawnIntervalMultiplier: 2\n- prefab: Wolf\n");
                Check(Reload().ToString() == "Rejected" && ReferenceEquals(accepted, Read(state, "Configuration")), "removed header rejects at the real commit boundary");
                File.WriteAllText(rows, "- prefab: Wolf\n  spawnSystem:\n    spawnInterval: 60\n    biomes: [All]\n");
                File.WriteAllText(policy, "FixtureCustomBiome: [2]");
                Check(Reload().ToString() == "Loaded" && Entries().Count == 2, "All with a custom-biome factor creates two groups");
                Array firstIds = Ids();
                Check(((List<string>)Read(Spawn(Entries()[1]), "Biomes")).Single() == "FixtureCustomBiome", "custom child stores its name, not a numeric enum allocation");
                customBit = (Heightmap.Biome)(1 << 21);
                load.GetType().GetProperty("PendingStrictPayload", All).SetValue(load, Read(load, "LastLoadedPayload"));
                Check(Reload().ToString() == "Loaded" && Ids().Cast<object>().SequenceEqual(firstIds.Cast<object>()),
                    "EWD-ready reparse updates masks without changing name-based timer IDs when a custom bit moves");
                Heightmap.Biome firstMask = (Heightmap.Biome)Read(Spawn(Entries()[0]), "ResolvedBiomeMask");
                Heightmap.Biome secondMask = (Heightmap.Biome)Read(Spawn(Entries()[1]), "ResolvedBiomeMask");
                Check((firstMask & secondMask) == 0 && secondMask == customBit, "strict validation never widens the vanilla group into the custom group");
            }
            finally
            {
                waiting.SetValue(null, previousWaiting);
                configPath.SetValue(null, previousPath);
                seedSource = null;
                onSeedRead = null;
                importPrefab = null;
                for (int i = restore.Count - 1; i >= 0; i--) restore[i]();
                fixture.UnpatchSelf();
                Directory.Delete(folder, recursive: true);
            }
            return count;
        }
    }
}

// Contract-shaped provider for standalone CI; exercises actual Harmony instrumentation, not a game scene.
namespace PassiveTree
{
    internal static class SpawnDensity
    {
        private static int unrelatedState;
        private static readonly Dictionary<Heightmap.Biome, int> levels = new();
        private static readonly int[] shared = new int[1];
        public static void DensityPlusUnrelatedState(SpawnSystem.SpawnData row) { Apply(row); unrelatedState++; }
        public static void WithBiomeCurve(SpawnSystem.SpawnData row)
        {
            Apply(row);
            if (levels.TryGetValue(row.m_biome, out int level)) row.m_spawnInterval *= UnityEngine.Mathf.Clamp01(level / 100f);
        }
        public static void WithBiomeTableWrite(SpawnSystem.SpawnData row) { Apply(row); levels[row.m_biome] = 1; }
        public static void WithExternalOut(SpawnSystem.SpawnData row) { Apply(row); levels.TryGetValue(row.m_biome, out shared[0]); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void Apply(SpawnSystem.SpawnData row)
        {
            row.m_spawnInterval = 40;
            row.m_maxSpawned = 5;
            row.m_groupSizeMin = 2;
            row.m_groupSizeMax = 3;
        }
    }
}
