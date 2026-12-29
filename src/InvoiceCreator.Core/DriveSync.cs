using System.Security.Cryptography;
using System.Text.Json;

namespace InvoiceCreator;

/// <summary>Conflicts — пути файлов, изменённых и на устройстве, и в Drive: их не трогают до <see cref="DriveSync.Resolve"/>.</summary>
public record SyncResult(int Downloaded, int Uploaded, int Removed, List<string> Conflicts);

/// <summary>
/// Двусторонняя копия папки InvoiceCreator из Google Drive: new DriveSync(drive, folder, state).Run().
/// state — файл вне папки: что и каким было при прошлой синхронизации.
/// </summary>
public class DriveSync(Drive drive, string local, string state)
{
    readonly string top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(local));

    public async Task<SyncResult> Run()
    {
        // Только своя папка в «Моём диске»: чужая общая с тем же именем не подойдёт.
        var root = (await drive.List($"name='InvoiceCreator' and mimeType='{DriveItem.FolderType}' and 'root' in parents and 'me' in owners")).FirstOrDefault()
            ?? throw new UserException(L.T("Папка InvoiceCreator не найдена в Google Drive."));
        Directory.CreateDirectory(top);
        Dictionary<string, DriveItem> remote = [];
        Dictionary<string, string> folders = new() { [""] = root.Id };
        await Walk(root.Id, "", remote, folders);

        var first = !File.Exists(state);
        var known = Load();
        var here = Directory.GetFiles(top, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".part") && !f.EndsWith(".tmp"))
            .ToDictionary(f => Path.GetRelativePath(top, f).Replace('\\', '/'), f => Md5(File.ReadAllBytes(f)));
        var (downloaded, uploaded, removed, conflicts) = (0, 0, 0, new List<string>());
        foreach (var path in remote.Keys.Union(here.Keys).Union(known.Keys).Order().ToList())
        {
            var item = remote.GetValueOrDefault(path);
            var mine = here.GetValueOrDefault(path);
            var was = known.GetValueOrDefault(path);
            if (item == null && mine == null) known.Remove(path);
            else if (item?.Md5 == mine) known[path] = mine!;
            else if (item != null && (mine == null || mine == was))
            {
                await Fetch(item, path);
                (known[path], downloaded) = (item.Md5, downloaded + 1);
            }
            else if (item == null && (mine == was || first))
            {
                File.Delete(Full(path));
                known.Remove(path);
                removed++;
            }
            else if (item == null || item.Md5 == was)
            {
                var bytes = File.ReadAllBytes(Full(path));
                await drive.Write(Path.GetFileName(path), bytes, await Parent(path, folders), item?.Id);
                (known[path], uploaded) = (Md5(bytes), uploaded + 1);
            }
            else conflicts.Add(path);
            // Прерванная синхронизация не должна забыть, что уже сделано.
            Save(known);
        }
        Save(known);
        foreach (var folder in Directory.GetDirectories(top, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(folder).Any() && !folders.ContainsKey(Path.GetRelativePath(top, folder).Replace('\\', '/'))) Directory.Delete(folder);
        return new(downloaded, uploaded, removed, conflicts);
    }

    /// <summary>Выбор владельца в конфликте: следующая синхронизация перенесёт выбранную сторону на другую.</summary>
    public async Task Resolve(string path, bool keepLocal)
    {
        var known = Load();
        if (keepLocal)
        {
            var root = (await drive.List($"name='InvoiceCreator' and mimeType='{DriveItem.FolderType}' and 'root' in parents and 'me' in owners")).First();
            Dictionary<string, DriveItem> remote = [];
            await Walk(root.Id, "", remote, []);
            known[path] = remote[path].Md5;
        }
        else known[path] = Md5(File.ReadAllBytes(Full(path)));
        Save(known);
    }

    async Task Walk(string id, string prefix, Dictionary<string, DriveItem> files, Dictionary<string, string> folders)
    {
        // В Drive бывают два файла с одним именем: берём изменённый последним.
        foreach (var item in (await drive.List($"'{id}' in parents")).DistinctBy(i => i.Name))
        {
            if (item.Name is "" or "." or ".." || item.Name.IndexOfAny(['/', '\\', '\0']) >= 0) continue;
            var path = prefix + item.Name;
            if (item.IsFolder)
            {
                folders[path] = item.Id;
                await Walk(item.Id, path + "/", files, folders);
            }
            else if (item.Md5 != "") files[path] = item; // у документов Google и ярлыков файла нет
        }
    }

    async Task<string> Parent(string path, Dictionary<string, string> folders)
    {
        var slash = path.LastIndexOf('/');
        var folder = slash < 0 ? "" : path[..slash];
        if (folders.TryGetValue(folder, out var id)) return id;
        return folders[folder] = await drive.CreateFolder(folder[(folder.LastIndexOf('/') + 1)..], await Parent(folder, folders));
    }

    async Task Fetch(DriveItem item, string path)
    {
        var bytes = await drive.Download(item.Id);
        if (Md5(bytes) != item.Md5) throw new UserException(L.F($"Файл скачался с ошибкой: {item.Name}"));
        var target = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target + ".part", bytes);
        File.Move(target + ".part", target, true);
    }

    string Full(string path) => Path.Combine(top, path);

    static string Md5(byte[] bytes) => Convert.ToHexStringLower(MD5.HashData(bytes));

    Dictionary<string, string> Load() => File.Exists(state) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(state))! : [];

    void Save(Dictionary<string, string> known)
    {
        File.WriteAllText(state + ".tmp", JsonSerializer.Serialize(known));
        File.Move(state + ".tmp", state, true);
    }
}
