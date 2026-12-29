using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace InvoiceCreator;

public record Language(string Code, string Name);

/// <summary>Язык окна. Переводы лежат в Languages/КОД.resx, ключ — русский текст. Документы, письма банку и имена папок не переводятся.</summary>
public static class L
{
    const string Russian = "ru-RU", Prefix = "InvoiceCreator.Languages.", Suffix = ".resources";
    static ResourceManager? texts;

    /// <summary>Русский и все языки, для которых есть файл.</summary>
    public static List<Language> Languages { get; } = typeof(L).Assembly.GetManifestResourceNames()
        .Where(n => n.StartsWith(Prefix) && n.EndsWith(Suffix)).Select(n => n[Prefix.Length..^Suffix.Length]).Order().Prepend(Russian)
        .Select(code => new Language(code, NativeName(code))).ToList();

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(Russian);

    /// <summary>Код языка из настроек, а если такого файла нет — русский.</summary>
    public static string Find(string code) =>
        Languages.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase) || l.Code.StartsWith(code + "-", StringComparison.OrdinalIgnoreCase))?.Code ?? Russian;

    public static void Use(string code)
    {
        code = Find(code);
        Culture = CultureInfo.GetCultureInfo(code);
        texts = code == Russian ? null : Texts(code);
    }

    internal static ResourceManager Texts(string code) => new(Prefix + code, typeof(L).Assembly);

    public static string T(string text) => texts?.GetString(text, CultureInfo.InvariantCulture) ?? text;

    public static string F(FormattableString text) => string.Format(T(text.Format), text.GetArguments());

    static string NativeName(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code);
        var name = (culture.IsNeutralCulture ? culture : culture.Parent).NativeName;
        return char.ToUpper(name[0], culture) + name[1..];
    }
}

/// <summary>Текст в разметке: {local:T 'Русский текст'}.</summary>
public class TExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(text);
}
