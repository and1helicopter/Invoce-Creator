using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Android.Views;

namespace InvoiceCreator.Mobile;

public partial class MainActivity
{
    async Task SendToZenmoney()
    {
        // Свежие выписки и список уже отправленного с компьютера.
        if (!await Sync()) throw new UserException(L.T("Без связи отправить нельзя."));
        if (shared == null || shared.Zen.Token == "")
            throw new UserException(L.T("Токен Zenmoney задаётся на компьютере; после этого нажмите там «Настройки для телефона»."));
        if (data?.Accounts is not { Count: > 0 } accounts) throw new UserException(L.T("Выгружать нечего: выписок пока нет."));
        var state = shared.Zen;
        var server = await ZenmoneyApi.Post(state.Token, ZenmoneyApi.Request(0));
        var zen = ZenmoneyApi.Accounts(server);
        var from = accounts.Min(a => a.Start(null));

        var rows = ui.Column();
        void Show()
        {
            rows.RemoveAllViews();
            List<View> map = [];
            foreach (var account in accounts)
            {
                var chosen = ZenmoneyApi.Match(account, zen, state);
                var choices = zen.Where(z => z.Currency == account.Last.Currency).Select(z => (z.Id, z.Title)).Prepend(("", L.T("Не отправлять"))).ToList();
                map.Add(ui.Item("▾", Zenmoney.Title(account), choices.First(c => c.Item1 == chosen).Item2, click: () =>
                    new AlertDialog.Builder(this)!.SetItems(choices.Select(c => c.Item2).ToArray(), (_, e) =>
                    {
                        state.Accounts[account.Last.Account] = choices[e.Which].Item1;
                        Show();
                    })!.Show()));
            }
            map.Add(ui.Item("▾", L.T("С даты"), from.ToString("d MMMM yyyy", L.Culture), click: () => new DatePickerDialog(this, (_, e) =>
            {
                from = DateOnly.FromDateTime(e.Date);
                Show();
            }, from.Year, from.Month - 1, from.Day).Show()));
            rows.AddView(ui.Card(map));
        }
        Show();

        OpenKept(Page("Zenmoney", [ui.Head(L.T("Какие счета куда отправлять")), rows], footer: ui.Button(L.T("Проверить"), () => _ = Once(async () =>
        {
            foreach (var account in accounts) state.Accounts[account.Last.Account] = ZenmoneyApi.Match(account, zen, state);
            await KeepZen(state);
            if (state.Accounts.Values.All(v => v == "")) throw new UserException(L.T("Выберите хотя бы один счёт Zenmoney."));
            await Preview(accounts, from, state);
        }))));
    }

    async Task Preview(List<BankAccount> accounts, DateOnly from, ZenState state)
    {
        var server = await ZenmoneyApi.Post(state.Token, ZenmoneyApi.Request(0));
        var plan = ZenmoneyApi.Plan(accounts, from, state, server);
        if (plan.New.Count == 0)
        {
            state.Sent.UnionWith(plan.Matched);
            await KeepZen(state);
            throw new UserException(L.F($"Отправлять нечего. Уже есть в Zenmoney: {plan.Existing}."));
        }
        var lines = plan.New.Select(t => t.Line).Reverse().Select(l => ui.Item(l.Sign > 0 ? "↓" : l.Sign < 0 ? "↑" : "⇄", l.Title,
            l.Info + (l.PairText == "" ? "" : $"\n{l.PairText}"), l.Amount, income: l.Sign > 0,
            click: l.PairText == "" ? null : () => _ = Once(async () =>
            {
                if (!state.Apart.Remove(l.Pair)) state.Apart.Add(l.Pair);
                await KeepZen(state);
                Back();
                await Preview(accounts, from, state);
            })));

        OpenKept(Page(L.T("Проверка"), [ui.Head(L.F($"Новых операций: {plan.New.Count}. Уже есть в Zenmoney: {plan.Existing}.")), ui.Card(lines)],
            footer: ui.Button(L.F($"Отправить операций: {plan.New.Count}"), () => _ = Once(async () =>
            {
                if (!await Ask(L.F($"Отправить операций: {plan.New.Count}") + "?", L.T("Отправить"))) return;
                var request = ZenmoneyApi.Request((long)server["serverTimestamp"]!);
                request["transaction"] = new JsonArray(plan.New.Select(t => t.Transaction.DeepClone()).ToArray());
                await ZenmoneyApi.Post(state.Token, request);
                state.Sent.UnionWith(plan.New.SelectMany(t => t.Sent).Concat(plan.Matched));
                opened.Clear();
                Render();
                Say(L.F($"Отправлено операций: {plan.New.Count}."));
                await KeepZen(state);
            }))));
    }

    async Task KeepZen(ZenState state)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await Token(ask: false));
        var drive = new Drive(http);
        state.Sent.UnionWith((await Task.Run(() => Shared.KeepZen(drive, state))).Sent);
        shared = shared! with { Zen = state };
    }
}
