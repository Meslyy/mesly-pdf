using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MeslyPdfReader.App.Dialogs;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Core;
using MeslyPdfReader.Data;
using MeslyPdfReader.Ocr;
using MeslyPdfReader.Pdf;
using MeslyPdfReader.Scan;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

namespace MeslyPdfReader.App.Shell;

/// <summary>Ana pencere: üst şerit, sayfa ızgarası, sağ panel, durum çubuğu; boşken karşılama ekranı.</summary>
public sealed partial class MainShell : FluentWindow, IBusyHost
{
    public Workspace Ws { get; }
    private readonly ThemeService _theme;
    private readonly PageGrid _grid;
    private readonly Grid _content = new();
    private readonly UIElement _empty;
    private readonly Grid _work = new();
    private readonly StackPanel _side = new();
    private readonly TextBlock _statusLeft = Ui.Muted(""), _statusRight = Ui.Muted(""), _notice = Ui.Muted("");
    private readonly Button _undo, _redo;
    private readonly Border _busy;
    private readonly TextBlock _busyTitle = Ui.Text("", 15, FontWeights.SemiBold), _busyStatus = Ui.Muted("", 12);
    private readonly ProgressBar _busyBar = new() { Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _busyCancel;
    private CancellationTokenSource? _busyCts;
    private readonly ContextMenu _scanMenu = new();
    private Slider? _zoom;
    private bool _confirmedClose;
    private Border _restoredBar = null!;
    private readonly TextBlock _restoredText = Ui.Text("", 13, FontWeights.SemiBold);

    /// <summary>Öz test: kapanışta soru sorulmasın.</summary>
    public bool SkipExitPrompt { get => _confirmedClose; set => _confirmedClose = value; }

    public MainShell(Workspace ws, ThemeService theme)
    {
        Ws = ws; _theme = theme;
        ws.Busy = this;
        Title = "MEBB Pdf Reader";
        Width = 1360; Height = 860; MinWidth = 980; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        this.Res(BackgroundProperty, "MeslyCanvasBrush");
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        Icon = ImageCodec.LoadAppImage("Assets/icon_256.png");

        _grid = new PageGrid(ws);
        _grid.OpenRequested += i => OpenViewer(i);
        _grid.FilesDropped += async (files, at) => await Guard(() => ImportAsync(files, at));
        _grid.TileMenu = BuildTileMenu();
        _grid.ScanMoreRequested += () => _ = Guard(() => ScanAsync(Ws.Profiles.Default));
        _grid.SourceMenu = BuildSourceMenu;
        _grid.SourceText = () => SourceName(Ws.Profiles.Default.Source);

        _undo = Ui.Tool(SymbolRegular.ArrowUndo24, "Geri al", () => ws.Session.Undo(), "Geri al (Ctrl+Z)");
        _redo = Ui.Tool(SymbolRegular.ArrowRedo24, "Yinele", () => ws.Session.Redo(), "Yinele (Ctrl+Y)");
        _busyCancel = Ui.Secondary("İptal", () => _busyCts?.Cancel());

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // başlık çubuğu
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // şerit
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // durum
        var tb = new TitleBar { Title = "MEBB Pdf Reader", Icon = new ImageIcon { Source = ImageCodec.LoadAppImage("Assets/mark_64.png"), Width = 16, Height = 16 } };
        root.Children.Add(tb);
        var bar = BuildCommandBar(); Grid.SetRow(bar, 1); root.Children.Add(bar);

        _work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        _work.Children.Add(_grid);
        var sideBorder = new Border { Child = new ScrollViewer { Content = _side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(20, 18, 20, 18) }, BorderThickness = new Thickness(1, 0, 0, 0) };
        sideBorder.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        Grid.SetColumn(sideBorder, 1); _work.Children.Add(sideBorder);

        _empty = BuildEmpty();
        _content.Children.Add(_work);
        _content.Children.Add(_empty);
        _busy = BuildBusy();
        _content.Children.Add(_busy);
        var contentHost = new DockPanel();
        _restoredBar = BuildRestoredBar();
        DockPanel.SetDock(_restoredBar, Dock.Top);
        contentHost.Children.Add(_restoredBar); contentHost.Children.Add(_content);
        Grid.SetRow(contentHost, 2); root.Children.Add(contentHost);

        var status = new DockPanel { Height = 30, LastChildFill = false };
        var sb = new Border { Child = status, Padding = new Thickness(16, 0, 16, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        sb.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        status.Children.Add(_statusLeft);
        _notice.Margin = new Thickness(16, 0, 0, 0); status.Children.Add(_notice);
        var zoom = new Slider { Minimum = 110, Maximum = 320, Width = 120, Value = ws.Settings.ThumbnailSize, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Küçük resim boyutu (Ctrl+artı / eksi)", Margin = new Thickness(12, 0, 0, 0) };
        zoom.ValueChanged += (_, e) => { if (Math.Abs(e.NewValue - _grid.ThumbSize) >= 5) _grid.SetThumbSize((int)e.NewValue); };
        _zoom = zoom;
        DockPanel.SetDock(zoom, Dock.Right); status.Children.Add(zoom);
        var zoomIcon = new SymbolIcon { Symbol = SymbolRegular.ZoomIn16, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        zoomIcon.Res(ForegroundProperty, "MeslyMutedTextBrush");
        DockPanel.SetDock(zoomIcon, Dock.Right); status.Children.Add(zoomIcon);
        DockPanel.SetDock(_statusRight, Dock.Right); status.Children.Add(_statusRight);
        Grid.SetRow(sb, 3); root.Children.Add(sb);
        Content = root;

        ws.Session.Changed += () => Dispatcher.Invoke(Refresh);
        ws.SelectionChanged += () => Dispatcher.Invoke(RefreshSide);
        ws.Notice += text => Dispatcher.Invoke(() => _notice.Text = text);
        PreviewKeyDown += OnKey;
        AllowDrop = true;
        Drop += async (_, e) => { if (!e.Handled && e.Data.GetData(DataFormats.FileDrop) is string[] f) { e.Handled = true; await Guard(() => ImportAsync(f, null)); } };
        Closing += OnClosing;
        Refresh();
    }

    // ─────────────── Üst şerit ───────────────

    private UIElement BuildCommandBar()
    {
        _scanMenu.Opened += (_, _) => FillScanMenu();
        FillScanMenu();
        var scan = Ui.BigAction(SymbolRegular.Scan24, "Tara", () => _ = Guard(() => ScanAsync(Ws.Profiles.Default)), _scanMenu, "Varsayılan profille tara (Ctrl+Enter)", "Profil seç, toplu tarama");
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(scan);
        left.Children.Add(new Border { Width = 6 });
        left.Children.Add(Ui.Tool(SymbolRegular.DocumentAdd24, "Yeni tarama", NewScan, "Önceki sayfaları kapat, yeni belgeye başla (Ctrl+N)"));
        left.Children.Add(Ui.Tool(SymbolRegular.FolderOpen24, "İçe aktar", () => _ = Guard(ImportDialogAsync), "PDF ya da görüntü dosyası ekle (Ctrl+O)"));

        var mid = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        void Add(params UIElement[] els) { foreach (var e in els) mid.Children.Add(e); }
        Add(Ui.Tool(SymbolRegular.ArrowRotateCounterclockwise24, "Sola", () => Ws.Rotate(-1), "Sola döndür (Ctrl+←)"),
            Ui.Tool(SymbolRegular.ArrowRotateClockwise24, "Sağa", () => Ws.Rotate(1), "Sağa döndür (Ctrl+→)"),
            Ui.Tool(SymbolRegular.DocumentLandscape24, "Dik çevir", () => _ = Guard(Ws.AutoOrientAsync), "Yan ya da ters sayfaları otomatik dik çevir (Ctrl+R)"),
            Ui.Tool(SymbolRegular.Crop24, "Kırp", OpenCrop),
            Ui.Tool(SymbolRegular.ImageEdit24, "Görüntü", null, "Eğiklik, parlaklık, siyah-beyaz, böl, birleştir…", BuildImageMenu()),
            Ui.ToolSeparator(),
            Ui.Tool(SymbolRegular.ArrowUp24, "Yukarı", () => Ws.MoveUp(), "Seçili sayfaları yukarı taşı (Ctrl+↑)"),
            Ui.Tool(SymbolRegular.ArrowDown24, "Aşağı", () => Ws.MoveDown(), "Seçili sayfaları aşağı taşı (Ctrl+↓)"),
            Ui.Tool(SymbolRegular.ArrowSort24, "Sırala", null, "Elle çift taraf, ayır, ters çevir", BuildOrderMenu()),
            Ui.ToolSeparator(),
            Ui.Tool(SymbolRegular.TextGrammarWand24, "Metni tanı", () => _ = Guard(() => Ws.RecognizeAsync()), "Seçili (seçim yoksa tüm) sayfaların metnini tanı"),
            Ui.Tool(SymbolRegular.TextEditStyle24, "Metni düzelt", () => OpenOcrEditor(), "Tanınan metni sayfa üstünde düzelt (Ctrl+E)"),
            Ui.ToolSeparator());
        var del = Ui.Tool(SymbolRegular.Delete24, "Sil", () => Ws.Delete(), "Seçili sayfaları sil (Delete)");
        del.Res(ForegroundProperty, "MeslyDangerBrush");
        Add(del);

        var saveMenu = BuildSaveMenu();
        var save = Ui.BigAction(SymbolRegular.DocumentPdf24, "PDF kaydet", () => _ = Guard(() => SavePdfAsync(all: true)), saveMenu, "Tüm sayfaları aranabilir PDF olarak kaydet (Ctrl+S)", "Diğer kaydetme seçenekleri");
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_undo); right.Children.Add(_redo);
        right.Children.Add(Ui.Tool(SymbolRegular.Print24, "Yazdır", () => _ = Guard(PrintAsync), "Yazdır (Ctrl+P)"));
        right.Children.Add(Ui.Tool(SymbolRegular.Settings24, "Ayarlar", OpenSettings));
        right.Children.Add(new Border { Width = 8 });
        right.Children.Add(save);

        var dock = new Grid();
        dock.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dock.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dock.Children.Add(left);
        var midScroll = new ScrollViewer { Content = mid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(12, 0, 12, 0), PanningMode = PanningMode.HorizontalOnly };
        Grid.SetColumn(midScroll, 1); dock.Children.Add(midScroll);
        Grid.SetColumn(right, 2); dock.Children.Add(right);
        var b = new Border { Child = dock, Padding = new Thickness(14, 6, 14, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
        b.Res(Border.BackgroundProperty, "MeslyPanelBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        return b;
    }

    private void FillScanMenu()
    {
        _scanMenu.Items.Clear();
        var def = Ws.Profiles.Default;
        foreach (var p in Ws.Profiles.All)
        {
            var prof = p;
            var item = Ui.Item(p.Name, () => _ = Guard(() => ScanAsync(prof)), p.Name == def.Name ? "Ctrl+Enter" : null, bold: p.Name == def.Name);
            item.ToolTip = prof.Summary;
            _scanMenu.Items.Add(item);
        }
        _scanMenu.Items.Add(new Separator());
        _scanMenu.Items.Add(Ui.Item("Toplu tarama…", () => _ = Guard(BatchScanAsync), "Ctrl+B"));
        _scanMenu.Items.Add(Ui.Item("Sürücü penceresiyle tara", () => _ = Guard(() => ScanAsync(def with { UseDriverDialog = true }))));
        _scanMenu.Items.Add(new Separator());
        _scanMenu.Items.Add(Ui.Item("Yeni profil…", () => EditProfile(null)));
        _scanMenu.Items.Add(Ui.Item("Profilleri yönet…", ManageProfiles));
    }

    private static string SourceName(ScanSource s) => s switch { ScanSource.Flatbed => "Düz çekim", ScanSource.Feeder => "Belge besleyici", _ => "Çift taraflı besleyici" };

    /// <summary>Varsayılan profilin kâğıt kaynağını değiştiren menü (Daha fazla tara kartında).</summary>
    private ContextMenu BuildSourceMenu()
    {
        var def = Ws.Profiles.Default;
        void Set(ScanSource src)
        {
            var d = Ws.Profiles.Default;
            if (d.Source != src) { try { Ws.Profiles.Upsert(d with { Source = src }, d.Name); } catch (ArgumentException) { } }
            _grid.RefreshAddTile(); RefreshSide();
        }
        return Ui.Menu(
            Ui.Item("Düz çekim", () => Set(ScanSource.Flatbed), bold: def.Source == ScanSource.Flatbed),
            Ui.Item("Belge besleyici", () => Set(ScanSource.Feeder), bold: def.Source == ScanSource.Feeder),
            Ui.Item("Çift taraflı besleyici", () => Set(ScanSource.FeederDuplex), bold: def.Source == ScanSource.FeederDuplex));
    }

    private ContextMenu BuildImageMenu() => Ui.Menu(
        Ui.Item("Yönü düzelt (dik çevir)", () => _ = Guard(Ws.AutoOrientAsync), "Ctrl+R"),
        Ui.Item("Eğikliği düzelt", () => _ = Guard(Ws.DeskewAsync), "Ctrl+D"),
        Ui.Item("Özel açıyla döndür…", () => OpenAdjust(AdjustKind.Rotate)),
        Ui.Item("Parlaklık ve kontrast…", () => OpenAdjust(AdjustKind.BrightnessContrast)),
        Ui.Item("Siyah-beyaz…", () => OpenAdjust(AdjustKind.BlackWhite)),
        Ui.Item("Belge düzeltme…", () => OpenAdjust(AdjustKind.DocumentCorrection)),
        null,
        Ui.Item("Böl: sol / sağ", () => _ = Guard(() => Ws.SplitAsync(vertical: true))),
        Ui.Item("Böl: üst / alt", () => _ = Guard(() => Ws.SplitAsync(vertical: false))),
        Ui.Item("Birleştir: yan yana", () => _ = Guard(() => Ws.CombineAsync(horizontal: true))),
        Ui.Item("Birleştir: alt alta", () => _ = Guard(() => Ws.CombineAsync(horizontal: false))),
        Ui.Item("Sıkıştır…", OpenCompress),
        null,
        Ui.Item("Orijinale dön", () => _ = Guard(Ws.ResetAsync)));

    private ContextMenu BuildOrderMenu() => Ui.Menu(
        Ui.Item("Elle çift taraf…", OpenDuplex),
        Ui.Item("Ayır (tek sayfalar önde)", () => Ws.Deinterleave()),
        null,
        Ui.Item("Tümünü ters çevir", () => Ws.ReverseAll()),
        Ui.Item("Seçilileri ters çevir", () => Ws.ReverseSelected()));

    private ContextMenu BuildSaveMenu() => Ui.Menu(
        Ui.Item("Tümünü PDF kaydet", () => _ = Guard(() => SavePdfAsync(all: true)), "Ctrl+S", bold: true),
        Ui.Item("Seçilileri PDF kaydet", () => _ = Guard(() => SavePdfAsync(all: false))),
        Ui.Item("PDF ayarlarıyla kaydet…", () => _ = Guard(() => SavePdfAsync(all: Ws.Selection.Count == 0, withSettings: true))),
        null,
        Ui.Item("Görüntü olarak kaydet…", () => _ = Guard(SaveImagesAsync)),
        Ui.Item("Metni TXT kaydet…", SaveText),
        Ui.Item("E-posta ile gönder", () => _ = Guard(EmailAsync)),
        Ui.Item("Yazdır", () => _ = Guard(PrintAsync), "Ctrl+P"),
        null,
        Ui.Item("Tümünü temizle", ClearAll));

    private ContextMenu BuildTileMenu() => Ui.Menu(
        Ui.Item("Büyük görünüm", () => { if (Ws.SelectedIndices is { Count: > 0 } s) OpenViewer(s[0]); }, "Enter"),
        Ui.Item("Metni düzelt", () => OpenOcrEditor(), "Ctrl+E"),
        Ui.Item("Metni tanı", () => _ = Guard(() => Ws.RecognizeAsync())),
        null,
        Ui.Item("Sola döndür", () => Ws.Rotate(-1)),
        Ui.Item("Sağa döndür", () => Ws.Rotate(1)),
        Ui.Item("Kırp…", () => OpenCrop()),
        Ui.Item("Orijinale dön", () => _ = Guard(Ws.ResetAsync)),
        null,
        Ui.Item("Seçilileri PDF kaydet", () => _ = Guard(() => SavePdfAsync(all: false))),
        Ui.Item("Sil", () => Ws.Delete(), "Delete"));

    // ─────────────── Boş ekran ve ilerleme ───────────────

    private UIElement BuildEmpty()
    {
        var icon = new Border { Width = 72, Height = 72, CornerRadius = new CornerRadius(18), HorizontalAlignment = HorizontalAlignment.Center, Child = new SymbolIcon { Symbol = SymbolRegular.Scan24, FontSize = 36 } };
        icon.Res(Border.BackgroundProperty, "MeslyAccentSoftBrush");
        ((SymbolIcon)icon.Child).Res(ForegroundProperty, "MeslyAccentBrush");
        var h = Ui.Text("Kâğıdı tarayıcıya koyun", 24, FontWeights.SemiBold); h.HorizontalAlignment = HorizontalAlignment.Center;
        var p = Ui.Muted("Tara'ya basın; sayfalar burada görünür. Sıralayın, düzeltin, metni tanıtın ve aranabilir PDF olarak kaydedin.", 14, wrap: true);
        p.TextAlignment = TextAlignment.Center; p.HorizontalAlignment = HorizontalAlignment.Center;
        var scan = Ui.Primary("Tara", () => _ = Guard(() => ScanAsync(Ws.Profiles.Default)), SymbolRegular.Scan24);
        scan.Height = 44; scan.Padding = new Thickness(22, 0, 22, 0); scan.FontSize = 14;
        var sources = BuildSourcePicker(scan);
        var pick = Ui.Secondary("Profil seç", () => { _scanMenu.PlacementTarget = scan; _scanMenu.IsOpen = true; FillScanMenu(); });
        pick.Height = 44; pick.FontSize = 14;
        var buttons = Ui.Row(12, scan, pick); buttons.HorizontalAlignment = HorizontalAlignment.Center;
        var dropText = Ui.Text("ya da PDF ve görüntüleri buraya sürükleyin", 14, FontWeights.SemiBold); dropText.HorizontalAlignment = HorizontalAlignment.Center;
        var pickFile = Ui.Flat("Dosya seç", () => _ = Guard(ImportDialogAsync)); pickFile.HorizontalAlignment = HorizontalAlignment.Center;
        pickFile.Res(ForegroundProperty, "MeslyAccentBrush");
        var types = Ui.Muted("PDF, JPG, PNG, TIFF, BMP", 13); types.HorizontalAlignment = HorizontalAlignment.Center;
        var drop = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14), Padding = new Thickness(24), Child = Ui.Col(4, dropText, types, pickFile) };
        drop.Res(Border.BorderBrushProperty, "MeslyBorderBrush").Res(Border.BackgroundProperty, "MeslyPanelBrush");
        var col = Ui.Col(22, icon, Ui.Col(10, h, p), sources, buttons, drop);
        col.MaxWidth = 600; col.HorizontalAlignment = HorizontalAlignment.Center; col.VerticalAlignment = VerticalAlignment.Center;
        var g = new Grid(); g.Res(Panel.BackgroundProperty, "MeslyCanvasBrush");
        g.Children.Add(col);
        return g;
    }

    /// <summary>Kâğıt kaynağı seçimi (düz çekim / belge besleyici / çift taraflı besleyici); varsayılan profile yazılır.</summary>
    private UIElement BuildSourcePicker(Button scan)
    {
        var defs = new (ScanSource Src, string Title, string Sub, SymbolRegular Icon)[]
        {
            (ScanSource.Flatbed, "Düz çekim", "Tek sayfa, cam üstünden", SymbolRegular.Scan24),
            (ScanSource.Feeder, "Belge besleyici", "Deste halinde, tek yüz", SymbolRegular.DocumentCopy24),
            (ScanSource.FeederDuplex, "Çift taraflı besleyici", "Deste, iki yüz birden", SymbolRegular.DocumentMultiple24),
        };
        var cards = new List<Border>();
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        void Paint()
        {
            var cur = Ws.Profiles.Default.Source;
            for (int i = 0; i < cards.Count; i++)
            {
                bool on = defs[i].Src == cur;
                cards[i].BorderThickness = new Thickness(on ? 2 : 1);
                cards[i].Res(Border.BorderBrushProperty, on ? "MeslyAccentBrush" : "MeslyBorderBrush").Res(Border.BackgroundProperty, on ? "MeslyAccentSoftBrush" : "MeslyPanelBrush");
                ((SymbolIcon)((StackPanel)cards[i].Child).Children[0]).Res(ForegroundProperty, on ? "MeslyAccentBrush" : "MeslyMutedTextBrush");
                System.Windows.Automation.AutomationProperties.SetItemStatus(cards[i], on ? "seçili" : "");
            }
            scan.Content = $"Tara · {defs.First(d => d.Src == cur).Title}";
        }
        foreach (var d in defs)
        {
            var title = Ui.Text(d.Title, 13, FontWeights.SemiBold); title.HorizontalAlignment = HorizontalAlignment.Center;
            var sub = Ui.Muted(d.Sub, 12); sub.HorizontalAlignment = HorizontalAlignment.Center;
            var ic = new SymbolIcon { Symbol = d.Icon, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center };
            var card = new Border { MinHeight = 76, Padding = new Thickness(12), Margin = new Thickness(5, 0, 5, 0), CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand, Child = Ui.Col(6, ic, title, sub), Focusable = true };
            System.Windows.Automation.AutomationProperties.SetName(card, d.Title);
            var src = d.Src;
            void Pick()
            {
                var def = Ws.Profiles.Default;
                if (def.Source != src) { try { Ws.Profiles.Upsert(def with { Source = src }, def.Name); } catch (ArgumentException) { } }
                Paint(); RefreshSide();
            }
            card.MouseLeftButtonUp += (_, _) => Pick();
            card.KeyDown += (_, e) => { if (e.Key is Key.Space or Key.Enter) { Pick(); e.Handled = true; } };
            cards.Add(card); grid.Children.Add(card);
        }
        Paint();
        var label = Ui.Text("Kâğıt nereden taransın?", 13, FontWeights.SemiBold); label.HorizontalAlignment = HorizontalAlignment.Center;
        grid.Margin = new Thickness(-5, 0, -5, 0);
        return Ui.Col(10, label, grid);
    }

    private Border BuildBusy()
    {
        var card = Ui.Card(Ui.Col(0, _busyTitle, _busyStatus, _busyBar, new Border { Height = 16 }, _busyCancel), new Thickness(24));
        card.Width = 420; card.HorizontalAlignment = HorizontalAlignment.Center; card.VerticalAlignment = VerticalAlignment.Center;
        _busyCancel.HorizontalAlignment = HorizontalAlignment.Right;
        _busyStatus.Margin = new Thickness(0, 4, 0, 0);
        return new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0x16, 0x1A, 0x21)), Child = card, Visibility = Visibility.Collapsed };
    }

    private int _busyDepth;

    public async Task<T> RunAsync<T>(string title, Func<IProgress<double>, IProgress<string>, CancellationToken, Task<T>> work, bool cancellable = true)
    {
        var cts = new CancellationTokenSource();
        var outer = _busyCts;
        _busyCts = cts; _busyDepth++;
        _busyTitle.Text = title; _busyStatus.Text = ""; _busyBar.Value = 0; _busyBar.IsIndeterminate = true;
        _busyCancel.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        _busy.Visibility = Visibility.Visible;
        var progress = new Progress<double>(v => { _busyBar.IsIndeterminate = false; _busyBar.Value = Math.Clamp(v, 0, 1); });
        var status = new Progress<string>(s => _busyStatus.Text = s);
        try { return await work(progress, status, cts.Token); }
        finally
        {
            _busyDepth--; _busyCts = outer;
            if (_busyDepth == 0) _busy.Visibility = Visibility.Collapsed;
            cts.Dispose();
        }
    }

    // ─────────────── Yenileme ───────────────

    private void Refresh()
    {
        bool empty = Ws.Pages.Count == 0;
        _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _work.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _undo.IsEnabled = Ws.Session.CanUndo; _redo.IsEnabled = Ws.Session.CanRedo;
        RefreshSide();
    }

    private void RefreshSide()
    {
        var def = Ws.Profiles.Default;
        _statusLeft.Text = $"{def.Name}  ·  {def.Dpi} dpi  ·  {ScanProfile.ColorName(def.Color)}  ·  {SourceName(def.Source)}";
        int ocrDone = Ws.Pages.Count(p => p.Ocr is not null);
        _statusRight.Text = Ws.Pages.Count == 0 ? "" : $"{Ws.Pages.Count} sayfa   ·   {Ws.Selection.Count} seçili   ·   metin {ocrDone}/{Ws.Pages.Count}" + (Ws.Session.Dirty ? "   ·   kaydedilmedi" : "");
        Title = Ws.Session.Dirty && Ws.Pages.Count > 0 ? "MEBB Pdf Reader •" : "MEBB Pdf Reader";

        _side.Children.Clear();
        var sel = Ws.SelectedPages;
        if (Ws.Pages.Count == 0) return;
        if (sel.Count == 1)
        {
            var p = sel[0];
            int idx = Ws.Pages.IndexOf(p);
            var head = new DockPanel();
            head.Children.Add(Ui.Text($"Sayfa {idx + 1}", 16, FontWeights.SemiBold));
            var of = Ui.Muted($"/ {Ws.Pages.Count}", 13); of.Margin = new Thickness(6, 2, 0, 0); head.Children.Add(of);
            _side.Children.Add(head);
            // Önizleme
            var img = new Image { Stretch = Stretch.Uniform, MaxHeight = 300 };
            var prev = new Border { Margin = new Thickness(0, 12, 0, 14), Padding = new Thickness(10), CornerRadius = new CornerRadius(8), Child = img, Cursor = Cursors.Hand, ToolTip = "Büyük görünüm (Enter)" };
            prev.Res(Border.BackgroundProperty, "MeslyCanvasBrush");
            prev.MouseLeftButtonUp += (_, _) => OpenViewer(Ws.Pages.IndexOf(Ws.Pages.FirstOrDefault(x => x.Id == p.Id) ?? p));
            var thumbPath = Ws.Session.ThumbPathOf(p.ImageFile);
            var fullPath = Ws.Session.PathOf(p.ImageFile);
            int turns = p.QuarterTurns;
            _ = Task.Run(() => { try { return WpfPageCodec.Thumbnail(File.Exists(thumbPath) ? thumbPath : fullPath, turns, 560); } catch { return null; } })
                .ContinueWith(t => Dispatcher.BeginInvoke(() => img.Source = t.Result), TaskScheduler.Default);
            _side.Children.Add(prev);
            var mm = (w: p.DisplayWidth / (double)p.Dpi * 25.4, h: p.DisplayHeight / (double)p.Dpi * 25.4);
            _side.Children.Add(Ui.Property("Kâğıt", PaperName(mm.w, mm.h)));
            _side.Children.Add(Ui.Property("Çözünürlük", $"{p.Dpi} dpi  ·  {p.DisplayWidth}×{p.DisplayHeight}"));
            _side.Children.Add(Ui.Property("Biçim", (p.Format == PageImageFormat.Png ? "PNG (kayıpsız)" : "JPEG") + (p.Edited ? "  ·  düzenlendi" : "")));
            var card = OcrCard(p);
            ((FrameworkElement)card).Margin = new Thickness(0, 14, 0, 14);
            _side.Children.Add(card);
            _side.Children.Add(Ui.Caps("İşlemler"));
            var actions = Ui.Col(0,
                Ui.ActionRow(SymbolRegular.Eye24, "Büyük görünüm", () => OpenViewer(idx)),
                Ui.ActionRow(SymbolRegular.Crop24, "Kırp", OpenCrop),
                Ui.ActionRow(SymbolRegular.ArrowReset24, "Orijinale dön", () => _ = Guard(Ws.ResetAsync)),
                Ui.ActionRow(SymbolRegular.Delete24, "Sil", () => Ws.Delete()));
            actions.Margin = new Thickness(-8, 6, -8, 0);
            _side.Children.Add(actions);
        }
        else
        {
            _side.Children.Add(Ui.Text(sel.Count == 0 ? $"{Ws.Pages.Count} sayfa" : $"{sel.Count} sayfa seçili", 16, FontWeights.SemiBold));
            var hint = Ui.Muted(sel.Count == 0 ? "Komutlar seçim yokken tüm sayfalara uygulanır. Sayfayı seçmek için tıklayın; Ctrl ve Shift ile birden çok sayfa seçin." : "Komutlar seçili sayfalara uygulanır. Sürükleyerek yerlerini değiştirebilirsiniz.", 12.5, wrap: true);
            hint.Margin = new Thickness(0, 6, 0, 16);
            _side.Children.Add(hint);
            int review = Ws.PagesNeedingReview;
            if (review > 0)
            {
                var btn = Ui.Primary("Kontrol etmeye başla", () => OpenOcrEditor(Ws.Pages.FindIndex(p => p.Ocr is not null && !p.OcrChecked && OcrText.SuspiciousCount(p.Ocr) > 0)));
                btn.HorizontalAlignment = HorizontalAlignment.Stretch;
                _side.Children.Add(Ui.Card(Ui.Col(10, Ui.Text($"{review} sayfa kontrol bekliyor", 13, FontWeights.SemiBold, "MeslyWarnTextBrush"),
                    Ui.Muted("Emin olunamayan sözcükleri sayfa üstünde düzeltin.", 12, wrap: true), btn), null, "MeslyWarnSoftBrush", "MeslyWarnBorderBrush"));
            }
            int notRead = Ws.Pages.Count(p => p.Ocr is null);
            if (notRead > 0)
            {
                var btn = Ui.Secondary($"{notRead} sayfanın metnini tanı", () => _ = Guard(() => Ws.RecognizeAsync(Enumerable.Range(0, Ws.Pages.Count).ToList(), onlyMissing: true)));
                btn.HorizontalAlignment = HorizontalAlignment.Stretch; btn.Margin = new Thickness(0, 12, 0, 0);
                _side.Children.Add(btn);
            }
        }
    }

    private UIElement OcrCard(PageState p)
    {
        if (p.Ocr is null)
            return Ui.Card(Ui.Col(10, Ui.Text("Metin tanınmadı", 13, FontWeights.SemiBold), Ui.Muted("Aranabilir PDF için sayfanın metnini tanıtın.", 12, wrap: true),
                Ui.Secondary("Metni tanı", () => _ = Guard(() => Ws.RecognizeAsync(new[] { Ws.Pages.IndexOf(p) })))));
        int sus = OcrText.SuspiciousCount(p.Ocr);
        if (sus > 0 && !p.OcrChecked)
        {
            var head = new DockPanel();
            head.Children.Add(Ui.Text("Metin tanıma", 13, FontWeights.SemiBold));
            var count = Ui.Text($"{sus} şüpheli sözcük", 12, null, "MeslyWarnTextBrush"); count.HorizontalAlignment = HorizontalAlignment.Right; head.Children.Add(count);
            var btn = Ui.Primary("Metni düzelt", () => OpenOcrEditor()); btn.Appearance = ControlAppearance.Dark; btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            return Ui.Card(Ui.Col(10, head, btn), null, "MeslyWarnSoftBrush", "MeslyWarnBorderBrush");
        }
        var open = Ui.Secondary("Metni görüntüle", () => OpenOcrEditor()); open.HorizontalAlignment = HorizontalAlignment.Stretch;
        return Ui.Card(Ui.Col(10, Ui.Text("Metin tanındı", 13, FontWeights.SemiBold, "MeslyAccentBrush"), Ui.Muted($"{p.Ocr.Words.Count} sözcük" + (p.OcrChecked ? " · kontrol edildi" : ""), 12), open));
    }

    private static UIElement Legend(string brush, string text)
    {
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
        dot.Res(Border.BackgroundProperty, brush);
        return Ui.Row(8, dot, Ui.Text(text, 12, null, "MeslyMutedTextBrush"));
    }

    private static string PaperName(double wmm, double hmm)
    {
        foreach (var ps in PaperSize.Standard)
            if (Math.Abs(ps.WidthMm - wmm) < 6 && Math.Abs(ps.HeightMm - hmm) < 6 || Math.Abs(ps.WidthMm - hmm) < 6 && Math.Abs(ps.HeightMm - wmm) < 6) return ps.Name;
        return $"{wmm:0}×{hmm:0} mm";
    }

    // ─────────────── Klavye ───────────────

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_busy.Visibility == Visibility.Visible) { if (e.Key == Key.Escape) _busyCts?.Cancel(); e.Handled = true; return; }
        if (e.OriginalSource is System.Windows.Controls.TextBox) return;
        var m = Keyboard.Modifiers;
        bool ctrl = m.HasFlag(ModifierKeys.Control), shift = m.HasFlag(ModifierKeys.Shift);
        bool h = true;
        switch (e.Key)
        {
            case Key.Enter when ctrl: _ = Guard(() => ScanAsync(Ws.Profiles.Default)); break;
            case Key.B when ctrl: _ = Guard(BatchScanAsync); break;
            case Key.O when ctrl: _ = Guard(ImportDialogAsync); break;
            case Key.N when ctrl: NewScan(); break;
            case Key.S when ctrl: _ = Guard(() => SavePdfAsync(all: true)); break;
            case Key.P when ctrl: _ = Guard(PrintAsync); break;
            case Key.Z when ctrl: Ws.Session.Undo(); break;
            case Key.Y when ctrl: Ws.Session.Redo(); break;
            case Key.A when ctrl: Ws.SelectAll(); break;
            case Key.D when ctrl: _ = Guard(Ws.DeskewAsync); break;
            case Key.R when ctrl: _ = Guard(Ws.AutoOrientAsync); break;
            case Key.E when ctrl: OpenOcrEditor(); break;
            case Key.Delete: Ws.Delete(); break;
            case Key.Escape: Ws.ClearSelection(); break;
            case Key.Up when ctrl: Ws.MoveUp(); break;
            case Key.Down when ctrl: Ws.MoveDown(); break;
            case Key.Left when ctrl: Ws.Rotate(-1); break;
            case Key.Right when ctrl: Ws.Rotate(1); break;
            case Key.Left: _grid.MoveFocus(-1, shift); break;
            case Key.Right: _grid.MoveFocus(1, shift); break;
            case Key.Up: _grid.MoveFocus(-_grid.Columns, shift); break;
            case Key.Down: _grid.MoveFocus(_grid.Columns, shift); break;
            case Key.Enter: if (Ws.SelectedIndices is { Count: > 0 } s) OpenViewer(s[0]); break;
            case Key.OemPlus or Key.Add when ctrl: _grid.SetThumbSize(_grid.ThumbSize + 30); if (_zoom is not null) _zoom.Value = _grid.ThumbSize; break;
            case Key.OemMinus or Key.Subtract when ctrl: _grid.SetThumbSize(_grid.ThumbSize - 30); if (_zoom is not null) _zoom.Value = _grid.ThumbSize; break;
            default: h = false; break;
        }
        e.Handled = h;
    }

