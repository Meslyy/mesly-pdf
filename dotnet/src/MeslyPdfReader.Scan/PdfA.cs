using System.Buffers.Binary;
using System.Globalization;
using System.Security;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace MeslyPdfReader.Scan;

/// <summary>
/// PDF/A-2b (ISO 19005-2, B düzeyi) için gerekenleri bir PDFsharp belgesine ekler:
/// XMP üst verisi (Info sözlüğüyle birebir aynı), sRGB çıkış amacı (OutputIntent + ICC profili),
/// CIDFontType2 yazı tiplerinde CIDToGIDMap ve PDF/A'da yasak girdilerin temizlenmesi.
/// Şifreleme PDF/A'da yasaktır; çağıran engeller.
/// </summary>
public static class PdfA
{
    public const int Part = 2;
    public const string Conformance = "B";

    /// <summary>Belgeyi PDF/A-2b'ye hazırlar. <paramref name="now"/> hem Info hem XMP tarihleri için kullanılır.</summary>
    public static void Apply(PdfDocument doc, DateTime now)
    {
        now = DateTime.SpecifyKind(new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second), DateTimeKind.Local);
        doc.Info.CreationDate = now;
        doc.Info.ModificationDate = now;
        doc.Info.Elements.Remove("/Trapped");

        var catalog = doc.Internals.Catalog;
        // XMP üst verisini PDFsharp kayıtta kendi ürettiğiyle değiştirir; doğru XMP kayıttan sonra
        // WriteXmpUpdate ile artımlı güncelleme olarak eklenir.

        // Çıkış amacı: sRGB.
        var icc = new PdfDictionary(doc);
        icc.Elements.SetInteger("/N", 3);
        icc.CreateStream(SrgbProfile.Create());
        doc.Internals.AddObject(icc);
        var intent = new PdfDictionary(doc);
        intent.Elements.SetName("/Type", "/OutputIntent");
        intent.Elements.SetName("/S", "/GTS_PDFA1");
        intent.Elements.SetString("/OutputConditionIdentifier", "sRGB IEC61966-2.1");
        intent.Elements.SetString("/Info", "sRGB IEC61966-2.1");
        intent.Elements.SetString("/RegistryName", "http://www.color.org");
        intent.Elements.SetReference("/DestOutputProfile", icc);
        doc.Internals.AddObject(intent);
        var intents = new PdfArray(doc);
        intents.Elements.Add(intent.Reference!);
        catalog.Elements["/OutputIntents"] = intents;

        // PDF/A'da yasak ya da sorunlu katalog girdileri.
        catalog.Elements.Remove("/AA");
        catalog.Elements.Remove("/OpenAction");

