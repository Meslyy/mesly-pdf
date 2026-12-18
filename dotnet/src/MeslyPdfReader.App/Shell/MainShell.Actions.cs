using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using MeslyPdfReader.App.Dialogs;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Core;
using MeslyPdfReader.Ocr;
using MeslyPdfReader.Pdf;
using MeslyPdfReader.Scan;

namespace MeslyPdfReader.App.Shell;

public sealed partial class MainShell
{
    // ─────────────── Tarama ───────────────

    /// <summary>Profilin aygıtını bulur; kayıtlı aygıt yoksa tek aygıt seçilir, birden çoksa profil penceresi açılır.</summary>
    private async Task<(ScanProfile Profile, string DeviceId)?> ResolveDeviceAsync(ScanProfile profile)
    {
        var devices = await WiaScanner.ListAsync();
        if (devices.Count == 0)
            throw new ScanException(ScanErrorKind.NoDevice, "Bilgisayara bağlı tarayıcı bulunamadı. Tarayıcının açık ve bağlı olduğundan, sürücüsünün kurulu olduğundan emin olun.");
        var dev = devices.FirstOrDefault(d => d.Id == profile.DeviceId) ?? devices.FirstOrDefault(d => d.Name == profile.DeviceName);
        if (dev is null && devices.Count == 1)
        {
            dev = devices[0];
            profile = profile with { DeviceId = dev.Id, DeviceName = dev.ToString() };
            try { Ws.Profiles.Upsert(profile, profile.Name); } catch (ArgumentException) { }
        }
        if (dev is null)
        {
            var edited = ProfileDialog.Show(this, Ws.Profiles, profile, isNew: false, devices);
            if (edited is null) return null;
            profile = edited;
            dev = devices.FirstOrDefault(d => d.Id == profile.DeviceId);
            if (dev is null) return null;
        }
        return (profile, dev.Id);
    }

    public async Task ScanAsync(ScanProfile profile, bool autoSave = true)
    {
        var ids = await ScanOnceAsync(profile);
        if (ids is null || ids.Count == 0) return;
        await AfterScanAsync(profile, ids, autoSave);
    }

