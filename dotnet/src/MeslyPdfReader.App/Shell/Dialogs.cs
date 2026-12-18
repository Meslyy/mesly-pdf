using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MeslyPdfReader.App.Dialogs;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Core;
using MeslyPdfReader.Data;
using MeslyPdfReader.Scan;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace MeslyPdfReader.App.Shell;

/// <summary>Tarama profili: solda tarama ayarları, sağda taramadan sonra otomatik işlemler.</summary>
public sealed class ProfileDialog : DialogBase
{
    private ScanProfile _p;
    private readonly ProfileStore _store;
    private readonly string? _oldName;
    private readonly TextBlock _err = Error();

    private ProfileDialog(Window owner, ProfileStore store, ScanProfile p, bool isNew, IReadOnlyList<ScannerInfo> devices) : base("Tarama profili", 820)
    {
        Owner = owner; _store = store; _p = p; _oldName = isNew ? null : p.Name;
        var name = Ui.Input(p.Name);
        var dev = new ComboBox { Height = Ui.ButtonHeight, IsEditable = false };
        foreach (var d in devices) dev.Items.Add(d);
        dev.SelectedItem = devices.FirstOrDefault(d => d.Id == p.DeviceId) ?? (devices.Count == 1 ? devices[0] : null);
        var devHint = Hint(devices.Count == 0 ? "Bağlı tarayıcı bulunamadı. Tarayıcıyı bağlayıp pencereyi yeniden açın." : "Windows (WIA) sürücüsü kullanılır.");
        var source = Ui.Segmented(new[] { "Cam", "Besleyici", "Çift taraf" }, (int)p.Source);
        var color = Ui.Segmented(new[] { "Renkli", "Gri", "Siyah-beyaz" }, (int)p.Color);
        int[] dpis = { 150, 200, 300, 400, 600 };
        var dpi = Ui.Segmented(dpis.Select(d => d == 600 ? "600 (en iyi)" : d.ToString()).ToList(), Array.IndexOf(dpis, p.Dpi) is var k && k >= 0 ? k : 4);
        string[] papers = { "A4", "A5", "A3", "Letter", "Legal", "Tüm alan" };
        var paper = Ui.Segmented(papers, Math.Max(0, Array.IndexOf(papers, p.Paper ?? "Tüm alan")));
        var (bView, bSl) = Ui.Slider("Parlaklık", -100, 100, p.Brightness, v => v.ToString("+0;-0;0", CultureInfo.InvariantCulture));
        var (cView, cSl) = Ui.Slider("Kontrast", -100, 100, p.Contrast, v => v.ToString("+0;-0;0", CultureInfo.InvariantCulture));

        var (blankRow, blank) = Ui.SwitchRow("Boş sayfaları at", "Çift taraflı taramada boş arka yüzler listeye eklenmez", p.ExcludeBlank);
        var (rotRow, rot) = Ui.SwitchRow("Sayfayı dik çevir", "Yan ya da ters taranan sayfalar otomatik düzelir", p.AutoRotate);
        var (deskRow, desk) = Ui.SwitchRow("Eğikliği düzelt", "Yamuk taranan sayfaları düzler", p.Deskew);
        var (cropRow, crop) = Ui.SwitchRow("Kenarları kırp", "Kâğıt dışındaki tarayıcı zeminini keser", p.AutoCrop);
        var (docRow, doc) = Ui.SwitchRow("Belge düzeltme", "Gölgeyi ve kirli zemini temizler", p.DocumentCorrection);
        var (ocrRow, ocr) = Ui.SwitchRow("Metni tanı (OCR)", "Türkçe + İngilizce; aranabilir PDF", p.Ocr);
        var (autoRow, auto) = Ui.SwitchRow("Otomatik kaydet", "Tarama bitince dosyaya kaydeder", p.AutoSave);
        var path = Ui.Input(p.AutoSavePath);
        path.FontFamily = new System.Windows.Media.FontFamily("Consolas");
        var pathRow = new DockPanel();
        var browse = Ui.Secondary("Seç…", () =>
        {
            var f = FileDialogs.SaveFile(Path.GetFileName(path.Text), "PDF (*.pdf)|*.pdf|JPEG (*.jpg)|*.jpg|PNG (*.png)|*.png|TIFF (*.tif)|*.tif", Path.GetDirectoryName(path.Text), "Otomatik kayıt yeri");
            if (f is not null) path.Text = f;
        });
        DockPanel.SetDock(browse, Dock.Right); browse.Margin = new Thickness(8, 0, 0, 0);
        pathRow.Children.Add(browse); pathRow.Children.Add(path);
        var example = Hint("");
        void Ex() => example.Text = "Örnek: " + Path.GetFileName(FileNamer.Expand(path.Text, DateTime.Now, 1)) + "   ·   " + string.Join("  ", FileNamer.Tokens.Select(t => $"{t.Token} {t.Meaning}"));
        path.TextChanged += (_, _) => Ex(); Ex();
        var (clearRow, clear) = Ui.SwitchRow("Kaydettikten sonra listeden kaldır", "Sayfalar dosyaya yazılınca ekrandan temizlenir", p.ClearAfterAutoSave);
        void Paint() => pathRow.IsEnabled = clearRow.IsEnabled = auto.IsChecked == true;
        auto.Checked += (_, _) => Paint(); auto.Unchecked += (_, _) => Paint(); Paint();

        var left = Ui.Col(14, Ui.Field("Profil adı", name), Ui.Field("Tarayıcı", Ui.Col(4, dev, devHint)), Ui.Field("Kaynak", source.View), Ui.Field("Renk", color.View),
            Ui.Field("Çözünürlük", dpi.View), Ui.Field("Kâğıt", paper.View), bView, cView);
        var right = Ui.Col(2, Ui.Text("Taramadan sonra otomatik", 13, FontWeights.SemiBold), blankRow, rotRow, deskRow, cropRow, docRow, ocrRow, new Border { Height = 10 }, autoRow, pathRow, example, clearRow, _err);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(left); Grid.SetColumn(right, 2); grid.Children.Add(right);
        Body = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 640 };
        AddOkCancel("Kaydet", () =>
        {
            var d = dev.SelectedItem as ScannerInfo;
            _p = _p with
            {
                Name = name.Text.Trim(), DeviceId = d?.Id ?? _p.DeviceId, DeviceName = d?.ToString() ?? _p.DeviceName,
                Source = (ScanSource)source.Get(), Color = (ScanColorMode)color.Get(), Dpi = dpis[dpi.Get()], Paper = papers[paper.Get()],
                Brightness = (int)bSl.Value, Contrast = (int)cSl.Value,
                ExcludeBlank = blank.IsChecked == true, AutoRotate = rot.IsChecked == true, Deskew = desk.IsChecked == true, AutoCrop = crop.IsChecked == true, DocumentCorrection = doc.IsChecked == true, Ocr = ocr.IsChecked == true,
                AutoSave = auto.IsChecked == true, AutoSavePath = path.Text.Trim(), ClearAfterAutoSave = clear.IsChecked == true,
            };
            if (_p.AutoSave && (string.IsNullOrWhiteSpace(_p.AutoSavePath) || !Path.IsPathRooted(_p.AutoSavePath))) { ShowError(_err, "Otomatik kayıt için tam bir dosya yolu girin (ör. C:\\Taramalar\\$(nnnn).pdf)."); return false; }
            try { _store.Upsert(_p, _oldName); return true; }
            catch (ArgumentException ex) { ShowError(_err, ex.Message); return false; }
        });
    }

    public static ScanProfile? Show(Window owner, ProfileStore store, ScanProfile p, bool isNew, IReadOnlyList<ScannerInfo> devices)
    {
        var d = new ProfileDialog(owner, store, p, isNew, devices);
        return d.ShowDialog() == true ? d._p : null;
    }
}

