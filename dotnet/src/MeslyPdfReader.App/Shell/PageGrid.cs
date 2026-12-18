using System.Collections.Immutable;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Scan;

namespace MeslyPdfReader.App.Shell;

/// <summary>
/// Sayfa küçük resimleri ızgarası: tıkla/Ctrl/Shift ile seçim, çift tıkla büyük görünüm, sürükleyip sıralama,
/// dışarıdan dosya bırakma. Küçük resimler arka planda üretilir ve önbelleğe alınır.
/// </summary>
public sealed class PageGrid : ScrollViewer
{
    private const string DragFormat = "MeslyPages";
    private readonly Workspace _ws;
    private readonly WrapPanel _panel = new() { Margin = new Thickness(16) };
    private readonly Dictionary<Guid, Tile> _tiles = new();
    private readonly Dictionary<string, BitmapSource> _thumbCache = new();
    private int _anchor = -1;
    private Point? _pressAt;
    private int _dropIndex = -1;

    public event Action<int>? OpenRequested;
    /// <summary>"Daha fazla tara" kartı: mevcut sayfaların sonuna tarar.</summary>
    public event Action? ScanMoreRequested;
    public Func<ContextMenu>? SourceMenu { get; set; }
    public Func<string>? SourceText { get; set; }
    private Border? _addTile;
    private TextBlock? _addSource;
    public event Action<IReadOnlyList<string>, int>? FilesDropped;
    public ContextMenu? TileMenu { get; set; }

    public int ThumbSize { get; private set; }