    /// <summary>Bir tarama işlemi: sayfalar geldikçe işlenip listeye eklenir. Eklenen sayfa kimlikleri döner.</summary>
    private async Task<IReadOnlyList<Guid>?> ScanOnceAsync(ScanProfile profile)
    {
        if (profile.UseDriverDialog)
        {
            var page = await WiaScanner.AcquireWithDriverDialogAsync();
            if (page is null) return null;
            var added = await Ws.AddScannedAsync(page, profile with { ExcludeBlank = false }, CancellationToken.None);
            return added is null ? Array.Empty<Guid>() : new[] { added.Id };
        }
        var resolved = await ResolveDeviceAsync(profile);
        if (resolved is null) return null;
        (profile, var deviceId) = resolved.Value;
        // Tarama sırasında sayfalar yalnızca diske yazılır (işlemci tarayıcıyla yarışmaz); dik çevirme, eğiklik,
        // boş sayfa ve benzeri işlemler ve metin tanıma tarama bütünüyle bittikten sonra yapılır.
        var spoolDir = Path.Combine(Path.GetTempPath(), "MEBBPdfReader", "spool", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(spoolDir);
        var spooled = new List<(string File, ScannedFormat Format, int Dpi, int Turns)>();
        int received = 0, blank = 0;
        ScanException? stoppedBy = null;
        var ids = new List<Guid>();
        try
        {
            await RunAsync($"Taranıyor · {profile.Name}", async (progress, status, ct) =>
            {
                var settings = profile.ToSettings();
                var result = await WiaScanner.RunStaAsync(() => ScanJob.Run(new WiaScanner(), deviceId, settings, scanned =>
                {
                    int n = Interlocked.Increment(ref received);
                    var file = Path.Combine(spoolDir, $"{n:D5}.bin");
                    File.WriteAllBytes(file, scanned.Data);
                    lock (spooled) spooled.Add((file, scanned.Format, scanned.Dpi, scanned.QuarterTurns));
                    status.Report($"{n}. sayfa alındı");
                }, ct));
                stoppedBy = result.StoppedBy;
                return 0;
            });
            if (spooled.Count > 0)
            {
                // İptal yalnız taramayı durdurur: taranmış sayfalar kaybolmasın diye işleme iptal edilmez.
                await RunAsync("Sayfalar hazırlanıyor", async (progress, status, ct) =>
                {
                    for (int i = 0; i < spooled.Count; i++)
                    {
                        var (file, fmt, dpi, turns) = spooled[i];
                        status.Report($"{i + 1} / {spooled.Count}. sayfa");
                        var page = new ScannedPage { Data = await File.ReadAllBytesAsync(file), Format = fmt, Dpi = dpi, QuarterTurns = turns };
                        var added = await Ws.AddScannedAsync(page, profile, CancellationToken.None);
                        if (added is null) blank++; else ids.Add(added.Id);
                        try { File.Delete(file); } catch { }
                        progress.Report((i + 1) / (double)spooled.Count);
                    }
                    return 0;
                }, cancellable: false);
            }
        }
        finally { try { Directory.Delete(spoolDir, true); } catch { } }
        if (stoppedBy is { Kind: not ScanErrorKind.Cancelled } err)
            MessageDialog.Show("Tarama yarıda kaldı", $"{err.Message}\n\nO ana kadar taranan {received} sayfa listeye eklendi.", MessageKind.Warning);
        _notice.Text = received == 0 ? "Sayfa alınmadı." : $"{received} sayfa tarandı" + (blank > 0 ? $", {blank} boş sayfa atlandı." : ".");
        return ids;
    }

    private async Task AfterScanAsync(ScanProfile profile, IReadOnlyList<Guid> ids, bool autoSave)
    {
        if (profile.Ocr && ids.Count > 0)
        {
            var idx = Ws.Pages.Select((p, i) => (p, i)).Where(x => ids.Contains(x.p.Id)).Select(x => x.i).ToList();
            try { await Ws.RecognizeAsync(idx, onlyMissing: true); }
            catch (OcrException ex) { MessageDialog.Show("Metin tanınamadı", ex.Message + "\n\nSayfalar listede; metni daha sonra “Metni tanı” ile tanıtabilirsiniz.", MessageKind.Warning); }
        }
        if (autoSave && profile.AutoSave) await Ws.AutoSaveAsync(profile, ids);
    }

    private async Task BatchScanAsync()
    {
        var o = BatchScanDialog.Show(this, Ws);
        if (o is null) return;
        var all = new List<Guid>();
        var rounds = new List<IReadOnlyList<Guid>>();
        for (int round = 1; round <= o.Count; round++)
        {
            if (round > 1)
            {
                if (o.Mode == BatchMode.Prompt)
                {
                    if (!MessageDialog.Confirm("Toplu tarama", $"{round - 1}. tarama bitti. Sonraki kâğıtları yerleştirip “Devam” deyin.", "Devam", "Bitir", MessageKind.Info)) break;
                }
                else if (o.Mode == BatchMode.Delay)
                {
                    await RunAsync($"Sonraki tarama {o.DelaySeconds} sn sonra", async (pr, st, ct) =>
                    {
                        for (int s = o.DelaySeconds; s > 0; s--) { st.Report($"{round}. tarama için kâğıtları yerleştirin · {s} sn"); pr.Report(1 - s / (double)o.DelaySeconds); await Task.Delay(1000, ct); }
                        return 0;
                    });
                }
            }
            var ids = await ScanOnceAsync(o.Profile);
            if (ids is null) break;
            rounds.Add(ids);
            all.AddRange(ids);
            if (o.Mode == BatchMode.Single) break;
        }
        // Metin tanıma bütün taramalar bittikten sonra, hepsi için bir kez.
        await AfterScanAsync(o.Profile, all, autoSave: false);
        if (o.Output == BatchOutput.FilePerScan) foreach (var ids in rounds.Where(r => r.Count > 0)) await SaveBatchAsync(o, ids);
        else if (o.Output == BatchOutput.SingleFile && all.Count > 0) await SaveBatchAsync(o, all);
    }

    private async Task SaveBatchAsync(BatchOptions o, IReadOnlyList<Guid> ids)
    {
        var pages = Ws.Pages.Where(p => ids.Contains(p.Id)).ToList();
        var path = FileNamer.NextFree(o.Path, DateTime.Now);
        if (Importer.IsPdf(path)) await Ws.SavePdfAsync(pages, path, Ws.DefaultPdfOptions);
        else await Ws.SaveImagesAsync(pages, path);
        var set = ids.ToHashSet();
        Ws.Session.Apply(l => l.RemoveAll(p => set.Contains(p.Id)));
    }

    // ─────────────── İçe aktarma ───────────────

    private Task ImportDialogAsync()
    {
        var files = FileDialogs.OpenFiles("Desteklenen dosyalar|*.pdf;*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp|" + FileDialogs.PdfFilter + "|" + FileDialogs.ImageFilter, true, "Dosya ekle");
        return files.Length == 0 ? Task.CompletedTask : ImportAsync(files, null);
    }

    public async Task ImportAsync(IReadOnlyList<string> files, int? at)
    {
        int before = Ws.Pages.Count;
        await Ws.ImportAsync(files, f => PasswordDialog.Ask(Path.GetFileName(f), false));
        if (at is { } i && i < before && Ws.Pages.Count > before)
        {
            // Bırakılan yere taşı.
            var added = Ws.Pages.Skip(before).Select(p => p.Id).ToList();
            Ws.Select(added);
            Ws.MoveTo(i);
        }
    }

    // ─────────────── Kaydetme ───────────────

    private IReadOnlyList<PageState> Target(bool all) => all || Ws.Selection.Count == 0 ? Ws.Pages : Ws.SelectedPages;

    private string SuggestedName(string ext) => $"Tarama {DateTime.Now:yyyy-MM-dd HH.mm}{ext}";

    private string? InitialFolder => Ws.Settings.DefaultSaveFolder is { } d && Directory.Exists(d) ? d : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    private async Task SavePdfAsync(bool all, bool withSettings = false)
    {
        var pages = Target(all);
        if (pages.Count == 0) { _notice.Text = "Kaydedilecek sayfa yok."; return; }
        var o = Ws.DefaultPdfOptions;
        if (withSettings)
        {
            var edited = PdfSettingsDialog.Show(this, o, Ws.Settings);
            if (edited is null) return;
            o = edited;
        }
        int unreviewed = pages.Count(p => p.Ocr is not null && !p.OcrChecked && OcrText.SuspiciousCount(p.Ocr) > 0);
        var path = FileDialogs.SaveFile(SuggestedName(".pdf"), FileDialogs.PdfFilter, InitialFolder, "PDF olarak kaydet");
        if (path is null) return;
        Ws.Settings.DefaultSaveFolder = Path.GetDirectoryName(path);
        var files = await Ws.SavePdfAsync(pages, path, o);
        if (unreviewed > 0) _notice.Text += $"  ·  {unreviewed} sayfada kontrol edilmemiş şüpheli sözcük var.";
        if (Ws.Settings.OpenAfterSave && files.Count > 0) OpenFile(files[0]);
    }

    private async Task SaveImagesAsync()
    {
        var pages = Target(all: Ws.Selection.Count == 0);
        if (pages.Count == 0) return;
        var path = FileDialogs.SaveFile(SuggestedName(".jpg"), "JPEG (*.jpg)|*.jpg|PNG (*.png)|*.png|TIFF, çok sayfalı (*.tif)|*.tif|BMP (*.bmp)|*.bmp", InitialFolder, "Görüntü olarak kaydet");
        if (path is null) return;
        Ws.Settings.DefaultSaveFolder = Path.GetDirectoryName(path);
        await Ws.SaveImagesAsync(pages, path);
    }

    private void SaveText()
    {
        var pages = Target(all: Ws.Selection.Count == 0);
        if (pages.All(p => p.Ocr is null)) { MessageDialog.Show("Metin yok", "Bu sayfaların metni henüz tanınmadı. Önce “Metni tanı” deyin.", MessageKind.Info); return; }
        var path = FileDialogs.SaveFile(SuggestedName(".txt"), "Metin (*.txt)|*.txt", InitialFolder, "Metni kaydet");
        if (path is null) return;
        Exporter.SaveText(pages, path);
        _notice.Text = $"Kaydedildi: {path}";
    }

    private async Task EmailAsync()
    {
        var pages = Target(all: Ws.Selection.Count == 0);
        if (pages.Count == 0) return;
        var path = await Ws.TempPdfAsync(pages, SuggestedName(".pdf"));
        var err = await Task.Run(() => Mapi.Compose(new WindowInteropHelper(this).Handle, Path.GetFileNameWithoutExtension(path), new[] { path }));
        if (err is not null) MessageDialog.Show("E-posta açılamadı", err + $"\n\nPDF burada hazır: {path}", MessageKind.Warning);
    }

    private async Task PrintAsync()
    {
        var pages = Target(all: Ws.Selection.Count == 0);
        if (pages.Count == 0) return;
        var dlg = new PrintDialog { UserPageRangeEnabled = false };
        if (dlg.ShowDialog() != true) return;
        var path = await Ws.TempPdfAsync(pages, "yazdir.pdf");
        using var doc = await PdfDocument.OpenAsync(path);
        var o = new PrintOptions
        {
            Pages = Enumerable.Range(0, doc.PageCount).ToList(),
            Paper = new Size(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight),
            Margins = new Thickness(0),
        };
        await RunAsync("Yazdırılıyor", (p, s, ct) => { dlg.PrintDocument(new PdfPaginator(doc, o), "MEBB Pdf Reader"); return Task.FromResult(0); }, cancellable: false);
        _notice.Text = $"{pages.Count} sayfa yazıcıya gönderildi.";
    }

    private void ClearAll()
    {
        if (Ws.Pages.Count == 0) return;
        if (!MessageDialog.Confirm("Tümünü temizle", $"{Ws.Pages.Count} sayfanın hepsi listeden silinecek. Bu işlem geri alınamaz.", "Temizle", "Vazgeç")) return;
        Ws.ClearAll();
    }

    private static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Dosya açılamadı: " + ex.Message); }
    }

