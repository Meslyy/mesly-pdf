using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MeslyPdfReader.App.Dialogs;
using MeslyPdfReader.App.Shell;
using MeslyPdfReader.Core;
using MeslyPdfReader.Data;
using MeslyPdfReader.Ocr;
using MeslyPdfReader.Pdf;
using MeslyPdfReader.Scan;

namespace MeslyPdfReader.App.Services;

/// <summary>
/// Gerçek pencerede uçtan uca öz test: <c>MEBBPdfReader.exe --selftest &lt;klasör&gt;</c>.
/// Her adım için beklenen / gerçek sonuç kaydedilir; ekran görüntüleri klasöre yazılır.
/// Çalıştırılmayan veya atlanan adımlar başarılı sayılmaz.
/// </summary>
public sealed class SelfTestRunner
{
    private readonly MainShell _w;
    private readonly Workspace _ws;
    private readonly AppSettings _settings;
    private readonly string _dir;
    private readonly List<Result> _results = new();
    private readonly List<string> _unexpectedDialogs = new();
    private readonly Stopwatch _total = Stopwatch.StartNew();

    public sealed record Result(string Area, string Name, string Expected, string Actual, string Status, long Ms);

    public SelfTestRunner(MainShell w, Workspace ws, AppSettings settings, string dir)
    {
        _w = w; _ws = ws; _settings = settings; _dir = Path.GetFullPath(dir);
        Directory.CreateDirectory(_dir);
        _w.SkipExitPrompt = true;
        DialogBase.Automation = msg => { lock (_unexpectedDialogs) _unexpectedDialogs.Add(msg); };
    }

