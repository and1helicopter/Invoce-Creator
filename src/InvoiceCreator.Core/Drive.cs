using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InvoiceCreator;

public record DriveItem(string Id, string Name, string Type, string Md5)
{
    public const string FolderType = "application/vnd.google-apps.folder";
    public bool IsFolder => Type == FolderType;
}

/// <summary>Вызовы Google Drive API; в http уже должен стоять токен. Свой сервер заменит только этот класс.</summary>
public class Drive(HttpClient http)
{
    const string Api = "https://www.googleapis.com/drive/v3/files", Upload = "https://www.googleapis.com/upload/drive/v3/files";
    /// <summary>Скрытая папка приложения: в Drive её не видно.</summary>
    public const string AppData = "appDataFolder";

    public async Task<List<DriveItem>> List(string query, bool appData = false)
    {
        List<DriveItem> items = [];
        var page = "";
        do
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Api}?pageSize=1000&orderBy=modifiedTime%20desc&fields=nextPageToken,files(id,name,mimeType,md5Checksum)"
                + $"&q={Uri.EscapeDataString(query + " and trashed=false")}" + (appData ? $"&spaces={AppData}" : "") + (page == "" ? "" : $"&pageToken={Uri.EscapeDataString(page)}"));
            using var json = await Json(request);
            string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
            items.AddRange(json.RootElement.GetProperty("files").EnumerateArray()
                .Select(f => new DriveItem(Text(f, "id"), Text(f, "name"), Text(f, "mimeType"), Text(f, "md5Checksum"))));
            page = Text(json.RootElement, "nextPageToken");
        } while (page != "");
        return items;
    }

    public async Task<byte[]> Download(string id)
    {
        using var answer = await Send(new(HttpMethod.Get, $"{Api}/{Uri.EscapeDataString(id)}?alt=media"));
        return await answer.Content.ReadAsByteArrayAsync();
    }

    public async Task<string> CreateFolder(string name, string parent)
    {
        var body = new JsonObject { ["name"] = name, ["mimeType"] = DriveItem.FolderType, ["parents"] = new JsonArray(parent) };
        using var json = await Json(new(HttpMethod.Post, Api) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") });
        return json.RootElement.GetProperty("id").GetString()!;
    }

    /// <summary>Создаёт файл в папке parent или, если задан id, заменяет его содержимое.</summary>
    public async Task Write(string name, byte[] bytes, string parent, string? id = null)
    {
        // Загрузка в два шага: простая не берёт больше 5 МБ, а письма с вложениями бывают больше.
        var meta = id == null ? new JsonObject { ["name"] = name, ["parents"] = new JsonArray(parent) } : new JsonObject();
        var start = new HttpRequestMessage(id == null ? HttpMethod.Post : HttpMethod.Patch,
            (id == null ? Upload : $"{Upload}/{Uri.EscapeDataString(id)}") + "?uploadType=resumable")
            { Content = new StringContent(meta.ToJsonString(), Encoding.UTF8, "application/json") };
        Uri session;
        using (var answer = await Send(start)) session = answer.Headers.Location ?? throw Failed(answer);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var done = await Send(new(HttpMethod.Put, session) { Content = content });
    }

    async Task<JsonDocument> Json(HttpRequestMessage request)
    {
        using var answer = await Send(request);
        return JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
    }

    async Task<HttpResponseMessage> Send(HttpRequestMessage request)
    {
        var answer = await http.SendAsync(request);
        if (answer.IsSuccessStatusCode) return answer;
        using (answer) throw Failed(answer);
    }

    static UserException Failed(HttpResponseMessage answer) => new(L.F($"Google Drive ответил ошибкой {(int)answer.StatusCode}."));
}
