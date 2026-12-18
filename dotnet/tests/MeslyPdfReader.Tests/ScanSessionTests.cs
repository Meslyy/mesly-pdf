using System.Collections.Immutable;
using MeslyPdfReader.Core;
using MeslyPdfReader.Pdf;
using MeslyPdfReader.Scan;
using Xunit;

namespace MeslyPdfReader.Tests;

/// <summary>Testlerde kullanılan basit kodlayıcı: "RAW1" + genişlik + yükseklik + dpi + pikseller (JPEG/PNG ayrımı yok).</summary>
public sealed class RawCodec : IPageCodec, IFrameDecoder
{
    public static byte[] Encode(BgraImage img, int dpi)
    {
        var b = new byte[16 + img.Width * img.Height * 4];
        "RAW1"u8.CopyTo(b);
        BitConverter.GetBytes(img.Width).CopyTo(b, 4); BitConverter.GetBytes(img.Height).CopyTo(b, 8); BitConverter.GetBytes(dpi).CopyTo(b, 12);
        for (int y = 0; y < img.Height; y++) Buffer.BlockCopy(img.Pixels, y * img.Stride, b, 16 + y * img.Width * 4, img.Width * 4);
        return b;
    }
    public BgraImage Decode(byte[] d) => DecodeFrames(d)[0].Image;
    public IReadOnlyList<DecodedFrame> DecodeFrames(byte[] d)
    {
        var list = new List<DecodedFrame>(); int o = 0;
        while (o + 16 <= d.Length && d[o] == 'R')
        {
            int w = BitConverter.ToInt32(d, o + 4), h = BitConverter.ToInt32(d, o + 8), dpi = BitConverter.ToInt32(d, o + 12);
            var px = new byte[w * h * 4]; Buffer.BlockCopy(d, o + 16, px, 0, px.Length);
            list.Add(new DecodedFrame(new BgraImage { Width = w, Height = h, Stride = w * 4, Pixels = px }, dpi));
            o += 16 + px.Length;
        }
        return list;
    }
    public byte[] EncodeJpeg(BgraImage img, int quality, int dpi) => Encode(img, dpi);
    public byte[] EncodePng(BgraImage img, int dpi) => Encode(img, dpi);
    public byte[] EncodeBmp(BgraImage img, int dpi) => Encode(img, dpi);
    public byte[] EncodeTiff(IReadOnlyList<BgraImage> pages, int dpi) => pages.SelectMany(p => Encode(p, dpi)).ToArray();
}

public class ScanSessionTests
{
    private static BgraImage Img(int w, int h, byte fill = 255)
    {
        var px = new byte[w * h * 4]; Array.Fill(px, fill);
        return new BgraImage { Width = w, Height = h, Stride = w * 4, Pixels = px };
    }

