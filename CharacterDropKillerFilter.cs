using System;
using System.Collections.Generic;
using ServerSync;
using HarmonyLib;
using UnityEngine;

namespace DropNSpawn;

internal static class CharacterDropKillerFilter
{
    private const long Window = 60 * TimeSpan.TicksPerSecond;
    private const long MinWriteInterval = TimeSpan.TicksPerSecond;
    private static readonly int HitKey = "DropNSpawn.Contribution.LastHit.v1".GetStableHashCode();
    private static readonly int EpochKey = "DropNSpawn.Contribution.Epoch.v1".GetStableHashCode();
    private static readonly AccessTools.FieldRef<SE_Poison, float> PoisonDamageLeft = AccessTools.FieldRefAccess<SE_Poison, float>("m_damageLeft");
    private static readonly AccessTools.FieldRef<Character, HitData> LastHit = AccessTools.FieldRefAccess<Character, HitData>("m_lastHit");
    private static readonly AccessTools.FieldRef<Character, ZNetView> NetView = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
    private static CustomSyncedValue<long>? _epoch;

    internal static void Initialize() =>
        _epoch ??= new CustomSyncedValue<long>(DropNSpawnPlugin.ConfigSync, "CharacterDropContributionEpochV1", 0L);

    internal static void RefreshEpoch()
    {
        var server = ZNet.instance;
        var synced = _epoch;
        if (server == null || !server.IsServer() || synced == null || !DropNSpawnPlugin.IsSourceOfTruth) return;

        // Only a new world or actual setting change invalidates marks, never a joining client.
        long epoch = Enabled() ? DateTime.UtcNow.Ticks : 0L;
        synced.AssignLocalValue(epoch);
        if (ConfigSync.ProcessingServerUpdate)
        {
            // ServerSync suppresses nested broadcasts during a remote admin edit. The host's
            // new epoch is already active; publish that same value once the packet is complete.
            BepInEx.ThreadingHelper.Instance.StartSyncInvoke(() =>
            {
                if (server != null && ReferenceEquals(server, ZNet.instance) && synced.Value == epoch)
                    synced.AssignLocalValue(epoch);
            });
        }
    }

    internal struct RpcContext
    {
        internal Character? Target;
        internal HitData? Hit;
        internal bool? IsAligned;
    }

    internal struct DeathContext
    {
        internal CharacterDrop? CharacterDrop;
        internal bool Suppress;
    }

    internal readonly struct DeathScopeState
    {
        internal DeathScopeState(DeathContext previous, Character target)
        {
            Previous = previous;
            Target = target;
            Changed = true;
        }

        internal DeathContext Previous { get; }
        internal Character? Target { get; }
        internal bool Changed { get; }
    }

    [ThreadStatic] private static RpcContext _rpc;
    [ThreadStatic] private static DeathContext _currentDeath;

    private static bool Enabled() => PluginSettingsFacade.IsPlayerAlignedKillerRequiredForCharacterDrops();
    private static long Epoch => _epoch?.Value ?? 0L;
    private static long Now => ZNet.instance != null ? ZNet.instance.GetTime().Ticks : 0L;
    private static ZDO? OwnedZdo(Character target)
    {
        var view = NetView(target);
        return view != null && view.IsValid() && view.IsOwner() ? view.GetZDO() : null;
    }

    internal static RpcContext BeginRpcDamageScope(Character target, HitData hit)
    {
        var previous = _rpc;
        _rpc = Enabled() && hit != null && !hit.m_attacker.IsNone() && !target.IsPlayer() && OwnedZdo(target) != null
            ? new RpcContext { Target = target, Hit = hit } : default;
        return previous;
    }

    internal static void EndRpcDamageScope(RpcContext previous) => _rpc = previous;

    internal static float BeforeDirectDamage(Character target, HitData hit) =>
        Enabled() && hit != null && !hit.m_attacker.IsNone() &&
        hit.m_hitType != HitData.HitType.Poisoned && hit.m_hitType != HitData.HitType.Burning &&
        !target.IsPlayer() && OwnedZdo(target) != null ? target.GetHealth() : 0f;

    internal static void AfterDirectDamage(Character target, HitData hit, float healthBefore)
    {
        if (healthBefore > 0f && target != null && target.GetHealth() < healthBefore && ReferenceEquals(LastHit(target), hit))
            RecordHit(target, hit);
    }

    internal static bool WillCreditPoison(SE_Poison status, float damage) =>
        damage > 0f && _rpc.Hit != null && ReferenceEquals(status.m_character, _rpc.Target) && damage >= PoisonDamageLeft(status);

