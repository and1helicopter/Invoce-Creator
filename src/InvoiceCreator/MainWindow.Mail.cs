using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace InvoiceCreator;

public partial class MainWindow
{
    readonly Func<string, IMailbox> openMailbox;
    readonly Dictionary<string, IMailbox> mailboxes = [];
    readonly Dictionary<string, MailMessage> downloaded = [];
    readonly Dictionary<string, Reply> drafts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Приходы, где документы только что созданы: письмо предлагается, даже если раньше уже отправляли.</summary>
    readonly HashSet<string> prepared = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Сколько наших писем было в папке до отправки: пока их не больше, копия не сохранена и папка выглядит неотправленной.</summary>
    readonly Dictionary<string, int> justSent = new(StringComparer.OrdinalIgnoreCase);
    List<NewLetter> newLetters = [];
    /// <summary>Письма банка без прихода: выписки по другим операциям, объявления. На диск не сохраняются.</summary>
    List<Letter> otherLetters = [];
    MailMessage? bankLetter;
    bool checking, checkAgain;

    IMailbox Box(string address) => mailboxes.TryGetValue(address, out var box) ? box : mailboxes[address] = openMailbox(address);

    /// <summary>На время запроса окно заблокировано: нельзя отправить дважды или уйти с письма.</summary>
    async Task<bool> Busy(string status, Func<Task> action)
    {
        if (!Root.IsEnabled) return false;
        ShowMessage("");
        MailStatus.Text = status;
        Root.IsEnabled = false;
        try
        {
            await action();
            return true;
        }
        catch (UserException e) { ShowMessage(e.Message); }
        catch (Exception e) { ShowMessage(L.T("Не получилось: ") + e.Message); }
        finally
        {
            MailStatus.Text = "";
            Root.IsEnabled = true;
        }
        return false;
    }

    /// <summary>Ищет новые письма банка и дописывает в папки приходов недостающую переписку.</summary>
    internal async Task CheckMail()
    {
        if (checking)
        {
            checkAgain = true;
            return;
        }
        checking = true;
        do
        {
            checkAgain = false;
            var clients = settings.Clients.Where(c => c.CanReceive).ToList();
            if (clients.Count == 0)
            {
                MailStatus.Text = L.T("Почта не настроена");
                break;
            }
            MailStatus.Text = L.T("Проверяю почту…");
            List<string> errors = [];
            List<string> unmoved = [];
            List<NewLetter> found = [];
            List<Letter> others = [];
            foreach (var group in clients.GroupBy(c => c.Mailbox))
                try
                {
                    if (!Box(group.Key).IsConnected) throw new UserException(L.F($"{group.Key} не подключён, откройте настройки."));
                    var (fresh, rest) = await Sync(group.Key, group.ToList());
                    found.AddRange(fresh);
                    others.AddRange(rest);
                    try { foreach (var client in group.Where(c => c.MailLabel != "")) await MoveLetters(client); }
                    catch (Exception e) { unmoved.Add(e.Message); }
                }
                catch (Exception e) { errors.Add(e.Message); }
            newLetters = errors.Count == 0 ? found : found.Concat(newLetters).DistinctBy(l => l.Message.Id).ToList();
            otherLetters = (errors.Count == 0 ? others : others.Concat(otherLetters).DistinctBy(l => l.Message.Id)).OrderByDescending(l => l.Date).ToList();
            MailStatus.Text = errors.Count == 0 ? L.F($"Почта проверена в {DateTime.Now:HH:mm}") : L.T("Почта не проверена. ") + string.Join("\n", errors);
            if (unmoved.Count > 0) MailStatus.Text += L.T("\nПисьма не разложены. ") + string.Join("\n", unmoved);
            if (ArchiveView.IsVisible || UploadView.IsVisible && ArchiveTree.ItemsSource == null) Try(RefreshHome);
            UpdateBanner();
        } while (checkAgain);
        checking = false;
        await UpdateAccounts();
        await CopyDocuments();
    }

    async Task MoveLetters(Client client)
    {
        var box = Box(client.Mailbox);
        var ids = (await box.Find($"{Mail.Query([client])} -label:{Mail.LabelKey(client.MailLabel)}")).Select(h => h.Id).ToList();
        if (ids.Count > 0) await box.Move(ids, client.MailLabel);
    }

