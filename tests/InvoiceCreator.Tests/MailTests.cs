using System.IO;
using Google.Apis.Auth.OAuth2;
using MimeKit;
using PdfSharp.Drawing;

namespace InvoiceCreator.Tests;

class FakeMailbox : IMailbox
{
    public bool IsConnected { get; private set; }
    public bool NeedsClientFile => !IsConnected;
    public bool Fail { get; set; }
    public bool FailRead { get; set; }
    public HashSet<string> Labelled { get; } = [];
    public bool NoLabel { get; set; }
    public int Reads { get; private set; }
    public string Query { get; private set; } = "";
    public Dictionary<string, MailMessage> Messages { get; } = [];
    public List<(string? Thread, MimeMessage Message)> Sent { get; } = [];

    public Task Connect(string? clientFile) { IsConnected = true; return Task.CompletedTask; }
    public Task Disconnect() { IsConnected = false; return Task.CompletedTask; }
    public Task<string> Address() => Task.FromResult("me@gmail.com");

    public Task<List<MailHead>> Find(string query)
    {
        if (Fail) throw new UserException("Нет связи с Gmail");
        if (!query.StartsWith("rfc822msgid:")) Query = query;
        return Task.FromResult(Messages.Where(m => !query.EndsWith(" -label:posao-banka") || !Labelled.Contains(m.Key)).Where(m => !query.StartsWith("rfc822msgid:") || query.EndsWith(m.Value.Id))
            .Select(m => new MailHead(m.Key, "thread-" + m.Key, m.Value.Id)).ToList());
    }

    public Task<MailMessage> Read(string id)
    {
        if (FailRead) throw new UserException("Нет связи с Gmail");
        Reads++;
        return Task.FromResult(Messages[id]);
    }

    public Task Move(List<string> ids, string label)
    {
        if (NoLabel) throw new UserException("В Gmail нет папки");
        Labelled.UnionWith(ids);
        return Task.CompletedTask;
    }

    public Task<string> Send(string? threadId, MimeMessage message)
    {
        Sent.Add((threadId, message));
        Messages["sent" + Sent.Count] = new(message, true);
        return Task.FromResult("sent" + Sent.Count);
    }
}

public class MailTests
{
    internal const string Bank = "DEVIZNI PRILIVI <DEVIZNIPRILIVI@bank.rs>";

    internal static MimeMessage Message(string from, string text, string id, DateTime date, params string[] files)
    {
        var m = new MimeMessage { Subject = "Obaveštenje", MessageId = id, Date = date };
        m.From.Add(InternetAddress.Parse(from));
        m.To.Add(InternetAddress.Parse("me@gmail.com"));
        var body = new BodyBuilder { TextBody = text };
        foreach (var file in files) body.Attachments.Add(file);
        m.Body = body.ToMessageBody();
        return m;
    }

    internal static Client MailClient(Client c)
    {
        (c.Mailbox, c.NoticeFrom, c.StatementFrom, c.SendTo) = ("me@gmail.com", "devizniprilivi@bank.rs", "sc@izvod.rs", "devizni.prilivi@bank.rs");
        return c;
    }

    internal static string Statement(string folder, string text)
    {
        var path = Path.Combine(folder, "[1@ibank][004].pdf");
        using var pdf = new PdfSharp.Pdf.PdfDocument();
        using (var g = XGraphics.FromPdfPage(pdf.AddPage())) g.DrawString(text, new XFont("Arial", 10), XBrushes.Black, 40, 40);
        pdf.Save(path);
        return path;
    }

    [Fact]
    public void Query_covers_bank_letters_and_our_answers() =>
        Assert.Equal("newer_than:6m {from:devizniprilivi@bank.rs from:sc@izvod.rs from:devizni.prilivi@bank.rs to:devizniprilivi@bank.rs to:devizni.prilivi@bank.rs}", Mail.Query([MailClient(new()), MailClient(new())]));

