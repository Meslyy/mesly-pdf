using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeslyPdfReader.Core;

namespace MeslyPdfReader.Scan;

/// <summary>Görüntü okuma/yazma (uygulama WPF kodlayıcısını, testler basit bir kodlayıcıyı verir).</summary>
public interface IPageCodec
{
    BgraImage Decode(byte[] data);
    byte[] EncodeJpeg(BgraImage img, int quality, int dpi);
    byte[] EncodePng(BgraImage img, int dpi);
    /// <summary>Çok sayfalı TIFF; desteklenmiyorsa NotSupportedException.</summary>
    byte[] EncodeTiff(IReadOnlyList<BgraImage> pages, int dpi);
    byte[] EncodeBmp(BgraImage img, int dpi);
}

public enum PageImageFormat { Jpeg, Png }

/// <summary>Oturumdaki bir sayfanın değişmez durumu.</summary>
public sealed record PageState
{
    public required Guid Id { get; init; }
    /// <summary>Oturum klasörüne göre dosya adı.</summary>
    public required string ImageFile { get; init; }
    public required string OriginalFile { get; init; }
    public required PageImageFormat Format { get; init; }
    public required int Dpi { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>Kayıpsız döndürme (saat yönünde 90° adım); görüntü dosyasına yazılmaz.</summary>
    public int QuarterTurns { get; init; }
    /// <summary>Görüntülendiği yöndeki (döndürme uygulanmış) OCR sonucu; düzeltmeler burada tutulur.</summary>
    public OcrPage? Ocr { get; init; }
    /// <summary>Kullanıcı tanınan metni kontrol edip onayladı.</summary>
    public bool OcrChecked { get; init; }

    [JsonIgnore] public int DisplayWidth => QuarterTurns % 2 == 0 ? Width : Height;
    [JsonIgnore] public int DisplayHeight => QuarterTurns % 2 == 0 ? Height : Width;
    [JsonIgnore] public bool Edited => ImageFile != OriginalFile || QuarterTurns != 0;
}

/// <summary>
/// Tarama oturumu: sayfa listesi, geri al/yinele ve diske kayıt. Görüntüyü değiştiren her işlem yeni dosya yazar,
/// eski dosyalar oturum temizlenene kadar silinmez (geri alma anında çalışır).
/// </summary>
public sealed class ScanSession
{
    public const int MaxUndo = 50;
    private const string StateFile = "state.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly Stack<ImmutableList<PageState>> _undo = new(), _redo = new();
    private readonly object _ioLock = new();

    public string Folder { get; }
    public IPageCodec Codec { get; }
    public ImmutableList<PageState> Pages { get; private set; } = ImmutableList<PageState>.Empty;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>Son PDF/görüntü kaydından sonra değişiklik var mı.</summary>
    public bool Dirty { get; private set; }

    public event Action? Changed;

    public ScanSession(string folder, IPageCodec codec)
    {
        Folder = folder;
        Codec = codec;
        Directory.CreateDirectory(folder);
    }

    public string PathOf(string file) => Path.Combine(Folder, file);

    /// <summary>Küçük resim önbelleği (oturum klasörünün altında; görüntü dosyası adıyla).</summary>
    public const string ThumbFolder = "thumbs";
    public string ThumbPathOf(string imageFile) => Path.Combine(Folder, ThumbFolder, Path.GetFileNameWithoutExtension(imageFile) + ".jpg");

    // ─────────────── Değişiklik ───────────────

    /// <summary>Sayfa listesini değiştirir (geri alınabilir). Liste aynı kalırsa hiçbir şey olmaz.</summary>
    public void Apply(Func<ImmutableList<PageState>, ImmutableList<PageState>> change)
    {
        var before = Pages;
        var after = change(before);
        if (ReferenceEquals(before, after) || before.SequenceEqual(after)) return;
        _undo.Push(before);
        while (_undo.Count > MaxUndo) TrimOldest();
        _redo.Clear();
        Pages = after; Dirty = true;
        Persist();
        Changed?.Invoke();
    }

