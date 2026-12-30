using AiLocalShare.Core.Models;

namespace AiLocalShare.Core.Transfers;

public sealed record OutgoingFileEntry(
    string SourceFullPath,
    string FileName,
    string RelativePath,
    string? RootFolderName,
    long FileSize,
    bool IsImage,
    bool IsVoiceMessage = false,
    double? VoiceDurationSeconds = null,
    string? VoiceWaveformJson = null);

public static class PathSafetyHelper
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"
    };

    public static bool IsImageFile(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path));

    public static List<OutgoingFileEntry> EnumerateDroppedPaths(IEnumerable<string> paths)
    {
        var entries = new List<OutgoingFileEntry>();

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;

            if (File.Exists(rawPath))
            {
                var fi = new FileInfo(rawPath);
                entries.Add(new OutgoingFileEntry(
                    fi.FullName,
                    fi.Name,
                    fi.Name,
                    null,
                    fi.Length,
                    IsImageFile(fi.Name)));
            }
            else if (Directory.Exists(rawPath))
            {
                var rootDir = new DirectoryInfo(rawPath);
                string rootName = rootDir.Name;
                foreach (var file in rootDir.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(rootDir.FullName, file.FullName);
                    entries.Add(new OutgoingFileEntry(
                        file.FullName,
                        file.Name,
                        rel,
                        rootName,
                        file.Length,
                        IsImageFile(file.Name)));
                }
            }
        }

        return entries;
    }

    public static string SanitizeSegment(string input, string fallback = "item")
    {
        if (string.IsNullOrWhiteSpace(input))
            return fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(input.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        while (cleaned.Contains("..", StringComparison.Ordinal))
            cleaned = cleaned.Replace("..", "_");
        if (cleaned is "." or "" || string.IsNullOrWhiteSpace(cleaned))
            return fallback;
        return cleaned;
    }

    /// <summary>
    /// Resolves a safe target path inside <paramref name="baseSaveDirectory"/>,
    /// preserving folder structure while strictly preventing directory traversal.
    /// </summary>
    public static string ResolveSafeSavePath(
        string baseSaveDirectory,
        string? senderName,
        bool createSenderSubfolder,
        string? rootFolderName,
        string relativePath,
        string fallbackFileName)
    {
        string rootFull = Path.GetFullPath(baseSaveDirectory);
        string currentDir = rootFull;

        if (createSenderSubfolder && !string.IsNullOrWhiteSpace(senderName))
            currentDir = Path.Combine(currentDir, SanitizeSegment(senderName, "Peer"));

        if (!string.IsNullOrWhiteSpace(rootFolderName))
            currentDir = Path.Combine(currentDir, SanitizeSegment(rootFolderName, "Folder"));

        string normalizedRel = (relativePath ?? string.Empty).Replace('/', '\\');
        var segments = normalizedRel.Split(['\\'], StringSplitOptions.RemoveEmptyEntries);

        var safeSegments = new List<string>();
        foreach (string seg in segments)
        {
            if (seg is "." or "..") continue;
            // Strip drive colon if present (e.g. "C:")
            string noColon = seg.Replace(":", "_");
            safeSegments.Add(SanitizeSegment(noColon, "file"));
        }

        if (safeSegments.Count == 0)
            safeSegments.Add(SanitizeSegment(fallbackFileName, "received_file"));

        string combined = Path.GetFullPath(Path.Combine(new[] { currentDir }.Concat(safeSegments).ToArray()));

        string prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Resolved path escapes save directory.");

        return combined;
    }

    public static string ApplyDuplicatePolicy(string targetPath, DuplicateFilePolicy policy)
    {
        if (policy == DuplicateFilePolicy.Overwrite || !File.Exists(targetPath))
            return targetPath;

        string dir = Path.GetDirectoryName(targetPath) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(targetPath);
        string ext = Path.GetExtension(targetPath);

        int counter = 1;
        string candidate;
        do
        {
            candidate = Path.Combine(dir, $"{name} ({counter}){ext}");
            counter++;
        } while (File.Exists(candidate));

        return candidate;
    }
}
