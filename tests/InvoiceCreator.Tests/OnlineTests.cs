using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace InvoiceCreator.Tests;

public class OnlineTests
{
    static readonly List<string> asked = [];
    internal static List<string> Asked { get { lock (asked) return [.. asked]; } }

    /// <summary>Тесты не ходят в сеть: курс всегда 120, а «перевод» — тот же текст с пометкой языка.</summary>
    [ModuleInitializer]
    internal static void Offline() => Online.Get = url =>
    {
        if (url.Contains("kurs.resenje.org")) return Task.FromResult("""{"code":"EUR","date":"2026-12-28","parity":1,"exchange_middle":120.0}""");
        var query = Uri.UnescapeDataString(url[(url.IndexOf("&q=") + 3)..]);
        lock (asked) asked.Add(query);
        var language = url.Split("Autodetect|")[1].Split('&')[0];
        var (status, text) = query switch
        {
            "Same language" => (403, "PLEASE SELECT TWO DISTINCT LANGUAGES"),
            "Limit" => (429, "MYMEMORY WARNING"),
            _ => (200, $"[{language}] " + query.Replace("Lost [1]", "Lost")),
        };
        return Task.FromResult(JsonSerializer.Serialize(new { responseStatus = status, responseData = new { translatedText = text } }));
    };

    [Fact]
    public async Task Letter_is_translated_without_names_and_numbers()
    {
        var text = "Poštovani Petar Petrović,\npriliv 1.234,00 EUR od kupac limited.\n\nRS35 0000 0000\n\nPišite na a.b@bank.rs, hvala.";
        Assert.Equal("[ru] " + text.Replace("\n\nPišite", "\n\n[ru] Pišite").Replace("RS35 0000 0000", "RS35 0000 0000"),
            await Online.Translate(text, "ru", ["Petar Petrović", "KUPAC LIMITED", ""]));
        Assert.Contains("Poštovani [1],\npriliv [2] EUR od [3].", Asked);
        Assert.Contains("Pišite na [1], hvala.", Asked);
        Assert.DoesNotContain(Asked, q => q.Contains("RS35") || q.Contains("Petar Petrović"));
        Assert.Equal("Same language", await Online.Translate("Same language", "en", []));
        Assert.Equal("Lost 500", await Online.Translate("Lost 500", "en", []));
        await Assert.ThrowsAsync<HttpRequestException>(() => Online.Translate("Limit", "ru", []));
    }

    [Fact]
    public void Long_paragraph_is_cut_after_sentences()
    {
        var text = string.Concat(Enumerable.Repeat("Šaljemo račun žurno. ", 60)) + new string('ž', 700);
        var parts = Online.Split(text, 500).ToList();
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => Assert.InRange(Encoding.UTF8.GetByteCount(p), 1, 500));
        Assert.EndsWith(". ", parts[0]);
    }
}
