using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InvoiceCreator;

/// <summary>Счета и операции в том виде, в каком их возвращает плагин Zenmoney (ZenPlugins, src/types/zenmoney.ts).</summary>
public static class Zenmoney
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Export(List<BankAccount> accounts)
    {
        var transactions = Moves(accounts).Select(m => Transaction(m[0].Operation.Date, m.Length > 1 ? null : m[0].Operation.Counterparty,
            m[0].Operation.Purpose, m)).ToList();
        return JsonSerializer.Serialize(new
        {
            version = 1,
            accounts = accounts.Select(a => new { id = a.Last.Account, type = "checking", title = Title(a), instrument = a.Last.Currency, syncIds = new[] { a.Last.Iban != "" ? a.Last.Iban : a.Number }, balance = a.Last.After }),
            transactions,
        }, Options);
    }

    /// <summary>Движения по всем счетам; две стороны одного перевода собраны вместе, расход первым.</summary>
    internal static List<(Statement Account, Operation Operation)[]> Moves(List<BankAccount> accounts, ICollection<string>? apart = null)
    {
        var all = accounts.SelectMany(a => a.Statements.SelectMany(s => s.Statement.Operations).Where(o => !o.Returned).Select(o => (Account: a.Last, Operation: o))).ToList();
        List<(Statement, Operation)[]> moves = [];
        HashSet<Operation> paired = new(ReferenceEqualityComparer.Instance);
        // Продажа валюты видна в двух выписках; для Zenmoney это один перевод между своими счетами.
        foreach (var income in all.Where(o => o.Operation.Amount > 0))
            if (Regex.Match(income.Operation.Purpose, @"PROTIVVREDNOST ZA: ([A-Z]{3}) ([\d.]+)") is { Success: true } m
                && decimal.TryParse(m.Groups[2].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var sold)
                && all.FirstOrDefault(o => o.Account.Currency == m.Groups[1].Value && o.Operation.Date == income.Operation.Date && o.Operation.Amount == -sold && !paired.Contains(o.Operation)) is { Operation: not null } outcome)
            {
                paired.Add(income.Operation);
                paired.Add(outcome.Operation);
                moves.Add([outcome, income]);
            }
        // Наличные, снятые с бизнес-счёта и тут же внесённые на личный, — тоже перевод.
        var personal = accounts.Where(a => a.Personal).Select(a => a.Last.Account).ToHashSet();
        foreach (var taken in all.Where(o => IsWithdrawal(o.Operation) && !personal.Contains(o.Account.Account)).OrderBy(o => o.Operation.Date))
        {
            if (apart?.Contains(PairKey(taken.Account, taken.Operation)) == true) continue;
            var put = all.Where(o => personal.Contains(o.Account.Account) && o.Account.Currency == taken.Account.Currency && o.Operation.Amount == -taken.Operation.Amount
                    && o.Operation.Purpose.Contains("Uplata na tekuci", StringComparison.OrdinalIgnoreCase) && !paired.Contains(o.Operation)
                    && o.Operation.Date >= taken.Operation.Date && o.Operation.Date <= taken.Operation.Date.AddDays(3))
                .OrderBy(o => o.Operation.Date).FirstOrDefault();
            if (put.Operation == null) continue;
            paired.Add(taken.Operation);
            paired.Add(put.Operation);
            moves.Add([taken, put]);
        }
        moves.AddRange(all.Where(o => !paired.Contains(o.Operation)).Select(o => new[] { o }));
        return moves;
    }

    internal static bool IsWithdrawal(Operation o) => o.Amount < 0 && o.Kind == OperationKind.Cash;

    /// <summary>Чем запоминается пара «снятие — внесение», разъединённая владельцем.</summary>
    internal static string PairKey(Statement account, Operation o) =>
        string.Create(CultureInfo.InvariantCulture, $"{account.Account}|{o.Date:yyyy-MM-dd}|{o.Amount:0.00}");

    /// <summary>Название счёта: таким его надо создать в Zenmoney, по нему импорт находит счёт.</summary>
    public static string Title(BankAccount a) => $"{a.Last.Currency} {a.Number}";

    /// <summary>Остаток перед первой выгружаемой операцией.</summary>
    public static decimal Opening(BankAccount a, DateOnly from) =>
        a.Statements[0].Statement.Before + a.Statements.SelectMany(s => s.Statement.Operations).Where(o => o.Date < from).Sum(o => o.Amount);

    /// <summary>CSV для импорта на zenmoney.ru, без заголовка: дата; категория; получатель; комментарий; счёт; расход; счёт-получатель; доход.</summary>
    public static string Csv(List<BankAccount> accounts, DateOnly from, ICollection<string>? apart = null)
    {
        static string Text(string s) => Regex.Replace(s, @"[;""\s]+", " ").Trim();
        static string Sum(decimal d) => Math.Abs(d).ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');
        var titles = accounts.ToDictionary(a => a.Last.Account, Title);
        var rows = Moves(accounts, apart).Where(m => m[0].Operation.Date >= from && m[0].Operation.Amount != 0).OrderBy(m => m[0].Operation.Date).Select(m =>
        {
            var (first, last) = (m[0], m[^1]);
            var (spent, received) = (first.Operation.Amount < 0, last.Operation.Amount > 0);
            return string.Join(";", first.Operation.Date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), "",
                m.Length > 1 ? "" : Text(first.Operation.Counterparty), Text(first.Operation.Purpose),
                spent ? titles[first.Account.Account] : "", spent ? Sum(first.Operation.Amount) : "",
                received ? titles[last.Account.Account] : "", received ? Sum(last.Operation.Amount) : "");
        });
        return string.Concat(rows.Select(r => r + "\r\n"));
    }

    static object Transaction(DateOnly date, string? party, string comment, params (Statement Account, Operation Operation)[] sides) => new
    {
        hold = false,
        date = date.ToString("yyyy-MM-dd"),
        movements = sides.Select(s => new { id = s.Operation.Id, account = new { id = s.Account.Account }, invoice = (object?)null, sum = s.Operation.Amount, fee = 0 }),
        merchant = string.IsNullOrEmpty(party) ? null : new { fullTitle = party, mcc = (int?)null, location = (object?)null },
        comment = comment == "" ? null : comment,
    };

    /// <summary>Файл переписывается, только если данные изменились: иначе копии обновлялись бы при каждой проверке почты.</summary>
    public static void Save(string folder, List<BankAccount> accounts)
    {
        if (accounts.Count == 0) return;
        var path = Path.Combine(Directory.CreateDirectory(folder).FullName, "zenmoney.json");
        var json = Export(accounts);
        if (!File.Exists(path) || File.ReadAllText(path) != json) File.WriteAllText(path, json);
    }
}
