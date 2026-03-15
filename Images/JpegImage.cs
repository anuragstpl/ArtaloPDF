namespace ArtaloPDF.Images;

/// <summary>Parses JPEG headers to extract image metadata without decoding pixels.</summary>
internal sealed class JpegImage
{
    public int    Width      { get; private set; }
    public int    Height     { get; private set; }
    public int    Components { get; private set; }
    public byte[] RawBytes   { get; private set; } = Array.Empty<byte>();

    public string ColorSpace => Components == 1 ? "/DeviceGray"
                              : Components == 4 ? "/DeviceCMYK"
                              : "/DeviceRGB";

    public static JpegImage? TryParse(byte[] data)
    {
        if (data.Length < 4) return null;
        // JPEG magic: FF D8
        if (data[0] != 0xFF || data[1] != 0xD8) return null;

        var img = new JpegImage { RawBytes = data };
        int i   = 2;

        while (i < data.Length - 1)
        {
            if (data[i] != 0xFF) { i++; continue; }
            i++;
            if (i >= data.Length) break;

            byte marker = data[i++];

            // Skip padding bytes (FF FF ...)
            while (marker == 0xFF && i < data.Length)
                marker = data[i++];

            // SOI/EOI have no length
            if (marker == 0xD8 || marker == 0xD9) continue;

            if (i + 1 >= data.Length) break;
            int segLen = (data[i] << 8) | data[i + 1];  // includes the 2-byte length field

            // SOF markers: 0xC0 (baseline), 0xC1 (extended), 0xC2 (progressive)
            if (marker == 0xC0 || marker == 0xC1 || marker == 0xC2)
            {
                if (i + 8 < data.Length)
                {
                    // precision (1), height (2), width (2), components (1)
                    img.Height     = (data[i + 3] << 8) | data[i + 4];
                    img.Width      = (data[i + 5] << 8) | data[i + 6];
                    img.Components = data[i + 7];
                    return img;
                }
            }

            i += segLen;  // jump past segment
        }

        return null;
    }
}
