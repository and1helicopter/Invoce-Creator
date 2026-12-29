using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InvoiceCreator.Tests;

public class DriveSyncTests
{
    /// <summary>Диск в памяти: те запросы Drive API, которые делает приложение.</summary>
    class Disk : HttpMessageHandler
    {
        record Entry(string Name, string Parent, byte[]? Bytes);

        readonly Dictionary<string, Entry> entries = new() { ["top"] = new("InvoiceCreator", "root", null) };
        readonly Dictionary<string, string> uploads = [];
        int next;
        public bool Broken;

        public string Add(string name, string parent, string? text) => Put($"id{next++}", new(name, parent, text == null ? null : Encoding.UTF8.GetBytes(text)));
        public void Change(string id, string text) => Put(id, entries[id] with { Bytes = Encoding.UTF8.GetBytes(text) });
        public void Delete(string id) => entries.Remove(id);
        public string Text(string name) => Encoding.UTF8.GetString(entries.Values.Single(e => e.Name == name).Bytes!);

        string Put(string id, Entry entry)
        {
            entries[id] = entry;
            return id;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri);
            var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(token);
            var path = request.RequestUri.AbsolutePath.Split('/')[^1];
            if (url.StartsWith("https://session/"))
            {
                entries[uploads[path]] = entries[uploads[path]] with { Bytes = body };
                return Json("{}");
            }
            if (url.Contains("uploadType=resumable"))
            {
                var meta = JsonNode.Parse(body)!;
                var id = request.Method == HttpMethod.Patch ? path : Add((string)meta["name"]!, (string)meta["parents"]![0]!, "");
                uploads[$"s{next}"] = id;
                var answer = Json("{}");
                answer.Headers.Location = new($"https://session/s{next++}");
                return answer;
            }
            if (url.Contains("alt=media"))
                return Broken ? new(HttpStatusCode.InternalServerError) : new() { Content = new ByteArrayContent(entries[path.Split('?')[0]].Bytes!) };
            if (request.Method == HttpMethod.Post)
            {
                var meta = JsonNode.Parse(body)!;
                return Json($$"""{"id":"{{Add((string)meta["name"]!, (string)meta["parents"]![0]!, null)}}"}""");
            }
            var query = url.Split("&q=")[1].Split(" and trashed")[0];
            var found = entries.Where(e => query.StartsWith("name='InvoiceCreator'") ? e.Key == "top"
                : query.StartsWith("name='") ? e.Value.Parent == Drive.AppData && query == $"name='{e.Value.Name}'"
                : query == $"'{e.Value.Parent}' in parents");
            return Json(JsonSerializer.Serialize(new
            {
                files = found.Select(e => new
                {
                    id = e.Key,
                    name = e.Value.Name,
                    mimeType = e.Value.Bytes == null ? DriveItem.FolderType : "application/pdf",
                    md5Checksum = e.Value.Bytes == null ? "" : Convert.ToHexStringLower(MD5.HashData(e.Value.Bytes)),
                }),
            }));
        }

