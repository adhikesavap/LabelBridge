using System.Security.Cryptography;
using SkiaSharp;

namespace LabelBridge.Core;

/// <summary>
/// A packed 1-bit-per-pixel image. Bit value 1 = black dot, 0 = white. Rows are padded to whole bytes,
/// most significant bit first. This is the "final answer" for a label: every dot is already decided.
/// </summary>
public sealed class Raster1Bit
{
    public int Width { get; }
    public int Height { get; }
    public int Stride => (Width + 7) / 8;
    public byte[] Data { get; }

    public Raster1Bit(int width, int height, byte[]? data = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Raster must have positive size.");
        Width = width;
        Height = height;
        var expected = ((width + 7) / 8) * height;
        if (data is not null && data.Length != expected)
            throw new ArgumentException($"Expected {expected} bytes for {width}x{height}, got {data.Length}.", nameof(data));
        Data = data ?? new byte[expected];
    }

    public bool GetPixel(int x, int y)
    {
        CheckBounds(x, y);
        return (Data[y * Stride + (x >> 3)] & (0x80 >> (x & 7))) != 0;
    }

    public void SetPixel(int x, int y, bool black)
    {
        CheckBounds(x, y);
        var i = y * Stride + (x >> 3);
        var mask = (byte)(0x80 >> (x & 7));
        if (black) Data[i] |= mask; else Data[i] &= (byte)~mask;
    }

    public void FillRect(int x, int y, int w, int h, bool black = true)
    {
        for (var yy = Math.Max(0, y); yy < Math.Min(Height, y + h); yy++)
            for (var xx = Math.Max(0, x); xx < Math.Min(Width, x + w); xx++)
                SetPixel(xx, yy, black);
    }

    public int BlackCount()
    {
        var n = 0;
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                if (GetPixel(x, y)) n++;
        return n;
    }

    public string Sha256Hex() => Convert.ToHexString(SHA256.HashData(Data)).ToLowerInvariant();

    /// <summary>Encodes the raster as a PNG (black on white) for previews.</summary>
    public byte[] ToPng()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                bitmap.SetPixel(x, y, GetPixel(x, y) ? SKColors.Black : SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private void CheckBounds(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
            throw new ArgumentOutOfRangeException(nameof(x), $"Pixel ({x},{y}) is outside {Width}x{Height}.");
    }
}
