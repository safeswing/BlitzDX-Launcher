using System;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace App1;

internal static class ReleaseAssetFiles
{
    private static readonly string[] SupportedExtensions = [".zip", ".7z", ".tar", ".exe"];

    public static bool IsSupported(string name) => SupportedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static bool IsExecutable(string name) =>
        string.Equals(Path.GetExtension(name), ".exe", StringComparison.OrdinalIgnoreCase);

    public static int Preference(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".zip" => 0,
        ".7z" => 1,
        ".tar" => 2,
        ".exe" => 3,
        _ => int.MaxValue
    };

    public static void ExtractArchive(string archivePath, string extractionRoot)
    {
        string extension = Path.GetExtension(archivePath);
        if (string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZip(archivePath, extractionRoot);
        }
        else if (string.Equals(extension, ".tar", StringComparison.OrdinalIgnoreCase))
        {
            ExtractTar(archivePath, extractionRoot);
        }
        else if (string.Equals(extension, ".7z", StringComparison.OrdinalIgnoreCase))
        {
            ExtractSevenZip(archivePath, extractionRoot);
        }
        else
        {
            throw new InvalidDataException("This release asset isn't a supported archive.");
        }
    }

    private static void ExtractZip(string archivePath, string extractionRoot)
    {
        string root = GetRoot(extractionRoot);
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string target = ResolveTarget(root, entry.FullName);
            int fileType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (fileType == 0xA000)
            {
                throw new InvalidDataException("The release ZIP contains a link.");
            }
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using Stream input = entry.Open();
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    private static void ExtractTar(string archivePath, string extractionRoot)
    {
        string root = GetRoot(extractionRoot);
        using var input = File.OpenRead(archivePath);
        using var reader = new TarReader(input);
        TarEntry? entry;
        while ((entry = reader.GetNextEntry()) is not null)
        {
            string target = ResolveTarget(root, entry.Name);
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile))
            {
                throw new InvalidDataException("The release TAR contains an unsupported link or entry type.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            entry.DataStream?.CopyTo(output);
        }
    }

    private static void ExtractSevenZip(string archivePath, string extractionRoot)
    {
        Directory.CreateDirectory(extractionRoot);
        var start = new ProcessStartInfo
        {
            FileName = "tar.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-xf");
        start.ArgumentList.Add(Path.GetFullPath(archivePath));
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(Path.GetFullPath(extractionRoot));
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Windows couldn't start its built-in archive extractor for this .7z file.");
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidDataException($"Windows couldn't extract this .7z release: {error.Trim()}");
        }
    }

    private static string GetRoot(string extractionRoot)
    {
        Directory.CreateDirectory(extractionRoot);
        return Path.GetFullPath(extractionRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    private static string ResolveTarget(string root, string entryName)
    {
        string relativePath = entryName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        string target = Path.GetFullPath(Path.Combine(root, relativePath));
        if (string.IsNullOrWhiteSpace(entryName) || Path.IsPathRooted(relativePath) ||
            !target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The release archive contains a path outside its install folder.");
        }
        return target;
    }
}
