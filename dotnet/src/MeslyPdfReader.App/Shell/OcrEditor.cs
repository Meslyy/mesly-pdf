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
using TextBox = System.Windows.Controls.TextBox;

namespace MeslyPdfReader.App.Shell;

/// <summary>
/// Metni düzelt: sayfanın üstünde, sözcüğün tam yerinde açılan düzeltme kutusu (belge içinde düzenleme) ve
/// "Tüm metin" sekmesinde sayfanın metnini serbestçe düzenleme. Şüpheli sözcükler sarı, düzeltilenler yeşil,
/// seçili sözcük mavi çerçevelidir. F3 sonraki şüpheli, Enter kabul et ve geç, Tab sonraki sözcük.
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

    // Sayfa
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Canvas _boxes = new();
    private readonly Grid _paper = new();
    private readonly ScrollViewer _pageScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _inline = new() { BorderThickness = new Thickness(2), Padding = new Thickness(2, 0, 2, 0), VerticalContentAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, FontFamily = new FontFamily("Segoe UI") };
    private readonly List<Border> _boxEls = new();
    private double _zoom = 1;

    // Üst şerit
    private readonly TextBlock _pos = Ui.Text("", 13, FontWeights.SemiBold), _pill = Ui.Text("", 12.5, FontWeights.SemiBold, "MeslyWarnTextBrush");
    private readonly Border _pillBox;

    // Sağ panel
    private readonly Image _wordImage = new() { Stretch = Stretch.Uniform, MaxHeight = 64, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _wordText = Ui.Text("", 15, FontWeights.SemiBold), _conf = Ui.Muted("", 12, wrap: true);
    private readonly WrapPanel _suggestions = new();
    private readonly StackPanel _lines = new();
    private readonly List<TextBlock> _chipEls = new();
    private readonly Dictionary<int, Border> _lineOfWord = new();
    private readonly TextBox _fullText = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, Padding = new Thickness(10), BorderThickness = new Thickness(1), FontFamily = new FontFamily("Segoe UI") };
    private readonly Grid _wordsTab = new(), _textTab = new();
    private readonly (Border View, Func<int> Get, Action<int> Set) _tabs;
    private bool _fullDirty;
    private readonly StackPanel _findPanel;
    private readonly Wpf.Ui.Controls.TextBox _find = Ui.Input("", "Bul"), _replace = Ui.Input("", "Yerine");

    public OcrEditor(Workspace ws, int index)
    {
        _ws = ws;
        Title = "Metni düzelt — MEBB Pdf Reader"; Width = 1440; Height = 920; MinWidth = 1040; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = true; WindowBackdropType = WindowBackdropType.Mica;
        this.Res(BackgroundProperty, "MeslyCanvasBrush");

        // ── Üst şerit ──
        var back = Ui.Tool(SymbolRegular.ArrowLeft24, "Sayfalar", Close, "Sayfalara dön (Esc)");
        var prev = Ui.IconButton(SymbolRegular.ChevronLeft20, "Önceki sayfa (Ctrl+PageUp)", () => GoPage(-1));
        var next = Ui.IconButton(SymbolRegular.ChevronRight20, "Sonraki sayfa (Ctrl+PageDown)", () => GoPage(1));
        var pager = Ui.Row(2, prev, _pos, next); pager.VerticalAlignment = VerticalAlignment.Center;
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var e in new UIElement[] { back, Ui.ToolSeparator(), pager, Ui.ToolSeparator(),
            Ui.Tool(SymbolRegular.ArrowRotateCounterclockwise24, "Sola", () => RotatePage(-1), "Sayfayı sola döndür"),
            Ui.Tool(SymbolRegular.ArrowRotateClockwise24, "Sağa", () => RotatePage(1), "Sayfayı sağa döndür"),
            Ui.Tool(SymbolRegular.ZoomOut24, "Uzaklaş", () => Zoom(1 / 1.2)), Ui.Tool(SymbolRegular.ZoomIn24, "Yakınlaş", () => Zoom(1.2)) })
            left.Children.Add(e);
        _pillBox = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 6, 12, 6), BorderThickness = new Thickness(1), Child = _pill, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_pillBox);
        right.Children.Add(Ui.Tool(SymbolRegular.ArrowForward24, "Sonraki şüpheli", () => { CommitInline(); NextSuspicious(); }, "Sonraki şüpheli sözcük (F3)"));
        right.Children.Add(Ui.Tool(SymbolRegular.TextEditStyle24, "Bul / değiştir", () => { _findPanel!.Visibility = _findPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; _tabs.Set(0); ShowTab(0); _find.Focus(); }, "Bul ve değiştir (Ctrl+F)"));
        right.Children.Add(new Border { Width = 8 });
        var approve = Ui.Primary("Sayfayı onayla", Approve, SymbolRegular.CheckmarkCircle24);
        approve.Height = 44; approve.ToolTip = "Kalan sözcükleri olduğu gibi kabul et ve sonraki sayfaya geç (Ctrl+Enter)";
        right.Children.Add(approve);
        var bar = new DockPanel { Margin = new Thickness(14, 6, 14, 6) };
        DockPanel.SetDock(right, Dock.Right); bar.Children.Add(right); bar.Children.Add(left);
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barBorder.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");

        // ── Sol: sayfa (gölge efekti yok: büyük görüntüde çizimi yavaşlatır) ──
        _inline.Res(Control.BorderBrushProperty, "MeslyInfoBrush");
        _inline.Background = Brushes.White; _inline.Foreground = Brushes.Black;
        _inline.KeyDown += OnInlineKey;
        Panel.SetZIndex(_inline, 10);
        _boxes.Children.Add(_inline);
        _paper.Children.Add(_image); _paper.Children.Add(_boxes);
        _paper.Background = Brushes.White;
        var paperBorder = new Border { Child = _paper, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1) };
        paperBorder.Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        _pageScroll.Content = paperBorder;
        _pageScroll.SizeChanged += (_, _) => FitPage();
        _pageScroll.PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Zoom(e.Delta > 0 ? 1.15 : 1 / 1.15); e.Handled = true; } };
        var hint = Ui.Muted("Sözcüğe tıklayın ve sayfanın üstünde düzeltin · Enter kabul · Tab sonraki sözcük · F3 sonraki şüpheli · Esc vazgeç", 12);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        var legend = Ui.Row(16, Legend("MeslyWarnBrush", "MeslyWarnSoftBrush", "Şüpheli"), Legend("MeslyAccentBrush", "MeslyAccentSoftBrush", "Düzeltildi"), Legend("MeslyInfoBrush", "MeslyInfoSoftBrush", "Seçili"));
        legend.HorizontalAlignment = HorizontalAlignment.Center;
        var foot = Ui.Col(6, legend, hint); foot.Margin = new Thickness(0, 4, 0, 12);
        var leftPane = new DockPanel(); DockPanel.SetDock(foot, Dock.Bottom); leftPane.Children.Add(foot); leftPane.Children.Add(_pageScroll);

        // ── Sağ: sekmeler ──
        _tabs = Ui.Segmented(new[] { "Sözcükler", "Tüm metin" }, 0, ShowTab);
        _tabs.View.Margin = new Thickness(16, 14, 16, 0);
        // Sözcükler sekmesi
        var current = Ui.Col(8, Ui.Caps("Seçili sözcük"), _wordImage, _wordText, _conf, Ui.Row(8, Ui.Muted("Öneriler:", 12), _suggestions));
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
        var wd = new DockPanel(); DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(linesHead, Dock.Top);
        wd.Children.Add(top); wd.Children.Add(linesHead); wd.Children.Add(linesScroll);
        _wordsTab.Children.Add(wd);
        // Tüm metin sekmesi
        _fullText.Res(Control.BorderBrushProperty, "MeslyBorderBrush").Res(Control.BackgroundProperty, "MeslyPanelBrush").Res(Control.ForegroundProperty, "MeslyTextBrush");
        _fullText.TextChanged += (_, _) => _fullDirty = true;
        _fullText.LostKeyboardFocus += (_, _) => ApplyFullText();
        var applyBtn = Ui.Primary("Değişiklikleri uygula", ApplyFullText);
        var fullHelp = Ui.Muted("Metni bir belge gibi serbestçe düzeltin: sözcük ekleyin, silin, birleştirin. Her satır sayfadaki bir satıra karşılık gelir; satır eklerseniz ya da birleştirirseniz sözcükler satırlara yeniden dağıtılır.", 12, wrap: true);
        var td = new DockPanel { Margin = new Thickness(16) };
        var tdTop = Ui.Col(8, Ui.Caps("Sayfanın metni"), fullHelp); tdTop.Margin = new Thickness(0, 0, 0, 10);
        var tdBottom = Ui.Row(8, applyBtn, Ui.Muted("Ctrl+S", 12)); tdBottom.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(tdTop, Dock.Top); DockPanel.SetDock(tdBottom, Dock.Bottom);
        td.Children.Add(tdTop); td.Children.Add(tdBottom); td.Children.Add(_fullText);
        _textTab.Children.Add(td);
        _textTab.Visibility = Visibility.Collapsed;
        // Alt
        var footText = Ui.Muted("Düzeltmeler kaydedilen PDF'in aranabilir metnine yazılır.", 12, wrap: true);
        var txt = Ui.Secondary("TXT kaydet", SaveTxt);
        var footRow = new DockPanel { Margin = new Thickness(16, 10, 16, 10) };
        DockPanel.SetDock(txt, Dock.Right); footRow.Children.Add(txt); footRow.Children.Add(footText);
        var footBorder = new Border { Child = footRow, BorderThickness = new Thickness(0, 1, 0, 0) }; footBorder.Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        var tabsHost = new Grid(); tabsHost.Children.Add(_wordsTab); tabsHost.Children.Add(_textTab);
        var rightPane = new DockPanel();
        DockPanel.SetDock(_tabs.View, Dock.Top); DockPanel.SetDock(footBorder, Dock.Bottom);
        rightPane.Children.Add(_tabs.View); rightPane.Children.Add(footBorder); rightPane.Children.Add(tabsHost);
        var rightBorder = new Border { Child = rightPane, Width = 440, BorderThickness = new Thickness(1, 0, 0, 0) };
        rightBorder.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");

        var body = new DockPanel(); DockPanel.SetDock(rightBorder, Dock.Right); body.Children.Add(rightBorder); body.Children.Add(leftPane);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new TitleBar { Title = "Metni düzelt", Icon = new ImageIcon { Source = ImageCodec.LoadAppImage("Assets/mark_64.png"), Width = 16, Height = 16 } });
        Grid.SetRow(barBorder, 1); root.Children.Add(barBorder);
        Grid.SetRow(body, 2); root.Children.Add(body);
        Content = root;

        PreviewKeyDown += OnKey;
        Closing += (_, _) => { CommitInline(); ApplyFullText(); Save(); };
        BuildVocabulary();
        LoadPage(index);
    }

    private static UIElement Legend(string stroke, string fill, string text)
    {
        var b = new Border { Width = 16, Height = 11, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
        b.Res(Border.BorderBrushProperty, stroke).Res(Border.BackgroundProperty, fill);
        return Ui.Row(6, b, Ui.Text(text, 12, null, "MeslyMutedTextBrush"));
    }

    private void ShowTab(int i)
    {
        if (i == 1) { CommitInline(); HideInline(); _fullText.Text = OcrText.PlainText(_ocr); _fullDirty = false; }
        else ApplyFullText();
        _wordsTab.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        _textTab.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (i == 1) _fullText.Focus();
    }

    // ─────────────── Sayfa ───────────────

    private void LoadPage(int index)
    {
        CommitInline(); ApplyFullText(); Save();
        _pageIndex = index;
        _page = _ws.Pages[index];
        _ocr = _page.Ocr ?? new OcrPage(_page.DisplayWidth, _page.DisplayHeight, _page.Dpi, Array.Empty<OcrWord>(), _ws.Languages);
        _changed = false; _checked = false;
        _bmp = WpfPageCodec.Full(_ws.Session.PathOf(_page.ImageFile), _page.QuarterTurns, 3000);
        _image.Source = _bmp;
        _paper.Width = _ocr.Width; _paper.Height = _ocr.Height;
        _pos.Text = $"  Sayfa {index + 1} / {_ws.Pages.Count}  ";
        FitPage();
        _word = -1;
        RebuildAll();
        if (_tabs.Get() == 1) { _fullText.Text = OcrText.PlainText(_ocr); _fullDirty = false; }
        int first = OcrText.NextSuspicious(_ocr, -1);
        SelectWord(first >= 0 ? first : (_ocr.Words.Count > 0 ? 0 : -1), edit: first >= 0 && _tabs.Get() == 0);
    }

    private void FitPage()
    {
        if (_ocr is null || _ocr.Width == 0) return;
        double fit = Math.Max(0.05, (_pageScroll.ActualWidth - 70) / _ocr.Width);
        _paper.LayoutTransform = new ScaleTransform(fit * _zoom, fit * _zoom);
    }

    private void Zoom(double f) { _zoom = Math.Clamp(_zoom * f, 0.5, 4); FitPage(); }

    private void GoPage(int d)
    {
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

    private void RotatePage(int turns)
    {
        CommitInline(); ApplyFullText(); Save();
        _ws.RotatePage(_page.Id, turns);
        LoadPage(_pageIndex);
    }

    private void Approve()
    {
        CommitInline(); ApplyFullText();
        for (int i = 0; i < _ocr.Words.Count; i++) if (OcrText.IsSuspicious(_ocr.Words[i])) _ocr = OcrText.Accept(_ocr, i);
        _checked = true;
        Save();
        int nextPage = Enumerable.Range(_pageIndex + 1, Math.Max(0, _ws.Pages.Count - _pageIndex - 1))
            .FirstOrDefault(i => _ws.Pages[i].Ocr is { } o && !_ws.Pages[i].OcrChecked && OcrText.SuspiciousCount(o) > 0, -1);
        if (nextPage >= 0) LoadPage(nextPage);
        else { RebuildAll(); MessageDialog.Show("Kontrol tamam", "Kontrol bekleyen başka sayfa yok. PDF kaydettiğinizde düzeltilmiş metin kullanılır.", MessageKind.Success); Close(); }
    }

    // ─────────────── Sözcük seçimi ve yerinde düzenleme ───────────────

    private void SelectWord(int i, bool edit = true)
    {
        int old = _word;
        _word = i;
        if (old >= 0 && old < _ocr.Words.Count) StyleWord(old);
        _suggestions.Children.Clear();
        if (i < 0 || i >= _ocr.Words.Count)
        {
            HideInline(); _wordImage.Source = null; _wordText.Text = "";
            _conf.Text = _ocr.Words.Count == 0 ? "Bu sayfada tanınan sözcük yok." : "Şüpheli sözcük kalmadı.";
            UpdatePill();
            return;
        }
        StyleWord(i);
        var w = _ocr.Words[i];
        _wordImage.Source = Crop(w);
        _wordText.Text = w.Text;
        _conf.Text = OcrText.IsCorrected(w) ? "Düzeltildi." : $"Okuma güveni %{Math.Clamp(w.Confidence, 0, 100):0}" + (OcrText.IsSuspicious(w) ? " — kontrol edin." : ".");
        foreach (var sug in Suggest(w.Text))
        {
            var chip = Ui.Secondary(sug, () => { _inline.Text = sug; CommitInline(); NextSuspicious(); });
            chip.Height = 30; chip.Margin = new Thickness(0, 0, 6, 6);
            _suggestions.Children.Add(chip);
        }
        if (_suggestions.Children.Count == 0) _suggestions.Children.Add(Ui.Muted("yok", 12));
        if (edit) ShowInline(w); else HideInline();
        // Sözcüğü görünür alana getir.
        double scale = (_paper.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
        double top = w.Top * scale, bottom = w.Bottom * scale;
        if (top < _pageScroll.VerticalOffset + 20 || bottom > _pageScroll.VerticalOffset + _pageScroll.ViewportHeight - 40)
            _pageScroll.ScrollToVerticalOffset(Math.Max(0, top - _pageScroll.ViewportHeight / 3));
        if (_lineOfWord.TryGetValue(i, out var line)) line.BringIntoView();
    }

    /// <summary>Düzeltme kutusu sayfanın üstünde, sözcüğün tam yerinde açılır; yazı boyutu sözcüğün boyutuna uyar.</summary>
    private void ShowInline(OcrWord w)
    {
        double h = Math.Max(12, w.Bottom - w.Top);
        _inline.FontSize = Math.Max(10, h * 0.78);
        _inline.Height = h + 14;
        _inline.MinWidth = Math.Max(w.Right - w.Left + 40, h * 4);
        _inline.Width = double.NaN;
        _inline.BorderThickness = new Thickness(Math.Max(2, _ocr.Width / 600.0));
        Canvas.SetLeft(_inline, Math.Max(0, w.Left - 8));
        Canvas.SetTop(_inline, Math.Max(0, w.Top - 7));
        _inline.Text = w.Text;
        _inline.Visibility = Visibility.Visible;
        _inline.Focus();
        _inline.SelectAll();
    }

    private void HideInline() => _inline.Visibility = Visibility.Collapsed;

    /// <summary>Yerinde düzenleme kutusundaki metni sözcüğe yazar (değişmediyse şüpheli sözcüğü kabul eder).</summary>
    private void CommitInline()
    {
        if (_inline.Visibility != Visibility.Visible || _word < 0 || _word >= _ocr.Words.Count) return;
        var w = _ocr.Words[_word];
        var text = _inline.Text.Trim();
        if (text == w.Text)
        {
            if (OcrText.IsSuspicious(w)) { _ocr = OcrText.Accept(_ocr, _word); _changed = true; StyleWord(_word); UpdatePill(); }
            return;
        }
        int before = _ocr.Words.Count;
        _ocr = OcrText.Replace(_ocr, _word, text);
        _changed = true;
        if (text.Length > 0) _vocab.Add(text);
        if (_ocr.Words.Count != before) { _word = Math.Min(_word, _ocr.Words.Count - 1); RebuildAll(); }
        else { StyleWord(_word); UpdatePill(); }
        _wordText.Text = _word >= 0 && _word < _ocr.Words.Count ? _ocr.Words[_word].Text : "";
    }

    private void OnInlineKey(object sender, KeyEventArgs e)
    {
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Enter when !Keyboard.Modifiers.HasFlag(ModifierKeys.Control): CommitInline(); NextSuspicious(); break;
            case Key.Tab: CommitInline(); if (_ocr.Words.Count > 0) SelectWord(((_word + (shift ? -1 : 1)) % _ocr.Words.Count + _ocr.Words.Count) % _ocr.Words.Count); break;
            case Key.Escape: HideInline(); _pageScroll.Focus(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void NextSuspicious()
    {
        int n = OcrText.NextSuspicious(_ocr, _word);
        if (n >= 0) { SelectWord(n); return; }
        HideInline();
        _conf.Text = "Bu sayfada şüpheli sözcük kalmadı. “Sayfayı onayla” ile sonraki sayfaya geçin.";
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

    // ─────────────── Tüm metin ───────────────

    private void ApplyFullText()
    {
        if (!_fullDirty || _ocr is null) return;
        _fullDirty = false;
        if (_ocr.Words.Count == 0) { _conf.Text = "Bu sayfada tanınan sözcük olmadığı için metin yerleştirilemez."; return; }
        var updated = OcrText.ApplyPageText(_ocr, _fullText.Text);
        if (ReferenceEquals(updated, _ocr)) return;
        _ocr = updated; _changed = true;
        foreach (var w in _ocr.Words) if (OcrText.IsCorrected(w) && w.Text.Length >= 2) _vocab.Add(w.Text);
        _word = -1;
        RebuildAll();
    }

    private void ReplaceAll(bool allPages)
    {
        var f = _find.Text.Trim();
        if (f.Length == 0) return;
        CommitInline();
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
        _word = Math.Min(_word, _ocr.Words.Count - 1);
        RebuildAll();
        _conf.Text = total == 0 ? $"“{f}” bulunamadı." : $"{total} yerde değiştirildi.";
    }

    // ─────────────── Öneriler ───────────────

    private void BuildVocabulary()
    {
        _vocab = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var p in _ws.Pages)
            if (p.Ocr is { } o)
                foreach (var w in o.Words)
                    if ((w.Confidence >= 85 || OcrText.IsCorrected(w)) && w.Text.Length >= 2) _vocab.Add(TrimPunct(w.Text));
    }

    private static string TrimPunct(string s) => s.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '“', '”', '’', '‘');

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
        var core = TrimPunct(word);
        if (core.Length < 2) return Array.Empty<string>();
        var found = new List<string>();
        foreach (var (a, b) in Confusions)
            for (int at = core.IndexOf(a, StringComparison.Ordinal); at >= 0; at = core.IndexOf(a, at + 1, StringComparison.Ordinal))
            {
                var cand = core[..at] + b + core[(at + a.Length)..];
                if (_vocab.TryGetValue(cand, out var known) && !found.Contains(known, StringComparer.CurrentCultureIgnoreCase)) found.Add(word.Replace(core, known));
                if (found.Count >= 4) return found;
            }
        if (found.Count == 0 && core.Length >= 5)
            foreach (var v in _vocab)
                if (Math.Abs(v.Length - core.Length) <= 1 && !string.Equals(v, core, StringComparison.CurrentCultureIgnoreCase) && Distance(v.ToLower(CultureInfo.CurrentCulture), core.ToLower(CultureInfo.CurrentCulture)) == 1) { found.Add(word.Replace(core, v)); if (found.Count >= 3) break; }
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

    // ─────────────── Çizim (yalnız değişen sözcük yeniden boyanır) ───────────────

    private Brush? _warnFill, _accentFill, _infoFill;

    private Brush Fill(string key)
    {
        Brush Make(string k) { var b = ((SolidColorBrush)FindResource(k)).Clone(); b.Opacity = 0.35; b.Freeze(); return b; }
        return key switch
        {
            "MeslyWarnBrush" => _warnFill ??= Make("MeslyWarnSoftBrush"),
            "MeslyAccentBrush" => _accentFill ??= Make("MeslyAccentSoftBrush"),
            _ => _infoFill ??= Make("MeslyInfoSoftBrush"),
        };
    }

    /// <summary>Sayfa yüklenince ya da sözcük sayısı değişince: tüm kutular ve satırlar baştan.</summary>
    private void RebuildAll()
    {
        foreach (var b in _boxEls) _boxes.Children.Remove(b);
        _boxEls.Clear(); _chipEls.Clear(); _lineOfWord.Clear(); _lines.Children.Clear();
        double stroke = Math.Max(2, _ocr.Width / 500.0);
        for (int i = 0; i < _ocr.Words.Count; i++)
        {
            var w = _ocr.Words[i];
            var r = new Border { Width = Math.Max(2, w.Right - w.Left + 6), Height = Math.Max(2, w.Bottom - w.Top + 6), CornerRadius = new CornerRadius(3), Cursor = Cursors.IBeam, Background = Brushes.Transparent, BorderThickness = new Thickness(stroke) };
            Canvas.SetLeft(r, w.Left - 3); Canvas.SetTop(r, w.Top - 3);
            int k = i;
            r.MouseLeftButtonDown += (_, e) => { CommitInline(); SelectWord(k); e.Handled = true; };
            _boxEls.Add(r); _boxes.Children.Add(r);
        }
        int no = 0;
        foreach (var (_, idx) in OcrText.Lines(_ocr))
        {
            no++;
            var wrap = new WrapPanel();
            var box = new Border { Child = wrap, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            foreach (int i in idx)
            {
                var t = new TextBlock { Text = _ocr.Words[i].Text, FontSize = 13, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 3, 2), Cursor = Cursors.Hand };
                int k = i;
                t.MouseLeftButtonDown += (_, e) => { CommitInline(); SelectWord(k); e.Handled = true; };
                while (_chipEls.Count <= i) _chipEls.Add(null!);
                _chipEls[i] = t;
                _lineOfWord[i] = box;
                wrap.Children.Add(t);
            }
            var num = Ui.Muted(no.ToString(CultureInfo.InvariantCulture), 12); num.Width = 22; num.TextAlignment = TextAlignment.Right; num.VerticalAlignment = VerticalAlignment.Top; num.Margin = new Thickness(0, 7, 8, 0);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(num); row.Children.Add(box);
            _lines.Children.Add(row);
        }
        if (_ocr.Words.Count == 0) _lines.Children.Add(Ui.Muted("Bu sayfada tanınan metin yok.", 13));
        for (int i = 0; i < _ocr.Words.Count; i++) StyleWord(i, lineToo: false);
        foreach (var b in _lineOfWord.Values.Distinct()) StyleLine(b);
        UpdatePill();
    }

    private void StyleWord(int i, bool lineToo = true)
    {
        if (i < 0 || i >= _ocr.Words.Count || i >= _boxEls.Count) return;
        var w = _ocr.Words[i];
        string? stroke = i == _word ? "MeslyInfoBrush" : OcrText.IsCorrected(w) ? "MeslyAccentBrush" : OcrText.IsSuspicious(w) ? "MeslyWarnBrush" : null;
        var r = _boxEls[i];
        r.ToolTip = w.Text;
        if (stroke is null) { r.BorderBrush = Brushes.Transparent; r.Background = Brushes.Transparent; }
        else { r.Res(Border.BorderBrushProperty, stroke); r.Background = Fill(stroke); }
        if (i < _chipEls.Count && _chipEls[i] is { } t)
        {
            t.Text = w.Text;
            t.Res(TextBlock.ForegroundProperty, "MeslyTextBrush");
            string? bg = i == _word ? "MeslyInfoSoftBrush" : OcrText.IsCorrected(w) ? "MeslyAccentSoftBrush" : OcrText.IsSuspicious(w) ? "MeslyWarnSoftBrush" : null;
            if (bg is null) { t.Background = Brushes.Transparent; t.FontWeight = FontWeights.Normal; }
            else { t.Res(TextBlock.BackgroundProperty, bg); t.FontWeight = FontWeights.SemiBold; }
        }
        if (lineToo && _lineOfWord.TryGetValue(i, out var line)) StyleLine(line);
    }

    private void StyleLine(Border line)
    {
        bool cur = _word >= 0 && _lineOfWord.TryGetValue(_word, out var l) && l == line;
        bool sus = _lineOfWord.Where(kv => kv.Value == line).Any(kv => kv.Key < _ocr.Words.Count && OcrText.IsSuspicious(_ocr.Words[kv.Key]));
        line.Res(Border.BorderBrushProperty, cur ? "MeslyInfoBrush" : sus ? "MeslyWarnBorderBrush" : "MeslyBorderBrush");
        line.Res(Border.BackgroundProperty, "MeslyPanelBrush");
    }

    private void UpdatePill()
    {
        int sus = OcrText.SuspiciousCount(_ocr), fixedCount = _ocr.Words.Count(OcrText.IsCorrected);
        _pill.Text = sus > 0 ? $"{sus} şüpheli kaldı · {fixedCount} düzeltildi" : $"Şüpheli yok · {fixedCount} düzeltildi";
        _pillBox.Res(Border.BackgroundProperty, sus > 0 ? "MeslyWarnSoftBrush" : "MeslyAccentSoftBrush").Res(Border.BorderBrushProperty, sus > 0 ? "MeslyWarnBorderBrush" : "MeslyAccentBrush");
        _pill.Res(TextBlock.ForegroundProperty, sus > 0 ? "MeslyWarnTextBrush" : "MeslyAccentDarkBrush");
    }

    private void SaveTxt()
    {
        CommitInline(); ApplyFullText(); Save();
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
            case Key.F3: CommitInline(); NextSuspicious(); break;
            case Key.Enter when ctrl: Approve(); break;
            case Key.S when ctrl: ApplyFullText(); CommitInline(); Save(); break;
            case Key.PageDown when ctrl: GoPage(1); break;
            case Key.PageUp when ctrl: GoPage(-1); break;
            case Key.F when ctrl: _findPanel.Visibility = Visibility.Visible; _tabs.Set(0); ShowTab(0); _find.Focus(); break;
            case Key.Escape when e.OriginalSource is not TextBox: Close(); break;
            default: return;
        }
        e.Handled = true;
    }
}