    async Task<(List<NewLetter> New, List<Letter> Others)> Sync(string address, List<Client> clients)
    {
        var box = Box(address);
        var heads = await box.Find(Mail.Query(clients));
        var roots = Roots;
        var known = await Task.Run(() => Archive.Scan(roots).Select(i => i.Folder).Distinct().Select(Archive.Known).ToList());
        var stored = known.SelectMany(k => k.MessageIds).Concat(roots.Distinct().SelectMany(r => Archive.MessageIds(Accounts.Folder(r)))).ToHashSet();
        List<MailMessage> messages = [];
        // Порциями: письма с документами весят по несколько мегабайт.
        foreach (var part in heads.Where(h => !stored.Contains(h.MessageId)).Chunk(5))
            messages.AddRange(await Task.WhenAll(part.Select(async h =>
                downloaded.TryGetValue(address + h.Id, out var m) ? m : downloaded[address + h.Id] = await box.Read(h.Id))));

        var profiles = settings;
        return await Task.Run(() =>
        {
            List<NewLetter> found = [];
            List<Letter> others = [];
            List<MailMessage> rest = [];
            LetterKind Kind(MailMessage m) => m.Mine ? LetterKind.Sent : clients.Any(c => Mail.IsFrom(m.Mime, c.StatementFrom)) ? LetterKind.Statement : LetterKind.Bank;
            bool Save(MailMessage m, List<KnownInflow> owners)
            {
                // Без Message-ID письмо не узнать при следующей проверке, и оно сохранялось бы снова и снова.
                foreach (var owner in m.Id == "" ? [] : owners)
                {
                    Archive.SaveLetter(owner.Folder, m, Kind(m));
                    owner.Add(m);
                }
                return owners.Count > 0;
            }
            foreach (var m in messages.OrderBy(m => m.Mime.Date))
                if (Save(m, Mail.Owners(m, known))) { }
                else if (Kind(m) == LetterKind.Bank && m.Files.Select(f => (File: f, Notice: f.Notice(allowFilled: false))).FirstOrDefault(f => f.Notice != null) is { Notice: { } notice } letter)
                    found.Add(new(m, letter.File, notice, profiles.FindClient(notice.Payer)?.Name ?? ""));
                else if (Kind(m) != LetterKind.Statement || !Accounts.Save(clients.First(c => Mail.IsFrom(m.Mime, c.StatementFrom)).OutputRoot, m)) rest.Add(m);
            // Каждое найденное письмо может указать на соседние, поэтому проход повторяется, пока находятся новые.
            while (rest.RemoveAll(m => m.Files.All(f => f.Notice(allowFilled: true) == null) && Save(m, Mail.Linked(m, known))) > 0) { }
            others.AddRange(rest.Select(m => new Letter(Kind(m), m.Mime.Date.LocalDateTime, m) { CanAttach = m.Id != "" }));
            return (found, others);
        });
    }

    async Task CopyDocuments()
    {
        if (settings.BackupFolders.Count == 0) return;
        var (roots, targets) = (Roots.Concat(settings.Banks.Select(b => b.PersonalFolder).Where(f => f != "")).ToList(), settings.BackupFolders.ToList());
        var errors = await Task.Run(() => Backup.Run(roots, targets));
        BackupStatus.Text = errors.Count == 0 ? L.F($"Копии обновлены в {DateTime.Now:HH:mm}") : L.T("Копии не обновлены. ") + string.Join("\n", errors);
    }

