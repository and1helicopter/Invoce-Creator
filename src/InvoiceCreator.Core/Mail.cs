using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.Text;

namespace InvoiceCreator;

public record MailHead(string Id, string ThreadId, string MessageId);

public record MailMessage(MimeMessage Mime, bool Mine)
{
    public string Text { get; } = Mail.Text(Mime);
    public List<MailFile> Files { get; } = Mime.BodyParts.OfType<MimePart>()
        .Select(p => new MailFile(p)).Where(f => f.Name != "" && (f.Part.IsAttachment || f.IsPdf)).ToList();
    public string Id => Mime.MessageId ?? "";
    /// <summary>Письма, на которые это письмо отвечает.</summary>
    public List<string> Mentions { get; } = Mime.References.Append(Mime.InReplyTo ?? "").Where(i => i != "").ToList();
}

/// <summary>Письмо банка с бланком, для которого ещё нет папки.</summary>
public record NewLetter(MailMessage Message, MailFile File, BankNotice Notice, string Company)
{
    public string Title => $"{(Company == "" ? Notice.Payer : Company)}: {Notice.AmountText}";
    public string Info => L.F($"Письмо от {Message.Mime.Date.LocalDateTime:dd.MM.yyyy HH:mm}, {Message.Mime.From}");
    public string Text => Mail.Visible(Message.Text);
}

public record MailFile(MimePart Part)
{
    public string Name => Path.GetFileName(Part.FileName ?? "");
    public bool IsPdf => Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    public BankNotice? Notice(bool allowFilled)
    {
        if (!IsPdf) return null;
        try { return BankNotice.Read(Bytes(), allowFilled); }
        catch (Exception) { return null; } // чужой или повреждённый PDF — просто не бланк
    }

    public byte[] Bytes()
    {
        using var ms = new MemoryStream();
        Part.Content?.DecodeTo(ms);
        return ms.ToArray();
    }
}

/// <summary>Черновик письма банку. Текст изменяемый: к нему привязано поле формы.</summary>
public class Reply(MimeMessage? answerTo, string subject, string recipients)
{
    public MimeMessage? AnswerTo { get; } = answerTo;
    public string Subject { get; } = subject;
    public string Recipients { get; } = recipients;
    public string Header => L.F($"Кому: {Recipients}\nТема: {Subject}");
    public string Text { get; set; } = "";
    public ObservableCollection<DocumentFile> Files { get; } = [];
}

public interface IMailbox
{
    bool IsConnected { get; }
    bool NeedsClientFile { get; }
    Task Connect(string? clientFile);
    Task Disconnect();
    Task<string> Address();
    Task<List<MailHead>> Find(string query);
    Task<MailMessage> Read(string id);
    /// <summary>Перекладывает письма из «Входящих» в папку (метку) Gmail.</summary>
    Task Move(List<string> ids, string label);
    /// <summary>Возвращает идентификатор отправленного письма.</summary>
    Task<string> Send(string? threadId, MimeMessage message);
}

