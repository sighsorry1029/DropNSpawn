using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DropNSpawn;

internal static partial class NetworkPayloadSyncSupport
{
    private const long DiskCacheBudget = 256L * 1024 * 1024;
    private static readonly object CacheIo = new();
    private static volatile string? _payloadCacheDirectory;

    private static void InitializePayloadCacheLocked()
    {
        // Resolve the active save root after startup, away from the payload workers.
        _payloadCacheDirectory = null;
        try
        {
            string root = Utils.GetSaveDataPath(FileHelpers.FileSource.Local);
            if (string.IsNullOrWhiteSpace(root)) return;
            string directory = Path.Combine(Path.GetFullPath(root), "DropNSpawn", "cache", "v1", "payloads");
            _payloadCacheDirectory = directory;
            QueueCachePersistenceJobLocked(() =>
            {
                if (!Directory.Exists(directory)) return;
                lock (CacheIo)
                {
                    using FileStream gate = LockCache(directory);
                    PrunePayloadCache(directory);
                }
            }, _networkRoleEpoch);
        }
        catch (Exception ex)
        {
            DropNSpawnPlugin.DropNSpawnLogger.LogWarning($"Could not initialize the optional payload cache. {ex.Message}");
        }
    }

    private static bool IsCacheDomain(string name) =>
        name is "character" or "object" or "events" or "spawner" or "spawnsystem";

    private static string? GetCachePath(string cacheDirectoryName, string hash)
    {
        string? directory = _payloadCacheDirectory;
        if (directory == null || !IsCacheDomain(cacheDirectoryName) || !IsValidPayloadHash(hash)) return null;
        return Path.Combine(directory, $"{hash}.{cacheDirectoryName}.bin");
    }

    // All disk operations run on workers. The process lock also covers runtimes
    // where byte-range locks coordinate processes but not threads in one process.
    private static FileStream LockCache(string directory)
    {
        FileStream gate = new(Path.Combine(directory, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            gate.Lock(0, 1);
            return gate;
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    private static bool TryReadCachedPayloadBytes(string cacheDirectoryName, string displayName, string hash,
        out byte[] payloadBytes, out byte[] compressedBytes)
    {
        payloadBytes = compressedBytes = Array.Empty<byte>();
        string? path = GetCachePath(cacheDirectoryName, hash);
        if (path == null || !File.Exists(path)) return false;

        try
        {
            lock (CacheIo)
            {
                using FileStream gate = LockCache(Path.GetDirectoryName(path)!);
                FileInfo file = new(path);
                if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                if (file.Length <= 0 || file.Length > MaxCompressedPayloadBytes) return false;
                byte[] compressed = File.ReadAllBytes(path);
                byte[] raw = DecompressBytes(compressed);
                if (!string.Equals(ComputeSha256(raw), hash, StringComparison.Ordinal)) return false;
                DateTime now = DateTime.UtcNow;
                if (file.LastWriteTimeUtc < now.AddDays(-1))
                {
                    try { file.LastWriteTimeUtc = now; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                payloadBytes = raw;
                compressedBytes = compressed;
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // A successful network fetch replaces bad bytes. A local failure
            // must never remove another profile's valid copy.
            return false;
        }
    }

    private static void WriteCacheFile(string cacheDirectoryName, string hash, byte[] compressedBytes) =>
        WriteCacheFile(cacheDirectoryName, hash, compressedBytes, compressedBytes.Length);

    private static void WriteCacheFile(string cacheDirectoryName, string hash, byte[] compressedBytes, int compressedLength)
    {
        string? path = GetCachePath(cacheDirectoryName, hash);
        if (path == null) return;
        if (compressedLength <= 0 || compressedLength > MaxCompressedPayloadBytes || compressedLength > compressedBytes.Length)
            throw new InvalidDataException("Invalid compressed payload length.");

        string directory = Path.GetDirectoryName(path)!;
        lock (CacheIo)
        {
            Directory.CreateDirectory(directory);
            using FileStream gate = LockCache(directory);
            string temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (FileStream stream = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(compressedBytes, 0, compressedLength);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            PrunePayloadCache(directory);
        }
    }

    private static void PrunePayloadCache(string directory)
    {
        DateTime now = DateTime.UtcNow;
        List<FileInfo> entries = new();
        long bytes = 0;
        foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles())
        {
            string[] parts = file.Name.Split('.');
            if (parts.Length is not (3 or 5) || !IsValidPayloadHash(parts[0]) ||
                !IsCacheDomain(parts[1]) || parts[2] != "bin" || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (parts.Length == 5)
            {
                if (parts[4] == "tmp" && Guid.TryParseExact(parts[3], "N", out _) && file.LastWriteTimeUtc < now.AddDays(-1))
                    TryDeletePayload(file);
                continue;
            }
            if (file.LastWriteTimeUtc < now.AddDays(-90) && TryDeletePayload(file)) continue;
            bytes += file.Length;
            entries.Add(file);
        }
        if (bytes <= DiskCacheBudget) return;
        foreach (FileInfo file in entries.OrderBy(f => f.LastWriteTimeUtc))
        {
            long length = file.Length;
            if (TryDeletePayload(file)) bytes -= length;
            if (bytes <= DiskCacheBudget) break;
        }
    }

    private static bool TryDeletePayload(FileInfo file)
    {
        try { file.Delete(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
