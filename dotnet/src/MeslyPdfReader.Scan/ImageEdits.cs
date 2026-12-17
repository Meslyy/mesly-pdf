using MeslyPdfReader.Core;

namespace MeslyPdfReader.Scan;

/// <summary>Sayfa görüntüsü düzenlemeleri. Hepsi yeni görüntü döndürür; kaynak değişmez.</summary>
public static class ImageEdits
{
    private static BgraImage New(int w, int h) => new() { Width = w, Height = h, Stride = w * 4, Pixels = new byte[w * h * 4] };

    private static BgraImage MapRgb(BgraImage src, byte[] lut)
    {
        var dst = New(src.Width, src.Height);
        Parallel.For(0, src.Height, y =>
        {
            int si = y * src.Stride, di = y * dst.Stride;
            for (int x = 0; x < src.Width; x++, si += 4, di += 4)
            {
                dst.Pixels[di] = lut[src.Pixels[si]];
                dst.Pixels[di + 1] = lut[src.Pixels[si + 1]];
                dst.Pixels[di + 2] = lut[src.Pixels[si + 2]];
                dst.Pixels[di + 3] = 255;
            }
        });
        return dst;
    }

    /// <summary>Parlaklık ve kontrast, ikisi de -100…+100 (0 = değişiklik yok).</summary>
    public static BgraImage BrightnessContrast(BgraImage src, int brightness, int contrast)
    {
        brightness = Math.Clamp(brightness, -100, 100); contrast = Math.Clamp(contrast, -100, 100);
        double c = contrast >= 0 ? 1 + contrast / 50.0 : 1 + contrast / 100.0; // +100 → ×3, -100 → ×0
        double b = brightness * 1.28;
        var lut = new byte[256];
        for (int i = 0; i < 256; i++) lut[i] = (byte)Math.Clamp(Math.Round((i - 127.5) * c + 127.5 + b), 0, 255);
        return MapRgb(src, lut);
    }

    private static int Luma(byte[] p, int i) => (p[i + 2] * 299 + p[i + 1] * 587 + p[i] * 114) / 1000;

    public static BgraImage Grayscale(BgraImage src)
    {
        var dst = New(src.Width, src.Height);
        Parallel.For(0, src.Height, y =>
        {
            int si = y * src.Stride, di = y * dst.Stride;
            for (int x = 0; x < src.Width; x++, si += 4, di += 4)
            {
                byte v = (byte)Luma(src.Pixels, si);
                dst.Pixels[di] = dst.Pixels[di + 1] = dst.Pixels[di + 2] = v; dst.Pixels[di + 3] = 255;
            }
        });
        return dst;
    }

    /// <summary>Siyah-beyaz: eşik 0…255; altı siyah. <paramref name="threshold"/> null ise Otsu ile seçilir.</summary>
    public static BgraImage BlackWhite(BgraImage src, int? threshold = null)
    {
        int t = threshold ?? ImageOps.OtsuThreshold(ImageOps.ToGray(src));
        var dst = New(src.Width, src.Height);
        Parallel.For(0, src.Height, y =>
        {
            int si = y * src.Stride, di = y * dst.Stride;
            for (int x = 0; x < src.Width; x++, si += 4, di += 4)
            {
                byte v = Luma(src.Pixels, si) < t ? (byte)0 : (byte)255;
                dst.Pixels[di] = dst.Pixels[di + 1] = dst.Pixels[di + 2] = v; dst.Pixels[di + 3] = 255;
            }
        });
        return dst;
    }

    /// <summary>Dikdörtgen kırpma (piksel). Görüntü dışına taşan kısım kesilir.</summary>
    public static BgraImage Crop(BgraImage src, int x, int y, int w, int h)
    {
        x = Math.Clamp(x, 0, src.Width - 1); y = Math.Clamp(y, 0, src.Height - 1);
        w = Math.Clamp(w, 1, src.Width - x); h = Math.Clamp(h, 1, src.Height - y);
        var dst = New(w, h);
        for (int r = 0; r < h; r++) Buffer.BlockCopy(src.Pixels, (y + r) * src.Stride + x * 4, dst.Pixels, r * dst.Stride, w * 4);
        return dst;
    }