    // ─────────────── Pencereler ───────────────

    private void OpenViewer(int index)
    {
        if (index < 0 || index >= Ws.Pages.Count) return;
        new PageViewer(Ws, index, this) { Owner = this }.ShowDialog();
    }

    public void OpenOcrEditor(int? index = null)
    {
        int i = index ?? (Ws.SelectedIndices is { Count: > 0 } s ? s[0] : Ws.Pages.FindIndex(p => p.Ocr is not null));
        if (i < 0 || i >= Ws.Pages.Count) { _notice.Text = "Önce bir sayfa seçin."; return; }
        if (Ws.Pages[i].Ocr is null)
        {
            if (!MessageDialog.Confirm("Metin tanınmadı", "Bu sayfanın metni henüz tanınmadı. Şimdi tanınsın mı?", "Metni tanı", "Vazgeç", MessageKind.Info)) return;
            _ = Guard(async () => { await Ws.RecognizeAsync(new[] { i }); OpenOcrEditor(i); });
            return;
        }
        new OcrEditor(Ws, i) { Owner = this }.ShowDialog();
    }

    private void OpenCrop()
    {
        var idx = Ws.SelectedIndices;
        int i = idx.Count > 0 ? idx[0] : 0;
        if (Ws.Pages.Count == 0) return;
        CropDialog.Show(this, Ws, i, idx.Count > 1 ? idx : new[] { i });
    }

