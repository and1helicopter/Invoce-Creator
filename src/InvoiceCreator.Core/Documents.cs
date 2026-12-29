using System.Globalization;
using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Content;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace InvoiceCreator;

public record InvoiceData(
    string Number, DateOnly Date, DateOnly PeriodFrom, DateOnly PeriodTo,
    decimal Amount, string Currency, DateOnly NoticeDate)
{
    public static InvoiceData From(BankNotice n)
    {
        var date = n.InvoiceDate ?? n.NoticeDate;
        var first = new DateOnly(date.Year, date.Month, 1);
        return new(n.InvoiceNumber ?? "", date, first, first.AddMonths(1).AddDays(-1), n.Amount, n.Currency, n.NoticeDate);
    }

    public string Month => Date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

public static class Documents
{
    /// <summary>Имя владельца и название его фирмы из настроек: они идут в письмо и в имя файла бланка.</summary>
    internal static string Owner = "", Company = "";

    internal static void Use(Settings s) => (Owner, Company) = (s.OwnerName.Trim(), s.Company.Trim());

    static string NoticeName => Company == "" ? "Obaveštenje o prilivu" : $"Obaveštenje o prilivu - {Company}";
    public static string NoticeFile => NoticeName + ".pdf";
    public static string OriginalFile => NoticeName + " - empty.pdf";

    public static string EmailText(Client c) => c.LetterText.Trim() != "" ? c.LetterText : $"""
        Poštovani,

        U prilogu Vam dostavljam popunjen obrazac, {c.Annexes.Count switch
        {
            0 => "fakturu i ugovor",
            1 => "fakturu, ugovor i aneks ugovora",
            _ => "fakturu, ugovor i anekse ugovora",
        }} sa kompanijom {c.Name}, u vezi sa pristiglim deviznim prilivom.

        Srdačan pozdrav,
        {Owner}
        {Company}
        """;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static Documents() => GlobalFontSettings.UseWindowsFontsUnderWindows = true;

    public static string InvoiceFile(string number, Client c) => $"Invoice No. {number} - {c.Name}.pdf";

    public static string[] FileNames(string number, Client c) =>
        [OriginalFile, NoticeFile, InvoiceFile(number, c), Path.GetFileName(c.ContractPath), .. c.Annexes.Select(a => Path.GetFileName(a)!)];

    /// <summary>Обычно «год-месяц»; если в нём уже есть другой приход — «год-месяц - заказчик - номер», иначе бланки затрут друг друга.</summary>
    public static string FolderName(InvoiceData d, Client c)
    {
        var month = Path.Combine(c.OutputRoot, d.Month);
        if (!Directory.Exists(month)) return d.Month;
        var taken = Archive.Invoices(month).Count > 0 && !Archive.Invoices(month).Contains((d.Number, c.Name));
        return taken ? $"{d.Month} - {c.Name} - {d.Number}" : d.Month;
    }

    public static string? FindOriginal(string folder) => Archive.Files(folder).Where(Archive.IsOriginal).Order().FirstOrDefault();

    /// <summary>Полные пути комплекта в порядке <see cref="FileNames"/>.</summary>
    public static string[] FilePaths(string folder, string number, Client c) =>
        [(Directory.Exists(folder) ? FindOriginal(folder) : null) ?? Path.Combine(folder, Archive.Incoming, OriginalFile),
            .. FileNames(number, c).Skip(1).Select(f => Path.Combine(Archive.OutgoingFolder(folder), f))];

    public static string ReadText(string path) => ReadText(File.ReadAllBytes(path));

    public static string ReadText(byte[] pdf)
    {
        using var doc = PigDocument.Open(pdf);
        return string.Join(" ", doc.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    /// <summary>Что проверить глазами перед созданием документов.</summary>
    public static List<string> Warnings(BankNotice notice, Client? client)
    {
        List<string> warnings = [];
        if (notice.InvoiceNumber is null || notice.InvoiceDate is null)
            warnings.Add(L.T("Банк не указал номер или дату инвойса. Проверьте их вручную."));
        if (client == null)
            warnings.Add(L.T("Плательщик не найден среди заказчиков. Выберите заказчика или добавьте его профиль в настройках."));
        else
        {
            if (!notice.Payer.Contains(client.Name, StringComparison.OrdinalIgnoreCase))
                warnings.Add(L.F($"В письме банка другой плательщик, не {client.Name}."));
            if (File.Exists(client.TemplatePath) && !ReadText(client.TemplatePath).Contains(client.Name, StringComparison.OrdinalIgnoreCase))
                warnings.Add(L.F($"В шаблоне инвойса не найдено название {client.Name}. Проверьте, тот ли это шаблон."));
        }
        if (notice.Commission != 0)
            warnings.Add(L.F($"Удержана комиссия {notice.Commission.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"))}. Сверьте сумму инвойса."));
        return warnings;
    }

    public static void Validate(InvoiceData d, Client c)
    {
        if (string.IsNullOrWhiteSpace(d.Number) || d.Number.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new UserException(L.T("Укажите номер инвойса (без символов / \\ : * ? \" < > |)."));
        if (d.Amount <= 0) throw new UserException(L.T("Сумма должна быть больше нуля."));
        if (d.PeriodTo < d.PeriodFrom) throw new UserException(L.T("Конец периода раньше начала."));
        if (string.IsNullOrWhiteSpace(c.OutputRoot)) throw new UserException(L.T("Укажите папку для документов в настройках."));
        if (string.IsNullOrWhiteSpace(c.ServiceCode) || string.IsNullOrWhiteSpace(c.ServiceName))
            throw new UserException(L.T("Укажите код и описание услуги в профиле заказчика."));
        if (c.ServiceCode.Length > 5 || c.ServiceName.Length > 40)
            throw new UserException(L.T("Код или описание услуги не поместится в бланк: максимум 5 и 40 символов."));
        if (!File.Exists(c.TemplatePath)) throw new UserException(L.F($"Не найден шаблон инвойса: {c.TemplatePath}"));
        if (!File.Exists(c.ContractPath)) throw new UserException(L.F($"Не найден договор: {c.ContractPath}"));
        if (c.Annexes.FirstOrDefault(a => !File.Exists(a)) is { } missing)
            throw new UserException(L.F($"Не найдено допсоглашение: {missing}"));
        var files = FileNames(d.Number, c);
        if (files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
            throw new UserException(L.T("У договора и допсоглашений должны быть разные имена файлов."));
        if (!ReadText(c.TemplatePath).Contains(d.Currency))
            throw new UserException(L.F($"Банк прислал {d.Currency}, а в шаблоне инвойса этой валюты нет."));
        if (new[] { c.NoticeSignaturePath, c.SignaturePath }.FirstOrDefault(s => s != "" && !File.Exists(s)) is { } signature)
            throw new UserException(L.F($"Не найден файл подписи: {signature}"));
    }

    /// <summary>Создаёт документы месяца и возвращает путь к папке. refillFolder — папка, где письмо банка уже лежит.</summary>
    public static string Create(byte[] bankPdf, InvoiceData d, Client c, string? refillFolder = null)
    {
        Validate(d, c);
        // Всё собирается в памяти до записи, чтобы ошибка не оставила половину комплекта.
        byte[][] contents = [bankPdf, FillNotice(bankPdf, d, c), FillInvoice(File.ReadAllBytes(c.TemplatePath), d, c.SignaturePath),
            File.ReadAllBytes(c.ContractPath), .. c.Annexes.Select(File.ReadAllBytes)];

        var folder = Directory.CreateDirectory(refillFolder ?? Path.Combine(c.OutputRoot, FolderName(d, c))).FullName;
        var files = FilePaths(folder, d.Number, c);
        for (var i = refillFolder == null ? 0 : 1; i < files.Length; i++)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(files[i])!);
            File.WriteAllBytes(files[i], contents[i]);
        }
        return folder;
    }

    public static byte[] FillNotice(byte[] pdf, InvoiceData d, Client c)
    {
        using var source = PigDocument.Open(pdf);
        var words = source.GetPages()
            .SelectMany(p => p.GetWords().Select(w => new Anchor(p, w))).ToList();
        var headers = words.Where(w => w.Text == "Redni").OrderBy(w => w.Page).ThenBy(w => w.Y).ToList();
        var net = words.Where(w => w.Text == "Neto").ToList();
        var place = words.Where(w => w.Text == "Mesto").ToList();
        if (headers.Count != 2 || net.Count != 1 || place.Count != 1)
            throw new UserException(L.T("Банк изменил формат бланка: не найдены таблицы для заполнения."));

        using var doc = Open(pdf);
        var font = new XFont("Arial", 9.5);
        var amount = d.Amount.ToString("0.00", Inv).Replace('.', ',') + " " + d.Currency;

        // Смещения в пунктах от подписей: бланк от месяца к месяцу сдвигается целиком.
        Row(headers[0], 28, (120.5, "1"), (163, c.ServiceCode), (292, c.ServiceName), (478, amount));
        Row(net[0], 0.7, (478, amount));
        Row(headers[1], 24.2, (148.7, "1"), (187, c.ServiceCode), (257, d.Number), (357, d.Date.Year.ToString(Inv)), (482, amount));
        Row(place[0], -18.5, (155, "Beograd " + Format(d.NoticeDate)));
        // Линия подписи на 15 пт выше надписи «Mesto i datum»; выше 34 пт подпись задела бы строку банка.
        using (var g = XGraphics.FromPdfPage(doc.Pages[place[0].Page - 1]))
            DrawSignature(g, c.NoticeSignaturePath, 460, place[0].Y - 9, 34);
        return Save(doc);

        void Row(Anchor a, double dy, params (double X, string Text)[] cells)
        {
            using var g = XGraphics.FromPdfPage(doc.Pages[a.Page - 1]);
            foreach (var (x, text) in cells)
                g.DrawString(text, font, XBrushes.Black, new XPoint(x, a.Y + dy), XStringFormats.BaseLineCenter);
        }
    }

    public static byte[] FillInvoice(byte[] template, InvoiceData d, string signaturePath)
    {
        var period = $"{Format(d.PeriodFrom)} - {Format(d.PeriodTo)}";
        var amount = d.Amount.ToString("#,0.00", new NumberFormatInfo { NumberGroupSeparator = " ", NumberDecimalSeparator = "," });
        var values = new Dictionary<string, string>
        {
            ["invoice_no"] = d.Number, ["invoice_date"] = Format(d.Date), ["service_period"] = period,
            ["period_description"] = period, ["amount_line"] = amount, ["amount_total"] = amount,
        };

        using var doc = Open(template);
        var page = doc.Pages[0];
        var fields = page.Annotations.OfType<PdfSharp.Pdf.Annotations.PdfAnnotation>()
            .Where(a => a.Elements.GetName("/Subtype") == "/Widget")
            .Select(a => (Name: FieldName(a), Rect: a.Elements.GetRectangle("/Rect"))).ToList();
        if (values.Keys.Except(fields.Select(f => f.Name)).Any())
            throw new UserException(L.T("В шаблоне инвойса нет нужных полей. Проверьте файл шаблона."));

        // Значения впечатываются в страницу, а форма удаляется: получатель не сможет их изменить.
        page.Elements.Remove("/Annots");
        doc.Internals.Catalog.Elements.Remove("/AcroForm");

        using var g = XGraphics.FromPdfPage(page);
        foreach (var (name, rect) in fields.Where(f => values.ContainsKey(f.Name)))
        {
            var total = name == "amount_total";
            var brush = new XSolidBrush(total ? XColor.FromArgb(31, 58, 95) : XColor.FromArgb(26, 29, 33));
            g.DrawString(values[name], new XFont("Arial", total ? 16 : 9), brush,
                new XPoint(rect.X1 + 1, page.Height.Point - rect.Y1 - (total ? 6 : 3.5)));
        }
        DrawSignature(g, signaturePath, 446, 772, 40);
        return Save(doc);
    }

    static void DrawSignature(XGraphics g, string path, double centerX, double bottom, double maxHeight)
    {
        if (path == "") return;
        using var image = XImage.FromFile(path);
        var scale = Math.Min(120 / image.PointWidth, maxHeight / image.PointHeight);
        var (w, h) = (image.PointWidth * scale, image.PointHeight * scale);
        g.DrawImage(image, centerX - w / 2, bottom - h, w, h);
    }

    static string FieldName(PdfDictionary a) =>
        a.Elements.GetString("/T") is { Length: > 0 } t ? t
            : a.Elements.GetDictionary("/Parent")?.Elements.GetString("/T") ?? "";

    static string Format(DateOnly d) => d.ToString("dd.MM.yyyy", Inv);

    static PdfDocument Open(byte[] pdf) => PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Modify);

    static byte[] Save(PdfDocument doc)
    {
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    sealed class Anchor(Page page, Word word)
    {
        public int Page { get; } = page.Number;
        public string Text { get; } = word.Text;
        public double Y { get; } = page.Height - word.Letters[0].StartBaseLine.Y;
    }
}