    private static void Rect(BgraImage img, int x0, int y0, int x1, int y1, byte v = 0)
    {
        for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) { int o = y * img.Stride + x * 4; img.Pixels[o] = img.Pixels[o + 1] = img.Pixels[o + 2] = v; }
    }

    private static ScanSession NewSession() => new(Fx.TempDir(), new RawCodec());

    private static ImmutableList<int> L(params int[] x) => x.ToImmutableList();

    // ─────────────── Sıralama ───────────────

    [Fact]
    public void MovesSelectedPagesUpAndDownAsBlock()
    {
        Assert.Equal(new[] { 1, 2, 0, 3 }, PageMoves.MoveUp(L(0, 1, 2, 3), new[] { 1, 2 }));
        Assert.Equal(new[] { 0, 3, 1, 2 }, PageMoves.MoveDown(L(0, 1, 2, 3), new[] { 1, 2 }));
        Assert.Equal(new[] { 0, 1, 2, 3 }, PageMoves.MoveUp(L(0, 1, 2, 3), new[] { 0 }));   // en üstteki yerinde kalır
        Assert.Equal(new[] { 0, 2, 3, 1 }, PageMoves.MoveTo(L(0, 1, 2, 3), new[] { 1 }, 4)); // sona sürükle
        Assert.Equal(new[] { 2, 3, 0, 1 }, PageMoves.MoveTo(L(0, 1, 2, 3), new[] { 2, 3 }, 0));
    }

    [Fact]
    public void ManualDuplexInterleavesFrontsAndReversedBacks()
    {
        // Ön yüzler 1,3,5 tarandı; kâğıt çevrildi, arka yüzler 6,4,2 sırasıyla geldi.
        var scanned = L(1, 3, 5, 6, 4, 2);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, PageMoves.Interleave(scanned, 3, backsReversed: true));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, PageMoves.Interleave(L(1, 3, 5, 4, 2), 3, backsReversed: true)); // son arka boş
        Assert.Equal(new[] { 1, 3, 5, 2, 4, 6 }, PageMoves.Deinterleave(L(1, 2, 3, 4, 5, 6)));
        Assert.Equal(new[] { 0, 3, 2, 1, 4 }, PageMoves.ReverseSelected(L(0, 1, 2, 3, 4), new[] { 1, 2, 3 }));
        Assert.Equal(new[] { 3, 2, 1 }, PageMoves.ReverseAll(L(1, 2, 3)));
    }

    // ─────────────── Oturum ───────────────

    [Fact]
    public void UndoRedoAndRestoreAfterRestart()
    {
        var s = NewSession();
        var a = s.CreatePage(Img(40, 60), 200, PageImageFormat.Png);
        var b = s.CreatePage(Img(40, 60, 0), 200, PageImageFormat.Png);
        s.Apply(l => l.Add(a).Add(b));
        s.Apply(l => PageMoves.ReverseAll(l));
        Assert.Equal(new[] { b.Id, a.Id }, s.Pages.Select(p => p.Id));
        Assert.True(s.Undo());
        Assert.Equal(new[] { a.Id, b.Id }, s.Pages.Select(p => p.Id));
        Assert.True(s.Redo());
        Assert.Equal(new[] { b.Id, a.Id }, s.Pages.Select(p => p.Id));
        Assert.False(s.Redo());

        // Program kapanıp açıldı: sayfalar geri gelir.
        s.Flush();
        var s2 = new ScanSession(s.Folder, new RawCodec());
        Assert.Equal(2, s2.Restore());
        Assert.Equal(new[] { b.Id, a.Id }, s2.Pages.Select(p => p.Id));
        Assert.Equal(0, s2.LoadRaw(s2.Pages[0]).Pixels[0]);
        Assert.True(s2.Dirty);                      // kaydedilmemişti: “Yeni tarama” uyarı verir
        Assert.NotNull(s2.LastModified);

        // PDF olarak kaydedildikten sonra açılırsa sayfalar “kaydedilmiş” sayılır: uyarı gerekmez.
        s2.MarkSaved(); s2.Flush();
        var s3 = new ScanSession(s.Folder, new RawCodec());
        Assert.Equal(2, s3.Restore());
        Assert.False(s3.Dirty);
    }

    [Fact]
    public void ImageEditDropsOcrRotationKeepsItAndResetRestoresOriginal()
    {
        var s = NewSession();
        var p = s.CreatePage(Img(30, 50), 300, PageImageFormat.Png) with
        {
            Ocr = new OcrPage(30, 50, 300, new[] { new OcrWord("Merhaba", 2, 3, 20, 10, 95, 0, 0, 9) }, "tur"),
        };
        s.Apply(l => l.Add(p));
        // Döndürme kayıpsız: dosya aynı, OCR kutuları döner.
        var rotated = s.Pages[0] with { QuarterTurns = 1, Ocr = OcrText.Rotate(s.Pages[0].Ocr!, 1) };
        Assert.Equal(p.ImageFile, rotated.ImageFile);
        Assert.Equal((50, 30), (rotated.DisplayWidth, rotated.DisplayHeight));
        Assert.Equal((50, 30), (rotated.Ocr!.Width, rotated.Ocr.Height));
        Assert.Equal((50, 30), (s.LoadDisplayed(rotated).Width, s.LoadDisplayed(rotated).Height));
        // Görüntü değişince OCR düşer, döndürme görüntüye işlenir.
        var edited = s.WithImage(rotated, ImageEdits.BrightnessContrast(s.LoadDisplayed(rotated), 20, 0));
        Assert.Null(edited.Ocr);
        Assert.Equal(0, edited.QuarterTurns);
        Assert.Equal(50, edited.Width);
        Assert.True(edited.Edited);
        var back = s.Reset(edited);
        Assert.Equal(p.OriginalFile, back.ImageFile);
        Assert.Equal(30, back.Width);
        Assert.False(back.Edited);
    }

    [Fact]
    public void GarbageCollectionKeepsFilesNeededForUndo()
    {
        var s = NewSession();
        var a = s.CreatePage(Img(10, 10), 100, PageImageFormat.Png);
        s.Apply(l => l.Add(a));
        var e = s.WithImage(a, Img(10, 10, 0));
        s.Apply(l => l.SetItem(0, e));
        var orphan = s.CreatePage(Img(5, 5), 100, PageImageFormat.Png); // listeye hiç girmedi
        Assert.Equal(1, s.CollectGarbage());
        Assert.False(File.Exists(s.PathOf(orphan.ImageFile)));
        Assert.True(s.Undo());
        Assert.Equal(255, s.LoadRaw(s.Pages[0]).Pixels[0]); // eski dosya korunmuştu
    }

    // ─────────────── Görüntü ───────────────

    [Fact]
    public void BlankPageDetectionIgnoresSpecksAndEdges()
    {
        var blank = Img(600, 800);
        Rect(blank, 0, 0, 600, 20);           // kapak gölgesi (kenar payında)
        Rect(blank, 300, 400, 302, 402);      // toz zerresi
        Assert.True(ImageEdits.IsBlank(blank));
        var text = Img(600, 800);
        for (int line = 0; line < 20; line++) Rect(text, 80, 100 + line * 30, 520, 108 + line * 30);
        Assert.False(ImageEdits.IsBlank(text));
    }

    [Fact]
    public void SplitCombineCropAndBlackWhite()
    {
        var img = Img(100, 60);
        Rect(img, 0, 0, 50, 60, 0);
        var (l, r) = ImageEdits.Split(img, vertical: true);
        Assert.Equal((50, 60), (l.Width, l.Height));
        Assert.Equal(0, l.Pixels[0]); Assert.Equal(255, r.Pixels[0]);
        var c = ImageEdits.Combine(l, r, horizontal: true);
        Assert.Equal(img.Pixels, c.Pixels);
        var v = ImageEdits.Combine(Img(10, 5), Img(20, 7), horizontal: false);
        Assert.Equal((20, 12), (v.Width, v.Height));
        Assert.Equal((30, 20), (ImageEdits.Crop(img, 40, 10, 30, 20).Width, ImageEdits.Crop(img, 40, 10, 30, 20).Height));
        var gray = Img(4, 1, 100); gray.Pixels[4] = gray.Pixels[5] = gray.Pixels[6] = 200;
        var bw = ImageEdits.BlackWhite(gray, 150);
        Assert.Equal(0, bw.Pixels[0]); Assert.Equal(255, bw.Pixels[4]);
        Assert.True(ImageEdits.BrightnessContrast(Img(2, 2, 100), 50, 0).Pixels[0] > 150);
        Assert.Equal((50, 30), (ImageEdits.Resize(img, 50, 30).Width, ImageEdits.Resize(img, 50, 30).Height));
    }

    // ─────────────── OCR düzeltme ───────────────

    private static OcrPage Sample() => new(400, 100, 300, new[]
    {
        new OcrWord("Bu", 10, 10, 40, 30, 95, 0, 0, 28),
        new OcrWord("talehimizin", 50, 10, 150, 30, 41, 0, 0, 28),
        new OcrWord("yeniden", 160, 10, 230, 30, 92, 0, 0, 28),
        new OcrWord("edllmesi", 10, 50, 90, 70, 55, 1, 0, 68),
        new OcrWord("—", 100, 50, 110, 70, 10, 1, 0, 68),        // yalnız noktalama: şüpheli sayılmaz
    }, "tur");

    [Fact]
    public void SuspiciousWordsCanBeCorrectedAcceptedAndReplaced()
    {
        var p = Sample();
        Assert.Equal(2, OcrText.SuspiciousCount(p));
        Assert.Equal(1, OcrText.NextSuspicious(p, -1));
        Assert.Equal(3, OcrText.NextSuspicious(p, 1));
        Assert.Equal(1, OcrText.NextSuspicious(p, 3)); // sona gelince baştan
        p = OcrText.Replace(p, 1, "talebimizin");
        Assert.Equal("talebimizin", p.Words[1].Text);
        Assert.True(OcrText.IsCorrected(p.Words[1]));
        p = OcrText.Accept(p, 3);
        Assert.Equal(0, OcrText.SuspiciousCount(p));
        Assert.Equal(-1, OcrText.NextSuspicious(p, 0));
        Assert.Equal("Bu talebimizin yeniden" + Environment.NewLine + "edllmesi —", OcrText.PlainText(p));
        var (r, n) = OcrText.ReplaceAll(p, "Edllmesi", "edilmesi");
        Assert.Equal(1, n);
        Assert.Equal("edilmesi", r.Words[3].Text);
        Assert.Equal(4, OcrText.Replace(r, 4, "  ").Words.Count); // boş metin sözcüğü siler
    }

    [Fact]
    public void RotatingOcrFourTimesReturnsOriginalBoxes()
    {
        var p = Sample();
        var q = p;
        for (int i = 0; i < 4; i++) q = OcrText.Rotate(q, 1);
        Assert.Equal(p.Words.Select(w => (w.Left, w.Top, w.Right, w.Bottom)), q.Words.Select(w => (w.Left, w.Top, w.Right, w.Bottom)));
        var once = OcrText.Rotate(p, 1);
        Assert.Equal((100, 400), (once.Width, once.Height));
        Assert.Equal((70, 10, 90, 40), (once.Words[0].Left, once.Words[0].Top, once.Words[0].Right, once.Words[0].Bottom));
    }

    // ─────────────── Adlar ve profiller ───────────────

    [Fact]
    public void PlaceholdersExpandAndCounterFindsFreeNumber()
    {
        var now = new DateTime(2026, 12, 17, 9, 5, 7);
        Assert.Equal("2026-12-17_0003.pdf", FileNamer.Expand("$(YYYY)-$(MM)-$(DD)_$(nnnn).pdf", now, 3));
        Assert.Equal("09.05.07-26", FileNamer.Expand("$(hh).$(mm).$(ss)-$(YY)", now, 1));
        var existing = new HashSet<string> { "a_01.pdf", "a_02.pdf", "b.pdf" };
        Assert.Equal("a_03.pdf", FileNamer.NextFree("a_$(nn).pdf", now, existing.Contains));
        Assert.Equal("b (2).pdf", FileNamer.NextFree("b.pdf", now, existing.Contains));
        Assert.Equal(Path.Combine("d", "x_0012.jpg"), FileNamer.Numbered(Path.Combine("d", "x.jpg"), 12, 30));
    }

    [Fact]
    public void ProfilesAreStoredRenamedAndKeepDefault()
    {
        string? json = null;
        var store = new ProfileStore(() => json, v => json = v);
        Assert.Equal("Varsayılan", store.Default.Name);
        store.Upsert(new ScanProfile { Name = "Renkli 600", Dpi = 600, Color = ScanColorMode.Color });
        store.SetDefault("Renkli 600");
        Assert.Equal(600, store.Default.Dpi);
        store.Upsert(store.Default with { Name = "Fotoğraf" }, "Renkli 600");
        Assert.Equal("Fotoğraf", store.Default.Name);                 // varsayılan yeni adla devam eder
        Assert.Throws<ArgumentException>(() => store.Upsert(new ScanProfile { Name = "fotoğraf" }));
        Assert.Equal("Fotoğraf (2)", store.UniqueName("Fotoğraf"));
        store.Delete("Fotoğraf");
        Assert.Equal("Varsayılan", store.Default.Name);
        store.Delete("Varsayılan");
        Assert.Single(store.All);                                       // liste hiç boş kalmaz
    }

    // ─────────────── Dışa ve içe aktarma ───────────────

    private static async Task<ScanSession> SessionWithTwoPagesAsync()
    {
        var s = NewSession();
        var p1 = s.CreatePage(Img(850, 1100), 100, PageImageFormat.Png) with
        {
            Ocr = new OcrPage(850, 1100, 100, new[]
            {
                new OcrWord("talehimizin", 100, 100, 400, 140, 40, 0, 0, 135),
                new OcrWord("İstanbul", 420, 100, 650, 140, 96, 0, 0, 135),
            }, "tur"),
        };
        var p2 = s.CreatePage(Img(850, 1100), 100, PageImageFormat.Png);
        s.Apply(l => l.Add(p1).Add(p2));
        await Task.CompletedTask;
        return s;
    }

    [Fact]
    public async Task SavesSearchablePdfWithCorrectedText()
    {
        var s = await SessionWithTwoPagesAsync();
        s.Apply(l => l.SetItem(0, l[0] with { Ocr = OcrText.Replace(l[0].Ocr!, 0, "talebimizin") }));
        s.Apply(l => l.SetItem(1, l[1] with { QuarterTurns = 1 }));
        var path = Path.Combine(Fx.TempDir(), "çıktı.pdf");
        var files = await Exporter.SavePdfAsync(s, s.Pages, path, new PdfExportOptions(), Fx.Font);
        Assert.Equal(new[] { path }, files);
        using var doc = await PdfDocument.OpenAsync(path);
        Assert.Equal(2, doc.PageCount);
        var text = (await doc.GetPageTextAsync(0)).Text;
        Assert.Contains("talebimizin", text);
        Assert.DoesNotContain("talehimizin", text);
        Assert.Contains("İstanbul", text);
        Assert.True(doc.PageSizes[1].Width > doc.PageSizes[1].Height); // döndürülmüş sayfa yatay
        Assert.Equal(612, doc.PageSizes[0].Width, 0);                    // 850 px @ 100 dpi = 8,5 in
    }

    [Fact]
    public async Task SavesPdfA2bWithXmpOutputIntentAndEmbeddedFonts()
    {
        var s = await SessionWithTwoPagesAsync();
        var path = Path.Combine(Fx.TempDir(), "arşiv.pdf");
        await Exporter.SavePdfAsync(s, s.Pages, path, new PdfExportOptions { PdfA = true, Title = "Tapu & <Ruhsat>", Author = "Ayşe Yılmaz", Keywords = "tapu" }, Fx.Font);

        // Metin hâlâ aranabilir.
        using (var doc = await PdfDocument.OpenAsync(path)) Assert.Contains("İstanbul", (await doc.GetPageTextAsync(0)).Text);

        var raw = File.ReadAllBytes(path);
        Assert.StartsWith("%PDF-1.7\n%", System.Text.Encoding.Latin1.GetString(raw, 0, 10));
        Assert.True(raw.Skip(10).Take(4).All(b => b > 127));                                   // ikili yorum satırı
        Assert.EndsWith("%%EOF\n", System.Text.Encoding.Latin1.GetString(raw, raw.Length - 6, 6)); // %%EOF'tan sonra en çok bir satır sonu

        using var ps = PdfSharp.Pdf.IO.PdfReader.Open(path, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        var cat = ps.Internals.Catalog;
        Assert.DoesNotContain("/Encrypt", System.Text.Encoding.Latin1.GetString(raw));
        Assert.NotNull(ps.Internals.FirstDocumentID);

        // XMP: PDF/A kimliği, geçerli XML, Info ile aynı değerler.
        var meta = cat.Elements.GetDictionary("/Metadata")!;
        Assert.False(meta.Elements.ContainsKey("/Filter"));
        var xml = System.Text.Encoding.UTF8.GetString(meta.Stream.Value);
        var x = System.Xml.Linq.XDocument.Parse(xml[xml.IndexOf("<x:xmpmeta", StringComparison.Ordinal)..(xml.IndexOf("</x:xmpmeta>", StringComparison.Ordinal) + 12)]);
        string V(string ns, string local) => x.Descendants(System.Xml.Linq.XName.Get(local, ns)).First().Value;
        Assert.Equal("2", V("http://www.aiim.org/pdfa/ns/id/", "part"));
        Assert.Equal("B", V("http://www.aiim.org/pdfa/ns/id/", "conformance"));
        Assert.Equal("Tapu & <Ruhsat>", V("http://purl.org/dc/elements/1.1/", "title"));
        Assert.Equal("Ayşe Yılmaz", V("http://purl.org/dc/elements/1.1/", "creator"));
        Assert.Equal(ps.Info.Elements.GetString("/Producer"), V("http://ns.adobe.com/pdf/1.3/", "Producer"));
        Assert.Equal("tapu", V("http://ns.adobe.com/pdf/1.3/", "Keywords"));
        Assert.Equal(PdfA.XmpDateFromPdf(ps.Info.Elements.GetString("/CreationDate")), V("http://ns.adobe.com/xap/1.0/", "CreateDate"));
        Assert.Equal(PdfA.XmpDateFromPdf(ps.Info.Elements.GetString("/ModDate")), V("http://ns.adobe.com/xap/1.0/", "ModifyDate"));

        // Çıkış amacı: sRGB ICC profili.
        var intent = cat.Elements.GetArray("/OutputIntents")!.Elements.GetDictionary(0)!;
        Assert.Equal("/GTS_PDFA1", intent.Elements.GetName("/S"));
        var icc = intent.Elements.GetDictionary("/DestOutputProfile")!;
        Assert.Equal(3, icc.Elements.GetInteger("/N"));
        var prof = icc.Stream.UnfilteredValue;
        Assert.Equal(prof.Length, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(prof));
        Assert.Equal("mntrRGB XYZ ", System.Text.Encoding.ASCII.GetString(prof, 12, 12));
        Assert.Equal("acsp", System.Text.Encoding.ASCII.GetString(prof, 36, 4));

        // Metin katmanı yazı tipi gömülü, CIDToGIDMap var.
        var fonts = ps.Pages[0].Resources.Elements.GetDictionary("/Font")!;
        foreach (var k in fonts.Elements.Keys)
        {
            var cid = fonts.Elements.GetDictionary(k)!.Elements.GetArray("/DescendantFonts")!.Elements.GetDictionary(0)!;
            Assert.Equal("/Identity", cid.Elements.GetName("/CIDToGIDMap"));
            var fd = cid.Elements.GetDictionary("/FontDescriptor")!;
            Assert.True(fd.Elements.ContainsKey("/FontFile2") || fd.Elements.ContainsKey("/FontFile3"));
        }

        // PDF/A ile parola birlikte istenemez.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Exporter.SavePdfAsync(s, s.Pages, path + "2", new PdfExportOptions { PdfA = true, UserPassword = "1" }, Fx.Font));
    }

    [Fact]
    public void SrgbProfileConvertsLikeSrgb()
    {
        var p = SrgbProfile.Create();
        Assert.Equal(0x02100000, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(p.AsSpan(8)));
        Assert.Equal(0, p.Length % 4);
        Assert.Equal("2026-12-18T10:22:24+03:00", PdfA.XmpDateFromPdf("D:20261218102224+03'00'"));
        Assert.Equal("2026-12-18T10:22:24Z", PdfA.XmpDateFromPdf("D:20261218102224Z"));
    }

    [Fact]
    public async Task SavesEncryptedPdfWithMetadataAndSinglePageFiles()
    {
        var s = await SessionWithTwoPagesAsync();
        var dir = Fx.TempDir();
        var path = Path.Combine(dir, "gizli.pdf");
        await Exporter.SavePdfAsync(s, s.Pages, path, new PdfExportOptions { Title = "Tapu belgesi", Author = "Mesly", UserPassword = "1234", AllowPrint = false }, Fx.Font);
        await Assert.ThrowsAnyAsync<Exception>(() => PdfDocument.OpenAsync(path));
        using (var doc = await PdfDocument.OpenAsync(path, "1234")) Assert.Equal(2, doc.PageCount);
        using (var ps = PdfSharp.Pdf.IO.PdfReader.Open(path, "1234", PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
            Assert.Equal("Tapu belgesi", ps.Info.Title);

        var single = await Exporter.SavePdfAsync(s, s.Pages, Path.Combine(dir, "tek.pdf"), new PdfExportOptions { SinglePagePerFile = true }, Fx.Font);
        Assert.Equal(new[] { "tek_0001.pdf", "tek_0002.pdf" }, single.Select(Path.GetFileName));
        using var one = await PdfDocument.OpenAsync(single[0]);
        Assert.Equal(1, one.PageCount);
    }

    [Fact]
    public async Task SavesImagesNumberedOrAsMultiPageTiffAndText()
    {
        var s = await SessionWithTwoPagesAsync();
        var dir = Fx.TempDir();
        var jpgs = await Exporter.SaveImagesAsync(s, s.Pages, Path.Combine(dir, "sayfa.jpg"));
        Assert.Equal(new[] { "sayfa_0001.jpg", "sayfa_0002.jpg" }, jpgs.Select(Path.GetFileName));
        var tif = await Exporter.SaveImagesAsync(s, s.Pages, Path.Combine(dir, "hepsi.tif"));
        Assert.Single(tif);
        Assert.Equal(2, new RawCodec().DecodeFrames(File.ReadAllBytes(tif[0])).Count);
        var txt = Path.Combine(dir, "metin.txt");
        Exporter.SaveText(s.Pages, txt);
        Assert.Contains("İstanbul", File.ReadAllText(txt));
    }

    [Fact]
    public async Task ImportsPdfPagesAndImageFiles()
    {
        var dir = Fx.TempDir();
        var pdf = await Fx.SaveNumberedAsync(dir, "girdi.pdf", 3);
        var s = NewSession();
        var pages = await Importer.ImportAsync(s, new RawCodec(), pdf, renderDpi: 100);
        Assert.Equal(3, pages.Count);
        Assert.All(pages, p => Assert.Equal(100, p.Dpi));
        Assert.Equal(827, pages[0].Width, 2.0);   // A4 @ 100 dpi
        var img = Path.Combine(dir, "iki.tif");
        File.WriteAllBytes(img, new RawCodec().EncodeTiff(new[] { Img(20, 30), Img(40, 10) }, 150));
        var frames = await Importer.ImportAsync(s, new RawCodec(), img);
        Assert.Equal(new[] { (20, 30), (40, 10) }, frames.Select(f => (f.Width, f.Height)));
        Assert.All(frames, f => Assert.Equal(150, f.Dpi));
    }

    // ─────────────── Yön ve yüksek çözünürlük (gerçek OCR) ───────────────

    private static async Task<BgraImage> TextPageAsync(int dpi)
    {
        using var doc = await PdfDocument.CreateAsync(PaperSize.A5.ToPoints(), 1);
        await doc.AddTextAsync(0, "Mesly tarama denemesi", 40, 520, 22, Fx.Font);
        await doc.AddTextAsync(0, "İstanbul Ankara İzmir Bursa", 40, 480, 22, Fx.Font);
        await doc.AddTextAsync(0, "Güneşli bir günde çarşıya gittik.", 40, 440, 18, Fx.Font);
        return await PdfTools.RenderAtDpiAsync(doc, 0, dpi);
    }

    [Fact]
    public async Task SidewaysScanIsTurnedUprightLosslessly()
    {
        var upright = await TextPageAsync(200);
        var s = NewSession();
        foreach (int q in new[] { 1, 2 })
        {
            var sideways = ImageOps.RotateQuarter(upright, q);
            var scanned = new ScannedPage { Data = RawCodec.Encode(sideways, 200), Format = ScannedFormat.Png, Dpi = 200 };
            var r = PostScan.Process(s, scanned, new ScanProfile { Deskew = false, ExcludeBlank = false }, default);
            Assert.NotNull(r.Page);
            Assert.Equal((4 - q) % 4, r.Page!.QuarterTurns);                       // dosya aynı, yalnız dönüş bilgisi
            Assert.Equal((upright.Width, upright.Height), (r.Page.DisplayWidth, r.Page.DisplayHeight));
        }
    }

    [Fact]
    public async Task HighResolutionPageIsRecognizedAtOcrDpiAndBoxesScaledBack()
    {
        var img = await TextPageAsync(600);
        var s = NewSession();
        var p = s.CreatePage(img, 600, PageImageFormat.Png);
        var r = await PostScan.RecognizeAsync(s, p, "tur+eng");
        Assert.Equal((img.Width, img.Height, 600), (r.Ocr!.Width, r.Ocr.Height, r.Ocr.Dpi));
        var w = r.Ocr.Words.First(x => x.Text.Contains("Ankara"));
        // "Ankara" ikinci satırda, solda: 600 dpi'de y ≈ (595-480)/72*600 ≈ 960 civarı (taban çizgisi).
        Assert.InRange(w.Bottom, 850, 1050);
        Assert.Contains("İstanbul", OcrText.PlainText(r.Ocr));
    }

    // ─────────────── Belge içinde serbest metin düzenleme ───────────────

    private static OcrPage TwoLines() => new(1000, 300, 300, new[]
    {
        new OcrWord("Bu", 100, 50, 150, 80, 95, 0, 0, 78), new OcrWord("talehimizin", 160, 50, 400, 80, 40, 0, 0, 78), new OcrWord("yeniden", 410, 50, 560, 80, 92, 0, 0, 78),
        new OcrWord("değerlendirilmesini", 100, 120, 500, 150, 90, 0, 1, 148), new OcrWord("rica", 510, 120, 600, 150, 93, 0, 1, 148), new OcrWord("ederiz.", 610, 120, 740, 150, 94, 0, 1, 148),
    }, "tur");

    [Fact]
    public void PageTextEditKeepsBoxesWhenWordCountIsSame()
    {
        var p = TwoLines();
        var r = OcrText.ApplyPageText(p, "Bu talebimizin yeniden\ndeğerlendirilmesini rica ederiz.");
        Assert.Equal(6, r.Words.Count);
        Assert.Equal("talebimizin", r.Words[1].Text);
        Assert.True(OcrText.IsCorrected(r.Words[1]));
        Assert.Equal((160, 400), (r.Words[1].Left, r.Words[1].Right)); // kutu aynı
        Assert.False(OcrText.IsCorrected(r.Words[0]));                  // değişmeyen sözcük dokunulmaz
        Assert.Same(p, OcrText.ApplyPageText(p, OcrText.PlainText(p)));  // aynı metin: değişiklik yok
    }

    [Fact]
    public void PageTextEditSplitsMergesRemovesAndAddsWords()
    {
        var p = TwoLines();
        // Satır içinde sözcük bölme: kutular satıra paylaştırılır, satır sırası korunur.
        var a = OcrText.ApplyPageText(p, "Bu talep imizin yeniden\ndeğerlendirilmesini rica ederiz.");
        Assert.Equal(new[] { "Bu", "talep", "imizin", "yeniden" }, OcrText.Lines(a)[0].Words.Select(i => a.Words[i].Text));
        var l0 = OcrText.Lines(a)[0].Words.Select(i => a.Words[i]).ToList();
        Assert.True(l0.Zip(l0.Skip(1)).All(x => x.First.Right <= x.Second.Left + 1));
        Assert.InRange(l0[0].Left, 100, 101); Assert.InRange(l0[^1].Right, 559, 560);
        // Satır silme.
        var b = OcrText.ApplyPageText(p, "değerlendirilmesini rica ederiz.");
        Assert.Equal("değerlendirilmesini rica ederiz.", OcrText.PlainText(b));
        // İki satırı tek satırda yazma: sözcükler yine iki satıra dağılır, hiçbiri kaybolmaz.
        var c = OcrText.ApplyPageText(p, "Bu talebimizin yeniden değerlendirilmesini rica ederiz.");
        Assert.Equal(6, c.Words.Count);
        Assert.Equal("Bu talebimizin yeniden değerlendirilmesini rica ederiz.", string.Join(" ", c.Words.Select(w => w.Text)));
        // Yeni satır ekleme: önceki satırla birleşmeden kaybolmaz.
        var d = OcrText.ApplyPageText(p, "Bu talehimizin yeniden\ndeğerlendirilmesini rica ederiz.\nSaygılarımızla");
        Assert.Contains("Saygılarımızla", OcrText.PlainText(d));
        // Tek satır düzenleme.
        var e = OcrText.ReplaceLine(p, OcrText.Lines(p)[1].Words, "incelenmesini rica ederiz");
        Assert.Equal("Bu talehimizin yeniden" + Environment.NewLine + "incelenmesini rica ederiz", OcrText.PlainText(e));
    }
}
