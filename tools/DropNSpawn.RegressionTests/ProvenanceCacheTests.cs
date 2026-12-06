// The registry discovers this optional provider by name. No Unity objects are needed.
namespace LocationManager
{
    internal static class Location
    {
        internal static readonly List<object> registeredLocations = new();
    }
}

internal static partial class Program
{
    private static void CheckProvenanceCache(ModContract mod)
    {
        Type registry = mod.Type("PrefabProvenanceRegistry");
        Type paths = mod.LoadGameAssembly("BepInEx").GetType("BepInEx.Paths", true)!;
        var config = paths.GetProperty("ConfigPath", All)!;
        object? previous = config.GetValue(null);
        var directory = Directory.CreateTempSubdirectory("dns-provenance-");
        var locations = LocationManager.Location.registeredLocations;
        Dictionary<string, string> Owners() =>
            (Dictionary<string, string>)Property(Invoke(registry, null, "GetSnapshot")!, "Owners")!;
        void Invalidate() => Invoke(registry, null, "Invalidate");
        try
        {
            config.SetValue(null, directory.FullName);
            locations.Add(new { ZoneLocation = new { m_prefabName = "FirstLocation" } });
            Invalidate();
            Check(Owners().ContainsKey("FirstLocation"), "discover location owner");
            // The first discovery may load more assemblies. Save with the settled assembly list.
            Invalidate();
            Owners();

            // Simulate a new process with the disk file but no live reflection handles.
            Invalidate();
            registry.GetField("_providerAssemblySignature", All)!.SetValue(null, "");
            ((System.Collections.IList)registry.GetField("_providerCache", All)!.GetValue(null)!).Clear();
            registry.GetField("_allowCacheLoad", All)!.SetValue(null, true);
            locations.Add(new { ZoneLocation = new { m_prefabName = "LateLocation" } });
            var cached = Owners();
            Check(cached.ContainsKey("FirstLocation") && !cached.ContainsKey("LateLocation"), "read cached owner names");
            Invalidate();
            var refreshed = Owners();
            Check(refreshed.ContainsKey("FirstLocation") && refreshed.ContainsKey("LateLocation"),
                "rediscover live providers after a disk hit and late registration");
        }
        finally
        {
            locations.Clear();
            Invalidate();
            config.SetValue(null, previous);
            directory.Delete(recursive: true);
        }
    }
}
