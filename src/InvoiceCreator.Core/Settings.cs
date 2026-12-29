using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace InvoiceCreator;

/// <summary>Банк: бизнес-счёт с профилями заказчиков и личный счёт с загружаемыми выписками.</summary>
public class Bank
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Пусто — подпапка «Личный счёт» в папке первого заказчика этого банка.</summary>
    public string PersonalFolder { get; set; } = "";
}

/// <summary>Профиль заказчика. Свойства изменяемые: к ним напрямую привязаны поля настроек.</summary>
public class Client
{
    public string Name { get; set; } = "";
    /// <summary>Id банка; неизвестный означает первый банк.</summary>
    public string Bank { get; set; } = "";
    public string TemplatePath { get; set; } = "";
    public string ContractPath { get; set; } = "";
    public ObservableCollection<string> Annexes { get; set; } = [];
    public string OutputRoot { get; set; } = Settings.DefaultRoot;
    public string SignaturePath { get; set; } = "";
    public string NoticeSignaturePath { get; set; } = "";
    public string ServiceCode { get; set; } = "302";
    public string ServiceName { get; set; } = "Računarske usluge";
    public string Mailbox { get; set; } = "";
    public string NoticeFrom { get; set; } = "";
    public string StatementFrom { get; set; } = "";
    public string SendTo { get; set; } = "";
    public string SendCc { get; set; } = "";
    public string MailLabel { get; set; } = "";
    public string LetterSubject { get; set; } = "Dokumentacija za devizni priliv";
    /// <summary>Пусто — стандартный текст, который сам перечисляет договор и допсоглашения.</summary>
    public string LetterText { get; set; } = "";

    [JsonIgnore] public bool CanReceive => Mailbox != "" && NoticeFrom != "";
    [JsonIgnore] public bool CanSend => Mailbox != "" && SendTo != "";
}

