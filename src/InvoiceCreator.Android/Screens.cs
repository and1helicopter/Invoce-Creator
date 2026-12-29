using System.Globalization;
using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Android.Views;
using Orientation = Android.Widget.Orientation;

namespace InvoiceCreator.Mobile;

public partial class MainActivity
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    static string Money(decimal amount) => amount.ToString("N2", Ru);

    static string Sums(IEnumerable<BankNotice> notices) => string.Join(" · ",
        notices.GroupBy(n => n.Currency).Select(g => $"{Money(g.Sum(n => n.Amount))} {g.Key}"));

    View Page(string title, IEnumerable<View> content, string note = "", View? footer = null, bool nav = false, View? floating = null)
    {
        var header = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        header.SetGravity(GravityFlags.CenterVertical);
        header.SetPadding(ui.Dp(20), ui.Dp(14), ui.Dp(20), ui.Dp(10));
        if (!nav)
        {
            var back = ui.Text("←", 24);
            back.ContentDescription = L.T("Назад");
            back.SetPadding(0, 0, ui.Dp(14), 0);
            back.Click += (_, _) => OnBackPressed();
            header.AddView(back);
        }
        header.AddView(ui.Text(title, 20, bold: true), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        header.AddView(ui.Text(note, 13, ui.Mute));

        var body = ui.Column(content.ToArray());
        body.SetPadding(ui.Dp(12), 0, ui.Dp(12), ui.Dp(12));
        var scroll = new ScrollView(this);
        scroll.AddView(body);

        var page = ui.Column(header);
        var middle = new FrameLayout(this);
        middle.AddView(scroll);
        if (floating != null)
        {
            middle.AddView(floating, new FrameLayout.LayoutParams(ui.Dp(56), ui.Dp(56), GravityFlags.Bottom | GravityFlags.End) { RightMargin = ui.Dp(18), BottomMargin = ui.Dp(18) });
            body.SetPadding(ui.Dp(12), 0, ui.Dp(12), ui.Dp(90));
        }
        page.AddView(middle, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        if (footer != null)
        {
            var bottom = ui.Column(footer);
            bottom.SetPadding(ui.Dp(12), 0, ui.Dp(12), ui.Dp(6));
            page.AddView(bottom);
        }
        if (nav) page.AddView(ui.Nav(tab, chosen => { tab = chosen; Render(); },
            (Resource.Drawable.ic_inflows, L.T("Приходы")), (Resource.Drawable.ic_accounts, L.T("Счета")), (Resource.Drawable.ic_settings, L.T("Настройки"))));
        return page;
    }

    View LoginScreen()
    {
        var mark = ui.Text("€", 38, ui.Accent, true, true);
        var page = ui.Column(mark, ui.Text("Invoice Creator", 24, bold: true, center: true),
            ui.Text(L.T("Войдите в Google, чтобы увидеть свои документы и счета."), 15, ui.Mute, center: true),
            ui.Button(L.T("Войти через Google"), () => _ = Guard(LogIn)));
        page.SetGravity(GravityFlags.CenterVertical);
        page.SetPadding(ui.Dp(28), 0, ui.Dp(28), 0);
        return page;
    }

    View InflowsScreen()
    {
        List<View> content = [];
        var inflows = data?.Inflows ?? [];
        if (shared == null && !Syncing && data != null)
            content.Add(ui.Note(L.T("Чтобы создавать и отправлять документы, на компьютере откройте настройки и нажмите «Настройки для телефона».")));
        if (newLetters.Count > 0)
            content.Add(ui.Card(newLetters.Select(l => ui.Item("!", L.T("Новое письмо банка"), l.Company == "" ? l.Notice.Payer : l.Company,
                Money(l.Notice.Amount), l.Notice.Currency, () => _ = Guard(() => { Review(l.File.Bytes(), l); return Task.CompletedTask; }), warn: true))));
        if (inflows.Count == 0)
            content.Add(ui.Text(data == null || Syncing ? L.T("Загружаю…") : L.T("В папке InvoiceCreator пока нет приходов."), 15, ui.Mute, center: true));
        else
        {
            var year = inflows[0].Inflow.Month.Year;
            var notices = inflows.Where(d => d.Inflow.Month.Year == year).Select(d => d.Notice).OfType<BankNotice>();
            content.Add(ui.Total(L.F($"Получено за {year} год"), Sums(notices)).View);
            foreach (var month in inflows.GroupBy(d => d.Inflow.Month))
            {
                content.Add(ui.Head(Archive.MonthTitle(month.Key), Sums(month.Select(d => d.Notice).OfType<BankNotice>())));
                content.Add(ui.Card(month.Select(InflowRow)));
            }
        }
        return Page(L.T("Приходы"), content, status, nav: true, floating: ui.Round("+", L.T("Загрузить PDF банка"), Pick));
    }

    View InflowRow(InflowDetails d)
    {
        var inflow = d.Inflow;
        var mark = inflow.State switch { Archive.ToSend => "→", Archive.Answered => "!", "" => "·", _ => "✓" };
        return ui.Item(mark, inflow.Company == "" ? inflow.Title : inflow.Company,
            string.Join(" · ", new[] { inflow.Company == "" ? "" : inflow.Title, L.T(inflow.State) }.Where(s => s != "")),
            d.Notice is { } n ? $"+{Money(n.Amount)}" : "", d.Notice?.Currency ?? "",
            () => Open(() => InflowScreen(d)), inflow.State == Archive.Answered, income: true);
    }

    View InflowScreen(InflowDetails d)
    {
        List<View> content = [];
        if (d.Notice is { } n)
            content.Add(ui.Total(L.F($"{d.Inflow.Company} · письмо банка от {n.NoticeDate:dd.MM.yyyy}"), $"+{Money(n.Amount)} {n.Currency}").View);
        content.Add(ui.Route(
            (L.T("Письмо"), d.Incoming.Count > 0),
            (L.T("Документы"), d.Outgoing.Any(f => Archive.ParseInvoice(f.Name) != null)),
            (L.T("Отправлено"), d.Inflow.State is Archive.Sent or Archive.Credited or Archive.Answered)));
        foreach (var (title, files) in new[] { (L.T("В банк"), d.Outgoing), (L.T("Из банка"), d.Incoming) })
        {
            if (files.Count == 0) continue;
            content.Add(ui.Head(title));
            content.Add(ui.Card(files.Select(f => ui.Item(System.IO.Path.GetExtension(f.Name).TrimStart('.').ToUpperInvariant(),
                System.IO.Path.GetFileNameWithoutExtension(f.Name), "", click: () => OpenFile(f)))));
        }
        if (d.Letters.Count > 0)
        {
            content.Add(ui.Head(L.T("Переписка")));
            content.Add(ui.Card(d.Letters.Select(l => ui.Item("✉\uFE0E", l.Title, l.Message.Mime.Subject ?? "",
                click: () => Open(() => LetterScreen(l))))));
        }
        return Page(d.Inflow.Title, content, footer: CanSend(d) ? ui.Button(L.T("Отправить в банк"), () => _ = Guard(() => { Compose(d); return Task.CompletedTask; })) : null);
    }

    View LetterScreen(Letter letter)
    {
        var text = ui.Text(letter.Text);
        text.SetTextIsSelectable(true);
        text.SetPadding(ui.Dp(14), ui.Dp(14), ui.Dp(14), ui.Dp(14));
        List<View> content = [ui.Head(letter.Title), ui.Card([text])];
        if (letter.Files.Count > 0) content.Add(ui.Card(letter.Files.Select(f => ui.Item("📎", f.Name, ""))));
        return Page(letter.Message.Mime.Subject ?? "", content);
    }

    void OpenFile(DocumentFile file)
    {
        if (!file.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            Toast.MakeText(this, L.T("Пока открываются только PDF."), ToastLength.Short)!.Show();
            return;
        }
        var pages = ui.Column();
        Open(() =>
        {
            (pages.Parent as ViewGroup)?.RemoveView(pages);
            return Page(System.IO.Path.GetFileNameWithoutExtension(file.Name), [pages]);
        });
        _ = Guard(async () =>
        {
            var width = Math.Min(Resources!.DisplayMetrics!.WidthPixels, 1440);
            foreach (var bitmap in await Task.Run(() => RenderPages(file.FullPath, width)))
            {
                var image = new ImageView(this) { ContentDescription = file.Name };
                image.SetAdjustViewBounds(true);
                image.SetImageBitmap(bitmap);
                pages.AddView(image, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = ui.Dp(8) });
            }
        });
    }

    static List<Bitmap> RenderPages(string path, int width)
    {
        using var file = ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly)!;
        using var renderer = new PdfRenderer(file);
        List<Bitmap> pages = [];
        // shortcut: первые 20 страниц сразу в памяти; длиннее у этих документов не бывает.
        for (var i = 0; i < Math.Min(renderer.PageCount, 20); i++)
        {
            using var page = renderer.OpenPage(i)!;
            var bitmap = Bitmap.CreateBitmap(width, width * page.Height / page.Width, Bitmap.Config.Argb8888!)!;
            bitmap.EraseColor(Color.White);
            page.Render(bitmap, null, null, PdfRenderMode.ForDisplay);
            pages.Add(bitmap);
        }
        return pages;
    }

    View AccountsScreen()
    {
        List<View> content = [];
        var accounts = data?.Accounts ?? [];
        if (accounts.Count == 0)
            content.Add(ui.Text(data == null || Syncing ? L.T("Загружаю…") : L.T("Выписок в папке пока нет."), 15, ui.Mute, center: true));
        else
        {
            var (view, sum) = ui.Total(L.T("Всего в евро"), "…");
            content.Add(view);
            _ = ShowTotal(accounts, sum);
            content.Add(ui.Card(accounts.Select(a => AccountCard(a, () => Open(() => AccountScreen(a))))));
            content.Add(ui.Button("Zenmoney", () => _ = Once(SendToZenmoney)));
            content.AddRange(Operations(accounts, 3));
        }
        foreach (var error in data?.Errors ?? []) content.Add(ui.Text(error, 13, ui.Warn));
        return Page(L.T("Счета"), content, status, nav: true);
    }

    static async Task ShowTotal(List<BankAccount> accounts, TextView sum)
    {
        try
        {
            Dictionary<string, decimal> rates = [];
            foreach (var code in accounts.Select(a => a.Last.Currency).Append("EUR").Distinct()) rates[code] = (await Online.Rate(code)).Dinars;
            sum.Text = $"{Money(Accounts.Total(accounts, "EUR", c => rates[c]))} €";
        }
        catch (Exception) { sum.Text = "—"; } // без курса остатки по счетам всё равно видны
    }

    View AccountCard(BankAccount a, Action? click) =>
        ui.Item(a.Last.Currency == "EUR" ? "€" : a.Last.Currency, $"{a.TypeText} · {a.Last.Currency}", a.Number, Money(a.Last.After), click: click);

    View AccountScreen(BankAccount account)
    {
        List<View> content = [ui.Card([AccountCard(account, null)])];
        if (account.Gaps != "") content.Add(ui.Text(account.Gaps, 13, ui.Warn));
        content.AddRange(Operations([account], null));
        return Page($"{account.TypeText} · {account.Last.Currency}", content);
    }

    IEnumerable<View> Operations(List<BankAccount> accounts, int? months) => accounts
        .SelectMany(a => a.History(a.Start(months)).SelectMany(day => day.Rows.Select(row => (a.Last.Currency, row))))
        .GroupBy(x => x.row.Operation.Date).OrderByDescending(g => g.Key)
        .SelectMany(day => new[]
        {
            ui.Head(day.Key.ToString("d MMMM yyyy", L.Culture)),
            ui.Card(day.Select(x =>
            {
                var o = x.row.Operation;
                var mark = x.row.Kind switch
                {
                    OperationKind.Income => "↓", OperationKind.Exchange => "⇄", OperationKind.Tax => "§",
                    OperationKind.Fee => "%", OperationKind.Cash => "¤", _ => "↑",
                };
                return ui.Item(mark, o.Counterparty == "" ? x.row.KindText : o.Counterparty, o.Counterparty == "" ? o.Purpose : x.row.KindText,
                    x.row.Amount, x.Currency, income: x.row.IsIncome);
            })),
        });

    View SettingsScreen()
    {
        var version = typeof(MainActivity).Assembly.GetName().Version!.ToString();
        return Page(L.T("Настройки"),
        [
            ui.Card([
                ui.Item("@", L.T("Аккаунт Google"), saved.GetString("email", "")!),
                ui.Item("⟳", L.T("Последняя синхронизация"), saved.GetString("synced", L.T("ещё не было"))!),
                ui.Item("⚙\uFE0E", L.T("Настройки с компьютера"), shared == null ? L.T("не получены") : string.Join(", ", shared.Settings.Clients.Select(c => c.Name))),
                ui.Item("v", L.T("Версия"), version),
            ]),
            ui.Button(L.T("Синхронизировать"), () => _ = Guard(Sync)),
            ui.Text(L.T("Документы общие с компьютером: папка InvoiceCreator в Google Drive."), 13, ui.Mute, center: true),
        ], status, nav: true);
    }
}
