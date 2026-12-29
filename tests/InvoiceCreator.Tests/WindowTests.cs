using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace InvoiceCreator.Tests;

public class WindowTests
{
    static readonly string Out = Path.Combine(AppContext.BaseDirectory, "ui"), MailOut = Path.Combine(AppContext.BaseDirectory, "ui-mail");

    /// <summary>Проходит весь сценарий в обеих темах и сохраняет снимки экранов в папку ui.</summary>
    [Fact]
    public void Full_scenario_in_both_themes() => RunSta(() =>
    {
        if (Directory.Exists(Out)) Directory.Delete(Out, true);
        Directory.CreateDirectory(Out);
        var signature = Path.Combine(Out, "signature.png");
        SaveSignature(signature);

        var defaults = TestOwner.Settings();
        var source = Directory.GetFiles(Path.Combine(defaults.Clients[0].OutputRoot, "2026-12"), "*empty.pdf").Single();
        var settings = defaults;
        settings.Clients[0].OutputRoot = Path.Combine(Out, "docs");
        settings.Clients[0].SignaturePath = settings.Clients[0].NoticeSignaturePath = signature;

        foreach (var (theme, width, height) in new[] { ("light", 960, 680), ("dark", 800, 600) })
        {
            var w = new MainWindow(settings, _ => new FakeMailbox()) { Width = width, Height = height, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000 };
            w.Show();
            w.ApplyTheme(theme == "dark");
            // Пустой архив ведёт сразу к созданию, непустой открывается сам.
            Assert.Equal(Visibility.Visible, (theme == "light" ? (FrameworkElement)w.UploadView : w.ArchiveView).Visibility);
            Snap(w, theme + "-1-start");

            w.LoadBankFile(settings.Clients[0].ContractPath);
            Assert.NotEqual(Visibility.Visible, w.ReviewView.Visibility);
            Assert.NotEqual("", w.Message.Text);
            w.UpdateLayout();
            w.Message.SelectAll();
            Assert.Equal(w.Message.Text, w.Message.SelectedText);
            Assert.True(w.Message is { IsReadOnly: true, ActualHeight: > 10 });

            w.LoadBankFile(source);
            Assert.Equal(("2", "2026-12", ""), (w.Number.Text, w.Folder.Text, w.Message.Text));
            Snap(w, theme + "-2-review");

            Assert.Equal(settings.Clients[0].Name, ((Client)w.ClientPicker.SelectedItem).Name);

            w.ClientPicker.SelectedItem = null;
            Assert.Contains("не найден среди заказчиков", w.Message.Text);
            w.ClientPicker.SelectedIndex = 0;
            Assert.Equal("", w.Message.Text);

            var amount = w.Amount.Text;
            w.Amount.Text = "1.234";
            w.Create(_ => throw new Exception("не должно дойти до записи"));
            Assert.Contains("Сумма", w.Message.Text);
            Snap(w, theme + "-3-error");

            w.Amount.Text = amount;
            var asked = false;
            w.Create(_ => { asked = true; return false; });
            // Во второй теме файлы уже существуют: отказ от замены оставляет экран проверки.
            Assert.Equal(theme == "dark", asked);
            if (asked)
            {
                Assert.Equal(Visibility.Visible, w.ReviewView.Visibility);
                w.Create(_ => true);
            }
            Assert.Equal(Visibility.Visible, w.ArchiveView.Visibility);
            WaitFor(w, () => Details(w)?.Reply != null);
            Assert.Contains(TestOwner.Settings().Clients[0].Name, Details(w)!.Reply!.Text);
            Snap(w, theme + "-4-done");
            var extra = Path.Combine(Out, "Potvrda.pdf");
            File.WriteAllText(extra, "x");
            w.AddDocuments(Details(w)!.Inflow, false, [extra], _ => true);
            WaitFor(w, () => Details(w)!.Outgoing.Count == 4);
            Assert.Contains(Details(w)!.Reply!.Files, f => f.Name == "Potvrda.pdf");
            Assert.Contains("091,00 EUR", Details(w)!.Amount);
            Snap(w, theme + "-8-archive");
            CheckRefill(w, Path.Combine(Out, "docs"), theme);
            WaitFor(w, w.Preview("Invoice.pdf", File.ReadAllBytes(Directory.GetFiles(Path.Combine(Out, "docs", "2026-12", Archive.Outgoing), "Invoice*").Single()), "x"));
            Assert.Equal((Visibility.Visible, 1), (w.PreviewView.Visibility, w.PreviewPages.Items.Count));
            Snap(w, theme + "-10-preview");
            w.ShowHome();
            w.OpenSettings();
            Snap(w, theme + "-5-settings");

            Settings? saved = null;
            w.AddClient(new Client { Name = "ACME LIMITED", Annexes = [@"C:\docs\Aneks 1.pdf"] });
            w.ContractPath.Text = @"C:\docs\contract.pdf";
            Snap(w, theme + "-6-new-client");
            var scan = Path.Combine(Out, "scan.png");
            SaveSignature(scan, Brushes.White, Brushes.Navy);
            w.AddSignature(scan, Path.Combine(Out, "signatures"), w.SignaturePicker);
            Assert.NotNull(w.SignaturePreview.Source);
            Assert.Null(w.NoticeSignaturePreview.Source);
            w.NoticeSignaturePicker.SelectedValue = signature;
            Assert.NotNull(w.NoticeSignaturePreview.Source);
            // Подпись одного профиля не должна меняться при переходе на другой и обратно.
            w.ClientList.SelectedIndex = 0;
            Assert.Equal((signature, signature), (w.SignaturePicker.SelectedValue, w.NoticeSignaturePicker.SelectedValue));
            w.ClientList.SelectedIndex = 1;
            w.ProfileScroll.ScrollToEnd();
            Snap(w, theme + "-7-new-client-end");
            w.ClientName.Text = TestOwner.Settings().Clients[0].Name;
            w.SaveSettings(s => saved = s);
            Assert.Null(saved);
            Assert.Contains("повторяться", w.Message.Text);
            w.ClientName.Text = "ACME D.O.O.";
            w.SaveSettings(s => saved = s);
            Assert.Equal(2, saved!.Clients.Count);
            Assert.Equal(("ACME D.O.O.", @"C:\docs\contract.pdf"), (saved.Clients[1].Name, saved.Clients[1].ContractPath));
            Assert.Equal(signature, saved.Clients[0].SignaturePath);
            Assert.StartsWith(Path.Combine(Out, "signatures"), saved.Clients[1].SignaturePath);
            Assert.Equal((signature, signature), (saved.Clients[0].NoticeSignaturePath, saved.Clients[1].NoticeSignaturePath));
            Assert.Single(settings.Clients);
            Assert.Equal(Visibility.Visible, w.ArchiveView.Visibility);
            w.Close();
        }
        Assert.Equal(5, Archive.Files(Path.Combine(Out, "docs", "2026-12")).Count());
    });