    private void OpenAdjust(AdjustKind kind)
    {
        if (Ws.Pages.Count == 0) return;
        AdjustDialog.Show(this, Ws, kind, Ws.TargetIndices);
    }

    private void OpenCompress()
    {
        if (Ws.Pages.Count == 0) return;
        CompressDialog.Show(this, Ws, Ws.TargetIndices);
    }

    private void OpenDuplex()
    {
        if (Ws.Pages.Count < 2) { _notice.Text = "Elle çift taraf için en az iki sayfa gerekir."; return; }
        DuplexDialog.Show(this, Ws);
    }

    private void OpenSettings()
    {
        SettingsDialog.Show(this, Ws.Settings, _theme);
        _grid.SetThumbSize(Ws.Settings.ThumbnailSize);
        RefreshSide();
    }

    private void EditProfile(ScanProfile? p)
    {
        _ = Guard(async () =>
        {
            IReadOnlyList<ScannerInfo> devices;
            try { devices = await WiaScanner.ListAsync(); } catch (ScanException) { devices = Array.Empty<ScannerInfo>(); }
            ProfileDialog.Show(this, Ws.Profiles, p ?? new ScanProfile { Name = Ws.Profiles.UniqueName("Yeni profil") }, p is null, devices);
            RefreshSide();
        });
    }

    private void ManageProfiles()
    {
        ProfilesDialog.Show(this, Ws.Profiles, EditProfile, p => _ = Guard(() => ScanAsync(p)));
        RefreshSide();
    }
}