    public PageGrid(Workspace ws)
    {
        _ws = ws;
        ThumbSize = ws.Settings.ThumbnailSize;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = true;
        FocusVisualStyle = null;
        AllowDrop = true;
        Content = _panel;
        // Boş alana tıklayınca seçim kalkar.
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (HitTile(e.OriginalSource) is not null || IsScrollBarPart(e.OriginalSource as DependencyObject)) return;
            _ws.ClearSelection(); Focus();
        };
        DragOver += OnDragOver;
        DragLeave += (_, _) => ShowDrop(-1);
        Drop += OnDrop;
        ws.Session.Changed += () => Dispatcher.Invoke(Rebuild);
        ws.SelectionChanged += () => Dispatcher.Invoke(PaintSelection);
        Rebuild();
    }

    public void SetThumbSize(int size)
    {
        ThumbSize = Math.Clamp(size, 110, 320);
        _ws.Settings.ThumbnailSize = ThumbSize;
        foreach (var t in _tiles.Values) t.Resize(ThumbSize);
        _thumbCache.Clear();
        Rebuild(force: true);
    }

    // ─────────────── Döşemeler ───────────────

    private sealed class Tile : Border
    {
        public readonly Image Image = new() { Stretch = Stretch.Uniform };
        public readonly Border Paper;
        public readonly TextBlock Number = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        public readonly Border NumberPill;
        /// <summary>Kâğıdın sağ üst köşesinde metin durumu rozeti.</summary>
        public readonly Border Badge = new() { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0), BorderThickness = new Thickness(1.5), BorderBrush = Brushes.White };
        public readonly Wpf.Ui.Controls.SymbolIcon BadgeIcon = new() { FontSize = 12, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public readonly Border Ring;
        public PageState State = null!;
        public string? ThumbKey;

        public Tile(int size)
        {
            Badge.Child = BadgeIcon;
            var paperGrid = new Grid();
            paperGrid.Children.Add(Image); paperGrid.Children.Add(Badge);
            // Gölge efekti yerine iki katmanlı ince kenar: çizim maliyeti yok, kâğıt yine zeminden ayrılır.
            Paper = new Border { Child = paperGrid, Background = Brushes.White, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3) };
            Paper.SetResourceReference(BorderBrushProperty, "MeslyBorderBrush");
            var under = new Border { BorderThickness = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(3), Child = Paper };
            under.SetResourceReference(BorderBrushProperty, "MeslyPaperShadowBrush");
            Ring = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Padding = new Thickness(6), Child = under };
            NumberPill = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Child = Number };
            var col = new StackPanel(); col.Children.Add(Ring); col.Children.Add(NumberPill);
            Child = col;
            Margin = new Thickness(6, 6, 6, 10);
            Background = Brushes.Transparent; // tıklanabilir alan
            Resize(size);
        }

        public void Resize(int size)
        {
            Ring.Width = size + 16; Ring.Height = size * 297.0 / 210 + 16;
            Width = size + 16;
        }
    }

    private static bool IsScrollBarPart(DependencyObject? d)
    {
        while (d is not null) { if (d is System.Windows.Controls.Primitives.ScrollBar) return true; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
        return false;
    }

    private static Tile? HitTile(object? src)
    {
        var d = src as DependencyObject;
        while (d is not null and not Tile) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as Tile;
    }

    private void Rebuild() => Rebuild(false);

    private void Rebuild(bool force)
    {
        var pages = _ws.Pages;
        var keep = new HashSet<Guid>(pages.Select(p => p.Id));
        foreach (var id in _tiles.Keys.Where(k => !keep.Contains(k)).ToList()) _tiles.Remove(id);
        _panel.Children.Clear();
        for (int i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            if (!_tiles.TryGetValue(p.Id, out var t)) { t = NewTile(); _tiles[p.Id] = t; }
            t.State = p;
            t.Number.Text = _ws.Settings.ShowPageNumbers ? (i + 1).ToString() : "";
            PaintStatus(t);
            var key = $"{p.ImageFile}|{p.QuarterTurns}|{ThumbSize}";
            if (force || t.ThumbKey != key) LoadThumb(t, key);
            _panel.Children.Add(t);
        }
        if (pages.Count > 0) _panel.Children.Add(AddTile());
        PaintSelection();
        ShowDrop(-1);
    }

    public void RefreshAddTile() { if (_addSource is not null) _addSource.Text = (SourceText?.Invoke() ?? "") + "  ▾"; }

    private Border AddTile()
    {
        if (_addTile is null)
        {
            var plus = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24, FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center };
            plus.SetResourceReference(ForegroundProperty, "MeslyAccentBrush");
            var title = new TextBlock { Text = "Daha fazla tara", FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 2) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "MeslyAccentBrush");
            var sub = new TextBlock { Text = "Sayfaların sonuna ekler", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "MeslyMutedTextBrush");
            var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            inner.Children.Add(plus); inner.Children.Add(title); inner.Children.Add(sub);
            var card = new Border
            {
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Cursor = Cursors.Hand, Child = inner, Padding = new Thickness(10),
                ToolTip = "Kâğıdı yerleştirip tıklayın (Ctrl+Enter)",
            };
            card.SetResourceReference(Border.BorderBrushProperty, "MeslyAccentBrush");
            card.SetResourceReference(Border.BackgroundProperty, "MeslyAccentSoftBrush");
            card.MouseLeftButtonUp += (_, e) => { e.Handled = true; ScanMoreRequested?.Invoke(); };
            card.MouseLeftButtonDown += (_, e) => e.Handled = true;
            System.Windows.Automation.AutomationProperties.SetName(card, "Daha fazla tara");
            _addSource = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0), Cursor = Cursors.Hand, ToolTip = "Kâğıt kaynağını değiştir" };
            _addSource.SetResourceReference(TextBlock.ForegroundProperty, "MeslyAccentBrush");
            _addSource.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (SourceMenu?.Invoke() is { } m) { m.PlacementTarget = _addSource; m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; m.IsOpen = true; }
            };
            var col = new StackPanel(); col.Children.Add(card); col.Children.Add(_addSource);
            _addTile = new Border { Child = col, Margin = new Thickness(6, 6, 6, 10), Background = Brushes.Transparent };
        }
        ((Border)((StackPanel)_addTile.Child).Children[0]).Width = ThumbSize + 16;
        ((Border)((StackPanel)_addTile.Child).Children[0]).Height = ThumbSize * 297.0 / 210 + 16;
        RefreshAddTile();
        return _addTile;
    }

    private Tile NewTile()
    {
        var t = new Tile(ThumbSize);
        t.MouseLeftButtonDown += (s, e) =>
        {
            e.Handled = true;
            Focus();
            var tile = (Tile)s;
            int idx = _ws.Pages.FindIndex(p => p.Id == tile.State.Id);
            if (e.ClickCount == 2) { OpenRequested?.Invoke(idx); return; }
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (shift && _anchor >= 0)
            {
                int a = Math.Min(_anchor, idx), b = Math.Max(_anchor, idx);
                _ws.Select(_ws.Pages.Skip(a).Take(b - a + 1).Select(p => p.Id), add: ctrl);
            }
            else if (ctrl)
            {
                if (!_ws.Selection.Remove(tile.State.Id)) _ws.Selection.Add(tile.State.Id);
                _ws.Select(Array.Empty<Guid>(), add: true);
                _anchor = idx;
            }
            else
            {
                if (!_ws.Selection.Contains(tile.State.Id)) _ws.Select(new[] { tile.State.Id });
                _anchor = idx;
                _pressAt = e.GetPosition(this);
            }
        };
        t.MouseLeftButtonUp += (s, e) =>
        {
            // Sürüklemeden bırakıldıysa (çoklu seçimin içinden tek tık) yalnız bu sayfa seçili kalır.
            if (_pressAt is not null && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                _ws.Select(new[] { ((Tile)s).State.Id });
            _pressAt = null;
        };
        t.MouseMove += (s, e) =>
        {
            if (_pressAt is not { } p0 || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(this) - p0;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance * 2 && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
            _pressAt = null;
            DragDrop.DoDragDrop(this, new DataObject(DragFormat, "pages"), DragDropEffects.Move);
            ShowDrop(-1);
        };
        t.MouseRightButtonDown += (s, e) =>
        {
            var tile = (Tile)s;
            if (!_ws.Selection.Contains(tile.State.Id)) _ws.Select(new[] { tile.State.Id });
            if (TileMenu is { } m) { m.PlacementTarget = tile; m.IsOpen = true; }
            e.Handled = true;
        };
        return t;
    }

    private static readonly SemaphoreSlim ThumbGate = new(2);

    private void LoadThumb(Tile t, string key)
    {
        t.ThumbKey = key;
        if (_thumbCache.TryGetValue(key, out var cached)) { t.Image.Source = cached; return; }
        var session = _ws.Session;
        var file = t.State.ImageFile;
        int turns = t.State.QuarterTurns, size = Math.Max(240, ThumbSize * 2); // yüksek DPI ekranlarda keskin
        _ = Task.Run(async () =>
        {
            await ThumbGate.WaitAsync();
            try { return MakeThumb(session, file, turns, size); }
            catch (Exception ex) { Log.Warn("Küçük resim üretilemedi: " + ex.Message); return null; }
            finally { ThumbGate.Release(); }
        }).ContinueWith(task => Dispatcher.BeginInvoke(() =>
        {
            if (task.Result is not { } bmp || t.ThumbKey != key) return;
            if (_thumbCache.Count > 600) _thumbCache.Clear();
            _thumbCache[key] = bmp;
            t.Image.Source = bmp;
        }), TaskScheduler.Default);
    }

    /// <summary>
    /// Küçük resim önbellek dosyası (oturum/thumbs, en çok 640 px JPEG) bir kez üretilir; sonraki gösterimler büyük
    /// taramayı (600 dpi PNG 30 MB'a varabilir) yeniden açmaz.
    /// </summary>
    private static BitmapSource? MakeThumb(ScanSession session, string imageFile, int turns, int size)
    {
        var src = session.PathOf(imageFile);
        if (!File.Exists(src)) return null;
        var thumb = session.ThumbPathOf(imageFile);
        if (!File.Exists(thumb))
        {
            var bmp = WpfPageCodec.Thumbnail(src, 0, 640);
            Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
            var enc = new JpegBitmapEncoder { QualityLevel = 88 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            var tmp = thumb + ".tmp";
            using (var fs = File.Create(tmp)) enc.Save(fs);
            File.Move(tmp, thumb, true);
        }
        return WpfPageCodec.Thumbnail(thumb, turns, Math.Min(size, 640));
    }

    private void PaintStatus(Tile t)
    {
        var p = t.State;
        int sus = OcrText.SuspiciousCount(p.Ocr);
        if (p.Ocr is null) { t.Badge.Visibility = Visibility.Collapsed; t.ToolTip = "Metin tanınmadı"; return; }
        t.Badge.Visibility = Visibility.Visible;
        bool warn = sus > 0 && !p.OcrChecked;
        t.Badge.SetResourceReference(Border.BackgroundProperty, warn ? "MeslyWarnBrush" : "MeslyAccentBrush");
        t.BadgeIcon.Symbol = warn ? Wpf.Ui.Controls.SymbolRegular.Warning12 : Wpf.Ui.Controls.SymbolRegular.Checkmark12;
        t.ToolTip = warn ? $"{sus} şüpheli sözcük — kontrol bekliyor" : "Metin tanındı";
    }

    private void PaintSelection()
    {
        foreach (var t in _tiles.Values)
        {
            bool sel = _ws.Selection.Contains(t.State?.Id ?? Guid.Empty);
            if (sel)
            {
                t.Ring.SetResourceReference(Border.BorderBrushProperty, "MeslyAccentBrush");
                t.Ring.SetResourceReference(Border.BackgroundProperty, "MeslyAccentSoftBrush");
                t.NumberPill.SetResourceReference(Border.BackgroundProperty, "MeslyAccentBrush");
                t.Number.Foreground = Brushes.White;
            }
            else
            {
                t.Ring.BorderBrush = Brushes.Transparent; t.Ring.Background = Brushes.Transparent;
                t.NumberPill.SetResourceReference(Border.BackgroundProperty, "MeslyStripBrush");
                t.Number.SetResourceReference(TextBlock.ForegroundProperty, "MeslyTextBrush");
            }
        }
    }

    // ─────────────── Sürükle-bırak ───────────────

    private int IndexAt(Point p)
    {
        // En yakın döşemenin önüne mi arkasına mı?
        int best = _ws.Pages.Count; double bestDist = double.MaxValue;
        var tiles = _panel.Children.OfType<Tile>().ToList();
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            var r = new Rect(t.TranslatePoint(new Point(0, 0), this), t.RenderSize);
            if (p.Y < r.Top - 8 || p.Y > r.Bottom + 8) continue;
            double dx = p.X < r.Left + r.Width / 2 ? Math.Abs(p.X - r.Left) : Math.Abs(p.X - r.Right);
            if (dx < bestDist) { bestDist = dx; best = p.X < r.Left + r.Width / 2 ? i : i + 1; }
        }
        return best;
    }

    private void ShowDrop(int index)
    {
        _dropIndex = index;
        var tiles = _panel.Children.OfType<Tile>().ToList();
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            t.BorderThickness = i == index ? new Thickness(3, 0, 0, 0) : i == index - 1 && index == tiles.Count ? new Thickness(0, 0, 3, 0) : new Thickness(0);
            t.SetResourceReference(Border.BorderBrushProperty, "MeslyInfoBrush");
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool pages = e.Data.GetDataPresent(DragFormat), files = e.Data.GetDataPresent(DataFormats.FileDrop);
        if (!pages && !files) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        e.Effects = pages ? DragDropEffects.Move : DragDropEffects.Copy;
        ShowDrop(_ws.Pages.Count == 0 ? -1 : IndexAt(e.GetPosition(this)));
        // Kenara yaklaşınca kaydır.
        var y = e.GetPosition(this).Y;
        if (y < 40) ScrollToVerticalOffset(VerticalOffset - 20); else if (y > ActualHeight - 40) ScrollToVerticalOffset(VerticalOffset + 20);
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        int at = _dropIndex < 0 ? _ws.Pages.Count : _dropIndex;
        ShowDrop(-1);
        e.Handled = true;
        if (e.Data.GetDataPresent(DragFormat)) { _ws.MoveTo(at); return; }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) FilesDropped?.Invoke(files, at);
    }

    /// <summary>Klavye ile seçimi taşı (ok tuşları).</summary>
    public void MoveFocus(int delta, bool extend)
    {
        if (_ws.Pages.Count == 0) return;
        var sel = _ws.SelectedIndices;
        int cur = sel.Count == 0 ? (delta > 0 ? -1 : _ws.Pages.Count) : (delta > 0 ? sel[^1] : sel[0]);
        int next = Math.Clamp(cur + delta, 0, _ws.Pages.Count - 1);
        if (extend && _anchor >= 0)
        {
            int a = Math.Min(_anchor, next), b = Math.Max(_anchor, next);
            _ws.Select(_ws.Pages.Skip(a).Take(b - a + 1).Select(p => p.Id));
        }
        else { _ws.Select(new[] { _ws.Pages[next].Id }); _anchor = next; }
        if (_panel.Children.Count > next) ((FrameworkElement)_panel.Children[next]).BringIntoView();
    }

    /// <summary>Satırdaki döşeme sayısı (yukarı/aşağı ok için).</summary>
    public int Columns => Math.Max(1, (int)((_panel.ActualWidth - 32) / (ThumbSize + 28)));
}
