using MeslyPdfReader.Core;
using MeslyPdfReader.Ocr;

namespace MeslyPdfReader.Scan;

/// <summary>Taramadan hemen sonra profile göre otomatik işlemler. null: sayfa boş olduğu için atıldı.</summary>
public static class PostScan
{
    public sealed record Result(PageState? Page, bool Blank, CorrectionReport? Correction);

    public static Result Process(ScanSession s, ScannedPage scanned, ScanProfile profile, CancellationToken ct = default)
    {
        var img = s.Codec.Decode(scanned.Data);
        if (profile.ExcludeBlank && ImageEdits.IsBlank(img, profile.BlankWhiteThreshold, profile.BlankCoverage))
            return new Result(null, true, null);
        int turns = ((scanned.QuarterTurns % 4) + 4) % 4;
        // 1) Yön: yan ya da ters taranan sayfa dik çevrilir. Eğiklik ve kırpma dik görüntüde yapılır.
        if (profile.AutoRotate) turns = (turns + DetectTurns(ImageOps.RotateQuarter(img, turns), scanned.Dpi, ct)) % 4;
        bool changed = false;
        CorrectionReport? rep = null;
        var work = turns == 0 ? img : ImageOps.RotateQuarter(img, turns);
        if (profile.Deskew || profile.DocumentCorrection)
        {
            var c = new ImageCorrection(AutoRotate: false, Deskew: profile.Deskew, CleanBorders: false,
                WhitenBackground: profile.DocumentCorrection, Denoise: profile.DocumentCorrection);
            (var fixedImg, rep) = OcrService.Correct(work, scanned.Dpi, c, "tur+eng", ct);
            if (rep.Changed) { work = fixedImg; changed = true; }
        }
        if (profile.AutoCrop && ImageOps.AutoCropToPaper(work) is { } cropped) { work = cropped; changed = true; }
        bool bw = profile.Color == ScanColorMode.BlackWhite || scanned.Format is ScannedFormat.Png or ScannedFormat.Bmp or ScannedFormat.Tiff && Importer.LooksBlackWhite(work);
        PageState page;
        if (!changed && scanned.Format == ScannedFormat.Jpeg)
            page = s.CreatePage(scanned.Data, PageImageFormat.Jpeg, scanned.Dpi, img.Width, img.Height) with { QuarterTurns = turns }; // kayıpsız döndürme
        else if (!changed)
            page = s.CreatePage(img, scanned.Dpi, bw ? PageImageFormat.Png : PageImageFormat.Jpeg, profile.JpegQuality) with { QuarterTurns = turns };
        else
            page = s.CreatePage(work, scanned.Dpi, bw ? PageImageFormat.Png : PageImageFormat.Jpeg, profile.JpegQuality);
        return new Result(page, false, rep);
    }

    /// <summary>Dik duruma getirmek için gereken saat yönü çeyrek dönüş (metin yoksa ya da OCR yoksa 0).</summary>
    public static int DetectTurns(BgraImage displayed, int dpi, CancellationToken ct = default)
    {
        try { return ((OcrService.DetectQuarterTurns(displayed, dpi, "tur+eng", ct) % 4) + 4) % 4; }
        catch (OperationCanceledException) { throw; }
        catch { return 0; } // yön bulunamazsa sayfa olduğu gibi kalır
    }

    /// <summary>OCR için en uygun çözünürlük; daha yüksek taramalar bu çözünürlüğe küçültülüp tanınır, kutular geri ölçeklenir.</summary>
    public const int OcrDpi = 300;

    /// <summary>
    /// Sayfanın görüntülendiği yöndeki görüntüsünü tanır. <paramref name="autoRotate"/>: önce yön bulunur, sayfa
    /// dik çevrilir (kayıpsız, <see cref="PageState.QuarterTurns"/>) ve dik hali tanınır.
    /// </summary>
    public static async Task<PageState> RecognizeAsync(ScanSession s, PageState p, string languages, CancellationToken ct = default, Action<double>? progress = null, bool autoRotate = true)
    {
        var img = await Task.Run(() => s.LoadDisplayed(p), ct);
        if (autoRotate)
        {
            int turns = await Task.Run(() => DetectTurns(img, p.Dpi, ct), ct);
            if (turns != 0) { p = p with { QuarterTurns = (p.QuarterTurns + turns) % 4 }; img = await Task.Run(() => ImageOps.RotateQuarter(img, turns), ct); }
        }
        progress?.Invoke(0.1);
        int dpi = p.Dpi;
        var src = img;
        double scale = 1;
        if (dpi > OcrDpi + 50)
        {
            scale = dpi / (double)OcrDpi;
            src = await Task.Run(() => ImageEdits.Resize(img, (int)Math.Round(img.Width / scale), (int)Math.Round(img.Height / scale)), ct);
            dpi = OcrDpi;
        }
        var ocr = await OcrService.RecognizeAsync(src, dpi, languages, ct, v => progress?.Invoke(0.1 + v * 0.9));
        if (scale != 1) ocr = Scale(ocr, img.Width, img.Height, scale, p.Dpi);
        return p with { Ocr = ocr, OcrChecked = false };
    }

    private static OcrPage Scale(OcrPage o, int width, int height, double k, int dpi) => o with
    {
        Width = width, Height = height, Dpi = dpi,
        Words = o.Words.Select(w => w with
        {
            Left = (int)Math.Round(w.Left * k), Top = (int)Math.Round(w.Top * k), Right = (int)Math.Round(w.Right * k), Bottom = (int)Math.Round(w.Bottom * k),
            BaselineY = (int)Math.Round(w.BaselineY * k),
        }).ToList(),
    };
}
