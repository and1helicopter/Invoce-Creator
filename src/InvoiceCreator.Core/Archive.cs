using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.Utils;

namespace InvoiceCreator;

public enum LetterKind { Bank, Statement, Sent }

/// <summary>Приход — папка месяца с инвойсом. Архив строится по файлам на диске, отдельной базы нет.</summary>
public record Inflow(DateOnly Month, string Company, string Number, string Folder)
{
    public string Title => Number == "" ? L.T("Без инвойса") : L.F($"Инвойс № {Number}");
    /// <summary>Состояние определяет последнее письмо в папке; пока писем нет, оно неизвестно.</summary>
    public string State { get; } = Archive.State(Folder);
    public bool NeedsAction => State is Archive.ToSend or Archive.Answered;

    public List<string> Documents() => Archive.Files(Folder)
        .Where(f => !File.GetAttributes(f).HasFlag(FileAttributes.Hidden) && !Archive.IsLetter(f))
        .Where(f => Archive.ParseInvoice(Path.GetFileName(f)) is not { } i || (i.Number, i.Company) == (Number, Company))
        .OrderBy(Path.GetFileName).ToList();
}

/// <summary>Признаки, по которым письма находят свой приход.</summary>
public record KnownInflow(string Folder, string Reference, HashSet<string> MessageIds, HashSet<string> Mentions, HashSet<string> Invoices)
{
    public void Add(MailMessage m)
    {
        MessageIds.Add(m.Id);
        Mentions.UnionWith(m.Mentions);
    }
}

public record Letter(LetterKind Kind, DateTime Date, MailMessage Message)
{
    public string Title => $"{Date:dd.MM.yyyy HH:mm}   " + Kind switch { LetterKind.Sent => L.T("Ваше письмо"), LetterKind.Statement => L.T("Выписка банка"), _ => L.T("Письмо банка") };
    public string Text => Mail.Visible(Message.Text);
    public List<MailFile> Files => Message.Files;
    /// <summary>Письмо без прихода: его папку может указать только пользователь.</summary>
    public bool CanAttach { get; init; }
}

public record InflowDetails(Inflow Inflow, string Summary, string Amount, List<DocumentFile> Incoming, List<DocumentFile> Outgoing, List<Letter> Letters)
{
    public List<Letter> Sent => Letters.Where(l => l.Kind == LetterKind.Sent).ToList();
    public Reply? Reply { get; init; }
    public BankNotice? Notice { get; init; }
    public string StateText => L.T(Inflow.State);

    public static InflowDetails Load(Inflow inflow)
    {
        var files = inflow.Documents();
        var (parts, amount) = (new List<string> { inflow.Company }, "");
        var notice = files.Select(TryReadNotice).FirstOrDefault(n => n != null && n.InvoiceNumber == inflow.Number);
        if (notice != null)
        {
            amount = notice.AmountText;
            parts.Add(L.F($"письмо банка от {notice.NoticeDate:dd.MM.yyyy}"));
        }
        var letters = Archive.Letters(inflow.Folder).Select(Archive.ReadLetter).OfType<Letter>().OrderBy(l => l.Date).ToList();
        var documents = files.ToLookup(Archive.IsIncoming, f => new DocumentFile(f));
        return new(inflow, string.Join("   /   ", parts.Where(p => p != "")), amount, [.. documents[true]], [.. documents[false]], letters) { Notice = notice };
    }

    static BankNotice? TryReadNotice(string path)
    {
        if (!Path.GetFileName(path).StartsWith("Obave", StringComparison.OrdinalIgnoreCase)) return null;
        try { return BankNotice.Read(File.ReadAllBytes(path), allowFilled: true); }
        catch (Exception) { return null; } // сумма только справочная: битый файл не должен скрывать остальные
    }
}

public record DocumentFile(string FullPath)
{
    public string Name => Path.GetFileName(FullPath);
}

