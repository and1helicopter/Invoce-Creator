using System.IO;

namespace InvoiceCreator;

/// <summary>Копии папок с документами в другие места: Google Drive, внешний диск. Только туда, без удаления.</summary>
public static class Backup
{
    static readonly Lock Gate = new();

    public static void Validate(IEnumerable<string> roots, IEnumerable<string> targets)
    {
        var sources = roots.Where(r => r.Trim() != "").Select(Full).ToList();
        foreach (var target in targets)
            if (sources.Any(s => (Full(target) + "\\").StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase)
                || (s + "\\").StartsWith(Full(target) + "\\", StringComparison.OrdinalIgnoreCase)))
                throw new UserException(L.F($"Папка для копий должна быть отдельно от документов: {target}"));
    }

    /// <summary>Копирует новые и изменённые файлы. Ошибка одного места не мешает остальным.</summary>
    public static List<string> Run(IEnumerable<string> roots, IEnumerable<string> targets)
    {
        lock (Gate)
        {
            List<string> errors = [];
            var sources = roots.Where(Directory.Exists).Select(Full).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var target in targets)
                try
                {
                    if (!Directory.Exists(target)) throw new DirectoryNotFoundException(L.T("папка недоступна"));
                    foreach (var root in sources) Copy(root, Path.Combine(target, FolderName(root, sources)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add($"{target}: {e.Message}"); }
            return errors;
        }
    }

    static string FolderName(string root, List<string> all) =>
        all.Count(r => Path.GetFileName(r).Equals(Path.GetFileName(root), StringComparison.OrdinalIgnoreCase)) == 1
            ? Path.GetFileName(root) : root.Replace(":", "").Replace('\\', '_');

    static void Copy(string source, string target)
    {
        foreach (var file in new DirectoryInfo(source).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var copy = new FileInfo(Path.Combine(target, Path.GetRelativePath(source, file.FullName)));
            // Две секунды — точность времени на FAT-дисках.
            if (copy.Exists && copy.Length == file.Length && (copy.LastWriteTimeUtc - file.LastWriteTimeUtc).Duration() < TimeSpan.FromSeconds(2)) continue;
            copy.Directory!.Create();
            file.CopyTo(copy.FullName, true);
        }
    }

    static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