    /// <summary>Görüntüyü iki parçaya böler. vertical=true: soldan/sağdan (dikey çizgiyle), false: üst/alt.</summary>
    public static (BgraImage First, BgraImage Second) Split(BgraImage src, bool vertical, double at = 0.5)
    {
        at = Math.Clamp(at, 0.05, 0.95);
        if (vertical)
        {
            int cut = (int)Math.Round(src.Width * at);
            return (Crop(src, 0, 0, cut, src.Height), Crop(src, cut, 0, src.Width - cut, src.Height));
        }
        int c2 = (int)Math.Round(src.Height * at);
        return (Crop(src, 0, 0, src.Width, c2), Crop(src, 0, c2, src.Width, src.Height - c2));
    }

    /// <summary>İki görüntüyü yan yana (horizontal) ya da alt alta birleştirir; boşluk beyazdır.</summary>
    public static BgraImage Combine(BgraImage a, BgraImage b, bool horizontal)
    {
        int w = horizontal ? a.Width + b.Width : Math.Max(a.Width, b.Width);
        int h = horizontal ? Math.Max(a.Height, b.Height) : a.Height + b.Height;
        var dst = New(w, h);
        Array.Fill(dst.Pixels, (byte)255);
        void Blit(BgraImage s, int ox, int oy)
        {
            for (int r = 0; r < s.Height; r++) Buffer.BlockCopy(s.Pixels, r * s.Stride, dst.Pixels, (oy + r) * dst.Stride + ox * 4, s.Width * 4);
        }
        Blit(a, 0, 0);
        if (horizontal) Blit(b, a.Width, 0); else Blit(b, 0, a.Height);
        return dst;
    }

    /// <summary>Çift doğrusal ölçekleme.</summary>
    public static BgraImage Resize(BgraImage src, int newWidth, int newHeight)
    {
        newWidth = Math.Max(1, newWidth); newHeight = Math.Max(1, newHeight);
        if (newWidth == src.Width && newHeight == src.Height) return src;
        var dst = New(newWidth, newHeight);
        double fx = (double)src.Width / newWidth, fy = (double)src.Height / newHeight;
        Parallel.For(0, newHeight, y =>
        {
            double sy = (y + 0.5) * fy - 0.5; int y0 = Math.Clamp((int)Math.Floor(sy), 0, src.Height - 1), y1 = Math.Min(y0 + 1, src.Height - 1);
            double ty = Math.Clamp(sy - y0, 0, 1);
            for (int x = 0; x < newWidth; x++)
            {
                double sx = (x + 0.5) * fx - 0.5; int x0 = Math.Clamp((int)Math.Floor(sx), 0, src.Width - 1), x1 = Math.Min(x0 + 1, src.Width - 1);
                double tx = Math.Clamp(sx - x0, 0, 1);
                int o = y * dst.Stride + x * 4;
                for (int c = 0; c < 3; c++)
                {
                    double v = src.Pixels[y0 * src.Stride + x0 * 4 + c] * (1 - tx) * (1 - ty) + src.Pixels[y0 * src.Stride + x1 * 4 + c] * tx * (1 - ty)
                             + src.Pixels[y1 * src.Stride + x0 * 4 + c] * (1 - tx) * ty + src.Pixels[y1 * src.Stride + x1 * 4 + c] * tx * ty;
                    dst.Pixels[o + c] = (byte)Math.Clamp(v + 0.5, 0, 255);
                }
                dst.Pixels[o + 3] = 255;
            }
        });
        return dst;
    }

    /// <summary>
    /// Boş sayfa: kenarlardan %5 içeride, beyazlık eşiğinden koyu piksellerin oranı kaplama eşiğinin altında.
    /// <paramref name="whiteThreshold"/> 0…100 (yüksek = açık griler de mürekkep sayılır), <paramref name="coveragePercent"/> 0…100 (yüzde onda bir adımlarla küçük değerler).
    /// </summary>
    public static bool IsBlank(BgraImage img, int whiteThreshold = 70, double coveragePercent = 0.15)
    {
        int limit = (int)Math.Round(255 * (1 - Math.Clamp(whiteThreshold, 0, 100) / 100.0 * 0.6)); // 70 → ~148
        int mx = img.Width / 20, my = img.Height / 20;
        long ink = 0, total = 0;
        int step = Math.Max(1, Math.Min(img.Width, img.Height) / 600);
        for (int y = my; y < img.Height - my; y += step)
            for (int x = mx; x < img.Width - mx; x += step)
            {
                total++;
                if (Luma(img.Pixels, y * img.Stride + x * 4) < limit) ink++;
            }
        return total > 0 && ink * 100.0 / total < coveragePercent;
    }
}