/// <summary>Profil listesi: yeni, düzenle, kopyala, sil, varsayılan yap, sırala.</summary>
public sealed class ProfilesDialog : DialogBase
{
    private readonly ProfileStore _store;
    private readonly System.Windows.Controls.ListBox _list = new() { Height = 300 };

    private ProfilesDialog(Window owner, ProfileStore store, Action<ScanProfile?> edit, Action<ScanProfile> scan) : base("Profilleri yönet", 560)
    {
        Owner = owner; _store = store;
        Fill();
        ScanProfile? Sel() => _list.SelectedItem is ListBoxItem { Tag: ScanProfile p } ? p : null;
        var buttons = Ui.Col(6,
            Ui.Secondary("Yeni…", () => { edit(null); Fill(); }),
            Ui.Secondary("Düzenle…", () => { if (Sel() is { } p) { edit(p); Fill(); } }),
            Ui.Secondary("Kopyala", () => { if (Sel() is { } p) { _store.Upsert(p with { Name = _store.UniqueName(p.Name) }); Fill(); } }),
            Ui.Secondary("Varsayılan yap", () => { if (Sel() is { } p) { _store.SetDefault(p.Name); Fill(); } }),
            Ui.Secondary("Yukarı", () => { if (Sel() is { } p) { _store.Move(p.Name, -1); Fill(p.Name); } }),
            Ui.Secondary("Aşağı", () => { if (Sel() is { } p) { _store.Move(p.Name, 1); Fill(p.Name); } }),
            Ui.Danger("Sil", () => { if (Sel() is { } p && MessageDialog.Confirm("Profili sil", $"“{p.Name}” profili silinsin mi?", "Sil", "Vazgeç")) { _store.Delete(p.Name); Fill(); } }));
        foreach (var b in buttons.Children.OfType<FrameworkElement>()) b.HorizontalAlignment = HorizontalAlignment.Stretch;
        _list.MouseDoubleClick += (_, _) => { if (Sel() is { } p) { DialogResult = true; scan(p); } };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.Children.Add(_list); buttons.Margin = new Thickness(12, 0, 0, 0); Grid.SetColumn(buttons, 1); g.Children.Add(buttons);
        Body = Ui.Col(8, g, Hint("Çift tıklayınca o profille tarar."));
        AddButton("Kapat", () => DialogResult = true, primary: true, isCancel: true);
    }

