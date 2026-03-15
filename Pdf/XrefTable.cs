namespace ArtaloPDF.Pdf;

/// <summary>Tracks byte offsets of PDF indirect objects and writes the cross-reference table.</summary>
internal sealed class XrefTable
{
    // Index by object number (1-based). offsets[0] unused, offsets[n] = offset of object n.
    private readonly List<long> _offsets = new() { 0 };  // slot 0 for free entry

    public int Count => _offsets.Count;  // = nextObjNum (1 + number of objects)

    /// <summary>Allocate the next object number and record its current stream position.</summary>
    public int AllocateAndRecord(long position)
    {
        int objNum = _offsets.Count;
        _offsets.Add(position);
        return objNum;
    }

    /// <summary>Pre-allocate an object number (position recorded later).</summary>
    public int Allocate()
    {
        int objNum = _offsets.Count;
        _offsets.Add(-1);
        return objNum;
    }

    /// <summary>Record the position for a previously allocated object number.</summary>
    public void RecordPosition(int objNum, long position)
    {
        if (objNum >= 0 && objNum < _offsets.Count)
            _offsets[objNum] = position;
    }

    /// <summary>Write the xref section to the stream. Returns byte offset where xref starts.</summary>
    public long WriteTo(PdfStreamWriter w)
    {
        long xrefOffset = w.Position;
        int  n          = _offsets.Count;

        w.WriteLine($"xref");
        w.WriteLine($"0 {n}");

        // Free entry for object 0
        w.WriteAscii("0000000000 65535 f \r\n");

        // Object entries
        for (int i = 1; i < n; i++)
        {
            long pos = _offsets[i];
            if (pos < 0) pos = 0;  // unrecorded objects point to 0
            // Each entry is exactly 20 bytes: 10-digit offset, space, 5-digit gen, space, 'n', space, CR LF
            w.WriteAscii($"{pos:D10} 00000 n \r\n");
        }

        return xrefOffset;
    }
}
