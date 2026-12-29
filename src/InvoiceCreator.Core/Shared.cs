using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InvoiceCreator;

/// <summary>
/// Общие для всех устройств настройки: shared.json и подписи в скрытой папке Drive.
/// Пути в нём — от папки документов, подписи — по имени файла.
/// </summary>
public record Shared(Settings Settings, ZenState Zen)
{
    const string File_ = "shared.json", SignaturePrefix = "signature-";

    public static string Pack(Settings settings, ZenState zen, string root)
    {
        var copy = Paths(settings, p => Relative(p, root), p => p == "" ? "" : Path.GetFileName(p));
        // Тема, язык и папки копий у каждого устройства свои.
        copy = copy with { DarkTheme = false, Language = "ru" };
        copy.BackupFolders.Clear();
        return JsonSerializer.Serialize(new Shared(copy, zen));
    }

    /// <summary>Общие настройки с путями этого устройства; своё (тема, язык, копии) берётся из local.</summary>
    public static Shared Unpack(string json, Settings local, string root, string signatures)
    {
        var shared = JsonSerializer.Deserialize<Shared>(json)!;
        var settings = Paths(shared.Settings, p => Absolute(p, root), p => p == "" ? "" : Path.Combine(signatures, p));
        settings = settings with { DarkTheme = local.DarkTheme, Language = local.Language };
        settings.BackupFolders.Clear();
        foreach (var folder in local.BackupFolders) settings.BackupFolders.Add(folder);
        return shared with { Settings = settings };
    }

    static Settings Paths(Settings settings, Func<string, string> document, Func<string, string> signature)
    {
        var copy = settings.Copy();
        foreach (var c in copy.Clients)
        {
            (c.OutputRoot, c.TemplatePath, c.ContractPath) = (document(c.OutputRoot), document(c.TemplatePath), document(c.ContractPath));
            for (var i = 0; i < c.Annexes.Count; i++) c.Annexes[i] = document(c.Annexes[i]);
            (c.SignaturePath, c.NoticeSignaturePath) = (signature(c.SignaturePath), signature(c.NoticeSignaturePath));
        }
        foreach (var bank in copy.Banks) bank.PersonalFolder = document(bank.PersonalFolder);
        return copy;
    }

    static string Relative(string path, string root)
    {
        if (path == "" || root == "") return path;
        var relative = Path.GetRelativePath(root, path);
        return relative.StartsWith("..") || Path.IsPathRooted(relative) ? path : relative.Replace('\\', '/');
    }

    static string Absolute(string path, string root) => path == "" || Path.IsPathRooted(path) ? path
        : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, path)));

    /// <summary>null — общих настроек ещё нет.</summary>
    public static async Task<string?> Read(Drive drive) =>
        await Find(drive, File_) is { } item ? Encoding.UTF8.GetString(await drive.Download(item.Id)) : null;

    public static async Task Write(Drive drive, string json, IEnumerable<string> signatureFiles)
    {
        foreach (var file in signatureFiles.Where(File.Exists).Distinct())
        {
            var name = SignaturePrefix + Path.GetFileName(file);
            var bytes = await File.ReadAllBytesAsync(file);
            var old = await Find(drive, name);
            if (old?.Md5 != Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(bytes))) await drive.Write(name, bytes, Drive.AppData, old?.Id);
        }
        await drive.Write(File_, Encoding.UTF8.GetBytes(json), Drive.AppData, (await Find(drive, File_))?.Id);
    }

    /// <summary>Подписи из Drive в папку этого устройства.</summary>
    public static async Task Signatures(Drive drive, Settings settings, string folder)
    {
        foreach (var path in settings.Clients.SelectMany(c => new[] { c.SignaturePath, c.NoticeSignaturePath }).Where(p => p != "").Distinct())
        {
            if (Path.GetDirectoryName(path) != folder || await Find(drive, SignaturePrefix + Path.GetFileName(path)) is not { } item) continue;
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(path, await drive.Download(item.Id));
        }
    }

    /// <summary>Папка документов, общая с телефоном: InvoiceCreator, в которой лежат документы первого заказчика.</summary>
    public static string? Root(Settings settings)
    {
        for (var folder = settings.Clients.FirstOrDefault()?.OutputRoot; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (Path.GetFileName(folder) == "InvoiceCreator") return folder;
        return null;
    }

    /// <summary>Отправленное складывается с обеих сторон; токен и счета берутся из preferred, пустое — из other.</summary>
    public static ZenState Merge(ZenState preferred, ZenState other)
    {
        var accounts = new Dictionary<string, string>(other.Accounts);
        foreach (var (key, value) in preferred.Accounts) accounts[key] = value;
        return new()
        {
            Token = preferred.Token != "" ? preferred.Token : other.Token,
            Accounts = accounts.OrderBy(a => a.Key).ToDictionary(),
            Sent = [.. preferred.Sent.Union(other.Sent).Order()],
            Apart = [.. preferred.Apart.Order()],
        };
    }

    /// <summary>Меняет в общих настройках только Zenmoney: сами настройки телефон не переписывает.</summary>
    // shortcut: счета и пары, заданные на компьютере, перекрывают телефонные при его следующей выгрузке.
    public static async Task<ZenState> KeepZen(Drive drive, ZenState state)
    {
        var json = JsonNode.Parse(await Read(drive) ?? throw new UserException(L.T("Общие настройки в Google не найдены.")))!;
        var merged = Merge(state, json["Zen"].Deserialize<ZenState>()!);
        json["Zen"] = JsonSerializer.SerializeToNode(merged);
        await Write(drive, json.ToJsonString(), []);
        return merged;
    }

    /// <summary>
    /// Синхронизация устройства, где настройки можно менять. Молча берётся только та сторона, что изменилась одна;
    /// если обе — takeRemote спрашивает владельца. last — файл с настройками прошлой синхронизации.
    /// </summary>
    public static async Task<Shared> Sync(Drive drive, Shared local, string root, string signatures, string last, Func<bool> takeRemote)
    {
        IEnumerable<string> Files(Settings s) => s.Clients.SelectMany(c => new[] { c.SignaturePath, c.NoticeSignaturePath });
        var json = await Read(drive);
        var remote = json == null ? null : Unpack(json, local.Settings, root, signatures);
        var mine = Pack(local.Settings, new(), root);
        var theirs = remote == null ? null : Pack(remote.Settings, new(), root);
        var was = File.Exists(last) ? await File.ReadAllTextAsync(last) : null;
        var fromRemote = theirs != null && theirs != mine && (mine == was || theirs != was && takeRemote());

        var chosen = fromRemote ? remote!.Settings : local.Settings;
        var zen = remote == null ? Merge(local.Zen, new()) : Merge(local.Zen, remote.Zen);
        if (fromRemote) await Signatures(drive, chosen, signatures);
        var result = Pack(chosen, zen, root);
        if (result != json) await Write(drive, result, fromRemote ? [] : Files(chosen));
        await File.WriteAllTextAsync(last, Pack(chosen, new(), root));
        return new(chosen, zen);
    }

    static async Task<DriveItem?> Find(Drive drive, string name) =>
        (await drive.List($"name='{name.Replace("\\", "\\\\").Replace("'", "\\'")}'", appData: true)).FirstOrDefault();
}
