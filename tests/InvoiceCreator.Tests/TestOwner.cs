using System.IO;
using System.Runtime.CompilerServices;

namespace InvoiceCreator.Tests;

/// <summary>Настоящие имя, фирма и заказчик — в owner.json рядом с тестами (формат settings.json). В git он не попадает.</summary>
static class TestOwner
{
    public static Settings Settings([CallerFilePath] string source = "")
    {
        var file = Path.Combine(Path.GetDirectoryName(source)!, "owner.json");
        return File.Exists(file) ? InvoiceCreator.Settings.Parse(File.ReadAllText(file)) : new();
    }

    [ModuleInitializer]
    internal static void Use() => Documents.Use(Settings());
}
