using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SpawnSystemConfigurationEntry = DropNSpawn.CanonicalSpawnSystemEntry;

namespace DropNSpawn;

internal static partial class SpawnSystemManager
{
    private static string SerializeReferenceEntries(IEnumerable<SpawnSystemConfigurationEntry> entries)
    {
        StringBuilder builder = new();
        bool wroteAny = false;
        foreach (PrefabOwnerSection<SpawnSystemConfigurationEntry> section in BuildBiomeOrderedReferenceSections(entries ?? Enumerable.Empty<SpawnSystemConfigurationEntry>()))
        {
            if (section.Entries.Count == 0)
            {
                continue;
            }

            if (wroteAny)
            {
                builder.AppendLine();
            }

            PrefabOutputSections.AppendSectionHeaderComment(builder, section.OwnerName);
            foreach (SpawnSystemConfigurationEntry entry in section.Entries)
            {
                AppendReferenceEntry(builder, entry);
                wroteAny = true;
            }
        }

        return wroteAny ? builder.ToString() : "[]" + Environment.NewLine;
    }

    private static void WriteReferenceConfigurationFile(string content, string logMessage)
    {
        GeneratedArtifactWriter.WriteText(ReferenceConfigurationPath, content, logMessage, logOnlyWhenChanged: true);
    }

    private static void EnsureReferenceArtifactsUpToDate()
    {
        if (!DropNSpawnPlugin.CanAutoRefreshReferences ||
            ZNetScene.instance == null ||
            ObjectDB.instance == null)
        {
            return;
        }

        var referenceCatalogSnapshot = BuildCurrentReferenceCatalogSnapshot();
        if (referenceCatalogSnapshot.Content.Length == 0)
        {
            return;
        }

        if (!ReferenceArtifactLifecycle.TryPlanUpdate(
                ReferenceAutoUpdateStateKey,
                ReferenceConfigurationPath,
                referenceCatalogSnapshot.SourceSignature,
                out ReferenceArtifactUpdateKind updateKind))
        {
            return;
        }

        WriteReferenceConfigurationFile(
            referenceCatalogSnapshot.Content,
            $"{ReferenceArtifactLifecycle.FormatAction(updateKind)} spawnsystem reference configuration at {ReferenceConfigurationPath}.");
        ReferenceArtifactLifecycle.RecordUpdate(
            ReferenceAutoUpdateStateKey,
            ReferenceConfigurationPath,
            referenceCatalogSnapshot.SourceSignature);
    }

    internal static bool TryWriteFullScaffoldConfigurationFile(out string path, out string error)
    {
        string content;
        string logMessage;
        lock (Sync)
        {
            path = FullScaffoldConfigurationPath;
            error = "";

            if (!TryCaptureSnapshotsIfNeeded())
            {
                error = "SpawnSystem game data is not ready yet.";
                return false;
            }

            content = BuildFullScaffoldConfigurationTemplate();
            logMessage = $"Wrote spawnsystem full scaffold configuration to {path}.";
        }

        GeneratedArtifactWriter.WriteTextAlways(path, content, logMessage);
        return true;
    }

    internal static bool TryWriteReferenceConfigurationFile(out string path, out string error)
    {
        string content;
        string sourceSignature;
        string logMessage;
        lock (Sync)
        {
            path = ReferenceConfigurationPath;
            error = "";

            if (ZNetScene.instance == null || ObjectDB.instance == null)
            {
                error = "SpawnSystem game data is not ready yet.";
                return false;
            }

            var referenceCatalogSnapshot = BuildCurrentReferenceCatalogSnapshot();
            if (referenceCatalogSnapshot.Content.Length == 0)
            {
                error = "SpawnSystem game data is not ready yet.";
                return false;
            }

            content = referenceCatalogSnapshot.Content;
            sourceSignature = referenceCatalogSnapshot.SourceSignature;
            logMessage = $"Updated spawnsystem reference configuration at {ReferenceConfigurationPath}.";
            path = ReferenceConfigurationPath;
        }

        WriteReferenceConfigurationFile(content, logMessage);
        ReferenceArtifactLifecycle.RecordUpdate(
            ReferenceAutoUpdateStateKey,
            ReferenceConfigurationPath,
            sourceSignature);
        return true;
    }