    private void TrimOldest()
    {
        var items = _undo.ToArray(); // en yeni başta
        _undo.Clear();
        for (int i = items.Length - 2; i >= 0; i--) _undo.Push(items[i]);
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(Pages);
        Pages = _undo.Pop(); Dirty = true;
        Persist(); Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(Pages);
        Pages = _redo.Pop(); Dirty = true;
        Persist(); Changed?.Invoke();
        return true;
    }

    public void MarkSaved() { Dirty = false; Persist(); Changed?.Invoke(); }

    /// <summary>Tüm sayfaları ve dosyaları siler (geri alınamaz).</summary>
    public void Clear()
    {
        _undo.Clear(); _redo.Clear();
        Pages = ImmutableList<PageState>.Empty; Dirty = false;
        lock (_writeLock) _pendingWrite = null;
        _writeGate.Wait();
        try
        {
            lock (_ioLock)
            {
                foreach (var f in Directory.EnumerateFiles(Folder)) { try { File.Delete(f); } catch { } }
                var thumbs = Path.Combine(Folder, ThumbFolder);
                if (Directory.Exists(thumbs)) { try { Directory.Delete(thumbs, true); } catch { } }
            }
        }
        finally { _writeGate.Release(); }
        Changed?.Invoke();
    }

    // ─────────────── Görüntü dosyaları ───────────────

    /// <summary>Yeni bir görüntüyü oturuma yazar ve sayfa durumu oluşturur (listeye eklemez).</summary>
    public PageState CreatePage(byte[] encoded, PageImageFormat format, int dpi, int width, int height)
    {
        var id = Guid.NewGuid();
        var file = WriteFile(encoded, format);
        return new PageState { Id = id, ImageFile = file, OriginalFile = file, Format = format, Dpi = dpi, Width = width, Height = height };
    }

    public PageState CreatePage(BgraImage img, int dpi, PageImageFormat format, int jpegQuality = 92)
    {
        var data = format == PageImageFormat.Jpeg ? Codec.EncodeJpeg(img, jpegQuality, dpi) : Codec.EncodePng(img, dpi);
        return CreatePage(data, format, dpi, img.Width, img.Height);
    }

    private string WriteFile(byte[] data, PageImageFormat format)
    {
        var name = Guid.NewGuid().ToString("N") + (format == PageImageFormat.Jpeg ? ".jpg" : ".png");
        lock (_ioLock) File.WriteAllBytes(PathOf(name), data);
        return name;
    }

    /// <summary>Sayfanın görüntüsü, döndürme uygulanmış olarak.</summary>
    public BgraImage LoadDisplayed(PageState p) => ImageOps.RotateQuarter(LoadRaw(p), p.QuarterTurns);

    public BgraImage LoadRaw(PageState p) => Codec.Decode(File.ReadAllBytes(PathOf(p.ImageFile)));

    public byte[] ReadBytes(PageState p) => File.ReadAllBytes(PathOf(p.ImageFile));

    /// <summary>
    /// Sayfanın görüntüsünü değiştirir: yeni görüntü (görüntülendiği yönde) yazılır, döndürme sıfırlanır, OCR düşer.
    /// Biçim: siyah-beyaz görüntü PNG, değilse sayfanın kendi biçimi.
    /// </summary>
    public PageState WithImage(PageState p, BgraImage displayed, bool? forcePng = null)
    {
        var fmt = forcePng == true ? PageImageFormat.Png : p.Format;
        var data = fmt == PageImageFormat.Jpeg ? Codec.EncodeJpeg(displayed, 92, p.Dpi) : Codec.EncodePng(displayed, p.Dpi);
        return p with { ImageFile = WriteFile(data, fmt), Format = fmt, Width = displayed.Width, Height = displayed.Height, QuarterTurns = 0, Ocr = null, OcrChecked = false };
    }

    /// <summary>Orijinal taranan görüntüye döner.</summary>
    public PageState Reset(PageState p)
    {
        if (!p.Edited) return p;
        var img = Codec.Decode(File.ReadAllBytes(PathOf(p.OriginalFile)));
        var fmt = Path.GetExtension(p.OriginalFile) == ".jpg" ? PageImageFormat.Jpeg : PageImageFormat.Png;
        return p with { ImageFile = p.OriginalFile, Format = fmt, Width = img.Width, Height = img.Height, QuarterTurns = 0, Ocr = null, OcrChecked = false };
    }