public record Settings
{
    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InvoiceCreator");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");
    internal static readonly string DefaultRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "job", "srb", "invoice");

    public ObservableCollection<Client> Clients { get; init; } =
    [
        new()
        {
            Name = "ACME LIMITED",
            TemplatePath = Path.Combine(DefaultRoot, "Invoice blank.pdf"),
            ContractPath = Path.Combine(DefaultRoot, "Contract.pdf"),
        },
    ];
    public ObservableCollection<Bank> Banks { get; init; } = [new() { Name = "Adriatic Bank" }];
    public string OwnerName { get; set; } = "";
    /// <summary>Как банк называет фирму: «ИМЯ ФАМИЛИЯ PR ГОРОД».</summary>
    public string Company { get; set; } = "";
    public bool DarkTheme { get; init; }
    public string Language { get; init; } = "ru";
    public ObservableCollection<string> BackupFolders { get; init; } = [];

    public static Settings Load()
    {
        try { return Parse(File.ReadAllText(FilePath)); }
        catch (IOException) { return new(); }
        catch (JsonException)
        {
            File.Copy(FilePath, FilePath + ".bak", true);
            return new();
        }
    }

    public static Settings Parse(string json)
    {
        var root = JsonNode.Parse(json);
        // До появления профилей папка и подпись были общими: переносим их в каждый профиль.
        foreach (var key in new[] { "OutputRoot", "SignaturePath" })
            if (root?[key] is { } shared && root["Clients"] is JsonArray clients)
                foreach (var client in clients.OfType<JsonObject>())
                    client.TryAdd(key, shared.DeepClone());
        // Раньше подпись профиля ставилась на оба документа.
        foreach (var client in (root?["Clients"] as JsonArray ?? []).OfType<JsonObject>())
            if (client["SignaturePath"] is { } signature) client.TryAdd("NoticeSignaturePath", signature.DeepClone());
        // Адреса банка раньше были общими.
        if (root?["BankEmails"] is { } senders)
            foreach (var client in (root["Clients"] as JsonArray ?? []).OfType<JsonObject>()) client.TryAdd("NoticeFrom", senders.DeepClone());
        return root.Deserialize<Settings>() ?? new();
    }

    public Settings Copy() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this))!;

    public Client? FindClient(string payer) => Clients.OrderByDescending(c => c.Name.Length)
        .FirstOrDefault(c => payer.Contains(c.Name, StringComparison.OrdinalIgnoreCase));

    public Bank BankOf(Client client) => Banks.FirstOrDefault(b => b.Id == client.Bank) ?? Banks[0];

    /// <summary>"" — у банка нет ни своей папки, ни заказчика.</summary>
    public string PersonalFolder(Bank bank) => bank.PersonalFolder != "" ? bank.PersonalFolder
        : Clients.FirstOrDefault(c => BankOf(c).Id == bank.Id && c.OutputRoot != "") is { } first ? Path.Combine(first.OutputRoot, Archive.Personal) : "";

    /// <summary>Банк, в папках которого лежит файл выписки.</summary>
    public Bank BankAt(string path)
    {
        bool Inside(string folder) => folder != "" && Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return Banks.FirstOrDefault(b => Inside(b.PersonalFolder))
            ?? (Clients.Where(c => Inside(c.OutputRoot)).MaxBy(c => c.OutputRoot.Length) is { } client ? BankOf(client) : Banks[0]);
    }

    public void ValidateClients()
    {
        (OwnerName, Company) = (OwnerName.Trim(), Company.Trim());
        if (Company.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new UserException(L.T("В названии фирмы есть символы, недопустимые в имени файла."));
        foreach (var b in Banks)
        {
            b.Name = b.Name.Trim();
            b.PersonalFolder = b.PersonalFolder.Trim();
            if (b.Name == "") throw new UserException(L.T("Укажите название банка."));
        }
        if (Banks.DistinctBy(b => b.Name.ToUpperInvariant()).Count() != Banks.Count)
            throw new UserException(L.T("Названия банков не должны повторяться."));
        // Иначе по папке не понять, какого банка выписка.
        if (Clients.GroupBy(c => Path.TrimEndingDirectorySeparator(c.OutputRoot), StringComparer.OrdinalIgnoreCase).Any(g => g.Select(BankOf).Distinct().Count() > 1)
            || Banks.Select(PersonalFolder).Where(f => f != "").GroupBy(f => Path.TrimEndingDirectorySeparator(f), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new UserException(L.T("У разных банков должны быть разные папки документов и личных выписок."));
        foreach (var c in Clients)
        {
            c.Name = c.Name.Trim();
            if (c.Name == "" || c.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new UserException(L.T("Укажите название заказчика (без символов / \\ : * ? \" < > |)."));
            c.Mailbox = c.Mailbox.Trim().ToLowerInvariant();
            if (c.Mailbox != "" && !Mail.IsAddress(c.Mailbox)) throw new UserException(L.F($"Неверный адрес: {c.Mailbox}"));
            c.MailLabel = c.MailLabel.Trim();
            if (c.MailLabel.IndexOfAny(['"', '(', ')', '{', '}']) >= 0) throw new UserException(L.T("В названии папки Gmail не должно быть кавычек и скобок."));
            Mail.Split(c.NoticeFrom + " " + c.StatementFrom);
            Mail.Addresses(c.SendTo);
            Mail.Addresses(c.SendCc);
            if ((c.NoticeFrom + c.StatementFrom + c.SendTo + c.SendCc).Trim() != "" && c.Mailbox == "")
                throw new UserException(L.F($"{c.Name}: укажите почтовый ящик."));
        }
        if (Clients.DistinctBy(c => c.Name.ToUpperInvariant()).Count() != Clients.Count)
            throw new UserException(L.T("Названия заказчиков не должны повторяться."));
        Backup.Validate(Clients.Select(c => c.OutputRoot).Concat(Banks.Select(PersonalFolder)), BackupFolders);
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }
}