    internal static void AfterAcceptedEffect(StatusEffect status)
    {
        var target = _rpc.Target;
        if (target != null && _rpc.Hit != null && ReferenceEquals(target, status.m_character) && target.GetHealth() > 0f)
            RecordHit(target, _rpc.Hit);
    }

    private static void RecordHit(Character target, HitData hit)
    {
        long epoch = Epoch;
        if (epoch == 0 || !Enabled()) return;
        bool aligned;
        if (ReferenceEquals(_rpc.Hit, hit) && ReferenceEquals(_rpc.Target, target))
            aligned = _rpc.IsAligned ?? (_rpc.IsAligned = IsAlignedSource(hit, target)).Value;
        else
            aligned = IsAlignedSource(hit, target);
        if (aligned && OwnedZdo(target) is ZDO zdo)
            Mark(zdo, epoch, Now);
    }

    // No damage RPC or per-frame expiry scan: the owner updates the victim's normal replicated ZDO.
    private static void Mark(ZDO zdo, long epoch, long now)
    {
        if (epoch <= 0 || now <= 0) return;
        if (zdo.GetLong(EpochKey) != epoch)
        {
            zdo.Set(EpochKey, epoch);
        }
        else
        {
            // DNS needs eligibility, not the attacker's identity. All qualifying sources share this stamp.
            long last = zdo.GetLong(HitKey);
            if (last > 0 && now >= last && now - last < MinWriteInterval) return;
        }
        zdo.Set(HitKey, now);
    }

    private static bool HasCredit(ZDO? zdo, long epoch, long now)
    {
        if (zdo == null || epoch <= 0 || zdo.GetLong(EpochKey) != epoch) return false;
        long stamp = zdo.GetLong(HitKey);
        // A skipped hit could be just under one second newer than the recorded one.
        return stamp < 0 || (stamp > 0 && now >= stamp && now - stamp <= Window + MinWriteInterval);
    }

    // CheckDeath starts this coroutine at confirmed death, before its animation delays OnDeath.
    // A negative stamp freezes an allowed decision across that delay and zone ownership changes.
    internal static void FreezeAnimatedDeath(Character target)
    {
        if (!Enabled() || target.IsPlayer() || !target.IsDead() || target.GetHealth() > 0f) return;
        var zdo = OwnedZdo(target);
        if (zdo != null && HasCredit(zdo, Epoch, Now) && zdo.GetLong(HitKey) > 0)
            zdo.Set(HitKey, -zdo.GetLong(HitKey));
    }

    internal static void UnfreezeIfRecovered(Character target, float health)
    {
        if (health <= 0f || !Enabled() || target.IsPlayer()) return;
        var zdo = OwnedZdo(target);
        long stamp = zdo?.GetLong(HitKey) ?? 0L;
        if (stamp < 0 && target.GetHealth() > 0f) zdo!.Set(HitKey, -stamp);
    }

    internal static DeathScopeState BeginDeathScope(Character target)
    {
        if (!Enabled() || target == null || target.IsPlayer() || !(OwnedZdo(target) is ZDO zdo))
        {
            return default;
        }

        CharacterDrop characterDrop = target.GetComponent<CharacterDrop>();
        if (characterDrop == null)
        {
            return default;
        }

        DeathContext previous = _currentDeath;
        // Ragdoll.Setup serializes GenerateDropList before CharacterDrop.OnDeath, so both
        // paths must share the decision captured for this exact Character.OnDeath call.
        string prefabName = GetPrefabName(target.gameObject);
        bool blacklisted = PluginSettingsFacade.IsPlayerAlignedKillerRequirementBlacklisted(prefabName);
        _currentDeath = new DeathContext
        {
            CharacterDrop = characterDrop,
            Suppress = !blacklisted && !HasCredit(zdo, Epoch, Now)
        };
        return new DeathScopeState(previous, target);
    }

    internal static void EndDeathScope(DeathScopeState state)
    {
        if (!state.Changed)
        {
            return;
        }

        _currentDeath = state.Previous;
        if (state.Target != null && OwnedZdo(state.Target) is ZDO zdo && zdo.GetLong(HitKey) != 0L)
            zdo.Set(HitKey, 0L);
    }

    internal static void SuppressScopedGeneratedDrops(
        CharacterDrop characterDrop,
        List<KeyValuePair<GameObject, int>> drops)
    {
        if (characterDrop != null &&
            drops != null &&
            ReferenceEquals(_currentDeath.CharacterDrop, characterDrop) &&
            _currentDeath.Suppress)
        {
            drops.Clear();
        }
    }