    private void Fill(string? select = null)
    {
        var def = _store.Default.Name;
        _list.Items.Clear();
        foreach (var p in _store.All)
        {
            var t = Ui.Col(2, Ui.Text(p.Name + (p.Name == def ? "  (varsayılan)" : ""), 13, p.Name == def ? FontWeights.SemiBold : FontWeights.Normal), Ui.Muted($"{p.Summary}{(p.DeviceName is { } d ? " · " + d : "")}"));
            var item = new ListBoxItem { Content = t, Tag = p, Padding = new Thickness(8, 6, 8, 6) };
            _list.Items.Add(item);
            if (p.Name == select) _list.SelectedItem = item;
        }
    }

    public static void Show(Window owner, ProfileStore store, Action<ScanProfile?> edit, Action<ScanProfile> scan) => new ProfilesDialog(owner, store, edit, scan).ShowDialog();
}

public enum BatchMode { Single, Prompt, Delay }
public enum BatchOutput { Load, SingleFile, FilePerScan }
public sealed record BatchOptions(ScanProfile Profile, BatchMode Mode, int Count, int DelaySeconds, BatchOutput Output, string Path);

/// <summary>Toplu tarama: birden çok tarama işlemi (istemle ya da süreyle) ve çıktı şekli.</summary>
public sealed class BatchScanDialog : DialogBase
{
    private BatchOptions? _result;

    private sealed record Stored(string? Profile, int Mode, int Count, int Delay, int Output, string? Path);

