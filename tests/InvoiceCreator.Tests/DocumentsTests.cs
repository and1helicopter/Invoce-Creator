using System.IO;
using UglyToad.PdfPig;

namespace InvoiceCreator.Tests;

public class DocumentsTests
{
    const string Text = """
        Datum: 25. 12. 2026
        Za predmet 1111-0000000/AP
        OBAVEŠTENJE O PRILIVU
        Iznos EUR 1,234.56 Datum valute 24. 12. 2026
        Nalogodavac CY00 ACME LIMITED Main CY Nicosia
        Po osnovu INVOICE 2 DD 17.12.2026/ROC/X
        Ino provizija EUR 0.00
        """;

    [Fact]
    public void Parses_notice()
    {
        var n = BankNotice.Parse(Text);
        Assert.Equal("1111-0000000/AP", n.Reference);
        Assert.Equal((1234.56m, "EUR", new DateOnly(2026, 12, 25), "2", new DateOnly(2026, 12, 17), 0m),
            (n.Amount, n.Currency, n.NoticeDate, n.InvoiceNumber, n.InvoiceDate, n.Commission));
    }

    [Fact]
    public void Missing_invoice_reference_is_left_for_user()
    {
        var n = BankNotice.Parse(Text.Replace("INVOICE 2 DD 17.12.2026", "SERVICES"));
        Assert.Null(n.InvoiceNumber);
        Assert.Null(n.InvoiceDate);
    }

    [Theory]
    [InlineData("какой-то другой текст")]
    [InlineData(Text + "\n1 302 Računarske usluge 1234,56 EUR")]
    public void Rejects_wrong_or_already_filled_file(string text) =>
        Assert.Throws<UserException>(() => BankNotice.Parse(text));

