using System.Buffers.Text;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Json;
using Google.Apis.Services;
using Google.Apis.Upload;
using Google.Apis.Util.Store;
using MimeKit;

namespace InvoiceCreator;

/// <summary>Почта через Gmail API: чтение, отправка и метки. Удалять письма навсегда это разрешение не даёт.</summary>
public class GmailBox(string folder, string mailbox) : IMailbox
{
    public static readonly string DefaultFolder = Path.Combine(Settings.Folder, "gmail");
    static readonly string[] Scopes = [GmailService.Scope.GmailModify];

    // Файл доступа Google один на все ящики, вход у каждого свой.
    readonly ProtectedStore clients = new(folder), store = new(Path.Combine(folder, mailbox));
    UserCredential? credential;
    GmailService? service;
    string? address;

    public bool IsConnected => store.Has("user");
    public bool NeedsClientFile => !clients.Has("client");

    public async Task Connect(string? clientFile)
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

    public async Task Disconnect()
    {
        try { if (IsConnected) await Call(async _ => await credential!.RevokeTokenAsync(CancellationToken.None)); }
        catch (Exception) { } // без сети доступ всё равно удаляется с компьютера
        await Forget();
    }

    async Task Forget()
    {
        service?.Dispose();
        (service, credential, address) = (null, null, null);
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

    async Task<T> Call<T>(Func<GmailService, Task<T>> action)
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

    public async Task<string> Address() =>
        address ??= await Call(async s => (await s.Users.GetProfile("me").ExecuteAsync()).EmailAddress);

    public Task<List<MailHead>> Find(string query) => Call(async s =>
    {
        List<Message> found = [];
        string? page = null;
        do
        {
            var list = s.Users.Messages.List("me");
            (list.Q, list.MaxResults, list.PageToken) = (query, 500, page);
            var result = await list.ExecuteAsync();
            found.AddRange(result.Messages ?? []);
            page = result.NextPageToken;
        } while (page != null);
        List<MailHead> heads = [];
        // Порциями, чтобы не превысить лимит запросов Gmail.
        foreach (var part in found.Chunk(10))
            heads.AddRange((await Task.WhenAll(part.Select(async m =>
            {
                var get = s.Users.Messages.Get("me", m.Id);
                get.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Metadata;
                get.MetadataHeaders = new[] { "Message-ID" };
                var head = await get.ExecuteAsync();
                if ((head.LabelIds ?? []).Any(l => l is "DRAFT" or "TRASH")) return null;
                var id = head.Payload?.Headers?.FirstOrDefault(h => h.Name.Equals("Message-ID", StringComparison.OrdinalIgnoreCase))?.Value;
                return new MailHead(m.Id, head.ThreadId, (id ?? "").Trim(' ', '<', '>'));
            }))).OfType<MailHead>());
        return heads;
    });

    public Task<MailMessage> Read(string id) => Call(async s =>
    {
        var get = s.Users.Messages.Get("me", id);
        get.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Raw;
        var message = await get.ExecuteAsync();
        var bytes = Base64Url.DecodeFromChars(message.Raw);
        return new MailMessage(MimeMessage.Load(new MemoryStream(bytes)), message.LabelIds?.Contains("SENT") == true);
    });

    public Task Move(List<string> ids, string label) => Call(async s =>
    {
        var labels = (await s.Users.Labels.List("me").ExecuteAsync()).Labels ?? [];
        var target = labels.FirstOrDefault(l => Mail.LabelKey(l.Name) == Mail.LabelKey(label)) ?? throw new UserException(L.F($"В Gmail нет папки «{label}»."));
        foreach (var part in ids.Chunk(1000))
            await s.Users.Messages.BatchModify(new() { Ids = part, AddLabelIds = [target.Id], RemoveLabelIds = ["INBOX"] }, "me").ExecuteAsync();
        return true;
    });

    public Task<string> Send(string? threadId, MimeMessage message) => Call(async s =>
    {
        using var stream = new MemoryStream();
        message.WriteTo(stream);
        stream.Position = 0;
        var upload = s.Users.Messages.Send(new Message { ThreadId = threadId }, "me", stream, "message/rfc822");
        var result = await upload.UploadAsync();
        if (result.Status == UploadStatus.Completed) return upload.ResponseBody?.Id ?? "";
        // Связь могла оборваться уже после отправки: повтор вслепую послал бы банку второе письмо.
        throw new UserException(L.F($"Отправка не подтверждена: {result.Exception?.Message}\nПроверьте «Отправленные» в Gmail, прежде чем повторять."));
    });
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