    // ─────────────── Yeni tarama ───────────────

    /// <summary>
    /// Açılışta önceki oturum geri geldiyse üstte gösterilir: kullanıcı ya kaldığı yerden devam eder
    /// ya da tek tıkla önceki sayfaları kapatıp yeni taramaya başlar.
    /// </summary>
    private Border BuildRestoredBar()
    {
        var icon = Ui.Icon(SymbolRegular.History24, 20); icon.Res(ForegroundProperty, "MeslyInfoBrush"); icon.VerticalAlignment = VerticalAlignment.Center;
        var sub = Ui.Muted("Bunlar önceki çalışmanızdan kalan sayfalar. Yeni bir belge taramak için öncekileri kapatın.", 12);
        var texts = Ui.Col(2, _restoredText, sub); texts.VerticalAlignment = VerticalAlignment.Center; texts.Margin = new Thickness(12, 0, 16, 0);
        var fresh = Ui.Primary("Yeni tarama başlat", NewScan, SymbolRegular.DocumentAdd24);
        var keep = Ui.Secondary("Devam et", () => _restoredBar.Visibility = Visibility.Collapsed);
        var buttons = Ui.Row(8, keep, fresh); buttons.VerticalAlignment = VerticalAlignment.Center;
        var dock = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(icon); dock.Children.Add(buttons); dock.Children.Add(texts);
        var b = new Border { Child = dock, Padding = new Thickness(20, 12, 20, 12), BorderThickness = new Thickness(0, 0, 0, 1), Visibility = Visibility.Collapsed };
        b.Res(Border.BackgroundProperty, "MeslyInfoSoftBrush").Res(Border.BorderBrushProperty, "MeslyBorderBrush");
        return b;
    }

