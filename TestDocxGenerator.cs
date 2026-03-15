using System.IO.Compression;
using System.Text;

namespace ArtaloPDF;

/// <summary>Generates a minimal test DOCX file in memory for end-to-end testing.</summary>
public static class TestDocxGenerator
{
    public static byte[] Generate()
    {
        using var ms  = new MemoryStream();
        using var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true);

        // [Content_Types].xml
        AddEntry(zip, "[Content_Types].xml", @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<Types xmlns=""http://schemas.openxmlformats.org/package/2006/content-types"">
  <Default Extension=""rels"" ContentType=""application/vnd.openxmlformats-package.relationships+xml""/>
  <Default Extension=""xml""  ContentType=""application/xml""/>
  <Override PartName=""/word/document.xml""
            ContentType=""application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml""/>
  <Override PartName=""/word/styles.xml""
            ContentType=""application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml""/>
</Types>");

        // _rels/.rels
        AddEntry(zip, "_rels/.rels", @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">
  <Relationship Id=""rId1""
    Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument""
    Target=""word/document.xml""/>
</Relationships>");

        // word/_rels/document.xml.rels
        AddEntry(zip, "word/_rels/document.xml.rels", @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships"">
  <Relationship Id=""rId1""
    Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles""
    Target=""styles.xml""/>
</Relationships>");

        // word/styles.xml
        AddEntry(zip, "word/styles.xml", @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<w:styles xmlns:w=""http://schemas.openxmlformats.org/wordprocessingml/2006/main"">
  <w:docDefaults>
    <w:rPrDefault>
      <w:rPr>
        <w:rFonts w:ascii=""Times New Roman"" w:hAnsi=""Times New Roman""/>
        <w:sz w:val=""24""/>
      </w:rPr>
    </w:rPrDefault>
    <w:pPrDefault>
      <w:pPr>
        <w:spacing w:after=""160"" w:line=""259"" w:lineRule=""auto""/>
      </w:pPr>
    </w:pPrDefault>
  </w:docDefaults>
  <w:style w:type=""paragraph"" w:styleId=""Heading1"" w:default=""0"">
    <w:name w:val=""heading 1""/>
    <w:pPr>
      <w:spacing w:before=""240"" w:after=""60""/>
      <w:jc w:val=""left""/>
    </w:pPr>
    <w:rPr>
      <w:rFonts w:ascii=""Arial"" w:hAnsi=""Arial""/>
      <w:b/>
      <w:sz w:val=""36""/>
      <w:color w:val=""2F5496""/>
    </w:rPr>
  </w:style>
  <w:style w:type=""paragraph"" w:styleId=""Normal"" w:default=""1"">
    <w:name w:val=""Normal""/>
    <w:pPr>
      <w:spacing w:after=""160""/>
    </w:pPr>
    <w:rPr>
      <w:rFonts w:ascii=""Times New Roman"" w:hAnsi=""Times New Roman""/>
      <w:sz w:val=""24""/>
    </w:rPr>
  </w:style>
</w:styles>");

        // word/document.xml
        AddEntry(zip, "word/document.xml", @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<w:document xmlns:w=""http://schemas.openxmlformats.org/wordprocessingml/2006/main"">
  <w:body>

    <w:p>
      <w:pPr>
        <w:pStyle w:val=""Heading1""/>
      </w:pPr>
      <w:r>
        <w:t>ArtaloPDF Test Document</w:t>
      </w:r>
    </w:p>

    <w:p>
      <w:pPr><w:pStyle w:val=""Normal""/></w:pPr>
      <w:r>
        <w:t xml:space=""preserve"">This is a test of the </w:t>
      </w:r>
      <w:r>
        <w:rPr><w:b/></w:rPr>
        <w:t>ArtaloPDF</w:t>
      </w:r>
      <w:r>
        <w:t xml:space=""preserve""> pure .NET DOCX-to-PDF converter. It parses Office Open XML documents and generates PDF output without any third-party libraries or Microsoft Office installation.</w:t>
      </w:r>
    </w:p>

    <w:p>
      <w:pPr><w:pStyle w:val=""Normal""/></w:pPr>
      <w:r>
        <w:t xml:space=""preserve"">This paragraph tests </w:t>
      </w:r>
      <w:r>
        <w:rPr><w:i/></w:rPr>
        <w:t>italic text</w:t>
      </w:r>
      <w:r>
        <w:t xml:space=""preserve"">, </w:t>
      </w:r>
      <w:r>
        <w:rPr><w:b/><w:i/></w:rPr>
        <w:t>bold italic</w:t>
      </w:r>
      <w:r>
        <w:t xml:space=""preserve"">, and </w:t>
      </w:r>
      <w:r>
        <w:rPr><w:u w:val=""single""/></w:rPr>
        <w:t>underlined text</w:t>
      </w:r>
      <w:r>
        <w:t>.</w:t>
      </w:r>
    </w:p>

    <w:p>
      <w:pPr>
        <w:pStyle w:val=""Normal""/>
        <w:jc w:val=""center""/>
      </w:pPr>
      <w:r>
        <w:t>This is centered text with a custom color.</w:t>
      </w:r>
      <w:r>
        <w:rPr><w:color w:val=""CC0000""/></w:rPr>
        <w:t xml:space=""preserve""> Red text here.</w:t>
      </w:r>
    </w:p>

    <w:p>
      <w:pPr>
        <w:pStyle w:val=""Normal""/>
        <w:jc w:val=""right""/>
      </w:pPr>
      <w:r>
        <w:t>Right-aligned paragraph.</w:t>
      </w:r>
    </w:p>

    <w:p>
      <w:pPr>
        <w:pStyle w:val=""Normal""/>
        <w:jc w:val=""both""/>
        <w:spacing w:before=""120"" w:after=""120""/>
      </w:pPr>
      <w:r>
        <w:t>This paragraph uses justified alignment. Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat.</w:t>
      </w:r>
    </w:p>

    <w:p>
      <w:pPr>
        <w:pStyle w:val=""Normal""/>
        <w:ind w:left=""720"" w:firstLine=""-360""/>
      </w:pPr>
      <w:r>
        <w:t>This paragraph has a hanging indent. The first line starts further left than the subsequent lines, which is a common format for bibliography entries and similar content.</w:t>
      </w:r>
    </w:p>

    <w:sectPr>
      <w:pgSz w:w=""12240"" w:h=""15840""/>
      <w:pgMar w:top=""1440"" w:right=""1440"" w:bottom=""1440"" w:left=""1440""/>
    </w:sectPr>
  </w:body>
</w:document>");

        zip.Dispose();
        return ms.ToArray();
    }

    private static void AddEntry(ZipArchive zip, string name, string content)
    {
        var entry  = zip.CreateEntry(name, CompressionLevel.Fastest);
        using var s= entry.Open();
        var bytes  = Encoding.UTF8.GetBytes(content);
        s.Write(bytes, 0, bytes.Length);
    }
}
