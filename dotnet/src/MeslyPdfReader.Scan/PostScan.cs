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
        bool changed = false;
        CorrectionReport? rep = null;
        if (profile.Deskew || profile.DocumentCorrection)
        {
            var c = new ImageCorrection(AutoRotate: false, Deskew: profile.Deskew, CleanBorders: false,
                WhitenBackground: profile.DocumentCorrection, Denoise: profile.DocumentCorrection);
            (var fixedImg, rep) = OcrService.Correct(img, scanned.Dpi, c, "tur+eng", ct);
            if (rep.Changed) { img = fixedImg; changed = true; }
        }
        if (profile.AutoCrop && ImageOps.AutoCropToPaper(img) is { } cropped) { img = cropped; changed = true; }
        bool bw = profile.Color == ScanColorMode.BlackWhite || scanned.Format is ScannedFormat.Png or ScannedFormat.Bmp or ScannedFormat.Tiff && Importer.LooksBlackWhite(img);
        PageState page = !changed && scanned.Format == ScannedFormat.Jpeg
            ? s.CreatePage(scanned.Data, PageImageFormat.Jpeg, scanned.Dpi, img.Width, img.Height)
            : s.CreatePage(img, scanned.Dpi, bw ? PageImageFormat.Png : PageImageFormat.Jpeg, profile.JpegQuality);
        if (scanned.QuarterTurns % 4 != 0) page = page with { QuarterTurns = ((scanned.QuarterTurns % 4) + 4) % 4 };
        return new Result(page, false, rep);
    }

    /// <summary>Sayfanın görüntülendiği yöndeki görüntüsünü tanır.</summary>
    public static async Task<PageState> RecognizeAsync(ScanSession s, PageState p, string languages, CancellationToken ct = default, Action<double>? progress = null)
    {
        var img = await Task.Run(() => s.LoadDisplayed(p), ct);
        var ocr = await OcrService.RecognizeAsync(img, p.Dpi, languages, ct, progress);
        return p with { Ocr = ocr, OcrChecked = false };
    }
}