    /// <summary>Program açılınca çağrılır: önceki oturumdan sayfa geldiyse şeridi gösterir.</summary>
    public void ShowRestoredBanner()
    {
        if (Ws.Pages.Count == 0) return;
        var when = Ws.Session.LastModified is { } t ? $" ({t:d MMMM HH:mm})" : "";
        _restoredText.Text = $"Önceki taramanızdan {Ws.Pages.Count} sayfa açıldı{when}.";
        _restoredBar.Visibility = Visibility.Visible;
    }

    /// <summary>Önceki sayfaları kapatıp başlangıç ekranına (kaynak seçimi + Tara) döner. Kaydedilmemiş sayfa varsa sorar.</summary>
    private void NewScan()
    {
        if (Ws.Pages.Count > 0)
        {
            if (Ws.Session.Dirty && !MessageDialog.Confirm("Yeni tarama",
                    $"Ekrandaki {Ws.Pages.Count} sayfa henüz PDF olarak kaydedilmedi. Yeni taramaya başlarsanız bu sayfalar silinir.",
                    "Sil ve yeni başla", "Vazgeç")) return;
            Ws.ClearAll();
        }
        _restoredBar.Visibility = Visibility.Collapsed;
        _notice.Text = "Yeni tarama: kaynağı seçip Tara'ya basın.";
    }

