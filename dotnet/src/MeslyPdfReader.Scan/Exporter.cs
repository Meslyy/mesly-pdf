using MeslyPdfReader.Core;
using MeslyPdfReader.Pdf;

namespace MeslyPdfReader.Scan;

public sealed record PdfExportOptions
{
    public string? Title { get; init; }
    public string? Author { get; init; }
    public string? Subject { get; init; }
    public string? Keywords { get; init; }
    /// <summary>Açma parolası (boş: yok).</summary>
    public string? UserPassword { get; init; }
    /// <summary>İzin parolası (boş: izin kısıtı yok).</summary>
    public string? OwnerPassword { get; init; }
    public bool AllowPrint { get; init; } = true;
    public bool AllowCopy { get; init; } = true;
    public bool AllowModify { get; init; } = true;
    /// <summary>Her sayfa ayrı PDF (ad_0001.pdf…).</summary>
    public bool SinglePagePerFile { get; init; }
    /// <summary>Tanınan (ve düzeltilen) metni görünmez katman olarak ekle.</summary>
    public bool IncludeText { get; init; } = true;
    /// <summary>Uzun süreli arşiv biçimi PDF/A (şifrelemeyle birlikte kullanılamaz).</summary>
    public bool PdfA { get; init; }

    public bool NeedsPostProcess => !string.IsNullOrEmpty(Title) || !string.IsNullOrEmpty(Author) || !string.IsNullOrEmpty(Subject)
        || !string.IsNullOrEmpty(Keywords) || Encrypted || PdfA;
    public bool Encrypted => !string.IsNullOrEmpty(UserPassword) || !string.IsNullOrEmpty(OwnerPassword);
}

public enum ImageExportFormat { Jpeg, Png, Tiff, Bmp }

