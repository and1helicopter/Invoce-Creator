using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace InvoiceCreator;

public record ZenRow(string Account, string Title, List<ZenAccount> Choices)
{
    public string Target { get; set; } = "";
}

public partial class ZenmoneyView : UserControl
{
    List<BankAccount> accounts = [];
    ZenState state = new();
    internal string Folder = Settings.Folder;
    internal Func<string, JsonObject, Task<JsonNode>> Post = ZenmoneyApi.Post;
    (ZenPlan Plan, JsonNode Data)? pending;

    public ZenmoneyView()
    {
        InitializeComponent();
    }

    ProtectedStore Store => new(Folder);

    /// <summary>Пока счета читаются и Zenmoney отвечает, прежнее содержимое скрыто: иначе оно внезапно меняется.</summary>
    internal void Loading()
    {
        ClosePreview();
        Status.Text = "";
        Setup.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
    }

    internal async Task Load(List<BankAccount> loaded)
    {
        Loading();
        await Busy(() => Fill(loaded));
        Setup.Visibility = Visibility.Visible;
    }

    async Task Fill(List<BankAccount> loaded)
    {
        accounts = loaded;
        Map.ItemsSource = null;
        SendPanel.Visibility = Visibility.Collapsed;
        state = await Store.GetAsync<ZenState>("zenmoney") ?? new();
        NoToken.Visibility = state.Token == "" ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = accounts.Count > 0;
        if (accounts.Count == 0) throw new UserException(L.T("Выгружать нечего: выписок пока нет."));
        From.SelectedDate ??= accounts.Min(a => a.Start(null)).ToDateTime(TimeOnly.MinValue);
        UpdateNames();
        if (state.Token != "") ShowMap(await Fetch(state.Token));
    }

    Task<JsonNode> Fetch(string token) => Post(token, ZenmoneyApi.Request(0));

    async Task Busy(Func<Task> action)
    {
        Direct.IsEnabled = PreviewPanel.IsEnabled = false;
        Status.Text = "";
        Progress.Visibility = Visibility.Visible;
        try
        {
            await action();
        }
        catch (UserException e) { Status.Text = e.Message; }
        catch (Exception e) { Status.Text = L.T("Не получилось: ") + e.Message; }
        Direct.IsEnabled = PreviewPanel.IsEnabled = true;
        Progress.Visibility = Visibility.Collapsed;
    }

    void ShowMap(JsonNode data)
    {
        var zen = ZenmoneyApi.Accounts(data);
        Map.ItemsSource = accounts.Select(a => new ZenRow(a.Last.Account, Zenmoney.Title(a),
            zen.Where(z => z.Currency == a.Last.Currency).Prepend(new("", L.T("Не отправлять"), "", 0, [])).ToList())
            { Target = ZenmoneyApi.Match(a, zen, state) }).ToList();
        SendPanel.Visibility = Visibility.Visible;
    }

    internal Task Send() => Busy(async () =>
    {
        if (Map.ItemsSource is not List<ZenRow> rows) return;
        foreach (var row in rows) state.Accounts[row.Account] = row.Target;
        await Store.StoreAsync("zenmoney", state);
        if (state.Accounts.Values.All(v => v == "")) throw new UserException(L.T("Выберите хотя бы один счёт Zenmoney."));
        var data = await Fetch(state.Token);
        var plan = ZenmoneyApi.Plan(accounts, Start, state, data);
        if (plan.New.Count == 0)
        {
            await Remember(plan.Matched);
            Status.Text = L.F($"Отправлять нечего. Уже есть в Zenmoney: {plan.Existing}.");
            return;
        }
        pending = (plan, data);
        ShowPreview(plan);
    });

    /// <summary>Запомненное не уйдёт снова, даже если в Zenmoney его изменят или удалят.</summary>
    async Task Remember(IEnumerable<string> ids)
    {
        state.Sent.UnionWith(ids);
        await Store.StoreAsync("zenmoney", state);
    }