    // ─────────────── Kapanış ───────────────

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_confirmedClose || Ws.Pages.Count == 0 || !Ws.Session.Dirty) { Cleanup(); return; }
        if (Ws.Settings.KeepSession) { Cleanup(); return; } // sayfalar sonraki açılışta geri gelir
        if (!MessageDialog.Confirm("Kaydedilmemiş sayfalar", $"{Ws.Pages.Count} sayfa kaydedilmedi. Kapatırsanız silinecek.", "Kapat ve sil", "Vazgeç"))
        { e.Cancel = true; return; }
        _confirmedClose = true;
        Ws.ClearAll();
        Cleanup();
    }

    private void Cleanup()
    {
        if (!Ws.Settings.KeepSession) { Ws.Session.Clear(); return; }
        try { Ws.Session.Flush(); Ws.Session.CollectGarbage(); } catch { }
    }

    // ─────────────── Hata yakalama ───────────────

    /// <summary>Komutların ortak hata gösterimi: iptal sessiz, diğer hatalar açıklamasıyla gösterilir.</summary>
    public async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { _notice.Text = "İşlem iptal edildi."; }
        catch (ScanException ex) { MessageDialog.Show("Tarama yapılamadı", ex.Message, MessageKind.Error); }
        catch (OcrException ex) { MessageDialog.Show("Metin tanınamadı", ex.Message, MessageKind.Error); }
        catch (PdfException ex) { MessageDialog.Show("PDF işlemi yapılamadı", ex.Message, MessageKind.Error); }
        catch (IOException ex) { MessageDialog.Show("Dosya işlemi yapılamadı", ex.Message, MessageKind.Error); }
        catch (UnauthorizedAccessException ex) { MessageDialog.Show("Erişim reddedildi", ex.Message, MessageKind.Error); }
        catch (Exception ex)
        {
            Log.Error("Komut hatası", ex);
            MessageDialog.Show("Beklenmeyen hata", ex.Message, MessageKind.Error, ex.ToString());
        }
    }
}
