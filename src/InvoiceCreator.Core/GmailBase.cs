using System.Buffers.Text;
using System.IO;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Upload;
using MimeKit;

namespace InvoiceCreator;

/// <summary>Запросы к Gmail API; вход у каждого приложения свой и отдаёт готовый сервис через <see cref="Call{T}"/>.</summary>
public abstract class GmailBase : IMailbox
{
    string? address;

    public abstract bool IsConnected { get; }
    public abstract bool NeedsClientFile { get; }
    public abstract Task Connect(string? clientFile);
    public abstract Task Disconnect();
    protected abstract Task<T> Call<T>(Func<GmailService, Task<T>> action);
    protected void ForgetAddress() => address = null;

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
