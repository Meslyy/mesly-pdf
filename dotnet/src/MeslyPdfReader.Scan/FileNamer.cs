using System.Globalization;
using System.Text.RegularExpressions;

namespace MeslyPdfReader.Scan;

/// <summary>
/// Dosya adı yer tutucuları: $(YYYY) $(YY) $(MM) $(DD) $(hh) $(mm) $(ss) ve sayaç $(n) $(nn) $(nnn) $(nnnn)…
/// Sayaç verilmezse aynı adlı dosya varsa ilk boş numara seçilir.
/// </summary>
public static partial class FileNamer
{
    public static readonly IReadOnlyList<(string Token, string Meaning)> Tokens = new[]
    {
        ("$(YYYY)", "yıl"), ("$(MM)", "ay"), ("$(DD)", "gün"), ("$(hh)", "saat"), ("$(mm)", "dakika"), ("$(ss)", "saniye"), ("$(nnnn)", "sıra numarası"),
    };

    [GeneratedRegex(@"\$\((n+)\)")] private static partial Regex Counter();

    public static string Expand(string template, DateTime now, int counter)
    {
        var s = template
            .Replace("$(YYYY)", now.ToString("yyyy", CultureInfo.InvariantCulture))
            .Replace("$(YY)", now.ToString("yy", CultureInfo.InvariantCulture))
            .Replace("$(MM)", now.ToString("MM", CultureInfo.InvariantCulture))
            .Replace("$(DD)", now.ToString("dd", CultureInfo.InvariantCulture))
            .Replace("$(hh)", now.ToString("HH", CultureInfo.InvariantCulture))
            .Replace("$(mm)", now.ToString("mm", CultureInfo.InvariantCulture))
            .Replace("$(ss)", now.ToString("ss", CultureInfo.InvariantCulture));
        return Counter().Replace(s, m => counter.ToString(new string('0', m.Groups[1].Length), CultureInfo.InvariantCulture));
    }

    public static bool HasCounter(string template) => Counter().IsMatch(template);

    /// <summary>Var olmayan ilk dosya yolu. Sayaç yoksa ve dosya varsa ada " (2)", " (3)"… eklenir.</summary>
    public static string NextFree(string template, DateTime now, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (HasCounter(template))
        {
            for (int n = 1; n < 1_000_000; n++) { var p = Expand(template, now, n); if (!exists(p)) return p; }
            throw new IOException("Boş dosya numarası bulunamadı.");
        }
        var path = Expand(template, now, 1);
        if (!exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? ""; var name = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (int n = 2; ; n++) { var p = Path.Combine(dir, $"{name} ({n}){ext}"); if (!exists(p)) return p; }
    }

    /// <summary>Çok dosyalı kayıtta sayfa numaralı ad: "belge.jpg" → "belge_0001.jpg".</summary>
    public static string Numbered(string path, int number, int total)
    {
        int digits = Math.Max(4, total.ToString(CultureInfo.InvariantCulture).Length);
        var dir = Path.GetDirectoryName(path) ?? ""; var name = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        return Path.Combine(dir, $"{name}_{number.ToString(new string('0', digits), CultureInfo.InvariantCulture)}{ext}");
    }
}
