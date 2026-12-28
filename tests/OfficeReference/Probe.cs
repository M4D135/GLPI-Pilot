using GlpiPilot.Core;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

var ct = CancellationToken.None;
var dir = Directory.CreateTempSubdirectory("pilot-office-");
try
{
    var cases = new List<object>();
    byte[] Stored(byte[] body, string? part = null, Func<string,string>? change = null)
    {
        using var buffer = new MemoryStream();
        using var original = new ZipArchive(new MemoryStream(body));
        using (var output = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var entry in original.Entries)
            {
                var copy = output.CreateEntry(entry.FullName, CompressionLevel.NoCompression);
                copy.LastWriteTime = new DateTimeOffset(2001,1,1,0,0,0,TimeSpan.Zero);
                using var source = new StreamReader(entry.Open());
                var xml = source.ReadToEnd();
                if (entry.FullName == part) xml = change!(xml);
                using var writer = copy.Open();
                writer.Write(Encoding.UTF8.GetBytes(xml));
            }
        }
        return buffer.ToArray();
    }
    void Sample(string name, string ext, byte[] body, string? source = null, bool mask = false)
    {
        var path = Path.Combine(dir.FullName, "essai." + ext);
        File.WriteAllBytes(path,body);
        object? table = null;
        object? guides = null;
        try
        {
            var t = RelaisFileTable.Load(path, ct);
            table = new { headers=t.Headers, t.RowCount, t.Tabular, t.SuggestedColumns, t.Warnings, rows=t.Preview([],false,ct) };
        }
        catch(InvalidDataException){}
        if(ext == "docx")
        {
            try
            {
                var g=RelaisDocumentTextReader.Extract(body,"essai.docx",ct);
                guides=g.Passages.Select(p=>new[]{p.Location,p.Text}).ToArray();
            }
            catch(InvalidDataException){}
        }
        cases.Add(new { name,ext,body,source,mask,table,guides });
    }
    const string input="Nom;Zone;Détail\r\nEssai;Est;=1+1\r\nExemple;Ouest;Dans <a> & _x0041_ 🌍\r\nTexte;Nord;alpha@example.invalid";
    var source = RelaisFileTable.Paste(input,ct);
    foreach(var ext in new[]{"xlsx","docx"})
        foreach(var mask in new[]{false,true})
        {
            var body=source.Export(ext,mask?[0]:[],mask,ct);
            Sample(ext+(mask?"-masked":"-all"),ext,Stored(body),input,mask);
        }
    var book=source.Export("xlsx",[],false,ct);
    void Sheet(string name, Func<string,string> change) =>
        Sample(name,"xlsx",Stored(book,"xl/worksheets/sheet1.xml",change));
    Sheet("hidden",s=>s.Replace("<sheetData>","<cols><col min=\"1\" max=\"1\" hidden=\"1\"/></cols><sheetData>").Replace("<row r=\"2\"","<row hidden=\"1\" r=\"2\""));
    Sheet("formula",s=>s.Replace("<c r=\"C2\" t=\"inlineStr\">","<c r=\"C2\" t=\"inlineStr\"><f>1+1</f><v>2</v>"));
    Sheet("wrong-row",s=>s.Replace("r=\"A2\"","r=\"A8\""));
    Sheet("sheet-missing",s=>"<a/>");
    Sample("external","xlsx",Stored(book,"xl/_rels/workbook.xml.rels",s=>s.Replace("Target=","TargetMode=\"External\" Target=")));
    var word=source.Export("docx",[],false,ct);
    const string w="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    Sample("word-table","docx",Stored(word,"word/document.xml",_=>$"<w:document xmlns:w=\"{w}\"><w:body><w:p><w:r><w:t>Avant</w:t><w:tab/><w:t>après</w:t></w:r></w:p><w:tbl><w:tr><w:tc><w:p><w:r><w:t>Seul</w:t></w:r><w:del><w:r><w:t>Retiré</w:t></w:r></w:del></w:p></w:tc></w:tr></w:tbl></w:body></w:document>"));
    Sample("word-long","docx",Stored(word,"word/document.xml",_=>$"<w:document xmlns:w=\"{w}\"><w:body><w:p><w:r><w:t>{new string('a',899)}🌍post</w:t></w:r></w:p></w:body></w:document>"));
    Sample("word-wrong-root","docx",Stored(word,"word/document.xml",_=>"<root/>"));
    var options = new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    if(args.Length==2){
        using var fixture = JsonDocument.Parse(File.ReadAllText(args[0]));
        foreach(var expected in fixture.RootElement.EnumerateArray().Take(4)){
            var ext=expected.GetProperty("ext").GetString()!;
            var name=expected.GetProperty("name").GetString()!;
            Sample(name,ext,File.ReadAllBytes(Path.Combine(args[1],name+"."+ext)));
            var actual=JsonSerializer.SerializeToElement(cases.Last(),options);
            foreach(var key in new[]{"table","guides"})if(!JsonElement.DeepEquals(expected.GetProperty(key),actual.GetProperty(key)))throw new InvalidDataException(name+" "+key);
            Console.WriteLine("C# 6.3.1 read Rust "+name+" OK");
        }
    }else File.WriteAllText(args.Single(),JsonSerializer.Serialize(cases,options));
}
finally { dir.Delete(true); }
