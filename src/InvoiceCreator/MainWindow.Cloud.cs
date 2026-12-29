using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using Google.Apis.Auth.OAuth2;

namespace InvoiceCreator;

/// <summary>Вход в Google Drive для скрытой папки настроек: GoogleDrive.Open(ask: true). null — не подключено.</summary>
public static class GoogleDrive
{
    public static async Task<Drive?> Open(bool ask)
    {
        var store = new ProtectedStore(Path.Combine(Settings.Folder, "drive"));
        if (!ask && !store.Has("user")) return null;
        var client = await new ProtectedStore(GmailBox.DefaultFolder).GetAsync<ClientSecrets>("client")
            ?? throw new UserException(L.T("Сначала подключите Gmail в настройках."));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(client, ["https://www.googleapis.com/auth/drive.appdata"], "user", timeout.Token, store);
        var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await credential.GetAccessTokenForRequestAsync());
        return new(http);
    }
}

public partial class MainWindow
{
    readonly Func<bool, Task<Drive?>>? openDrive;
    bool sharing;

    /// <summary>Выгружает настройки для телефона и забирает то, что он изменил. ask — можно открыть вход в браузере.</summary>
    internal async Task SharePhone(bool ask)
    {
        if (openDrive == null || sharing) return;
        sharing = true;
        try
        {
            if (ask) PhoneStatus.Text = L.T("Завершите вход в браузере…");
            if (await openDrive(ask) is not { } drive) return;
            var root = Shared.Root(settings) ?? throw new UserException(L.T("Чтобы телефон видел документы, держите их в папке InvoiceCreator в Google Drive."));
            var store = new ProtectedStore(ZenmoneyView.Folder);
            var local = settings;
            var shared = await Shared.Sync(drive, new(local, await ReadZenState()), root, Signatures.Folder, Path.Combine(Settings.Folder, "shared.last"),
                () => Confirm(L.T("Настройки изменены и на этом компьютере, и в Google. Взять настройки из Google? «Нет» — оставить здешние.")));
            await store.StoreAsync("zenmoney", shared.Zen);
            PhoneStatus.Text = L.F($"Настройки для телефона обновлены в {DateTime.Now:HH:mm}");
            // Владелец мог сохранить настройки, пока шёл обмен: тогда его версия новее полученной.
            if (ReferenceEquals(local, settings) && Shared.Pack(shared.Settings, new(), root) != Shared.Pack(local, new(), root))
            {
                (settings = shared.Settings).Save();
                Documents.Use(settings);
                Reopen();
            }
        }
        catch (Exception e) { PhoneStatus.Text = L.T("Настройки для телефона не обновлены: ") + e.Message; }
        finally { sharing = false; }
    }

    async void OnSharePhone(object sender, RoutedEventArgs e) => await SharePhone(ask: true);
}
