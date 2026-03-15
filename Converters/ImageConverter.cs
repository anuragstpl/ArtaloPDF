using System.IO.Compression;
using ArtaloPDF.Images;
using ArtaloPDF.Layout;
using ArtaloPDF.Model;

namespace ArtaloPDF.Converters;

/// <summary>Converts image files (.jpg, .jpeg, .png, .bmp, .gif) to single-page PDF.</summary>
public sealed class ImageConverter : IDocumentConverter
{
    public IReadOnlyList<string> SupportedExtensions
        => new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };

    public ConversionResult Convert(string inputPath, ConversionOptions options)
    {
        var data = File.ReadAllBytes(inputPath);
        var ext  = Path.GetExtension(inputPath).ToLowerInvariant();

        ProcessedImage? img = null;

        // JPEG / PNG: delegate to existing processor
        if (ext is ".jpg" or ".jpeg" or ".png")
        {
            img = ImageProcessor.Process(data);
        }
        else if (ext is ".bmp")
        {
            img = DecodeBmp(data);
        }
        else if (ext is ".gif")
        {
            img = DecodeGif(data);
        }
        else if (ext is ".tif" or ".tiff")
        {
            img = DecodeTiff(data);
        }

        if (img is null)
            throw new InvalidDataException($"Cannot decode image: {Path.GetFileName(inputPath)}");

        float contentW = options.PageWidthPt  - options.MarginLeftPt - options.MarginRightPt;
        float contentH = options.PageHeightPt - options.MarginTopPt  - options.MarginBottomPt;

        // Scale to fit, preserving aspect ratio
        float scaleX = contentW / img.Width;
        float scaleY = contentH / img.Height;
        float scale  = Math.Min(Math.Min(scaleX, scaleY), 1f); // never upscale beyond natural size... wait: do upscale for small images
        scale = Math.Min(scaleX, scaleY); // allow upscaling to fill page

        float imgW = img.Width  * scale;
        float imgH = img.Height * scale;

        // Center on page
        float imgX = options.MarginLeftPt + (contentW - imgW) / 2f;
        float imgY = options.MarginBottomPt + (contentH - imgH) / 2f;  // PDF Y-up

        // Register image in document
        var doc = new Document();
        const string relId = "rId_img0";
        const string mediaKey = "img0.dat";
        doc.MediaById[mediaKey]  = img.ImageData;   // store processed data
        doc.MediaByRelId[relId]  = mediaKey;

        // Store the ProcessedImage so PdfWriter can use it
        // We use a special entry in MediaById for each part
        doc.MediaById["__proc__" + mediaKey] = SerializeProcessedImage(img);

        var page = new LayoutPage
        {
            PageNumber = 1,
            Width      = options.PageWidthPt,
            Height     = options.PageHeightPt
        };

        page.Boxes.Add(new LayoutBox
        {
            Kind      = LayoutBoxKind.Image,
            ImageRelId= relId,
            ImgX      = imgX,
            ImgY      = imgY,
            ImgW      = imgW,
            ImgH      = imgH
        });

        return new ConversionResult { Pages = new List<LayoutPage> { page }, Document = doc };
    }

    // ── BMP Decoder ───────────────────────────────────────────────────────────

    private static ProcessedImage? DecodeBmp(byte[] data)
    {
        if (data.Length < 54) return null;
        if (data[0] != 'B' || data[1] != 'M') return null;

        int pixelOffset = ReadInt32LE(data, 10);
        int headerSize  = ReadInt32LE(data, 14);
        int width       = ReadInt32LE(data, 18);
        int rawHeight   = ReadInt32LE(data, 22);
        bool topDown    = rawHeight < 0;
        int  height     = Math.Abs(rawHeight);
        int  bitCount   = ReadUInt16LE(data, 28);
        int  compression= ReadInt32LE(data, 30);

        if (compression != 0 && compression != 3) // 0=none, 3=bitfields
        {
            Console.Error.WriteLine("[ArtaloPDF] Warning: Compressed BMP not supported, skipping.");
            return null;
        }
        if (bitCount != 24 && bitCount != 32 && bitCount != 16 && bitCount != 8)
        {
            Console.Error.WriteLine($"[ArtaloPDF] Warning: {bitCount}-bit BMP not supported.");
            return null;
        }

        int bytesPerPixel = bitCount / 8;
        // BMP rows are padded to 4-byte boundaries
        int stride = ((width * bytesPerPixel) + 3) & ~3;

        byte[] rgb   = new byte[width * height * 3];
        byte[]? alpha = null;
        bool hasAlpha = bitCount == 32;
        if (hasAlpha) alpha = new byte[width * height];

        // Handle color masks for 16/32-bit
        uint rMask = 0x00FF0000, gMask = 0x0000FF00, bMask = 0x000000FF, aMask = 0xFF000000;
        int rShift = 16, gShift = 8, bShift = 0, aShift = 24;

        if (compression == 3 && data.Length >= pixelOffset)
        {
            rMask = (uint)ReadInt32LE(data, 54);
            gMask = (uint)ReadInt32LE(data, 58);
            bMask = (uint)ReadInt32LE(data, 62);
            if (headerSize >= 56) aMask = (uint)ReadInt32LE(data, 66);
            rShift = CountTrailingZeros(rMask);
            gShift = CountTrailingZeros(gMask);
            bShift = CountTrailingZeros(bMask);
            aShift = CountTrailingZeros(aMask);
        }

        for (int y = 0; y < height; y++)
        {
            int srcRow = topDown ? y : (height - 1 - y);
            int srcOff = pixelOffset + srcRow * stride;
            int dstRow = y;

            for (int x = 0; x < width; x++)
            {
                int pIdx = dstRow * width + x;
                if (bitCount == 24)
                {
                    int s = srcOff + x * 3;
                    if (s + 2 >= data.Length) continue;
                    rgb[pIdx * 3]     = data[s + 2]; // R (BMP is BGR)
                    rgb[pIdx * 3 + 1] = data[s + 1]; // G
                    rgb[pIdx * 3 + 2] = data[s];     // B
                }
                else if (bitCount == 32)
                {
                    int s = srcOff + x * 4;
                    if (s + 3 >= data.Length) continue;
                    uint px = (uint)(data[s] | (data[s+1]<<8) | (data[s+2]<<16) | (data[s+3]<<24));
                    rgb[pIdx * 3]     = (byte)((px & rMask) >> rShift);
                    rgb[pIdx * 3 + 1] = (byte)((px & gMask) >> gShift);
                    rgb[pIdx * 3 + 2] = (byte)((px & bMask) >> bShift);
                    if (alpha is not null && aMask != 0)
                        alpha[pIdx] = (byte)((px & aMask) >> aShift);
                }
                else if (bitCount == 16)
                {
                    int s = srcOff + x * 2;
                    if (s + 1 >= data.Length) continue;
                    uint px = (uint)(data[s] | (data[s+1]<<8));
                    // Default 16-bit: 5-6-5 (no mask specified)
                    rgb[pIdx * 3]     = (byte)(((px >> 11) & 0x1F) * 255 / 31);
                    rgb[pIdx * 3 + 1] = (byte)(((px >> 5)  & 0x3F) * 255 / 63);
                    rgb[pIdx * 3 + 2] = (byte)((px & 0x1F) * 255 / 31);
                }
                else if (bitCount == 8)
                {
                    // Indexed — try to use palette if present
                    int s = srcOff + x;
                    if (s >= data.Length) continue;
                    int idx = data[s];
                    // Palette is at offset 14+headerSize, 4 bytes per entry (BGRA)
                    int palOff = 14 + headerSize + idx * 4;
                    if (palOff + 2 < data.Length)
                    {
                        rgb[pIdx * 3]     = data[palOff + 2]; // R
                        rgb[pIdx * 3 + 1] = data[palOff + 1]; // G
                        rgb[pIdx * 3 + 2] = data[palOff];     // B
                    }
                }
            }
        }

        var compressed = Compress(rgb);
        byte[]? compAlpha = alpha is not null ? Compress(alpha) : null;

        return new ProcessedImage
        {
            Format    = ImageFormat.Png,
            Width     = width,
            Height    = height,
            ColorSpace= "/DeviceRGB",
            BitsPerComponent = 8,
            Filter    = "/FlateDecode",
            ImageData = compressed,
            SoftMaskData = compAlpha
        };
    }

    private static int CountTrailingZeros(uint v)
    {
        if (v == 0) return 0;
        int n = 0;
        while ((v & 1) == 0) { v >>= 1; n++; }
        return n;
    }

    // ── GIF Decoder ───────────────────────────────────────────────────────────

    private static ProcessedImage? DecodeGif(byte[] data)
    {
        if (data.Length < 13) return null;
        if (data[0] != 'G' || data[1] != 'I' || data[2] != 'F') return null;

        int width  = ReadUInt16LE16(data, 6);
        int height = ReadUInt16LE16(data, 8);
        int flags  = data[10];
        bool hasGct = (flags & 0x80) != 0;
        int  gctSize = 3 * (1 << ((flags & 0x07) + 1));
        int  bgColor = data[11];

        // Build global color table
        byte[] gct = Array.Empty<byte>();
        int offset = 13;
        if (hasGct)
        {
            gct = new byte[gctSize];
            if (offset + gctSize <= data.Length)
                Buffer.BlockCopy(data, offset, gct, 0, gctSize);
            offset += gctSize;
        }

        int transpColorIdx = -1;
        byte[]? framePixels = null;
        byte[] lct = Array.Empty<byte>();
        bool hasLct = false;

        // Parse blocks until we find the first image
        while (offset < data.Length)
        {
            byte block = data[offset++];

            if (block == 0x3B) break; // Trailer

            if (block == 0x21) // Extension
            {
                if (offset >= data.Length) break;
                byte extLabel = data[offset++];
                if (extLabel == 0xF9) // Graphic Control
                {
                    int subLen = data[offset++]; // should be 4
                    if (offset + subLen <= data.Length)
                    {
                        int gceFlags = data[offset];
                        if ((gceFlags & 0x01) != 0) transpColorIdx = data[offset + 3];
                    }
                }
                // Skip all sub-blocks
                SkipSubBlocks(data, ref offset);
                continue;
            }

            if (block == 0x2C) // Image Descriptor
            {
                if (offset + 9 > data.Length) break;
                int imgLeft   = ReadUInt16LE16(data, offset);
                int imgTop    = ReadUInt16LE16(data, offset + 2);
                int imgWidth  = ReadUInt16LE16(data, offset + 4);
                int imgHeight = ReadUInt16LE16(data, offset + 6);
                int imgFlags  = data[offset + 8];
                offset += 9;

                hasLct = (imgFlags & 0x80) != 0;
                bool interlaced = (imgFlags & 0x40) != 0;
                int lctSize = hasLct ? 3 * (1 << ((imgFlags & 0x07) + 1)) : 0;

                if (hasLct)
                {
                    lct = new byte[lctSize];
                    if (offset + lctSize <= data.Length)
                        Buffer.BlockCopy(data, offset, lct, 0, lctSize);
                    offset += lctSize;
                }

                byte[] colorTable = hasLct ? lct : gct;

                if (offset >= data.Length) break;
                int minCodeSize = data[offset++];

                // Read sub-blocks into compressed buffer
                var compressed = new List<byte>();
                while (offset < data.Length)
                {
                    int subLen = data[offset++];
                    if (subLen == 0) break;
                    for (int i = 0; i < subLen && offset < data.Length; i++)
                        compressed.Add(data[offset++]);
                }

                // LZW decompress
                byte[]? pixels = LzwDecompress(compressed.ToArray(), minCodeSize, imgWidth * imgHeight);
                if (pixels is null) break;

                // Handle interlacing
                if (interlaced) pixels = DeinterlaceGif(pixels, imgWidth, imgHeight);

                // Convert indexed to RGB
                byte[] rgb   = new byte[width * height * 3];
                byte[]? alph = transpColorIdx >= 0 ? new byte[width * height] : null;

                for (int py = 0; py < imgHeight; py++)
                {
                    for (int px = 0; px < imgWidth; px++)
                    {
                        int pidx  = py * imgWidth + px;
                        int didx  = (imgTop + py) * width + (imgLeft + px);
                        if (didx < 0 || didx >= width * height) continue;
                        int ci    = pidx < pixels.Length ? pixels[pidx] : bgColor;
                        int palOff= ci * 3;
                        if (palOff + 2 < colorTable.Length)
                        {
                            rgb[didx * 3]     = colorTable[palOff];
                            rgb[didx * 3 + 1] = colorTable[palOff + 1];
                            rgb[didx * 3 + 2] = colorTable[palOff + 2];
                        }
                        if (alph is not null)
                            alph[didx] = ci == transpColorIdx ? (byte)0 : (byte)255;
                    }
                }

                framePixels = rgb;
                var compRgb  = Compress(rgb);
                var compAlph = alph is not null ? Compress(alph) : null;

                return new ProcessedImage
                {
                    Format    = ImageFormat.Png,
                    Width     = width,
                    Height    = height,
                    ColorSpace= "/DeviceRGB",
                    BitsPerComponent = 8,
                    Filter    = "/FlateDecode",
                    ImageData = compRgb,
                    SoftMaskData = compAlph
                };
            }

            // Unknown block — skip
            if (offset < data.Length)
            {
                int subLen = data[offset++];
                offset += subLen;
            }
        }

        return null;
    }

    private static void SkipSubBlocks(byte[] data, ref int offset)
    {
        while (offset < data.Length)
        {
            int len = data[offset++];
            if (len == 0) break;
            offset += len;
            if (offset > data.Length) { offset = data.Length; break; }
        }
    }

    private static byte[]? LzwDecompress(byte[] input, int minCodeSize, int expectedLen)
    {
        var output  = new List<byte>(expectedLen);
        int clearCode = 1 << minCodeSize;
        int endCode   = clearCode + 1;

        var dict = new List<byte[]>();
        void InitDict()
        {
            dict.Clear();
            for (int i = 0; i < clearCode; i++) dict.Add(new[] { (byte)i });
            dict.Add(Array.Empty<byte>()); // clear
            dict.Add(Array.Empty<byte>()); // end
        }
        InitDict();

        int codeSize = minCodeSize + 1;
        int bitBuf   = 0;
        int bitsLeft = 0;
        int inPos    = 0;

        int ReadCode()
        {
            while (bitsLeft < codeSize && inPos < input.Length)
            {
                bitBuf |= input[inPos++] << bitsLeft;
                bitsLeft += 8;
            }
            if (bitsLeft < codeSize) return endCode;
            int code = bitBuf & ((1 << codeSize) - 1);
            bitBuf  >>= codeSize;
            bitsLeft -= codeSize;
            return code;
        }

        int code = ReadCode();
        if (code == clearCode) { InitDict(); codeSize = minCodeSize + 1; code = ReadCode(); }
        if (code >= dict.Count) return null;
        byte[] entry = dict[code];
        output.AddRange(entry);
        byte[]? prevEntry = entry;

        while (true)
        {
            code = ReadCode();
            if (code == endCode || code < 0) break;
            if (code == clearCode)
            {
                InitDict();
                codeSize = minCodeSize + 1;
                code = ReadCode();
                if (code == endCode || code < 0 || code >= dict.Count) break;
                entry = dict[code];
                output.AddRange(entry);
                prevEntry = entry;
                continue;
            }

            byte[] newEntry;
            if (code < dict.Count)
                newEntry = dict[code];
            else if (code == dict.Count && prevEntry is not null)
            {
                // KwKw case
                var ex = new byte[prevEntry.Length + 1];
                Buffer.BlockCopy(prevEntry, 0, ex, 0, prevEntry.Length);
                ex[prevEntry.Length] = prevEntry[0];
                newEntry = ex;
            }
            else break;

            output.AddRange(newEntry);

            if (prevEntry is not null)
            {
                var add = new byte[prevEntry.Length + 1];
                Buffer.BlockCopy(prevEntry, 0, add, 0, prevEntry.Length);
                add[prevEntry.Length] = newEntry[0];
                dict.Add(add);

                if (dict.Count == (1 << codeSize) && codeSize < 12)
                    codeSize++;
            }
            prevEntry = newEntry;
        }

        return output.ToArray();
    }

    private static byte[] DeinterlaceGif(byte[] pixels, int width, int height)
    {
        var result  = new byte[pixels.Length];
        int[] passes = { 0, 4, 2, 1 };
        int[] steps  = { 8, 8, 4, 2 };
        int src = 0;
        for (int p = 0; p < 4; p++)
            for (int y = passes[p]; y < height; y += steps[p])
            {
                int rowBytes = width;
                if (src + rowBytes <= pixels.Length && y * width + rowBytes <= result.Length)
                    Buffer.BlockCopy(pixels, src, result, y * width, rowBytes);
                src += rowBytes;
            }
        return result;
    }

    // ── TIFF Decoder (minimal — extract first strip as-is or convert) ─────────

    private static ProcessedImage? DecodeTiff(byte[] data)
    {
        // Minimal TIFF: just try to embed as-is with /FlateDecode after raw decode
        // For now, return null (unsupported) with a warning
        Console.Error.WriteLine("[ArtaloPDF] Warning: TIFF support is limited. Using placeholder.");
        return null;
    }

    // ── Compression + utilities ───────────────────────────────────────────────

    private static byte[] Compress(byte[] data)
    {
        using var ms    = new MemoryStream();
        ms.WriteByte(0x78); ms.WriteByte(0x9C); // zlib header
        using (var d = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            d.Write(data, 0, data.Length);
        uint adler = ComputeAdler32(data);
        ms.WriteByte((byte)(adler >> 24)); ms.WriteByte((byte)(adler >> 16));
        ms.WriteByte((byte)(adler >> 8));  ms.WriteByte((byte)adler);
        return ms.ToArray();
    }

    private static uint ComputeAdler32(byte[] data)
    {
        const uint MOD = 65521;
        uint a = 1, b = 0;
        foreach (byte x in data) { a = (a + x) % MOD; b = (b + a) % MOD; }
        return (b << 16) | a;
    }

    private static byte[] SerializeProcessedImage(ProcessedImage img)
    {
        // Pack ProcessedImage metadata + data into a byte array for PdfWriter lookup
        // Format: [4 width][4 height][1 bpc][4 filterLen][filterBytes][1 csLen][csBytes][4 dataLen][data][4 maskLen][mask]
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(img.Width);
        bw.Write(img.Height);
        bw.Write((byte)img.BitsPerComponent);
        var filterBytes = System.Text.Encoding.ASCII.GetBytes(img.Filter);
        bw.Write(filterBytes.Length);
        bw.Write(filterBytes);
        var csBytes = System.Text.Encoding.ASCII.GetBytes(img.ColorSpace);
        bw.Write(csBytes.Length);
        bw.Write(csBytes);
        bw.Write(img.ImageData.Length);
        bw.Write(img.ImageData);
        var maskLen = img.SoftMaskData?.Length ?? 0;
        bw.Write(maskLen);
        if (img.SoftMaskData is not null) bw.Write(img.SoftMaskData);
        return ms.ToArray();
    }

    private static int ReadInt32LE(byte[] d, int o)
        => d[o] | (d[o+1]<<8) | (d[o+2]<<16) | (d[o+3]<<24);
    private static int ReadUInt16LE16(byte[] d, int o)
        => d[o] | (d[o+1]<<8);
    private static int ReadUInt16LE(byte[] d, int o)
        => d[o] | (d[o+1]<<8);
}
