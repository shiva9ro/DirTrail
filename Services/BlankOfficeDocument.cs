using System.IO;
using System.IO.Compression;

namespace DirTrail.Services;

internal static class BlankOfficeDocument
{
    internal static byte[] CreatePresentation()
    {
        using var template = typeof(BlankOfficeDocument).Assembly.GetManifestResourceStream("DirTrail.BlankPresentation.pptx")
            ?? throw new IOException("The blank PowerPoint presentation is missing.");
        using var output = new MemoryStream();
        template.CopyTo(output);
        return output.ToArray();
    }

    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string ExcelNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string MimePrefix = "application/vnd.openxmlformats-officedocument.";

    internal static byte[] Create(bool workbook)
    {
        string mainPart = workbook ? "xl/workbook.xml" : "word/document.xml";
        string mainType = workbook ? "spreadsheetml.sheet.main+xml" : "wordprocessingml.document.main+xml";
        using var output = new MemoryStream();
        using (var package = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            string worksheetType = workbook
                ? $"""<Override PartName="/xl/worksheets/sheet1.xml" ContentType="{MimePrefix}spreadsheetml.worksheet+xml"/>"""
                : "";
            AddPart(package, "[Content_Types].xml", $"""
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Override PartName="/{mainPart}" ContentType="{MimePrefix}{mainType}"/>
                  {worksheetType}
                </Types>
                """);
            AddRelationship(package, "_rels/.rels", "officeDocument", mainPart);
            if (workbook)
            {
                AddPart(package, mainPart, $"""
                    <workbook xmlns="{ExcelNamespace}" xmlns:r="{OfficeRelationships}">
                      <sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets>
                    </workbook>
                    """);
                AddRelationship(package, "xl/_rels/workbook.xml.rels", "worksheet", "worksheets/sheet1.xml");
                AddPart(package, "xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{ExcelNamespace}"><sheetData/></worksheet>""");
            }
            else
            {
                AddPart(package, mainPart, $"""<w:document xmlns:w="{WordNamespace}"><w:body><w:p/></w:body></w:document>""");
            }
        }
        return output.ToArray();
    }

    private static void AddRelationship(ZipArchive package, string name, string type, string target)
    {
        AddPart(package, name, $"""
            <Relationships xmlns="{PackageRelationships}">
              <Relationship Id="rId1" Type="{OfficeRelationships}/{type}" Target="{target}"/>
            </Relationships>
            """);
    }

    private static void AddPart(ZipArchive package, string name, string xml)
    {
        using var writer = new StreamWriter(package.CreateEntry(name).Open());
        writer.Write(xml);
    }
}
