using System.Text;

namespace ArtaloPDF.Pdf;

/// <summary>Wraps a Stream and provides PDF-specific write helpers, tracking byte offsets.</summary>
internal sealed class PdfStreamWriter : IDisposable
{
    private readonly Stream _stream;

    public long Position => _stream.Position;

    public PdfStreamWriter(Stream stream) => _stream = stream;

    public void WriteRaw(byte[] data)   => _stream.Write(data, 0, data.Length);
    public void WriteRaw(byte b)        => _stream.WriteByte(b);

    public void WriteAscii(string s)
    {
        var bytes = Encoding.ASCII.GetBytes(s);
        _stream.Write(bytes, 0, bytes.Length);
    }

    public void WriteLine(string s)     => WriteAscii(s + "\n");
    public void WriteLine()             => _stream.WriteByte((byte)'\n');

    /// <summary>Write a PDF name object (e.g., "/Type").</summary>
    public void WriteName(string name)  => WriteAscii("/" + name);

    /// <summary>Write an integer.</summary>
    public void WriteInt(int v)         => WriteAscii(v.ToString());

    /// <summary>Write a float formatted for PDF (max 4 decimal places, no trailing zeros).</summary>
    public void WriteFloat(float v)
    {
        // PDF doesn't care about locale, always use dot
        WriteAscii(FormatFloat(v));
    }

    public static string FormatFloat(float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) return "0";
        string s = v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        return s;
    }

    /// <summary>Write a PDF literal string "(text)" with escaping.</summary>
    public void WriteLiteralString(byte[] winAnsiBytes)
    {
        _stream.WriteByte((byte)'(');
        foreach (byte b in winAnsiBytes)
        {
            switch (b)
            {
                case (byte)'\\': _stream.WriteByte((byte)'\\'); _stream.WriteByte((byte)'\\'); break;
                case (byte)'(':  _stream.WriteByte((byte)'\\'); _stream.WriteByte((byte)'('); break;
                case (byte)')':  _stream.WriteByte((byte)'\\'); _stream.WriteByte((byte)')'); break;
                case 13:         _stream.WriteByte((byte)'\\'); _stream.WriteByte((byte)'r'); break;
                default:         _stream.WriteByte(b); break;
            }
        }
        _stream.WriteByte((byte)')');
    }

    public void Dispose() { /* don't dispose the underlying stream */ }
}
