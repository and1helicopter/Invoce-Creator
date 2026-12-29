using System.IO;
using System.Text.Json;
using PdfSharp.Drawing;

namespace InvoiceCreator.Tests;

/// <summary>Выписки рисуются здесь же, по расположению слов в настоящих: сами выписки в репозиторий не кладём.</summary>
public class StatementTests
{
    const string Dinar = "100-0000000000001-11", Euro = "00-000-0000001.0";

    /// <summary>Каждая строка — «высота отступ:текст отступ:текст», страницы разделяет ---.</summary>
    static string Pdf(string folder, string name, string layout)
    {
        // Шрифты Windows включает приложение, а тест рисует раньше него.
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Documents).TypeHandle);
        using var pdf = new PdfSharp.Pdf.PdfDocument();
        foreach (var lines in layout.Split("---"))
        {
            var page = pdf.AddPage();
            (page.Width, page.Height) = (XUnit.FromPoint(842), XUnit.FromPoint(842));
            using var g = XGraphics.FromPdfPage(page);
            foreach (var line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split('|');
                for (var i = 1; i + 1 < parts.Length; i += 2)
                    g.DrawString(parts[i + 1], new XFont("Arial", 7), XBrushes.Black, double.Parse(parts[i]), 842 - double.Parse(parts[0]));
            }
        }
        var path = Path.Combine(Directory.CreateDirectory(folder).FullName, name);
        pdf.Save(path);
        return path;
    }

    static string Row(int y, int n, string party, string? debit, string? credit, string purpose, string id) => $"""
        {y + 19}|231|0000 FILIJALA
        {y + 9}|56|{party},{(debit == null ? "" : $"|330|{debit}")}
        {y}|{(n < 10 ? 38 : 36)}|{n}|56|ULICA 1,, GRAD|300|Obr. naknada:{(credit == null ? "" : $"|387|{credit}")}|436|253|459|{purpose}|627|[97]123|744|{id}
        {y - 7}|235|09.12.2026
        {y - 8}|342|40.00
        {y - 9}|56|200-0000000000002-22
        {y - 17}|235|10.12.2026
        """;

    internal static string DinarPdf(string folder, string after = "1,500.00") => Pdf(folder, "rsd.pdf", $"""
        558|388|IZVOD BR. 1
        546|279|ZA PROMENU SREDSTAVA NA RAČUNU DANA 09.12.2026
        516|28|PETAR PR|690|{Dinar}
        435|140|duguje|220|potražuje|388|zaduženje|473|odobrenje
        414|65|1,000.00|145|11,500.00|230|12,000.00|320|{after}|405|2|493|1
        288|112|broj računa|308|zaduženje|376|odobrenje
        {Row(251, 1, "Poreska uprava", "11,000.00", null, "Porez za odobrenje", "id1")}
        {Row(201, 2, "Banka A.D.", null, "12,000.00", "DIN. PROTIVVREDNOST ZA: EUR 100", "id2")}
        44|56|Izvod broj 1
        ---
        {Row(540, 10, "PROVIZIJA", "500.00", null, "[AutoProv]Obracun provizije", "id3")}
        494|31|Ukupno za račun {Dinar}
        489|218|Ukupno dinara|314|11,500.00|382|12,000.00
        """);

    internal static string EuroPdf(string folder, int number, string date, string before, string after, string rows) => Pdf(folder, $"eur{number}.pdf", $"""
        760|25|IZVOD RAČUNA
        749|25|Broj izvoda:|188|00{number}/ 2026
        745|337|PETAR PR
        737|25|Datum izrade izvoda:|183|{date}
        714|25|IBAN:|123|RS35000000000000000011
        703|25|Broj računa:|158|{Euro}
        679|25|Valuta:|189|978 EUR
        610|291|Prethodni saldo u valuti|532|{before}
        {rows}
        503|326|promet|453|1.00
        484|286|Novi saldo u valuti|532|{after}
        """);

    internal static string EuroSale(string folder) => EuroPdf(folder, 1, "09.12.2026", "0.00", "4,000.00", """
        580|25|1|53|0746 / ref: 2022|291|09.12.2026|359|09.12.2026|456|12,000.00|548|0.00
        571|53|66/77-opšti devizni nalog|464|100.00|548|0.00
        561|53|PETAR PR / PETAR PR /
        552|53|Banka A.D.
        542|53|/ OTKUP DEVIZA PO KURSU 120
        533|25|2|53|0743 / ref: 0743-1/AK|291|08.12.2026|359|07.12.2026|480|0.00|524|492,000.00
        524|53|60-nalog za naplatu|480|0.00|532|4,100.00
        515|53|/CY38116015070002140090002598 KUPAC LIMITED / PETAR
        510|53|PR / 302 / / 0 / Usluge / 4100 / /
        """);

    [Fact]
    public void Statements_become_accounts_and_zenmoney_file()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var folder = Accounts.Folder(root);
        var dinar = Statement.Read(File.ReadAllBytes(DinarPdf(folder)))!;
        Assert.Equal((Dinar, "RSD", 1, 1000m, 1500m), (dinar.Account, dinar.Currency, dinar.Number, dinar.Before, dinar.After));
        Assert.Equal([new("id1", new(2026, 12, 9), -11000, "Poreska uprava", "Porez za odobrenje", "[97]123"),
            new("id2", new(2026, 12, 9), 12000, "Banka A.D.", "DIN. PROTIVVREDNOST ZA: EUR 100", "[97]123"),
            new("id3", new(2026, 12, 9), -500, "PROVIZIJA", "Obracun provizije", "[97]123")], dinar.Operations);

        var euro = Statement.Read(File.ReadAllBytes(EuroSale(folder)))!;
        Assert.Equal((Euro, "RS35000000000000000011", "EUR", 4000m), (euro.Account, euro.Iban, euro.Currency, euro.After));
        Assert.Equal([new("0746", new(2026, 12, 9), -100, "Banka A.D.", "OTKUP DEVIZA PO KURSU 120", "2022"),
            new("0743", new(2026, 12, 8), 4100, "KUPAC LIMITED", "Usluge", "0743-1/AK")], euro.Operations);

        // Такая же выписка в папке прихода не должна удвоить движения.
        File.Copy(Path.Combine(folder, "eur1.pdf"), Path.Combine(Directory.CreateDirectory(Path.Combine(root, "2026-12", Archive.Incoming)).FullName, "copy.pdf"));
        var (accounts, errors) = Accounts.Load([root]);
        Assert.Empty(errors);
        Assert.Equal([4000m, 1500m], accounts.Select(a => a.Last.After));
        Assert.All(accounts, a => Assert.Equal("", a.Gaps));
        var from = accounts[0].Start(null);
        Assert.Equal((new DateOnly(2026, 12, 8), from), (from, accounts[0].Start(3)));
        Assert.Equal([new(from, 0), new(new(2026, 12, 9), 4000)], accounts[0].Balances(from));
        Assert.Equal([OperationKind.Exchange, OperationKind.Income], accounts[0].History(from).SelectMany(d => d.Rows).Select(r => r.Kind));
        Assert.Equal([OperationKind.Fee, OperationKind.Exchange, OperationKind.Tax], accounts[1].History(accounts[1].Start(null)).Single().Rows.Select(r => r.Kind));
        Assert.Equal(("4 100,00 EUR", "100,00 EUR"), (accounts[0].Turnover(from, 1).Replace('\u00a0', ' '), accounts[0].Turnover(from, -1)));
        Assert.Equal([10000m, 60000m, 100m], new[] { 8400m, 57100.5m, 100m }.Select(BalanceChart.Ceiling));

        Assert.Equal(["000-0000000000000-11", Dinar], accounts.Select(a => a.Number));
        Assert.Equal((4012.5m, 481500m), (Accounts.Total(accounts, "EUR", c => c == "EUR" ? 120 : 1), Accounts.Total(accounts, "RSD", c => c == "EUR" ? 120 : 1)));

        Assert.Contains("09.12.2026;;;DIN. PROTIVVREDNOST ZA: EUR 100;EUR 000-0000000000000-11;100,00;RSD " + Dinar + ";12000,00",
            Zenmoney.Csv(accounts, DateOnly.MinValue).Split("\r\n").Select(r => r.Replace("OTKUP DEVIZA PO KURSU 120", "DIN. PROTIVVREDNOST ZA: EUR 100")));
        Zenmoney.Save(folder, accounts);
        var file = Path.Combine(folder, "zenmoney.json");
        using var json = JsonDocument.Parse(File.ReadAllText(file));
        var transactions = json.RootElement.GetProperty("transactions").EnumerateArray().ToList();
        // Продажа валюты: одна операция с двумя сторонами, остальные три отдельно.
        Assert.Equal([2, 1, 1, 1], transactions.Select(t => t.GetProperty("movements").GetArrayLength()));
        Assert.Equal([-100m, 12000m], transactions[0].GetProperty("movements").EnumerateArray().Select(m => m.GetProperty("sum").GetDecimal()));
        File.SetLastWriteTimeUtc(file, new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Zenmoney.Save(folder, accounts);
        Assert.Equal(2020, File.GetLastWriteTimeUtc(file).Year);

        EuroPdf(folder, 3, "11.12.2026", "3,000.00", "3,000.00", "");
        Assert.Contains("09.12.2026 и 11.12.2026", Accounts.Load([root]).Accounts[0].Gaps);
        Directory.Delete(root, true);
    }

    [Fact]
    public void Wrong_balance_is_an_error_and_other_pdf_is_not_a_statement()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        Assert.Throws<UserException>(() => Statement.Read(File.ReadAllBytes(DinarPdf(root, after: "1,600.00"))));
        Assert.Null(Statement.Read(File.ReadAllBytes(MailTests.Statement(root, "ref: 1"))));
        DinarPdf(Accounts.Folder(root), after: "1,600.00");
        Assert.Contains("не сошлась", Assert.Single(Accounts.Load([root]).Errors));
        Directory.Delete(root, true);
    }

    internal static string ListPdf(string folder, string name, string from, string to, string rows) => Pdf(folder, name, $"""
        681|144|145-0000000000000-11 RSD
        700|399|{from}|512|{to}
        {rows}
        20|255|www.adriaticbank.com
        """);

    internal static string ListRow(int y, string date, string text, string sum, string status = "Done") =>
        $"{y}|38|{date}|204|{text}|328|{status}|400|{sum}|468|RSD|529|{sum}";

    [Fact]
    public void Returned_payment_stays_in_history_but_not_in_turnover_or_zenmoney()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var folder = Path.Combine(root, "personal");
        var file = ListPdf(root, "a.pdf", "01.12.2026", "29.12.2026", string.Join("\n",
            ListRow(596, "24.12.2026", "Prenos sredstava", "-90 000,00"), ListRow(582, "24.12.2026", "povracaj uplate", "90 000,00"),
            ListRow(568, "25.12.2026", "Kupovina", "-10,00")));
        var bytes = File.ReadAllBytes(file);
        Accounts.Import(folder, bytes, Statement.Read(bytes)!);
        var account = Assert.Single(Accounts.Load([], [folder]).Accounts);
        var from = account.Start(null);
        Assert.Equal(("0,00 RSD", "10,00 RSD"), (account.Turnover(from, 1), account.Turnover(from, -1)));
        Assert.Equal(["Возвращено", "Возвращено"], account.History(from).SelectMany(d => d.Rows).Where(r => r.Operation.Returned).Select(r => r.KindText));
        Assert.Single(Zenmoney.Csv([account], from).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(-10m, account.Last.After);
        Directory.Delete(root, true);
    }

    [Fact]
    public void Overlapping_personal_lists_count_each_operation_once()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var source = Directory.CreateTempSubdirectory().FullName;
        var folder = Path.Combine(root, "personal");
        var twice = ListRow(582, "24.12.2026", "Uplata", "70 000,00") + "\n" + ListRow(568, "24.12.2026", "Uplata", "70 000,00");
        var first = ListPdf(source, "a.pdf", "29.11.2026", "24.12.2026", twice);
        var second = ListPdf(source, "b.pdf", "20.12.2026", "29.12.2026", twice + "\n" + ListRow(554, "25.12.2026", "Kupovina", "-1 000,50"));
        foreach (var file in new[] { first, second, first })
        {
            var bytes = File.ReadAllBytes(file);
            Accounts.Import(folder, bytes, Statement.Read(bytes)!);
        }
        Assert.Equal(2, Directory.GetFiles(folder).Length);

        var (accounts, errors) = Accounts.Load([root], [folder]);
        Assert.Empty(errors);
        var account = Assert.Single(accounts);
        Assert.Equal((true, "145-0000000000000-11", 138999.50m, ""), (account.Personal, account.Number, account.Last.After, account.Gaps));
        Assert.Equal(new DateOnly(2026, 12, 29), account.Last.Date);
        Assert.Equal(3, account.History(account.Start(null)).Sum(d => d.Rows.Count));
        Assert.Equal(3, account.Statements.SelectMany(s => s.Statement.Operations).Select(o => o.Id).Distinct().Count());

        var csv = Zenmoney.Csv(accounts, new(2026, 12, 25)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("25.12.2026;;;Kupovina;RSD 145-0000000000000-11;1000,50;;", Assert.Single(csv));
        Assert.Equal(140000m, Zenmoney.Opening(account, new(2026, 12, 25)));

        var mixed = ListRow(582, "24.12.2026", "Uplata", "1,00") + "\n" + ListRow(568, "24.12.2026", "Uplata", "1,00", "Rejected");
        Assert.Throws<UserException>(() => Statement.Read(File.ReadAllBytes(ListPdf(source, "c.pdf", "01.12.2026", "29.12.2026", mixed))));
        var lost = "500|468|RSD|529|1,00";
        Assert.Throws<UserException>(() => Statement.Read(File.ReadAllBytes(ListPdf(source, "d.pdf", "01.12.2026", "29.12.2026", twice + "\n" + lost))));
        Directory.Delete(root, true);
        Directory.Delete(source, true);
    }
}