    internal static void RefreshReferenceConfigurationFile()
    {
        string content;
        string sourceSignature;
        string logMessage;
        lock (Sync)
        {
            if (ZNetScene.instance == null || ObjectDB.instance == null)
            {
                return;
            }

            var referenceCatalogSnapshot = BuildCurrentReferenceCatalogSnapshot();
            if (referenceCatalogSnapshot.Content.Length == 0)
            {
                return;
            }

            content = referenceCatalogSnapshot.Content;
            sourceSignature = referenceCatalogSnapshot.SourceSignature;
            logMessage = $"Updated spawnsystem reference configuration at {ReferenceConfigurationPath}.";
        }

        WriteReferenceConfigurationFile(content, logMessage);
        ReferenceArtifactLifecycle.RecordUpdate(
            ReferenceAutoUpdateStateKey,
            ReferenceConfigurationPath,
            sourceSignature);
    }

    private static List<SpawnSystemConfigurationEntry> BuildTemplateFullScaffoldEntries(SpawnSystemSnapshot snapshot)
    {
        List<SpawnSystemConfigurationEntry> entries = new();
        foreach (PrefabOwnerSection<SpawnSystemEntrySnapshot> section in BuildBiomeOrderedSnapshotSections(snapshot))
        {
            foreach (SpawnSystemEntrySnapshot entrySnapshot in section.Entries)
            {
                SpawnSystemConfigurationEntry entry = ConvertToConfigurationEntry(entrySnapshot);
                entry.ReferenceOwnerName = section.OwnerName;
                entries.Add(entry);
            }
        }

        // The scaffold is a snapshot of the effective table. Supplement only
        // missing prefabs so configured rows keep their exact user values.
        var covered = new HashSet<string>(entries.Select(e => e.Prefab ?? ""), ImportNameComparer);
        foreach (var group in ZoneRegistrations)
            if (!covered.Contains(group.Key))
                foreach (var row in group.Value)
                    if (row.m_prefab != null)
                        entries.Add(ConvertToConfigurationEntry(new SpawnSystemEntrySnapshot { Data = row }));
        return entries;
    }

    private static (string Content, string SourceSignature) BuildCurrentReferenceCatalogSnapshot()
    {
        var mergedEntries = IncludeZoneRegistrations(EnumerateUpstreamReferenceSpawnData())
            .Select(ConvertToReferenceEntry).ToList();
        if (mergedEntries.Count == 0) return ("", "");
        mergedEntries.Sort(CompareReferenceEntriesForOutput);
        // Write exactly the text that was hashed, including observed registrations and owner ordering.
        string content = SerializeReferenceEntries(mergedEntries);
        return (content, ReferenceRefreshSupport.ComputeStableHash(content));
    }

    private static IEnumerable<SpawnSystem.SpawnData> EnumerateUpstreamReferenceSpawnData()
    {
        if (TryEnumerateReferenceSpawnData(GetReferenceSourceSpawnLists(), out IEnumerable<SpawnSystem.SpawnData>? sourceEntries))
        {
            return sourceEntries!;
        }

        return Enumerable.Empty<SpawnSystem.SpawnData>();
    }

    private static IEnumerable<SpawnSystemList> GetReferenceSourceSpawnLists()
    {
        SpawnSystem? zoneCtrlSpawnSystem = GetZoneCtrlPrefabSpawnSystem();
        if (zoneCtrlSpawnSystem?.m_spawnLists != null)
        {
            return zoneCtrlSpawnSystem.m_spawnLists
                .Where(spawnList => spawnList != null);
        }

        if (_vanillaCompiledTable != null &&
            _vanillaCompiledTable.ReferenceSourceTrusted &&
            _vanillaCompiledTable.Lists.Count > 0)
        {
            return _vanillaCompiledTable.Lists
                .Where(spawnList => spawnList != null);
        }

        return Enumerable.Empty<SpawnSystemList>();
    }
}