        static HttpResponseMessage Json(string text) => new() { Content = new StringContent(text) };
    }

    readonly Disk disk = new();
    readonly string home = Directory.CreateTempSubdirectory().FullName;
    Drive Api => new(new HttpClient(disk));
    string Local(params string[] path) => Path.Combine([home, "mirror", .. path]);
    DriveSync Sync => new(Api, Local(), Path.Combine(home, "state.json"));

    static void Same(SyncResult r, int down, int up, int removed, params string[] conflicts)
    {
        Assert.Equal((down, up, removed), (r.Downloaded, r.Uploaded, r.Removed));
        Assert.Equal(conflicts, r.Conflicts);
    }

    [Fact]
    public async Task Changes_travel_both_ways_and_conflicts_wait_for_the_owner()
    {
        var month = disk.Add("2026-12", "top", null);
        var invoice = disk.Add("invoice.pdf", month, "i1");
        var contract = disk.Add("contract.pdf", "top", "c1");
        disk.Add("..", "top", "evil");
        disk.Add("a/b.pdf", "top", "evil");

        Same(await Sync.Run(), 2, 0, 0);
        Assert.Equal("i1", File.ReadAllText(Local("2026-12", "invoice.pdf")));
        Same(await Sync.Run(), 0, 0, 0);

        // Новый файл и новая папка на устройстве уезжают в Drive.
        Directory.CreateDirectory(Local("2027-01", "To bank"));
        File.WriteAllText(Local("2027-01", "To bank", "new.pdf"), "n1");
        File.WriteAllText(Local("contract.pdf"), "c2");
        Same(await Sync.Run(), 0, 2, 0);
        Assert.Equal("n1", disk.Text("new.pdf"));
        Assert.Equal("c2", disk.Text("contract.pdf"));

        // Изменено с обеих сторон: ничего не перезаписано, пока владелец не выбрал.
        File.WriteAllText(Local("contract.pdf"), "phone");
        disk.Change(contract, "drive");
        Same(await Sync.Run(), 0, 0, 0, "contract.pdf");
        Assert.Equal("phone", File.ReadAllText(Local("contract.pdf")));
        Assert.Equal("drive", disk.Text("contract.pdf"));
        await Sync.Resolve("contract.pdf", keepLocal: true);
        Same(await Sync.Run(), 0, 1, 0);
        Assert.Equal("phone", disk.Text("contract.pdf"));

        // Удалённое в Drive пропадает на устройстве, а не приезжает обратно.
        disk.Delete(invoice);
        Same(await Sync.Run(), 0, 0, 1);
        Assert.False(File.Exists(Local("2026-12", "invoice.pdf")));

        // Сбой скачивания ничего не портит.
        disk.Change(contract, "later");
        disk.Broken = true;
        await Assert.ThrowsAsync<UserException>(Sync.Run);
        Assert.Equal("phone", File.ReadAllText(Local("contract.pdf")));
    }

    [Fact]
    public async Task Settings_travel_with_relative_paths_and_are_never_overwritten_silently()
    {
        var root = Path.Combine(home, "InvoiceCreator");
        var signatures = Path.Combine(home, "signatures");
        Directory.CreateDirectory(signatures);
        File.WriteAllText(Path.Combine(signatures, "me.png"), "ink");
        var settings = new Settings { OwnerName = "A", DarkTheme = true };
        var client = settings.Clients[0];
        (client.OutputRoot, client.TemplatePath, client.SignaturePath) = (root, Path.Combine(root, "blank.pdf"), Path.Combine(signatures, "me.png"));
        Assert.Equal(root, Shared.Root(settings));

        var pc = Path.Combine(home, "pc.last");
        var zen = new ZenState { Token = "t", Sent = ["1"] };
        await Shared.Sync(Api, new(settings, zen), root, signatures, pc, () => throw new InvalidOperationException("nothing to ask"));

        // Другое устройство: свои папки, те же настройки.
        var phone = Path.Combine(home, "phone");
        var got = Shared.Unpack((await Shared.Read(Api))!, new Settings(), Path.Combine(phone, "docs"), Path.Combine(phone, "signatures"));
        Assert.Equal(Path.Combine(phone, "docs", "blank.pdf"), got.Settings.Clients[0].TemplatePath);
        Assert.Equal(Path.Combine(phone, "docs"), got.Settings.Clients[0].OutputRoot);
        Assert.False(got.Settings.DarkTheme);
        await Shared.Signatures(Api, got.Settings, Path.Combine(phone, "signatures"));
        Assert.Equal("ink", File.ReadAllText(got.Settings.Clients[0].SignaturePath));

        // Телефон отправил в Zenmoney, компьютер поменял имя: складывается то и другое.
        Assert.Equal(["1", "2"], (await Shared.KeepZen(Api, new ZenState { Sent = ["2"] })).Sent);
        var changed = settings with { OwnerName = "B" };
        var merged = await Shared.Sync(Api, new(changed, zen), root, signatures, pc, () => throw new InvalidOperationException("only one side changed"));
        Assert.Equal("B", merged.Settings.OwnerName);
        Assert.Equal(["1", "2"], merged.Zen.Sent.Order());
        Assert.Equal("t", merged.Zen.Token);

        // Изменились обе стороны: спрашивают владельца.
        var asked = false;
        await Shared.Write(Api, Shared.Pack(changed with { OwnerName = "C" }, merged.Zen, root), []);
        var mine = await Shared.Sync(Api, new(changed with { OwnerName = "D" }, merged.Zen), root, signatures, pc, () => !(asked = true));
        Assert.True(asked);
        Assert.Equal("D", mine.Settings.OwnerName);
    }
}
