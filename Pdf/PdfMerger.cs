using System.Text;
using System.Text.RegularExpressions;

namespace ArtaloPDF.Pdf;

/// <summary>
/// Merges multiple PDF 1.4 documents (as produced by PdfWriter) into a single PDF.
/// Works by parsing each PDF's indirect objects, renumbering them to avoid conflicts,
/// then combining all page objects under a single new Pages tree.
/// </summary>
internal static class PdfMerger
{
    // ── Public entry point ────────────────────────────────────────────────────

    public static byte[] Merge(List<byte[]> pdfs)
    {
        var documents = pdfs.Select(ParsePdf).ToList();
        return WriteMerged(documents);
    }

    // ── PDF object model ──────────────────────────────────────────────────────

    private sealed class PdfDoc
    {
        /// <summary>All indirect objects keyed by their original object number.</summary>
        public Dictionary<int, PdfObject> Objects { get; } = new();
        /// <summary>Object number of the Catalog.</summary>
        public int CatalogObjNum { get; set; }
        /// <summary>Object number of the Pages tree root.</summary>
        public int PagesObjNum { get; set; }
        /// <summary>Ordered list of page object numbers (in presentation order).</summary>
        public List<int> PageObjNums { get; } = new();
        /// <summary>Highest object number in this document.</summary>
        public int MaxObjNum => Objects.Keys.DefaultIfEmpty(0).Max();
    }

    private sealed class PdfObject
    {
        public int    ObjNum  { get; set; }
        public int    GenNum  { get; set; }   // always 0 for our PDFs
        public byte[] Content { get; set; } = Array.Empty<byte>(); // everything between "obj" header and "endobj"
    }

    // ── Parser ────────────────────────────────────────────────────────────────

    private static PdfDoc ParsePdf(byte[] raw)
    {
        var doc    = new PdfDoc();
        string pdf = Encoding.Latin1.GetString(raw); // Latin1 preserves all byte values

        // 1. Extract all indirect objects
        // Pattern: "N 0 obj ... endobj"  (our writer always uses gen=0)
        var objPattern = new Regex(@"(\d+)\s+0\s+obj\b", RegexOptions.None);
        var endObjToken = "endobj";

        var matches = objPattern.Matches(pdf);
        for (int i = 0; i < matches.Count; i++)
        {
            var m        = matches[i];
            int objNum   = int.Parse(m.Groups[1].Value);
            int bodyStart = m.Index + m.Length;

            // Find matching endobj — use next match's start as upper bound
            int searchEnd = (i + 1 < matches.Count) ? matches[i + 1].Index : pdf.Length;
            int endIdx    = pdf.IndexOf(endObjToken, bodyStart, searchEnd - bodyStart, StringComparison.Ordinal);
            if (endIdx < 0) endIdx = pdf.IndexOf(endObjToken, bodyStart, StringComparison.Ordinal);
            if (endIdx < 0) continue;

            string body = pdf.Substring(bodyStart, endIdx - bodyStart);
            doc.Objects[objNum] = new PdfObject
            {
                ObjNum  = objNum,
                GenNum  = 0,
                Content = Encoding.Latin1.GetBytes(body)
            };
        }

        // 2. Find the trailer to locate the Catalog
        int trailerIdx = pdf.LastIndexOf("trailer", StringComparison.Ordinal);
        if (trailerIdx >= 0)
        {
            string trailer = pdf.Substring(trailerIdx);
            var rootMatch  = Regex.Match(trailer, @"/Root\s+(\d+)\s+0\s+R");
            if (rootMatch.Success)
                doc.CatalogObjNum = int.Parse(rootMatch.Groups[1].Value);
        }

        // 3. Locate Pages from the Catalog
        if (doc.CatalogObjNum > 0 && doc.Objects.TryGetValue(doc.CatalogObjNum, out var catalog))
        {
            string catStr   = Encoding.Latin1.GetString(catalog.Content);
            var pagesMatch  = Regex.Match(catStr, @"/Pages\s+(\d+)\s+0\s+R");
            if (pagesMatch.Success)
                doc.PagesObjNum = int.Parse(pagesMatch.Groups[1].Value);
        }

        // 4. Collect page object numbers by walking the Pages tree
        if (doc.PagesObjNum > 0)
            CollectPages(doc, doc.PagesObjNum);

        // Fallback: if we couldn't walk the tree, find Page objects directly
        if (doc.PageObjNums.Count == 0)
        {
            foreach (var kv in doc.Objects.OrderBy(k => k.Key))
            {
                string body = Encoding.Latin1.GetString(kv.Value.Content);
                if (Regex.IsMatch(body, @"/Type\s*/Page\b") && !Regex.IsMatch(body, @"/Type\s*/Pages\b"))
                    doc.PageObjNums.Add(kv.Key);
            }
        }

        return doc;
    }

