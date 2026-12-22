using HarmonyLib;

namespace DropNSpawn;

[HarmonyPatch(typeof(ZNet), "Start")]
internal static class CharacterDropContributionWorldStartPatch
{
    private static void Postfix() => CharacterDropKillerFilter.RefreshEpoch();
}

[HarmonyPatch(typeof(ZNetScene), "Awake")]
internal static class ZNetSceneAwakePatch
{
    private static void Postfix()
    {
        DropNSpawnPlugin.QueueGameDataRefresh(DropNSpawnPlugin.ReloadDomain.All, "ZNetScene.Awake");
    }
}

[HarmonyPatch(typeof(ObjectDB), "Awake")]
internal static class ObjectDBAwakePatch
{
    private static void Postfix()
    {
        DropNSpawnPlugin.QueueGameDataRefresh(DropNSpawnPlugin.ReloadDomain.All, "ObjectDB.Awake");
    }
}

[HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.CopyOtherDB))]
internal static class ObjectDBCopyOtherDBPatch
{
    private static void Postfix()
    {
        DropNSpawnPlugin.QueueGameDataRefresh(DropNSpawnPlugin.ReloadDomain.All, "ObjectDB.CopyOtherDB");
    }
}

[HarmonyPatch(typeof(ZNet), "Shutdown")]
internal static class ZNetShutdownPatch
{
    private static void Prefix()
    {
        CharacterDropManager.ResetWorldRuntimeState();
        DungeonSpawnManager.ResetWorld();
        PersistentEventOverrides.ResetWorld();
    }
}

[HarmonyPatch(typeof(ZoneSystem), "Start")]
internal static class ZoneSystemStartPatch
{
    private static void Postfix()
    {
        DropNSpawnPlugin.QueueGameDataRefresh(DropNSpawnPlugin.ReloadDomain.SpawnSystem, "ZoneSystem.Start");
    }
}