    [Fact]
    public void Folder_and_period_follow_invoice_month_not_notice_month()
    {
        var n = BankNotice.Parse(Text) with { NoticeDate = new(2027, 1, 8) };
        var d = InvoiceData.From(n);
        Assert.Equal("2026-12", d.Month);
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)), (d.PeriodFrom, d.PeriodTo));
    }

    // Реальные файлы содержат личные данные, поэтому в проект не копируются.
    [Theory]
    [InlineData("2026-11", "1")]
    [InlineData("2026-12", "2")]
    public void Recreates_real_months(string month, string number)
    {
        var name = TestOwner.Settings().Clients[0].Name;
        var client = Settings.Load().Clients.Single(c => c.Name == name);
        var root = client.OutputRoot;
        var source = Directory.GetFiles(Path.Combine(root, month), "*empty.pdf").Single();
        var output = Path.Combine(AppContext.BaseDirectory, "out");
        var bank = File.ReadAllBytes(source);
        client.OutputRoot = output;

        var read = BankNotice.Read(bank);
        var comma = new System.Globalization.NumberFormatInfo { NumberDecimalSeparator = ",", NumberGroupSeparator = " " };
        var (noticeAmount, invoiceAmount) = ($"{read.Amount.ToString("0.00", comma)} {read.Currency}", read.Amount.ToString("#,0.00", comma));
        var place = $"Beograd {read.NoticeDate:dd.MM.yyyy}";

        var folder = Documents.Create(bank, InvoiceData.From(read), client);

        Assert.Equal(Path.Combine(output, month), folder);
        var notice = Read(Path.Combine(folder, Archive.Outgoing, Documents.NoticeFile));
        Assert.Equal(3, notice.Split(noticeAmount).Length - 1);
        Assert.Contains(place, notice);
        Assert.Contains(client.ServiceName, notice);
        var invoice = Read(Path.Combine(folder, Archive.Outgoing, Documents.InvoiceFile(number, client)));
        Assert.Equal(2, invoice.Split(invoiceAmount).Length - 1);
        using (var pdf = PdfDocument.Open(Path.Combine(folder, Archive.Outgoing, Documents.InvoiceFile(number, client))))
            Assert.Equal(client.SignaturePath != "", pdf.GetPage(1).GetImages().Any());
        using (var pdf = PdfDocument.Open(Path.Combine(folder, Archive.Outgoing, Documents.NoticeFile)))
            Assert.Equal(client.NoticeSignaturePath != "", pdf.GetPage(2).GetImages().Any());
        Assert.True(File.Exists(Path.Combine(folder, Archive.Outgoing, Path.GetFileName(client.ContractPath))));
    }

    [Fact]
    public void Client_is_matched_by_payer_preferring_longest_name()
    {
        var s = new Settings { Clients = [new() { Name = "ACME" }, new() { Name = "Acme Trade" }, new() { Name = "Other Company" }] };
        Assert.Equal("Acme Trade", s.FindClient("CY00 ACME TRADE Nicosia")?.Name);
        Assert.Equal("Other Company", s.FindClient("CY00 OTHER COMPANY Main")?.Name);
        Assert.Null(s.FindClient("CY00 OTHER LTD"));
    }

    [Theory]
    [InlineData(0, "fakturu i ugovor sa kompanijom ACME,")]
    [InlineData(1, "fakturu, ugovor i aneks ugovora sa kompanijom ACME,")]
    [InlineData(2, "fakturu, ugovor i anekse ugovora sa kompanijom ACME,")]
    public void Email_names_client_and_annexes(int annexes, string expected) =>
        Assert.Contains(expected, Documents.EmailText(new() { Name = "ACME", Annexes = [.. Enumerable.Repeat("a.pdf", annexes)] }));

    [Theory]
    [InlineData("")]
    [InlineData("A/B")]
    [InlineData("acme limited")]
    public void Bad_or_duplicate_client_names_are_rejected(string name)
    {
        var s = new Settings();
        s.Clients.Add(new() { Name = name });
        Assert.Throws<UserException>(s.ValidateClients);
    }

    [Fact]
    public void Second_client_in_same_month_gets_own_folder_and_annexes_are_copied()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var main = TestOwner.Settings().Clients[0];
        var bank = File.ReadAllBytes(Directory.GetFiles(Path.Combine(main.OutputRoot, "2026-12"), "*empty.pdf").Single());
        main.OutputRoot = Path.Combine(root, "docs");
        var annex = Path.Combine(root, "Aneks 1.pdf");
        File.Copy(main.ContractPath, annex);
        var other = new Client { Name = "ACME LIMITED", TemplatePath = main.TemplatePath, ContractPath = main.ContractPath, Annexes = [annex],
            OutputRoot = main.OutputRoot, ServiceCode = "305", ServiceName = "Konsultantske usluge" };
        var d = InvoiceData.From(BankNotice.Read(bank));

        Assert.EndsWith("2026-12", Documents.Create(bank, d, main));
        var folder = Documents.Create(bank, d, other);

        Assert.EndsWith("2026-12 - ACME LIMITED - 2", folder);
        // Второй приход того же заказчика за месяц тоже не должен затирать первый.
        Assert.EndsWith("2026-12 - " + main.Name + " - 3", Documents.Create(bank, d with { Number = "3" }, main));

        var month = Assert.Single(Archive.BuildTree(Archive.Scan([main.OutputRoot, main.OutputRoot + "\\"])));
        Assert.Equal("Декабрь 2026", month.Title);
        Assert.Equal(["ACME LIMITED: 1", $"{main.Name}: 2"], month.Children.Select(c => $"{c.Title}: {c.Children.Count}"));
        var details = InflowDetails.Load(month.Children[1].Children[0].Inflows[0]);
        Assert.EndsWith("   /   письмо банка от 25.12.2026", details.Summary);
        Assert.EndsWith(" EUR", details.Amount);
        Assert.Equal((1, 3), (details.Incoming.Count, details.Outgoing.Count));
        Assert.Equal(5, Archive.Files(folder).Count());
        Assert.Equal(bank, File.ReadAllBytes(Path.Combine(folder, Archive.Incoming, Documents.OriginalFile)));
        Assert.Contains("1 305 Konsultantske usluge", Read(Path.Combine(folder, Archive.Outgoing, Documents.NoticeFile)));
        Assert.Throws<UserException>(() => BankNotice.Read(File.ReadAllBytes(Path.Combine(folder, Archive.Outgoing, Documents.NoticeFile))));
        Assert.True(File.Exists(Path.Combine(folder, Archive.Outgoing, "Aneks 1.pdf")));
        Assert.Equal("2026-12", Documents.FolderName(d, main));
        Assert.Throws<UserException>(() => Documents.Create(bank, d with { Currency = "USD" }, main));
        Directory.Delete(root, true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_document_gets_its_own_signature(bool onNotice)
    {
        var png = Path.GetTempFileName();
        File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        var client = TestOwner.Settings().Clients[0];
        var bank = File.ReadAllBytes(Directory.GetFiles(Path.Combine(client.OutputRoot, "2026-12"), "*empty.pdf").Single());
        client.OutputRoot = Directory.CreateTempSubdirectory().FullName;
        if (onNotice) client.NoticeSignaturePath = png; else client.SignaturePath = png;

        var read = BankNotice.Read(bank);
        var comma = new System.Globalization.NumberFormatInfo { NumberDecimalSeparator = ",", NumberGroupSeparator = " " };
        var (noticeAmount, invoiceAmount) = ($"{read.Amount.ToString("0.00", comma)} {read.Currency}", read.Amount.ToString("#,0.00", comma));
        var place = $"Beograd {read.NoticeDate:dd.MM.yyyy}";

        var folder = Documents.Create(bank, InvoiceData.From(read), client);

        using (var pdf = PdfDocument.Open(Path.Combine(folder, Archive.Outgoing, Documents.NoticeFile)))
            Assert.Equal(onNotice, pdf.GetPage(2).GetImages().Any());
        using (var pdf = PdfDocument.Open(Path.Combine(folder, Archive.Outgoing, Documents.InvoiceFile("2", client))))
            Assert.Equal(!onNotice, pdf.GetPage(1).GetImages().Any());
        Directory.Delete(client.OutputRoot, true);
        File.Delete(png);
    }

    [Fact]
    public void Shared_folder_and_signature_move_into_every_profile()
    {
        var s = Settings.Parse("""{"OutputRoot":"C:\\docs","SignaturePath":"C:\\s.png","Clients":[{"Name":"A"},{"Name":"B","OutputRoot":"D:\\b"}]}""");
        Assert.Equal([("A", @"C:\docs", @"C:\s.png"), ("B", @"D:\b", @"C:\s.png")], s.Clients.Select(c => (c.Name, c.OutputRoot, c.SignaturePath)));
        Assert.All(s.Clients, c => Assert.Equal(@"C:\s.png", c.NoticeSignaturePath));
        Assert.Equal("302", s.Clients[0].ServiceCode);
        // Уже сделанный выбор «без подписи» на бланке не должен перезаписываться подписью инвойса.
        Assert.Equal("", Settings.Parse("""{"Clients":[{"Name":"A","SignaturePath":"C:\\s.png","NoticeSignaturePath":""}]}""").Clients[0].NoticeSignaturePath);
    }

    [Fact]
    public void Archive_reads_only_month_folders_and_splits_invoices()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        foreach (var f in new[] { @"2026-11\Invoice No. 1 - A.pdf", @"2026-11\Invoice No. 2 - B - C.pdf", @"2026-11\akt.pdf",
                     @"2026-10\scan.pdf", @"2026-13\x.pdf", @"other\x.pdf" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, f))!);
            File.WriteAllText(Path.Combine(root, f), "old");
        }
        var inflows = Archive.Scan([root, Path.Combine(root, "missing")]);
        Assert.Equal(["10//", "11/A/1", "11/B - C/2"], inflows.Select(i => $"{i.Month.Month}/{i.Company}/{i.Number}").Order());
        Assert.Equal(["akt.pdf", "Invoice No. 1 - A.pdf"], inflows.Single(i => i.Company == "A").Documents().Select(Path.GetFileName));

        var source = Path.Combine(root, "other", "akt.pdf");
        File.WriteAllText(source, "new");
        var target = Path.Combine(root, "2026-11", "akt.pdf");
        Archive.AddDocuments(Path.Combine(root, "2026-11"), [source], _ => false);
        Assert.Equal("old", File.ReadAllText(target));
        Archive.AddDocuments(Path.Combine(root, "2026-11"), [source, target], _ => true);
        Assert.Equal("new", File.ReadAllText(target));
        Directory.Delete(root, true);
    }

    [Fact]
    public void Old_flat_month_keeps_its_layout()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var client = TestOwner.Settings().Clients[0];
        var bank = File.ReadAllBytes(Directory.GetFiles(Path.Combine(client.OutputRoot, "2026-12"), "*empty.pdf").Single());
        client.OutputRoot = root;
        var month = Directory.CreateDirectory(Path.Combine(root, "2026-12")).FullName;
        File.WriteAllBytes(Path.Combine(month, "Obaveštenje-empty.pdf"), bank);
        File.WriteAllText(Path.Combine(month, Documents.InvoiceFile("2", client)), "old");

        Assert.Equal(month, Documents.Create(bank, InvoiceData.From(BankNotice.Read(bank)), client, month));

        Assert.Empty(Directory.GetDirectories(month));
        var details = InflowDetails.Load(Assert.Single(Archive.Scan([root])));
        Assert.Equal(["Obaveštenje-empty.pdf"], details.Incoming.Select(f => f.Name));
        Assert.Equal((3, ""), (details.Outgoing.Count, details.Inflow.State));
        Directory.Delete(root, true);
    }

    [Fact]
    public void Copies_are_one_way_and_never_inside_the_source()
    {
        var temp = Directory.CreateTempSubdirectory().FullName;
        var (source, target) = (Path.Combine(temp, "invoice"), Directory.CreateDirectory(Path.Combine(temp, "drive")).FullName);
        var file = Path.Combine(source, "2026-12", Archive.Outgoing, "a.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "1");

        Assert.Single(Backup.Run([source, source], [target, Path.Combine(temp, "missing")]));
        var copy = Path.Combine(target, "invoice", "2026-12", Archive.Outgoing, "a.pdf");
        Assert.Equal("1", File.ReadAllText(copy));
        File.WriteAllText(file, "22");
        Assert.Empty(Backup.Run([source], [target]));
        Assert.Equal("22", File.ReadAllText(copy));
        File.Delete(file);
        Backup.Run([source], [target]);
        Assert.True(File.Exists(copy));

        Assert.Throws<UserException>(() => Backup.Validate([source], [Path.Combine(source, "copy")]));
        Assert.Throws<UserException>(() => Backup.Validate([source], [temp]));
        Backup.Validate([source], [target]);
        Directory.Delete(temp, true);
    }

    [Fact]
    public void Bank_addresses_live_in_profiles()
    {
        var s = Settings.Parse("""{"BankEmails":"a@bank.rs","Clients":[{"Name":"A"},{"Name":"B","NoticeFrom":"b@bank.rs"}]}""");
        Assert.Equal(["a@bank.rs", "b@bank.rs"], s.Clients.Select(c => c.NoticeFrom));
        Assert.All(new Settings().Clients, c => Assert.Equal("", c.Mailbox + c.NoticeFrom + c.StatementFrom + c.SendTo + c.SendCc));
        Assert.Throws<UserException>(s.ValidateClients);
        foreach (var c in s.Clients) c.Mailbox = " Me@gmail.com ";
        s.ValidateClients();
        Assert.Equal("me@gmail.com", s.Clients[0].Mailbox);
        s.Clients[0].Mailbox = "../me@gmail.com";
        Assert.Throws<UserException>(s.ValidateClients);
    }

    static string Read(string path)
    {
        using var doc = PdfDocument.Open(path);
        return string.Join("\n", doc.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
    }

    [Fact]
    public void Russian_folders_get_english_names_without_replacing_files()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        string Put(params string[] parts)
        {
            var path = Path.Combine([root, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, parts[^2]);
            return path;
        }
        Put("2026-12", "Из банка", "a.pdf");
        Put("Выписки", "s.pdf");
        Put("2026-11", "В банк", "b.pdf");
        Put("2026-11", "To bank", "b.pdf");
        Assert.Single(Archive.Migrate([root]));
        Assert.True(File.Exists(Path.Combine(root, "2026-12", "From bank", "a.pdf")));
        Assert.True(File.Exists(Path.Combine(root, "Statements", "s.pdf")));
        Assert.Equal("To bank", File.ReadAllText(Path.Combine(root, "2026-11", "To bank", "b.pdf")));
        Assert.True(File.Exists(Path.Combine(root, "2026-11", "В банк", "b.pdf")));
        Directory.Delete(root, true);
    }
}
