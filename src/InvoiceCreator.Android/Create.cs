using System.Globalization;
using Android.Content;
using Android.Text;
using Android.Views;

namespace InvoiceCreator.Mobile;

public partial class MainActivity
{
    /// <summary>Приходы, где документы только что созданы: письмо предлагается сразу.</summary>
    readonly HashSet<string> prepared = [];

    void Pick()
    {
        var intent = new Intent(Intent.ActionOpenDocument).AddCategory(Intent.CategoryOpenable).SetType("application/pdf");
        StartActivityForResult(intent, PickPdf);
    }

    /// <summary>Что прочитано из письма банка: владелец проверяет и создаёт документы.</summary>
    void Review(byte[] pdf, NewLetter? letter)
    {
        if (shared is not { Settings: var settings })
        {
            Say(L.T("Сначала выгрузите настройки: на компьютере «Настройки» → «Настройки для телефона»."));
            return;
        }
        var notice = BankNotice.Read(pdf);
        var d = InvoiceData.From(notice);
        var client = settings.FindClient(notice.Payer);
        var (date, from, to, noticeDate) = (d.Date, d.PeriodFrom, d.PeriodTo, d.NoticeDate);

        var warnings = ui.Column();
        void Warn()
        {
            warnings.RemoveAllViews();
            foreach (var text in Documents.Warnings(notice, client)) warnings.AddView(ui.Note(text));
        }

        var clientRow = ui.Column();
        void ShowClient()
        {
            clientRow.RemoveAllViews();
            clientRow.AddView(ui.Item("▾", L.T("Заказчик"), client?.Name ?? L.T("не выбран"), click: () =>
            {
                var names = settings.Clients.Select(c => c.Name).ToArray();
                new AlertDialog.Builder(this)!.SetItems(names, (_, e) =>
                {
                    client = settings.Clients[e.Which];
                    ShowClient();
                    Warn();
                })!.Show();
            }));
        }
        ShowClient();
        Warn();

        var number = ui.Input(d.Number, InputTypes.ClassText);
        var amount = ui.Input(Money(d.Amount), InputTypes.ClassNumber | InputTypes.NumberFlagDecimal);
        // Цифровая клавиатура Android принимает только точку, а сумма показана с запятой и пробелами.
        amount.KeyListener = Android.Text.Method.DigitsKeyListener.GetInstance("0123456789,. \u00A0");
        amount.SetRawInputType(InputTypes.ClassNumber | InputTypes.NumberFlagDecimal);

        View DateRow(string title, Func<DateOnly> get, Action<DateOnly> set)
        {
            var holder = ui.Column();
            void Show()
            {
                holder.RemoveAllViews();
                holder.AddView(ui.Item("▾", title, get().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), click: () =>
                {
                    var now = get();
                    new DatePickerDialog(this, (_, e) =>
                    {
                        set(DateOnly.FromDateTime(e.Date));
                        Show();
                    }, now.Year, now.Month - 1, now.Day).Show();
                }));
            }
            Show();
            return holder;
        }

