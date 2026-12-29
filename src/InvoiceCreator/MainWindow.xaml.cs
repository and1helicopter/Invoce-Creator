using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace InvoiceCreator;

public partial class MainWindow : Window
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    static readonly (string Key, string Light, string Dark)[] Colors =
    [
        ("Bg", "#ffffff", "#131217"), ("Surface", "#f5f4fa", "#211f29"), ("Fg", "#17161c", "#f4f3f8"),
        ("Muted", "#696775", "#a9a6b8"), ("Accent", "#3b57d9", "#93a5ff"), ("OnAccent", "#ffffff", "#131217"),
        ("Mine", "#e3e8fd", "#2a3161"), ("Nav", "#d92f2b", "#ff716c"),
        ("Line", "#dedbea", "#3a3746"), ("Error", "#c4262e", "#ff8a8a"),
        ("Green", "#08b783", "#2bd49c"), ("GreenFill", "#c9f8e5", "#123d31"), ("GreenText", "#067a58", "#4fdcae"),
    ];

    Settings settings;
    Settings draft = new();
    BankNotice? notice;
    Inflow? refill;
    byte[] bankPdf = [];
    string currency = "EUR";
    bool darkTheme;
    double zoom = 1;
    internal MainWindow? reopened;
    string createdFolder = "";
    string shownFiles = "";
    (string Name, byte[] Bytes, string? Path) previewed = ("", [], null);
    ArchiveNode? shownNode;
    ObservableCollection<Signature> signatures = [];
    FrameworkElement previousView;

    public MainWindow(Settings settings, Func<string, IMailbox>? openMailbox = null)
    {
        this.settings = settings;
        this.openMailbox = openMailbox ?? (address => new GmailBox(GmailBox.DefaultFolder, address));
        L.Use(settings.Language);
        Documents.Use(settings);
        InitializeComponent();
        Language = XmlLanguage.GetLanguage(L.Culture.Name);
        LanguagePicker.ItemsSource = L.Languages;
        previousView = ArchiveView;
        AccountList.Items.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(BankAccount.Bank)));
        ApplyTheme(settings.DarkTheme);
        // До показа окна WPF запоминает ThemeMode, но стили элементов не подключает.
        Loaded += (_, _) => ApplyTheme(darkTheme);
        Try(() => ShowHome());
    }

    internal void ApplyTheme(bool dark)
    {
        ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        foreach (var (key, light, night) in Colors)
            Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
        LightButton.Style = (Style)Resources[dark ? typeof(Button) : "Primary"];
        DarkButton.Style = (Style)Resources[dark ? "Primary" : typeof(Button)];
        darkTheme = dark;
    }

    /// <summary>Тексты разметки читаются при создании окна, поэтому смена языка открывает новое.</summary>
    void Reopen()
    {
        reopened = new MainWindow(settings, openMailbox) { WindowStartupLocation = WindowStartupLocation.Manual, Left = Left, Top = Top,
            Width = Width, Height = Height, WindowState = WindowState, ShowActivated = ShowActivated, ShowInTaskbar = ShowInTaskbar };
        reopened.Show();
        if (Application.Current != null) Application.Current.MainWindow = reopened;
        Close();
        _ = reopened.CheckMail();
    }

    internal void ShowView(FrameworkElement view)
    {
        if (view.Visibility != Visibility.Visible) ClosePreview();
        foreach (var v in new FrameworkElement[] { UploadView, ReviewView, SettingsView, ArchiveView, AccountsView })
            v.Visibility = v == view ? Visibility.Visible : Visibility.Collapsed;
        NavSettings.Tag = view == SettingsView;
        NavAccounts.Tag = view == AccountsView;
        NavArchive.Tag = view != SettingsView && view != AccountsView;
        UpdateBanner();
        ShowMessage("");
    }

    internal void ShowMessage(string text)
    {
        Message.Text = text;
        MessageBar.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    void Try(Action action)
    {
        try { action(); }
        catch (UserException e) { ShowMessage(e.Message); }
        catch (Exception e) { ShowMessage(L.T("Не получилось: ") + e.Message); }
    }

    internal void Refill(Inflow inflow) => Try(() => LoadBankFile(Documents.FindOriginal(inflow.Folder)
        ?? throw new UserException(L.T("В папке нет исходного письма банка (файл «… empty.pdf»). Добавьте его и повторите.")), inflow));

    /// <summary>Открывает письмо банка; выписку личного счёта вместо этого загружает в счета.</summary>
    internal void LoadBankFile(string path, Inflow? inflow = null) => Try(() =>
    {
        var bytes = File.ReadAllBytes(path);
        if (inflow == null && Statement.Read(bytes) is { From: not null }) _ = ImportStatements([path], CurrentBank);
        else LoadBankPdf(bytes, inflow, null);
    });

    Bank CurrentBank => settings.Banks.FirstOrDefault(b => b.Name == (AccountList.SelectedItem as BankAccount)?.Bank) ?? settings.Banks[0];

    internal async Task ImportStatements(string[] files, Bank bank)
    {
        var folder = settings.PersonalFolder(bank);
        List<string> errors = [];
        foreach (var file in files)
            try
            {
                if (folder == "") throw new UserException(L.T("Укажите в настройках банка папку для личных выписок."));
                var bytes = File.ReadAllBytes(file);
                if (Statement.Read(bytes) is not { From: not null } list) throw new UserException(L.T("Это не список операций по счёту."));
                Accounts.Import(folder, bytes, list);
            }
            catch (Exception e) { errors.Add($"{Path.GetFileName(file)}: {e.Message}"); }
        await ShowAccounts();
        if (errors.Count > 0) ShowMessage(string.Join("\n", errors));
        await CopyDocuments();
    }

    void OnImportStatement(object sender, RoutedEventArgs e)
    {
        async void Pick(Bank bank)
        {
            var dialog = new OpenFileDialog { Filter = "PDF|*.pdf", Multiselect = true };
            if (dialog.ShowDialog(this) == true) await ImportStatements(dialog.FileNames, bank);
        }
        if (settings.Banks.Count == 1)
        {
            Pick(settings.Banks[0]);
            return;
        }
        var menu = new ContextMenu { PlacementTarget = (Button)sender };
        foreach (var bank in settings.Banks)
        {
            var item = new MenuItem { Header = new TextBlock { Text = bank.Name } };
            item.Click += (_, _) => Pick(bank);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void LoadBankPdf(byte[] pdf, Inflow? inflow, MailMessage? letter)
    {
        var read = BankNotice.Read(pdf);
        var d = InvoiceData.From(read);
        notice = read;
        refill = inflow;
        bankLetter = letter;
        bankPdf = pdf;
        currency = d.Currency;
        AmountLabel.Content = L.F($"Сумма, {currency}");
        Payer.Text = read.Payer;
        Number.Text = inflow is { Number: not "" } ? inflow.Number : d.Number;
        InvoiceDate.SelectedDate = ToDateTime(d.Date);
        PeriodFrom.SelectedDate = ToDateTime(d.PeriodFrom);
        PeriodTo.SelectedDate = ToDateTime(d.PeriodTo);
        NoticeDate.SelectedDate = ToDateTime(d.NoticeDate);
        Amount.Text = d.Amount.ToString("N2", Ru);
        ShowView(ReviewView);
        ClientPicker.ItemsSource = settings.Clients;
        ClientPicker.SelectedItem = settings.Clients.FirstOrDefault(c => c.Name.Equals(inflow?.Company, StringComparison.OrdinalIgnoreCase))
            ?? settings.FindClient(read.Payer);
        UpdatePlan();
        ShowWarnings();
    }

    void ShowWarnings()
    {
        if (notice is null) return;
        List<string> warnings = [];
        if (refill != null)
            warnings.Add(L.T("Даты и сумма взяты из письма банка. Если раньше вы меняли их вручную, исправьте снова."));
        if (refill is { Number: not "" } && notice.InvoiceNumber is { } bankNumber && bankNumber != refill.Number)
            warnings.Add(L.F($"В письме банка инвойс № {bankNumber}, а в архиве № {refill.Number}. Проверьте номер."));
        if (notice.InvoiceNumber is null || notice.InvoiceDate is null)
            warnings.Add(L.T("Банк не указал номер или дату инвойса. Проверьте их вручную."));
        if (ClientPicker.SelectedItem is not Client client)
            warnings.Add(L.T("Плательщик не найден среди заказчиков. Выберите заказчика или добавьте его профиль в настройках."));
        else
        {
            if (!notice.Payer.Contains(client.Name, StringComparison.OrdinalIgnoreCase))
                warnings.Add(L.F($"В письме банка другой плательщик, не {client.Name}."));
            if (File.Exists(client.TemplatePath)
                && !Documents.ReadText(client.TemplatePath).Contains(client.Name, StringComparison.OrdinalIgnoreCase))
                warnings.Add(L.F($"В шаблоне инвойса не найдено название {client.Name}. Проверьте, тот ли это шаблон."));
        }
        if (notice.Commission != 0)
            warnings.Add(L.F($"Удержана комиссия {notice.Commission.ToString("N2", Ru)}. Сверьте сумму инвойса."));
        ShowMessage(string.Join("\n", warnings));
    }

    InvoiceData ReadForm()
    {
        var text = string.Concat(Amount.Text.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.');
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            || decimal.Round(amount, 2) != amount)
            throw new UserException(L.T("Сумма указана неверно. Пример: 1 234,56"));
        return new(Number.Text.Trim(), Date(InvoiceDate), Date(PeriodFrom), Date(PeriodTo), amount, currency, Date(NoticeDate));
    }

    static DateOnly Date(DatePicker p) =>
        p.SelectedDate is { } d ? DateOnly.FromDateTime(d) : throw new UserException(L.T("Заполните все даты."));

    static DateTime ToDateTime(DateOnly d) => d.ToDateTime(TimeOnly.MinValue);

    /// <summary>Перезаполнение остаётся в своей папке, пока не изменился месяц инвойса.</summary>
    string TargetFolder(InvoiceData d, Client c) =>
        refill is { } r && (r.Month.Year, r.Month.Month) == (d.Date.Year, d.Date.Month)
            ? r.Folder : Path.Combine(c.OutputRoot, Documents.FolderName(d, c));

    void UpdatePlan()
    {
        if (ClientPicker.SelectedItem is not Client client || InvoiceDate.SelectedDate is not { } date || notice is null)
        {
            Folder.Text = "";
            PlannedFiles.ItemsSource = null;
            return;
        }
        Folder.Text = Path.GetFileName(TargetFolder(
            InvoiceData.From(notice) with { Number = Number.Text.Trim(), Date = DateOnly.FromDateTime(date) }, client));
        PlannedFiles.ItemsSource = Documents.FileNames(Number.Text.Trim(), client);
    }

    internal void Create(Func<string, bool> confirmOverwrite) => Try(() =>
    {
        if (ClientPicker.SelectedItem is not Client client) throw new UserException(L.T("Выберите заказчика."));
        var d = ReadForm();
        Documents.Validate(d, client);
        var folder = TargetFolder(d, client);
        var files = Documents.FilePaths(folder, d.Number, client);
        var inPlace = folder == refill?.Folder;
        var existing = files.Skip(inPlace ? 1 : 0).Where(File.Exists).Select(Path.GetFileName).ToList();
        // Инвойс со старым номером или заказчиком иначе остался бы в архиве вторым приходом.
        var stale = inPlace ? refill!.Documents().FirstOrDefault(f => !Archive.IsIncoming(f) && Archive.ParseInvoice(Path.GetFileName(f)) != null
            && !Path.GetFileName(f).Equals(Documents.InvoiceFile(d.Number, client), StringComparison.OrdinalIgnoreCase)) : null;
        var question = L.F($"В папке {Path.GetFileName(folder)} уже есть:\n\n{string.Join("\n", existing)}\n\nЗаменить?");
        if (stale != null) question += L.F($"\n\nСтарый инвойс будет удалён:\n{Path.GetFileName(stale)}");
        if ((existing.Count > 0 || stale != null) && !confirmOverwrite(question)) return;

        createdFolder = Documents.Create(bankPdf, d, client, inPlace ? folder : null);
        if (stale != null) File.Delete(stale);
        if (bankLetter is { } letter)
        {
            Archive.SaveLetter(createdFolder, letter, LetterKind.Bank);
            newLetters.RemoveAll(l => l.Message == letter);
        }
        drafts.Remove(createdFolder);
        prepared.Add(createdFolder);
        ShowHome(createdFolder);
        if (refill != null && !inPlace)
            ShowMessage(L.F($"Месяц инвойса изменился. Старые документы остались в папке {Path.GetFileName(refill.Folder)}."));
        _ = CheckMail();
    });

    void OnCreate(object sender, RoutedEventArgs e) => Create(Confirm);

    List<string> Roots => settings.Clients.Select(c => c.OutputRoot).ToList();

    /// <summary>Открывает приходы на нужной папке или письме, без них — на том, что ждёт действия, или на последнем месяце.</summary>
    internal void ShowHome(string? folder = null, string? letter = null, bool keepDetails = false)
    {
        var inflows = Archive.Scan(Roots);
        var tree = Archive.BuildTree(inflows);
        var waiting = Archive.ActionNode(inflows, newLetters);
        if (tree.Count == 0 && waiting == null && otherLetters.Count == 0)
        {
            ArchiveTree.ItemsSource = null;
            ShowView(UploadView);
            return;
        }
        var paths = (from m in tree from c in m.Children from i in c.Children select new[] { m, c, i }).ToList();
        var letters = waiting?.Children.Select(c => new[] { waiting, c }).ToList() ?? [];
        var others = otherLetters.Count == 0 ? null : new ArchiveNode(Archive.OthersTitle, [], [], state: L.F($"Всего: {otherLetters.Count}"), others: otherLetters);
        var path = letters.FirstOrDefault(p => letter != null && p[1].NewLetters.Any(l => l.Message.Id == letter))
            ?? paths.FirstOrDefault(p => folder != null && p[2].Inflows[0].Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))
            ?? (keepDetails && shownNode?.Title == Archive.OthersTitle && others != null ? new[] { others } : null)
            ?? letters.FirstOrDefault() ?? paths.FirstOrDefault() ?? [others!];
        foreach (var parent in path[..^1]) parent.IsExpanded = true;
        path[^1].IsSelected = true;
        // Перерисовка сбила бы прокрутку и курсор в черновике, если в папке ничего не изменилось.
        var unchanged = keepDetails && FilesOf(path[^1]) == shownFiles;
        if (unchanged) shownNode = path[^1];
        ArchiveTree.ItemsSource = new[] { waiting }.Concat(tree).Append(others).OfType<ArchiveNode>().ToList();
        ShowView(ArchiveView);
        if (!unchanged) ShowDetails(path[^1]);
    }

    void RefreshHome()
    {
        var message = Message.Text;
        ShowHome(shownNode?.Inflows.FirstOrDefault()?.Folder, shownNode?.NewLetters.FirstOrDefault()?.Message.Id, keepDetails: true);
        ShowMessage(message);
    }

    static string FilesOf(ArchiveNode node) =>
        string.Join("|", node.Inflows.SelectMany(i => Archive.Files(i.Folder)).Concat(node.NewLetters.Select(l => l.Message.Id)).Concat(node.Others.Select(l => l.Message.Id)));

    async void ShowDetails(ArchiveNode node)
    {
        ArchiveTitle.Text = node.Title is Archive.ActionTitle or Archive.OthersTitle ? node.Caption
            : node.Inflows.Count > 0 ? Archive.MonthTitle(node.Inflows[0].Month) : L.T("Новое письмо банка");
        shownNode = node;
        UpdateBanner();
        try
        {
            var files = FilesOf(node);
            var details = await Task.Run(() => node.Inflows.Select(InflowDetails.Load).ToList());
            if (shownNode != node) return;
            ArchiveDetails.ItemsSource = node.NewLetters.Concat<object>(node.Others).Concat(details.Select(d => d with { Reply = DraftFor(d) })).ToList();
            shownFiles = files;
        }
        catch (Exception e)
        {
            if (shownNode != node) return;
            ArchiveDetails.ItemsSource = null;
            ShowMessage(L.T("Не получилось прочитать папку: ") + e.Message);
        }
    }

    /// <summary>Показывает PDF справа от писем или счёта. У вложения из письма нет пути: его можно только сохранить.</summary>
    internal async Task Preview(string name, byte[] bytes, string? path)
    {
        previewed = (name, bytes, path);
        PreviewTitle.Text = name;
        PreviewPages.ItemsSource = null;
        PreviewOpen.Visibility = path != null ? Visibility.Visible : Visibility.Collapsed;
        PreviewScroll.ScrollToTop();
        ShowMessage("");
        if (PreviewView.Visibility != Visibility.Visible)
        {
            PreviewView.Visibility = PreviewSplitter.Visibility = Visibility.Visible;
            PreviewColumn.Width = new(1, GridUnitType.Star);
            FitPreview();
        }
        try
        {
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) throw new UserException(L.T("Здесь показываются только PDF. Сохраните файл или откройте его в другой программе."));
            var pages = await PdfPages.Render(bytes);
            if (previewed.Bytes == bytes) PreviewPages.ItemsSource = pages;
        }
        catch (UserException e) { ShowMessage(e.Message); }
        catch (Exception e) { ShowMessage(L.T("Не получилось показать файл: ") + e.Message); }
    }

    void OnArchiveSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not ArchiveNode node || node == shownNode) return;
        DetailsScroll.ScrollToTop();
        ShowDetails(node);
    }

    void OnArchive(object sender, RoutedEventArgs e) => Try(() => ShowHome(createdFolder == "" ? null : createdFolder));

    async void OnOpenDocument(object sender, RoutedEventArgs e) => await PreviewFile(((DocumentFile)((Button)sender).DataContext).FullPath);

    async Task PreviewFile(string path)
    {
        byte[]? bytes = null;
        Try(() => bytes = File.ReadAllBytes(path));
        if (bytes != null) await Preview(Path.GetFileName(path), bytes, path);
    }

    void OnPreviewClose(object sender, RoutedEventArgs e) => ClosePreview();

    void ClosePreview()
    {
        PreviewView.Visibility = PreviewSplitter.Visibility = Visibility.Collapsed;
        PreviewPages.ItemsSource = null;
        ViewColumn.Width = new(1, GridUnitType.Star);
        PreviewColumn.Width = new(0);
        FitPreview();
    }

    /// <summary>В узком окне список слева уступает место документу.</summary>
    void FitPreview() => ArchiveSidebar.Visibility = AccountsSidebar.Visibility =
        PreviewView.Visibility == Visibility.Visible && ActualWidth < 1360 ? Visibility.Collapsed : Visibility.Visible;

    void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => FitPreview();

    void OnPreviewSizeChanged(object sender, SizeChangedEventArgs e) => SetZoom(zoom);

    void OnZoomIn(object sender, RoutedEventArgs e) => SetZoom(zoom * 1.25);

    void OnZoomOut(object sender, RoutedEventArgs e) => SetZoom(zoom / 1.25);

    void SetZoom(double value)
    {
        zoom = Math.Clamp(value, 0.5, 4);
        PreviewPages.Width = Math.Max(100, PreviewScroll.ActualWidth - 50) * zoom;
    }

    internal async Task ShowAccounts()
    {
        ShowView(AccountsView);
        SelectAccountsTab(0);
        await UpdateAccounts();
    }

    /// <summary>Перечитывает выписки, обновляет файл для Zenmoney и открытый экран счетов.</summary>
    async Task UpdateAccounts()
    {
        try
        {
            var (accounts, errors) = await LoadAccounts();
            if (!AccountsView.IsVisible) return;
            if (errors.Count > 0) ShowMessage(string.Join("\n", errors));
            var chosen = (AccountList.SelectedItem as BankAccount)?.Last.Account;
            // Проверка почты чаще всего ничего не приносит: перерисовка сбила бы прокрутку.
            static IEnumerable<object> Seen(List<BankAccount> list) => list.Select(a => (object)(a.Last.Account, a.Bank, a.Statements.Count, a.Last.Date, a.Last.After, a.Gaps));
            if (AccountList.ItemsSource is List<BankAccount> shown && Seen(shown).SequenceEqual(Seen(accounts))) accounts = shown;
            else
            {
                AccountList.ItemsSource = accounts;
                AccountList.SelectedItem = accounts.FirstOrDefault(a => a.Last.Account == chosen) ?? accounts.FirstOrDefault();
                NoAccounts.Visibility = accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                TotalPanel.Visibility = accounts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        catch (Exception e) { ShowMessage(L.T("Не получилось прочитать выписки: ") + e.Message); }
        await UpdateTotal();
    }

    Task<(List<BankAccount> Accounts, List<string> Errors)> LoadAccounts()
    {
        var (roots, profiles) = (Roots, settings);
        return Task.Run(() =>
        {
            var read = Accounts.Load(roots, profiles.Banks.Select(profiles.PersonalFolder).Where(f => f != ""));
            read.Accounts = read.Accounts.Select(a => a with { Bank = profiles.BankAt(a.Statements[^1].Path).Name })
                .OrderBy(a => profiles.Banks.ToList().FindIndex(b => b.Name == a.Bank)).ToList();
            if (read.Errors.Count == 0 && roots.Count > 0) Zenmoney.Save(Accounts.Folder(roots[0]), read.Accounts);
            return read;
        });
    }

    async void OnTotalCurrencyChanged(object sender, SelectionChangedEventArgs e) => await UpdateTotal();

    async Task UpdateTotal()
    {
        if (AccountList?.ItemsSource is not List<BankAccount> { Count: > 0 }) return;
        Dictionary<string, Rate> rates = [];
        var error = "";
        try
        {
            foreach (var code in ((List<BankAccount>)AccountList.ItemsSource).Select(a => a.Last.Currency).Append("EUR").Distinct()) rates[code] = await Online.Rate(code);
        }
        catch (Exception e) { error = e.Message; }
        // Пока курс загружался, могли прийти выписки или смениться валюта.
        var accounts = (List<BankAccount>)AccountList.ItemsSource;
        var chosen = TotalCurrency.SelectedIndex == 1 ? "RSD" : "EUR";
        if (error == "" && accounts.All(a => rates.ContainsKey(a.Last.Currency)))
        {
            rates.TryAdd("RSD", new(1, rates["EUR"].Date));
            TotalSum.Text = $"{Accounts.Total(accounts, chosen, c => rates[c].Dinars).ToString("N2", Ru)} {chosen}";
            TotalRate.Text = L.F($"Курс НБС на {rates["EUR"].Date:dd.MM.yyyy}:\n1 EUR = {rates["EUR"].Dinars.ToString("0.00##", Ru)} RSD");
        }
        else (TotalSum.Text, TotalRate.Text) = ("—", L.T("Не удалось узнать курс: ") + error);
    }

    async void OnAccounts(object sender, RoutedEventArgs e) => await ShowAccounts();

    void OnAccountChanged(object sender, SelectionChangedEventArgs e)
    {
        AccountScroll.ScrollToTop();
        ShowAccount();
    }

    void OnPeriodChanged(object sender, SelectionChangedEventArgs e) => ShowAccount();

    void ShowAccount()
    {
        AccountDetails.Visibility = AccountList.SelectedItem != null ? Visibility.Visible : Visibility.Collapsed;
        if (AccountList.SelectedItem is not BankAccount account) return;
        AccountDetails.DataContext = account;
        var from = account.Start(PeriodPicker.SelectedIndex switch { 0 => 1, 1 => 3, 2 => 12, _ => null });
        Chart.Points = account.Balances(from);
        AccountIncome.Text = account.Turnover(from, 1);
        AccountExpense.Text = account.Turnover(from, -1);
        AccountHistory.ItemsSource = account.History(from);
    }

    bool selectingTab;

    void SelectAccountsTab(int index)
    {
        selectingTab = true;
        AccountsTab.SelectedIndex = index;
        selectingTab = false;
        AccountsContent.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        ZenmoneyView.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    async void OnAccountsTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!selectingTab) await (AccountsTab.SelectedIndex == 1 ? ShowZenmoney() : ShowAccounts());
    }

    internal async Task ShowZenmoney()
    {
        ShowView(AccountsView);
        ClosePreview();
        SelectAccountsTab(1);
        ZenmoneyView.Loading();
        try
        {
            var (accounts, errors) = await LoadAccounts();
            if (errors.Count > 0) ShowMessage(string.Join("\n", errors));
            await ZenmoneyView.Load(accounts);
        }
        catch (Exception e)
        {
            await ZenmoneyView.Load([]);
            ShowMessage(L.T("Не получилось прочитать выписки: ") + e.Message);
        }
    }

    internal void OpenZenmoneySettings()
    {
        OpenSettings();
        UpdateLayout();
        ZenSettings.BringIntoView();
    }

    async Task<ZenState> ReadZenState() => await new ProtectedStore(ZenmoneyView.Folder).GetAsync<ZenState>("zenmoney") ?? new();

    async Task UpdateZenSettings(string status = "")
    {
        var connected = (await ReadZenState()).Token != "";
        TokenPanel.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        ZenDisconnect.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        ZenStatus.Text = status != "" ? status : connected ? L.T("Zenmoney подключён") : "";
    }

    /// <summary>Токен сохраняется сразу и только после того, как Zenmoney его принял.</summary>
    internal async Task ConnectZenmoney(string token)
    {
        ZenSettings.IsEnabled = false;
        var error = "";
        try
        {
            if (token == "") throw new UserException(L.T("Вставьте токен."));
            ZenStatus.Text = L.T("Связываюсь с Zenmoney…");
            await ZenmoneyView.Post(token, ZenmoneyApi.Request(0));
            await SaveZenToken(token);
            ZenToken.Clear();
        }
        catch (UserException e) { error = e.Message; }
        catch (Exception e) { error = L.T("Не получилось: ") + e.Message; }
        await UpdateZenSettings(error);
        ZenSettings.IsEnabled = true;
    }

    async Task SaveZenToken(string token)
    {
        var state = await ReadZenState();
        state.Token = token;
        await new ProtectedStore(ZenmoneyView.Folder).StoreAsync("zenmoney", state);
    }

    async void OnConnectZenmoney(object sender, RoutedEventArgs e) => await ConnectZenmoney(ZenToken.Password.Trim());

    async void OnDisconnectZenmoney(object sender, RoutedEventArgs e)
    {
        try { await SaveZenToken(""); }
        catch (Exception x) { ShowMessage(L.T("Не получилось: ") + x.Message); }
        await UpdateZenSettings();
    }

    void OnOpenStatements(object sender, RoutedEventArgs e) => Open(AccountList.SelectedItem is BankAccount { Personal: true } personal
        ? Path.GetDirectoryName(personal.Statements[^1].Path)! : Accounts.Folder(Roots[0]));

    async void OnOpenStatement(object sender, RoutedEventArgs e) => await PreviewFile(((AccountRow)((Button)sender).DataContext).Path);

    void OnPreviewOpen(object sender, RoutedEventArgs e) => Open(previewed.Path!);

    void OnPreviewSave(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = previewed.Name, Filter = L.T("Все файлы|*.*") };
        if (dialog.ShowDialog(this) == true) Try(() => File.WriteAllBytes(dialog.FileName, previewed.Bytes));
    }

    void OnOpenInflowFolder(object sender, RoutedEventArgs e) => Open(((InflowDetails)((Button)sender).DataContext).Inflow.Folder);

    void OnRefill(object sender, RoutedEventArgs e) => Refill(((InflowDetails)((Button)sender).DataContext).Inflow);

    void OnAddDocuments(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var dialog = new OpenFileDialog { Filter = L.T("Все файлы|*.*"), Multiselect = true };
        if (dialog.ShowDialog(this) == true) AddDocuments(((InflowDetails)button.DataContext).Inflow, (string)button.Tag == "in", dialog.FileNames, Confirm);
    }

    internal void AddDocuments(Inflow inflow, bool incoming, string[] files, Func<string, bool> confirmOverwrite)
    {
        ShowMessage("");
        var folder = incoming ? Path.Combine(inflow.Folder, Archive.Incoming) : Archive.OutgoingFolder(inflow.Folder);
        Try(() => Archive.AddDocuments(folder, files, confirmOverwrite));
        if (!incoming && drafts.TryGetValue(inflow.Folder, out var draft))
            foreach (var file in files.Select(f => new DocumentFile(Path.Combine(folder, Path.GetFileName(f)))).Where(f => File.Exists(f.FullPath)).Except(draft.Files).ToList())
                draft.Files.Add(file);
        if (shownNode != null) ShowDetails(shownNode);
        _ = CopyDocuments();
    }

    void Open(string path) => Try(() => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));

    bool Confirm(string text) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    void OnClientChanged(object sender, SelectionChangedEventArgs e) => Try(() =>
    {
        UpdatePlan();
        ShowWarnings();
    });

    void OnFieldChanged(object sender, TextChangedEventArgs e) => UpdatePlan();

    void OnInvoiceDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (InvoiceDate.SelectedDate is { } date)
        {
            PeriodFrom.SelectedDate = new DateTime(date.Year, date.Month, 1);
            PeriodTo.SelectedDate = new DateTime(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));
        }
        UpdatePlan();
    }

    void OnPickBankFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "PDF|*.pdf" };
        if (dialog.ShowDialog(this) == true) LoadBankFile(dialog.FileName);
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        // Событие Preview: иначе текстовые поля отвергают файл раньше окна.
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        e.Handled = true;
        if (AccountsView.IsVisible) _ = ImportStatements(files, CurrentBank);
        else LoadBankFile(files[0]);
    }

    void OnRestart(object sender, RoutedEventArgs e) => ShowView(UploadView);

    void OnSettings(object sender, RoutedEventArgs e) => OpenSettings();

    internal void OpenSettings()
    {
        if (SettingsView.Visibility == Visibility.Visible) return;
        previousView = new FrameworkElement[] { UploadView, ReviewView, AccountsView, ArchiveView }.First(v => v.Visibility == Visibility.Visible);
        draft = settings.Copy();
        BankPicker.ItemsSource = null;
        // Список подписей меняется, пока профиль не выбран: иначе сброс выбора записал бы в профиль пустую подпись.
        ClientList.ItemsSource = null;
        signatures = new(Signatures.List(draft.Clients.SelectMany(c => new[] { c.NoticeSignaturePath, c.SignaturePath })));
        NoticeSignaturePicker.ItemsSource = SignaturePicker.ItemsSource = signatures;
        OwnerPanel.DataContext = draft;
        BankPicker.ItemsSource = draft.Banks;
        BankPicker.SelectedItem = draft.BankOf(draft.Clients.ElementAtOrDefault(settings.Clients.IndexOf((ClientPicker.SelectedItem as Client)!)) ?? draft.Clients.FirstOrDefault() ?? new());
        ShowBankClients();
        BackupList.ItemsSource = draft.BackupFolders;
        LanguagePicker.SelectedValue = L.Find(settings.Language);
        if (draft.Clients.ElementAtOrDefault(settings.Clients.IndexOf((ClientPicker.SelectedItem as Client)!)) is { } chosen) ClientList.SelectedItem = chosen;
        UpdateClientEditor();
        ShowView(SettingsView);
        ZenToken.Clear();
        _ = UpdateZenSettings();
    }

    void OnSaveSettings(object sender, RoutedEventArgs e) => SaveSettings(s => s.Save());

    internal void SaveSettings(Action<Settings> save) => Try(() =>
    {
        draft.ValidateClients();
        var updated = draft with { DarkTheme = darkTheme, Language = (string)LanguagePicker.SelectedValue };
        save(updated);
        var languageChanged = updated.Language != L.Find(settings.Language);
        settings = updated;
        Documents.Use(settings);
        if (languageChanged)
        {
            Reopen();
            return;
        }
        drafts.Clear();
        var errors = Archive.Migrate(Roots);
        CloseSettings();
        if (errors.Count > 0) ShowMessage(string.Join("\n", errors));
        _ = CheckMail();
    });

    internal void OnCancelSettings(object sender, RoutedEventArgs e)
    {
        ApplyTheme(settings.DarkTheme);
        CloseSettings();
    }

    void CloseSettings()
    {
        var chosen = (ClientPicker.SelectedItem as Client)?.Name;
        if (previousView == ArchiveView || previousView == UploadView) ShowHome(shownNode?.Inflows.FirstOrDefault()?.Folder);
        else if (previousView == AccountsView) _ = AccountsTab.SelectedIndex == 1 ? ShowZenmoney() : ShowAccounts();
        else ShowView(previousView);
        ClientPicker.ItemsSource = settings.Clients;
        ClientPicker.SelectedItem = settings.Clients.FirstOrDefault(c => c.Name == chosen)
            ?? settings.FindClient(notice?.Payer ?? "");
        if (previousView == ReviewView) ShowWarnings();
    }

    Bank EditedBank => (Bank)BankPicker.SelectedItem;

    void ShowBankClients()
    {
        var bank = EditedBank;
        ClientList.ItemsSource = new System.Windows.Data.ListCollectionView(draft.Clients) { Filter = c => draft.BankOf((Client)c) == bank };
        ClientList.SelectedIndex = ClientList.Items.Count > 0 ? 0 : -1;
        PersonalFolder.DataContext = bank;
        BankName.DataContext = bank;
        UpdateClientEditor();
    }

    void UpdateClientEditor()
    {
        var personal = AccountKind.SelectedIndex == 1;
        ClientPanel.Visibility = personal ? Visibility.Collapsed : Visibility.Visible;
        PersonalEditor.Visibility = personal ? Visibility.Visible : Visibility.Collapsed;
        ClientEditor.Visibility = !personal && ClientList.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (EditedBank is { } bank) PersonalDefault.Text = draft.PersonalFolder(bank);
    }

    void OnBankChanged(object sender, SelectionChangedEventArgs e)
    {
        ProfileScroll?.ScrollToTop();
        if (BankPicker.SelectedItem != null && ClientList.ItemsSource != null) ShowBankClients();
    }

    void OnAccountKindChanged(object sender, SelectionChangedEventArgs e)
    {
        ProfileScroll?.ScrollToTop();
        if (BankPicker?.SelectedItem != null) UpdateClientEditor();
    }

    void OnBankRenamed(object sender, RoutedEventArgs e) => BankPicker.Items.Refresh();

    void OnAddBank(object sender, RoutedEventArgs e) => AddBank();

    internal void AddBank()
    {
        var bank = new Bank { Id = Guid.NewGuid().ToString("N"), Name = L.T("Новый банк") };
        draft.Banks.Add(bank);
        BankPicker.SelectedItem = bank;
    }

    void OnRemoveBank(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (draft.Banks.Count == 1 || ClientList.Items.Count > 0) throw new UserException(L.T("Удалить можно только банк без заказчиков, и не последний."));
        draft.Banks.Remove(EditedBank);
        BankPicker.SelectedIndex = 0;
    });

    internal void AddClient(Client client)
    {
        client.Bank = EditedBank.Id;
        draft.Clients.Add(client);
        ClientList.SelectedItem = client;
        UpdateClientEditor();
        ClientName.Focus();
    }

    void OnAddClient(object sender, RoutedEventArgs e) => AddClient(
        // Папка, подпись, услуга и банк у того же предпринимателя обычно совпадают, документы — нет.
        ClientList.SelectedItem is Client current
            ? new() { Name = L.T("Новый заказчик"), OutputRoot = current.OutputRoot, SignaturePath = current.SignaturePath,
                NoticeSignaturePath = current.NoticeSignaturePath,
                ServiceCode = current.ServiceCode, ServiceName = current.ServiceName, Mailbox = current.Mailbox,
                NoticeFrom = current.NoticeFrom, StatementFrom = current.StatementFrom, SendTo = current.SendTo, SendCc = current.SendCc, MailLabel = current.MailLabel }
            : new() { Name = L.T("Новый заказчик") });

    void OnRemoveClient(object sender, RoutedEventArgs e)
    {
        if (ClientList.SelectedItem is not Client client) return;
        draft.Clients.Remove(client);
        ClientList.SelectedIndex = ClientList.Items.Count - 1;
        UpdateClientEditor();
    }

    void OnAddAnnex(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "PDF|*.pdf", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        var annexes = ((Client)ClientList.SelectedItem).Annexes;
        foreach (var file in dialog.FileNames.Except(annexes).ToList()) annexes.Add(file);
    }

    void OnRemoveAnnex(object sender, RoutedEventArgs e) =>
        ((Client)ClientList.SelectedItem).Annexes.Remove((string)((Button)sender).DataContext);

    void OnAddBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) == true && !draft.BackupFolders.Contains(dialog.FolderName)) draft.BackupFolders.Add(dialog.FolderName);
    }

    void OnRemoveBackup(object sender, RoutedEventArgs e) => draft.BackupFolders.Remove((string)((Button)sender).DataContext);

    void OnAddSignature(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("Картинки|*.png;*.jpg;*.jpeg") };
        if (dialog.ShowDialog(this) == true) AddSignature(dialog.FileName, Signatures.Folder, (ComboBox)((Button)sender).Tag);
    }

    internal void AddSignature(string source, string folder, ComboBox picker) => Try(() =>
    {
        ShowMessage("");
        var signature = Signatures.Import(source, folder);
        signatures.Add(signature);
        picker.SelectedItem = signature;
    });

    void OnSignatureChanged(object sender, SelectionChangedEventArgs e) => Try(() =>
    {
        var picker = (ComboBox)sender;
        var preview = (Image)picker.Tag;
        preview.Source = null;
        if (picker.SelectedItem is not Signature { Path: not "" } signature || !File.Exists(signature.Path)) return;
        preview.Source = BitmapFrame.Create(new Uri(signature.Path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    });

    void OnBrowse(object sender, RoutedEventArgs e)
    {
        var target = (TextBox)((Button)sender).Tag;
        if (target == OutputRoot || target == PersonalFolder)
        {
            var folder = new OpenFolderDialog();
            if (folder.ShowDialog(this) == true) target.Text = folder.FolderName;
            return;
        }
        var file = new OpenFileDialog { Filter = "PDF|*.pdf" };
        if (file.ShowDialog(this) == true) target.Text = file.FileName;
    }

    void OnLight(object sender, RoutedEventArgs e) => ApplyTheme(false);

    void OnDark(object sender, RoutedEventArgs e) => ApplyTheme(true);
}
