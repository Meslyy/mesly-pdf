using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using MeslyPdfReader.App.Dialogs;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Core;
using MeslyPdfReader.Ocr;
using MeslyPdfReader.Scan;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;

namespace MeslyPdfReader.App.Shell;

public enum AdjustKind { Rotate, BrightnessContrast, BlackWhite, DocumentCorrection }

/// <summary>Önizlemeli görüntü ayarı: değer değiştikçe küçültülmüş görüntüde sonuç gösterilir, Uygula tam çözünürlükte uygular.</summary>
public sealed class AdjustDialog : DialogBase
{
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    private readonly BgraImage _small;
    private readonly int _smallDpi;
    private int _version;

    private AdjustDialog(Window owner, Workspace ws, AdjustKind kind, IReadOnlyList<int> indices) : base(kind switch
    {
        AdjustKind.Rotate => "Özel açıyla döndür",
        AdjustKind.BrightnessContrast => "Parlaklık ve kontrast",
        AdjustKind.BlackWhite => "Siyah-beyaz",
        _ => "Belge düzeltme",
    }, 760)
    {
        Owner = owner;
        var first = ws.Pages[indices[0]];
        var full = ws.Session.LoadDisplayed(first);
        double f = Math.Min(1, 900.0 / Math.Max(full.Width, full.Height));
        _small = f < 1 ? ImageEdits.Resize(full, (int)(full.Width * f), (int)(full.Height * f)) : full;
        _smallDpi = (int)Math.Max(50, first.Dpi * f);
        _preview.Source = ImageCodec.ToBitmapSource(_small);
        var frame = new Border { Height = 460, Child = _preview, Padding = new Thickness(8), CornerRadius = new CornerRadius(8) };
        frame.Res(Border.BackgroundProperty, "MeslyCanvasBrush");

        Func<BgraImage, int, BgraImage> op;
        UIElement controls;
        switch (kind)
        {
            case AdjustKind.Rotate:
            {
                var (v, s) = Ui.Slider("Açı", -45, 45, 0, x => $"{x:+0.0;-0.0;0}°");
                s.TickFrequency = 0.1; s.SmallChange = 0.1; s.LargeChange = 1;
                op = (img, _) => ImageOps.Rotate(img, s.Value);
                s.ValueChanged += (_, _) => Update(op);
                var auto = Ui.Secondary("Otomatik bul", () => { s.Value = Math.Round(ImageOps.EstimateSkew(ImageOps.ToGray(_small)) * -1, 1); });
                controls = Ui.Col(10, v, auto);
                break;
            }
            case AdjustKind.BrightnessContrast:
            {
                var (bv, b) = Ui.Slider("Parlaklık", -100, 100, 0, x => x.ToString("+0;-0;0", CultureInfo.InvariantCulture));
                var (cv, c) = Ui.Slider("Kontrast", -100, 100, 0, x => x.ToString("+0;-0;0", CultureInfo.InvariantCulture));
                op = (img, _) => ImageEdits.BrightnessContrast(img, (int)b.Value, (int)c.Value);
                b.ValueChanged += (_, _) => Update(op); c.ValueChanged += (_, _) => Update(op);
                controls = Ui.Col(14, bv, cv);
                break;
            }
            case AdjustKind.BlackWhite:
            {
                int otsu = ImageOps.OtsuThreshold(ImageOps.ToGray(_small));
                var (tv, t) = Ui.Slider("Eşik", 1, 254, otsu, x => $"{x:0}");
                op = (img, _) => ImageEdits.BlackWhite(img, (int)t.Value);
                t.ValueChanged += (_, _) => Update(op);
                controls = Ui.Col(10, tv, Hint("Eşiğin altındaki tonlar siyah olur. Siyah-beyaz sayfalar PNG olarak saklanır; dosya küçülür."));
                break;
            }
            default:
                op = (img, dpi) => OcrService.Correct(img, dpi, new ImageCorrection(false, false, false, true, true), "tur+eng").Image;
                controls = Hint("Gölgeleri ve kirli/renkli zemini temizler, kağıdı beyazlatır. Önizleme seçili ilk sayfadır.");
                break;
        }
        Body = Ui.Col(14, frame, controls, Hint(indices.Count > 1 ? $"{indices.Count} sayfaya uygulanacak." : "Seçili sayfaya uygulanacak."));
        Update(op);
        AddOkCancel("Uygula", () =>
        {
            bool bw = kind == AdjustKind.BlackWhite;
            _ = ws.EditImagesAsync(Title, indices, (img, p) => op(img, p.Dpi), forcePng: bw);
            return true;
        });
    }

