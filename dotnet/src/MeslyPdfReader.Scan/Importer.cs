using MeslyPdfReader.Core;
using MeslyPdfReader.Pdf;

namespace MeslyPdfReader.Scan;

/// <summary>Kodlayıcının çözdüğü bir görüntü çerçevesi.</summary>
public sealed record DecodedFrame(BgraImage Image, int Dpi);

public interface IFrameDecoder
{
    /// <summary>Dosyadaki tüm çerçeveler (çok sayfalı TIFF için birden çok).</summary>
    IReadOnlyList<DecodedFrame> DecodeFrames(byte[] data);
}

/// <summary>PDF ve görüntü dosyalarını oturum sayfasına çevirir (listeye eklemez).</summary>
public static class Importer
{
    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".bmp" };
    public static bool IsSupported(string path) => IsPdf(path) || ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public static async Task<IReadOnlyList<PageState>> ImportAsync(ScanSession s, IFrameDecoder decoder, string path, string? password = null,
        int renderDpi = 200, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (IsPdf(path)) return await ImportPdfAsync(s, path, password, renderDpi, progress, ct);
        return await Task.Run(() =>
        {
            var bytes = File.ReadAllBytes(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var frames = decoder.DecodeFrames(bytes);
            if (frames.Count == 0) throw new InvalidDataException($"“{Path.GetFileName(path)}” görüntü olarak okunamadı.");
            // Tek çerçeveli JPEG olduğu gibi alınır (yeniden sıkıştırma yok).
            if (frames.Count == 1 && ext is ".jpg" or ".jpeg")
                return (IReadOnlyList<PageState>)new[] { s.CreatePage(bytes, PageImageFormat.Jpeg, frames[0].Dpi, frames[0].Image.Width, frames[0].Image.Height) };
            var list = new List<PageState>();
            for (int i = 0; i < frames.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                list.Add(s.CreatePage(frames[i].Image, frames[i].Dpi, PageImageFormat.Png));
                progress?.Report((i + 1) / (double)frames.Count);
            }
            return list;
        }, ct);
    }

    /// <summary>
    /// PDF sayfaları: tam sayfa taranmış görüntü varsa o görüntü (özgün çözünürlükte) alınır, yoksa sayfa
    /// <paramref name="dpi"/> ile çizilir. Sayfada metin varsa OCR gerekmez ama sayfa görüntüye dönüşür.
    /// </summary>
    public static async Task<IReadOnlyList<PageState>> ImportPdfAsync(ScanSession s, string path, string? password, int dpi,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var doc = await PdfDocument.OpenAsync(path, password, ct);
        var list = new List<PageState>();
        for (int i = 0; i < doc.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            BgraImage img; int imgDpi = dpi;
            var main = await doc.GetMainImageAsync(i);
            if (main is { CoverRatio: >= 0.95 } && await doc.CountRealTextCharsAsync(i) == 0)
            {
                var raw = await doc.GetImagePixelsAsync(i, main.ObjectIndex);
                imgDpi = (int)Math.Round(main.PixelWidth / Math.Max(1, main.Bounds.Width) * 72);
                int rot = ((await doc.GetGeometryAsync(i, ct)).Rotation % 4 + 4) % 4;
                img = ImageOps.RotateQuarter(raw, rot);
                if (imgDpi is < 50 or > 1200) { img = await PdfTools.RenderAtDpiAsync(doc, i, dpi, ct); imgDpi = dpi; }
            }
            else img = await PdfTools.RenderAtDpiAsync(doc, i, dpi, ct);
            var page = await Task.Run(() => s.CreatePage(img, imgDpi, LooksBlackWhite(img) ? PageImageFormat.Png : PageImageFormat.Jpeg), ct);
            list.Add(page);
            progress?.Report((i + 1) / (double)doc.PageCount);
        }
        return list;
    }

    /// <summary>Yalnız siyah ve beyaz piksellerden oluşuyor mu (PNG daha küçük ve keskin).</summary>
    public static bool LooksBlackWhite(BgraImage img)
    {
        int step = Math.Max(1, img.Width * img.Height / 40000);
        for (int i = 0; i < img.Width * img.Height; i += step)
        {
            int o = (i / img.Width) * img.Stride + (i % img.Width) * 4;
            byte b = img.Pixels[o], g = img.Pixels[o + 1], r = img.Pixels[o + 2];
            if (!(r == g && g == b && (r < 16 || r > 239))) return false;
        }
        return true;
    }
}
