using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using Google.Apis.Json;
using Google.Apis.Services;
using Google.Apis.Util.Store;

namespace InvoiceCreator;

/// <summary>Почта через Gmail API: чтение, отправка и метки. Удалять письма навсегда это разрешение не даёт.</summary>
public class GmailBox(string folder, string mailbox) : GmailBase
{
    public static readonly string DefaultFolder = Path.Combine(Settings.Folder, "gmail");
    static readonly string[] Scopes = [GmailService.Scope.GmailModify];

    // Файл доступа Google один на все ящики, вход у каждого свой.
    readonly ProtectedStore clients = new(folder), store = new(Path.Combine(folder, mailbox));
    UserCredential? credential;
    GmailService? service;

    public override bool IsConnected => store.Has("user");
    public override bool NeedsClientFile => !clients.Has("client");

    public override async Task Connect(string? clientFile)
    {
        if (clientFile != null) await clients.StoreAsync("client", ReadClient(clientFile));
        var actual = await Address();
        if (actual.Equals(mailbox, StringComparison.OrdinalIgnoreCase)) return;
        await Forget();
        throw new UserException(L.F($"Вы вошли в {actual}, а в профиле указан {mailbox}."));
    }

    static ClientSecrets ReadClient(string path)
    {
        var json = File.ReadAllText(path);
        try
        {
            if (json.Contains("\"installed\"") && GoogleClientSecrets.FromStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Secrets is { ClientId: not null } s)
                return s;
        }
        catch (Newtonsoft.Json.JsonException) { }
        throw new UserException(L.T("Это не файл доступа Google. Нужен JSON клиента с типом Desktop app."));
    }

    public override async Task Disconnect()
    {
        try { if (IsConnected) await Call(async _ => await credential!.RevokeTokenAsync(CancellationToken.None)); }
        catch (Exception) { } // без сети доступ всё равно удаляется с компьютера
        await Forget();
    }

    async Task Forget()
    {
        service?.Dispose();
        (service, credential) = (null, null);
        ForgetAddress();
        await store.DeleteAsync<TokenResponse>("user");
    }

    async Task<GmailService> Open()
    {
        if (service != null) return service;
        var client = await clients.GetAsync<ClientSecrets>("client");
        if (client == null)
        {
            await clients.DeleteAsync<ClientSecrets>("client");
            throw new UserException(L.T("Подключите Gmail в настройках."));
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(client, Scopes, "user", timeout.Token, store); }
        catch (OperationCanceledException) { throw new UserException(L.T("Вход в Google не завершён. Попробуйте ещё раз.")); }
        if (!Scopes.All((credential.Token.Scope ?? "").Split(' ').Contains))
        {
            await Forget();
            throw new UserException(L.T("Google выдал не все разрешения. Подключите почту снова и разрешите читать, отправлять и раскладывать письма."));
        }
        return service = new(new BaseClientService.Initializer { HttpClientInitializer = credential, ApplicationName = "Invoice Creator" });
    }

    protected override async Task<T> Call<T>(Func<GmailService, Task<T>> action)
    {
        try { return await action(await Open()); }
        catch (TokenResponseException e) when (e.Error?.Error == "invalid_grant")
        {
            await Forget();
            throw new UserException(L.T("Доступ к Gmail закончился. Подключите почту снова."));
        }
        catch (TokenResponseException e) when (e.Error?.Error == "access_denied")
        {
            throw new UserException(L.T("Вы не дали доступ к Gmail."));
        }
        catch (GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.Forbidden)
        {
            throw new UserException(L.T("Google отказал в доступе. Проверьте, что в проекте включён Gmail API. ") + e.Error?.Message);
        }
        catch (HttpRequestException) { throw new UserException(L.T("Нет связи с Gmail. Проверьте интернет.")); }
    }
}

/// <summary>Ключи доступа, зашифрованные для текущего пользователя Windows.</summary>
public class ProtectedStore(string folder) : IDataStore
{
    string FilePath(string key) => Path.Combine(folder, key + ".bin");

    public bool Has(string key) => File.Exists(FilePath(key));

    public Task StoreAsync<T>(string key, T value)
    {
        Directory.CreateDirectory(folder);
        var json = Encoding.UTF8.GetBytes(NewtonsoftJsonSerializer.Instance.Serialize(value));
        return File.WriteAllBytesAsync(FilePath(key), ProtectedData.Protect(json, null, DataProtectionScope.CurrentUser));
    }

    public Task<T> GetAsync<T>(string key)
    {
        if (!Has(key)) return Task.FromResult<T>(default!);
        try
        {
            var json = ProtectedData.Unprotect(File.ReadAllBytes(FilePath(key)), null, DataProtectionScope.CurrentUser);
            return Task.FromResult(NewtonsoftJsonSerializer.Instance.Deserialize<T>(Encoding.UTF8.GetString(json)));
        }
        catch (CryptographicException) { return Task.FromResult<T>(default!); } // файл с другого компьютера
    }

    public Task DeleteAsync<T>(string key)
    {
        if (Has(key)) File.Delete(FilePath(key));
        return Task.CompletedTask;
    }

    public Task ClearAsync() => throw new NotSupportedException();
}