    // ─────────────── Kalıcılık ───────────────

    private sealed record Stored(int Version, List<PageState> Pages, bool Saved = false);

    /// <summary>Geri yüklenen oturumun son değiştiği an (yoksa null).</summary>
    public DateTime? LastModified { get; private set; }

    private ImmutableList<PageState>? _pendingWrite;
    private bool _writerRunning;
    private readonly object _writeLock = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>
    /// Oturum kaydı arka planda ve birleştirilerek yapılır: art arda gelen değişikliklerde yalnız son durum yazılır,
    /// arayüz iş parçacığı diske yazmayı beklemez.
    /// </summary>
    private void Persist()
    {
        lock (_writeLock)
        {
            _pendingWrite = Pages;
            if (_writerRunning) return;
            _writerRunning = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(250).ConfigureAwait(false);
            while (true)
            {
                ImmutableList<PageState>? list;
                lock (_writeLock)
                {
                    list = _pendingWrite; _pendingWrite = null;
                    if (list is null) { _writerRunning = false; return; }
                }
                await _writeGate.WaitAsync().ConfigureAwait(false);
                try { Write(list); } finally { _writeGate.Release(); }
            }
        });
    }

    private void Write(ImmutableList<PageState> list)
    {
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(new Stored(1, list.ToList(), !Dirty), Json);
            lock (_ioLock)
            {
                var tmp = PathOf(StateFile + ".tmp");
                File.WriteAllBytes(tmp, json);
                File.Move(tmp, PathOf(StateFile), true);
            }
        }
        catch (IOException) { /* oturum kaydı en iyi çaba; asıl veri görüntü dosyalarında */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Bekleyen oturum kaydını hemen yazar (kapanışta ve testlerde).</summary>
    public void Flush()
    {
        lock (_writeLock) { _pendingWrite = null; }
        _writeGate.Wait();
        try { if (Pages.Count > 0 || File.Exists(PathOf(StateFile))) Write(Pages); } finally { _writeGate.Release(); }
    }

    /// <summary>Önceki oturumu yükler; dosyası eksik sayfalar atlanır. Yüklenen sayfa sayısı döner.</summary>
    public int Restore()
    {
        var path = PathOf(StateFile);
        if (!File.Exists(path)) return 0;
        try
        {
            var st = JsonSerializer.Deserialize<Stored>(File.ReadAllBytes(path), Json);
            if (st?.Pages is null) return 0;
            var ok = st.Pages.Where(p => File.Exists(PathOf(p.ImageFile)) && File.Exists(PathOf(p.OriginalFile))).ToImmutableList();
            Pages = ok; _undo.Clear(); _redo.Clear(); Dirty = ok.Count > 0 && !st.Saved;
            LastModified = File.GetLastWriteTime(path);
            Changed?.Invoke();
            return ok.Count;
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { return 0; }
    }

    /// <summary>Hiçbir sürümde (şu an, geri al/yinele) kullanılmayan görüntü dosyalarını siler.</summary>
    public int CollectGarbage()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { StateFile };
        foreach (var list in _undo.Concat(_redo).Append(Pages))
            foreach (var p in list) { used.Add(p.ImageFile); used.Add(p.OriginalFile); }
        int n = 0;
        lock (_ioLock)
        {
            foreach (var f in Directory.EnumerateFiles(Folder))
                if (!used.Contains(Path.GetFileName(f)) && !f.EndsWith(".tmp", StringComparison.Ordinal)) { try { File.Delete(f); n++; } catch { } }
            var thumbs = Path.Combine(Folder, ThumbFolder);
            if (Directory.Exists(thumbs))
            {
                var stems = new HashSet<string>(used.Select(Path.GetFileNameWithoutExtension)!, StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.EnumerateFiles(thumbs))
                    if (!stems.Contains(Path.GetFileNameWithoutExtension(f))) { try { File.Delete(f); } catch { } }
            }
        }
        return n;
    }
}
