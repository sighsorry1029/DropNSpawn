using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using Row = SpawnSystem.SpawnData;

namespace DropNSpawn;

internal static class PathOfValheimanSpawnCompatibility
{
    internal const string Guid = "treextr.pathofvalheiman";
    private static MethodInfo? _target;

    internal static void Initialize(Harmony harmony)
    {
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var plugin)) return;
        try { InitializePresent(harmony, plugin.Instance.GetType().Assembly); }
        catch (Exception ex)
        {
            DropNSpawnPlugin.DropNSpawnLogger.LogWarning($"PoV spawn density gate unavailable; leaving PoV unchanged. {ex.GetBaseException().Message}");
        }
    }

    internal static void InitializePresent(Harmony harmony, Assembly assembly)
    {
        if (_target != null) return;
        var type = assembly.GetType("PassiveTree.SpawnDensity");
        var apply = type?.GetMethod("Apply", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
            null, new[] { typeof(Row) }, null);
        if (apply == null || apply.ReturnType != typeof(void) || !IsDensityAdjustment(apply))
            throw new NotSupportedException("Unrecognized SpawnDensity.Apply(SpawnData) contract.");

        harmony.Patch(apply, prefix: new HarmonyMethod(typeof(PathOfValheimanSpawnCompatibility), nameof(AllowDensity)) { priority = Priority.Last });
        _target = apply;
    }

    // The synchronized switch is read on every peer. Unbound/teardown means pass through.
    private static bool AllowDensity() => PluginBoundSettings.EnableSpawnSystemOverrides?.Value != DropNSpawnPlugin.Toggle.On;

    internal static void Shutdown(Harmony harmony)
    {
        if (_target == null) return;
        try { harmony.Unpatch(_target, AccessTools.DeclaredMethod(typeof(PathOfValheimanSpawnCompatibility), nameof(AllowDensity))); }
        catch (Exception ex) { DropNSpawnPlugin.DropNSpawnLogger.LogWarning($"Could not detach the PoV density gate: {ex.Message}"); }
        finally { _target = null; }
    }

    // Cold check: skipping the entire method is safe only for density math and its private
    // per-row cache. Refuse additional mutations/callouts instead of disabling new PoV features.
    private static bool IsDensityAdjustment(MethodInfo apply)
    {
        var owner = apply.DeclaringType!;
        var kept = owner.GetNestedType("Kept", BindingFlags.NonPublic);
        var cache = kept == null ? null : typeof(Dictionary<,>).MakeGenericType(typeof(Row), kept);
        var fields = new HashSet<string>();
        var seen = new HashSet<MethodBase>();
        return Inspect(apply) && fields.SetEquals(new[] { nameof(Row.m_spawnInterval), nameof(Row.m_maxSpawned),
            nameof(Row.m_groupSizeMin), nameof(Row.m_groupSizeMax) });

        bool Inspect(MethodBase method)
        {
            if (!seen.Add(method)) return true;
            if (method.GetMethodBody() == null) return false;
            var instructions = PatchProcessor.GetOriginalInstructions(method);
            for (int i = 0; i < instructions.Count; i++)
            {
                var op = instructions[i];
                if (op.opcode == OpCodes.Stfld && op.operand is FieldInfo f)
                {
                    if (f.DeclaringType == typeof(Row)) fields.Add(f.Name);
                    else if (f.DeclaringType != kept || (f.FieldType != typeof(int) && f.FieldType != typeof(float))) return false;
                }
                else if (op.opcode == OpCodes.Stsfld || op.opcode == OpCodes.Ldflda || op.opcode == OpCodes.Ldsflda ||
                    op.opcode == OpCodes.Stobj || op.opcode == OpCodes.Initobj || op.opcode == OpCodes.Cpobj ||
                    op.opcode == OpCodes.Cpblk || op.opcode == OpCodes.Initblk || op.opcode == OpCodes.Jmp ||
                    op.opcode.Name!.StartsWith("stind", StringComparison.Ordinal) || op.opcode.Name.StartsWith("stelem", StringComparison.Ordinal)) return false;
                else if (op.opcode.FlowControl == FlowControl.Call)
                {
                    if (op.operand is not MethodBase called) return false;
                    var t = called.DeclaringType;
                    if (t == cache && cache != null && called.Name is "TryGetValue" or "set_Item") continue;
                    // PoV's biome curve reads a level into a local. TryGetValue writes its out
                    // argument; skipping the call must not suppress a write to shared storage.
                    if (t == typeof(Dictionary<Heightmap.Biome, int>) && called.Name == "TryGetValue" && i > 0 &&
                        (instructions[i - 1].opcode == OpCodes.Ldloca_S || instructions[i - 1].opcode == OpCodes.Ldloca)) continue;
                    if ((t == typeof(UnityEngine.Mathf) && called.Name is "Clamp" or "Clamp01" or "Max" or "RoundToInt" or "Lerp") ||
                        (t == typeof(object) && called.IsConstructor) ||
                        (t == typeof(UnityEngine.Object) && called.Name is "op_Inequality" or "op_Equality") ||
                        (t == typeof(UnityEngine.GameObject) && called.Name == "GetComponent") ||
                        (t?.IsGenericType == true && t.GetGenericTypeDefinition() == typeof(ConfigEntry<>) && called.Name == "get_Value")) continue;
                    // e.g. density/biome factors, their settings getters and the cache entry constructor.
                    if (t?.Assembly != owner.Assembly || called.IsVirtual || !Inspect(called)) return false;
                }
            }
            return true;
        }
    }
}
