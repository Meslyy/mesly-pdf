using System.Collections.Immutable;
using System.IO;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Core;
using MeslyPdfReader.Data;
using MeslyPdfReader.Ocr;
using MeslyPdfReader.Pdf;
using MeslyPdfReader.Scan;

namespace MeslyPdfReader.App.Shell;

/// <summary>Uzun işlerin ilerleme göstergesi (pencere sağlar).</summary>
public interface IBusyHost
{
    Task<T> RunAsync<T>(string title, Func<IProgress<double>, IProgress<string>, CancellationToken, Task<T>> work, bool cancellable = true);
}

/// <summary>
/// Uygulamanın iş katmanı: oturumdaki sayfalar üzerinde tüm komutlar. Arayüzden bağımsızdır; pencere seçimi
/// (<see cref="Selection"/>) ve ilerleme göstergesini (<see cref="IBusyHost"/>) verir.
/// </summary>
public sealed class Workspace
{
    public ScanSession Session { get; }
    public ProfileStore Profiles { get; }
    public AppSettings Settings { get; }
    public IBusyHost Busy { get; set; } = null!;

    /// <summary>Seçili sayfaların kimlikleri (sıra değişse de seçim korunur).</summary>
    public HashSet<Guid> Selection { get; } = new();
    public event Action? SelectionChanged;
    /// <summary>Durum çubuğundaki kısa bildirim.</summary>
    public event Action<string>? Notice;

    public string Languages => Settings.OcrLanguages;
    public static byte[] LayerFont => OcrWorkflow.LayerFont;

    public Workspace(AppSettings settings, string sessionFolder)
    {
        Settings = settings;
        Session = new ScanSession(sessionFolder, WpfPageCodec.Instance);
        Profiles = new ProfileStore(() => settings.ScanProfilesJson, v => settings.ScanProfilesJson = v);
        Session.Changed += () =>
        {
            int before = Selection.Count;
            Selection.IntersectWith(Session.Pages.Select(p => p.Id));
            if (Selection.Count != before) SelectionChanged?.Invoke();
        };
    }

    public ImmutableList<PageState> Pages => Session.Pages;

    public IReadOnlyList<int> SelectedIndices => Pages.Select((p, i) => (p, i)).Where(x => Selection.Contains(x.p.Id)).Select(x => x.i).ToList();

    /// <summary>Seçim yoksa tüm sayfalar (komutların çoğu böyle davranır).</summary>
    public IReadOnlyList<int> TargetIndices => Selection.Count > 0 ? SelectedIndices : Enumerable.Range(0, Pages.Count).ToList();

    public IReadOnlyList<PageState> SelectedPages => SelectedIndices.Select(i => Pages[i]).ToList();

    public void Select(IEnumerable<Guid> ids, bool add = false)
    {
        if (!add) Selection.Clear();
        foreach (var id in ids) Selection.Add(id);
        SelectionChanged?.Invoke();
    }

    public void SelectAll() => Select(Pages.Select(p => p.Id));
    public void ClearSelection() { if (Selection.Count == 0) return; Selection.Clear(); SelectionChanged?.Invoke(); }

    private void Say(string text) => Notice?.Invoke(text);

    // ─────────────── Ekleme ───────────────

    public void Append(IEnumerable<PageState> pages, int? at = null)
    {
        var list = pages.ToList();
        if (list.Count == 0) return;
        Session.Apply(l => at is { } i ? l.InsertRange(Math.Clamp(i, 0, l.Count), list) : l.AddRange(list));
    }