    private BatchScanDialog(Window owner, Workspace ws) : base("Toplu tarama", 560)
    {
        Owner = owner;
        Stored st;
        try { st = ws.Settings.BatchJson is { } j ? JsonSerializer.Deserialize<Stored>(j) ?? new(null, 1, 5, 10, 0, null) : new(null, 1, 5, 10, 0, null); }
        catch (JsonException) { st = new(null, 1, 5, 10, 0, null); }
        var profiles = ws.Profiles.All;
        var prof = new ComboBox { Height = Ui.ButtonHeight };
        foreach (var p in profiles) prof.Items.Add(p.Name);
        prof.SelectedItem = profiles.Any(p => p.Name == st.Profile) ? st.Profile : ws.Profiles.Default.Name;
        var mode = Ui.Segmented(new[] { "Tek tarama", "Her taramada sor", "Süreyle" }, st.Mode);
        var count = Ui.Input(st.Count.ToString(CultureInfo.InvariantCulture)); count.Width = 90;
        var delay = Ui.Input(st.Delay.ToString(CultureInfo.InvariantCulture)); delay.Width = 90;
        var counts = Ui.Row(16, Ui.Field("Tarama sayısı", count), Ui.Field("Aradaki süre (sn)", delay));
        var output = Ui.Segmented(new[] { "Listeye yükle", "Tek dosya", "Her tarama ayrı dosya" }, st.Output);
        var path = Ui.Input(st.Path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Taramalar", "Toplu_$(YYYY)-$(MM)-$(DD)_$(nnnn).pdf"));
        path.FontFamily = new System.Windows.Media.FontFamily("Consolas");
        var pathField = Ui.Field("Dosya yolu", Ui.Col(4, path, Hint("Yer tutucular: $(YYYY) $(MM) $(DD) $(hh) $(mm) $(nnnn). Uzantı .pdf, .jpg, .png ya da .tif olabilir.")));
        var err = Error();
        void Paint() { counts.IsEnabled = mode.Get() != 0; delay.IsEnabled = mode.Get() == 2; pathField.IsEnabled = output.Get() != 0; }
        mode = Ui.Segmented(new[] { "Tek tarama", "Her taramada sor", "Süreyle" }, st.Mode, _ => Paint());
        output = Ui.Segmented(new[] { "Listeye yükle", "Tek dosya", "Her tarama ayrı dosya" }, st.Output, _ => Paint());
        Paint();
        Body = Ui.Col(14, Ui.Field("Profil", prof), Ui.Field("Tarama", mode.View), counts, Ui.Field("Çıktı", output.View), pathField, err);
        AddOkCancel("Başlat", () =>
        {
            if (!int.TryParse(count.Text, out var n) || n < 1 || n > 500) { ShowError(err, "Tarama sayısı 1 ile 500 arasında olmalı."); return false; }
            if (!int.TryParse(delay.Text, out var sec) || sec < 1 || sec > 600) { ShowError(err, "Süre 1 ile 600 saniye arasında olmalı."); return false; }
            if (output.Get() != 0 && !Path.IsPathRooted(path.Text.Trim())) { ShowError(err, "Tam bir dosya yolu girin."); return false; }
            var profile = profiles.First(p => p.Name == (string?)prof.SelectedItem);
            _result = new BatchOptions(profile, (BatchMode)mode.Get(), mode.Get() == 0 ? 1 : n, sec, (BatchOutput)output.Get(), path.Text.Trim());
            ws.Settings.BatchJson = JsonSerializer.Serialize(new Stored(profile.Name, mode.Get(), n, sec, output.Get(), path.Text.Trim()));
            return true;
        });
    }

    public static BatchOptions? Show(Window owner, Workspace ws) { var d = new BatchScanDialog(owner, ws); return d.ShowDialog() == true ? d._result : null; }
}

/// <summary>PDF üst verisi, parola ve izinler, tek sayfalı dosyalar.</summary>
public sealed class PdfSettingsDialog : DialogBase
{
    private PdfExportOptions? _result;