public static class Mail
{
    /// <summary>Сохраняет недостающие письма в папки приходов и возвращает письма без папки: новые уведомления и прочие.
    /// cache избавляет от повторной загрузки, пока приложение открыто.</summary>
    public static async Task<(List<NewLetter> New, List<Letter> Others)> Sync(IMailbox box, List<Client> clients, List<string> roots, Settings profiles,
        Dictionary<string, MailMessage> cache)
    {
        var address = clients[0].Mailbox;
        var heads = await box.Find(Query(clients));
        var known = await Task.Run(() => Archive.Scan(roots).Select(i => i.Folder).Distinct().Select(Archive.Known).ToList());
        var stored = known.SelectMany(k => k.MessageIds).Concat(roots.Distinct().SelectMany(r => Archive.MessageIds(Accounts.Folder(r)))).ToHashSet();
        List<MailMessage> messages = [];
        // Порциями: письма с документами весят по несколько мегабайт.
        foreach (var part in heads.Where(h => !stored.Contains(h.MessageId)).Chunk(5))
            messages.AddRange(await Task.WhenAll(part.Select(async h =>
                cache.TryGetValue(address + h.Id, out var m) ? m : cache[address + h.Id] = await box.Read(h.Id))));

        return await Task.Run(() =>
        {
            List<NewLetter> found = [];
            List<Letter> others = [];
            List<MailMessage> rest = [];
            LetterKind Kind(MailMessage m) => m.Mine ? LetterKind.Sent : clients.Any(c => IsFrom(m.Mime, c.StatementFrom)) ? LetterKind.Statement : LetterKind.Bank;
            bool Save(MailMessage m, List<KnownInflow> owners)
            {
                // Без Message-ID письмо не узнать при следующей проверке, и оно сохранялось бы снова и снова.
                foreach (var owner in m.Id == "" ? [] : owners)
                {
                    Archive.SaveLetter(owner.Folder, m, Kind(m));
                    owner.Add(m);
                }
                return owners.Count > 0;
            }
            foreach (var m in messages.OrderBy(m => m.Mime.Date))
                if (Save(m, Owners(m, known))) { }
                else if (Kind(m) == LetterKind.Bank && m.Files.Select(f => (File: f, Notice: f.Notice(allowFilled: false))).FirstOrDefault(f => f.Notice != null) is { Notice: { } notice } letter)
                    found.Add(new(m, letter.File, notice, profiles.FindClient(notice.Payer)?.Name ?? ""));
                else if (Kind(m) != LetterKind.Statement || !Accounts.Save(clients.First(c => IsFrom(m.Mime, c.StatementFrom)).OutputRoot, m)) rest.Add(m);
            // Каждое найденное письмо может указать на соседние, поэтому проход повторяется, пока находятся новые.
            while (rest.RemoveAll(m => m.Files.All(f => f.Notice(allowFilled: true) == null) && Save(m, Linked(m, known))) > 0) { }
            others.AddRange(rest.Select(m => new Letter(Kind(m), m.Mime.Date.LocalDateTime, m) { CanAttach = m.Id != "" }));
            return (found, others);
        });
    }

    /// <summary>Убирает письма банка и заказчика из «Входящих» в папку из профиля.</summary>
    public static async Task MoveLetters(IMailbox box, Client client)
    {
        var ids = (await box.Find($"{Query([client])} -label:{LabelKey(client.MailLabel)}")).Select(h => h.Id).ToList();
        if (ids.Count > 0) await box.Move(ids, client.MailLabel);
    }

    public static bool IsAddress(string s) => Regex.IsMatch(s, @"^[\w.+\-]+@[\w\-]+(\.[\w\-]+)+$");

    /// <summary>Список адресов или доменов из поля настроек.</summary>
    public static List<string> Split(string addresses)
    {
        var list = Regex.Split(addresses, @"[\s,;]+").Where(s => s != "").ToList();
        return list.FirstOrDefault(s => !IsAddress("x@" + s) && !IsAddress(s)) is { } bad ? throw new UserException(L.F($"Неверный адрес: {bad}")) : list;
    }

    /// <summary>Поисковый запрос Gmail: письма банка и наши письма банку.</summary>
    public static string Query(IEnumerable<Client> clients)
    {
        var all = clients.ToList();
        // У банка пишут и читают разные адреса, а «Ответить» в Gmail отправляет на тот, с которого пришло письмо.
        var from = all.SelectMany(c => Split(c.NoticeFrom + " " + c.StatementFrom).Concat(SendTo(c))).Select(a => "from:" + a);
        var to = all.SelectMany(c => Split(c.NoticeFrom).Concat(SendTo(c))).Select(a => "to:" + a);
        // shortcut: письма старше полугода не ищутся, увеличить, если приложение не открывали дольше
        return $"newer_than:6m {{{string.Join(" ", from.Concat(to).Select(a => a.ToLowerInvariant()).Distinct())}}}";
    }

    static IEnumerable<string> SendTo(Client c) => Addresses(c.SendTo).Mailboxes.Select(a => a.Address);

    /// <summary>Имя метки так, как его пишут в поиске Gmail.</summary>
    public static string LabelKey(string label) => label.Trim().Replace(' ', '-').Replace('/', '-').ToLowerInvariant();

