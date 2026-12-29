using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace InvoiceCreator;

/// <summary>Токен и то, что нужно помнить между отправками; хранится зашифрованным.</summary>
public class ZenState
{
    public string Token { get; set; } = "";
    /// <summary>Номер нашего счёта → Id счёта Zenmoney; "" — не отправлять.</summary>
    public Dictionary<string, string> Accounts { get; set; } = [];
    /// <summary>Уже отправленные операции: удалённую в Zenmoney повторно не создаём.</summary>
    public HashSet<string> Sent { get; set; } = [];
    /// <summary>Пары «снятие — внесение», которые владелец разъединил.</summary>
    public HashSet<string> Apart { get; set; } = [];
}

public record ZenAccount(string Id, string Title, string Currency, int Instrument, List<string> SyncIds);

/// <summary>Операция на экране проверки. Sign: 1 приход, -1 расход, 0 перевод между своими счетами.</summary>
public record ZenLine(string Title, string Info, string Amount, decimal Value, string Currency, int Sign)
{
    /// <summary>Ключ пары наличных; "" — объединять или разъединять нечего.</summary>
    public string Pair { get; init; } = "";
    public string PairText => Info == "" || Pair == "" ? "" : Sign == 0 ? L.T("Разъединить") : L.T("Объединить в перевод");
}

/// <summary>Sent — Id обеих сторон перевода; Matched — стороны, найденные в Zenmoney. То и другое запоминается при отправке.</summary>
public record ZenPlan(List<(JsonObject Transaction, ZenLine Line, List<string> Sent)> New, int Existing, List<string> Matched);

