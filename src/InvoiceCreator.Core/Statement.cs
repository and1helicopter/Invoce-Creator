using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace InvoiceCreator;

public record BalancePoint(DateOnly Day, decimal Balance);

/// <summary>Движение по счёту. Сумма со знаком: приход больше нуля, расход меньше.</summary>
public record Operation(string Id, DateOnly Date, decimal Amount, string Counterparty, string Purpose, string Reference)
{
    /// <summary>Платёж, который банк вернул, и сам возврат: в обороты и Zenmoney не идут.</summary>
    public bool Returned { get; init; }

    /// <summary>Вид операции по словам банка; на суммы не влияет, только на значок и подпись.</summary>
    public OperationKind Kind =>
        Regex.IsMatch(Purpose, "PROTIVVREDNOST|OTKUP DEVIZA") ? OperationKind.Exchange
        : Counterparty.StartsWith("Poreska uprava", StringComparison.OrdinalIgnoreCase) ? OperationKind.Tax
        : Counterparty.StartsWith("PROVIZIJA", StringComparison.OrdinalIgnoreCase) ? OperationKind.Fee
        : Purpose.Contains("gotovin", StringComparison.OrdinalIgnoreCase) ? OperationKind.Cash
        : Amount > 0 ? OperationKind.Income : OperationKind.Transfer;
}

public enum OperationKind { Income, Transfer, Exchange, Tax, Fee, Cash }

/// <summary>Выписка банка за день или, если задано From, список операций за период: Statement.Read(File.ReadAllBytes("izvod.pdf")).</summary>
public record Statement(string Account, string Iban, string Currency, DateOnly Date, int Number, decimal Before, decimal After, List<Operation> Operations, DateOnly? From = null)
{
    const string Amount = @"-?[\d,]+\.\d{2}", Day = @"\d{2}\.\d{2}\.\d{4}";

    /// <summary>null, если PDF — не выписка. Если строки не сходятся с остатком, бросает ошибку: неверная сумма хуже, чем никакой.</summary>
    public static Statement? Read(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        var pages = doc.GetPages().Select(p => p.GetWords().Where(w => w.Letters.Count > 0).ToList()).ToList();
        var text = string.Join("\n", pages.SelectMany(BankNotice.Lines));
        var statement = text.Contains("PROMENU SREDSTAVA") ? ReadDinar(text, pages) : text.Contains("Novi saldo u valuti") ? ReadForeign(text)
            : text.Contains("adriaticbank") && ListAccount.IsMatch(text) ? ReadList(text, pages) : null;
        if (statement != null && statement.Before + statement.Operations.Sum(o => o.Amount) != statement.After)
            throw new UserException(L.F($"Выписка № {statement.Number} от {statement.Date:dd.MM.yyyy} не сошлась с остатком: банк мог изменить её вид."));
        return statement;
    }

    static readonly Regex ListAccount = new(@"^(\d{3}-\d{10,13}-\d{2}) ([A-Z]{3})\r?$", RegexOptions.Multiline);

    /// <summary>«Список транзакций по счёту» из интернет-банка: без остатков, а русские подписи в PDF читаются мусором.</summary>
    static Statement ReadList(string text, List<List<Word>> pages)
    {
        var account = ListAccount.Match(text);
        var period = Regex.Match(text, $"({Day}).*?({Day})");
        if (!period.Success) throw Unreadable();
        var rows = pages.SelectMany(ListRows).ToList();
        // Статус не прочитать, но можно заметить, что он не у всех один: невыполненные операции исказили бы остаток.
        if (rows.Select(r => r.Status).Distinct().Count() > 1)
            throw new UserException(L.T("В списке операции с разными статусами. Скачайте его с отбором только по выполненным."));
        var operations = rows.Select(r => r.Operation).ToList();
        return new(account.Groups[1].Value, "", account.Groups[2].Value, ParseDate(period.Groups[2].Value), 0,
            0, operations.Sum(o => o.Amount), operations, ParseDate(period.Groups[1].Value));
    }

