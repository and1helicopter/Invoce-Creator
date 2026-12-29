using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Android.Content;
using Android.Content.PM;
using Android.Gms.Auth.Api.Identity;
using Android.Gms.Common.Apis;
using Android.Gms.Extensions;
using Android.Views;

namespace InvoiceCreator.Mobile;

[Activity(Label = "@string/app_name", MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public partial class MainActivity : Activity
{
    const int SignIn = 1, PickPdf = 2;
    static readonly string[] Scopes = ["https://www.googleapis.com/auth/drive", "https://www.googleapis.com/auth/drive.appdata", "https://www.googleapis.com/auth/gmail.modify"];

    record Data(List<InflowDetails> Inflows, List<BankAccount> Accounts, List<string> Errors);

    Ui ui = null!;
    FrameLayout root = null!;
    ISharedPreferences saved = null!;
    Data? data;
    /// <summary>Настройки с компьютера вместе с токеном Zenmoney: только в памяти, на телефоне не хранятся.</summary>
    Shared? shared;
    List<NewLetter> newLetters = [];
    readonly Dictionary<string, MailMessage> downloaded = [];
    readonly List<Func<View>> opened = [];
    int tab;
    bool busy;
    string status = "";
    Task<bool>? running;

    string Mirror => System.IO.Path.Combine(FilesDir!.AbsolutePath, "InvoiceCreator");
    string SignatureFolder => System.IO.Path.Combine(FilesDir!.AbsolutePath, "signatures");
    string SyncState => System.IO.Path.Combine(FilesDir!.AbsolutePath, "sync.json");
    bool SignedIn => saved.GetBoolean("signedIn", false);
    bool Syncing => running is { IsCompleted: false };
    List<string> Roots => (shared?.Settings.Clients.Select(c => c.OutputRoot) ?? []).Append(Mirror).Distinct().ToList();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        L.Use(Java.Util.Locale.Default!.Language!);
        PdfSharp.Fonts.GlobalFontSettings.FontResolver ??= new Fonts(Assets!);
        ui = new(this);
        saved = GetPreferences(FileCreationMode.Private)!;
        // С Android 15 окно рисуется под системными панелями: отступы берёт корень, а не экраны.
        root = new(this);
        root.SetFitsSystemWindows(true);
        root.SetBackgroundColor(ui.Back);
        SetContentView(root);
        Render();
        if (SignedIn) _ = Guard(async () =>
        {
            await Load();
            await Sync();
        });
    }

    async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e)
        {
            Android.Util.Log.Error("InvoiceCreator", e.ToString());
            Say(e.Message);
        }
    }

    void Say(string text) => Toast.MakeText(this, text, ToastLength.Long)!.Show();

    Task<bool> Ask(string question, string yes)
    {
        var answer = new TaskCompletionSource<bool>();
        var dialog = new AlertDialog.Builder(this)!.SetMessage(question)!
            .SetPositiveButton(yes, (_, _) => answer.TrySetResult(true))!
            .SetNegativeButton(L.T("Отмена"), (_, _) => answer.TrySetResult(false))!.Create()!;
        dialog.CancelEvent += (_, _) => answer.TrySetResult(false);
        dialog.Show();
        return answer.Task;
    }

    /// <summary>Одно действие за раз: двойное нажатие не должно создать или отправить дважды.</summary>
    Task Once(Func<Task> action) => Guard(async () =>
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        finally { busy = false; }
    });

    void Open(Func<View> screen)
    {
        opened.Add(screen);
        Render();
    }

    /// <summary>Экран с полями ввода строится один раз, иначе обновление стёрло бы набранное.</summary>
    void OpenKept(View view) => Open(() =>
    {
        (view.Parent as ViewGroup)?.RemoveView(view);
        return view;
    });

    void Back()
    {
        opened.RemoveAt(opened.Count - 1);
        Render();
    }

#pragma warning disable CA1422 // предиктивный «назад» выключен в манифесте
    public override void OnBackPressed()
    {
        if (opened.Count == 0) base.OnBackPressed();
        else if (!busy) Back();
    }