        OpenKept(Page(L.T("Проверка"),
        [
            ui.Total(L.T("Сумма из письма банка"), notice.AmountText).View,
            warnings,
            ui.Card([clientRow, ui.Field(L.T("Номер инвойса"), number), ui.Field(L.F($"Сумма, {d.Currency}"), amount),
                DateRow(L.T("Дата инвойса"), () => date, v => date = v), DateRow(L.T("Период с"), () => from, v => from = v),
                DateRow(L.T("Период по"), () => to, v => to = v), DateRow(L.T("Дата письма банка"), () => noticeDate, v => noticeDate = v)]),
        ], footer: ui.Button(L.T("Создать документы"), () => _ = Once(async () =>
        {
            if (client == null) throw new UserException(L.T("Выберите заказчика."));
            var text = string.Concat(amount.Text!.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.');
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var sum) || decimal.Round(sum, 2) != sum)
                throw new UserException(L.T("Сумма указана неверно. Пример: 1 234,56"));
            var invoice = new InvoiceData(number.Text!.Trim(), date, from, to, sum, d.Currency, noticeDate);
            await Create(pdf, invoice, client, letter);
        }))));
    }

    async Task Create(byte[] pdf, InvoiceData invoice, Client client, NewLetter? letter)
    {
        // Сначала свежая папка: документы могли уже создать на компьютере.
        if (!await Sync()) throw new UserException(L.T("Без связи не проверить, не созданы ли документы на компьютере."));
        if (letter != null && newLetters.All(l => l.Message.Id != letter.Message.Id))
            throw new UserException(L.T("По этому письму документы уже есть."));
        Documents.Validate(invoice, client);
        var folder = System.IO.Path.Combine(client.OutputRoot, Documents.FolderName(invoice, client));
        var existing = Documents.FilePaths(folder, invoice.Number, client).Where(File.Exists).Select(System.IO.Path.GetFileName).ToList();
        if (existing.Count > 0 && !await Ask(L.F($"В папке {System.IO.Path.GetFileName(folder)} уже есть:\n\n{string.Join("\n", existing)}\n\nЗаменить?"), L.T("Заменить"))) return;

        folder = await Task.Run(() => Documents.Create(pdf, invoice, client));
        if (letter != null)
        {
            Archive.SaveLetter(folder, letter.Message, LetterKind.Bank);
            newLetters.RemoveAll(l => l.Message.Id == letter.Message.Id);
        }
        prepared.Add(folder);
        opened.Clear();
        await Load();
        if (data!.Inflows.FirstOrDefault(i => i.Inflow.Folder == folder && i.Inflow.Number == invoice.Number) is { } made)
            Open(() => InflowScreen(made));
        Say(L.T("Документы созданы. Откройте их и проверьте перед отправкой."));
        _ = Sync();
    }

    Client? ClientOf(InflowDetails d) =>
        shared?.Settings.Clients.FirstOrDefault(c => c.Name.Equals(d.Inflow.Company, StringComparison.OrdinalIgnoreCase));

    bool CanSend(InflowDetails d) => ClientOf(d) is { CanSend: true } && (prepared.Contains(d.Inflow.Folder) || d.Inflow.NeedsAction)
        && d.Outgoing.Any(f => Archive.ParseInvoice(f.Name) != null);

    void Compose(InflowDetails d)
    {
        var client = ClientOf(d)!;
        var reply = Mail.NewReply(client, d);
        var text = ui.Input(reply.Text, InputTypes.ClassText | InputTypes.TextFlagMultiLine | InputTypes.TextFlagCapSentences);
        text.SetMinLines(8);
        OpenKept(Page(L.T("Письмо в банк"),
        [
            ui.Head(reply.Header),
            ui.Card([text]),
            ui.Head(L.T("Вложения")),
            ui.Card(reply.Files.Select(f => ui.Item("📎", f.Name, "", click: () => OpenFile(f)))),
        ], footer: ui.Button(L.T("Отправить"), () => _ = Once(async () =>
        {
            reply.Text = text.Text!;
            await Send(d, client, reply);
        }))));
    }

    async Task Send(InflowDetails d, Client client, Reply reply)
    {
        // Сначала почта: письмо могли уже отправить с компьютера или прямо из Gmail.
        if (!await Sync()) throw new UserException(L.T("Без связи отправить нельзя."));
        var folder = d.Inflow.Folder;
        if (Archive.Letters(folder).Select(Archive.ReadLetter).Count(l => l?.Kind == LetterKind.Sent) > d.Sent.Count)
            throw new UserException(L.T("Письмо по этому приходу уже отправлено."));
        if (saved.GetString("email", "")!.Equals(client.Mailbox, StringComparison.OrdinalIgnoreCase) == false)
            throw new UserException(L.F($"Отправка идёт из {client.Mailbox}, а вы вошли в другой аккаунт."));
        var message = Mail.Build(reply, client);
        var copy = message.Cc.Count > 0 ? L.F($"\nКопия: {message.Cc}") : "";
        var files = string.Join("\n", reply.Files.Select(f => f.Name));
        if (!await Ask(L.F($"Отправить письмо?\n\nКому: {message.To}{copy}\nТема: {message.Subject}\n\nВложения:\n{files}"), L.T("Отправить"))) return;

        var box = new PhoneMailbox(await Token(ask: false) ?? throw new UserException(L.T("Войдите в Google снова.")));
        Say(L.T("Отправляю…"));
        var id = await Task.Run(() => Mail.Send(box, reply, message));
        prepared.Remove(folder);
        opened.Clear();
        Render();
        var kept = await Mail.Keep(box, id, client, folder);
        Say(kept ? L.T("Письмо отправлено") : L.T("Письмо отправлено. Копия появится здесь после проверки почты."));
        await Load();
        _ = Sync();
    }
}