    /// <summary>Строку задаёт дата слева; остальные слова относятся к ближайшей по высоте, столбец определяет отступ.</summary>
    static IEnumerable<(Operation Operation, string Status)> ListRows(List<Word> page)
    {
        static double X(Word w) => w.BoundingBox.Left;
        static double Y(Word w) => w.Letters[0].StartBaseLine.Y;
        var dates = page.Where(w => X(w) < 80 && Regex.IsMatch(w.Text, $"^{Day}$")).OrderByDescending(Y).ToList();
        // shortcut: многострочное описание должно стоять по центру строки; иначе нужны линии таблицы.
        var rows = page.Where(_ => dates.Count > 0).GroupBy(w => dates.MinBy(d => Math.Abs(Y(d) - Y(w)))!)
            .ToDictionary(g => g.Key, g => g.Where(w => Math.Abs(Y(g.Key) - Y(w)) < 12).ToList());
        // Каждая сумма в динарах — это операция: строка без даты не должна молча пропасть.
        if (page.Count(w => X(w) is > 460 and < 500 && Regex.IsMatch(w.Text, "^[A-Z]{3}$")) != dates.Count) throw Unreadable();
        foreach (var date in dates)
        {
            string Column(double from, double to) => string.Join(" ", rows[date].Where(w => X(w) >= from && X(w) < to)
                .OrderByDescending(w => Math.Round(Y(w))).ThenBy(X).Select(w => w.Text));
            var sum = Regex.Replace(Column(360, 460), @"\s", "");
            if (!Regex.IsMatch(sum, @"^[-+−]?\d[\d.]*,\d{2}$")) throw Unreadable();
            var amount = Money(sum.Replace('−', '-').Replace(".", "").Replace(',', '.'));
            yield return (new("", ParseDate(date.Text), amount, Column(85, 195), Column(195, 322), ""), Column(322, 362));
        }
    }

    static Statement ReadForeign(string text)
    {
        var body = text[..text.IndexOf("Novi saldo u valuti", StringComparison.Ordinal)];
        var rows = Regex.Matches(body, $@"^\d+ (\d+) / ref: (\S+) ({Day})(?: {Day})? {Amount} {Amount}\n.*? ({Amount}) ({Amount})\n((?:(?!\d+ \d+ / ref:|[Pp]romet).*\n)*)", RegexOptions.Multiline);
        return new(Find(text, @"^Broj računa: (\S+)"), Find(text, @"^IBAN: (\S+)"), Find(text, @"^Valuta: \d+ ([A-Z]{3})"), ParseDate(Find(text, $"^Datum izrade izvoda: ({Day})")),
            int.Parse(Find(text, @"^Broj izvoda: (\d+)")), Money(Find(text, $"^Prethodni saldo u valuti ({Amount})")), Money(Find(text, $"^Novi saldo u valuti ({Amount})")),
            rows.Select(r =>
            {
                // Банк пишет одной строкой: плательщик / получатель / код / назначение / сумма.
                var parts = r.Groups[6].Value.Replace('\n', ' ').Split('/').Select(p => Regex.Replace(p.Trim(), @"^[A-Z]{2}\d{13,32} ", "")).Where(p => p != "" && !Regex.IsMatch(p, @"^[\d.,]+$")).ToList();
                var owner = Regex.Match(text, @"^Broj izvoda: .*\n(.+)", RegexOptions.Multiline).Groups[1].Value.Trim();
                parts.RemoveAll(p => p == owner);
                return new Operation(r.Groups[1].Value, ParseDate(r.Groups[3].Value), Money(r.Groups[5].Value) - Money(r.Groups[4].Value),
                    parts.FirstOrDefault() ?? "", string.Join(", ", parts.Skip(1)), r.Groups[2].Value);
            }).ToList());
    }

    static Statement ReadDinar(string text, List<List<Word>> pages)
    {
        var totals = Regex.Match(text, $@"^({Amount}) {Amount} {Amount} ({Amount}) \d+ \d+$", RegexOptions.Multiline);
        if (!totals.Success) throw Unreadable();
        return new(Find(text, @"\b(\d{3}-\d{10,13}-\d{2})\b"), "", "RSD", ParseDate(Find(text, $"DANA ({Day})")), int.Parse(Find(text, @"IZVOD BR\. (\d+)")),
            Money(totals.Groups[1].Value), Money(totals.Groups[2].Value), pages.SelectMany(DinarRows).ToList());
    }