/// <summary>Узел меню: месяц, заказчик, приход или новое письмо.</summary>
public class ArchiveNode(string title, List<ArchiveNode> children, List<Inflow> inflows, List<NewLetter>? letters = null, string state = "", List<Letter>? others = null) : INotifyPropertyChanged
{
    bool isSelected, isExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; } = title;
    public List<ArchiveNode> Children { get; } = children;
    public List<Inflow> Inflows { get; } = inflows;
    public List<NewLetter> NewLetters { get; } = letters ?? [];
    public string State { get; } = L.T(state);
    /// <summary>Название на языке окна; Title остаётся ключом.</summary>
    public string Caption => L.T(Title);
    public List<Letter> Others { get; } = others ?? [];
    public bool IsLeaf => Children.Count == 0;
    /// <summary>Состояние прихода без перевода: по нему выбирается значок.</summary>
    public string Status => !IsLeaf ? "" : Others.Count > 0 ? Archive.OthersTitle : NewLetters.Count > 0 ? Archive.ToSend : Inflows[0].State;
    public bool IsSelected { get => isSelected; set { isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    public bool IsExpanded { get => isExpanded; set { isExpanded = value; PropertyChanged?.Invoke(this, new(nameof(IsExpanded))); } }
}

public static class Archive
{
    public const string Incoming = "From bank", Outgoing = "To bank", Statements = "Statements", Personal = "Personal account";
    const string OldIncoming = "Из банка", OldOutgoing = "В банк", OldStatements = "Выписки", OldPersonal = "Личный счёт";
    public const string ToSend = "Ждёт отправки", Answered = "Банк ответил", Sent = "Отправлено", Credited = "Деньги зачислены";
    const string BankLetter = "письмо банка", StatementLetter = "выписка", SentLetter = "наше письмо";
    public const string ActionTitle = "Требуют действия", OthersTitle = "Письма без прихода";
    static readonly Lock Gate = new();

    /// <summary>Переименовывает папки с прежними русскими названиями; существующие файлы не заменяет.</summary>
    public static List<string> Migrate(IEnumerable<string> roots)
    {
        List<string> errors = [];
        void Rename(string parent, string old, string name)
        {
            var (from, to) = (Path.Combine(parent, old), Path.Combine(parent, name));
            try
            {
                if (!Directory.Exists(from)) return;
                if (!Directory.Exists(to))
                {
                    Directory.Move(from, to);
                    return;
                }
                foreach (var file in Directory.GetFiles(from))
                    if (!File.Exists(Path.Combine(to, Path.GetFileName(file)))) File.Move(file, Path.Combine(to, Path.GetFileName(file)));
                if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
                else errors.Add(L.F($"Не всё перенесено из папки {from}: такие файлы уже есть в {name}."));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add($"{from}: {e.Message}"); }
        }
        foreach (var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Rename(root, OldStatements, Statements);
            Rename(root, OldPersonal, Personal);
            foreach (var month in Directory.GetDirectories(root).Where(m => Regex.IsMatch(Path.GetFileName(m), @"^\d{4}-\d{2}(\D|$)")))
            {
                Rename(month, OldIncoming, Incoming);
                Rename(month, OldOutgoing, Outgoing);
            }
        }
        return errors;
    }

    /// <summary>Файлы прихода. В месяцах до появления подпапок всё лежит прямо в папке месяца.</summary>
    public static IEnumerable<string> Files(string folder) => new[] { folder, Path.Combine(folder, Incoming), Path.Combine(folder, Outgoing) }
        .Where(Directory.Exists).SelectMany(Directory.GetFiles);

    public static bool IsOriginal(string path) => path.EndsWith("empty.pdf", StringComparison.OrdinalIgnoreCase);

    public static bool IsLetter(string path) => path.EndsWith(".eml", StringComparison.OrdinalIgnoreCase);

    public static bool IsIncoming(string path) => Path.GetFileName(Path.GetDirectoryName(path)) == Incoming || IsOriginal(path);

    /// <summary>Старая папка остаётся плоской, иначе перезаполнение оставило бы в ней второй инвойс.</summary>
    public static string OutgoingFolder(string folder) =>
        Directory.Exists(folder) && Directory.GetFiles(folder).Any(f => ParseInvoice(Path.GetFileName(f)) != null) ? folder : Path.Combine(folder, Outgoing);

    public static List<(string Number, string Company)> Invoices(string folder) => Files(folder)
        .Where(f => !IsIncoming(f)).Select(f => ParseInvoice(Path.GetFileName(f))).OfType<(string, string)>().Distinct().ToList();

    public static List<string> Letters(string folder) => Files(folder).Where(IsLetter).OrderBy(Path.GetFileName).ToList();

    static LetterKind Kind(string path) => Path.GetFileName(Path.GetDirectoryName(path)) == Outgoing ? LetterKind.Sent
        : Path.GetFileName(path).Contains(StatementLetter) ? LetterKind.Statement : LetterKind.Bank;

    public static string State(string folder)
    {
        var kinds = Letters(folder).Select(Kind).ToList();
        if (kinds.Count == 0) return "";
        if (kinds[^1] == LetterKind.Bank) return kinds.Contains(LetterKind.Sent) ? Answered : ToSend;
        return kinds.Contains(LetterKind.Statement) ? Credited : Sent;
    }

    public static Letter? ReadLetter(string path)
    {
        try
        {
            var message = new MailMessage(MimeMessage.Load(new MemoryStream(File.ReadAllBytes(path))), Kind(path) == LetterKind.Sent);
            return new(Kind(path), message.Mime.Date.LocalDateTime, message);
        }
        catch (FormatException) { return null; } // повреждённое письмо не должно скрывать документы
    }

    static (string Id, List<string> Mentions) Links(string letter)
    {
        try
        {
            var headers = HeaderList.Load(letter);
            List<string> Ids(HeaderId id) => MimeUtils.EnumerateReferences(headers[id] ?? "").ToList();
            return (Ids(HeaderId.MessageId).FirstOrDefault() ?? "", [.. Ids(HeaderId.InReplyTo), .. Ids(HeaderId.References)]);
        }
        catch (FormatException) { return ("", []); }
    }

    public static IEnumerable<string> MessageIds(string folder) => Letters(folder).Select(l => Links(l).Id).Where(i => i != "");

    public static KnownInflow Known(string folder)
    {
        var reference = "";
        try { if (InvoiceCreator.Documents.FindOriginal(folder) is { } original) reference = BankNotice.Read(File.ReadAllBytes(original), true).Reference; }
        catch (Exception) { } // без номера платежа письма найдутся по переписке
        var links = Letters(folder).Select(Links).ToList();
        return new(folder, reference, links.Select(l => l.Id).Where(i => i != "").ToHashSet(), links.SelectMany(l => l.Mentions).ToHashSet(),
            Files(folder).Select(f => Path.GetFileName(f)).Where(f => ParseInvoice(f) != null).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Кладёт письмо в папку прихода, документы банка — рядом отдельными файлами. Повторный вызов ничего не меняет.</summary>
    public static void SaveLetter(string folder, MailMessage m, LetterKind kind)
    {
        lock (Gate)
        {
            if (m.Id != "" && MessageIds(folder).Contains(m.Id)) return;
            var target = Directory.CreateDirectory(Path.Combine(folder, kind == LetterKind.Sent ? Outgoing : Incoming)).FullName;
            if (kind != LetterKind.Sent)
                foreach (var file in m.Files.Where(f => f.IsPdf))
                {
                    var bytes = file.Bytes();
                    if (!Files(folder).Any(f => new FileInfo(f).Length == bytes.Length && File.ReadAllBytes(f).AsSpan().SequenceEqual(bytes)))
                        Write(target, string.Concat(file.Name.Split(Path.GetInvalidFileNameChars())), bytes);
                }
            WriteLetter(target, m, kind);
        }
    }

    /// <summary>Письмо пишется последним: по нему видно, что файлы уже сохранены.</summary>
    static void WriteLetter(string target, MailMessage m, LetterKind kind)
    {
        using var ms = new MemoryStream();
        m.Mime.WriteTo(ms);
        var name = kind switch { LetterKind.Sent => SentLetter, LetterKind.Statement => StatementLetter, _ => BankLetter };
        Write(target, $"{m.Mime.Date.LocalDateTime:yyyy-MM-dd HHmmss} - {name}.eml", ms.ToArray());
    }

    public static void SaveStatement(string folder, MailMessage m, IEnumerable<(string Name, byte[] Bytes)> files)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(folder);
            if (MessageIds(folder).Contains(m.Id)) return;
            foreach (var (name, bytes) in files)
                if (!File.Exists(Path.Combine(folder, name))) Write(folder, name, bytes);
            WriteLetter(folder, m, LetterKind.Statement);
        }
    }

    /// <summary>Новый файл под свободным именем: сначала целиком на диск, потом под настоящее имя.</summary>
    internal static void Write(string folder, string name, byte[] bytes)
    {
        var path = Path.Combine(folder, name);
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path);
    }

    public static (string Number, string Company)? ParseInvoice(string fileName)
    {
        var m = Regex.Match(fileName, @"^Invoice No\. (.+?) - (.+)\.pdf$", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    public static List<Inflow> Scan(IEnumerable<string> roots) => roots
        .Where(Directory.Exists).Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .SelectMany(Directory.GetDirectories).SelectMany(ReadFolder).ToList();

    static IEnumerable<Inflow> ReadFolder(string folder)
    {
        var name = Path.GetFileName(folder);
        if (!Regex.IsMatch(name, @"^\d{4}-\d{2}(\D|$)")
            || !DateOnly.TryParseExact(name[..7], "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
            return [];
        var invoices = Invoices(folder);
        return invoices.Count == 0
            ? [new(month, "", "", folder)]
            : invoices.Select(i => new Inflow(month, i.Company, i.Number, folder));
    }

    /// <summary>То, что ждёт пользователя: новые письма банка и незаконченные приходы.</summary>
    public static ArchiveNode? ActionNode(List<Inflow> inflows, List<NewLetter> letters)
    {
        var waiting = inflows.Where(i => i.NeedsAction).ToList();
        if (letters.Count + waiting.Count == 0) return null;
        return new(ActionTitle, [.. letters.Select(l => new ArchiveNode(l.Title, [], [], [l], L.T("Новое письмо банка"))),
            .. waiting.Select(i => new ArchiveNode($"{i.Title}, {i.Company}", [], [i], state: i.State))], waiting, letters) { IsExpanded = true };
    }

    public static List<ArchiveNode> BuildTree(IEnumerable<Inflow> inflows) => inflows
        .GroupBy(i => i.Month).OrderByDescending(g => g.Key)
        .Select(month => new ArchiveNode(MonthTitle(month.Key), month
            .GroupBy(i => i.Company, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key)
            .Select(company => new ArchiveNode(company.Key == "" ? L.T("Прочее") : company.Key, company
                .OrderBy(i => i.Number.Length).ThenBy(i => i.Number)
                .Select(i => new ArchiveNode(i.Title, [], [i], state: i.State)).ToList(), company.ToList()))
            .ToList(), month.ToList()))
        .ToList();

    public static string MonthTitle(DateOnly d)
    {
        var s = d.ToString("MMMM yyyy", L.Culture);
        return char.ToUpper(s[0]) + s[1..];
    }

    /// <summary>Копирует файлы в папку прихода; о замене существующих спрашивает.</summary>
    public static void AddDocuments(string folder, IEnumerable<string> files, Func<string, bool> confirmOverwrite)
    {
        Directory.CreateDirectory(folder);
        foreach (var file in files)
        {
            var target = Path.Combine(folder, Path.GetFileName(file));
            if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(target) && !confirmOverwrite(L.F($"«{Path.GetFileName(file)}» уже есть в этой папке. Заменить?"))) continue;
            File.Copy(file, target, true);
        }
    }
}
