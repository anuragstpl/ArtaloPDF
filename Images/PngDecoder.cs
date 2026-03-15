using System.IO.Compression;

namespace ArtaloPDF.Images;

/// <summary>
/// Decodes PNG images to raw RGB(A) pixel data for embedding in PDF.
/// Handles color types 2 (RGB), 6 (RGBA), 0 (Grayscale), 3 (Indexed), 4 (Gray+Alpha).
/// </summary>
internal sealed class PngDecoder
{
    public int    Width      { get; private set; }
    public int    Height     { get; private set; }
    public int    BitDepth   { get; private set; }
    public int    ColorType  { get; private set; }  // 0=gray, 2=RGB, 3=indexed, 4=gray+A, 6=RGBA
    public bool   Interlaced { get; private set; }
    public byte[] Palette    { get; private set; } = Array.Empty<byte>();  // PLTE, 3 bytes per entry
    public byte[] RgbData    { get; private set; } = Array.Empty<byte>();  // raw RGB pixels
    public byte[]? AlphaData { get; private set; }  // alpha channel if present
    public bool HasAlpha     => ColorType == 4 || ColorType == 6 || (AlphaData is not null && AlphaData.Length > 0);

    public string ColorSpace => ColorType == 0 || ColorType == 4 ? "/DeviceGray" : "/DeviceRGB";

    public static PngDecoder? TryDecode(byte[] data)
    {
        if (data.Length < 8) return null;
        // PNG magic: 89 50 4E 47 0D 0A 1A 0A
        if (data[0] != 0x89 || data[1] != 0x50 || data[2] != 0x4E || data[3] != 0x47) return null;

        var dec = new PngDecoder();
        using var ms = new MemoryStream(data, 8, data.Length - 8);
        using var br = new BinaryReader(ms);

        var idatChunks = new List<byte[]>();

        try
        {
            while (ms.Position < ms.Length - 4)
            {
                int   length  = ReadBigEndianInt32(br);
                char  c1 = (char)br.ReadByte(), c2 = (char)br.ReadByte(),
                      c3 = (char)br.ReadByte(), c4 = (char)br.ReadByte();
                string type = $"{c1}{c2}{c3}{c4}";
                byte[] chunkData = length > 0 ? br.ReadBytes(length) : Array.Empty<byte>();
                int crc = ReadBigEndianInt32(br);  // skip CRC

                switch (type)
                {
                    case "IHDR":
                        if (chunkData.Length >= 13)
                        {
                            dec.Width     = ReadBigEndianInt32(chunkData, 0);
                            dec.Height    = ReadBigEndianInt32(chunkData, 4);
                            dec.BitDepth  = chunkData[8];
                            dec.ColorType = chunkData[9];
                            dec.Interlaced= chunkData[12] != 0;
                        }
                        break;

                    case "PLTE":
                        dec.Palette = chunkData;
                        break;

                    case "IDAT":
                        idatChunks.Add(chunkData);
                        break;

                    case "IEND":
                        goto doneReading;
                }
            }
        }
        catch { return null; }

        doneReading:
        if (dec.Width == 0 || dec.Height == 0) return null;
        if (dec.Interlaced)
        {
            Console.Error.WriteLine($"[ArtaloPDF] Warning: Interlaced PNG not supported, skipping image.");
            return null;
        }

        // Concatenate IDAT data and decompress
        int totalIdatLen = idatChunks.Sum(c => c.Length);
        byte[] compressed = new byte[totalIdatLen];
        int offset = 0;
        foreach (var chunk in idatChunks)
        {
            Buffer.BlockCopy(chunk, 0, compressed, offset, chunk.Length);
            offset += chunk.Length;
        }

        // PNG uses zlib: skip 2-byte zlib header (0x78 0x9C typically) before DeflateStream
        byte[] decompressed;
        try
        {
            using var compMs = new MemoryStream(compressed, 2, compressed.Length - 2);
            using var deflate= new DeflateStream(compMs, CompressionMode.Decompress);
            using var outMs  = new MemoryStream();
            deflate.CopyTo(outMs);
            decompressed = outMs.ToArray();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ArtaloPDF] Warning: PNG decompression failed: {ex.Message}");
            return null;
        }

        // Reverse PNG row filters
        int bytesPerPixel = GetBytesPerPixel(dec.ColorType, dec.BitDepth);
        int stride = dec.Width * bytesPerPixel + 1; // +1 for filter byte

        if (decompressed.Length < stride * dec.Height)
        {
            Console.Error.WriteLine($"[ArtaloPDF] Warning: PNG data too short after decompression.");
            return null;
        }

        byte[] pixels = new byte[dec.Width * dec.Height * bytesPerPixel];
        byte[] prevRow = new byte[dec.Width * bytesPerPixel];

