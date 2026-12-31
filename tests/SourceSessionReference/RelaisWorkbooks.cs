// Read the actual 6.4 guide extractor against deterministic in-memory OPC
// packages. No desktop profile, Office installation, model, links or network.
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using GlpiPilot.Runtime;

internal static class RelaisWorkbooks
{
    const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    const string P = "http://schemas.openxmlformats.org/package/2006/relationships";
    static string Sheet(string body) => $"<worksheet xmlns=\"{S}\"><sheetData>{body}</sheetData></worksheet>";
    static string Row(string body) => "<row>" + body + "</row>";
    static string Text(string s) => "<c t=\"inlineStr\"><is><t>" + s + "</t></is></c>";
    static string Tab(string name="Interventions",string id="r1",string state="visible")
        => $"<sheet name=\"{name}\" state=\"{state}\" r:id=\"{id}\"/>";
    static string Link(string id="r1",string target="worksheets/1.xml",string mode="Internal")
        => $"<Relationship Id=\"{id}\" Type=\"{R}/worksheet\" Target=\"{target}\" TargetMode=\"{mode}\"/>";
    static byte[] Package(string rows,string? tabs=null,string? links=null,string? other=null,bool epoch=false,bool notes=false)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            void Add(string name,string body)
            {
                var entry = zip.CreateEntry(name,CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2020,1,1,0,0,0,TimeSpan.Zero);
                using var output=entry.Open();
                output.Write(Encoding.UTF8.GetBytes(body));
            }
            Add("xl/workbook.xml",$"<workbook xmlns=\"{S}\" xmlns:r=\"{R}\"><workbookPr date1904=\"{(epoch?1:0)}\"/><sheets>{tabs??Tab()}</sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels",$"<Relationships xmlns=\"{P}\">{links??Link()}</Relationships>");
            if(rows!="@absent") Add("xl/worksheets/1.xml",rows=="@wrong"?"<other/>":Sheet(rows));
            if(other!=null) Add("xl/worksheets/2.xml",Sheet(other));
            if(notes)
            {
                Add("xl/sharedStrings.xml",$"<sst xmlns=\"{S}\"><si><r><t>Réseau</t></r><r><t> _x00E9_quipe</t></r></si><si><t>Stock</t></si></sst>");
                Add("xl/styles.xml",$"<styleSheet xmlns=\"{S}\"><numFmts><numFmt numFmtId=\"170\" formatCode=\"000000\"/><numFmt numFmtId=\"171\" formatCode=\"yyyy-mm-dd\"/><numFmt numFmtId=\"172\" formatCode=\"0.000%\"/><numFmt numFmtId=\"173\" formatCode=\"0 &quot;days&quot;\"/></numFmts><cellXfs><xf/><xf numFmtId=\"14\"/><xf numFmtId=\"9\"/><xf numFmtId=\"170\"/><xf numFmtId=\"171\"/><xf numFmtId=\"172\"/><xf numFmtId=\"173\"/></cellXfs></styleSheet>");
                Add("xl/externalLinks/externalLink1.xml",$"<externalLink xmlns=\"{S}\"/>");
            }
        }
        return buffer.ToArray();
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        var reader=typeof(PilotApplication).Assembly.GetType("GlpiPilot.Core.RelaisDocumentTextReader",true)!;
        var extract=reader.GetMethod("Extract",BindingFlags.Static|BindingFlags.NonPublic)!;
        var cases=new List<object>();
        void Case(string name,byte[] body,bool valid=false)
        {
            string error="";
            object? result=null;
            try {result=extract.Invoke(null,new object[]{body,name+".xlsx",CancellationToken.None});}
            catch(TargetInvocationException ex) when (ex.InnerException is InvalidDataException failure)
            {error=failure.Message;}
            if((result!=null)!=valid || (error.Length>0)==valid)throw new InvalidDataException(name+" : "+error);
            cases.Add(new{name,body,result,error});
        }
        var dates=Row("<c s=\"1\"><v>1</v></c><c s=\"1\"><v>59</v></c><c s=\"1\"><v>60.5</v></c><c s=\"4\"><v>61.75</v></c><c s=\"1\"><v>-2.25</v></c><c s=\"1\"><v>5000000</v></c>");
        Case("dates1900",Package(dates,notes:true),true);
        Case("dates1904",Package(dates,notes:true,epoch:true),true);
        Case("nombre",Package(Row("<c s=\"2\"><v>0.042</v></c><c s=\"3\"><v>42</v></c><c s=\"5\"><v>0.12345678901234567</v></c><c s=\"6\"><v>34.5</v></c><c s=\"2\"><v>1e-8</v></c>"),notes:true),true);
        var rows=Row("<c t=\"s\"><v>0</v></c><c t=\"b\"><v>1</v></c><c t=\"b\"><v>0</v></c>"+Text("Procédure _x00E0_ suivre"))+
            "<row r=\"10\"><c r=\"Z10\"><f>1+2</f><v>3</v></c><c><f>1+3</f></c><c t=\"str\"><f>1+1</f><v>Résultat</v></c><c t=\"str\"><f>0</f><v/></c></row>";
        Case("formules",Package(rows,notes:true),true);
        Case("feuilles",Package(Row(Text("Première")),Tab()+Tab("Archives","r2","veryHidden"),Link()+Link("r2","/xl/worksheets/2.xml"),Row(Text("Référence locale")),notes:true),true);
        Case("contexte",Package(Row(Text("Technicien")+Text("Mode opératoire"))+
            string.Concat(Enumerable.Range(1,5).Select(n=>Row(Text("Équipe "+n)+Text(new string((char)('a'+n),350)))))),true);
        Case("parties",Package(Row(Text(new string('è',893)+"🧭"+new string('x',345)))+Row("<c r=\"XFD2\"><v>817</v></c>")),true);
        Case("blanc",Package(Row(Text("   "))));
        Case("absent",Package("@absent"));
        Case("structure",Package("@wrong"));
        Case("vide",Package("",tabs:""));
        Case("doublon",Package(rows,tabs:Tab()+Tab("INTERVENTIONS","r2")));
        Case("nom",Package(rows,tabs:Tab(" ")));
        Case("externe",Package(rows,links:Link(mode:"External")));
        Case("chemin",Package(rows,links:Link(target:"worksheets/../test.xml")));
        Case("relation",Package(rows,links:Link()+Link()));
        Case("cellules",Package(Row("<c r=\"B1\"/><c r=\"B1\"/>")));
        Case("colonne",Package(Row("<c r=\"XFE1\"/>")));
        Case("adresse",Package(Row("<c r=\"A2\"/>")));
        Case("horsligne",Package("<row r=\"1048577\"/>"));
        Case("ordre",Package("<row r=\"3\"/><row r=\"3\"/>"));
        Case("chaine",Package(Row("<c t=\"s\"><v>20</v></c>")));
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(cases,PilotApplication.Json));
    }
}