    private void Update(Func<BgraImage, int, BgraImage> op)
    {
        int v = ++_version;
        var src = _small; int dpi = _smallDpi;
        _ = Task.Run(() => op(src, dpi)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (v != _version || t.Exception is not null) return;
            _preview.Source = ImageCodec.ToBitmapSource(t.Result);
        }));
    }

    public static void Show(Window owner, Workspace ws, AdjustKind kind, IReadOnlyList<int> indices) => new AdjustDialog(owner, ws, kind, indices).ShowDialog();
}

/// <summary>Kırpma: dört köşe tutamacı ve sürüklenebilir alan; birden çok sayfada aynı oransal alan uygulanır.</summary>
public sealed class CropDialog : DialogBase
{
    private readonly Canvas _canvas = new();
    private readonly Rectangle _frame = new() { StrokeThickness = 2, Fill = Brushes.Transparent, Cursor = Cursors.SizeAll };
    private readonly Path _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Thumb[] _handles = new Thumb[4];
    private Rect _r; // kanvas koordinatı
    private double _w, _h;

    private CropDialog(Window owner, Workspace ws, int index, IReadOnlyList<int> targets) : base("Kırp", 820)
    {
        Owner = owner;
        var page = ws.Pages[index];
        var bmp = WpfPageCodec.Full(ws.Session.PathOf(page.ImageFile), page.QuarterTurns, 1600);
        double s = Math.Min(760.0 / bmp.PixelWidth, 540.0 / bmp.PixelHeight);
        _w = bmp.PixelWidth * s; _h = bmp.PixelHeight * s;
        _canvas.Width = _w; _canvas.Height = _h;
        _canvas.Children.Add(new Image { Source = bmp, Width = _w, Height = _h });
        _canvas.Children.Add(_shade);
        _frame.SetResourceReference(Shape.StrokeProperty, "MeslyAccentBrush");
        _canvas.Children.Add(_frame);
        for (int i = 0; i < 4; i++)
        {
            int k = i;
            var t = new Thumb { Width = 14, Height = 14, Cursor = k % 3 == 0 ? Cursors.SizeNWSE : Cursors.SizeNESW, Background = Brushes.White, BorderThickness = new Thickness(2) };
            t.SetResourceReference(Control.BorderBrushProperty, "MeslyAccentBrush");
            t.DragDelta += (_, e) => MoveCorner(k, e.HorizontalChange, e.VerticalChange);
            _handles[i] = t; _canvas.Children.Add(t);
        }
        Point? grab = null;
        _frame.MouseLeftButtonDown += (_, e) => { grab = e.GetPosition(_canvas); _frame.CaptureMouse(); };
        _frame.MouseMove += (_, e) =>
        {
            if (grab is not { } g || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(_canvas);
            double dx = Math.Clamp(p.X - g.X, -_r.X, _w - _r.Right), dy = Math.Clamp(p.Y - g.Y, -_r.Y, _h - _r.Bottom);
            _r.Offset(dx, dy); grab = p; Layout();
        };
        _frame.MouseLeftButtonUp += (_, _) => { grab = null; _frame.ReleaseMouseCapture(); };
        _r = new Rect(_w * 0.05, _h * 0.05, _w * 0.9, _h * 0.9);
        Layout();
        var auto = Ui.Secondary("Otomatik bul", () =>
        {
            var img = ws.Session.LoadDisplayed(page);
            if (ImageOps.AutoCropToPaper(img) is { } c)
            {
                // Kırpılan görüntünün özgün görüntüdeki yeri: soldan/üstten kesilen miktarı bulmak için ortadaki satırı karşılaştırmak yerine
                // kenarlardan simetrik olmayan kesimi doğrudan ölçen AutoCropBounds kullanılır.
                var b = AutoBounds(img, c);
                _r = new Rect(b.X * _w / img.Width, b.Y * _h / img.Height, b.Width * _w / img.Width, b.Height * _h / img.Height);
                Layout();
            }
            else MessageDialog.Show("Kırp", "Kâğıt kenarı bulunamadı (tarayıcı zemini kâğıtla aynı renkte olabilir). Alanı elle ayarlayın.", MessageKind.Info);
        });
        var reset = Ui.Flat("Tümünü seç", () => { _r = new Rect(0, 0, _w, _h); Layout(); });
        var holder = new Border { Child = _canvas, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(8) };
        holder.Res(Border.BackgroundProperty, "MeslyCanvasBrush");
        Body = Ui.Col(12, holder, Ui.Row(8, auto, reset), Hint(targets.Count > 1 ? $"Aynı oransal alan seçili {targets.Count} sayfaya uygulanır." : "Tutamaçları sürükleyin; alanı taşımak için içinden tutun."));
        AddOkCancel("Kırp", () =>
        {
            var rel = new Rect(_r.X / _w, _r.Y / _h, _r.Width / _w, _r.Height / _h);
            if (rel.Width > 0.995 && rel.Height > 0.995) return true;
            _ = ws.EditImagesAsync("Kırpılıyor", targets, (img, _) => ImageEdits.Crop(img, (int)(rel.X * img.Width), (int)(rel.Y * img.Height), (int)(rel.Width * img.Width), (int)(rel.Height * img.Height)));
            return true;
        });
    }

    /// <summary>Otomatik kırpılan görüntünün özgün içindeki konumu (piksel eşleşmesiyle).</summary>
    private static Int32Rect AutoBounds(BgraImage full, BgraImage cropped)
    {
        int dw = full.Width - cropped.Width, dh = full.Height - cropped.Height;
        int bestX = 0, bestY = 0; long best = long.MaxValue;
        int sy = cropped.Height / 2, sx = cropped.Width / 2;
        for (int y = 0; y <= dh; y += Math.Max(1, dh / 60 + 1))
            for (int x = 0; x <= dw; x += Math.Max(1, dw / 60 + 1))
            {
                long d = 0;
                for (int k = 0; k < cropped.Width; k += 7) d += Math.Abs(full.Pixels[(y + sy) * full.Stride + (x + k) * 4] - cropped.Pixels[sy * cropped.Stride + k * 4]);
                for (int k = 0; k < cropped.Height; k += 7) d += Math.Abs(full.Pixels[(y + k) * full.Stride + (x + sx) * 4] - cropped.Pixels[k * cropped.Stride + sx * 4]);
                if (d < best) { best = d; bestX = x; bestY = y; }
            }
        return new Int32Rect(bestX, bestY, cropped.Width, cropped.Height);
    }

    private void MoveCorner(int k, double dx, double dy)
    {
        double l = _r.Left, t = _r.Top, r = _r.Right, b = _r.Bottom;
        if (k is 0 or 3) l = Math.Clamp(l + dx, 0, r - 20); else r = Math.Clamp(r + dx, l + 20, _w);
        if (k is 0 or 1) t = Math.Clamp(t + dy, 0, b - 20); else b = Math.Clamp(b + dy, t + 20, _h);
        _r = new Rect(new Point(l, t), new Point(r, b));
        Layout();
    }

    private void Layout()
    {
        Canvas.SetLeft(_frame, _r.X); Canvas.SetTop(_frame, _r.Y); _frame.Width = _r.Width; _frame.Height = _r.Height;
        var pts = new[] { _r.TopLeft, _r.TopRight, _r.BottomRight, _r.BottomLeft };
        for (int i = 0; i < 4; i++) { Canvas.SetLeft(_handles[i], pts[i].X - 7); Canvas.SetTop(_handles[i], pts[i].Y - 7); }
        _shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, _w, _h)), new RectangleGeometry(_r));
    }

    public static void Show(Window owner, Workspace ws, int index, IReadOnlyList<int> targets) => new CropDialog(owner, ws, index, targets).ShowDialog();
}

