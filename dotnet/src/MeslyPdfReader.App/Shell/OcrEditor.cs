using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeslyPdfReader.App.Dialogs;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Core;
using MeslyPdfReader.Scan;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;

namespace MeslyPdfReader.App.Shell;

/// <summary>
/// OCR düzeltme: solda sayfa ve sözcük kutuları (şüpheli sarı, düzeltilen yeşil, seçili mavi), sağda seçili sözcüğün
/// sayfadaki görüntüsü, düzeltme kutusu, öneriler ve satır satır tanınan metin. F3 sonraki şüpheli, Enter kabul.
/// Düzeltmeler sayfanın OCR sonucuna yazılır; PDF kaydedilirken görünmez metin katmanı bu metinle oluşur.
/// </summary>
public sealed class OcrEditor : FluentWindow
{
    private readonly Workspace _ws;
    private int _pageIndex;
    private PageState _page = null!;
    private OcrPage _ocr = null!;
    private bool _changed, _checked;
    private int _word = -1;
    private BitmapSource? _bmp;
    private HashSet<string> _vocab = new(StringComparer.CurrentCultureIgnoreCase);

    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Canvas _boxes = new();
    private readonly Grid _paper = new();
    private readonly ScrollViewer _pageScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _pos = Ui.Muted("", 13), _pill = Ui.Text("", 13, null, "MeslyWarnTextBrush"), _conf = Ui.Muted("", 12, wrap: true);
    private readonly Image _wordImage = new() { Stretch = Stretch.Uniform, MaxHeight = 56, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Wpf.Ui.Controls.TextBox _input = Ui.Input();
    private readonly WrapPanel _suggestions = new();
    private readonly StackPanel _lines = new();
    private readonly Border _pillBox;
    private readonly StackPanel _findPanel;
    private readonly Wpf.Ui.Controls.TextBox _find = Ui.Input("", "Bul"), _replace = Ui.Input("", "Yerine");
    private double _zoom = 1;

    public OcrEditor(Workspace ws, int index)
    {
        _ws = ws;
        Title = "Metni düzelt"; Width = 1440; Height = 920; MinWidth = 1000; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = true; WindowBackdropType = WindowBackdropType.Mica;
        this.Res(BackgroundProperty, "MeslyCanvasBrush");

        // Üst şerit
        var back = Ui.Secondary("Sayfalara dön", Close, SymbolRegular.ArrowLeft20);
        var head = Ui.Text("Metni düzelt", 14, FontWeights.SemiBold);
        var prev = Ui.IconButton(SymbolRegular.ChevronLeft20, "Önceki sayfa (Ctrl+PageUp)", () => GoPage(-1));
        var next = Ui.IconButton(SymbolRegular.ChevronRight20, "Sonraki sayfa (Ctrl+PageDown)", () => GoPage(1));
        var rotL = Ui.IconButton(SymbolRegular.ArrowRotateCounterclockwise20, "Sayfayı sola döndür", () => RotatePage(-1));
        var rotR = Ui.IconButton(SymbolRegular.ArrowRotateClockwise20, "Sayfayı sağa döndür", () => RotatePage(1));
        var left = Ui.Row(8, back, head, Ui.Row(0, prev, _pos, next), Ui.Group(rotL, rotR));
        _pillBox = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 6, 12, 6), BorderThickness = new Thickness(1), Child = _pill, VerticalAlignment = VerticalAlignment.Center };
        _pillBox.Res(Border.BackgroundProperty, "MeslyWarnSoftBrush").Res(Border.BorderBrushProperty, "MeslyWarnBorderBrush");
        var nextSus = Ui.Secondary("Sonraki şüpheli  F3", NextSuspicious);
        var findBtn = Ui.Secondary("Bul ve değiştir", () => { _findPanel!.Visibility = _findPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; _find.Focus(); });
        var approve = Ui.Primary("Sayfayı onayla", Approve);
        approve.ToolTip = "Kalan sözcükleri olduğu gibi kabul et ve sonraki sayfaya geç (Ctrl+Enter)";
        var right = Ui.Row(8, _pillBox, nextSus, findBtn, approve);
        var bar = new DockPanel { Margin = new Thickness(16, 8, 16, 8) };
        DockPanel.SetDock(right, Dock.Right); bar.Children.Add(right); bar.Children.Add(left);
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barBorder.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");

