using System.Text.Json;
using MeslyPdfReader.Core;

namespace MeslyPdfReader.Scan;

/// <summary>Tarama profili: aygıt + tarama ayarları + taramadan sonra otomatik işlemler.</summary>
public sealed record ScanProfile
{
    public string Name { get; init; } = "Varsayılan";
    public string? DeviceId { get; init; }
    public string? DeviceName { get; init; }
    public ScanSource Source { get; init; } = ScanSource.Flatbed;
    public ScanColorMode Color { get; init; } = ScanColorMode.Gray;
    public int Dpi { get; init; } = 600;
    /// <summary>Kâğıt adı (A4, A5, Letter, Legal, A3) ya da "Özel"; null: tarayıcının tüm alanı.</summary>
    public string? Paper { get; init; } = "A4";
    public double CustomWidthMm { get; init; } = 210;
    public double CustomHeightMm { get; init; } = 297;
    public int Brightness { get; init; }
    public int Contrast { get; init; }
    public bool UseDriverDialog { get; init; }

    public bool ExcludeBlank { get; init; } = true;
    public int BlankWhiteThreshold { get; init; } = 70;
    public double BlankCoverage { get; init; } = 0.15;
    /// <summary>Yan ya da ters taranan sayfayı dik çevirir (kayıpsız).</summary>
    public bool AutoRotate { get; init; } = true;
    public bool Deskew { get; init; } = true;
    public bool AutoCrop { get; init; }
    public bool DocumentCorrection { get; init; }
    public bool Ocr { get; init; } = true;
    public int JpegQuality { get; init; } = 98;

    public bool AutoSave { get; init; }
    public string AutoSavePath { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Taramalar", "$(YYYY)-$(MM)-$(DD)_$(nnnn).pdf");
    /// <summary>Otomatik kayıttan sonra sayfaları listeden temizle.</summary>
    public bool ClearAfterAutoSave { get; init; }

    public PaperSize? PaperSize => Paper switch
    {
        null or "" or "Tüm alan" => null,
        "Özel" => new PaperSize("Özel", CustomWidthMm, CustomHeightMm),
        var n => Core.PaperSize.Standard.FirstOrDefault(p => p.Name == n) ?? Core.PaperSize.A4,
    };

    public ScanSettings ToSettings() => new(Source, Color, Dpi, PaperSize, Brightness, Contrast);

    public string Summary => $"{Dpi} dpi · {ColorName(Color)} · {SourceName(Source)}";

    public static string ColorName(ScanColorMode c) => c switch { ScanColorMode.Color => "Renkli", ScanColorMode.Gray => "Gri", _ => "Siyah-beyaz" };
    public static string SourceName(ScanSource s) => s switch { ScanSource.Flatbed => "Cam", ScanSource.Feeder => "Besleyici", _ => "Çift taraf" };
}

/// <summary>Profil listesi; ayar deposunda tek bir JSON değeri olarak saklanır.</summary>
public sealed class ProfileStore
{
    private readonly Func<string?> _read;
    private readonly Action<string> _write;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public ProfileStore(Func<string?> read, Action<string> write) { _read = read; _write = write; }

    private sealed record Stored(List<ScanProfile> Profiles, string? Default);

    private Stored Load()
    {
        try
        {
            if (_read() is { Length: > 0 } s && JsonSerializer.Deserialize<Stored>(s, Json) is { Profiles.Count: > 0 } st) return st;
        }
        catch (JsonException) { }
        return new Stored(new List<ScanProfile> { new() }, "Varsayılan");
    }

    public IReadOnlyList<ScanProfile> All => Load().Profiles;

    public ScanProfile Default
    {
        get { var s = Load(); return s.Profiles.FirstOrDefault(p => p.Name == s.Default) ?? s.Profiles[0]; }
    }

    public void SetDefault(string name) { var s = Load(); if (s.Profiles.Any(p => p.Name == name)) Save(s with { Default = name }); }

    /// <summary>Ekler ya da <paramref name="oldName"/> adlı profili değiştirir. Ad çakışırsa ArgumentException.</summary>
    public void Upsert(ScanProfile p, string? oldName = null)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) throw new ArgumentException("Profil adı boş olamaz.");
        var s = Load();
        var list = s.Profiles.ToList();
        int i = oldName is null ? -1 : list.FindIndex(x => x.Name == oldName);
        if (list.Where((x, k) => k != i).Any(x => string.Equals(x.Name, p.Name, StringComparison.CurrentCultureIgnoreCase)))
            throw new ArgumentException($"“{p.Name}” adında bir profil zaten var.");
        if (i >= 0) list[i] = p; else list.Add(p);
        var def = s.Default == oldName ? p.Name : s.Default;
        Save(new Stored(list, def));
    }

    public void Delete(string name)
    {
        var s = Load();
        var list = s.Profiles.Where(p => p.Name != name).ToList();
        if (list.Count == 0) list.Add(new ScanProfile());
        Save(new Stored(list, list.Any(p => p.Name == s.Default) ? s.Default : list[0].Name));
    }

    public void Move(string name, int delta)
    {
        var s = Load(); var list = s.Profiles.ToList();
        int i = list.FindIndex(p => p.Name == name), j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        Save(s with { Profiles = list });
    }

    public string UniqueName(string baseName)
    {
        var names = new HashSet<string>(All.Select(p => p.Name), StringComparer.CurrentCultureIgnoreCase);
        if (!names.Contains(baseName)) return baseName;
        for (int n = 2; ; n++) if (!names.Contains($"{baseName} ({n})")) return $"{baseName} ({n})";
    }

    private void Save(Stored s) => _write(JsonSerializer.Serialize(s, Json));
}
