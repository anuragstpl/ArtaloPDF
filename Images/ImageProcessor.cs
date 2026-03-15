using System.IO.Compression;

namespace ArtaloPDF.Images;

public enum ImageFormat { Jpeg, Png, Unknown }

public sealed class ProcessedImage
{
    public ImageFormat Format      { get; set; }
    public int         Width       { get; set; }
    public int         Height      { get; set; }
    public string      ColorSpace  { get; set; } = "/DeviceRGB";
    public int         BitsPerComponent { get; set; } = 8;
    public string      Filter      { get; set; } = "/FlateDecode";
    public byte[]      ImageData   { get; set; } = Array.Empty<byte>();
    public byte[]?     SoftMaskData{ get; set; }   // alpha channel for SMask
    public string?     PaletteHex  { get; set; }   // for indexed color space
}

internal static class ImageProcessor
{
    public static ProcessedImage? Process(byte[] data)
    {
        if (data.Length < 4) return null;

        // Detect JPEG: FF D8
        if (data[0] == 0xFF && data[1] == 0xD8)
        {
            var jpeg = JpegImage.TryParse(data);
            if (jpeg is null) return null;
            return new ProcessedImage
            {
                Format    = ImageFormat.Jpeg,
                Width     = jpeg.Width,
                Height    = jpeg.Height,
                ColorSpace= jpeg.ColorSpace,
                BitsPerComponent = 8,
                Filter    = "/DCTDecode",
                ImageData = data   // JPEG embedded as-is with DCTDecode
            };
        }

        // Detect PNG: 89 50 4E 47
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            var png = PngDecoder.TryDecode(data);
            if (png is null) return null;

            // Re-compress RGB data with FlateDecode for PDF embedding
            byte[] compressed = Compress(png.RgbData);
            byte[]? alphaMask = null;

            if (png.HasAlpha && png.AlphaData is not null)
                alphaMask = Compress(png.AlphaData);

            return new ProcessedImage
            {
                Format    = ImageFormat.Png,
                Width     = png.Width,
                Height    = png.Height,
                ColorSpace= png.ColorSpace,
                BitsPerComponent = Math.Min(8, png.BitDepth),
                Filter    = "/FlateDecode",
                ImageData = compressed,
                SoftMaskData = alphaMask
            };
        }

        // Unknown format — skip
        Console.Error.WriteLine("[ArtaloPDF] Warning: Unknown image format, skipping.");
        return null;
    }

    private static byte[] Compress(byte[] data)
    {
        using var ms  = new MemoryStream();
        // Write zlib header (CMF=0x78, FLG=0x9C for deflate default compression)
        ms.WriteByte(0x78);
        ms.WriteByte(0x9C);
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(data, 0, data.Length);
        // Write Adler32 checksum
        uint adler = ComputeAdler32(data);
        ms.WriteByte((byte)(adler >> 24));
        ms.WriteByte((byte)(adler >> 16));
        ms.WriteByte((byte)(adler >> 8));
        ms.WriteByte((byte)(adler));
        return ms.ToArray();
    }

    private static uint ComputeAdler32(byte[] data)
    {
        const uint MOD_ADLER = 65521;
        uint a = 1, b = 0;
        foreach (byte byt in data)
        {
            a = (a + byt) % MOD_ADLER;
            b = (b + a)   % MOD_ADLER;
        }
        return (b << 16) | a;
    }
}