    /// <summary>Строки таблицы без линий: каждое слово относится к ближайшему по высоте номеру строки, столбец определяет отступ слева.</summary>
    static IEnumerable<Operation> DinarRows(List<Word> page)
    {
        static double X(Word w) => w.BoundingBox.Left;
        static double Y(Word w) => w.Letters[0].StartBaseLine.Y;
        var top = page.Where(w => w.Text is "zaduženje" or "odobrenje" && X(w) < 420).Select(Y).DefaultIfEmpty(double.MaxValue).Min();
        var bottom = page.Where(w => w.Text == "Ukupno" && X(w) < 40).Select(Y).DefaultIfEmpty(50).Max();
        var body = page.Where(w => Y(w) < top && Y(w) > bottom).ToList();
        var numbers = body.Where(w => X(w) < 52 && w.Text.All(char.IsDigit)).ToList();
        foreach (var row in body.Where(_ => numbers.Count > 0).GroupBy(w => numbers.MinBy(n => Math.Abs(Y(n) - Y(w)))!).OrderByDescending(g => Y(g.Key)))
        {
            string Column(double from, double to, Func<Word, bool>? only = null) => string.Join(" ", row.Where(w => X(w) >= from && X(w) < to && only?.Invoke(w) != false)
                .OrderByDescending(w => Math.Round(Y(w))).ThenBy(X).Select(w => w.Text));
            // Под суммой расхода в том же столбце стоит справочная «Obr. naknada»: банк списывает её отдельной строкой.
            var fee = row.Where(w => w.Text == "Obr.").Select(Y).DefaultIfEmpty(0).Max() + 2;
            decimal Sum(double from, double to, double above = 0) => Column(from, to, w => Regex.IsMatch(w.Text, $"^{Amount}$") && Y(w) > above) is { Length: > 0 } sum ? Money(sum) : 0;
            var party = Column(54, 222, w => !Regex.IsMatch(w.Text, @"^\d{3}-\d+-\d{2}$"));
            yield return new(Column(738, 900), ParseDate(Regex.Match(Column(222, 300), Day).Value), Sum(373, 434) - Sum(300, 373, fee),
                party.Split(',')[0].Trim(), Regex.Replace(Column(450, 622), @"^\[\w+\]", ""), Column(622, 738));
        }
    }