        foreach (var page in doc.Pages)
        {
            page.Elements.Remove("/AA");
            var res = page.Elements.GetDictionary("/Resources");
            if (res is null) continue;
            if (res.Elements.GetDictionary("/Font") is { } fonts)
                foreach (var key in fonts.Elements.Keys.ToList())
                    if (fonts.Elements.GetDictionary(key) is { } font) FixFont(font);
            if (res.Elements.GetDictionary("/XObject") is { } xobjs)
                foreach (var key in xobjs.Elements.Keys.ToList())
                    if (xobjs.Elements.GetDictionary(key) is { } x && x.Elements.ContainsKey("/Interpolate"))
                        x.Elements.SetBoolean("/Interpolate", false); // 6.2.8: Interpolate true olamaz
        }
    }

    /// <summary>
    /// PDFsharp'ın kaydettiği dosyanın sonuna artımlı güncelleme ekler: katalogdaki /Metadata nesnesi, PDF/A kimliğini
    /// taşıyan ve Info sözlüğüyle birebir aynı değerleri içeren XMP ile değiştirilir. Dosyanın önceki baytlarına dokunulmaz.
    /// </summary>
    public static void WriteXmpUpdate(string path)
    {
        int metaNum, metaGen;
        string? title, author, subject, keywords, creator, producer, created, modified;
        using (var d = PdfSharp.Pdf.IO.PdfReader.Open(path, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        {
            var mref = d.Internals.Catalog.Elements.GetReference("/Metadata")
                ?? throw new InvalidOperationException("PDF/A: belgede üst veri nesnesi bulunamadı.");
            metaNum = mref.ObjectNumber; metaGen = mref.GenerationNumber;
            var ie = d.Info.Elements;
            title = Str(ie, "/Title"); author = Str(ie, "/Author"); subject = Str(ie, "/Subject"); keywords = Str(ie, "/Keywords");
            creator = Str(ie, "/Creator"); producer = Str(ie, "/Producer"); created = Str(ie, "/CreationDate"); modified = Str(ie, "/ModDate");
        }
        var bytes = File.ReadAllBytes(path);
        var tail = Encoding.Latin1.GetString(bytes, Math.Max(0, bytes.Length - 4096), Math.Min(4096, bytes.Length));
        var trailer = System.Text.RegularExpressions.Regex.Match(tail, @"trailer\s*<<(?<d>.*?)>>[^\n]*\s*startxref\s*(?<x>\d+)\s*%%EOF\s*$", System.Text.RegularExpressions.RegexOptions.Singleline);
        if (!trailer.Success) throw new InvalidOperationException("PDF/A: dosya sonu (trailer) okunamadı.");
        string dict = trailer.Groups["d"].Value;
        string Need(string pattern) => System.Text.RegularExpressions.Regex.Match(dict, pattern) is { Success: true } m ? m.Value
            : throw new InvalidOperationException("PDF/A: trailer girdisi eksik: " + pattern);
        string root = Need(@"/Root\s*\d+\s+\d+\s+R"), info = Need(@"/Info\s*\d+\s+\d+\s+R"), id = Need(@"/ID\s*\[[^\]]*\]");
        int size = int.Parse(System.Text.RegularExpressions.Regex.Match(Need(@"/Size\s*\d+"), @"\d+").Value, CultureInfo.InvariantCulture);
        long prev = long.Parse(trailer.Groups["x"].Value, CultureInfo.InvariantCulture);

        var xmp = Encoding.UTF8.GetBytes(BuildXmp(title, author, subject, keywords, creator, producer ?? "", XmpDateFromPdf(created), XmpDateFromPdf(modified)));
        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write);
        void W(string s) { var b = Encoding.ASCII.GetBytes(s); fs.Write(b); }
        if (bytes[^1] != (byte)'\n') W("\n");
        long objAt = fs.Position;
        W($"{metaNum} {metaGen} obj\n<</Type/Metadata/Subtype/XML/Length {xmp.Length}>>\nstream\n");
        fs.Write(xmp);
        W("\nendstream\nendobj\n");
        long xrefAt = fs.Position;
        W($"xref\n{metaNum} 1\n{objAt:D10} {metaGen:D5} n\r\n");
        W($"trailer\n<<{root}{info}/Size {Math.Max(size, metaNum + 1)}{id}/Prev {prev}>>\nstartxref\n{xrefAt}\n%%EOF\n");
    }

    private static string? Str(PdfDictionary.DictionaryElements e, string key) => e.ContainsKey(key) ? e.GetString(key) : null;

    /// <summary>"D:20261218102224+03'00'" → "2026-12-18T10:22:24+03:00".</summary>
    public static string? XmpDateFromPdf(string? pdf)
    {
        if (string.IsNullOrEmpty(pdf)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(pdf, @"^D:(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})(?:(Z)|([+-])(\d{2})'?(\d{2})'?)?");
        if (!m.Success) throw new InvalidOperationException("PDF/A: tarih biçimi tanınmadı: " + pdf);
        var tz = m.Groups[7].Success ? "Z" : m.Groups[8].Success ? $"{m.Groups[8].Value}{m.Groups[9].Value}:{m.Groups[10].Value}" : "";
        return $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}T{m.Groups[4].Value}:{m.Groups[5].Value}:{m.Groups[6].Value}{tz}";
    }

    /// <summary>CIDFontType2: CIDToGIDMap zorunlu (6.2.11.3.2). Belirtilmemişse tanımı gereği Identity'dir; açıkça yazılır.</summary>
    private static void FixFont(PdfDictionary font)
    {
        if (font.Elements.GetName("/Subtype") != "/Type0") return;
        if (font.Elements.GetArray("/DescendantFonts") is not { } desc) return;
        for (int i = 0; i < desc.Elements.Count; i++)
            if (desc.Elements.GetDictionary(i) is { } cid && cid.Elements.GetName("/Subtype") == "/CIDFontType2" && !cid.Elements.ContainsKey("/CIDToGIDMap"))
                cid.Elements.SetName("/CIDToGIDMap", "/Identity");
    }

    private static string X(string s) => SecurityElement.Escape(s) ?? "";

    internal static string BuildXmp(string? title, string? author, string? subject, string? keywords, string? creator, string producer, string? created, string? modified)
    {
        var sb = new StringBuilder();
        sb.Append("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        sb.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
        sb.Append("<rdf:Description rdf:about=\"\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\">\n");
        sb.Append($"<pdfaid:part>{Part}</pdfaid:part>\n<pdfaid:conformance>{Conformance}</pdfaid:conformance>\n</rdf:Description>\n");
        sb.Append("<rdf:Description rdf:about=\"\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\">\n");
        if (created is not null) sb.Append($"<xmp:CreateDate>{created}</xmp:CreateDate>\n");
        if (modified is not null) sb.Append($"<xmp:ModifyDate>{modified}</xmp:ModifyDate>\n<xmp:MetadataDate>{modified}</xmp:MetadataDate>\n");
        if (!string.IsNullOrEmpty(creator)) sb.Append($"<xmp:CreatorTool>{X(creator)}</xmp:CreatorTool>\n");
        sb.Append("</rdf:Description>\n");
        sb.Append("<rdf:Description rdf:about=\"\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\">\n");
        sb.Append($"<pdf:Producer>{X(producer)}</pdf:Producer>\n");
        if (!string.IsNullOrEmpty(keywords)) sb.Append($"<pdf:Keywords>{X(keywords)}</pdf:Keywords>\n");
        sb.Append("</rdf:Description>\n");
        sb.Append("<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">\n<dc:format>application/pdf</dc:format>\n");
        if (!string.IsNullOrEmpty(title)) sb.Append($"<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">{X(title)}</rdf:li></rdf:Alt></dc:title>\n");
        if (!string.IsNullOrEmpty(author)) sb.Append($"<dc:creator><rdf:Seq><rdf:li>{X(author)}</rdf:li></rdf:Seq></dc:creator>\n");
        if (!string.IsNullOrEmpty(subject)) sb.Append($"<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">{X(subject)}</rdf:li></rdf:Alt></dc:description>\n");
        sb.Append("</rdf:Description>\n</rdf:RDF>\n</x:xmpmeta>\n");
        for (int i = 0; i < 20; i++) sb.Append(new string(' ', 99)).Append('\n'); // yerinde düzenleme boşluğu
        sb.Append("<?xpacket end=\"w\"?>");
        return sb.ToString();
    }
}

/// <summary>
/// sRGB (IEC 61966-2-1) için ICC v2.1 ekran profili, programın kendi ürettiği (dışarıdan alınmış dosya yok).
/// Birincil renkler D50'ye Bradford uyarlamalı; ton eğrisi 1024 noktalı sRGB eğrisi.
/// </summary>
public static class SrgbProfile
{
    private static byte[]? _cached;

    public static byte[] Create() => _cached ??= Build();

    private static byte[] Build()
    {
        var tags = new List<(string Sig, byte[] Data)>
        {
            ("desc", Desc("sRGB IEC61966-2.1")),
            ("cprt", Text("No copyright, use freely")),
            ("wtpt", Xyz(0.9642, 1.0, 0.8249)),
            ("rXYZ", Xyz(0.4361, 0.2225, 0.0139)),
            ("gXYZ", Xyz(0.3851, 0.7169, 0.0971)),
            ("bXYZ", Xyz(0.1431, 0.0606, 0.7141)),
        };
        var curve = Curve();
        int tableSize = 4 + 12 * (tags.Count + 3);
        int offset = 128 + tableSize;
        var entries = new List<(string Sig, int Off, int Len)>();
        var body = new List<byte>();
        foreach (var (sig, data) in tags)
        {
            entries.Add((sig, offset + body.Count, data.Length));
            body.AddRange(data); while (body.Count % 4 != 0) body.Add(0);
        }
        int curveOff = offset + body.Count;
        body.AddRange(curve); while (body.Count % 4 != 0) body.Add(0);
        foreach (var s in new[] { "rTRC", "gTRC", "bTRC" }) entries.Add((s, curveOff, curve.Length)); // üç kanal aynı eğriyi paylaşır

        int size = offset + body.Count;
        var p = new byte[size];
        BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(0), size);
        BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(8), 0x02100000);      // sürüm 2.1
        Ascii(p, 12, "mntr"); Ascii(p, 16, "RGB "); Ascii(p, 20, "XYZ ");
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(24), 2026);           // tarih: 2026-01-01
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(28), 1);
        Ascii(p, 36, "acsp");
        S15(p, 68, 0.9642); S15(p, 72, 1.0); S15(p, 76, 0.8249);              // PCS aydınlatıcısı D50
        BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(128), entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            int o = 132 + i * 12;
            Ascii(p, o, entries[i].Sig);
            BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(o + 4), entries[i].Off);
            BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(o + 8), entries[i].Len);
        }
        body.CopyTo(p, offset);
        return p;
    }

    private static void Ascii(byte[] p, int o, string s) => Encoding.ASCII.GetBytes(s).CopyTo(p, o);
    private static void S15(byte[] p, int o, double v) => BinaryPrimitives.WriteInt32BigEndian(p.AsSpan(o), (int)Math.Round(v * 65536));

    private static byte[] Xyz(double x, double y, double z)
    {
        var b = new byte[20]; Ascii(b, 0, "XYZ "); S15(b, 8, x); S15(b, 12, y); S15(b, 16, z); return b;
    }

    private static byte[] Text(string s)
    {
        var a = Encoding.ASCII.GetBytes(s);
        var b = new byte[8 + a.Length + 1]; Ascii(b, 0, "text"); a.CopyTo(b, 8); return b;
    }

    private static byte[] Desc(string s)
    {
        var a = Encoding.ASCII.GetBytes(s);
        var b = new byte[12 + a.Length + 1 + 4 + 4 + 2 + 1 + 67];
        Ascii(b, 0, "desc");
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8), a.Length + 1);
        a.CopyTo(b, 12);
        return b; // Unicode ve ScriptCode bölümleri boş (sıfır)
    }

    private static byte[] Curve()
    {
        const int n = 1024;
        var b = new byte[12 + n * 2];
        Ascii(b, 0, "curv");
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8), n);
        for (int i = 0; i < n; i++)
        {
            double v = i / (double)(n - 1);
            double lin = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(12 + i * 2), (ushort)Math.Round(lin * 65535));
        }
        return b;
    }
}