    private static void CollectPages(PdfDoc doc, int nodeObjNum, int depth = 0)
    {
        if (depth > 32) return; // guard against loops
        if (!doc.Objects.TryGetValue(nodeObjNum, out var obj)) return;

        string body = Encoding.Latin1.GetString(obj.Content);

        if (Regex.IsMatch(body, @"/Type\s*/Pages\b"))
        {
            // Intermediate Pages node — collect Kids
            var kidsMatch = Regex.Match(body, @"/Kids\s*\[([^\]]*)\]");
            if (kidsMatch.Success)
            {
                foreach (Match km in Regex.Matches(kidsMatch.Groups[1].Value, @"(\d+)\s+0\s+R"))
                    CollectPages(doc, int.Parse(km.Groups[1].Value), depth + 1);
            }
        }
        else if (Regex.IsMatch(body, @"/Type\s*/Page\b"))
        {
            doc.PageObjNums.Add(nodeObjNum);
        }
    }

    // ── Writer ────────────────────────────────────────────────────────────────

    private static byte[] WriteMerged(List<PdfDoc> docs)
    {
        // ── Step 1: assign object number offsets ──────────────────────────────
        // Each doc's objects are shifted by the sum of all previous docs' max obj nums.
        // We also need 2 new objects for the merged Pages tree and Catalog.
        var offsets = new int[docs.Count];
        int running = 0;
        for (int i = 0; i < docs.Count; i++)
        {
            offsets[i] = running;
            running   += docs[i].MaxObjNum;
        }

        // New objects come after all original objects
        int newPagesObjNum   = running + 1;
        int newCatalogObjNum = running + 2;

        // ── Step 2: collect all pages from all docs (with renumbered refs) ────
        var allPageRefs = new List<int>(); // renumbered page obj nums

        foreach (var (doc, di) in docs.Select((d, i) => (d, i)))
        {
            foreach (int pageObjNum in doc.PageObjNums)
                allPageRefs.Add(pageObjNum + offsets[di]);
        }

        // ── Step 3: build output stream ───────────────────────────────────────
        var output   = new MemoryStream();
        var xrefOffs = new Dictionary<int, long>(); // objNum → byte offset

        // Header
        WriteAscii(output, "%PDF-1.4\n");
        WriteAscii(output, "%\xE2\xE3\xCF\xD3\n");

        // Write all original objects (renumbered), updating /Parent refs in pages
        foreach (var (doc, di) in docs.Select((d, i) => (d, i)))
        {
            int offset = offsets[di];

            foreach (var kv in doc.Objects.OrderBy(k => k.Key))
            {
                int origNum    = kv.Key;
                int newNum     = origNum + offset;

                // Skip the old Catalog and old Pages root — we replace them
                // (keep Pages intermediate nodes and all page objects)
                if (origNum == doc.CatalogObjNum) continue;
                // If this IS a Pages root node for this doc, skip it too;
                // we replace with a single new Pages root.
                if (origNum == doc.PagesObjNum && doc.PageObjNums.Count > 0) continue;

                string body = Encoding.Latin1.GetString(kv.Value.Content);

                // Renumber all indirect references in the body
                body = RenumberRefs(body, offset);

                // For Page objects: replace /Parent with the new Pages root
                if (Regex.IsMatch(body, @"/Type\s*/Page\b"))
                    body = Regex.Replace(body, @"/Parent\s+\d+\s+0\s+R",
                                         $"/Parent {newPagesObjNum} 0 R");

                xrefOffs[newNum] = output.Position;
                WriteAscii(output, $"{newNum} 0 obj");
                WriteBytes(output, Encoding.Latin1.GetBytes(body));
                WriteAscii(output, "endobj\n");
            }
        }

        // ── New Pages tree root ───────────────────────────────────────────────
        var kidsArray = string.Join(" ", allPageRefs.Select(r => $"{r} 0 R"));
        string pagesBody = $"\n<</Type /Pages /Kids [{kidsArray}] /Count {allPageRefs.Count}>>\n";
        xrefOffs[newPagesObjNum] = output.Position;
        WriteAscii(output, $"{newPagesObjNum} 0 obj");
        WriteAscii(output, pagesBody);
        WriteAscii(output, "endobj\n");

        // ── New Catalog ───────────────────────────────────────────────────────
        string catalogBody = $"\n<</Type /Catalog /Pages {newPagesObjNum} 0 R>>\n";
        xrefOffs[newCatalogObjNum] = output.Position;
        WriteAscii(output, $"{newCatalogObjNum} 0 obj");
        WriteAscii(output, catalogBody);
        WriteAscii(output, "endobj\n");

        // ── xref table ────────────────────────────────────────────────────────
        long xrefOffset = output.Position;
        int  totalObjs  = newCatalogObjNum + 1;   // 0 .. newCatalogObjNum

        WriteAscii(output, "xref\n");
        WriteAscii(output, $"0 {totalObjs}\n");

        // Free object 0
        WriteAscii(output, "0000000000 65535 f \r\n");

        for (int n = 1; n < totalObjs; n++)
        {
            if (xrefOffs.TryGetValue(n, out long pos))
                WriteAscii(output, $"{pos:D10} 00000 n \r\n");
            else
                WriteAscii(output, "0000000000 65535 f \r\n");
        }

        // ── Trailer ───────────────────────────────────────────────────────────
        WriteAscii(output, "trailer\n");
        WriteAscii(output, $"<</Size {totalObjs} /Root {newCatalogObjNum} 0 R>>\n");
        WriteAscii(output, "startxref\n");
        WriteAscii(output, $"{xrefOffset}\n");
        WriteAscii(output, "%%EOF\n");

        return output.ToArray();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Shifts all indirect object references "N 0 R" in <paramref name="body"/> by <paramref name="offset"/>.
    /// Skips references in stream content (between "stream\n" and "\nendstream") to avoid
    /// corrupting binary stream data that happen to contain digit sequences.
    /// </summary>
    private static string RenumberRefs(string body, int offset)
    {
        if (offset == 0) return body;

        // Split around stream/endstream to avoid mangling binary content
        const string streamStart = "stream";

        int sIdx = body.IndexOf(streamStart, StringComparison.Ordinal);
        if (sIdx < 0)
        {
            // No stream — renumber the entire body (dictionary only)
            return RenumberRefsInDict(body, offset);
        }

        // Renumber only the dictionary part (before "stream")
        string dictPart   = RenumberRefsInDict(body.Substring(0, sIdx), offset);
        string streamPart = body.Substring(sIdx); // leave stream bytes alone
        return dictPart + streamPart;
    }

    private static string RenumberRefsInDict(string dict, int offset)
    {
        // Replace all "N 0 R" patterns
        return Regex.Replace(dict, @"(\d+)(\s+0\s+R)", m =>
        {
            int n = int.Parse(m.Groups[1].Value);
            return $"{n + offset}{m.Groups[2].Value}";
        });
    }

    private static void WriteAscii(Stream s, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        s.Write(bytes, 0, bytes.Length);
    }

    private static void WriteBytes(Stream s, byte[] data) => s.Write(data, 0, data.Length);
}