    internal static bool ShouldSuppressScopedGeneration(CharacterDrop characterDrop)
    {
        return characterDrop != null &&
               ReferenceEquals(_currentDeath.CharacterDrop, characterDrop) &&
               _currentDeath.Suppress;
    }

    internal static bool ShouldSuppressDeathCallback(CharacterDrop characterDrop)
    {
        if (characterDrop == null)
        {
            return false;
        }

        if (ReferenceEquals(_currentDeath.CharacterDrop, characterDrop))
        {
            return _currentDeath.Suppress;
        }

        if (!Enabled())
        {
            return false;
        }

        Character character = characterDrop.GetComponent<Character>();
        if (character == null || character.IsPlayer() || character.GetHealth() > 0f)
        {
            return false;
        }

        bool blacklisted = PluginSettingsFacade.IsPlayerAlignedKillerRequirementBlacklisted(
            GetPrefabName(character.gameObject));
        return !blacklisted && !HasCredit(OwnedZdo(character), Epoch, Now);
    }

    private static bool IsAlignedSource(HitData hit, Character target)
    {
        if (hit == null || target == null)
        {
            return false;
        }

        ZDOID sourceId = hit.m_attacker;
        Character? source = hit.GetAttacker();
        if (source != null)
        {
            bool self = ReferenceEquals(source, target) ||
                        (sourceId != ZDOID.None && sourceId == target.GetZDOID());
            return ClassifySourceSnapshot(
                sourceMissing: false,
                self,
                source.IsPlayer(),
                source.IsTamed(),
                source.GetFaction());
        }

        if (sourceId == ZDOID.None || sourceId == target.GetZDOID())
        {
            return false;
        }

        if (Player.m_localPlayer != null && Player.m_localPlayer.GetZDOID() == sourceId)
        {
            return true;
        }

        if (ZNet.instance != null)
        {
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
            {
                if (peer != null && peer.IsReady() && peer.m_characterID == sourceId)
                {
                    return true;
                }
            }
        }

        if (ZNetScene.instance != null)
        {
            GameObject sourceInstance = ZNetScene.instance.FindInstance(sourceId);
            Character? sourceCharacter = sourceInstance != null
                ? sourceInstance.GetComponent<Character>()
                : null;
            if (sourceCharacter != null)
            {
                return ClassifySourceSnapshot(
                    sourceMissing: false,
                    self: false,
                    sourceCharacter.IsPlayer(),
                    sourceCharacter.IsTamed(),
                    sourceCharacter.GetFaction());
            }
        }

        ZDO? sourceZdo = ZDOMan.instance?.GetZDO(sourceId);
        if (sourceZdo == null)
        {
            return false;
        }

        if (sourceZdo.GetBool(ZDOVars.s_tamed, false))
        {
            return true;
        }

        GameObject? sourcePrefab = ZNetScene.instance?.GetPrefab(sourceZdo.GetPrefab());
        Character? sourcePrefabCharacter = sourcePrefab != null
            ? sourcePrefab.GetComponent<Character>()
            : null;
        return sourcePrefabCharacter != null
            ? ClassifySourceSnapshot(
                sourceMissing: false,
                self: false,
                sourcePrefabCharacter.IsPlayer(),
                isTamed: false,
                sourcePrefabCharacter.GetFaction())
            : false;
    }

    internal static bool ClassifySourceSnapshot(
        bool sourceMissing,
        bool self,
        bool isPlayer,
        bool isTamed,
        Character.Faction faction)
    {
        if (sourceMissing || self)
        {
            return false;
        }

        return isPlayer ||
               isTamed ||
               faction == Character.Faction.Players ||
               faction == Character.Faction.PlayerSpawned;
    }

    private static string GetPrefabName(GameObject gameObject)
    {
        if (gameObject == null)
        {
            return "";
        }

        ZNetView? nview = gameObject.GetComponent<ZNetView>();
        ZDO? zdo = nview?.GetZDO();
        if (zdo != null && ZNetScene.instance != null)
        {
            GameObject? prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
            if (prefab != null)
            {
                return prefab.name;
            }
        }

        string prefabName = Utils.GetPrefabName(gameObject);
        return string.IsNullOrWhiteSpace(prefabName) ? gameObject.name : prefabName;
    }
}