    private PdfSettingsDialog(Window owner, PdfExportOptions o, AppSettings settings) : base("PDF ayarları", 640)
    {
        Owner = owner;
        var title = Ui.Input(o.Title ?? ""); var author = Ui.Input(o.Author ?? ""); var subject = Ui.Input(o.Subject ?? ""); var keywords = Ui.Input(o.Keywords ?? "");
        var userPw = new Wpf.Ui.Controls.PasswordBox { Height = Ui.ButtonHeight }; var ownerPw = new Wpf.Ui.Controls.PasswordBox { Height = Ui.ButtonHeight };
        var print = new CheckBox { Content = "Yazdırmaya izin ver", IsChecked = o.AllowPrint };
        var copy = new CheckBox { Content = "Metin kopyalamaya izin ver", IsChecked = o.AllowCopy };
        var modify = new CheckBox { Content = "Değiştirmeye izin ver", IsChecked = o.AllowModify };
        var (singleRow, single) = Ui.SwitchRow("Her sayfa ayrı PDF", "ad_0001.pdf, ad_0002.pdf… olarak kaydeder", o.SinglePagePerFile);
        var (textRow, text) = Ui.SwitchRow("Aranabilir metni ekle", "Tanınan ve düzeltilen metin görünmez katman olarak eklenir", o.IncludeText);
        var (pdfaRow, pdfa) = Ui.SwitchRow("Arşiv biçimi (PDF/A-2b)", "Uzun süreli saklama için; resmî kurumların istediği biçim. Parola ve izinlerle birlikte kullanılamaz.", o.PdfA);
        var (rememberRow, remember) = Ui.SwitchRow("Bu ayarları hatırla", "Yazar, tek sayfa, metin ve PDF/A seçenekleri sonraki kayıtlarda da kullanılır (parolalar saklanmaz)", false);
        var err = Error();
        var meta = new Grid();
        meta.ColumnDefinitions.Add(new ColumnDefinition()); meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); meta.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Ui.Col(12, Ui.Field("Başlık", title), Ui.Field("Konu", subject));
        var r = Ui.Col(12, Ui.Field("Yazar", author), Ui.Field("Anahtar sözcükler", keywords));
        meta.Children.Add(l); Grid.SetColumn(r, 2); meta.Children.Add(r);
        var sec = new Grid();
        sec.ColumnDefinitions.Add(new ColumnDefinition()); sec.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); sec.ColumnDefinitions.Add(new ColumnDefinition());
        var sl = Ui.Field("Açma parolası", Ui.Col(4, userPw, Hint("Boş bırakılırsa parola sorulmaz.")));
        var sr = Ui.Field("İzin parolası", Ui.Col(4, ownerPw, Hint("İzinleri değiştirmek için gerekir.")));
        sec.Children.Add(sl); Grid.SetColumn(sr, 2); sec.Children.Add(sr);
        var perms = Ui.Row(16, print, copy, modify);
        var pdfaNote = Hint("PDF/A açıkken parola ve izinler kullanılmaz.");
        void SyncPdfA()
        {
            bool on = pdfa.IsChecked == true;
            sec.IsEnabled = perms.IsEnabled = !on;
            pdfaNote.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        pdfa.Checked += (_, _) => SyncPdfA(); pdfa.Unchecked += (_, _) => SyncPdfA();
        SyncPdfA();
        Body = Ui.Col(12, Ui.Caps("Belge bilgileri"), meta, Ui.Separator(false), Ui.Caps("Güvenlik"), sec, perms, pdfaNote, Ui.Separator(false), pdfaRow, singleRow, textRow, rememberRow, err);
        AddOkCancel("Kaydet…", () =>
        {
            bool archive = pdfa.IsChecked == true;
            bool restricted = !archive && (print.IsChecked != true || copy.IsChecked != true || modify.IsChecked != true);
            if (restricted && string.IsNullOrEmpty(userPw.Password) && string.IsNullOrEmpty(ownerPw.Password))
            { ShowError(err, "İzin kısıtları için bir izin parolası girin; yoksa kısıtlar uygulanamaz."); return false; }
            _result = new PdfExportOptions
            {
                Title = title.Text.Trim(), Author = author.Text.Trim(), Subject = subject.Text.Trim(), Keywords = keywords.Text.Trim(),
                UserPassword = archive ? null : userPw.Password, OwnerPassword = archive ? null : ownerPw.Password,
                AllowPrint = archive || print.IsChecked == true, AllowCopy = archive || copy.IsChecked == true, AllowModify = archive || modify.IsChecked == true,
                SinglePagePerFile = single.IsChecked == true, IncludeText = text.IsChecked == true, PdfA = archive,
            };
            if (remember.IsChecked == true) { settings.PdfAuthor = _result.Author; settings.PdfSinglePage = _result.SinglePagePerFile; settings.PdfIncludeText = _result.IncludeText; settings.PdfArchive = _result.PdfA; }
            return true;
        });
    }

    public static PdfExportOptions? Show(Window owner, PdfExportOptions o, AppSettings s) { var d = new PdfSettingsDialog(owner, o, s); return d.ShowDialog() == true ? d._result : null; }
}

