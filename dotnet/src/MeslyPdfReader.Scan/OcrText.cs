using MeslyPdfReader.Core;

namespace MeslyPdfReader.Scan;

/// <summary>OCR sonucu üzerinde işlemler: şüpheli sözcükler, düzeltme, satırlar, döndürme.</summary>
public static class OcrText
{
    /// <summary>Bu güvenin altındaki sözcükler "şüpheli" sayılır (0–100).</summary>
    public const float SuspiciousBelow = 70;
    /// <summary>Kullanıcının düzelttiği sözcüğün güveni (şüpheli sayılmasın).</summary>
    public const float Corrected = 101;

    public static bool IsSuspicious(OcrWord w) => w.Confidence < SuspiciousBelow && w.Text.Any(char.IsLetterOrDigit);
    public static bool IsCorrected(OcrWord w) => w.Confidence >= Corrected;

    public static int SuspiciousCount(OcrPage? p) => p?.Words.Count(IsSuspicious) ?? 0;

    /// <summary><paramref name="from"/>'dan sonraki ilk şüpheli sözcüğün indeksi (sona gelince baştan); yoksa -1.</summary>
    public static int NextSuspicious(OcrPage p, int from)
    {
        int n = p.Words.Count;
        for (int k = 1; k <= n; k++)
        {
            int i = ((from + k) % n + n) % n;
            if (IsSuspicious(p.Words[i])) return i;
        }
        return -1;
    }

    /// <summary>Sözcüğü değiştirir. Boş metin sözcüğü siler; boşluk içeren metin bir sözcük olarak kalır (kutu aynı).</summary>
    public static OcrPage Replace(OcrPage p, int index, string text)
    {
        if (index < 0 || index >= p.Words.Count) return p;
        var words = p.Words.ToList();
        text = text.Trim();
        if (text.Length == 0) words.RemoveAt(index);
        else words[index] = words[index] with { Text = text, Confidence = Corrected };
        return p with { Words = words };
    }

    /// <summary>Sözcüğü olduğu gibi kabul eder (şüpheli işaretini kaldırır).</summary>
    public static OcrPage Accept(OcrPage p, int index) =>
        index < 0 || index >= p.Words.Count ? p : p with { Words = p.Words.Select((w, i) => i == index ? w with { Confidence = Corrected } : w).ToList() };

    /// <summary>Tüm sayfadaki <paramref name="find"/> sözcüklerini değiştirir (tam sözcük, büyük/küçük harf duyarlı değil). Değişen sayısı.</summary>
    public static (OcrPage Page, int Count) ReplaceAll(OcrPage p, string find, string replacement)
    {
        find = find.Trim();
        if (find.Length == 0) return (p, 0);
        int n = 0;
        var words = p.Words.Select(w =>
        {
            if (!string.Equals(w.Text, find, StringComparison.CurrentCultureIgnoreCase)) return w;
            n++;
            return w with { Text = replacement.Trim(), Confidence = Corrected };
        }).Where(w => w.Text.Length > 0).ToList();
        return (p with { Words = words }, n);
    }

    /// <summary>Satırlar: (satır no, o satırdaki sözcüklerin indeksleri) yukarıdan aşağı, soldan sağa.</summary>
    public static IReadOnlyList<(int Line, IReadOnlyList<int> Words)> Lines(OcrPage p) =>
        p.Words.Select((w, i) => (w, i)).GroupBy(x => (x.w.Block, x.w.Line))
            .Select(g => (Line: g.Key.Line, Words: (IReadOnlyList<int>)g.OrderBy(x => x.w.Left).Select(x => x.i).ToList(), Top: g.Min(x => x.w.Top)))
            .OrderBy(x => x.Top).Select(x => (x.Line, x.Words)).ToList();

    /// <summary>Düz metin: satırlar alt alta.</summary>
    public static string PlainText(OcrPage? p) =>
        p is null ? "" : string.Join(Environment.NewLine, Lines(p).Select(l => string.Join(" ", l.Words.Select(i => p.Words[i].Text))));

    /// <summary>OCR kutularını görüntüyle birlikte saat yönünde 90° adımlarla döndürür.</summary>
    public static OcrPage Rotate(OcrPage p, int quarterTurns)
    {
        int q = ((quarterTurns % 4) + 4) % 4;
        if (q == 0) return p;
        int W = p.Width, H = p.Height;
        OcrWord Map(OcrWord w)
        {
            // Köşeleri dönüştür, sınırlayıcı kutuyu al. Taban çizgisi yeni kutunun altına yaklaştırılır (yatay metin varsayımı).
            (int x, int y) R(int x, int y) => q switch { 1 => (H - y, x), 2 => (W - x, H - y), _ => (y, W - x) };
            var a = R(w.Left, w.Top); var b = R(w.Right, w.Bottom);
            int l = Math.Min(a.x, b.x), r = Math.Max(a.x, b.x), t = Math.Min(a.y, b.y), bt = Math.Max(a.y, b.y);
            int baseFromBottom = w.Bottom - Math.Clamp(w.BaselineY, w.Top, w.Bottom);
            return w with { Left = l, Right = r, Top = t, Bottom = bt, BaselineY = q == 2 ? t + baseFromBottom : bt - baseFromBottom };
        }
        var (nw, nh) = q % 2 == 1 ? (H, W) : (W, H);
        return p with { Width = nw, Height = nh, Words = p.Words.Select(Map).ToList() };
    }
}