        for (int row = 0; row < dec.Height; row++)
        {
            int filterByte = decompressed[row * stride];
            byte[] curRow  = new byte[dec.Width * bytesPerPixel];
            Buffer.BlockCopy(decompressed, row * stride + 1, curRow, 0, curRow.Length);

            ApplyFilter(filterByte, curRow, prevRow, bytesPerPixel);
            Buffer.BlockCopy(curRow, 0, pixels, row * dec.Width * bytesPerPixel, curRow.Length);
            prevRow = curRow;
        }

        // Separate RGB and Alpha channels if needed
        if (dec.ColorType == 6)  // RGBA
        {
            // 4 bytes per pixel: split into RGB and Alpha
            int numPixels = dec.Width * dec.Height;
            var rgb   = new byte[numPixels * 3];
            var alpha = new byte[numPixels];
            for (int p = 0; p < numPixels; p++)
            {
                rgb[p * 3]     = pixels[p * 4];
                rgb[p * 3 + 1] = pixels[p * 4 + 1];
                rgb[p * 3 + 2] = pixels[p * 4 + 2];
                alpha[p]       = pixels[p * 4 + 3];
            }
            dec.RgbData   = rgb;
            dec.AlphaData = alpha;
        }
        else if (dec.ColorType == 4)  // Gray + Alpha
        {
            int numPixels = dec.Width * dec.Height;
            var gray  = new byte[numPixels];
            var alpha = new byte[numPixels];
            for (int p = 0; p < numPixels; p++)
            {
                gray[p]  = pixels[p * 2];
                alpha[p] = pixels[p * 2 + 1];
            }
            dec.RgbData   = gray;
            dec.AlphaData = alpha;
        }
        else if (dec.ColorType == 3 && dec.Palette.Length > 0)  // Indexed
        {
            // Expand palette
            int numPixels = dec.Width * dec.Height;
            var rgb = new byte[numPixels * 3];
            for (int p = 0; p < numPixels; p++)
            {
                int idx = pixels[p] * 3;
                if (idx + 2 < dec.Palette.Length)
                {
                    rgb[p * 3]     = dec.Palette[idx];
                    rgb[p * 3 + 1] = dec.Palette[idx + 1];
                    rgb[p * 3 + 2] = dec.Palette[idx + 2];
                }
            }
            dec.RgbData = rgb;
        }
        else
        {
            // 16-bit: downsample to 8-bit
            if (dec.BitDepth == 16)
            {
                var eightBit = new byte[pixels.Length / 2];
                for (int p = 0; p < eightBit.Length; p++)
                    eightBit[p] = pixels[p * 2];  // take high byte
                dec.RgbData = eightBit;
            }
            else
            {
                dec.RgbData = pixels;
            }
        }

        return dec;
    }

    private static void ApplyFilter(int filter, byte[] row, byte[] prev, int bpp)
    {
        switch (filter)
        {
            case 0: break;  // None
            case 1:  // Sub
                for (int i = bpp; i < row.Length; i++)
                    row[i] = (byte)(row[i] + row[i - bpp]);
                break;
            case 2:  // Up
                for (int i = 0; i < row.Length; i++)
                    row[i] = (byte)(row[i] + prev[i]);
                break;
            case 3:  // Average
                for (int i = 0; i < row.Length; i++)
                {
                    byte a = i >= bpp ? row[i - bpp] : (byte)0;
                    byte b = prev[i];
                    row[i] = (byte)(row[i] + (a + b) / 2);
                }
                break;
            case 4:  // Paeth
                for (int i = 0; i < row.Length; i++)
                {
                    byte a = i >= bpp ? row[i - bpp] : (byte)0;
                    byte b = prev[i];
                    byte c = i >= bpp ? prev[i - bpp] : (byte)0;
                    row[i] = (byte)(row[i] + PaethPredictor(a, b, c));
                }
                break;
        }
    }

    private static byte PaethPredictor(byte a, byte b, byte c)
    {
        int p  = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        if (pb <= pc) return b;
        return c;
    }

    private static int GetBytesPerPixel(int colorType, int bitDepth)
    {
        int channels = colorType switch
        {
            0 => 1,  // Grayscale
            2 => 3,  // RGB
            3 => 1,  // Indexed
            4 => 2,  // Grayscale + Alpha
            6 => 4,  // RGBA
            _ => 3
        };
        return Math.Max(1, channels * bitDepth / 8);
    }

    private static int ReadBigEndianInt32(BinaryReader br)
    {
        var bytes = br.ReadBytes(4);
        return (bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3];
    }

    private static int ReadBigEndianInt32(byte[] data, int offset)
        => (data[offset] << 24) | (data[offset+1] << 16) | (data[offset+2] << 8) | data[offset+3];
}