/// <summary>Elle çift taraf: önce tüm ön yüzler, kâğıt çevrilip tüm arka yüzler tarandı; sırayı birleştir.</summary>
public sealed class DuplexDialog : DialogBase
{
    private DuplexDialog(Window owner, Workspace ws) : base("Elle çift taraf", 520)
    {
        Owner = owner;
        int total = ws.Pages.Count;
        var fronts = Ui.Input(((total + 1) / 2).ToString(CultureInfo.InvariantCulture)); fronts.Width = 90;
        var (revRow, rev) = Ui.SwitchRow("Arka yüzler ters sırada", "Kâğıt destesi çevrilip tarandıysa açık bırakın (en yaygın durum)", true);
        var preview = Hint("");
        void Paint()
        {
            if (!int.TryParse(fronts.Text, out var f) || f < 1 || f >= total) { preview.Text = $"Ön yüz sayısı 1 ile {total - 1} arasında olmalı."; return; }
            var order = PageMoves.Interleave(System.Collections.Immutable.ImmutableList.CreateRange(Enumerable.Range(1, total)), f, rev.IsChecked == true);
            preview.Text = "Yeni sıra: " + string.Join(", ", order.Take(12)) + (total > 12 ? " …" : "");
        }
        fronts.TextChanged += (_, _) => Paint(); rev.Checked += (_, _) => Paint(); rev.Unchecked += (_, _) => Paint(); Paint();
        Body = Ui.Col(14, Paragraph($"Listede {total} sayfa var. İlk sayfalar ön yüzler, kalanlar arka yüzler sayılır."), Ui.Field("Ön yüz sayısı", fronts), revRow, preview);
        AddOkCancel("Birleştir", () =>
        {
            if (!int.TryParse(fronts.Text, out var f) || f < 1 || f >= total) return false;
            ws.Interleave(f, rev.IsChecked == true);
            return true;
        });
    }

    public static void Show(Window owner, Workspace ws) => new DuplexDialog(owner, ws).ShowDialog();
}

/// <summary>Sıkıştır: çözünürlük, JPEG kalitesi, gri.</summary>
public sealed class CompressDialog : DialogBase
{
    private CompressDialog(Window owner, Workspace ws, IReadOnlyList<int> indices) : base("Sıkıştır", 520)
    {
        Owner = owner;
        int maxDpi = indices.Max(i => ws.Pages[i].Dpi);
        var (dView, dSl) = Ui.Slider("Çözünürlük", 72, Math.Max(100, maxDpi), Math.Min(maxDpi, 200), v => $"{v:0} dpi");
        var (qView, qSl) = Ui.Slider("JPEG kalitesi", 30, 95, 75, v => $"%{v:0}");
        var (grayRow, gray) = Ui.SwitchRow("Griye çevir", "Renkli sayfaları gri yapar (dosya küçülür)", false);
        Body = Ui.Col(16, Paragraph($"{indices.Count} sayfanın görüntüsü küçültülür. Metin tanıma sonucu düşer; gerekirse yeniden tanıtın."), dView, qView, grayRow);
        AddOkCancel("Sıkıştır", () =>
        {
            int dpi = (int)dSl.Value, q = (int)qSl.Value; bool g = gray.IsChecked == true;
            _ = ws.EditImagesAsync("Sıkıştırılıyor", indices, (img, p) =>
            {
                var o = img;
                if (dpi < p.Dpi) o = ImageEdits.Resize(o, (int)Math.Round(img.Width * dpi / (double)p.Dpi), (int)Math.Round(img.Height * dpi / (double)p.Dpi));
                if (g) o = ImageEdits.Grayscale(o);
                // Kaliteyi uygulamak için JPEG'e kodlayıp geri çöz (sonraki kayıtlar bu boyutta kalır).
                return WpfPageCodec.Instance.Decode(WpfPageCodec.Instance.EncodeJpeg(o, q, Math.Min(dpi, p.Dpi)));
            });
            return true;
        });
    }

    public static void Show(Window owner, Workspace ws, IReadOnlyList<int> indices) => new CompressDialog(owner, ws, indices).ShowDialog();
}

/// <summary>Metin tanıma ayarlarını OCR katmanına uygular (açılışta ve Ayarlar kaydedilince).</summary>
public static class OcrSettings
{
    public static void Apply(AppSettings s)
    {
        MeslyPdfReader.Ocr.OcrService.Preferred = s.OcrEngineMode switch { 1 => MeslyPdfReader.Ocr.OcrBackend.Advanced, 2 => MeslyPdfReader.Ocr.OcrBackend.Standard, _ => MeslyPdfReader.Ocr.OcrBackend.Auto };
        MeslyPdfReader.Ocr.PaddleOcr.Accurate = s.OcrAccurate;
    }
}