/// <summary>Tek sayfa büyük görünüm: yakınlaştırma (tekerlek / Ctrl+0), önceki/sonraki, döndür, sil.</summary>
public sealed class PageViewer : FluentWindow
{
    private readonly Workspace _ws;
    private readonly MainShell _shell;
    private int _index;
    private readonly Image _img = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _pos = Ui.Text("", 13, FontWeights.SemiBold);
    private double _zoom = 0; // 0 = sığdır

    public PageViewer(Workspace ws, int index, MainShell shell)
    {
        _ws = ws; _index = index; _shell = shell;
        Title = "Sayfa"; Width = 1100; Height = 900; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = true; WindowBackdropType = WindowBackdropType.Mica;
        this.Res(BackgroundProperty, "MeslyCanvasBrush");
        var bar = new DockPanel { Margin = new Thickness(16, 8, 16, 8) };
        var left = Ui.Row(4, Ui.IconButton(SymbolRegular.ChevronLeft20, "Önceki sayfa (←)", () => Go(-1)), _pos, Ui.IconButton(SymbolRegular.ChevronRight20, "Sonraki sayfa (→)", () => Go(1)));
        bar.Children.Add(left);
        var right = Ui.Row(4,
            Ui.IconButton(SymbolRegular.ZoomOut20, "Uzaklaştır", () => Zoom(0.8)), Ui.IconButton(SymbolRegular.ZoomIn20, "Yakınlaştır", () => Zoom(1.25)),
            Ui.Flat("Sığdır", () => { _zoom = 0; ApplyZoom(); }),
            Ui.Separator(),
            Ui.IconButton(SymbolRegular.ArrowRotateCounterclockwise20, "Sola döndür", () => { Sel(); _ws.Rotate(-1); Load(); }),
            Ui.IconButton(SymbolRegular.ArrowRotateClockwise20, "Sağa döndür", () => { Sel(); _ws.Rotate(1); Load(); }),
            Ui.Flat("Metni düzelt", () => { Close(); _shell.OpenOcrEditor(_index); }),
            Ui.IconButton(SymbolRegular.Delete20, "Sayfayı sil", () => { Sel(); _ws.Delete(); if (_ws.Pages.Count == 0) Close(); else { _index = Math.Min(_index, _ws.Pages.Count - 1); Load(); } }));
        DockPanel.SetDock(right, Dock.Right); right.HorizontalAlignment = HorizontalAlignment.Right; bar.Children.Insert(0, right);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new TitleBar { Title = "Sayfa görünümü" });
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barBorder.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        Grid.SetRow(barBorder, 1); root.Children.Add(barBorder);
        var paper = new Border { Child = _img, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.White };
        _scroll.Content = paper;
        Grid.SetRow(_scroll, 2); root.Children.Add(_scroll);
        Content = root;
        _scroll.SizeChanged += (_, _) => ApplyZoom();
        PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Zoom(e.Delta > 0 ? 1.15 : 1 / 1.15); e.Handled = true; } };
        PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Left or Key.PageUp: Go(-1); break;
                case Key.Right or Key.PageDown: Go(1); break;
                case Key.Escape: Close(); break;
                case Key.D0 when Keyboard.Modifiers.HasFlag(ModifierKeys.Control): _zoom = 0; ApplyZoom(); break;
                default: return;
            }
            e.Handled = true;
        };
        Load();
    }

    private void Sel() => _ws.Select(new[] { _ws.Pages[_index].Id });

    private void Go(int d) { _index = Math.Clamp(_index + d, 0, _ws.Pages.Count - 1); Load(); }

    private void Load()
    {
        var p = _ws.Pages[_index];
        _pos.Text = $"  {_index + 1} / {_ws.Pages.Count}  ";
        _img.Source = WpfPageCodec.Full(_ws.Session.PathOf(p.ImageFile), p.QuarterTurns, 4000);
        ApplyZoom();
    }

    private void Zoom(double f) { if (_zoom == 0) _zoom = CurrentFit(); _zoom = Math.Clamp(_zoom * f, 0.05, 4); ApplyZoom(); }

    private double CurrentFit()
    {
        if (_img.Source is not BitmapSource b) return 1;
        return Math.Min((_scroll.ActualWidth - 60) / b.PixelWidth, (_scroll.ActualHeight - 60) / b.PixelHeight);
    }

    private void ApplyZoom()
    {
        if (_img.Source is not BitmapSource b) return;
        double z = _zoom == 0 ? CurrentFit() : _zoom;
        _img.Width = Math.Max(10, b.PixelWidth * z); _img.Height = Math.Max(10, b.PixelHeight * z);
    }
}
