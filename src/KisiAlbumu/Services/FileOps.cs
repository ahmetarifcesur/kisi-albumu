namespace KisiAlbumu.Services;

public static class FileOps
{
    public static string NormalizeDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Klasör yolu boş.");
        var full = Path.GetFullPath(path.Trim().Trim('"'));
        return Path.TrimEndingDirectorySeparator(full);
    }

    /// <summary>child, parent'ın kendisi ya da içinde bir yer mi?</summary>
    public static bool IsSameOrInside(string child, string parent)
    {
        var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child)) + Path.DirectorySeparatorChar;
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar;
        return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    public static string SafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        var clean = new string(chars).Trim().TrimEnd('.', ' ');
        if (clean.Length > 80) clean = clean[..80].TrimEnd('.', ' ');
        return clean.Length == 0 ? "_" : clean;
    }

    /// <summary>
    /// Hedef klasörde dosya için kullanılacak yolu döndürür. Aynı isimde ve aynı içerikte
    /// (boyut + değiştirilme tarihi) bir dosya zaten varsa onu "zaten var" olarak bildirir;
    /// farklıysa "ad (2).jpg" gibi yeni bir ad üretir. Hiçbir dosyanın üzerine yazılmaz.
    /// </summary>
    public static (string Path, bool AlreadyThere) Destination(string dir, FileInfo src)
    {
        var name = Path.GetFileNameWithoutExtension(src.Name);
        var ext = src.Extension;
        var candidate = Path.Combine(dir, src.Name);
        for (int n = 2; ; n++)
        {
            if (!File.Exists(candidate)) return (candidate, false);
            var existing = new FileInfo(candidate);
            if (existing.Length == src.Length && existing.LastWriteTimeUtc == src.LastWriteTimeUtc)
                return (candidate, true);
            candidate = Path.Combine(dir, $"{name} ({n}){ext}");
        }
    }

    public static IEnumerable<string> AllFiles(string root) =>
        Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
        });

    public static bool IsEmptyOrMissing(string dir) =>
        !Directory.Exists(dir) || !Directory.EnumerateFileSystemEntries(dir).Any();

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return $"{v:0.#} {units[u]}";
    }
}
