using System.Collections;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace InvoiceCreator.Tests;

// Язык общий для всего процесса, поэтому английские тесты идут отдельно от остальных.
[CollectionDefinition("Language", DisableParallelization = true)]
public class LanguageCollection;

[Collection("Language")]
public class LanguageTests
{
    static IEnumerable<string> Sources(string pattern, [CallerFilePath] string path = "") => new[] { "InvoiceCreator", "InvoiceCreator.Core", "InvoiceCreator.Android" }
        .SelectMany(project => Directory.GetFiles(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "src", project), pattern));

    /// <summary>Каждый русский текст в исходниках обёрнут, а каждый файл языка переводит их все и не содержит лишнего.</summary>
    [Fact]
    public void Every_language_translates_every_text()
    {
        List<string> missing = [];
        HashSet<string> used = [];
        void Check(string key) => used.Add(key.Replace("\\n", "\n").Replace("\\\"", "\"").Replace(@"\\", @"\"));
        foreach (var file in Sources("*.cs").Where(f => Path.GetFileName(f) != "L.cs"))
            foreach (var line in File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//")).Select(l => l.Replace("'\"'", "' '")))
                for (var i = line.IndexOf('"'); i >= 0; i = i < line.Length ? line.IndexOf('"', i) : -1)
                {
                    var before = line[..i];
                    if (before.Contains(" // ")) break;
                    var key = Key(line, ref i, before.EndsWith('$'));
                    if (!Regex.IsMatch(key, "[А-Яа-яЁё]") || line.Contains("const string BankLetter") || line.Contains("Incoming = \"")) continue;
                    if (!line.Contains("const string") && !before.EndsWith("L.T(") && !before.EndsWith("L.F($")) missing.Add("не обёрнут: " + key);
                    Check(key);
                }
        var xaml = string.Concat(Sources("*.xaml").Where(f => Path.GetFileName(f) != "App.xaml").Select(File.ReadAllText));
        foreach (Match m in Regex.Matches(xaml, "local:T '([^']*)'")) Check(m.Groups[1].Value);
        missing.AddRange(Regex.Matches(Regex.Replace(xaml, "local:T '[^']*'|Язык / Language", ""), "[А-Яа-яЁё ]{3,}").Select(m => m.Value).Where(v => v.Trim() != ""));
        Assert.Empty(missing);
        Assert.True(L.Languages.Count > 1);
        foreach (var language in L.Languages.Skip(1))
        {
            var texts = L.Texts(language.Code).GetResourceSet(CultureInfo.InvariantCulture, true, false)!.Cast<DictionaryEntry>()
                .ToDictionary(e => (string)e.Key, e => (string)e.Value!);
            Assert.Empty(used.Except(texts.Keys).Select(k => $"{language.Code}, нет перевода: {k}"));
            Assert.Empty(texts.Keys.Except(used).Select(k => $"{language.Code}, лишний текст: {k}"));
            static string Holes(string s) => string.Join(" ", Regex.Matches(s, @"\{\d[^}]*\}").Select(m => m.Value).Order());
            Assert.Empty(texts.Where(t => t.Value.Trim() == "" || Holes(t.Key) != Holes(t.Value)).Select(t => $"{language.Code}, пусто или другие вставки: {t.Key}"));
        }
    }

    /// <summary>Читает литерал с кавычки в позиции i; вставки заменяет на {0}, как это делает FormattableString.</summary>
    static string Key(string s, ref int i, bool interpolated)
    {
        var key = new StringBuilder();
        var n = 0;
        for (i++; i < s.Length && s[i] != '"'; i++)
        {
            if (s[i] == '\\') key.Append(s[i++]).Append(s[i]);
            else if (interpolated && s[i] == '{')
            {
                var start = i + 1;
                for (var depth = 1; depth > 0;)
                    if (s[++i] == '"') Key(s, ref i, s[i - 1] == '$', out _);
                    else depth += s[i] == '{' ? 1 : s[i] == '}' ? -1 : 0;
                key.Append('{').Append(n++).Append(Regex.Match(s[start..i], @":[dH][\w.: ]*$").Value).Append('}');
            }
            else key.Append(s[i]);
        }
        i++;
        return key.ToString();
    }

    static void Key(string s, ref int i, bool interpolated, out string key)
    {
        key = Key(s, ref i, interpolated);
        i--;
    }

    [Fact]
    public void English_window_and_switching() => WindowTests.RunSta(() =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "ui-en");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var settings = TestOwner.Settings() with { Language = "en" };
        var client = MailTests.MailClient(settings.Clients[0]);
        var source = Directory.GetFiles(Path.Combine(client.OutputRoot, "2026-12"), "*empty.pdf").Single();
        client.OutputRoot = Path.Combine(folder, "docs");
        var w = new MainWindow(settings, _ => new FakeMailbox()) { Width = 800, Height = 600, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000 };
        try
        {
            w.Show();
            WindowTests.Snap(w, "1-start", folder);
            // Стиль Windows 11 должен появиться сам, без переключения темы.
            Assert.NotNull(w.TryFindResource("ControlFillColorDefaultBrush"));
            w.LoadBankFile(source);
            w.ClientPicker.SelectedItem = null;
            Assert.StartsWith("The payer is not among", w.Message.Text);
            w.ClientPicker.SelectedIndex = 0;
            WindowTests.Snap(w, "2-review", folder);
            w.Create(_ => true);
            WindowTests.WaitFor(w, () => WindowTests.Details(w)?.Reply != null);
            // Письмо банку и папки от языка окна не зависят.
            Assert.StartsWith("Poštovani", WindowTests.Details(w)!.Reply!.Text);
            Assert.StartsWith("To: ", WindowTests.Details(w)!.Reply!.Header);
            Assert.True(Directory.Exists(Path.Combine(client.OutputRoot, "2026-12", Archive.Incoming)));
            Assert.Equal("December 2026", w.ArchiveTitle.Text);
            WindowTests.Snap(w, "3-inflow", folder);
            w.OpenSettings();
            WindowTests.Snap(w, "4-settings", folder);
            w.ProfileScroll.ScrollToVerticalOffset(700);
            WindowTests.Snap(w, "5-mail-settings", folder);

            Settings? saved = null;
            Assert.Equal(["Русский", "English"], L.Languages.Where(l => l.Code is "ru-RU" or "en-GB").Select(l => l.Name));
            Assert.Equal("en-GB", w.LanguagePicker.SelectedValue);
            w.LanguagePicker.SelectedValue = "ru-RU";
            w.SaveSettings(s => saved = s);
            Assert.Equal("ru-RU", saved!.Language);
            Assert.False(w.IsVisible);
            w = w.reopened!;
            Assert.Equal(("Декабрь 2026", 800d), (w.ArchiveTitle.Text, w.Width));
        }
        finally
        {
            w.Close();
            L.Use("ru");
        }
    });
}
