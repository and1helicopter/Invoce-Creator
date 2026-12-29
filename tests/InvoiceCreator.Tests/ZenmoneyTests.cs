using System.Text.Json.Nodes;

namespace InvoiceCreator.Tests;

/// <summary>Сервер Zenmoney в памяти: два счёта с нашими названиями и всё, что ему прислали.</summary>
public class FakeZenmoney
{
    public List<JsonNode> Transactions { get; } = [];

    public Task<JsonNode> Post(string token, JsonObject body)
    {
        foreach (var t in body["transaction"] as JsonArray ?? []) Transactions.Add(t!.DeepClone());
        var data = JsonNode.Parse("""
            {"serverTimestamp":1,"instrument":[{"id":1,"shortTitle":"RSD"},{"id":2,"shortTitle":"EUR"}],"user":[{"id":7,"parent":null}],
             "account":[{"id":"r","title":"RSD 145-0000000000000-11","instrument":1,"archive":false},{"id":"e","title":"Евро","instrument":2,"syncID":["000-0000000000000-11"]}]}
            """)!;
        data["transaction"] = new JsonArray(Transactions.Select(t => t.DeepClone()).ToArray());
        return Task.FromResult(data);
    }
}

public class ZenmoneyTests
{
    static BankAccount Account(params Operation[] operations) => BankAccount.FromLists([(new("145-0000000000000-11", "", "RSD", new(2026, 12, 29), 0,
        0, operations.Sum(o => o.Amount), [.. operations], new DateOnly(2026, 12, 1)), "a.pdf")]);

    static Operation Op(int day, decimal amount) => new("", new(2026, 12, day), amount, "", "Uplata", "");

    [Fact]
    public async Task Plan_skips_what_was_sent_or_is_already_there()
    {
        var server = new FakeZenmoney();
        server.Transactions.Add(JsonNode.Parse("""{"id":"manual","date":"2026-12-24","outcomeAccount":"r","outcome":0,"incomeAccount":"r","income":100}""")!);
        var data = await server.Post("t", []);
        var state = new ZenState();
        var accounts = new List<BankAccount> { Account(Op(24, 100), Op(24, 100), Op(25, -5)) };

        var plan = ZenmoneyApi.Plan(accounts, DateOnly.MinValue, state, data);
        // Одна из двух одинаковых уже заведена вручную.
        Assert.Equal((2, 1), (plan.New.Count, plan.Existing));
        Assert.All(plan.New, t => Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", (string)t.Transaction["id"]!));
        Assert.Equal(("changed comment created date deleted hold id income incomeAccount incomeBankID incomeInstrument latitude longitude mcc merchant opIncome "
            + "opIncomeInstrument opOutcome opOutcomeInstrument originalPayee outcome outcomeAccount outcomeBankID outcomeInstrument payee qrCode reminderMarker source tag user viewed").Split(' '),
            plan.New[0].Transaction.Select(p => p.Key).Order(StringComparer.Ordinal));
        var expense = plan.New[1].Transaction;
        Assert.Equal(("r", "r", 5m, 0m, 7L), ((string)expense["outcomeAccount"]!, (string)expense["incomeAccount"]!, (decimal)expense["outcome"]!, (decimal)expense["income"]!, (long)expense["user"]!));

        // Отправленное и потом удалённое в Zenmoney не возвращается, а Id не зависит от новых выписок.
        state.Sent.UnionWith(plan.New.SelectMany(t => t.Sent).Concat(plan.Matched));
        var more = ZenmoneyApi.Plan([Account(Op(23, 1), Op(24, 100), Op(24, 100), Op(25, -5))], DateOnly.MinValue, state, data);
        Assert.Equal((1, 3), (more.New.Count, more.Existing));

        // Совпавшее с ручной записью тоже запомнено: изменение её даты в Zenmoney не приведёт к повтору.
        Assert.Empty(ZenmoneyApi.Plan(accounts, DateOnly.MinValue, state, await new FakeZenmoney().Post("t", [])).New);

        state.Accounts["145-0000000000000-11"] = "";
        Assert.Empty(ZenmoneyApi.Plan(accounts, DateOnly.MinValue, state, data).New);
    }

    [Fact]
    public async Task Cash_moved_to_the_personal_account_is_one_transfer()
    {
        Statement Day(string number, int day, params Operation[] operations) =>
            new(number, "", "RSD", new(2026, 12, day), 1, 0, operations.Sum(o => o.Amount), [.. operations]);
        var business = new BankAccount([(Day("145-0000000000000-22", 24, new Operation("1", new(2026, 12, 24), -70000, "PETAR PR", "Isplata gotovine", "")), "b.pdf")]);
        var personal = Account(new Operation("", new(2026, 12, 25), 70000, "", "Uplata na tekuci racun", ""));
        var data = await new FakeZenmoney().Post("t", []);
        var state = new ZenState { Accounts = { ["145-0000000000000-22"] = "r", ["145-0000000000000-11"] = "r" } };

        var pair = Assert.Single(ZenmoneyApi.Plan([business, personal], DateOnly.MinValue, state, data).New);
        Assert.Equal((0, "70 000,00 RSD", 70000m, 70000m), (pair.Line.Sign, pair.Line.Amount.Replace('\u00a0', ' '), (decimal)pair.Transaction["outcome"]!, (decimal)pair.Transaction["income"]!));

        // Отправленный перевод не уходит по частям ни после разъединения, ни со счётом «Не отправлять».
        var server = new FakeZenmoney();
        await server.Post("t", new() { ["transaction"] = new JsonArray(pair.Transaction.DeepClone()) });
        var after = await server.Post("t", []);
        foreach (var changed in new[] { new ZenState { Accounts = state.Accounts, Apart = [pair.Line.Pair] }, new ZenState { Accounts = new() { ["145-0000000000000-22"] = "", ["145-0000000000000-11"] = "r" } } })
            Assert.Empty(ZenmoneyApi.Plan([business, personal], DateOnly.MinValue, changed, after).New);
        // Есть только одна сторона: дописывается только недостающая.
        var half = new FakeZenmoney();
        half.Transactions.Add(JsonNode.Parse("""{"id":"m","date":"2026-12-25","outcomeAccount":"r","outcome":0,"incomeAccount":"r","income":70000}""")!);
        var rest = Assert.Single(ZenmoneyApi.Plan([business, personal], DateOnly.MinValue, state, await half.Post("t", [])).New);
        Assert.Equal((-1, 0m), (rest.Line.Sign, (decimal)rest.Transaction["income"]!));

        state.Apart.Add(pair.Line.Pair);
        var apart = ZenmoneyApi.Plan([business, personal], DateOnly.MinValue, state, data).New;
        Assert.Equal([-1, 1], apart.Select(t => t.Line.Sign));
        Assert.Equal(pair.Line.Pair, apart[0].Line.Pair);
    }
}