    public async Task ImportAsync(IReadOnlyList<string> files, Func<string, string?>? askPassword = null)
    {
        var supported = files.Where(Importer.IsSupported).ToList();
        if (supported.Count == 0) { Say("Bu dosya türü eklenemez. PDF, JPG, PNG, TIFF ya da BMP seçin."); return; }
        var added = await Busy.RunAsync("Dosyalar ekleniyor", async (progress, status, ct) =>
        {
            var all = new List<PageState>();
            for (int i = 0; i < supported.Count; i++)
            {
                status.Report(Path.GetFileName(supported[i]));
                int k = i;
                var sub = new Progress<double>(v => progress.Report((k + v) / supported.Count));
                try
                {
                    all.AddRange(await Importer.ImportAsync(Session, WpfPageCodec.Instance, supported[i], null, 200, sub, ct));
                }
                catch (PdfException ex) when (ex.Kind == PdfErrorKind.Password && askPassword is not null)
                {
                    var pw = await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => askPassword(supported[k]));
                    if (pw is null) continue;
                    all.AddRange(await Importer.ImportAsync(Session, WpfPageCodec.Instance, supported[i], pw, 200, sub, ct));
                }
            }
            return all;
        });
        Append(added);
        if (added.Count > 0) Say($"{added.Count} sayfa eklendi.");
    }

    // ─────────────── Döndürme ve görüntü ───────────────

    /// <summary>Kayıpsız döndürme: dosya değişmez, OCR kutuları birlikte döner.</summary>
    public void Rotate(int quarterTurns)
    {
        var idx = TargetIndices;
        if (idx.Count == 0) return;
        Session.Apply(l =>
        {
            var b = l.ToBuilder();
            foreach (int i in idx)
                b[i] = b[i] with { QuarterTurns = ((b[i].QuarterTurns + quarterTurns) % 4 + 4) % 4, Ocr = b[i].Ocr is { } o ? OcrText.Rotate(o, quarterTurns) : null };
            return b.ToImmutable();
        });
    }

    /// <summary>Görüntüyü değiştiren bir işlemi hedef sayfalara uygular (arka planda, ilerlemeyle).</summary>
    public async Task EditImagesAsync(string title, IReadOnlyList<int> indices, Func<BgraImage, PageState, BgraImage?> edit, bool forcePng = false)
    {
        if (indices.Count == 0) return;
        var snapshot = Pages;
        var results = await Busy.RunAsync(title, async (progress, status, ct) =>
        {
            var r = new Dictionary<Guid, PageState>();
            for (int k = 0; k < indices.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var p = snapshot[indices[k]];
                await Task.Run(() =>
                {
                    var img = Session.LoadDisplayed(p);
                    var outImg = edit(img, p);
                    if (outImg is not null) r[p.Id] = Session.WithImage(p, outImg, forcePng);
                }, ct);
                progress.Report((k + 1) / (double)indices.Count);
            }
            return r;
        });
        if (results.Count == 0) { Say("Değişiklik gerekmedi."); return; }
        Session.Apply(l => l.Select(p => results.TryGetValue(p.Id, out var n) ? n : p).ToImmutableList());
        Say($"{results.Count} sayfa güncellendi.");
    }

    public Task DeskewAsync() => EditImagesAsync("Eğiklik düzeltiliyor", TargetIndices, (img, p) =>
    {
        var (fixedImg, rep) = OcrService.Correct(img, p.Dpi, new ImageCorrection(false, true, false, false, false), Languages);
        return rep.Changed ? fixedImg : null;
    });

    public Task DocumentCorrectionAsync(IReadOnlyList<int> indices) => EditImagesAsync("Belge düzeltiliyor", indices, (img, p) =>
    {
        var (fixedImg, rep) = OcrService.Correct(img, p.Dpi, new ImageCorrection(false, false, false, true, true), Languages);
        return rep.Changed ? fixedImg : null;
    });

    public Task ResetAsync()
    {
        var idx = TargetIndices.Where(i => Pages[i].Edited).ToList();
        if (idx.Count == 0) { Say("Seçili sayfalar zaten orijinal halinde."); return Task.CompletedTask; }
        Session.Apply(l => { var b = l.ToBuilder(); foreach (int i in idx) b[i] = Session.Reset(b[i]); return b.ToImmutable(); });
        Say($"{idx.Count} sayfa orijinal haline döndü.");
        return Task.CompletedTask;
    }

    public async Task SplitAsync(bool vertical)
    {
        var idx = TargetIndices;
        var snapshot = Pages;
        var parts = await Busy.RunAsync("Sayfalar bölünüyor", (progress, status, ct) => Task.Run(() =>
        {
            var map = new Dictionary<Guid, (PageState, PageState)>();
            for (int k = 0; k < idx.Count; k++)
            {
                var p = snapshot[idx[k]];
                var (a, b) = ImageEdits.Split(Session.LoadDisplayed(p), vertical);
                map[p.Id] = (Session.WithImage(p, a), Session.CreatePage(b, p.Dpi, p.Format) with { });
                progress.Report((k + 1) / (double)idx.Count);
            }
            return map;
        }, ct));
        Session.Apply(l => l.SelectMany(p => parts.TryGetValue(p.Id, out var ab) ? new[] { ab.Item1, ab.Item2 } : new[] { p }).ToImmutableList());
        Say($"{parts.Count} sayfa ikiye bölündü.");
    }

    /// <summary>Seçili sayfaları sırayla tek görüntüde birleştirir (ilk sayfanın yerine).</summary>
    public async Task CombineAsync(bool horizontal)
    {
        var idx = SelectedIndices;
        if (idx.Count < 2) { Say("Birleştirmek için en az iki sayfa seçin."); return; }
        var snapshot = Pages;
        var merged = await Busy.RunAsync("Sayfalar birleştiriliyor", (progress, status, ct) => Task.Run(() =>
        {
            var img = Session.LoadDisplayed(snapshot[idx[0]]);
            for (int k = 1; k < idx.Count; k++) img = ImageEdits.Combine(img, Session.LoadDisplayed(snapshot[idx[k]]), horizontal);
            return Session.WithImage(snapshot[idx[0]], img);
        }, ct));
        var drop = idx.Skip(1).ToHashSet();
        Session.Apply(l => l.Select((p, i) => (p, i)).Where(x => !drop.Contains(x.i)).Select(x => x.i == idx[0] ? merged : x.p).ToImmutableList());
        Select(new[] { merged.Id });
        Say($"{idx.Count} sayfa tek sayfada birleştirildi.");
    }

    // ─────────────── Sıra ───────────────

    public void MoveUp() => Session.Apply(l => PageMoves.MoveUp(l, SelectedIndices));
    public void MoveDown() => Session.Apply(l => PageMoves.MoveDown(l, SelectedIndices));
    public void MoveTo(int target) => Session.Apply(l => PageMoves.MoveTo(l, SelectedIndices, target));
    public void ReverseAll() => Session.Apply(PageMoves.ReverseAll);
    public void ReverseSelected() => Session.Apply(l => PageMoves.ReverseSelected(l, SelectedIndices));
    public void Interleave(int fronts, bool backsReversed) => Session.Apply(l => PageMoves.Interleave(l, fronts, backsReversed));
    public void Deinterleave() => Session.Apply(l => PageMoves.Deinterleave(l));

    public void Delete()
    {
        var idx = SelectedIndices;
        if (idx.Count == 0) return;
        Session.Apply(l => PageMoves.Remove(l, idx));
        Say($"{idx.Count} sayfa silindi. Geri almak için Ctrl+Z.");
    }

    public void ClearAll()
    {
        Session.Clear();
        Selection.Clear(); SelectionChanged?.Invoke();
    }

    // ─────────────── Metin tanıma ───────────────

    public async Task RecognizeAsync(IReadOnlyList<int>? indices = null, bool onlyMissing = false)
    {
        if (OcrService.Unavailable(Languages) is { } why) throw new OcrException(why);
        var idx = (indices ?? TargetIndices).Where(i => !onlyMissing || Pages[i].Ocr is null).ToList();
        if (idx.Count == 0) { Say("Seçili sayfaların metni zaten tanındı."); return; }
        var snapshot = Pages;
        var results = await Busy.RunAsync("Metin tanınıyor", async (progress, status, ct) =>
        {
            var r = new PageState[idx.Count];
            int done = 0;
            double[] partial = new double[idx.Count];
            using var gate = new SemaphoreSlim(OcrService.MaxParallel);
            await Task.WhenAll(idx.Select(async (pi, k) =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    r[k] = await PostScan.RecognizeAsync(Session, snapshot[pi], Languages, ct, v => { partial[k] = v; progress.Report((done + partial.Sum()) / idx.Count); });
                }
                finally { partial[k] = 0; Interlocked.Increment(ref done); status.Report($"{done} / {idx.Count} sayfa"); gate.Release(); }
            }));
            return r;
        });
        var map = results.ToDictionary(p => p.Id);
        var before = idx.Select(i => snapshot[i]).ToDictionary(p => p.Id);
        // Tanıma sürerken sayfa değiştiyse (silindi, düzenlendi) o sayfanın sonucu yazılmaz.
        Session.Apply(l => l.Select(p => map.TryGetValue(p.Id, out var n) && before.TryGetValue(p.Id, out var b) && b == p ? n : p).ToImmutableList());
        int sus = results.Sum(p => OcrText.SuspiciousCount(p.Ocr));
        Say(sus > 0 ? $"{results.Length} sayfanın metni tanındı. {sus} sözcük kontrol bekliyor." : $"{results.Length} sayfanın metni tanındı.");
    }

    /// <summary>Yan ya da ters duran sayfaları dik çevirir (kayıpsız; OCR kutuları birlikte döner).</summary>
    public async Task AutoOrientAsync()
    {
        var idx = TargetIndices;
        if (idx.Count == 0) return;
        var snapshot = Pages;
        var turns = await Busy.RunAsync("Sayfa yönleri bulunuyor", (progress, status, ct) => Task.Run(() =>
        {
            var t = new int[idx.Count];
            for (int k = 0; k < idx.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var p = snapshot[idx[k]];
                t[k] = PostScan.DetectTurns(Session.LoadDisplayed(p), p.Dpi, ct);
                progress.Report((k + 1) / (double)idx.Count);
            }
            return t;
        }, ct));
        int n = turns.Count(t => t != 0);
        if (n == 0) { Say("Tüm sayfalar zaten dik duruyor."); return; }
        Session.Apply(l =>
        {
            var b = l.ToBuilder();
            for (int k = 0; k < idx.Count; k++)
            {
                int i = idx[k];
                if (turns[k] == 0 || i >= b.Count || b[i] != snapshot[i]) continue;
                b[i] = b[i] with { QuarterTurns = (b[i].QuarterTurns + turns[k]) % 4, Ocr = b[i].Ocr is { } o ? OcrText.Rotate(o, turns[k]) : null };
            }
            return b.ToImmutable();
        });
        Say($"{n} sayfa dik çevrildi.");
    }

    /// <summary>Tek sayfayı döndürür (OCR düzeltme ekranı için).</summary>
    public void RotatePage(Guid id, int quarterTurns)
    {
        Session.Apply(l =>
        {
            int i = l.FindIndex(p => p.Id == id);
            if (i < 0) return l;
            var p = l[i];
            return l.SetItem(i, p with { QuarterTurns = ((p.QuarterTurns + quarterTurns) % 4 + 4) % 4, Ocr = p.Ocr is { } o ? OcrText.Rotate(o, quarterTurns) : null });
        });
    }

    /// <summary>OCR düzeltme ekranından gelen sayfa (sözcükler değişmiş olabilir).</summary>
    public void UpdateOcr(Guid id, OcrPage ocr, bool checkedByUser)
    {
        Session.Apply(l =>
        {
            int i = l.FindIndex(p => p.Id == id);
            return i < 0 ? l : l.SetItem(i, l[i] with { Ocr = ocr, OcrChecked = checkedByUser || l[i].OcrChecked });
        });
    }

    public int PagesNeedingReview => Pages.Count(p => p.Ocr is not null && !p.OcrChecked && OcrText.SuspiciousCount(p.Ocr) > 0);

    // ─────────────── Kaydetme ───────────────

    public PdfExportOptions DefaultPdfOptions => new()
    {
        Author = Settings.PdfAuthor, SinglePagePerFile = Settings.PdfSinglePage, IncludeText = Settings.PdfIncludeText, PdfA = Settings.PdfArchive,
    };

    public async Task<IReadOnlyList<string>> SavePdfAsync(IReadOnlyList<PageState> pages, string path, PdfExportOptions o)
    {
        var files = await Busy.RunAsync("PDF kaydediliyor", (progress, status, ct) => Exporter.SavePdfAsync(Session, pages, path, o, LayerFont, progress, ct));
        AfterSave(pages);
        Say(files.Count == 1 ? $"Kaydedildi: {files[0]}" : $"{files.Count} PDF kaydedildi: {Path.GetDirectoryName(files[0])}");
        return files;
    }

    public async Task<IReadOnlyList<string>> SaveImagesAsync(IReadOnlyList<PageState> pages, string path)
    {
        var files = await Busy.RunAsync("Görüntüler kaydediliyor", (progress, status, ct) => Exporter.SaveImagesAsync(Session, pages, path, Settings.JpegQuality, progress, ct));
        AfterSave(pages);
        Say(files.Count == 1 ? $"Kaydedildi: {files[0]}" : $"{files.Count} görüntü kaydedildi: {Path.GetDirectoryName(files[0])}");
        return files;
    }

    private void AfterSave(IReadOnlyList<PageState> pages)
    {
        if (pages.Count == Pages.Count) Session.MarkSaved();
        if (Settings.ClearAfterSave && pages.Count == Pages.Count) ClearAll();
    }

    /// <summary>Geçici PDF (e-posta ve yazdırma için); dosya Temp klasöründe kalır, uygulama temizler.</summary>
    public async Task<string> TempPdfAsync(IReadOnlyList<PageState> pages, string name)
    {
        var dir = Path.Combine(AppPaths.Temp, "send", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        await Busy.RunAsync("PDF hazırlanıyor", (progress, status, ct) => Exporter.SavePdfAsync(Session, pages, path, DefaultPdfOptions with { SinglePagePerFile = false }, LayerFont, progress, ct));
        return path;
    }

    // ─────────────── Tarama ───────────────

    /// <summary>Tarayıcıdan gelen sayfayı profile göre işleyip listeye ekler. Boş sayfa atlanırsa false.</summary>
    public async Task<PageState?> AddScannedAsync(ScannedPage scanned, ScanProfile profile, CancellationToken ct)
    {
        var r = await Task.Run(() => PostScan.Process(Session, scanned, profile, ct), ct);
        if (r.Page is null) return null;
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => Append(new[] { r.Page }));
        return r.Page;
    }

    public async Task AutoSaveAsync(ScanProfile profile, IReadOnlyList<Guid> scannedIds)
    {
        var pages = Pages.Where(p => scannedIds.Contains(p.Id)).ToList();
        if (pages.Count == 0) return;
        var path = FileNamer.NextFree(profile.AutoSavePath, DateTime.Now);
        if (Importer.IsPdf(path)) await SavePdfAsync(pages, path, DefaultPdfOptions);
        else await SaveImagesAsync(pages, path);
        if (profile.ClearAfterAutoSave)
        {
            var ids = pages.Select(p => p.Id).ToHashSet();
            Session.Apply(l => l.Where(p => !ids.Contains(p.Id)).ToImmutableList());
        }
    }
}
