using System.IO.Compression;
using System.Text.Json;

namespace AiLocalShare.Core.Whiteboard;

/// <summary>
/// Saves and loads complete editable vector whiteboards (.ailswb ZIP packages)
/// preserving vector strokes, split fragments, text boxes, transforms, and embedded images.
/// </summary>
public static class WhiteboardPackageStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static void SavePackage(
        string filePath,
        WhiteboardSnapshotMessage snapshot,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        string tempPath = filePath + ".tmp";
        if (File.Exists(tempPath))
            File.Delete(tempPath);

        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var manifestEntry = zip.CreateEntry("board.json", CompressionLevel.Optimal);
            using (var ms = manifestEntry.Open())
            {
                JsonSerializer.Serialize(ms, snapshot, JsonOptions);
            }

            var referencedAssetIds = snapshot.Elements
                .Where(e => !e.IsDeleted && !string.IsNullOrWhiteSpace(e.ImageAssetId))
                .Select(e => e.ImageAssetId!)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (string assetId in referencedAssetIds)
            {
                if (!assets.TryGetValue(assetId, out var bytes) || bytes.Length == 0)
                    continue;
                var assetEntry = zip.CreateEntry($"assets/{assetId}.bin", CompressionLevel.Optimal);
                using var assetStream = assetEntry.Open();
                assetStream.Write(bytes, 0, bytes.Length);
            }
        }

        if (File.Exists(filePath))
            File.Delete(filePath);
        File.Move(tempPath, filePath);
    }

    public static (WhiteboardSnapshotMessage Snapshot, Dictionary<string, byte[]> Assets) LoadPackage(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var boardEntry = zip.GetEntry("board.json")
            ?? throw new InvalidDataException("Invalid .ailswb whiteboard file: missing board.json");

        WhiteboardSnapshotMessage snapshot;
        using (var s = boardEntry.Open())
        {
            snapshot = JsonSerializer.Deserialize<WhiteboardSnapshotMessage>(s, JsonOptions)
                ?? new WhiteboardSnapshotMessage();
        }

        var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                continue;
            string fileName = Path.GetFileNameWithoutExtension(entry.Name);
            if (string.IsNullOrWhiteSpace(fileName))
                continue;
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            assets[fileName] = ms.ToArray();
        }

        return (snapshot, assets);
    }
}
