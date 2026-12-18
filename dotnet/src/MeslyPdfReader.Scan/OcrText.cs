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

    private static string[] Tokens(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Bir satırın sözcüklerinden yeni sözcükler üretir. Sözcük sayısı aynıysa kutular korunur ve yalnız değişen sözcük
    /// "düzeltildi" olur; sayı değiştiyse satırın kutusu yeni sözcüklere harf sayısıyla orantılı paylaştırılır.
    /// </summary>
    private static List<OcrWord> BuildLine(OcrPage p, IReadOnlyList<int> oldIdx, IReadOnlyList<string> tokens)
    {
        var old = oldIdx.Select(i => p.Words[i]).ToList();
        if (tokens.Count == 0 || old.Count == 0) return new List<OcrWord>();
        if (tokens.Count == old.Count)
            return old.Select((w, k) => w.Text == tokens[k] ? w : w with { Text = tokens[k], Confidence = Corrected }).ToList();
        int left = old.Min(w => w.Left), right = old.Max(w => w.Right), top = old.Min(w => w.Top), bottom = old.Max(w => w.Bottom);
        var f = old[0];
        double total = tokens.Sum(t => t.Length) + tokens.Count - 1, width = Math.Max(1, right - left), pos = 0;
        var list = new List<OcrWord>(tokens.Count);
        foreach (var t in tokens)
        {
            int l = left + (int)Math.Round(width * pos / total);
            pos += t.Length;
            int r = Math.Max(l + 1, left + (int)Math.Round(width * pos / total));
            pos += 1;
            list.Add(f with { Text = t, Left = l, Right = r, Top = top, Bottom = bottom, Confidence = Corrected });
        }
        return list;
    }

    /// <summary>Tek satırın metnini serbestçe değiştirir (sözcük ekleme/silme/birleştirme dahil).</summary>
    public static OcrPage ReplaceLine(OcrPage p, IReadOnlyList<int> lineWordIndices, string newText)
    {
        var set = new HashSet<int>(lineWordIndices);
        var fresh = BuildLine(p, lineWordIndices, Tokens(newText));
        int at = lineWordIndices.Count == 0 ? p.Words.Count : lineWordIndices.Min();
        var words = new List<OcrWord>(p.Words.Count + fresh.Count);
        for (int i = 0; i < p.Words.Count; i++)
        {
            if (i == at) words.AddRange(fresh);
            if (!set.Contains(i)) words.Add(p.Words[i]);
        }
        if (at >= p.Words.Count) words.AddRange(fresh);
        return p with { Words = words };
    }

    /// <summary>
    /// Sayfanın tüm metnini (satırlar alt alta) uygular. Değişmeyen satırlar olduğu gibi kalır; değişen bölgelerde yeni
    /// sözcükler eski satırlara (sözcük sayılarıyla orantılı) dağıtılır. Böylece satır eklemek, silmek ya da iki satırı
    /// birleştirmek de çalışır. Sözcüğü olmayan sayfaya metin yazılamaz (kutu yok).
    /// </summary>
    public static OcrPage ApplyPageText(OcrPage p, string text)
    {
        var lines = Lines(p);
        if (lines.Count == 0) return p;
        string Norm(string s) => string.Join(" ", Tokens(s));
        var oldText = lines.Select(l => Norm(string.Join(" ", l.Words.Select(i => p.Words[i].Text)))).ToList();
        var newText = text.Replace("\r", "").Split('\n').Select(Norm).Where(s => s.Length > 0).ToList();
        if (oldText.SequenceEqual(newText)) return p;

        // En uzun ortak alt dizi ile değişmeyen satırları eşle.
        int n = oldText.Count, m = newText.Count;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                lcs[i, j] = oldText[i] == newText[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var result = new List<OcrWord>(p.Words.Count);
        var pendingTokens = new List<string>();   // eski satırı olmayan eklenmiş metin
        int oi = 0, ni = 0;
        void FlushRegion(int oFrom, int oTo, int nFrom, int nTo)
        {
            var regionOld = Enumerable.Range(oFrom, oTo - oFrom).ToList();
            var regionNew = Enumerable.Range(nFrom, nTo - nFrom).Select(j => newText[j]).ToList();
            if (regionOld.Count == 0) { pendingTokens.AddRange(regionNew.SelectMany(Tokens)); return; }
            List<string>[] per;
            if (regionNew.Count == regionOld.Count) per = regionNew.Select(t => Tokens(t).ToList()).ToArray();
            else
            {
                var tokens = pendingTokens.Concat(regionNew.SelectMany(Tokens)).ToList(); pendingTokens.Clear();
                int totalOld = Math.Max(1, regionOld.Sum(k => lines[k].Words.Count));
                per = new List<string>[regionOld.Count];
                int used = 0, cum = 0;
                for (int k = 0; k < regionOld.Count; k++)
                {
                    cum += lines[regionOld[k]].Words.Count;
                    int upTo = k == regionOld.Count - 1 ? tokens.Count : (int)Math.Round(tokens.Count * cum / (double)totalOld);
                    per[k] = tokens.Skip(used).Take(Math.Max(0, upTo - used)).ToList();
                    used = Math.Max(used, upTo);
                }
            }
            if (pendingTokens.Count > 0) { per[0] = pendingTokens.Concat(per[0]).ToList(); pendingTokens.Clear(); }
            for (int k = 0; k < regionOld.Count; k++) result.AddRange(BuildLine(p, lines[regionOld[k]].Words, per[k]));
        }
        int rStartO = 0, rStartN = 0;
        while (oi < n && ni < m)
        {
            if (oldText[oi] == newText[ni])
            {
                FlushRegion(rStartO, oi, rStartN, ni);
                var keep = lines[oi].Words.Select(i => p.Words[i]).ToList();
                if (pendingTokens.Count > 0)
                {
                    // Önceki satırı olmayan eklenmiş metin bu satırın başına eklenir.
                    var all = pendingTokens.Concat(keep.Select(w => w.Text)).ToList(); pendingTokens.Clear();
                    result.AddRange(BuildLine(p, lines[oi].Words, all));
                }
                else result.AddRange(keep);
                oi++; ni++; rStartO = oi; rStartN = ni;
            }
            else if (lcs[oi + 1, ni] >= lcs[oi, ni + 1]) oi++;
            else ni++;
        }
        FlushRegion(rStartO, n, rStartN, m);
        if (pendingTokens.Count > 0 && result.Count > 0)
        {
            // Sona eklenen metin: son satıra eklenir.
            var last = result[^1];
            var lastLine = result.Select((w, i) => (w, i)).Where(x => x.w.Block == last.Block && x.w.Line == last.Line).Select(x => x.i).ToList();
            var tmp = p with { Words = result };
            var tokens = lastLine.Select(i => result[i].Text).Concat(pendingTokens).ToList();
            var fresh = BuildLine(tmp, lastLine, tokens);
            result = result.Where((_, i) => !lastLine.Contains(i)).Concat(fresh).ToList();
        }
        return p with { Words = result };
    }
}
