using System.Windows.Markup;

namespace InvoiceCreator;

/// <summary>Текст в разметке: {local:T 'Русский текст'}.</summary>
public class TExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(text);
}