    void UpdateBanner()
    {
        var visible = newLetters.Count > 0 && !ReviewView.IsVisible && !SettingsView.IsVisible
            && !(ArchiveView.IsVisible && shownNode?.NewLetters.Count > 0);
        BannerText.Text = newLetters.Count == 1 ? L.F($"Новое письмо банка. {newLetters[0].Title}") : L.F($"Новых писем банка: {newLetters.Count}");
        Banner.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void FillLetter(NewLetter letter) => Try(() => LoadBankPdf(letter.File.Bytes(), null, letter.Message));

    /// <summary>Черновик письма банку, если по приходу есть что отправить.</summary>
    Reply? DraftFor(InflowDetails d)
    {
        var folder = d.Inflow.Folder;
        if (settings.Clients.FirstOrDefault(c => c.Name.Equals(d.Inflow.Company, StringComparison.OrdinalIgnoreCase)) is not { } client) return null;
        // Письмо уже ушло, например прямо из Gmail: второй раз его предлагать нельзя. Начатый ответ сохраняется.
        if (!prepared.Contains(folder) && !d.Inflow.NeedsAction && drafts.TryGetValue(folder, out var draft)
            && (draft.AnswerTo == null || string.IsNullOrWhiteSpace(draft.Text))) drafts.Remove(folder);
        if (drafts.TryGetValue(folder, out draft)) return draft;
        if (!prepared.Contains(folder) && (!d.Inflow.NeedsAction || justSent.TryGetValue(folder, out var before) && d.Sent.Count <= before)) return null;
        return drafts[folder] = Mail.NewReply(client, d);
    }

    internal async Task SendReply(InflowDetails d, Func<string, bool> confirm)
    {
        var folder = d.Inflow.Folder;
        var saved = false;
        var sent = false;
        await Busy(L.T("Отправляю…"), async () =>
        {
            var reply = d.Reply!;
            var client = settings.Clients.First(c => c.Name.Equals(d.Inflow.Company, StringComparison.OrdinalIgnoreCase));
            var message = Mail.Build(reply, client);
            var box = Box(client.Mailbox);
            if (!box.IsConnected) throw new UserException(L.F($"{client.Mailbox} не подключён, откройте настройки."));
            var copy = message.Cc.Count > 0 ? L.F($"\nКопия: {message.Cc}") : "";
            var files = reply.Files.Count > 0 ? string.Join("\n", reply.Files.Select(f => f.Name)) : L.T("нет");
            if (!confirm(L.F($"Отправить письмо?\n\nКому: {message.To}{copy}\nТема: {message.Subject}\n\nВложения:\n{files}"))) return;
            var thread = reply.AnswerTo?.MessageId is { } last ? (await box.Find("rfc822msgid:" + last)).FirstOrDefault()?.ThreadId : null;
            var id = await box.Send(thread, message);
            sent = true;
            drafts.Remove(folder);
            prepared.Remove(folder);
            justSent[folder] = d.Sent.Count;
            try
            {
                // Копия читается обратно из Gmail: там письмо уже с окончательным номером.
                var letter = await box.Read(id);
                await Task.Run(() => Archive.SaveLetter(folder, letter, LetterKind.Sent));
                saved = true;
                if (client.MailLabel != "") await box.Move([id], client.MailLabel);
            }
            catch (Exception) { }
        });
        if (!sent) return;
        ShowHome(folder);
        MailStatus.Text = saved ? L.T("Письмо отправлено") : L.T("Письмо отправлено. Копия появится здесь после проверки почты.");
        await CopyDocuments();
    }

    internal async Task ConnectMail(string? clientFile)
    {
        MailboxState.Text = L.T("Завершите вход в браузере…");
        await Busy(L.T("Завершите вход в браузере…"), async () =>
        {
            var client = (Client)ClientList.SelectedItem;
            client.Mailbox = client.Mailbox.Trim().ToLowerInvariant();
            if (!Mail.IsAddress(client.Mailbox)) throw new UserException(L.T("Укажите адрес почтового ящика."));
            await Box(client.Mailbox).Connect(clientFile);
        });
        UpdateMailbox();
    }

    void UpdateMailbox()
    {
        var address = MailboxAddress.Text.Trim().ToLowerInvariant();
        var box = Mail.IsAddress(address) ? Box(address) : null;
        var connected = box?.IsConnected == true;
        MailboxState.Text = connected ? L.T("Ящик подключён") : L.T("Ящик не подключён");
        ConnectButton.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        DisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        ConnectButton.IsEnabled = box != null;
        ConnectButton.Content = box?.NeedsClientFile == true ? L.T("Выбрать файл и подключить") : L.T("Подключить Gmail");
        GoogleSteps.Visibility = box is { IsConnected: false, NeedsClientFile: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnMailboxChanged(object sender, TextChangedEventArgs e) => UpdateMailbox();

    async void OnCheckMail(object sender, RoutedEventArgs e) => await CheckMail();

    void OnBanner(object sender, RoutedEventArgs e) => Try(() => ShowHome(letter: newLetters[0].Message.Id));

    async void OnConnectMail(object sender, RoutedEventArgs e)
    {
        string? file = null;
        if (Box(MailboxAddress.Text.Trim().ToLowerInvariant()).NeedsClientFile)
        {
            var dialog = new OpenFileDialog { Filter = L.T("Файл доступа Google|*.json") };
            if (dialog.ShowDialog(this) != true) return;
            file = dialog.FileName;
        }
        await ConnectMail(file);
        Activate();
    }

    async void OnDisconnectMail(object sender, RoutedEventArgs e)
    {
        var address = MailboxAddress.Text.Trim().ToLowerInvariant();
        if (!Confirm(L.F($"Отключить {address}? Сохранённые письма останутся в папках."))) return;
        await Busy(L.T("Отключаю…"), Box(address).Disconnect);
        UpdateMailbox();
    }

    void OnGoogleLink(object sender, RoutedEventArgs e) => Open((string)((Button)sender).Tag);

    void OnFillLetter(object sender, RoutedEventArgs e) => FillLetter((NewLetter)((Button)sender).DataContext);

    async void OnOpenLetterFile(object sender, RoutedEventArgs e)
    {
        var file = ((Button)sender).DataContext is NewLetter letter ? letter.File : (MailFile)((Button)sender).DataContext;
        await Preview(file.Name, file.Bytes(), null);
    }

    async void OnTranslate(object sender, RoutedEventArgs e) => await Translate((Button)sender);

    /// <summary>Показывает перевод под письмом, повторное нажатие его прячет.</summary>
    internal async Task Translate(Button button)
    {
        var place = (Border)button.Tag;
        if (place.IsVisible)
        {
            place.Visibility = Visibility.Collapsed;
            button.Content = L.T("Перевести");
            return;
        }
        var (text, message) = button.DataContext is NewLetter letter ? (letter.Text, letter.Message) : (((Letter)button.DataContext).Text, ((Letter)button.DataContext).Message);
        var names = settings.Clients.Select(c => c.Name).Append(Documents.Owner).Concat(message.Mime.From.Concat(message.Mime.To).Select(a => a.Name ?? "")).ToList();
        button.IsEnabled = false;
        button.Content = L.T("Перевожу…");
        try
        {
            ((TextBox)place.Child).Text = await Online.Translate(text, L.Culture.TwoLetterISOLanguageName, names);
            place.Visibility = Visibility.Visible;
            button.Content = L.T("Скрыть перевод");
        }
        catch (Exception e)
        {
            button.Content = L.T("Перевести");
            ShowMessage(L.T("Письмо не переведено: нет связи с переводчиком или кончился его дневной лимит. ") + e.Message);
        }
        button.IsEnabled = true;
    }

    void OnAttachLetter(object sender, RoutedEventArgs e) => Try(() =>
    {
        var button = (Button)sender;
        var menu = new ContextMenu { PlacementTarget = button };
        foreach (var inflow in Archive.Scan(Roots).OrderByDescending(i => i.Month))
        {
            var item = new MenuItem { Header = new TextBlock { Text = $"{Path.GetFileName(inflow.Folder)}   {inflow.Title}" } };
            item.Click += (_, _) => AttachLetter((Letter)button.DataContext, inflow.Folder);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) throw new UserException(L.T("Приходов пока нет."));
        menu.IsOpen = true;
    });

    /// <summary>Соседние письма той же переписки найдутся сами при проверке почты.</summary>
    internal void AttachLetter(Letter letter, string folder) => Try(() =>
    {
        Archive.SaveLetter(folder, letter.Message, letter.Kind);
        otherLetters.Remove(letter);
        ShowHome(folder);
        _ = CheckMail();
    });

    /// <summary>Переписка бывает длинной: сразу показывается её конец и поле ответа.</summary>
    void OnReplyLoaded(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).IsVisible && ArchiveDetails.Items.Count == 1) ((FrameworkElement)sender).BringIntoView();
    }

    void OnStartReply(object sender, RoutedEventArgs e)
    {
        prepared.Add(((InflowDetails)((Button)sender).DataContext).Inflow.Folder);
        ShowDetails(shownNode!);
    }

    void OnCancelReply(object sender, RoutedEventArgs e)
    {
        var d = (InflowDetails)((Button)sender).DataContext;
        if (!Confirm(L.T("Вернуть письмо к исходному виду?"))) return;
        drafts.Remove(d.Inflow.Folder);
        prepared.Remove(d.Inflow.Folder);
        ShowDetails(shownNode!);
    }

    void OnAttach(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("Все файлы|*.*"), Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        var files = ((InflowDetails)((Button)sender).DataContext).Reply!.Files;
        foreach (var file in dialog.FileNames.Select(f => new DocumentFile(f)).Except(files).ToList()) files.Add(file);
    }

    void OnDetach(object sender, RoutedEventArgs e) =>
        ((Reply)((Button)sender).Tag).Files.Remove((DocumentFile)((Button)sender).DataContext);

    void OnCopy(object sender, RoutedEventArgs e) => Try(() =>
    {
        Clipboard.SetText(((InflowDetails)((Button)sender).DataContext).Reply!.Text);
        MailStatus.Text = L.T("Текст скопирован");
    });

    async void OnSendReply(object sender, RoutedEventArgs e) => await SendReply((InflowDetails)((Button)sender).DataContext, Confirm);
}