    internal static InflowDetails? Details(MainWindow w) => w.ArchiveDetails.Items.Count == 1 ? w.ArchiveDetails.Items[0] as InflowDetails : null;

    /// <summary>От нового письма банка до зачисления денег, в обеих темах.</summary>
    static IEnumerable<T> Find<T>(DependencyObject parent, Func<T, bool> match) where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i))
            .SelectMany(c => (c is T t && match(t) ? new[] { t } : []).Concat(Find(c, match)));

    [Fact]
    public void Bank_letter_becomes_sent_inflow() => RunSta(() =>
    {
        foreach (var (theme, width, height) in new[] { ("light", 960, 680), ("dark", 800, 600) })
        {
            var folder = Path.Combine(MailOut, theme);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            var settings = TestOwner.Settings();
            var client = MailTests.MailClient(settings.Clients[0]);
            var source = Directory.GetFiles(Path.Combine(client.OutputRoot, "2026-12"), "*empty.pdf").Single();
            client.OutputRoot = Path.Combine(folder, "docs");
            client.MailLabel = "Posao/Banka";
            settings.BackupFolders.Add(Directory.CreateDirectory(Path.Combine(folder, "drive")).FullName);
            var box = new FakeMailbox();
            var w = new MainWindow(settings, _ => box) { Width = width, Height = height, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000 };
            w.Show();
            w.ApplyTheme(theme == "dark");

            WaitFor(w, w.CheckMail());
            Assert.Contains("не подключён", w.MailStatus.Text);
            w.OpenSettings();
            Assert.Equal("Ящик не подключён", w.MailboxState.Text);
            w.ProfileScroll.ScrollToVerticalOffset(620);
            Snap(w, theme + "-1-connect", folder);
            WaitFor(w, w.ConnectMail("client.json"));
            Assert.Equal("Ящик подключён", w.MailboxState.Text);
            w.ProfileScroll.ScrollToEnd();
            Snap(w, theme + "-2-mail-settings", folder);

            var day = DateTime.Today.AddDays(-3).AddHours(12);
            box.Messages["n"] = new(MailTests.Message(MailTests.Bank, "Poštovani,\n\nObaveštavamo Vas o prispeću deviznog priliva.", "n@bank", day, source), false);
            box.Messages["other"] = new(MailTests.Message("sc@izvod.rs", "Izvod bez priliva", "o@izvod", day), false);
            box.NoLabel = true;
            w.SaveSettings(_ => { });
            WaitFor(w, () => w.MailStatus.Text.Contains("Письма не разложены"));
            box.NoLabel = false;
            WaitFor(w, w.CheckMail());
            Assert.Equal(["n", "other"], box.Labelled.Order());
            WaitFor(w, () => w.ArchiveDetails.Items.Count == 1 && w.ArchiveDetails.Items[0] is NewLetter);
            Assert.Empty(Archive.Scan([client.OutputRoot]));
            Snap(w, theme + "-3-new-letter", folder);

            var others = (ArchiveNode)w.ArchiveTree.Items[^1]!;
            Assert.Equal((Archive.OthersTitle, 1), (others.Title, others.Others.Count));
            others.IsSelected = true;
            WaitFor(w, () => w.ArchiveDetails.Items[0] is Letter);
            Assert.Equal(Visibility.Visible, w.Banner.Visibility);
            Snap(w, theme + "-3-others", folder);
            w.ShowHome();
            WaitFor(w, () => w.ArchiveDetails.Items[0] is NewLetter);

            w.FillLetter((NewLetter)w.ArchiveDetails.Items[0]);
            Assert.Equal((Visibility.Visible, "2"), (w.ReviewView.Visibility, w.Number.Text));
            w.Create(_ => throw new Exception("заменять нечего"));
            WaitFor(w, () => Details(w)?.Reply != null && w.MailStatus.Text.StartsWith("Почта проверена"));
            Assert.Equal((Archive.ToSend, 1, 3), (Details(w)!.Inflow.State, Details(w)!.Letters.Count, Details(w)!.Reply!.Files.Count));
            Assert.Equal(Visibility.Collapsed, w.Banner.Visibility);
            Snap(w, theme + "-4-ready", folder);

            // Повторная проверка ничего не скачивает заново и не стирает правку черновика.
            var reads = box.Reads;
            Details(w)!.Reply!.Text += " P.S.";
            WaitFor(w, w.CheckMail());
            Assert.Equal(reads, box.Reads);
            Assert.EndsWith("P.S.", Details(w)!.Reply!.Text);

            var question = "";
            WaitFor(w, w.SendReply(Details(w)!, q => { question = q; return false; }));
            Assert.Contains("devizni.prilivi@bank.rs", question);
            Assert.Contains("Invoice No. 2", question);
            Assert.Empty(box.Sent);

            // Письмо ушло, но копия не прочиталась: предлагать его второй раз нельзя.
            box.FailRead = true;
            WaitFor(w, w.SendReply(Details(w)!, _ => true));
            WaitFor(w, () => Details(w)?.Reply == null);
            Assert.Contains("Копия появится", w.MailStatus.Text);
            box.FailRead = false;
            WaitFor(w, w.CheckMail());
            WaitFor(w, () => Details(w)?.Sent.Count == 1);
            Assert.Null(Assert.Single(box.Sent).Thread);
            Assert.Null(Details(w)!.Reply);

            // Порядок писем задаёт время в имени файла, с точностью до секунды.
            Thread.Sleep(1100);
            var answer = MailTests.Message(MailTests.Bank, "Molimo vas da obaveštenje potpišete kao na KDP kartonu.", "q@bank", DateTime.Now);
            answer.InReplyTo = box.Sent[0].Message.MessageId;
            box.Messages["q"] = new(answer, false);
            WaitFor(w, w.CheckMail());
            WaitFor(w, () => Details(w)?.Inflow.State == Archive.Answered);
            Assert.Equal([LetterKind.Bank, LetterKind.Sent, LetterKind.Bank], Details(w)!.Letters.Select(l => l.Kind));
            Assert.StartsWith("Molimo vas", Details(w)!.Letters[^1].Text);
            var translate = Find<Button>(w.ArchiveDetails, b => b.Content as string == "Перевести").First();
            WaitFor(w, w.Translate(translate));
            var translation = (Border)translate.Tag;
            Assert.StartsWith("[ru] Poštovani", ((TextBox)translation.Child).Text);
            Assert.Equal((true, "Скрыть перевод"), (translation.IsVisible, translate.Content));
            Snap(w, theme + "-5-answered", folder);
            w.DetailsScroll.ScrollToTop();
            Snap(w, theme + "-5-translated", folder);
            WaitFor(w, w.Translate(translate));
            Assert.False(translation.IsVisible);
            // В письмах из приложения нет имени отправителя, но и подпись не должна уходить переводчику.
            WaitFor(w, w.Translate(Find<Button>(w.ArchiveDetails, b => b.DataContext is Letter { Kind: LetterKind.Sent } && b.Content as string == "Перевести").First()));
            Assert.DoesNotContain(OnlineTests.Asked, q => q.Contains(Documents.Owner.Split(' ')[^1], StringComparison.OrdinalIgnoreCase) || q.Contains(TestOwner.Settings().Clients[0].Name));
            Thread.Sleep(1100);
            Details(w)!.Reply!.Text = "Šaljem ponovo.";
            WaitFor(w, w.SendReply(Details(w)!, _ => true));
            Assert.Equal("thread-q", box.Sent[1].Thread);
            Assert.Contains("sent2", box.Labelled);

            var statement = MailTests.Statement(folder, "ref: " + BankNotice.Read(File.ReadAllBytes(source)).Reference);
            box.Messages["s"] = new(MailTests.Message("sc@izvod.rs", "izvod", "s@izvod", DateTime.Now.AddMinutes(9), statement), false);
            WaitFor(w, w.CheckMail());
            WaitFor(w, () => Details(w)?.Inflow.State == Archive.Credited);
            WaitFor(w, () => Details(w)!.Reply == null);
            Snap(w, theme + "-6-credited", folder);
            w.DetailsScroll.ScrollToEnd();
            Snap(w, theme + "-7-credited-end", folder);
            Assert.StartsWith("Копии обновлены", w.BackupStatus.Text);
            Assert.Equal(Directory.GetFiles(client.OutputRoot, "*", SearchOption.AllDirectories).Length,
                Directory.GetFiles(settings.BackupFolders[0], "*", SearchOption.AllDirectories).Length);

            // PDF открывается рядом с перепиской и не закрывается от проверки почты.
            var letter = Details(w)!.Letters[0];
            WaitFor(w, w.Preview(letter.Files[0].Name, letter.Files[0].Bytes(), null));
            WaitFor(w, w.CheckMail());
            w.UpdateLayout();
            Assert.Equal((Visibility.Visible, Visibility.Visible, 2), (w.PreviewView.Visibility, w.ArchiveView.Visibility, w.PreviewPages.Items.Count));
            Assert.True(w.DetailsScroll.ActualWidth > 330 && w.PreviewScroll.ActualWidth > 330);
            Snap(w, theme + "-8-side-by-side", folder);

            // Письмо банку, которое ни с чем не связано, пользователь относит к приходу сам, а его соседи находятся следом.
            var lost = MailTests.Message("me@gmail.com", "Šaljem skeniran obrazac.", "lost@me", day.AddHours(1));
            var reply = MailTests.Message(MailTests.Bank, "Hvala.", "thanks@bank", day.AddHours(2));
            reply.InReplyTo = "lost@me";
            box.Messages["lost"] = new(lost, true);
            box.Messages["thanks"] = new(reply, false);
            box.Messages["rsd"] = new(MailTests.Message("sc@izvod.rs", "izvod", "rsd@izvod", day, StatementTests.DinarPdf(folder)), false);
            box.Messages["eur"] = new(MailTests.Message("sc@izvod.rs", "izvod", "eur@izvod", day, StatementTests.EuroSale(folder)), false);
            WaitFor(w, w.CheckMail());
            others = (ArchiveNode)w.ArchiveTree.Items[^1]!;
            Assert.Equal(["lost@me", "o@izvod", "thanks@bank"], others.Others.Select(l => l.Message.Id).Order());
            others.IsSelected = true;
            WaitFor(w, () => w.ArchiveDetails.Items[0] is Letter);
            Snap(w, theme + "-9-unlinked", folder);
            w.AttachLetter(others.Others.Single(l => l.Message.Id == "lost@me"), Archive.Scan([client.OutputRoot]).Single().Folder);
            WaitFor(w, () => Details(w)?.Letters.Count == 7 && w.MailStatus.Text.StartsWith("Почта проверена"));
            Assert.Equal("o@izvod", Assert.Single(((ArchiveNode)w.ArchiveTree.Items[^1]!).Others).Message.Id);

            WaitFor(w, w.ShowAccounts());
            Assert.Equal(Visibility.Collapsed, w.PreviewView.Visibility);
            Assert.Equal(["EUR", "RSD"], w.AccountList.Items.Cast<BankAccount>().Select(a => a.Last.Currency));
            Assert.True(File.Exists(Path.Combine(client.OutputRoot, Archive.Statements, "zenmoney.json")));
            Assert.Equal("4 012,50 EUR", w.TotalSum.Text.Replace('\u00a0', ' '));
            w.TotalCurrency.SelectedIndex = 1;
            Assert.Equal("481 500,00 RSD", w.TotalSum.Text.Replace('\u00a0', ' '));
            w.AccountList.SelectedIndex = 1;
            Snap(w, theme + "-10-account", folder);
            w.AccountScroll.ScrollToEnd();
            Snap(w, theme + "-11-history", folder);
            w.OpenSettings();
            Snap(w, theme + "-12-bank-business", folder);
            w.AccountKind.SelectedIndex = 1;
            Snap(w, theme + "-13-bank-personal", folder);
            w.AccountKind.SelectedIndex = 0;
            w.OnCancelSettings(w, new());
            Assert.Equal(Visibility.Visible, w.AccountsView.Visibility);
            var list = StatementTests.ListPdf(folder, "list.pdf", "29.11.2026", "29.12.2026", StatementTests.ListRow(582, "25.12.2026", "Uplata na tekuci racun", "40 000,00"));
            WaitFor(w, w.ImportStatements([list], settings.Banks[0]));
            Assert.Equal("", w.Message.Text);
            Assert.Equal([false, false, true], w.AccountList.Items.Cast<BankAccount>().Select(a => a.Personal));
            w.AccountList.SelectedIndex = 2;
            Snap(w, theme + "-14-personal", folder);
            // Настоящий токен и сеть тестам не нужны.
            var zen = new FakeZenmoney();
            (w.ZenmoneyView.Folder, w.ZenmoneyView.Post) = (Path.Combine(folder, "zen"), zen.Post);
            WaitFor(w, w.ShowZenmoney());
            Assert.Equal(Visibility.Visible, w.ZenmoneyView.NoToken.Visibility);
            w.ZenmoneyView.Export(Path.Combine(folder, "zenmoney.csv"));
            Assert.StartsWith("Сохранено операций: ", w.ZenmoneyView.Status.Text);
            w.OpenZenmoneySettings();
            WaitFor(w, w.ConnectZenmoney("secret"));
            Assert.Equal(("Zenmoney подключён", Visibility.Collapsed), (w.ZenStatus.Text, w.TokenPanel.Visibility));
            Snap(w, theme + "-15-zenmoney-settings", folder);
            w.OnCancelSettings(w, new());
            WaitFor(w, () => w.ZenmoneyView.Map.Items.Count == 3 && w.ZenmoneyView.Direct.IsEnabled);
            var slow = new TaskCompletionSource<System.Text.Json.Nodes.JsonNode>();
            w.ZenmoneyView.Post = (_, _) => slow.Task;
            var loading = w.ShowZenmoney();
            WaitFor(w, () => w.ZenmoneyView.Progress.IsVisible);
            Snap(w, theme + "-18-zenmoney-loading", folder);
            slow.SetResult(zen.Post("secret", []).Result);
            WaitFor(w, loading);
            Assert.False(w.ZenmoneyView.Progress.IsVisible);
            w.ZenmoneyView.Post = zen.Post;
            WaitFor(w, w.ZenmoneyView.Send());
            Assert.Empty(zen.Transactions);
            Assert.Equal(Visibility.Visible, w.ZenmoneyView.PreviewPanel.Visibility);
            Snap(w, theme + "-17-zenmoney-preview", folder);
            WaitFor(w, w.ZenmoneyView.ConfirmSend());
            Assert.StartsWith("Отправлено операций: ", w.ZenmoneyView.Status.Text);
            Assert.NotEmpty(zen.Transactions);
            WaitFor(w, w.ZenmoneyView.Send());
            Assert.StartsWith("Отправлять нечего", w.ZenmoneyView.Status.Text);
            Assert.DoesNotContain("secret", File.ReadAllText(Path.Combine(folder, "zen", "zenmoney.bin")));
            Snap(w, theme + "-16-zenmoney", folder);
            w.ShowHome();

            box.Fail = true;
            WaitFor(w, w.CheckMail());
            Assert.Contains("Нет связи", w.MailStatus.Text);
            w.Close();
        }
    });

    static void CheckRefill(MainWindow w, string docs, string theme)
    {
        Inflow Only() => Assert.Single(Archive.Scan([docs]));
        var month = Path.Combine(docs, "2026-12");
        var original = Path.Combine(month, Archive.Incoming, Documents.OriginalFile);
        var bank = File.ReadAllBytes(original);
        // Так письмо называлось в папках, созданных до приложения: копия под новым именем не нужна.
        var legacy = original.Replace(" - empty", "-empty");
        File.Move(original, legacy);

        w.Refill(Only());
        Assert.Equal(("2", "2026-12", Visibility.Visible), (w.Number.Text, w.Folder.Text, w.ReviewView.Visibility));
        Assert.Contains("взяты из письма банка", w.Message.Text);
        Snap(w, theme + "-9-refill");

        w.Number.Text = "7";
        Assert.Equal("2026-12", w.Folder.Text);
        var question = "";
        w.Create(q => { question = q; return false; });
        Assert.Contains("будет удалён:\nInvoice No. 2 - " + TestOwner.Settings().Clients[0].Name + ".pdf", question);
        Assert.Equal("2", Only().Number);
        w.Create(_ => true);
        Assert.Equal(Visibility.Visible, w.ArchiveView.Visibility);
        Assert.Equal("7", Only().Number);
        Assert.Equal(5, Archive.Files(month).Count());
        Assert.Equal(bank, File.ReadAllBytes(legacy));

        w.Refill(Only());
        Assert.Contains("в архиве № 7", w.Message.Text);
        w.InvoiceDate.SelectedDate = new DateTime(2027, 1, 5);
        Assert.Equal("2027-01", w.Folder.Text);
        w.Create(_ => throw new Exception("в новой папке нечего заменять"));
        Assert.Contains("остались в папке 2026-12", w.Message.Text);
        Assert.Equal(5, Archive.Files(month).Count());
        Directory.Delete(Path.Combine(docs, "2027-01"), true);

        File.Move(legacy, original);
        w.Refill(Only());
        w.Number.Text = "2";
        w.Create(_ => true);
        Assert.Equal("2", Only().Number);

        w.ShowHome();
        w.Refill(Only() with { Folder = Directory.CreateDirectory(Path.Combine(Out, "empty")).FullName });
        Assert.Contains("нет исходного письма", w.Message.Text);
        Assert.Equal(Visibility.Visible, w.ArchiveView.Visibility);
    }

    internal static void WaitFor(Window w, Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(20);
        }
    }

    internal static void WaitFor(Window w, Task task)
    {
        WaitFor(w, () => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    internal static void Snap(Window w, string name, string? folder = null)
    {
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
        Save(root, (int)root.ActualWidth, (int)root.ActualHeight, Path.Combine(folder ?? Out, name + ".png"));
    }

    [Fact]
    public void Scan_on_white_paper_becomes_cropped_transparent_ink() => RunSta(() =>
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        var scan = Path.Combine(folder, "scan.png");
        SaveSignature(scan, Brushes.WhiteSmoke, Brushes.Navy);

        var first = Signatures.Import(scan, Path.Combine(folder, "out"));
        Assert.Equal("scan (2)", Signatures.Import(scan, Path.Combine(folder, "out")).Name);

        var image = BitmapFrame.Create(new Uri(first.Path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Assert.InRange(image.PixelWidth, 150, 195);
        var px = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(px, image.PixelWidth * 4, 0);
        var alpha = px.Where((_, i) => i % 4 == 3).ToList();
        Assert.True(alpha.Count(a => a == 0) > alpha.Count / 2);
        var ink = alpha.IndexOf(255) * 4;
        Assert.True(px[ink] > 100 && px[ink + 2] < 40, "чернила остаются синими");

        SaveSignature(scan, Brushes.White, Brushes.White);
        Assert.Throws<UserException>(() => Signatures.Import(scan, folder));
        Directory.Delete(folder, true);
    });

    static void SaveSignature(string path, Brush? paper = null, Brush? ink = null)
    {
        var v = new DrawingVisual();
        using (var c = v.RenderOpen())
        {
            c.DrawRectangle(paper, null, new Rect(0, 0, 200, 80));
            c.DrawGeometry(null, new Pen(ink ?? Brushes.Black, 4), Geometry.Parse("M10,60 C60,-20 90,100 60,70 S150,10 190,50"));
        }
        Save(v, 200, 80, path);
    }

    static void Save(Visual v, int width, int height, string path)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(v);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    internal static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); try { action(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Exception(error.ToString());
    }
}
