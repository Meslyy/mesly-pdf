using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using MenuItem = System.Windows.Controls.MenuItem;

namespace MeslyPdfReader.App.Shell;

/// <summary>Arayüz yapı taşları: tasarımdaki ölçüler (düğme 36 px, köşe 8 px, yazı 13 px) tek yerden gelir.</summary>
public static class Ui
{
    public const double ButtonHeight = 36;
    public const double Gap = 8;

    public static T Res<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement { e.SetResourceReference(p, key); return e; }

    public static TextBlock Text(string text, double size = 13, FontWeight? weight = null, string brush = "MeslyTextBrush", bool wrap = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Muted(string text, double size = 12, bool wrap = false) => Text(text, size, null, "MeslyMutedTextBrush", wrap);

    public static TextBlock Caps(string text) { var t = Muted(text.ToUpper(new System.Globalization.CultureInfo("tr-TR")), 11); t.FontWeight = FontWeights.SemiBold; return t; }

    public static SymbolIcon Icon(SymbolRegular s, double size = 16) => new() { Symbol = s, FontSize = size };

    private static Button Base(string? text, SymbolRegular? icon, Action? click, string? tip)
    {
        var b = new Button { Height = ButtonHeight, Padding = new Thickness(text is null ? 0 : 12, 0, text is null ? 0 : 12, 0), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        if (text is not null) b.Content = text;
        if (icon is { } ic) b.Icon = Icon(ic);
        if (text is null) { b.Width = ButtonHeight; b.ToolTip = tip; System.Windows.Automation.AutomationProperties.SetName(b, tip ?? ""); }
        else if (tip is not null) b.ToolTip = tip;
        if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    public static Button Primary(string text, Action? click = null, SymbolRegular? icon = null) { var b = Base(text, icon, click, null); b.Appearance = ControlAppearance.Primary; b.FontWeight = FontWeights.SemiBold; return b; }
    public static Button Secondary(string text, Action? click = null, SymbolRegular? icon = null, string? tip = null) { var b = Base(text, icon, click, tip); b.Appearance = ControlAppearance.Secondary; return b; }
    public static Button Flat(string text, Action? click = null, SymbolRegular? icon = null, string? tip = null) { var b = Base(text, icon, click, tip); b.Appearance = ControlAppearance.Transparent; return b; }
    public static Button IconButton(SymbolRegular icon, string tip, Action click) { var b = Base(null, icon, click, tip); b.Appearance = ControlAppearance.Transparent; return b; }
    public static Button Danger(string text, Action? click = null) { var b = Base(text, null, click, null); b.Appearance = ControlAppearance.Danger; return b; }

    /// <summary>Şerit aracı: simge üstte, ad altta (tüm komutlarda aynı ölçü: 64×56).</summary>
    public static Button Tool(SymbolRegular icon, string label, Action? click, string? tip = null, ContextMenu? menu = null)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new SymbolIcon { Symbol = icon, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center });
        var lbl = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        lbl.Children.Add(new TextBlock { Text = label, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis });
        if (menu is not null) lbl.Children.Add(new SymbolIcon { Symbol = SymbolRegular.ChevronDown12, FontSize = 9, Margin = new Thickness(3, 2, 0, 0) });
        sp.Children.Add(lbl);
        var b = new Button { Appearance = ControlAppearance.Transparent, Content = sp, MinWidth = 62, Height = 56, Padding = new Thickness(8, 4, 8, 4), ToolTip = tip ?? label, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        if (menu is not null) AttachMenu(b, menu);
        else if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Şeritteki gruplar arasındaki ince ayraç.</summary>
    public static Border ToolSeparator()
    {
        var b = new Border { Width = 1, Height = 40, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, "MeslyBorderBrush");
        return b;
    }

    /// <summary>Vurgulu büyük eylem (Tara, PDF kaydet): simge + ad, sağında menü oku.</summary>
    public static Border BigAction(SymbolRegular icon, string label, Action click, ContextMenu menu, string tip, string arrowTip)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new SymbolIcon { Symbol = icon, FontSize = 22, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
        var main = new Button { Appearance = ControlAppearance.Primary, Content = sp, Height = 44, Padding = new Thickness(16, 0, 14, 0), CornerRadius = new CornerRadius(8, 0, 0, 8), ToolTip = tip };
        main.Click += (_, _) => click();
        System.Windows.Automation.AutomationProperties.SetName(main, label);
        var arrow = new Button { Appearance = ControlAppearance.Primary, Width = 32, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(0, 8, 8, 0), Margin = new Thickness(1, 0, 0, 0), Content = new SymbolIcon { Symbol = SymbolRegular.ChevronDown12, FontSize = 12 }, ToolTip = arrowTip };
        System.Windows.Automation.AutomationProperties.SetName(arrow, arrowTip);
        AttachMenu(arrow, menu);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(main); row.Children.Add(arrow);
        return new Border { Child = row };
    }

    /// <summary>Etiket – değer satırı (sağ paneldeki özellikler).</summary>
    public static Grid Property(string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(Muted(label, 12.5));
        var v = Text(value, 12.5); Grid.SetColumn(v, 1); g.Children.Add(v);
        return g;
    }

    /// <summary>Sağ paneldeki sola hizalı eylem satırı.</summary>
    public static Button ActionRow(SymbolRegular icon, string label, Action click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new SymbolIcon { Symbol = icon, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = label, FontSize = 13, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Appearance = ControlAppearance.Transparent, Content = sp, Height = 34, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 0, 8, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Açılır menülü düğme: tıklayınca altında menü açılır.</summary>
    public static Button MenuButton(string text, ContextMenu menu, SymbolRegular? icon = null, ControlAppearance appearance = ControlAppearance.Transparent, string? tip = null)
    {
        var b = Base(text, icon, null, tip);
        b.Appearance = appearance;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new SymbolIcon { Symbol = SymbolRegular.ChevronDown12, FontSize = 10, Margin = new Thickness(6, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        b.Content = row;
        AttachMenu(b, menu);
        return b;
    }

    public static void AttachMenu(FrameworkElement owner, ContextMenu menu)
    {
        menu.PlacementTarget = owner;
        menu.Placement = PlacementMode.Bottom;
        if (owner is System.Windows.Controls.Primitives.ButtonBase bb) bb.Click += (_, _) => { menu.PlacementTarget = owner; menu.IsOpen = true; };
    }

    /// <summary>Sol: ana eylem, sağ: ok ile menü (Tara ▾, PDF kaydet ▾).</summary>
    public static Border Split(Button main, ContextMenu menu, string arrowTip, ControlAppearance appearance)
    {
        main.Appearance = appearance;
        main.CornerRadius = new CornerRadius(6, 0, 0, 6);
        var arrow = new Button { Appearance = appearance, Width = 30, Height = ButtonHeight, Padding = new Thickness(0), CornerRadius = new CornerRadius(0, 6, 6, 0), Content = new SymbolIcon { Symbol = SymbolRegular.ChevronDown12, FontSize = 11 }, ToolTip = arrowTip, Margin = new Thickness(1, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(arrow, arrowTip);
        AttachMenu(arrow, menu);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(main); row.Children.Add(arrow);
        return new Border { Child = row };
    }

    public static MenuItem Item(string header, Action click, string? gesture = null, SymbolRegular? icon = null, bool bold = false)
    {
        var m = new MenuItem { Header = header, InputGestureText = gesture ?? "", FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, MinHeight = 32 };
        if (icon is { } i) m.Icon = Icon(i);
        m.Click += (_, _) => click();
        return m;
    }

    public static ContextMenu Menu(params object?[] items)
    {
        var c = new ContextMenu { MinWidth = 240 };
        foreach (var i in items)
            switch (i)
            {
                case null: c.Items.Add(new Separator()); break;
                default: c.Items.Add(i); break;
            }
        return c;
    }

    /// <summary>İnce gri zeminli düğme grubu (şeritteki üç grup).</summary>
    public static Border Group(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) row.Children.Add(c);
        var b = new Border { Padding = new Thickness(2), CornerRadius = new CornerRadius(9), Child = row, Margin = new Thickness(4, 0, 4, 0) };
        b.SetResourceReference(Border.BackgroundProperty, "MeslyStripBrush");
        return b;
    }

    public static Border Card(UIElement child, Thickness? padding = null, string bg = "MeslyPanelBrush", string border = "MeslyBorderBrush")
    {
        var b = new Border { Child = child, Padding = padding ?? new Thickness(12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        b.SetResourceReference(Border.BorderBrushProperty, border);
        return b;
    }

    public static StackPanel Col(double gap, params UIElement[] children)
    {
        var s = new StackPanel();
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] is FrameworkElement fe && i > 0) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + gap, fe.Margin.Right, fe.Margin.Bottom);
            s.Children.Add(children[i]);
        }
        return s;
    }

    public static StackPanel Row(double gap, params UIElement[] children)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i] is FrameworkElement fe && i > 0) fe.Margin = new Thickness(fe.Margin.Left + gap, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
            s.Children.Add(children[i]);
        }
        return s;
    }

    /// <summary>Etiket + denetim (diyaloglardaki alanlar).</summary>
    public static StackPanel Field(string label, UIElement control)
    {
        var l = Text(label, 13, FontWeights.SemiBold);
        l.Margin = new Thickness(0, 0, 0, 6);
        var s = new StackPanel();
        s.Children.Add(l); s.Children.Add(control);
        return s;
    }

    /// <summary>Tek seçimli düğme şeridi (Cam | Besleyici | Çift taraf).</summary>
    public static (Border View, Func<int> Get, Action<int> Set) Segmented(IReadOnlyList<string> options, int selected, Action<int>? changed = null)
    {
        var grid = new UniformGrid { Rows = 1 };
        var buttons = new List<ToggleButton>();
        int current = selected;
        void Paint()
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                buttons[i].IsChecked = i == current;
                buttons[i].FontWeight = i == current ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        for (int i = 0; i < options.Count; i++)
        {
            int k = i;
            var t = new ToggleButton { Content = options[i], Height = 30, Margin = new Thickness(1), FontSize = 13, Padding = new Thickness(8, 0, 8, 0) };
            t.Click += (_, _) => { current = k; Paint(); changed?.Invoke(k); };
            buttons.Add(t); grid.Children.Add(t);
        }
        Paint();
        var b = new Border { Child = grid, Padding = new Thickness(2), CornerRadius = new CornerRadius(9) };
        b.SetResourceReference(Border.BackgroundProperty, "MeslyStripBrush");
        return (b, () => current, v => { current = v; Paint(); });
    }

    public static Wpf.Ui.Controls.TextBox Input(string value = "", string? placeholder = null)
    {
        var t = new Wpf.Ui.Controls.TextBox { Text = value, Height = ButtonHeight, FontSize = 13, PlaceholderText = placeholder ?? "", VerticalContentAlignment = VerticalAlignment.Center };
        return t;
    }

    public static (StackPanel View, Slider Slider) Slider(string label, double min, double max, double value, Func<double, string> format, Action<double>? changed = null)
    {
        var s = new System.Windows.Controls.Slider { Minimum = min, Maximum = max, Value = value, IsSnapToTickEnabled = true, TickFrequency = 1 };
        var v = Muted(format(value), 13);
        var head = new DockPanel();
        var l = Text(label, 13, FontWeights.SemiBold); head.Children.Add(l);
        DockPanel.SetDock(v, Dock.Right); head.Children.Insert(0, v); v.HorizontalAlignment = HorizontalAlignment.Right;
        s.ValueChanged += (_, e) => { v.Text = format(e.NewValue); changed?.Invoke(e.NewValue); };
        var p = new StackPanel(); p.Children.Add(head); s.Margin = new Thickness(0, 6, 0, 0); p.Children.Add(s);
        return (p, s);
    }

    public static ToggleSwitch Switch(bool value) => new() { IsChecked = value };

    /// <summary>Açıklamalı aç/kapa satırı (profil penceresindeki otomatik işlemler).</summary>
    public static (Grid View, ToggleSwitch Switch) SwitchRow(string title, string description, bool value)
    {
        var g = new Grid { MinHeight = 44, Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Text(title, 13, FontWeights.Medium));
        texts.Children.Add(Muted(description, 12, wrap: true));
        g.Children.Add(texts);
        var sw = Switch(value); sw.VerticalAlignment = VerticalAlignment.Center; sw.Margin = new Thickness(12, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(sw, title);
        Grid.SetColumn(sw, 1); g.Children.Add(sw);
        return (g, sw);
    }

    public static Border Separator(bool vertical = true)
    {
        var b = vertical ? new Border { Width = 1, Height = 24, Margin = new Thickness(6, 0, 6, 0) } : new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8) };
        b.SetResourceReference(Border.BackgroundProperty, "MeslyBorderBrush");
        return b;
    }
}