        // Sol: sayfa
        _paper.Children.Add(_image); _paper.Children.Add(_boxes);
        _paper.Background = Brushes.White;
        var paperBorder = new Border { Child = _paper, Margin = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.18 } };
        _pageScroll.Content = paperBorder;
        _pageScroll.SizeChanged += (_, _) => FitPage();
        _pageScroll.PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.5, 4); FitPage(); e.Handled = true; } };
        var legend = Ui.Row(16, Legend("MeslyWarnBrush", "MeslyWarnSoftBrush", "Şüpheli"), Legend("MeslyAccentBrush", "MeslyAccentSoftBrush", "Düzeltildi"), Legend("MeslyInfoBrush", "MeslyInfoSoftBrush", "Şu an düzenlenen"));
        legend.HorizontalAlignment = HorizontalAlignment.Center; legend.Margin = new Thickness(0, 0, 0, 12);
        var leftPane = new DockPanel(); DockPanel.SetDock(legend, Dock.Bottom); leftPane.Children.Add(legend); leftPane.Children.Add(_pageScroll);

        // Sağ: düzeltme paneli
        _input.FontSize = 15; _input.Height = 38;
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Commit(); NextSuspicious(); e.Handled = true; }
            else if (e.Key == Key.Escape) { if (_word >= 0) _input.Text = _ocr.Words[_word].Text; e.Handled = true; }
        };
        var current = Ui.Col(10, Ui.Caps("Şu an düzenlenen"), _wordImage, _input, Ui.Row(8, Ui.Muted("Öneriler:", 12), _suggestions), _conf);
        _findPanel = Ui.Col(8, Ui.Caps("Bul ve değiştir"), _find, _replace,
            Ui.Row(8, Ui.Secondary("Bu sayfada", () => ReplaceAll(false)), Ui.Secondary("Tüm sayfalarda", () => ReplaceAll(true))));
        _findPanel.Visibility = Visibility.Collapsed;
        var top = new Border { Padding = new Thickness(16), BorderThickness = new Thickness(0, 0, 0, 1), Child = Ui.Col(16, current, _findPanel) };
        top.Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        var copyAll = Ui.Flat("Tümünü kopyala", () => { try { Clipboard.SetText(OcrText.PlainText(_ocr)); } catch { } });
        copyAll.Res(ForegroundProperty, "MeslyAccentBrush");
        var linesHead = new DockPanel { Margin = new Thickness(16, 10, 16, 4) };
        DockPanel.SetDock(copyAll, Dock.Right); linesHead.Children.Add(copyAll); linesHead.Children.Add(Ui.Caps("Tanınan metin"));
        var linesScroll = new ScrollViewer { Content = _lines, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(16, 0, 16, 16) };
        var footText = Ui.Muted("Düzeltmeler kaydedilen PDF'in aranabilir metnine yazılır.", 12, wrap: true);
        var txt = Ui.Secondary("TXT kaydet", SaveTxt);
        var foot = new DockPanel { Margin = new Thickness(16, 10, 16, 10) };
        DockPanel.SetDock(txt, Dock.Right); foot.Children.Add(txt); foot.Children.Add(footText);
        var footBorder = new Border { Child = foot, BorderThickness = new Thickness(0, 1, 0, 0) }; footBorder.Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        var rightPane = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(linesHead, Dock.Top); DockPanel.SetDock(footBorder, Dock.Bottom);
        rightPane.Children.Add(top); rightPane.Children.Add(linesHead); rightPane.Children.Add(footBorder); rightPane.Children.Add(linesScroll);
        var rightBorder = new Border { Child = rightPane, Width = 420, BorderThickness = new Thickness(1, 0, 0, 0) };
        rightBorder.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");

        var body = new DockPanel(); DockPanel.SetDock(rightBorder, Dock.Right); body.Children.Add(rightBorder); body.Children.Add(leftPane);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new TitleBar { Title = "Metni düzelt" });
        Grid.SetRow(barBorder, 1); root.Children.Add(barBorder);
        Grid.SetRow(body, 2); root.Children.Add(body);
        Content = root;

        PreviewKeyDown += OnKey;
        Closing += (_, _) => Save();
        BuildVocabulary();
        LoadPage(index);
    }

    private static UIElement Legend(string stroke, string fill, string text)
    {
        var b = new Border { Width = 16, Height = 11, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
        b.Res(Border.BorderBrushProperty, stroke).Res(Border.BackgroundProperty, fill);
        return Ui.Row(6, b, Ui.Text(text, 12, null, "MeslyMutedTextBrush"));
    }

    // ─────────────── Sayfa ───────────────

    private void LoadPage(int index)
    {
        Save();
        _pageIndex = index;
        _page = _ws.Pages[index];
        _ocr = _page.Ocr ?? new OcrPage(_page.DisplayWidth, _page.DisplayHeight, _page.Dpi, Array.Empty<OcrWord>(), _ws.Languages);
        _changed = false; _checked = false;
        _bmp = WpfPageCodec.Full(_ws.Session.PathOf(_page.ImageFile), _page.QuarterTurns, 3200);
        _image.Source = _bmp;
        _paper.Width = _ocr.Width; _paper.Height = _ocr.Height;
        _pos.Text = $"  Sayfa {index + 1} / {_ws.Pages.Count}  ";
        FitPage();
        _word = -1;
        int first = OcrText.NextSuspicious(_ocr, -1);
        SelectWord(first >= 0 ? first : (_ocr.Words.Count > 0 ? 0 : -1));
        Redraw();
    }

    private void FitPage()
    {
        if (_ocr is null || _ocr.Width == 0) return;
        double fit = Math.Max(0.05, (_pageScroll.ActualWidth - 60) / _ocr.Width);
        _paper.LayoutTransform = new ScaleTransform(fit * _zoom, fit * _zoom);
    }

    private void GoPage(int d)
    {
        // Metni tanınmış bir sonraki sayfaya git.
        for (int i = _pageIndex + d; i >= 0 && i < _ws.Pages.Count; i += d)
            if (_ws.Pages[i].Ocr is not null) { LoadPage(i); return; }
    }

    private void Save()
    {
        if (_page is null || (!_changed && !_checked)) return;
        _ws.UpdateOcr(_page.Id, _ocr, _checked);
        _changed = false; _checked = false;
        _page = _ws.Pages.First(p => p.Id == _page.Id);
    }

    /// <summary>Sayfa yan duruyorsa elle dik çevirme: görüntü ve sözcük kutuları birlikte döner (yeniden tanıma gerekmez).</summary>
    private void RotatePage(int turns)
    {
        Commit(); Save();
        _ws.RotatePage(_page.Id, turns);
        int keep = _word;
        LoadPage(_pageIndex);
        if (keep >= 0 && keep < _ocr.Words.Count) SelectWord(keep);
    }

    private void Approve()
    {
        Commit();
        for (int i = 0; i < _ocr.Words.Count; i++) if (OcrText.IsSuspicious(_ocr.Words[i])) _ocr = OcrText.Accept(_ocr, i);
        _checked = true;
        Save();
        int nextPage = Enumerable.Range(_pageIndex + 1, Math.Max(0, _ws.Pages.Count - _pageIndex - 1))
            .FirstOrDefault(i => _ws.Pages[i].Ocr is { } o && !_ws.Pages[i].OcrChecked && OcrText.SuspiciousCount(o) > 0, -1);
        if (nextPage >= 0) LoadPage(nextPage);
        else { Redraw(); MessageDialog.Show("Kontrol tamam", "Kontrol bekleyen başka sayfa yok. PDF kaydettiğinizde düzeltilmiş metin kullanılır.", MessageKind.Success); Close(); }
    }

    // ─────────────── Sözcük ───────────────

    private void SelectWord(int i)
    {
        _word = i;
        _suggestions.Children.Clear();
        if (i < 0 || i >= _ocr.Words.Count) { _input.Text = ""; _input.IsEnabled = false; _wordImage.Source = null; _conf.Text = _ocr.Words.Count == 0 ? "Bu sayfada sözcük bulunamadı." : ""; Redraw(); return; }
        _input.IsEnabled = true;
        var w = _ocr.Words[i];
        _input.Text = w.Text; _input.SelectAll();
        _conf.Text = OcrText.IsCorrected(w) ? "Düzeltildi · Enter ile kaydet ve sonrakine geç · Esc ile vazgeç" : $"Güven %{Math.Clamp(w.Confidence, 0, 100):0} · Enter ile kabul et ve sonrakine geç · Esc ile vazgeç";
        _wordImage.Source = Crop(w);
        foreach (var s in Suggest(w.Text))
        {
            var chip = Ui.Secondary(s, () => { _input.Text = s; Commit(); NextSuspicious(); });
            chip.Height = 30; chip.Margin = new Thickness(0, 0, 6, 0);
            _suggestions.Children.Add(chip);
        }
        if (_suggestions.Children.Count == 0) _suggestions.Children.Add(Ui.Muted("yok", 12));
        Redraw();
        _input.Focus();
        // Sözcüğü görünür alana getir.
        var scale = (_paper.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
        double y = w.Top * scale - _pageScroll.ViewportHeight / 3;
        if (w.Top * scale < _pageScroll.VerticalOffset || w.Bottom * scale > _pageScroll.VerticalOffset + _pageScroll.ViewportHeight) _pageScroll.ScrollToVerticalOffset(Math.Max(0, y));
    }

    private BitmapSource? Crop(OcrWord w)
    {
        if (_bmp is null) return null;
        double sx = _bmp.PixelWidth / (double)_ocr.Width, sy = _bmp.PixelHeight / (double)_ocr.Height;
        int pad = (int)(6 * sx);
        int x = Math.Clamp((int)(w.Left * sx) - pad, 0, _bmp.PixelWidth - 1), y = Math.Clamp((int)(w.Top * sy) - pad, 0, _bmp.PixelHeight - 1);
        int r = Math.Clamp((int)(w.Right * sx) + pad, x + 1, _bmp.PixelWidth), b = Math.Clamp((int)(w.Bottom * sy) + pad, y + 1, _bmp.PixelHeight);
        try { var c = new CroppedBitmap(_bmp, new Int32Rect(x, y, r - x, b - y)); c.Freeze(); return c; } catch { return null; }
    }

    private void Commit()
    {
        if (_word < 0 || _word >= _ocr.Words.Count) return;
        var w = _ocr.Words[_word];
        var text = _input.Text.Trim();
        if (text == w.Text) { if (OcrText.IsSuspicious(w)) { _ocr = OcrText.Accept(_ocr, _word); _changed = true; } }
        else
        {
            int before = _ocr.Words.Count;
            _ocr = OcrText.Replace(_ocr, _word, text);
            _changed = true;
            if (_ocr.Words.Count < before) _word = Math.Min(_word, _ocr.Words.Count - 1);
            if (text.Length > 0) _vocab.Add(text);
        }
        Redraw();
    }

    private void NextSuspicious()
    {
        int n = OcrText.NextSuspicious(_ocr, _word);
        if (n >= 0) { SelectWord(n); return; }
        _conf.Text = "Bu sayfada şüpheli sözcük kalmadı. “Sayfayı onayla” ile sonraki sayfaya geçin.";
    }

    private void ReplaceAll(bool allPages)
    {
        var f = _find.Text.Trim();
        if (f.Length == 0) return;
        Commit();
        int total;
        (_ocr, total) = OcrText.ReplaceAll(_ocr, f, _replace.Text);
        if (total > 0) _changed = true;
        if (allPages)
        {
            Save();
            foreach (var p in _ws.Pages.Where(p => p.Id != _page.Id && p.Ocr is not null).ToList())
            {
                var (o, n) = OcrText.ReplaceAll(p.Ocr!, f, _replace.Text);
                if (n > 0) { _ws.UpdateOcr(p.Id, o, false); total += n; }
            }
            _page = _ws.Pages.First(p => p.Id == _page.Id);
        }
        Redraw();
        SelectWord(Math.Min(_word, _ocr.Words.Count - 1));
        _conf.Text = total == 0 ? $"“{f}” bulunamadı." : $"{total} yerde değiştirildi.";
    }

    // ─────────────── Öneriler ───────────────

    private void BuildVocabulary()
    {
        _vocab = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var p in _ws.Pages)
            if (p.Ocr is { } o)
                foreach (var w in o.Words)
                    if ((w.Confidence >= 85 || OcrText.IsCorrected(w)) && w.Text.Length >= 2) _vocab.Add(Trim(w.Text));
    }

    private static string Trim(string s) => s.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '“', '”', '’', '‘');

    // Tarama OCR'ında sık karışan harfler (tek yerde değiştirilir).
    private static readonly (string A, string B)[] Confusions =
    {
        ("h", "b"), ("b", "h"), ("l", "i"), ("i", "l"), ("ı", "i"), ("i", "ı"), ("rn", "m"), ("m", "rn"), ("0", "o"), ("o", "0"), ("1", "l"), ("l", "1"),
        ("s", "ş"), ("ş", "s"), ("c", "ç"), ("ç", "c"), ("g", "ğ"), ("ğ", "g"), ("o", "ö"), ("ö", "o"), ("u", "ü"), ("ü", "u"), ("I", "İ"), ("İ", "I"),
        ("cl", "d"), ("d", "cl"), ("e", "c"), ("c", "e"), ("n", "ri"), ("ri", "n"), ("vv", "w"), ("ll", "il"), ("il", "ll"), ("t", "f"), ("f", "t"),
    };

    /// <summary>Belgede güvenle okunmuş sözcüklerden, tek bir karışık harf farkıyla eşleşenler.</summary>
    private IReadOnlyList<string> Suggest(string word)
    {
        var core = Trim(word);
        if (core.Length < 2) return Array.Empty<string>();
        var found = new List<string>();
        foreach (var (a, b) in Confusions)
            for (int at = core.IndexOf(a, StringComparison.Ordinal); at >= 0; at = core.IndexOf(a, at + 1, StringComparison.Ordinal))
            {
                var cand = core[..at] + b + core[(at + a.Length)..];
                if (_vocab.TryGetValue(cand, out var known) && !found.Contains(known, StringComparer.CurrentCultureIgnoreCase)) found.Add(word.Replace(core, known));
                if (found.Count >= 4) return found;
            }
        // İki harf farkı (ör. "edllmesi" → "edilmesi"): karışık çiftlerin ikinci uygulaması.
        if (found.Count == 0 && core.Length >= 5)
            foreach (var v in _vocab)
                if (Math.Abs(v.Length - core.Length) <= 1 && Distance(v.ToLower(CultureInfo.CurrentCulture), core.ToLower(CultureInfo.CurrentCulture)) == 1) { found.Add(word.Replace(core, v)); if (found.Count >= 3) break; }
        return found;
    }

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    // ─────────────── Çizim ───────────────

    private void Redraw()
    {
        int sus = OcrText.SuspiciousCount(_ocr), fixedCount = _ocr.Words.Count(OcrText.IsCorrected);
        _pill.Text = sus > 0 ? $"{sus} şüpheli kaldı · {fixedCount} düzeltildi" : $"Şüpheli yok · {fixedCount} düzeltildi";
        _pillBox.Res(Border.BackgroundProperty, sus > 0 ? "MeslyWarnSoftBrush" : "MeslyAccentSoftBrush").Res(Border.BorderBrushProperty, sus > 0 ? "MeslyWarnBorderBrush" : "MeslyAccentBrush");
        _pill.Res(TextBlock.ForegroundProperty, sus > 0 ? "MeslyWarnTextBrush" : "MeslyAccentDarkBrush");

        _boxes.Children.Clear();
        for (int i = 0; i < _ocr.Words.Count; i++)
        {
            var w = _ocr.Words[i];
            string? stroke = i == _word ? "MeslyInfoBrush" : OcrText.IsCorrected(w) ? "MeslyAccentBrush" : OcrText.IsSuspicious(w) ? "MeslyWarnBrush" : null;
            var r = new Border { Width = Math.Max(2, w.Right - w.Left + 6), Height = Math.Max(2, w.Bottom - w.Top + 6), CornerRadius = new CornerRadius(3), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = w.Text };
            if (stroke is not null)
            {
                r.BorderThickness = new Thickness(Math.Max(2, _ocr.Width / 500.0));
                r.Res(Border.BorderBrushProperty, stroke);
                var fill = ((SolidColorBrush)FindResource(stroke == "MeslyInfoBrush" ? "MeslyInfoSoftBrush" : stroke == "MeslyAccentBrush" ? "MeslyAccentSoftBrush" : "MeslyWarnSoftBrush")).Clone();
                fill.Opacity = 0.35; r.Background = fill;
            }
            Canvas.SetLeft(r, w.Left - 3); Canvas.SetTop(r, w.Top - 3);
            int k = i;
            r.MouseLeftButtonDown += (_, e) => { Commit(); SelectWord(k); e.Handled = true; };
            _boxes.Children.Add(r);
        }

        _lines.Children.Clear();
        int no = 0;
        foreach (var (_, idx) in OcrText.Lines(_ocr))
        {
            no++;
            bool cur = idx.Contains(_word), hasSus = idx.Any(i => OcrText.IsSuspicious(_ocr.Words[i]));
            var wrap = new WrapPanel();
            foreach (int i in idx)
            {
                var w = _ocr.Words[i];
                var t = new TextBlock { Text = w.Text, FontSize = 13, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 3, 2), Cursor = Cursors.Hand };
                t.Res(TextBlock.ForegroundProperty, "MeslyTextBrush");
                if (i == _word) { t.Res(TextBlock.BackgroundProperty, "MeslyInfoSoftBrush"); t.FontWeight = FontWeights.SemiBold; }
                else if (OcrText.IsCorrected(w)) { t.Res(TextBlock.BackgroundProperty, "MeslyAccentSoftBrush"); t.FontWeight = FontWeights.SemiBold; }
                else if (OcrText.IsSuspicious(w)) { t.Res(TextBlock.BackgroundProperty, "MeslyWarnSoftBrush"); t.FontWeight = FontWeights.SemiBold; }
                int k = i;
                t.MouseLeftButtonDown += (_, e) => { Commit(); SelectWord(k); e.Handled = true; };
                wrap.Children.Add(t);
            }
            var box = new Border { Child = wrap, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            box.Res(Border.BorderBrushProperty, cur ? "MeslyInfoBrush" : hasSus ? "MeslyWarnBorderBrush" : "MeslyBorderBrush");
            box.Res(Border.BackgroundProperty, cur ? "MeslyInfoSoftBrush" : "MeslyPanelBrush");
            if (cur) box.Background = new SolidColorBrush(((SolidColorBrush)FindResource("MeslyInfoSoftBrush")).Color) { Opacity = 0.35 };
            var num = Ui.Muted(no.ToString(), 12); num.Width = 22; num.TextAlignment = TextAlignment.Right; num.VerticalAlignment = VerticalAlignment.Top; num.Margin = new Thickness(0, 7, 8, 0);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(num); row.Children.Add(box);
            _lines.Children.Add(row);
        }
        if (_ocr.Words.Count == 0) _lines.Children.Add(Ui.Muted("Bu sayfada tanınan metin yok.", 13));
    }

    private void SaveTxt()
    {
        Commit(); Save();
        var path = FileDialogs.SaveFile($"Metin {DateTime.Now:yyyy-MM-dd HH.mm}.txt", "Metin (*.txt)|*.txt", null, "Metni kaydet");
        if (path is null) return;
        Exporter.SaveText(_ws.Pages.Where(p => p.Ocr is not null).ToList(), path);
        _conf.Text = $"Kaydedildi: {path}";
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.F3: Commit(); NextSuspicious(); break;
            case Key.Enter when ctrl: Approve(); break;
            case Key.PageDown when ctrl: GoPage(1); break;
            case Key.PageUp when ctrl: GoPage(-1); break;
            case Key.F when ctrl: _findPanel.Visibility = Visibility.Visible; _find.Focus(); break;
            case Key.Escape when e.OriginalSource is not System.Windows.Controls.TextBox: Close(); break;
            default: return;
        }
        e.Handled = true;
    }
}
