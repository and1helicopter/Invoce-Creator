using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InvoiceCreator;

/// <summary>Сколько динаров стоит единица валюты по среднему курсу Народного банка Сербии.</summary>
public record Rate(decimal Dinars, DateOnly Date);

/// <summary>Бесплатные службы без ключей: курс НБС и переводчик MyMemory.</summary>
public static class Online
{
    const int MaxBytes = 500;
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static readonly ConcurrentDictionary<(string, DateTime), Rate> rates = new();
    static readonly ConcurrentDictionary<(string, string), string> translations = new();

    internal static Func<string, Task<string>> Get = async url =>
    {
        using var answer = await http.GetAsync(url);
        return answer.IsSuccessStatusCode ? await answer.Content.ReadAsStringAsync() : throw new HttpRequestException($"HTTP {(int)answer.StatusCode}");
    };

    public static async Task<Rate> Rate(string currency)
    {
        if (currency == "RSD") return new(1, DateOnly.FromDateTime(DateTime.Today));
        var key = (currency, DateTime.Today);
        if (rates.TryGetValue(key, out var known)) return known;
        using var json = JsonDocument.Parse(await Get($"https://kurs.resenje.org/api/v1/currencies/{currency.ToLowerInvariant()}/rates/today"));
        var r = json.RootElement;
        return rates[key] = new(r.GetProperty("exchange_middle").GetDecimal() / r.GetProperty("parity").GetDecimal(),
            DateOnly.ParseExact(r.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    /// <summary>Переводит письмо по абзацам: Online.Translate(text, "ru", ["ACME LIMITED"]). Имена из списка, адреса и номера наружу не уходят.</summary>
    public static async Task<string> Translate(string text, string language, IEnumerable<string> names)
    {
        var hidden = string.Join("|", names.Where(n => n.Trim().Length > 2).OrderByDescending(n => n.Length).Select(n => Regex.Escape(n.Trim()))
            .Append(@"\S*@[^\s>)]*\w").Append(@"\S*\d\S*(?<![.,;:!?)])"));
        var parts = new List<string>();
        foreach (var part in Regex.Split(text, @"(\n\s*\n)").SelectMany(p => Split(p, MaxBytes)))
            parts.Add(await TranslatePart(part, language, hidden));
        return string.Concat(parts);
    }

    static async Task<string> TranslatePart(string part, string language, string hidden)
    {
        List<string> secrets = [];
        var masked = Regex.Replace(part, hidden, m => { secrets.Add(m.Value); return $"[{secrets.Count}]"; }, RegexOptions.IgnoreCase);
        if (!Regex.IsMatch(masked, @"\p{L}{2}")) return part;
        if (!translations.TryGetValue((masked, language), out var result))
        {
            using var json = JsonDocument.Parse(await Get($"https://api.mymemory.translated.net/get?langpair=Autodetect|{language}&q={Uri.EscapeDataString(masked.Trim())}"));
            result = json.RootElement.GetProperty("responseData").GetProperty("translatedText").GetString() ?? "";
            // Письмо уже на нужном языке.
            if (result == "PLEASE SELECT TWO DISTINCT LANGUAGES") return part;
            if (json.RootElement.GetProperty("responseStatus").ToString() != "200") throw new HttpRequestException(result);
            translations[(masked, language)] = result;
        }
        // Потерянная или повторённая метка исказила бы сумму или счёт: такой абзац остаётся в оригинале.
        var marks = Regex.Matches(result, @"\[(\d+)\]").Select(m => m.Groups[1].Value).Order();
        if (!marks.SequenceEqual(Enumerable.Range(1, secrets.Count).Select(i => i.ToString()).Order())) return part;
        result = Regex.Replace(result, @"\[(\d+)\]", m => secrets[int.Parse(m.Groups[1].Value) - 1]);
        return Regex.Match(part, @"^\s*").Value + result.Trim() + Regex.Match(part, @"\s*$").Value;
    }

    /// <summary>Режет абзац на куски не длиннее limit байт, по возможности после конца предложения.</summary>
    internal static IEnumerable<string> Split(string text, int limit)
    {
        while (Encoding.UTF8.GetByteCount(text) > limit)
        {
            var end = text.Length;
            while (Encoding.UTF8.GetByteCount(text.AsSpan(0, end)) > limit) end--;
            var head = text[..end];
            var cut = Regex.Match(head, @"^.*[.!?;]\s", RegexOptions.Singleline) is { Success: true } sentence ? sentence.Length
                : Regex.Match(head, @"^.*\s", RegexOptions.Singleline) is { Success: true } word && word.Value.Trim() != "" ? word.Length : end;
            yield return text[..cut];
            text = text[cut..];
        }
        if (text != "") yield return text;
    }
}
