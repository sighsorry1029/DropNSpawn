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
        { __result = __args[0].GetType().Name != "WaitingForIntervalBiomes"; return false; }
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
        private static IEnumerable<CodeInstruction> IsolateImportScene(IEnumerable<CodeInstruction> code)
        {
            foreach (var il in code)
            {
                if (il.operand is MethodInfo method && method.DeclaringType == typeof(UnityEngine.Object) &&
                    (method.Name == "get_name" || method.Name == "op_Equality"))
                {
                    il.opcode = OpCodes.Call;
                    il.operand = typeof(SpawnIntervalProbe).GetMethod(method.Name == "get_name" ? nameof(ImportName) : nameof(ImportEqual), All);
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
            string rows = Path.Combine(yamlDir, "DNS_spawnsystem.yml"), policy = Path.Combine(yamlDir, "DNS_spawnintervals.yml");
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
                string Import(params SpawnSystem.SpawnData[] group) => (string)manager.GetMethod("RenderImportGroup", All)
                    .Invoke(null, new object[] { "ImportFixture", group });
                string generated = Import(day, night, day);
                Check(generated != null && generated.Split(new[] { "- prefab:" }, StringSplitOptions.None).Length == 4 &&
                    generated.Contains("enabled: false"), "real source import preserves duplicate, day/night and disabled native rows");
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
                IList Entries() => (IList)Read(state, "Configuration");
                Array Ids() => (Array)timers.GetMethod("CreateIds", All).Invoke(null, new[] { Read(state, "Configuration") });
                object Spawn(object row) => Read(row, "SpawnSystem");
                void Load() => manager.GetMethod("LoadConfiguration", All).Invoke(null, null);
                // No live zone. Only substitute the native source and publication sink; run the
                // actual disk enumeration, seed renderer/writer, loader and Awake retry.
                ready = true;
                publications = 0;
                seedSource = null;
                File.WriteAllText(policy, "{}");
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
                File.WriteAllText(policy, "FixtureCustomBiome: 2\nMeadows: 0.5");
                ready = false;
                object before = Read(state, "Configuration");
                Check(Reload().ToString() == "DeferredStrictValidation" && ReferenceEquals(before, Read(state, "Configuration")),
                    "policy-only custom name defers before committing unscaled rows");
                ready = true;
                Check(Reload().ToString() == "Loaded" && Entries().Count == 2, "same pending payload retries after biome registration");
                object high = Entries().Cast<object>().Single(e => ((List<string>)Read(Spawn(e), "Biomes")).Contains("DeepNorth"));
                var highData = new SpawnSystem.SpawnData { m_biome = Heightmap.Biome.DeepNorth, m_requiredGlobalKey = "fixture" };
                Check((bool)manager.GetMethod("ShouldSkipLowTierBiomeGlobalKeySpawnSystemEntry", All)
                    .Invoke(null, new[] { (object)highData, Read(high, "LowTierGlobalKeySource") }),
                    "high-biome child still obeys original mixed-row global-key filter");
                object accepted = Read(state, "Configuration"), active = manager.GetField("_activeCompiledTable", All).GetValue(null);
                string payload = (string)Read(load, "LastLoadedPayload");
                foreach (string invalid in new[] { "Meadows: 0", "UnknownBiome: 2", "Meadows: .inf" })
                {
                    File.WriteAllText(policy, invalid);
                    Check(Reload().ToString() == "Rejected" && ReferenceEquals(accepted, Read(state, "Configuration")) &&
                        (string)Read(load, "LastLoadedPayload") == payload && ReferenceEquals(active, manager.GetField("_activeCompiledTable", All).GetValue(null)),
                        "invalid policy preserves accepted payload, configuration and active table");
                }
                Check(Reload(false).ToString() == "Loaded" && Entries().Count == 1 && (float)Read(Spawn(Entries()[0]), "SpawnInterval") == 60,
                    "policy removal restores base intervals on actual reload");
                File.WriteAllText(policy, "Meadows: 0.5");
                Check(Reload().ToString() == "Loaded" && Entries().Count == 2, "policy-only file change reapplies without editing spawn YAML");
                accepted = Read(state, "Configuration");
                File.WriteAllText(rows, "- spawnIntervalMultiplier: 2\n- prefab: Wolf\n");
                Check(Reload().ToString() == "Rejected" && ReferenceEquals(accepted, Read(state, "Configuration")), "removed header rejects at the real commit boundary");
                File.WriteAllText(rows, "- prefab: Wolf\n  spawnSystem:\n    spawnInterval: 60\n    biomes: [All]\n");
                File.WriteAllText(policy, "FixtureCustomBiome: 2");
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