[HarmonyPatch(typeof(Character), "RPC_Damage")]
internal static class CharacterDropKillerFilterRpcDamagePatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(
        Character __instance,
        HitData hit,
        out CharacterDropKillerFilter.RpcContext __state)
    {
        __state = CharacterDropKillerFilter.BeginRpcDamageScope(__instance, hit);
    }

    private static Exception? Finalizer(
        CharacterDropKillerFilter.RpcContext __state,
        Exception? __exception)
    {
        CharacterDropKillerFilter.EndRpcDamageScope(__state);
        return __exception;
    }
}

[HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
internal static class CharacterDropKillerFilterGenerateDropListPatch
{
    // Run after stateful prefixes have initialized their __state, then skip only the
    // original RNG-producing method. The final postfix clear remains a second guard.
    [HarmonyPriority(Priority.Last)]
    private static bool Prefix(
        CharacterDrop __instance,
        ref List<KeyValuePair<GameObject, int>> __result)
    {
        if (!CharacterDropKillerFilter.ShouldSuppressScopedGeneration(__instance))
        {
            return true;
        }

        __result = new List<KeyValuePair<GameObject, int>>();
        return false;
    }
}

[HarmonyPatch(
    typeof(Character),
    nameof(Character.ApplyDamage),
    new[] { typeof(HitData), typeof(bool), typeof(bool), typeof(HitData.DamageModifier) })]
internal static class CharacterDropKillerFilterApplyDamagePatch
{
    private static void Prefix(Character __instance, HitData hit, out float __state) =>
        __state = CharacterDropKillerFilter.BeforeDirectDamage(__instance, hit);

    [HarmonyPriority(Priority.Last)]
    private static void Postfix(Character __instance, HitData hit, float __state, bool __runOriginal)
    {
        if (__runOriginal) CharacterDropKillerFilter.AfterDirectDamage(__instance, hit, __state);
    }
}

[HarmonyPatch(typeof(SE_Poison), nameof(SE_Poison.AddDamage), new[] { typeof(float) })]
internal static class CharacterDropKillerFilterPoisonSourcePatch
{
    [HarmonyPriority(Priority.Last)]
    private static void Prefix(SE_Poison __instance, float damage, out bool __state) =>
        __state = CharacterDropKillerFilter.WillCreditPoison(__instance, damage);

    private static void Postfix(SE_Poison __instance, bool __state, bool __runOriginal)
    {
        if (__state && __runOriginal) CharacterDropKillerFilter.AfterAcceptedEffect(__instance);
    }
}

[HarmonyPatch(typeof(SE_Burning), nameof(SE_Burning.AddFireDamage), new[] { typeof(float) })]
internal static class CharacterDropKillerFilterFireSourcePatch
{
    private static void Postfix(SE_Burning __instance, float damage, bool __result, bool __runOriginal)
    {
        if (__runOriginal && __result && damage > 0f) CharacterDropKillerFilter.AfterAcceptedEffect(__instance);
    }
}

[HarmonyPatch(typeof(SE_Burning), nameof(SE_Burning.AddSpiritDamage), new[] { typeof(float) })]
internal static class CharacterDropKillerFilterSpiritSourcePatch
{
    private static void Postfix(SE_Burning __instance, float damage, bool __result, bool __runOriginal)
    {
        if (__runOriginal && __result && damage > 0f) CharacterDropKillerFilter.AfterAcceptedEffect(__instance);
    }
}

[HarmonyPatch(typeof(Character), nameof(Character.OnPreDeathAnim))]
internal static class CharacterDropContributionAnimationPatch
{
    private static void Prefix(Character __instance) => CharacterDropKillerFilter.FreezeAnimatedDeath(__instance);
}

[HarmonyPatch(typeof(Character), nameof(Character.SetHealth), new[] { typeof(float) })]
internal static class CharacterDropKillerFilterSetHealthPatch
{
    private static void Postfix(Character __instance, float health, bool __runOriginal)
    {
        if (__runOriginal) CharacterDropKillerFilter.UnfreezeIfRecovered(__instance, health);
    }
}

[HarmonyPatch(typeof(Character), "OnDeath")]
internal static class CharacterDropKillerFilterDeathScopePatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix(
        Character __instance,
        out CharacterDropKillerFilter.DeathScopeState __state)
    {
        __state = CharacterDropKillerFilter.BeginDeathScope(__instance);
    }

    private static Exception? Finalizer(
        CharacterDropKillerFilter.DeathScopeState __state,
        Exception? __exception)
    {
        CharacterDropKillerFilter.EndDeathScope(__state);
        return __exception;
    }
}