/// <summary>Oturum sayfalarını PDF ya da görüntü dosyalarına yazar.</summary>
public static class Exporter
{
    public static ImageExportFormat FormatFromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => ImageExportFormat.Png,
        ".tif" or ".tiff" => ImageExportFormat.Tiff,
        ".bmp" => ImageExportFormat.Bmp,
        _ => ImageExportFormat.Jpeg,
    };

    /// <summary>Aranabilir PDF yazar. Yazılan dosya yolları döner (tek sayfalı seçenekte birden çok).</summary>
    public static async Task<IReadOnlyList<string>> SavePdfAsync(ScanSession s, IReadOnlyList<PageState> pages, string path, PdfExportOptions o,
        byte[] layerFont, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (pages.Count == 0) throw new InvalidOperationException("Kaydedilecek sayfa yok.");
        if (o.PdfA && o.Encrypted) throw new InvalidOperationException("PDF/A belgeleri parolayla korunamaz. PDF/A ya da parola seçeneklerinden birini kapatın.");
        if (o.SinglePagePerFile && pages.Count > 1)
        {
            var written = new List<string>();
            for (int i = 0; i < pages.Count; i++)
            {
                var p = FileNamer.Numbered(path, i + 1, pages.Count);
                await WriteOneAsync(s, new[] { pages[i] }, p, o, layerFont, null, ct);
                written.Add(p);
                progress?.Report((i + 1) / (double)pages.Count);
            }
            return written;
        }
        await WriteOneAsync(s, pages, path, o, layerFont, progress, ct);
        return new[] { path };
    }

    private static async Task WriteOneAsync(ScanSession s, IReadOnlyList<PageState> pages, string path, PdfExportOptions o, byte[] font,
        IProgress<double>? progress, CancellationToken ct)
    {
        var sources = await Task.Run(() => pages.Select(p => Source(s, p)).ToList(), ct);
        using var doc = await PdfDocument.CreateFromImagesAsync(sources, new ImagePageLayout(AutoRotate: false),
            progress is null ? null : new Progress<double>(v => progress.Report(v * 0.7)), ct);
        for (int i = 0; i < pages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (pages[i].QuarterTurns % 4 != 0) await doc.RotatePagesAsync(new[] { i }, pages[i].QuarterTurns);
            if (o.IncludeText && pages[i].Ocr is { Words.Count: > 0 } ocr) await doc.AddOcrLayerAsync(i, ocr, font);
            progress?.Report(0.7 + 0.25 * (i + 1) / pages.Count);
        }
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".mesly-tmp";
        try
        {
            await doc.SaveAsync(tmp, ct);
            if (o.NeedsPostProcess) await Task.Run(() => PostProcess(tmp, o), ct);
            File.Move(tmp, path, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        progress?.Report(1);
    }

    private static ImagePageSource Source(ScanSession s, PageState p) => p.Format == PageImageFormat.Jpeg
        ? new JpegImageSource(s.ReadBytes(p), p.Dpi, p.Dpi)
        : new BitmapImageSource(s.LoadRaw(p), p.Dpi, p.Dpi);

    /// <summary>Üst veri ve şifreleme (PDFsharp).</summary>
    private static void PostProcess(string path, PdfExportOptions o)
    {
        using var doc = PdfSharp.Pdf.IO.PdfReader.Open(path, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify);
        if (!string.IsNullOrEmpty(o.Title)) doc.Info.Title = o.Title;
        if (!string.IsNullOrEmpty(o.Author)) doc.Info.Author = o.Author;
        if (!string.IsNullOrEmpty(o.Subject)) doc.Info.Subject = o.Subject;
        if (!string.IsNullOrEmpty(o.Keywords)) doc.Info.Keywords = o.Keywords;
        doc.Info.Creator = "MEBB Pdf Reader";
        if (o.PdfA) PdfA.Apply(doc, DateTime.Now);
        if (o.Encrypted)
        {
            var sec = doc.SecuritySettings;
            if (!string.IsNullOrEmpty(o.UserPassword)) sec.UserPassword = o.UserPassword;
            // İzinler yalnızca izin parolasıyla anlam taşır; verilmemişse rastgele bir izin parolası atanır.
            sec.OwnerPassword = !string.IsNullOrEmpty(o.OwnerPassword) ? o.OwnerPassword : Guid.NewGuid().ToString("N");
            sec.PermitPrint = o.AllowPrint; sec.PermitFullQualityPrint = o.AllowPrint;
            sec.PermitExtractContent = o.AllowCopy;
            sec.PermitModifyDocument = o.AllowModify; sec.PermitAnnotations = o.AllowModify; sec.PermitFormsFill = true; sec.PermitAssembleDocument = o.AllowModify;
        }
        var tmp2 = path + ".2";
        doc.Save(tmp2);
        doc.Close();
        if (o.PdfA) PdfA.WriteXmpUpdate(tmp2);
        File.Move(tmp2, path, true);
    }

    /// <summary>Görüntü dosyaları yazar. TIFF: tek dosya, çok sayfa. Diğerleri: birden çok sayfada numaralı dosyalar.</summary>
    public static async Task<IReadOnlyList<string>> SaveImagesAsync(ScanSession s, IReadOnlyList<PageState> pages, string path, int jpegQuality = 90,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (pages.Count == 0) throw new InvalidOperationException("Kaydedilecek sayfa yok.");
        var fmt = FormatFromPath(path);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        return await Task.Run<IReadOnlyList<string>>(() =>
        {
            if (fmt == ImageExportFormat.Tiff)
            {
                var imgs = pages.Select(p => s.LoadDisplayed(p)).ToList();
                File.WriteAllBytes(path, s.Codec.EncodeTiff(imgs, pages.Max(p => p.Dpi)));
                progress?.Report(1);
                return new[] { path };
            }
            var written = new List<string>();
            for (int i = 0; i < pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var p = pages[i];
                var target = pages.Count == 1 ? path : FileNamer.Numbered(path, i + 1, pages.Count);
                byte[] data;
                if (fmt == ImageExportFormat.Jpeg && p.Format == PageImageFormat.Jpeg && p.QuarterTurns == 0) data = s.ReadBytes(p); // kayıpsız kopya
                else
                {
                    var img = s.LoadDisplayed(p);
                    data = fmt switch
                    {
                        ImageExportFormat.Png => s.Codec.EncodePng(img, p.Dpi),
                        ImageExportFormat.Bmp => s.Codec.EncodeBmp(img, p.Dpi),
                        _ => s.Codec.EncodeJpeg(img, jpegQuality, p.Dpi),
                    };
                }
                File.WriteAllBytes(target, data);
                written.Add(target);
                progress?.Report((i + 1) / (double)pages.Count);
            }
            return written;
        }, ct);
    }

    /// <summary>Düzeltilmiş OCR metnini düz metin dosyasına yazar (sayfalar arasında boş satır).</summary>
    public static void SaveText(IReadOnlyList<PageState> pages, string path) =>
        File.WriteAllText(path, string.Join(Environment.NewLine + Environment.NewLine, pages.Select(p => OcrText.PlainText(p.Ocr))), new System.Text.UTF8Encoding(true));
}