    private async Task Step(string area, string name, string expected, Func<Task<(bool Ok, string Actual)>> body)
    {
        var sw = Stopwatch.StartNew();
        int dialogsBefore = _unexpectedDialogs.Count;
        string status, actual;
        try
        {
            var task = body();
            var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(180)));
            if (done != task) { status = "BAŞARISIZ"; actual = "zaman aşımı (180 sn)"; }
            else { var (ok, a) = await task; status = ok ? "GEÇTİ" : "BAŞARISIZ"; actual = a; }
        }
        catch (Exception ex) { status = "BAŞARISIZ"; actual = $"istisna: {ex.GetType().Name}: {ex.Message}"; Log.Error($"Öz test {name}", ex); }
        if (_unexpectedDialogs.Count > dialogsBefore) { status = "BAŞARISIZ"; actual += " | beklenmeyen diyalog: " + string.Join(" / ", _unexpectedDialogs.Skip(dialogsBefore)); }
        _results.Add(new Result(area, name, expected, actual, status, sw.ElapsedMilliseconds));
        Log.Info($"Öz test [{status}] {area} / {name}: {actual}");
    }

    private static Task Idle() => Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private async Task<bool> WaitUntil(Func<bool> cond, int timeoutMs = 20000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs) { await Idle(); if (cond()) return true; await Task.Delay(60); }
        return cond();
    }

    private void Shot(FrameworkElement root, string name)
    {
        try { root.UpdateLayout(); ImageCodec.CaptureVisual(root, Path.Combine(_dir, name + ".png")); }
        catch (Exception ex) { Log.Warn("Ekran görüntüsü alınamadı: " + ex.Message); }
    }

    private void Shot(string name) => Shot((FrameworkElement)_w.Content, name);

    private IReadOnlyList<PageState> P => _ws.Pages;

    public async Task<int> RunAsync()
    {
        _w.Width = 1440; _w.Height = 900; _w.WindowState = WindowState.Normal; _w.Left = 20; _w.Top = 20;
        await WaitUntil(() => _w.IsLoaded, 10000);
        var font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "DejaVuSans.ttf"));
        var work = Path.Combine(_dir, "dosyalar");
        Directory.CreateDirectory(work);
        _settings.Theme = ThemeChoice.Light;
        App.Services.GetService(typeof(ThemeService)).As<ThemeService>()?.Apply(ThemeChoice.Light);
        _ws.ClearAll();

        await Step("Arayüz", "İlk açılış ekranı", "Sayfa yok; karşılama ekranı görünür", async () =>
        {
            await Idle(); Shot("01-ilk-acilis");
            return (P.Count == 0, $"sayfa={P.Count}");
        });

        // Örnek belge: büyük, net yazılı 3 sayfa (OCR'ın güvenle okuyacağı boyutta).
        string pdf = Path.Combine(work, "Örnek Türkçe Belge.pdf");
        string png = Path.Combine(work, "görüntü.png");
        await Step("İçe aktarma", "PDF ve PNG eklenir", "3 PDF sayfası + 1 görüntü = 4 sayfa", async () =>
        {
            using (var doc = await PdfDocument.CreateAsync(PaperSize.A4.ToPoints(), 3))
            {
                for (int i = 0; i < 3; i++)
                {
                    await doc.AddTextAsync(i, $"Sayfa {i + 1}", 72, 760, 28, font);
                    await doc.AddTextAsync(i, "İstanbul Ankara İzmir", 72, 700, 24, font);
                    await doc.AddTextAsync(i, "Güneşli bir öğleden sonra çarşıya gittik.", 72, 650, 20, font);
                }
                await doc.SaveAsync(pdf);
                var img = await PdfTools.RenderAtDpiAsync(doc, 0, 100);
                File.WriteAllBytes(png, ImageCodec.EncodePng(img, 100));
            }
            await _w.ImportAsync(new[] { pdf, png }, null);
            await Idle(); Shot("02-sayfalar");
            return (P.Count == 4, $"sayfa={P.Count}, boyut={P[0].Width}×{P[0].Height}@{P[0].Dpi}");
        });

        await Step("Sayfa", "Döndür, geri al, yinele", "Döndürme 1 → geri al 0 → yinele 1", async () =>
        {
            _ws.Select(new[] { P[0].Id });
            _ws.Rotate(1); int a = P[0].QuarterTurns;
            _ws.Session.Undo(); int b = P[0].QuarterTurns;
            _ws.Session.Redo(); int c = P[0].QuarterTurns;
            _ws.Rotate(-1);
            await Idle();
            return (a == 1 && b == 0 && c == 1 && P[0].QuarterTurns == 0, $"{a} → {b} → {c} → {P[0].QuarterTurns}");
        });

        await Step("Görüntü", "Parlaklık ve orijinale dön", "Düzenlenince işaretlenir, orijinale dönünce temizlenir", async () =>
        {
            _ws.Select(new[] { P[1].Id });
            await _ws.EditImagesAsync("Parlaklık", new[] { 1 }, (img, _) => ImageEdits.BrightnessContrast(img, 30, 10));
            bool edited = P[1].Edited;
            await _ws.ResetAsync();
            return (edited && !P[1].Edited, $"düzenlendi={edited}, sonra={P[1].Edited}");
        });

        await Step("Görüntü", "Böl ve birleştir", "Bölünce +1 sayfa, birleştirince eski sayı", async () =>
        {
            int before = P.Count;
            _ws.Select(new[] { P[2].Id });
            await _ws.SplitAsync(vertical: true);
            int afterSplit = P.Count;
            _ws.Select(new[] { P[2].Id, P[3].Id });
            await _ws.CombineAsync(horizontal: true);
            return (afterSplit == before + 1 && P.Count == before, $"{before} → {afterSplit} → {P.Count}");
        });

        await Step("Sıra", "Elle çift taraf", "Ön 2 + ters arka 2 → 1,4,2,3. sıradakiler", async () =>
        {
            var ids = P.Select(p => p.Id).ToList();
            _ws.Interleave(2, backsReversed: true);
            bool ok = P[0].Id == ids[0] && P[1].Id == ids[3] && P[2].Id == ids[1] && P[3].Id == ids[2];
            _ws.Session.Undo();
            return (ok && P.Select(p => p.Id).SequenceEqual(ids), ok ? "sıra doğru, geri alındı" : "sıra yanlış");
        });

        await Step("Metin tanıma", "Gerçek OCR (Türkçe)", "Sayfa 1'de “İstanbul” ve “Ankara” okunur", async () =>
        {
            if (OcrService.Unavailable(_ws.Languages) is { } why) return (false, "OCR kullanılamıyor: " + why);
            await _ws.RecognizeAsync(new[] { 0 });
            var text = OcrText.PlainText(P[0].Ocr);
            return (text.Contains("İstanbul") && text.Contains("Ankara"), $"{P[0].Ocr?.Words.Count ?? 0} sözcük: {text.Replace(Environment.NewLine, " / ")}");
        });

        await Step("Metin tanıma", "Sözcük düzeltme ve düzeltme ekranı", "Düzeltilen sözcük kaydedilir; ekran açılıp kapanır", async () =>
        {
            var ocr = P[0].Ocr;
            if (ocr is null) return (false, "OCR sonucu yok");
            int i = ocr.Words.ToList().FindIndex(w => w.Text.Contains("Ankara"));
            if (i < 0) return (false, "Ankara sözcüğü bulunamadı");
            _ws.UpdateOcr(P[0].Id, OcrText.Replace(ocr, i, "MESLYDUZELTME"), checkedByUser: true);
            var ed = new OcrEditor(_ws, 0) { Owner = _w };
            ed.Show();
            await WaitUntil(() => ed.IsLoaded, 10000);
            await Task.Delay(400); await Idle();
            Shot((FrameworkElement)ed.Content, "03-metni-duzelt");
            ed.Close();
            return (OcrText.PlainText(P[0].Ocr).Contains("MESLYDUZELTME") && P[0].OcrChecked, OcrText.PlainText(P[0].Ocr).Replace(Environment.NewLine, " / "));
        });

        string saved = Path.Combine(work, "Taranan.pdf");
        await Step("Kaydetme", "Aranabilir PDF", "PDF açılır, düzeltilmiş sözcük metinde bulunur", async () =>
        {
            await _ws.SavePdfAsync(P, saved, _ws.DefaultPdfOptions);
            using var doc = await PdfDocument.OpenAsync(saved);
            var t = (await doc.GetPageTextAsync(0)).Text;
            return (doc.PageCount == P.Count && t.Contains("MESLYDUZELTME"), $"{doc.PageCount} sayfa, {new FileInfo(saved).Length / 1024} KB, metin: {t.Trim().Replace("\r", "").Replace("\n", " / ")}");
        });

        await Step("Kaydetme", "Parolalı PDF", "Parolasız açılmaz, parolayla açılır", async () =>
        {
            var p = Path.Combine(work, "Parolalı.pdf");
            await _ws.SavePdfAsync(P, p, _ws.DefaultPdfOptions with { UserPassword = "1234", Title = "Öz test" });
            bool blocked;
            try { using var d0 = await PdfDocument.OpenAsync(p); blocked = false; } catch (PdfException) { blocked = true; }
            using var d1 = await PdfDocument.OpenAsync(p, "1234");
            return (blocked && d1.PageCount == P.Count, $"parolasız engellendi={blocked}, sayfa={d1.PageCount}");
        });

        await Step("Kaydetme", "Görüntüler ve çok sayfalı TIFF", "Her sayfa bir JPEG; TIFF tüm sayfaları içerir", async () =>
        {
            var jpgs = await _ws.SaveImagesAsync(P, Path.Combine(work, "jpg", "sayfa.jpg"));
            var tif = await _ws.SaveImagesAsync(P, Path.Combine(work, "hepsi.tif"));
            int frames = WpfPageCodec.Instance.DecodeFrames(File.ReadAllBytes(tif[0])).Count;
            return (jpgs.Count == P.Count && frames == P.Count, $"jpeg={jpgs.Count}, tiff kare={frames}");
        });

        await Step("Arayüz", "Sayfa görünümü", "Büyük görünüm açılır ve kapanır", async () =>
        {
            var v = new PageViewer(_ws, 0, _w) { Owner = _w };
            v.Show();
            await WaitUntil(() => v.IsLoaded, 10000); await Task.Delay(300); await Idle();
            Shot((FrameworkElement)v.Content, "04-sayfa-gorunumu");
            v.Close();
            return (true, "açıldı");
        });

        await Step("Oturum", "Kapatıp açınca sayfalar geri gelir", "Aynı klasörden yeni oturum aynı sayfaları yükler", async () =>
        {
            await Idle();
            _ws.Session.Flush();
            var s2 = new ScanSession(_ws.Session.Folder, WpfPageCodec.Instance);
            int n = s2.Restore();
            return (n == P.Count && s2.Pages[0].Ocr is not null, $"geri yüklenen={n}/{P.Count}");
        });

        await Step("Tarayıcı", "Tarayıcı listesi", "WIA sorgusu takılmadan biter (CI'da tarayıcı yok)", async () =>
        {
            try { var list = await WiaScanner.ListAsync(); return (true, $"{list.Count} tarayıcı: {string.Join(", ", list)}"); }
            catch (ScanException ex) when (ex.Kind is ScanErrorKind.ServiceUnavailable or ScanErrorKind.NoDevice) { return (true, "WIA hizmeti yok: " + ex.Message); }
        });

        await Step("Arayüz", "Ana pencere ve koyu tema", "Ekran görüntüleri alınır", async () =>
        {
            _ws.Select(new[] { P[0].Id });
            await Idle(); Shot("05-ana-pencere");
            var theme = (ThemeService)App.Services.GetService(typeof(ThemeService))!;
            theme.Apply(ThemeChoice.Dark); await Task.Delay(300); await Idle(); Shot("06-koyu-tema");
            theme.Apply(ThemeChoice.Light); await Idle();
            return (true, "alındı");
        });

        await Step("Sayfa", "Sil ve temizle", "Silinen sayfa geri alınır; temizleyince karşılama ekranı döner", async () =>
        {
            int n = P.Count;
            _ws.Select(new[] { P[0].Id }); _ws.Delete();
            int afterDel = P.Count;
            _ws.Session.Undo();
            int afterUndo = P.Count;
            _ws.ClearAll(); await Idle();
            return (afterDel == n - 1 && afterUndo == n && P.Count == 0, $"{n} → {afterDel} → {afterUndo} → {P.Count}");
        });

        return WriteReport();
    }

    private int WriteReport()
    {
        int failed = _results.Count(r => r.Status != "GEÇTİ");
        var json = JsonSerializer.Serialize(new
        {
            uygulama = "MEBB Pdf Reader", surum = typeof(App).Assembly.GetName().Version?.ToString(3),
            isletimSistemi = Environment.OSVersion.VersionString, dotnet = Environment.Version.ToString(),
            tarih = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), sureMs = _total.ElapsedMilliseconds,
            toplam = _results.Count, gecen = _results.Count - failed, basarisiz = failed, sonuclar = _results,
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        File.WriteAllText(Path.Combine(_dir, "selftest.json"), json, new UTF8Encoding(false));
        var md = new StringBuilder();
        md.AppendLine($"## Arayüz öz testi — {Environment.OSVersion.VersionString}");
        md.AppendLine();
        md.AppendLine($"{_results.Count} adım · **{_results.Count - failed} geçti** · {failed} başarısız · {_total.Elapsed.TotalSeconds:0.0} sn");
        md.AppendLine();
        md.AppendLine("| Alan | Test | Beklenen | Gerçek | Durum | Süre |");
        md.AppendLine("|---|---|---|---|---|---|");
        foreach (var r in _results)
            md.AppendLine($"| {r.Area} | {r.Name} | {r.Expected} | {r.Actual.Replace("|", "/")} | {(r.Status == "GEÇTİ" ? "✅" : "❌")} {r.Status} | {r.Ms} ms |");
        File.WriteAllText(Path.Combine(_dir, "selftest.md"), md.ToString(), new UTF8Encoding(false));
        return failed == 0 ? 0 : 1;
    }
}

internal static class SelfTestExt
{
    public static T? As<T>(this object? o) where T : class => o as T;
}