    [Theory]
    [InlineData("preduzetnik-srb")]
    [InlineData(" Preduzetnik/SRB ")]
    [InlineData("preduzetnik srb")]
    public void Label_is_written_as_in_gmail_search(string name) => Assert.Equal("preduzetnik-srb", Mail.LabelKey(name));

    [Theory]
    [InlineData("bank")]
    [InlineData("a@bank.rs} in:anywhere {x")]
    public void Bad_addresses_are_rejected(string input) => Assert.Throws<UserException>(() => Mail.Split(input));

    [Theory]
    [InlineData("Molimo potpis.\r\n\r\n[cid:image001.png@01DD]<https://bank.rs/>\r\n\r\nHvala.\r\n\r\nFrom: Me <me@gmail.com>\r\nstaro", "Molimo potpis.\n\nHvala.")]
    [InlineData("Šaljem.\n\nпн, 28 дек. 2026 г. в 12:58, BANK <X@bank.rs\n>:\n\n> staro", "Šaljem.")]
    [InlineData("E a@bank.rs<mailto:a@bank.rs> W bank.rs <http://bank.rs/>", "E a@bank.rs W bank.rs")]
    [InlineData("Bez citata", "Bez citata")]
    public void Quoted_history_is_hidden(string text, string expected) => Assert.Equal(expected, Mail.Visible(text));

    [Fact]
    public void Html_letter_becomes_readable_text()
    {
        var m = new MimeMessage { Body = new TextPart("html") { Text =
            "<html><head><title>x</title><style>p{color:red}</style></head><body><p>Poštovani &amp;\n dragi,</p><div>iznos<br>1.234</div><script>bad()</script></body></html>" } };
        Assert.Equal("Poštovani & dragi,\niznos\n1.234", Mail.Text(m));
    }

    /// <summary>Как в настоящей почте: ответы идут отдельной перепиской, а выписка узнаётся только по номеру платежа.</summary>
    [Fact]
    public void Letters_find_their_inflow_and_set_its_state()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var client = MailClient(TestOwner.Settings().Clients[0]);
        var source = client.OutputRoot;
        client.OutputRoot = Path.Combine(root, "docs");
        string Original(string month) => Directory.GetFiles(Path.Combine(source, month), "*empty.pdf").Single();
        var folders = new[] { "2026-11", "2026-12" }.Select(m =>
        {
            var bank = File.ReadAllBytes(Original(m));
            return Documents.Create(bank, InvoiceData.From(BankNotice.Read(bank)), client);
        }).ToList();
        List<KnownInflow> Known() => folders.Select(Archive.Known).ToList();
        string[] Owner(MailMessage m) => Mail.Owners(m, Known()).Select(k => k.Folder).ToArray();
        string State() => new Inflow(new(2026, 12, 1), client.Name, "2", folders[1]).State;
        void Save(MailMessage m, LetterKind kind)
        {
            Assert.Equal([folders[1]], Owner(m));
            Archive.SaveLetter(folders[1], m, kind);
            Archive.SaveLetter(folders[1], m, kind);
        }
        Assert.All(Known(), k => Assert.NotEqual("", k.Reference));
        Assert.Equal("", State());

        var day = new DateTime(2026, 12, 25, 12, 0, 0);
        var first = new MailMessage(Message(Bank, "obaveštenje", "n1@bank", day.AddDays(-17), Original("2026-11")), false);
        Assert.Equal([folders[0]], Owner(first));
        var notice = Message(Bank, "obaveštenje", "n2@bank", day, Original("2026-12"));
        notice.References.Add("n1@bank");
        Save(new(notice, false), LetterKind.Bank);
        Assert.Equal(Archive.ToSend, State());

        var details = InflowDetails.Load(Archive.Scan([client.OutputRoot]).Single(i => i.Number == "2"));
        Assert.Single(details.Incoming);
        var reply = Mail.NewReply(client, details);
        Assert.Null(reply.AnswerTo);
        var m = Mail.Build(reply, client);
        Assert.Equal(("Dokumentacija za devizni priliv", "devizni.prilivi@bank.rs", 3), (m.Subject, m.To.ToString(), m.Attachments.Count()));
        m.Date = day.AddHours(9);
        Save(new(m, true), LetterKind.Sent);
        Assert.Equal(Archive.Sent, State());