/// <summary>Genel ayarlar.</summary>
public sealed class SettingsDialog : DialogBase
{
    private SettingsDialog(Window owner, AppSettings s, ThemeService theme) : base("Ayarlar", 620)
    {
        Owner = owner;
        var themeSeg = Ui.Segmented(new[] { "Sistem", "Açık", "Koyu" }, s.Theme switch { ThemeChoice.Light => 1, ThemeChoice.Dark => 2, _ => 0 });
        string[] langs = { "tur+eng", "tur", "eng" };
        var lang = Ui.Segmented(new[] { "Türkçe + İngilizce", "Türkçe", "İngilizce" }, Math.Max(0, Array.IndexOf(langs, s.OcrLanguages)));
        var engine = Ui.Segmented(new[] { "Otomatik", "Gelişmiş", "Tesseract" }, s.OcrEngineMode);
        var quality = Ui.Segmented(new[] { "En yüksek doğruluk", "Hızlı" }, s.OcrAccurate ? 0 : 1);
        var (keepRow, keep) = Ui.SwitchRow("Oturumu koru", "Program kapanıp açılınca sayfalar geri gelir", s.KeepSession);
        var (numRow, num) = Ui.SwitchRow("Sayfa numaralarını göster", "Küçük resimlerin altında sıra numarası", s.ShowPageNumbers);
        var (clearRow, clear) = Ui.SwitchRow("Kaydettikten sonra temizle", "Tüm sayfalar kaydedilince liste boşaltılır", s.ClearAfterSave);
        var (openRow, open) = Ui.SwitchRow("Kaydettikten sonra aç", "Kaydedilen PDF varsayılan programla açılır", s.OpenAfterSave);
        var (jView, jSl) = Ui.Slider("Görüntü kaydında JPEG kalitesi", 50, 100, s.JpegQuality, v => $"%{v:0}");
        Body = new ScrollViewer
        {
            MaxHeight = 620, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = Ui.Col(14, Ui.Field("Tema", themeSeg.View), Ui.Field("Metin tanıma dili", lang.View),
                Ui.Field("Metin tanıma motoru", Ui.Col(4, engine.View, Hint("Otomatik: PP-OCRv6 ve Tesseract birlikte çalışır. Belgeleriniz bu bilgisayardan çıkmaz."))),
                Ui.Field("Metin tanıma kalitesi", Ui.Col(4, quality.View, Hint("En yüksek doğruluk: PP-OCRv6 medium modeli; bulanık ve soluk taramalarda daha az hata, sayfa başına yaklaşık iki kat süre. Hızlı: PP-OCRv6 small."))),
                Ui.Separator(false), keepRow, numRow, clearRow, openRow, jView),
        };
        AddOkCancel("Kaydet", () =>
        {
            s.Theme = themeSeg.Get() switch { 1 => ThemeChoice.Light, 2 => ThemeChoice.Dark, _ => ThemeChoice.System };
            s.OcrLanguages = langs[lang.Get()]; s.OcrEngineMode = engine.Get(); s.OcrAccurate = quality.Get() == 0;
            OcrSettings.Apply(s);
            s.KeepSession = keep.IsChecked == true; s.ShowPageNumbers = num.IsChecked == true; s.ClearAfterSave = clear.IsChecked == true; s.OpenAfterSave = open.IsChecked == true;
            s.JpegQuality = (int)jSl.Value;
            theme.ApplyFromSettings();
            return true;
        });
        AddButton("Hakkında", () => MessageDialog.Show("MEBB Pdf Reader", $"Sürüm {typeof(SettingsDialog).Assembly.GetName().Version?.ToString(3)}\nTarama, metin tanıma ve aranabilir PDF.\n\nAçık kaynak bileşenlerin lisansları program klasöründeki Licenses klasöründedir.", MessageKind.Info));
    }

    public static void Show(Window owner, AppSettings s, ThemeService theme) => new SettingsDialog(owner, s, theme).ShowDialog();
}