/// <summary>Синхронизация с api.zenmoney.ru/v8/diff: ZenmoneyApi.Plan(счета, с даты, состояние, ответ сервера).</summary>
public static class ZenmoneyApi
{
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static async Task<JsonNode> Post(string token, JsonObject body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.zenmoney.ru/v8/diff/")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
        };
        using var answer = await http.SendAsync(request);
        if (answer.StatusCode == HttpStatusCode.Unauthorized) throw new UserException(L.T("Zenmoney не принял токен. Получите новый."));
        var text = await answer.Content.ReadAsStringAsync();
        if (!answer.IsSuccessStatusCode) throw new UserException(L.F($"Zenmoney ответил ошибкой {(int)answer.StatusCode}: {text[..Math.Min(text.Length, 300)]}"));
        return JsonNode.Parse(text)!;
    }

    public static JsonObject Request(long serverTimestamp) =>
        new() { ["currentClientTimestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["serverTimestamp"] = serverTimestamp };

    static IEnumerable<JsonNode> Items(JsonNode data, string name) => (data[name] as JsonArray ?? []).OfType<JsonNode>();

    /// <summary>UUID версии 4 из хеша: другие значения Zenmoney отклоняет.</summary>
    static string Uuid(string key)
    {
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)).ToString().ToCharArray();
        (id[14], id[19]) = ('4', "89ab"[Convert.ToInt32(id[19].ToString(), 16) % 4]);
        return new(id);
    }

    public static string Money(decimal d) => d.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));

    public static List<ZenAccount> Accounts(JsonNode data)
    {
        var codes = Items(data, "instrument").ToDictionary(i => (int)i["id"]!, i => (string)i["shortTitle"]!);
        return Items(data, "account").Where(a => a["archive"]?.GetValue<bool>() != true)
            .Select(a => new ZenAccount((string)a["id"]!, (string)a["title"]!, codes.GetValueOrDefault((int)a["instrument"]!, ""), (int)a["instrument"]!,
                (a["syncID"] as JsonArray ?? []).Select(s => s!.ToString()).ToList()))
            .OrderBy(a => a.Title).ToList();
    }

    /// <summary>Выбранный раньше счёт, иначе с тем же названием или номером. "" — не отправлять.</summary>
    public static string Match(BankAccount account, List<ZenAccount> accounts, ZenState state)
    {
        var fit = accounts.Where(z => z.Currency == account.Last.Currency).ToList();
        if (state.Accounts.TryGetValue(account.Last.Account, out var chosen) && (chosen == "" || fit.Any(z => z.Id == chosen))) return chosen;
        return fit.FirstOrDefault(z => z.Title == Zenmoney.Title(account) || z.SyncIds.Contains(account.Number)
            || account.Last.Iban != "" && z.SyncIds.Contains(account.Last.Iban))?.Id ?? "";
    }

    /// <summary>Что отправить. Каждая сторона перевода проверяется отдельно: по Id или по дате, счёту и сумме в Zenmoney.</summary>
    public static ZenPlan Plan(List<BankAccount> accounts, DateOnly from, ZenState state, JsonNode data)
    {
        var zen = Accounts(data);
        var targets = accounts.ToDictionary(a => a.Last.Account, a => zen.FirstOrDefault(z => z.Id == Match(a, zen, state)));
        var user = (long)(Items(data, "user").FirstOrDefault(u => u["parent"] == null) ?? throw new UserException(L.T("Zenmoney не вернул пользователя.")))["id"]!;

        // Номер среди одинаковых делает Id постоянным, какие бы выписки ни добавились позже.
        var ids = new Dictionary<Operation, string>(ReferenceEqualityComparer.Instance);
        Dictionary<string, int> seen = [];
        foreach (var account in accounts)
            foreach (var o in account.Statements.SelectMany(s => s.Statement.Operations))
            {
                var key = string.Join("|", account.Last.Account, o.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    o.Amount.ToString("0.00", CultureInfo.InvariantCulture), o.Counterparty, o.Purpose);
                var n = seen[key] = seen.GetValueOrDefault(key) + 1;
                ids[o] = Uuid($"{key}|{n}");
            }

        var server = Items(data, "transaction").ToList();
        var known = server.Select(t => (string)t["id"]!).Concat(state.Sent).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var signs = ids.ToDictionary(p => p.Value, p => Math.Sign(p.Key.Amount), StringComparer.OrdinalIgnoreCase);
        // Движения по счетам, уже записанные в Zenmoney. Своя операция не должна сойти ещё и за чужую.
        Dictionary<(string, string, decimal), int> there = [];
        foreach (var t in server.Where(t => t["deleted"]?.GetValue<bool>() != true))
        {
            var own = signs.GetValueOrDefault((string)t["id"]!);
            foreach (var (account, sum) in new[] { ("outcomeAccount", -t["outcome"]!.GetValue<decimal>()), ("incomeAccount", t["income"]!.GetValue<decimal>()) })
                if (sum != 0 && Math.Sign(sum) != own)
                {
                    var leg = ((string)t["date"]!, (string)t[account]!, sum);
                    there[leg] = there.GetValueOrDefault(leg) + 1;
                }
        }

        // Перевод записан датой списания, а внесение наличных бывает позже.
        var taken = new Dictionary<Operation, DateOnly>(ReferenceEqualityComparer.Instance);
        foreach (var pair in Zenmoney.Moves(accounts).Where(m => m.Length > 1)) taken[pair[1].Operation] = pair[0].Operation.Date;

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<(JsonObject, ZenLine, List<string>)> fresh = [];
        List<string> matched = [];
        var existing = 0;
        foreach (var move in Zenmoney.Moves(accounts, state.Apart).OrderBy(m => m[0].Operation.Date))
        {
            var mapped = move.Where(s => targets[s.Account.Account] != null && s.Operation.Amount != 0).ToList();
            if (mapped.Count == 0 || move[0].Operation.Date < from) continue;
            var sides = mapped.Where(s =>
            {
                if (known.Contains(ids[s.Operation])) return false;
                (string, string, decimal) Leg(DateOnly d) => (d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), targets[s.Account.Account]!.Id, s.Operation.Amount);
                var leg = Leg(s.Operation.Date);
                if (there.GetValueOrDefault(leg) == 0 && taken.TryGetValue(s.Operation, out var earlier)) leg = Leg(earlier);
                if (there.GetValueOrDefault(leg) == 0) return true;
                there[leg]--;
                matched.Add(ids[s.Operation]);
                return false;
            }).ToList();
            if (sides.Count == 0)
            {
                existing++;
                continue;
            }
            var (first, last) = (sides[0], sides[^1]);
            var (source, target) = (targets[first.Account.Account]!, targets[last.Account.Account]!);
            var id = ids[first.Operation];
            var (spent, received) = (first.Operation.Amount < 0 ? -first.Operation.Amount : 0, last.Operation.Amount > 0 ? last.Operation.Amount : 0);
            var t = new JsonObject
            {
                ["id"] = id, ["user"] = user, ["created"] = now, ["changed"] = now, ["deleted"] = false, ["hold"] = false, ["viewed"] = true,
                ["date"] = first.Operation.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["outcomeAccount"] = source.Id, ["outcomeInstrument"] = source.Instrument, ["outcome"] = spent,
                ["incomeAccount"] = target.Id, ["incomeInstrument"] = target.Instrument, ["income"] = received,
                ["payee"] = sides.Count > 1 || first.Operation.Counterparty == "" ? null : first.Operation.Counterparty,
                ["comment"] = first.Operation.Purpose == "" ? null : first.Operation.Purpose,
            };
            // Сервер отклоняет операцию, если нет хотя бы одного поля, даже пустого.
            foreach (var empty in new[] { "source", "qrCode", "incomeBankID", "outcomeBankID", "tag", "merchant", "reminderMarker", "originalPayee", "mcc", "opIncome", "opIncomeInstrument", "opOutcome", "opOutcomeInstrument", "latitude", "longitude" })
                t[empty] = null;
            var operation = first.Operation;
            var transfer = sides.Count > 1;
            var account = transfer ? $"{source.Title} → {target.Title}" : source.Title;
            var cash = Zenmoney.IsWithdrawal(operation);
            var pair = cash && (transfer || state.Apart.Contains(Zenmoney.PairKey(first.Account, operation))) ? Zenmoney.PairKey(first.Account, operation) : "";
            var title = transfer && cash ? L.T("Снятие и внесение наличных")
                : !transfer && operation.Counterparty != "" ? operation.Counterparty : operation.Purpose;
            var info = $"{operation.Date.ToString("d MMMM yyyy", L.Culture)} · {account}" + (title != operation.Purpose && operation.Purpose != "" ? $"\n{operation.Purpose}" : "");
            var amount = transfer && source.Currency == target.Currency ? $"{Money(spent)} {source.Currency}" : transfer ? $"{Money(spent)} {source.Currency} → {Money(received)} {target.Currency}"
                : $"{(operation.Amount > 0 ? "+" : "−")}{Money(Math.Abs(operation.Amount))} {source.Currency}";
            fresh.Add((t, new(title, info, amount, operation.Amount, source.Currency, transfer ? 0 : Math.Sign(operation.Amount)) { Pair = pair }, mapped.Select(x => ids[x.Operation]).ToList()));
        }
        return new(fresh, existing, matched);
    }
}
