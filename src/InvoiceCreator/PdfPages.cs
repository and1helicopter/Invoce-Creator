using System.IO;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace InvoiceCreator;

/// <summary>Страницы PDF картинками, средствами Windows.</summary>
public static class PdfPages
{
    public static async Task<List<BitmapSource>> Render(byte[] pdf)
    {
        using var source = new MemoryStream(pdf).AsRandomAccessStream();
        var document = await PdfDocument.LoadFromStreamAsync(source);
        List<BitmapSource> pages = [];
        // shortcut: все страницы сразу в памяти, подгружать по мере прокрутки, если появятся файлы на сотни страниц
        for (uint i = 0; i < document.PageCount; i++)
        {
            using var page = document.GetPage(i);
            using var image = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(image, new PdfPageRenderOptions { DestinationWidth = 1400 });
            pages.Add(BitmapFrame.Create(image.AsStreamForRead(), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
        }
        return pages;
    }
}