    static string Find(string text, string pattern) => Regex.Match(text, pattern, RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : throw Unreadable();

    static UserException Unreadable() => new(L.T("Не удалось прочитать выписку: банк мог изменить её вид."));

    static decimal Money(string s) => decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : throw Unreadable();

    static DateOnly ParseDate(string s) => DateOnly.TryParseExact(s, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw Unreadable();
}

/// <summary>Счёт, собранный из выписок по порядку.</summary>
public record BankAccount(List<(Statement Statement, string Path)> Statements)
{
    public string Bank { get; init; } = "";
    /// <summary>Личный счёт собран из списков операций, а не из выписок.</summary>
    public bool Personal { get; init; }
    public string TypeText => Personal ? L.T("Личный") : L.T("Бизнес");

    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public Statement Last => Statements[^1].Statement;
    public string BalanceText => $"{Last.After.ToString("N2", Ru)} {Last.Currency}";
    /// <summary>Номер для платежей. В валютной выписке банк печатает внутренний номер, а настоящий стоит внутри IBAN.</summary>
    public string Number => Regex.Match(Last.Iban, @"^RS\d\d(\d{3})(\d{13})(\d{2})$") is { Success: true } m ? $"{m.Groups[1]}-{m.Groups[2]}-{m.Groups[3]}" : Last.Account;
    public string Info => (Last.Iban == "" ? Number : $"{Number}\nIBAN {Last.Iban}") + "\n" + (Personal
        ? L.F($"Личный счёт, операции по {Last.Date:dd.MM.yyyy}. Остаток посчитан с нуля по загруженным выпискам.")
        : L.F($"На {Last.Date:dd.MM.yyyy}, выписка № {Last.Number}"));
    /// <summary>Остаток прошлой выписки не равен началу следующей: между ними чего-то не хватает.</summary>
    public string Gaps => string.Join("\n", Statements.Zip(Statements.Skip(1)).Where(p => p.First.Statement.After != p.Second.Statement.Before)
        .Select(p => (From: p.First.Statement.Date, To: p.Second.Statement.Date)).Concat(Missing)
        .Select(p => L.F($"Не хватает выписок между {p.From:dd.MM.yyyy} и {p.To:dd.MM.yyyy}.")));

    /// <summary>Дни, не покрытые ни одним списком операций.</summary>
    public List<(DateOnly From, DateOnly To)> Missing { get; init; } = [];

    /// <summary>Списки за пересекающиеся периоды складываются без повторов: одинаковых операций столько, сколько в самом полном списке.</summary>
    public static BankAccount FromLists(List<(Statement Statement, string Path)> lists)
    {
        lists = lists.OrderBy(l => l.Statement.From).ThenBy(l => l.Statement.Date).ToList();
        List<(Operation Operation, string Path)> all = [];
        List<(DateOnly, DateOnly)> missing = [];
        var covered = lists[0].Statement.Date;
        foreach (var (list, path) in lists)
        {
            if (list.From > covered.AddDays(1)) missing.Add((covered, list.From.Value));
            if (list.Date > covered) covered = list.Date;
            foreach (var same in list.Operations.GroupBy(o => o with { Id = "" }))
                for (var n = all.Count(a => a.Operation with { Id = "" } == same.Key); n < same.Count(); n++)
                    all.Add((same.Key with { Id = $"{list.Account}-{same.Key.Date:yyyyMMdd}-{same.Key.Amount.ToString(CultureInfo.InvariantCulture)}-{all.Count}" }, path));
        }
        var last = lists.MaxBy(l => l.Statement.Date);
        var balance = 0m;
        List<(Statement, string)> days = [];
        foreach (var day in all.GroupBy(a => (a.Operation.Date, a.Path)).OrderBy(g => g.Key.Date))
        {
            var sum = day.Sum(a => a.Operation.Amount);
            days.Add((last.Statement with { Date = day.Key.Date, Before = balance, After = balance += sum, Operations = day.Select(a => a.Operation).ToList() }, day.Key.Path));
        }
        days.Add((last.Statement with { Before = balance, After = balance, Operations = [] }, last.Path));
        return new(days) { Personal = true, Missing = missing };
    }

    /// <summary>Начало периода в месяцах от последней выписки; null — с самого начала.</summary>
    public DateOnly Start(int? months)
    {
        var first = Statements[0].Statement.Operations.Select(o => o.Date).Append(Statements[0].Statement.Date.AddDays(-1)).Min();
        return months is { } m && Last.Date.AddMonths(-m) is var start && start > first ? start : first;
    }

    /// <summary>Остаток на конец каждого дня: между выписками он не меняется.</summary>
    public List<BalancePoint> Balances(DateOnly from)
    {
        List<BalancePoint> points = [];
        var (next, balance) = (0, Statements[0].Statement.Before);
        for (var day = from; day <= Last.Date; day = day.AddDays(1))
        {
            for (; next < Statements.Count && Statements[next].Statement.Date <= day; next++) balance = Statements[next].Statement.After;
            points.Add(new(day, balance));
        }
        return points;
    }

    public List<AccountDay> History(DateOnly from) => Statements.SelectMany(s => s.Statement.Operations.Select(o => new AccountRow(o, s.Path)))
        .Where(r => r.Operation.Date >= from).GroupBy(r => r.Operation.Date).OrderByDescending(g => g.Key)
        .Select(g => new AccountDay(g.Key.ToString("d MMMM yyyy", L.Culture), g.Reverse().ToList())).ToList();

    public string Turnover(DateOnly from, int sign)
    {
        var sum = Statements.SelectMany(s => s.Statement.Operations).Where(o => !o.Returned && o.Date >= from && Math.Sign(o.Amount) == sign).Sum(o => o.Amount);
        return $"{Math.Abs(sum).ToString("N2", Ru)} {Last.Currency}";
    }
}

public record AccountDay(string Title, List<AccountRow> Rows);

public record AccountRow(Operation Operation, string Path)
{
    public OperationKind Kind => Operation.Kind;
    public string KindText => Operation.Returned ? L.T("Возвращено") : Kind switch
    {
        OperationKind.Income => L.T("Поступление"),
        OperationKind.Exchange => L.T("Обмен валюты"),
        OperationKind.Tax => L.T("Налоги и взносы"),
        OperationKind.Fee => L.T("Комиссия банка"),
        OperationKind.Cash => L.T("Наличные"),
        _ => L.T("Перевод"),
    };
    public string Amount => Operation.Amount.ToString("+#,##0.00;−#,##0.00", CultureInfo.GetCultureInfo("ru-RU"));
    public bool IsIncome => Operation.Amount > 0;
}

/// <summary>Выписки на диске: свои в папке «Выписки», а подтвердившие приход лежат в папках приходов.</summary>
public static class Accounts
{
    /// <summary>Сумма всех счетов в одной валюте. Курс — динары за единицу.</summary>
    public static decimal Total(IEnumerable<BankAccount> accounts, string currency, Func<string, decimal> rate) =>
        Math.Round(accounts.Sum(a => a.Last.Currency == currency ? a.Last.After : a.Last.After * rate(a.Last.Currency) / rate(currency)), 2, MidpointRounding.AwayFromZero);

    static readonly ConcurrentDictionary<(string, DateTime), Statement?> Read = new();

    public static string Folder(string root) => Path.Combine(root, Archive.Statements);

    /// <summary>Сохраняет выписки из письма. false — в письме нет ни одной понятной выписки.</summary>
    public static bool Save(string root, MailMessage m)
    {
        var found = m.Files.Where(f => f.IsPdf).Select(f => (Bytes: f.Bytes(), Statement: TryRead(f.Bytes()))).Where(f => f.Statement != null).ToList();
        if (found.Count == 0 || m.Id == "") return false;
        Archive.SaveStatement(Folder(root), m, found.Select(f =>
            ($"{f.Statement!.Date:yyyy-MM-dd} - {f.Statement.Currency} {f.Statement.Account} - {f.Statement.Number}.pdf", f.Bytes)));
        return true;
    }

    static Statement? TryRead(byte[] pdf)
    {
        try { return Statement.Read(pdf); }
        catch (Exception) { return null; } // непонятная выписка останется в списке писем без прихода
    }

    /// <summary>Копирует выписку личного счёта в его папку. Уже загруженная второй раз не пишется.</summary>
    public static void Import(string folder, byte[] pdf, Statement list)
    {
        Directory.CreateDirectory(folder);
        if (Directory.GetFiles(folder, "*.pdf").Any(f => File.ReadAllBytes(f).AsSpan().SequenceEqual(pdf))) return;
        Archive.Write(folder, $"{list.From:yyyy-MM-dd} - {list.Date:yyyy-MM-dd} - {list.Currency} {list.Account}.pdf", pdf);
    }

    public static (List<BankAccount> Accounts, List<string> Errors) Load(IEnumerable<string> roots, IEnumerable<string>? personal = null)
    {
        List<(Statement, string)> found = [];
        List<string> errors = [];
        var folders = roots.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(root => Archive.Scan([root]).Select(i => Path.Combine(i.Folder, Archive.Incoming)).Append(Folder(root)))
            .Concat((personal ?? []).Select(Path.GetFullPath)).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var file in folders.Where(Directory.Exists).SelectMany(f => Directory.GetFiles(f, "*.pdf")))
                try
                {
                    if (Read.GetOrAdd((file, File.GetLastWriteTimeUtc(file)), _ => Statement.Read(File.ReadAllBytes(file))) is { } statement) found.Add((statement, file));
                }
                catch (Exception e) { errors.Add($"{Path.GetFileName(file)}: {e.Message}"); }
        // Если по счёту есть настоящие выписки, списки операций не нужны: у выписок есть остаток.
        var accounts = found.GroupBy(s => s.Item1.Account).Select(g => g.Any(s => s.Item1.From == null)
                ? new BankAccount(g.Where(s => s.Item1.From == null).DistinctBy(s => (s.Item1.Date, s.Item1.Number)).OrderBy(s => s.Item1.Date).ThenBy(s => s.Item1.Number).ToList())
                : BankAccount.FromLists(g.ToList()))
            .OrderBy(a => a.Personal).ThenBy(a => a.Last.Currency).ToList();
        accounts.ForEach(MarkReturns);
        return (accounts, errors);
    }

    /// <summary>Возврат (povraćaj) гасит расход на ту же сумму не более чем двухнедельной давности.</summary>
    static void MarkReturns(BankAccount account)
    {
        var all = account.Statements.SelectMany(s => s.Statement.Operations).ToList();
        HashSet<Operation> returned = new(ReferenceEqualityComparer.Instance);
        foreach (var back in all.Where(o => o.Amount > 0 && Regex.IsMatch(o.Purpose, "povra[cć]aj", RegexOptions.IgnoreCase)).OrderBy(o => o.Date))
            if (all.Where(o => o.Amount == -back.Amount && o.Date <= back.Date && o.Date >= back.Date.AddDays(-14) && !returned.Contains(o))
                .MaxBy(o => o.Date) is { } sent)
            {
                returned.Add(sent);
                returned.Add(back);
            }
        if (returned.Count == 0) return;
        // Новые записи: прочитанные выписки лежат в кэше, менять их нельзя.
        for (var i = 0; i < account.Statements.Count; i++)
        {
            var (statement, path) = account.Statements[i];
            account.Statements[i] = (statement with { Operations = statement.Operations.Select(o => returned.Contains(o) ? o with { Returned = true } : o).ToList() }, path);
        }
    }
}
