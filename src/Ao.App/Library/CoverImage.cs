using SkiaSharp;

namespace Ao.App.Library;

/// <summary>预览与各尺寸的 JPEG 共用一份已校正方向、铺白底的像素。</summary>
internal sealed class CoverImage : IDisposable
{
    internal SKBitmap Pixels { get; }
    internal int Width => Pixels.Width;
    internal int Height => Pixels.Height;

    private CoverImage(SKBitmap pixels) => Pixels = pixels;
    public void Dispose() => Pixels.Dispose();

    internal static CoverImage Load(string path)
    {
        using var file = File.OpenRead(path);
        using var codec = SKCodec.Create(file);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            throw new InvalidDataException(Loc.Get("Library.InvalidCoverImage"));

        int w = codec.Info.Width, h = codec.Info.Height;
        if (w <= 0 || h <= 0 || w > 16384 || h > 16384 || (long)w * h > 48_000_000)
            throw new InvalidDataException(Loc.Get("Library.UseAnImageUpTo48"));

        using var raw = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(raw.Info, raw.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException(Loc.Get("Library.TheImageIsIncompleteOrDamaged"));

        // EXIF 的 5–8 号方向交换宽高。正交矩阵直接映射像素边界，不经过插值。
        SKMatrix orientation = codec.EncodedOrigin switch
        {
            SKEncodedOrigin.TopRight    => new(-1, 0, w,  0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new(-1, 0, w,  0,-1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft  => new( 1, 0, 0,  0,-1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop     => new( 0, 1, 0,  1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop    => new( 0,-1, h,  1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new( 0,-1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom  => new( 0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity
        };
        bool transpose = orientation.ScaleX == 0;
        var image = new SKBitmap(transpose ? h : w, transpose ? w : h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        try
        {
            using var canvas = new SKCanvas(image);
            canvas.Clear(SKColors.White);
            canvas.SetMatrix(orientation);
            canvas.DrawBitmap(raw, 0, 0);
            return new(image);
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    internal CoverEdit Encode(float x, float y, float size, bool highResolution)
    {
        var selection = SKRect.Create(x, y, size, size);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        byte[] Jpeg(int side)
        {
            using var target = new SKBitmap(side, side, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(target);
            canvas.DrawBitmap(Pixels, selection, SKRect.Create(side, side), paint);
            using var jpeg = target.Encode(SKEncodedImageFormat.Jpeg, 95) ?? throw new IOException(Loc.Get("Library.CouldNotGenerateTheCover"));
            return jpeg.ToArray();
        }

        return new(Jpeg(512), Jpeg(256), highResolution ? Jpeg(1080) : null);
    }
}