#pragma warning restore CA1422

    void Render()
    {
        var screen = !SignedIn ? LoginScreen() : opened.Count > 0 ? opened[^1]()
            : tab == 0 ? InflowsScreen() : tab == 1 ? AccountsScreen() : SettingsScreen();
        root.RemoveAllViews();
        root.AddView(screen);
    }

    async Task<string?> Token(bool ask)
    {
        var request = AuthorizationRequest.InvokeBuilder().SetRequestedScopes(Scopes.Select(s => new Scope(s)).ToList()).Build();
        var result = await Identity.GetAuthorizationClient(this).Authorize(request).AsAsync<AuthorizationResult>();
        if (!result.HasResolution) return result.AccessToken;
        if (ask) StartIntentSenderForResult(result.PendingIntent!.IntentSender, SignIn, null, 0, 0, 0);
        return null;
    }

    async Task LogIn()
    {
        if (await Token(ask: true) != null) await Enter();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? intent)
    {
        base.OnActivityResult(requestCode, resultCode, intent);
        if (intent == null) return;
        if (requestCode == SignIn) _ = Guard(async () =>
        {
            if (Identity.GetAuthorizationClient(this).GetAuthorizationResultFromIntent(intent).AccessToken != null) await Enter();
        });
        if (requestCode == PickPdf && resultCode == Result.Ok && intent.Data is { } uri) _ = Guard(async () =>
        {
            using var source = ContentResolver!.OpenInputStream(uri)!;
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy);
            if (shared == null) await Sync();
            Review(copy.ToArray(), null);
        });
    }

    async Task Enter()
    {
        saved.Edit()!.PutBoolean("signedIn", true)!.Apply();
        Render();
        await Sync();
    }

    /// <summary>Папка, настройки, почта. false — что-то из этого не получилось.</summary>
    async Task<bool> Sync()
    {
        // Идущая синхронизация могла начаться до изменения: дожидаемся и запускаем новую.
        while (Syncing) await running!;
        var task = DoSync();
        running = task;
        Render();
        var done = await task;
        await Load();
        return done;
    }

    async Task<bool> DoSync()
    {
        await Task.Yield();
        status = L.T("синхронизация…");
        try
        {
            if (await Token(ask: false) is not { } token)
            {
                saved.Edit()!.PutBoolean("signedIn", false)!.Apply();
                return false;
            }
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var drive = new Drive(http);
            var (folder, state, signatures) = (Mirror, SyncState, SignatureFolder);
            var sync = new DriveSync(drive, folder, state);
            var result = await Task.Run(sync.Run);

            using var about = JsonDocument.Parse(await http.GetStringAsync("https://www.googleapis.com/drive/v3/about?fields=user(emailAddress)"));
            var email = about.RootElement.GetProperty("user").GetProperty("emailAddress").GetString()!;
            shared = await Task.Run(async () =>
            {
                if (await Shared.Read(drive) is not { } json) return null;
                var got = Shared.Unpack(json, new Settings(), folder, signatures);
                await Shared.Signatures(drive, got.Settings, signatures);
                return got;
            });

            if (shared != null)
            {
                Documents.Use(shared.Settings);
                await CheckMail(token, email);
                // Письма, которые только что сохранены, сразу уезжают в Drive.
                await Task.Run(sync.Run);
            }
            saved.Edit()!.PutString("email", email)!.PutString("synced", DateTime.Now.ToString("d MMMM, HH:mm", L.Culture))!.Apply();
            status = L.F($"обновлено в {DateTime.Now:HH:mm}");
            if (result.Conflicts.Count > 0) _ = Guard(() => Conflict(sync, result.Conflicts[0]));
            return true;
        }
        catch (HttpRequestException) { status = L.T("нет связи"); }
        catch (Exception e)
        {
            Android.Util.Log.Error("InvoiceCreator", e.ToString());
            status = L.T("не обновлено");
            Say(e.Message);
        }
        return false;
    }

    async Task CheckMail(string token, string email)
    {
        var settings = shared!.Settings;
        var clients = settings.Clients.Where(c => c.CanReceive && c.Mailbox.Equals(email, StringComparison.OrdinalIgnoreCase)).ToList();
        if (clients.Count == 0) return;
        var box = new PhoneMailbox(token);
        var roots = Roots;
        newLetters = (await Task.Run(() => Mail.Sync(box, clients, roots, settings, downloaded))).New;
        foreach (var client in clients.Where(c => c.MailLabel != "")) await Task.Run(() => Mail.MoveLetters(box, client));
    }

    async Task Conflict(DriveSync sync, string path)
    {
        var choice = new TaskCompletionSource<bool?>();
        var dialog = new AlertDialog.Builder(this)!.SetMessage(L.F($"Файл изменён и на телефоне, и в Google Drive:\n{path}\n\nКакой оставить?"))!
            .SetPositiveButton(L.T("С телефона"), (_, _) => choice.TrySetResult(true))!
            .SetNegativeButton(L.T("Из Drive"), (_, _) => choice.TrySetResult(false))!
            .SetNeutralButton(L.T("Позже"), (_, _) => choice.TrySetResult(null))!.Create()!;
        dialog.CancelEvent += (_, _) => choice.TrySetResult(null);
        dialog.Show();
        if (await choice.Task is not { } keepLocal) return;
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await Token(ask: false));
        var (folder, state, drive) = (Mirror, SyncState, new Drive(http));
        await Task.Run(() => new DriveSync(drive, folder, state).Resolve(path, keepLocal));
        await Sync();
    }

    /// <summary>Читает копию папки в фоне и перерисовывает экран.</summary>
    async Task Load()
    {
        var (folder, roots, settings) = (Mirror, Roots, shared?.Settings);
        data = await Task.Run(() =>
        {
            var inflows = Archive.Scan(roots).Select(InflowDetails.Load)
                .OrderByDescending(d => d.Inflow.Month).ThenByDescending(d => d.Inflow.Number.Length).ThenByDescending(d => d.Inflow.Number).ToList();
            // Пока настроек с компьютера нет, личный счёт ищется в папках с обычными именами.
            var personal = settings?.Banks.Select(settings.PersonalFolder).Where(f => f != "")
                ?? [System.IO.Path.Combine(folder, Archive.Personal), System.IO.Path.Combine(folder, "private account")];
            var (accounts, errors) = Accounts.Load(roots, personal);
            // Название банка входит в название счёта, по нему же он сопоставляется с Zenmoney.
            if (settings != null) accounts = accounts.Select(a => a with { Bank = settings.BankAt(a.Statements[^1].Path).Name })
                .OrderBy(a => settings.Banks.ToList().FindIndex(b => b.Name == a.Bank)).ToList();
            return new Data(inflows, accounts, errors);
        });
        Render();
    }
}
