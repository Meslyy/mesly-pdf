using System.Collections.Immutable;

namespace MeslyPdfReader.Scan;

/// <summary>Sayfa sırası işlemleri. Seçim, sayfa sırası (indeks) kümesidir.</summary>
public static class PageMoves
{
    public static ImmutableList<T> MoveUp<T>(ImmutableList<T> list, IReadOnlyCollection<int> selected)
    {
        var sel = selected.Where(i => i >= 0 && i < list.Count).OrderBy(i => i).ToList();
        if (sel.Count == 0 || sel[0] == 0 && sel.Count == list.Count) return list;
        var b = list.ToBuilder();
        var set = new HashSet<int>(sel);
        foreach (int i in sel)
        {
            if (i == 0 || set.Contains(i - 1)) continue;
            (b[i - 1], b[i]) = (b[i], b[i - 1]);
            set.Remove(i); set.Add(i - 1);
        }
        return b.ToImmutable();
    }

    public static ImmutableList<T> MoveDown<T>(ImmutableList<T> list, IReadOnlyCollection<int> selected)
    {
        var sel = selected.Where(i => i >= 0 && i < list.Count).OrderByDescending(i => i).ToList();
        if (sel.Count == 0) return list;
        var b = list.ToBuilder();
        var set = new HashSet<int>(sel);
        foreach (int i in sel)
        {
            if (i == list.Count - 1 || set.Contains(i + 1)) continue;
            (b[i + 1], b[i]) = (b[i], b[i + 1]);
            set.Remove(i); set.Add(i + 1);
        }
        return b.ToImmutable();
    }

    /// <summary>Seçili sayfaları <paramref name="target"/> konumuna (taşımadan önceki listeye göre ekleme noktası) taşır.</summary>
    public static ImmutableList<T> MoveTo<T>(ImmutableList<T> list, IReadOnlyCollection<int> selected, int target)
    {
        var sel = selected.Where(i => i >= 0 && i < list.Count).Distinct().OrderBy(i => i).ToList();
        if (sel.Count == 0) return list;
        var moving = sel.Select(i => list[i]).ToList();
        int insertAt = Math.Clamp(target, 0, list.Count) - sel.Count(i => i < target);
        var rest = list.Where((_, i) => !sel.Contains(i)).ToList();
        rest.InsertRange(Math.Clamp(insertAt, 0, rest.Count), moving);
        return rest.ToImmutableList();
    }

    public static ImmutableList<T> ReverseAll<T>(ImmutableList<T> list) => list.Reverse();

    /// <summary>Seçili sayfaların kendi aralarındaki sırasını ters çevirir (yerleri aynı kalır).</summary>
    public static ImmutableList<T> ReverseSelected<T>(ImmutableList<T> list, IReadOnlyCollection<int> selected)
    {
        var sel = selected.Where(i => i >= 0 && i < list.Count).Distinct().OrderBy(i => i).ToList();
        if (sel.Count < 2) return list;
        var b = list.ToBuilder();
        for (int k = 0; k < sel.Count; k++) b[sel[k]] = list[sel[sel.Count - 1 - k]];
        return b.ToImmutable();
    }

    /// <summary>
    /// Elle çift taraf: listenin ilk yarısı ön yüzler, ikinci yarısı arka yüzlerdir (arka yüzler kâğıt çevrilip
    /// tarandığı için çoğunlukla ters sıradadır: <paramref name="backsReversed"/>). Ön ve arka yüzleri sırayla birleştirir.
    /// Ön sayısı arka sayısından fazla olabilir (son kâğıdın arkası boş).
    /// </summary>
    public static ImmutableList<T> Interleave<T>(ImmutableList<T> list, int frontCount, bool backsReversed)
    {
        frontCount = Math.Clamp(frontCount, 0, list.Count);
        var fronts = list.Take(frontCount).ToList();
        var backs = list.Skip(frontCount).ToList();
        if (backsReversed) backs.Reverse();
        var r = new List<T>(list.Count);
        for (int i = 0; i < Math.Max(fronts.Count, backs.Count); i++)
        {
            if (i < fronts.Count) r.Add(fronts[i]);
            if (i < backs.Count) r.Add(backs[i]);
        }
        return r.ToImmutableList();
    }

    /// <summary>Tek sıradakileri (1, 3, 5…) öne, çift sıradakileri arkaya alır; <paramref name="reverseBacks"/>: arkadakiler ters.</summary>
    public static ImmutableList<T> Deinterleave<T>(ImmutableList<T> list, bool reverseBacks = false)
    {
        var odd = list.Where((_, i) => i % 2 == 0).ToList();
        var even = list.Where((_, i) => i % 2 == 1).ToList();
        if (reverseBacks) even.Reverse();
        return odd.Concat(even).ToImmutableList();
    }

    public static ImmutableList<T> Remove<T>(ImmutableList<T> list, IReadOnlyCollection<int> selected)
    {
        var set = new HashSet<int>(selected);
        return set.Count == 0 ? list : list.Where((_, i) => !set.Contains(i)).ToImmutableList();
    }
}