    public static bool IsFrom(MimeMessage m, string senders)
    {
        var list = Split(senders);
        return m.From.Mailboxes.Any(a => list.Any(s => s.Contains('@') ? a.Address.Equals(s, StringComparison.OrdinalIgnoreCase)
            : a.Address.EndsWith("@" + s, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Папки приходов, к которым относится письмо. Номер платежа банка точнее цепочки: Gmail склеивает уведомления разных месяцев.</summary>
    public static List<KnownInflow> Owners(MailMessage m, List<KnownInflow> known)
    {
        if (m.Files.Select(f => f.Notice(allowFilled: true)).FirstOrDefault(n => n is { Reference: not "" }) is { } notice)
            return known.Where(k => k.Reference == notice.Reference).ToList();
        if (m.Mine && known.Where(k => m.Files.Any(f => k.Invoices.Contains(f.Name))).ToList() is { Count: > 0 } invoiced) return invoiced;
        if (Linked(m, known) is var linked && (linked.Count > 0 || m.Mine)) return linked;
        var text = string.Join("\n", m.Files.Where(f => f.IsPdf).Select(f => TryReadText(f.Bytes())));
        return known.Where(k => k.Reference != "" && text.Contains(k.Reference)).ToList();
    }

    /// <summary>Приходы, чьи письма это письмо упоминает или которые упоминают его. Второе находит письмо со сканом: в нём самом номера платежа нет.</summary>
    public static List<KnownInflow> Linked(MailMessage m, List<KnownInflow> known) =>
        known.Where(k => k.MessageIds.Overlaps(m.Mentions) || k.Mentions.Contains(m.Id)).ToList();

    static string TryReadText(byte[] pdf)
    {
        try { return Documents.ReadText(pdf); }
        catch (Exception) { return ""; } // нечитаемая выписка не должна останавливать проверку почты
    }

    /// <summary>Текст письма без картинок и процитированной переписки.</summary>
    public static string Visible(string text)
    {
        var lines = Regex.Replace(text.Replace("\r", ""), @"\[cid:[^\]]*\](<[^>]*>)?|<(mailto|https?):[^>]*>", "").Split('\n').ToList();
        var quote = lines.FindIndex(l => l.StartsWith('>') || l.StartsWith("From: "));
        if (quote >= 0)
        {
            var gmail = lines[quote].StartsWith('>');
            lines.RemoveRange(quote, lines.Count - quote);
            while (gmail && lines.Count > 0 && lines[^1].Trim() == "") lines.RemoveAt(lines.Count - 1);
            // Над цитатой Gmail стоит строка «дата, имя <адрес>:».
            if (gmail && lines.Count > 0 && lines[^1].Contains('<')) lines.RemoveAt(lines.Count - 1);
        }
        return Regex.Replace(string.Join("\n", lines), @"\n\s*\n\s*\n+", "\n\n").Trim();
    }

    public static string Text(MimeMessage m) => (string.IsNullOrWhiteSpace(m.TextBody) ? HtmlToText(m.HtmlBody ?? "") : m.TextBody).Trim();

    static string HtmlToText(string html)
    {
        var text = new StringBuilder();
        var tokens = new HtmlTokenizer(new StringReader(html));
        var hidden = false;
        while (tokens.ReadNextToken(out var token))
        {
            if (token is HtmlTagToken tag)
            {
                if (tag.Id is HtmlTagId.Style or HtmlTagId.Title) hidden = !tag.IsEndTag;
                if (tag.Id == HtmlTagId.Br || tag.IsEndTag && tag.Id is HtmlTagId.P or HtmlTagId.Div or HtmlTagId.TR or HtmlTagId.LI) text.Append('\n');
                else if (tag.IsEndTag && tag.Id == HtmlTagId.TD) text.Append(' ');
            }
            else if (!hidden && token.Kind == HtmlTokenKind.Data) text.Append(Regex.Replace(((HtmlDataToken)token).Data, @"\s+", " "));
        }
        return Regex.Replace(Regex.Replace(text.ToString(), @" *\n *", "\n"), @"\n{3,}", "\n\n");
    }

    /// <summary>Первое письмо по приходу уходит новой перепиской, следующие отвечают на последнее письмо банка.</summary>
    public static Reply NewReply(Client client, InflowDetails inflow)
    {
        var letters = inflow.Letters.Where(l => l.Kind != LetterKind.Statement).ToList();
        var sent = letters.FindIndex(l => l.Kind == LetterKind.Sent);
        // Письма до первой отправки — уведомления о приходе, на них отвечают новой перепиской.
        var answerTo = sent < 0 ? null : letters.Skip(sent).LastOrDefault(l => l.Kind == LetterKind.Bank) ?? letters.Last(l => l.Kind == LetterKind.Sent);
        var subject = answerTo?.Message.Mime.Subject ?? client.LetterSubject;
        if (answerTo != null && !subject.StartsWith("Re:", StringComparison.OrdinalIgnoreCase)) subject = "Re: " + subject;
        var reply = new Reply(answerTo?.Message.Mime, subject,
            client.CanSend ? client.SendTo + (client.SendCc == "" ? "" : L.F($", копия: {client.SendCc}")) : L.T("укажите адреса в настройках"))
            { Text = answerTo == null ? Documents.EmailText(client) : "" };
        foreach (var file in inflow.Outgoing) reply.Files.Add(file);
        return reply;
    }

    public static MimeMessage Build(Reply reply, Client client)
    {
        if (!client.CanSend) throw new UserException(L.F($"Укажите в профиле {client.Name} почтовый ящик и адрес, куда отправлять документы."));
        if (string.IsNullOrWhiteSpace(reply.Text)) throw new UserException(L.T("Напишите текст письма."));
        if (reply.Files.FirstOrDefault(f => !File.Exists(f.FullPath)) is { } missing) throw new UserException(L.F($"Не найдено вложение: {missing.FullPath}"));
        var m = new MimeMessage { Subject = reply.Subject };
        m.From.Add(MailboxAddress.Parse(client.Mailbox));
        m.To.AddRange(Addresses(client.SendTo));
        m.Cc.AddRange(Addresses(client.SendCc));
        // Gmail добавит ответ в переписку, только если совпадают тема и ссылки на предыдущее письмо.
        if (reply.AnswerTo is { } last)
        {
            m.References.AddRange(last.References);
            if (last.MessageId is { } id)
            {
                m.InReplyTo = id;
                m.References.Add(id);
            }
        }
        var body = new BodyBuilder { TextBody = reply.Text };
        foreach (var file in reply.Files) body.Attachments.Add(file.FullPath);
        m.Body = body.ToMessageBody();
        return m;
    }

    /// <summary>Отправляет ответ в нужную переписку и возвращает идентификатор письма.</summary>
    public static async Task<string> Send(IMailbox box, Reply reply, MimeMessage message)
    {
        var thread = reply.AnswerTo?.MessageId is { } last ? (await box.Find("rfc822msgid:" + last)).FirstOrDefault()?.ThreadId : null;
        return await box.Send(thread, message);
    }

    /// <summary>Сохраняет отправленное письмо в папку прихода. false — письмо ушло, но копии пока нет.</summary>
    public static async Task<bool> Keep(IMailbox box, string id, Client client, string folder)
    {
        var saved = false;
        try
        {
            // Копия читается обратно из Gmail: там письмо уже с окончательным номером.
            var letter = await box.Read(id);
            await Task.Run(() => Archive.SaveLetter(folder, letter, LetterKind.Sent));
            saved = true;
            if (client.MailLabel != "") await box.Move([id], client.MailLabel);
        }
        catch (Exception) { } // письмо уже у банка: ошибка копии не должна выглядеть как неотправка
        return saved;
    }

    public static InternetAddressList Addresses(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        return InternetAddressList.TryParse(text.Replace(';', ','), out var list) && list.Mailboxes.All(a => IsAddress(a.Address))
            ? list : throw new UserException(L.F($"Неверный адрес: {text}"));
    }
}