    void ShowPreview(ZenPlan plan)
    {
        var totals = plan.New.Select(t => t.Line).Where(l => l.Sign != 0).GroupBy(l => (l.Sign, l.Currency)).OrderByDescending(g => g.Key.Sign)
            .Select(g => (g.Key.Sign > 0 ? L.T("Поступления: ") : L.T("Расходы: ")) + $"{ZenmoneyApi.Money(Math.Abs(g.Sum(l => l.Value)))} {g.Key.Currency}");
        Summary.Text = string.Join("\n", totals.Prepend(L.F($"Новых операций: {plan.New.Count}. Уже есть в Zenmoney: {plan.Existing}.")));
        ConfirmButton.Content = L.F($"Отправить операций: {plan.New.Count}");
        Lines.ItemsSource = plan.New.Select(t => t.Line).Reverse().ToList();
        Setup.Visibility = Visibility.Collapsed;
        PreviewPanel.Visibility = Visibility.Visible;
        Scroll.ScrollToTop();
    }

    internal Task TogglePair(string pair) => Busy(async () =>
    {
        if (pending is not var (_, data)) return;
        if (!state.Apart.Remove(pair)) state.Apart.Add(pair);
        await Store.StoreAsync("zenmoney", state);
        var plan = ZenmoneyApi.Plan(accounts, Start, state, data);
        pending = (plan, data);
        ShowPreview(plan);
    });

    async void OnTogglePair(object sender, RoutedEventArgs e) => await TogglePair(((ZenLine)((Button)sender).DataContext).Pair);

    void ClosePreview()
    {
        pending = null;
        PreviewPanel.Visibility = Visibility.Collapsed;
        Setup.Visibility = Visibility.Visible;
        Scroll.ScrollToTop();
    }

    internal Task ConfirmSend() => Busy(async () =>
    {
        if (pending is not var (plan, data)) return;
        var request = ZenmoneyApi.Request((long)data["serverTimestamp"]!);
        request["transaction"] = new JsonArray(plan.New.Select(t => t.Transaction.DeepClone()).ToArray());
        await Post(state.Token, request);
        await Remember(plan.New.SelectMany(t => t.Sent).Concat(plan.Matched));
        ClosePreview();
        Status.Text = L.F($"Отправлено операций: {plan.New.Count}.");
    });

    async void OnConfirm(object sender, RoutedEventArgs e)
    {
        var window = (MainWindow)Window.GetWindow(this);
        await ConfirmSend();
        await window.SharePhone(ask: false);
    }

    void OnCancelPreview(object sender, RoutedEventArgs e) => ClosePreview();

    async void OnSend(object sender, RoutedEventArgs e) => await Send();

    void OnSettings(object sender, RoutedEventArgs e) => ((MainWindow)Window.GetWindow(this)).OpenZenmoneySettings();

    DateOnly Start => From.SelectedDate is { } d ? DateOnly.FromDateTime(d) : DateOnly.MinValue;

    void OnFromChanged(object? sender, SelectionChangedEventArgs e) => UpdateNames();

    void UpdateNames() => Names.Text = string.Join("\n", accounts.Select(a =>
        $"{Zenmoney.Title(a)}  —  {Zenmoney.Opening(a, Start).ToString("N2", CultureInfo.GetCultureInfo("ru-RU"))} {a.Last.Currency}"));

    internal void Export(string path)
    {
        try
        {
            var csv = Zenmoney.Csv(accounts, Start, state.Apart);
            if (csv == "") Status.Text = L.T("С этой даты операций нет.");
            else
            {
                File.WriteAllText(path, csv, new UTF8Encoding(true));
                Status.Text = L.F($"Сохранено операций: {csv.Count(c => c == '\n')}.");
            }
        }
        catch (Exception e) { Status.Text = L.T("Не получилось: ") + e.Message; }
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = $"zenmoney {DateTime.Today:yyyy-MM-dd}.csv", Filter = "CSV|*.csv" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Export(dialog.FileName);
    }

    void OnOpenZenmoney(object sender, RoutedEventArgs e) => Open("https://zenmoney.ru/a/#import");

    void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception x) { Status.Text = L.T("Не получилось: ") + x.Message; }
    }
}
