using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeslyPdfReader.App.Services;
using MeslyPdfReader.Core;
using MeslyPdfReader.Scan;

namespace MeslyPdfReader.App.Shell;

/// <summary>Windows görüntü kodlayıcıları (WIC) ile sayfa görüntüsü okuma/yazma.</summary>
public sealed class WpfPageCodec : IPageCodec, IFrameDecoder
{
    public static WpfPageCodec Instance { get; } = new();

    public BgraImage Decode(byte[] data)
    {
        using var ms = new MemoryStream(data);
        var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        return ImageCodec.FromBitmapSource(frame);
    }

    public IReadOnlyList<DecodedFrame> DecodeFrames(byte[] data)
    {
        using var ms = new MemoryStream(data);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        return dec.Frames.Select(f => new DecodedFrame(ImageCodec.FromBitmapSource(f), f.DpiX is > 10 and < 5000 ? (int)Math.Round(f.DpiX) : 200)).ToList();
    }

    public byte[] EncodeJpeg(BgraImage img, int quality, int dpi) => ImageCodec.EncodeJpeg(img, quality, dpi, IsGray(img));
    public byte[] EncodePng(BgraImage img, int dpi) => ImageCodec.EncodePng(img, dpi);

    public byte[] EncodeBmp(BgraImage img, int dpi) => Encode(new BmpBitmapEncoder(), new[] { img }, dpi);

    public byte[] EncodeTiff(IReadOnlyList<BgraImage> pages, int dpi) => Encode(new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw }, pages, dpi);

    private static byte[] Encode(BitmapEncoder enc, IEnumerable<BgraImage> pages, int dpi)
    {
        foreach (var p in pages)
        {
            var bs = BitmapSource.Create(p.Width, p.Height, dpi, dpi, PixelFormats.Bgra32, null, p.Pixels, p.Stride);
            var conv = new FormatConvertedBitmap(bs, IsGray(p) ? PixelFormats.Gray8 : PixelFormats.Bgr24, null, 0);
            conv.Freeze();
            enc.Frames.Add(BitmapFrame.Create(conv));
        }
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>Tüm örneklenen pikseller gri mi (gri JPEG daha küçüktür).</summary>
    private static bool IsGray(BgraImage img)
    {
        int step = Math.Max(1, img.Width * img.Height / 20000);
        for (int i = 0; i < img.Width * img.Height; i += step)
        {
            int o = (i / img.Width) * img.Stride + (i % img.Width) * 4;
            if (Math.Abs(img.Pixels[o] - img.Pixels[o + 1]) > 6 || Math.Abs(img.Pixels[o + 1] - img.Pixels[o + 2]) > 6) return false;
        }
        return true;
    }

    /// <summary>Küçük resim: dosyadan hızlı ölçekli çözme (JPEG'de çözücü doğrudan küçültür) + döndürme.</summary>
    public static BitmapSource Thumbnail(string path, int quarterTurns, int maxSide)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.UriSource = new Uri(path);
        bi.DecodePixelWidth = maxSide;
        bi.EndInit();
        bi.Freeze();
        if (quarterTurns % 4 == 0) return bi;
        var tb = new TransformedBitmap(bi, new RotateTransform(90 * (quarterTurns % 4)));
        tb.Freeze();
        return tb;
    }

    /// <summary>Büyük önizleme: tam görüntü (döndürülmüş).</summary>
    public static BitmapSource Full(string path, int quarterTurns, int maxSide = 2400)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.UriSource = new Uri(path);
        bi.EndInit();
        bi.Freeze();
        BitmapSource src = bi;
        double scale = Math.Min(1, maxSide / (double)Math.Max(bi.PixelWidth, bi.PixelHeight));
        if (scale < 0.999) { var sb = new TransformedBitmap(bi, new ScaleTransform(scale, scale)); sb.Freeze(); src = sb; }
        if (quarterTurns % 4 == 0) return src;
        var tb = new TransformedBitmap(src, new RotateTransform(90 * (quarterTurns % 4)));
        tb.Freeze();
        return tb;
    }
}
