using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InvoiceCreator;

public record Signature(string Name, string Path);

/// <summary>Подписи хранятся PNG-файлами в папке программы; имя файла видно в списке.</summary>
public static class Signatures
{
    public static readonly string Folder = Path.Combine(Settings.Folder, "signatures");

    public static List<Signature> List(IEnumerable<string> usedPaths)
    {
        var files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.png") : [];
        return files.Order().Concat(usedPaths.Where(p => p != "")).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => new Signature(Path.GetFileNameWithoutExtension(p), p))
            .Prepend(new Signature(L.T("Без подписи"), "")).ToList();
    }

    /// <summary>Убирает белый фон у скана или фото, обрезает поля и сохраняет подпись в папку.</summary>
    // shortcut: рассчитано на ровно освещённый лист; если начнут мешать тени на фото, считать фон по участкам.
    public static Signature Import(string source, string folder)
    {
        BitmapSource image;
        using (var file = File.OpenRead(source))
        {
            try { image = BitmapDecoder.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0]; }
            catch (Exception e) when (e is NotSupportedException or FileFormatException)
            {
                throw new UserException(L.T("Не удалось открыть картинку. Подойдёт PNG или JPG."));
            }
        }
        var scale = 1500.0 / Math.Max(image.PixelWidth, image.PixelHeight);
        if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);

        int w = image.PixelWidth, h = image.PixelHeight;
        var px = new byte[w * h * 4];
        image.CopyPixels(px, w * 4, 0);
        if (!Enumerable.Range(0, w * h).Any(i => px[i * 4 + 3] < 128)) RemovePaper(px);

        int left = w, top = h, right = -1, bottom = -1;
        for (var i = 0; i < w * h; i++)
        {
            if (px[i * 4 + 3] < 64) continue;
            (left, right) = (Math.Min(left, i % w), Math.Max(right, i % w));
            (top, bottom) = (Math.Min(top, i / w), Math.Max(bottom, i / w));
        }
        if (right < 0) throw new UserException(L.T("На картинке не видно подписи."));

        var result = new CroppedBitmap(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4),
            new Int32Rect(left, top, right - left + 1, bottom - top + 1));
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(source);
        var target = Path.Combine(folder, name + ".png");
        for (var n = 2; File.Exists(target); n++) target = Path.Combine(folder, $"{name} ({n}).png");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(result));
        using (var output = File.Create(target)) png.Save(output);
        return new(Path.GetFileNameWithoutExtension(target), target);
    }

    static void RemovePaper(byte[] px)
    {
        var light = Enumerable.Range(0, px.Length / 4).Select(i => (px[i * 4] + px[i * 4 + 1] + px[i * 4 + 2]) / 3).ToArray();
        var sorted = light.Order().ToArray();
        double paper = sorted[sorted.Length * 3 / 4] * 0.9, ink = sorted[sorted.Length / 200];
        if (paper - ink < 40) throw new UserException(L.T("На картинке не видно подписи."));

        // Чернила одного цвета, а плавность краёв даёт прозрачность: иначе вокруг линий остаётся светлая кайма.
        var dark = Enumerable.Range(0, light.Length).Where(i => light[i] <= ink + (paper - ink) * 0.3).ToArray();
        var color = Enumerable.Range(0, 3).Select(c => (byte)dark.Average(i => px[i * 4 + c])).ToArray();
        for (var i = 0; i < light.Length; i++)
        {
            for (var c = 0; c < 3; c++) px[i * 4 + c] = color[c];
            px[i * 4 + 3] = (byte)(255 * Math.Clamp((paper - light[i]) / (paper - ink), 0, 1));
        }
    }
}