        var answer = Message(Bank, "potpišite", "q@bank", day.AddDays(3));
        answer.Subject = "RE: Dokumentacija";
        answer.InReplyTo = m.MessageId;
        Save(new(answer, false), LetterKind.Bank);
        Assert.Equal(Archive.Answered, State());

        details = InflowDetails.Load(details.Inflow);
        reply = Mail.NewReply(client, details);
        Assert.Throws<UserException>(() => Mail.Build(reply, client));
        reply.Text = "Šaljem";
        m = Mail.Build(reply, client);
        Assert.Equal(("RE: Dokumentacija", "q@bank"), (m.Subject, m.InReplyTo));
        m.Date = day.AddDays(3).AddHours(1);
        Save(new(m, true), LetterKind.Sent);
        Assert.Equal(Archive.Sent, State());

        var statement = new MailMessage(Message("sc@izvod.rs", "izvod", "s@izvod", day.AddDays(3).AddHours(4), Statement(root, "ref: " + Known()[1].Reference)), false);
        Save(statement, LetterKind.Statement);
        Assert.Equal(Archive.Credited, State());
        Assert.Empty(Owner(new(Message("sc@izvod.rs", "izvod", "s2@izvod", day, Statement(root, "ref: 1000000000000")), false)));

        Assert.Equal((5, 5), (Archive.Letters(folders[1]).Count, InflowDetails.Load(details.Inflow).Letters.Count));
        Assert.Equal(2, InflowDetails.Load(details.Inflow).Incoming.Count);
        // Бланк ушёл сканом, без номера платежа: письмо узнаётся по следующему, которое его упоминает.
        var scan = new MailMessage(Message("me@gmail.com", "šaljem", "scan@me", day), true);
        Assert.Empty(Owner(scan));
        var question = Message(Bank, "pošaljite fakturu", "q2@bank", day);
        question.InReplyTo = "scan@me";
        Assert.Empty(Owner(new(question, false)));
        var invoice = Message("me@gmail.com", "faktura", "i@me", day, Directory.GetFiles(folders[0], "Invoice*", SearchOption.AllDirectories).Single());
        invoice.InReplyTo = "q2@bank";
        Assert.Equal([folders[0]], Owner(new(invoice, true)));
        Archive.SaveLetter(folders[0], new(invoice, true), LetterKind.Sent);
        Assert.Equal([folders[0]], Owner(new(question, false)));
        Archive.SaveLetter(folders[0], new(question, false), LetterKind.Bank);
        Assert.Equal([folders[0]], Owner(scan));
        client.SendTo = "";
        Assert.Throws<UserException>(() => Mail.Build(reply, client));
        client.SendTo = "devizni.prilivi@bank.rs";
        reply.Files.Add(new(@"C:\missing.pdf"));
        Assert.Throws<UserException>(() => Mail.Build(reply, client));
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task Google_keys_are_encrypted_on_disk()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        var json = Path.Combine(folder, "client.json");
        var box = new GmailBox(folder, "me@gmail.com");
        File.WriteAllText(json, """{"web":{"client_id":"id","client_secret":"top-secret"}}""");
        await Assert.ThrowsAsync<UserException>(() => box.Connect(json));
        Assert.True(box.NeedsClientFile);

        var store = new ProtectedStore(folder);
        await store.StoreAsync("client", new ClientSecrets { ClientId = "id", ClientSecret = "top-secret" });
        Assert.DoesNotContain("top-secret", File.ReadAllText(Path.Combine(folder, "client.bin")));
        Assert.Equal("top-secret", (await store.GetAsync<ClientSecrets>("client")).ClientSecret);
        Assert.False(box.NeedsClientFile);
        await store.DeleteAsync<ClientSecrets>("client");
        Assert.Null(await store.GetAsync<ClientSecrets>("client"));
        Directory.Delete(folder, true);
    }
}
