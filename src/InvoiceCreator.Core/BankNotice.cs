using System.Globalization;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace InvoiceCreator;

public record BankNotice(
    decimal Amount, string Currency, DateOnly NoticeDate, string Payer,
    string? InvoiceNumber, DateOnly? InvoiceDate, decimal Commission, string Reference = "")
{
    public string AmountText => $"{Amount.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"))} {Currency}";

    public static BankNotice Read(byte[] pdf, bool allowFilled = false)
    {
        using var doc = PdfDocument.Open(pdf);
        return Parse(string.Join("\n", doc.GetPages().SelectMany(p => Lines(p.GetWords()))), allowFilled);
    }

    public static BankNotice Parse(string text, bool allowFilled = false)
    {
        if (!text.Contains("OBAVEŠTENJE O PRILIVU"))
            throw new UserException(L.T("Это не похоже на «Obaveštenje o prilivu» от банка."));
        if (!allowFilled && Regex.IsMatch(text, @"\d,\d{2} [A-Z]{3}\b")) // банк пишет EUR 1,234.56, заполненная таблица — 1234,56 EUR
            throw new UserException(L.T("Этот бланк уже заполнен. Выберите исходный файл от банка."));

        var amount = Regex.Match(text, @"^Iznos\s+([A-Z]{3})\s+([\d,]+\.\d{2})", RegexOptions.Multiline);
        var date = Regex.Match(text, @"Datum:\s*(\d{1,2}\.\s?\d{1,2}\.\s?\d{4})");
        if (!amount.Success || !date.Success)
            throw new UserException(L.T("Не удалось прочитать сумму или дату: банк мог изменить формат бланка."));

        var basis = Regex.Match(text, @"^Po osnovu\s+.*?INVOICE\s+(?:NO\.?\s*)?(\d\S*)(?:\s+DD\s+(\d{1,2}\.\d{1,2}\.\d{4}))?",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var payer = Regex.Match(text, @"^Nalogodavac\s+(.+)$", RegexOptions.Multiline);
        var commission = Regex.Match(text, @"^Ino provizija\s+[A-Z]{3}\s+([\d,]+\.\d{2})", RegexOptions.Multiline);

        return new BankNotice(
            Money(amount.Groups[2].Value), amount.Groups[1].Value, Date(date.Groups[1].Value),
            payer.Groups[1].Value.Trim(),
            basis.Success ? basis.Groups[1].Value : null,
            basis.Groups[2].Success ? Date(basis.Groups[2].Value) : null,
            commission.Success ? Money(commission.Groups[1].Value) : 0,
            Regex.Match(text, @"^Za predmet\s+(\S+)", RegexOptions.Multiline).Groups[1].Value);
    }

    internal static IEnumerable<string> Lines(IEnumerable<Word> words) => words
        .GroupBy(w => Math.Round(w.Letters[0].StartBaseLine.Y))
        .OrderByDescending(g => g.Key)
        .Select(g => string.Join(" ", g.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)));

    static decimal Money(string s) => decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);

    static DateOnly Date(string s) =>
        DateOnly.TryParseExact(s.Replace(" ", ""), "d.M.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw new UserException(L.F($"Неверная дата в файле банка: {s}"));
}

/// <summary>Ошибка, текст которой показывается пользователю как есть.</summary>
public class UserException(string message) : Exception(message);
