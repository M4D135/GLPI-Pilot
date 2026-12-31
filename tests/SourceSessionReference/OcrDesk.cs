// Real 6.4 selection and import. @review supplies only a synthetic read receipt
// for the import tests. The native Windows image and OCR have separate tests.
// The fixture picks only its own PDF. No model, remote service or real document.
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class OcrDesk
{
    static JsonSerializerOptions Json=>PilotApplication.Json;
    static byte[] Pdf(bool mixed)
    {
        static string Stream(string content)=>$"<< /Length {content.Length} >>\nstream\n{content}endstream";
        const string page="<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] ";
        var objects=new List<string>{
            "<< /Type /Catalog /Pages 2 0 R >>",
            mixed?"<< /Type /Pages /Kids [3 0 R 6 0 R] /Count 2 >>":"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            page+"/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            Stream("BT /F1 22 Tf 45 390 Td (Bureau pilote) Tj ET\n")
        };
        if(mixed){
            objects.Add(page+"/Resources << /XObject << /Im 8 0 R >> >> /Contents 7 0 R >>");
            objects.Add(Stream("q 240 0 0 180 130 300 cm /Im Do Q\n"));
            const string bits="FFFFFFFFFFFFFFFF>";
            objects.Add($"<< /Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /ASCIIHexDecode /Length {bits.Length} >>\nstream\n{bits}\nendstream");
        }
        var result=new StringBuilder("%PDF-1.4\n");
        var table=new StringBuilder("0000000000 65535 f \n");
        for(int i=0;i<objects.Count;i++){
            table.Append($"{result.Length:D10} 00000 n \n");
            result.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int offset=result.Length;
        result.Append($"xref\n0 {objects.Count+1}\n{table}trailer\n<< /Size {objects.Count+1} /Root 1 0 R >>\nstartxref\n{offset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(result.ToString());
    }
    public static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("New output required");
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture=CultureInfo.InvariantCulture;
        await using var f=new SessionFixture(loadResult:false);
        string root=Path.GetFullPath(f.Root);
        if(!OperatingSystem.IsWindows()||root.StartsWith(@"\\",StringComparison.Ordinal)
            ||!string.Equals(root,AppPaths.TestDataRoot,StringComparison.OrdinalIgnoreCase)
            ||!string.Equals(root,Path.GetFullPath(AppPaths.DataRoot),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected private Windows fixture");
        typeof(PilotApplication).GetField("_assignment",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(f.App,
            new AdministrationCapabilities.Assignment("admin","tech",false));
        f.App.SealRelaisMemoryFixture();
        f.App.ScriptRelaisModelFixture((_,_,_)=>throw new InvalidDataException("Unexpected model invocation"));
        string role="user";
        void Profile(string r){f.App.UseOperatorFixture(r);role=r;}
        var files=new Dictionary<string,byte[]>{{"Relire.pdf",Pdf(true)},{"Texte.pdf",Pdf(false)},{"Liste.txt","abc"u8.ToArray()}};
        foreach(var (name,bytes) in files)await File.WriteAllBytesAsync(Path.Combine(root,name),bytes);
        var calls=new List<object>();
        var tokens=new Dictionary<string,string>();
        string Add(string value){
            if(!Guid.TryParseExact(value,"N",out _))throw new IOException("Unexpected identifier");
            if(!tokens.TryGetValue(value,out var key))tokens.Add(value,key=$"d{tokens.Count+1:D31}");
            return key;
        }
        string selection="",review="";
        void ReviewForImport(){
            var current=typeof(PilotApplication).GetField("_documentScan",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)
                ??throw new IOException("Missing scan");
            var type=current.GetType();
            if(type.GetProperty("Id")!.GetValue(current)?.ToString()!=selection
                ||!((IReadOnlyList<int>)type.GetProperty("Pages")!.GetValue(current)!).Contains(2))
                throw new IOException("Unexpected selection");
            review=Guid.NewGuid().ToString("N");
            type.GetProperty("Previewed")!.SetValue(current,2);
            type.GetProperty("Review")!.SetValue(current,review);
            calls.Add(new{role,command="@review",review=Add(review),page=2});
        }
        async Task Step(string command,object? raw=null,string pick="",string replace=""){
            if(replace!="")await File.WriteAllBytesAsync(Path.Combine(root,"Relire.pdf"),files[replace]);
            var args=JsonSerializer.SerializeToNode(raw??new{},Json)!.AsObject();
            if(command!="select"&&!args.ContainsKey("selection"))args["selection"]=selection;
            if(command=="import"&&!args.ContainsKey("review"))args["review"]=review;
            var input=args.DeepClone();
            foreach(string k in new[]{"selection","review"})
                if(input[k] is {} id&&tokens.TryGetValue(id.ToString(),out var key))input[k]=key;
            f.Host.OpenPath=pick.Length==0?null:Path.Combine(root,pick);
            long revision=f.App.Revision;
            string error="";
            JsonNode? answer=null;
            try{answer=JsonNode.Parse((await f.Call("relais.documents.ocr."+command,args)).GetRawText());}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or UnauthorizedAccessException){error=e.Message;}
            if(answer?["selection"] is {} token){
                selection=token.ToString();review="";
                answer["selection"]=Add(selection);
            }
            if(answer?["review"] is {} valid){
                review=valid.ToString();answer["review"]=Add(review);
                byte[] image=Convert.FromBase64String(answer["preview"]!.ToString());
                if(image.Length is <4 or >4194304 || image[0]!=255||image[1]!=216||image[^2]!=255||image[^1]!=217)
                    throw new IOException("Expected a bounded JPEG");
                answer["preview"]="jpeg";
            }
            string[] passages=[];
            if(answer?["document"] is JsonObject doc){
                var store=typeof(PilotApplication).GetField("_relaisDocuments",
                    BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.App)!;
                var read=(Task)store.GetType().GetMethod("PassagesAsync",BindingFlags.NonPublic|BindingFlags.Instance)!
                    .Invoke(store,[doc["id"]!.ToString(),CancellationToken.None])!;
                await read;
                var saved=(System.Collections.IEnumerable)read.GetType().GetProperty("Result")!.GetValue(read)!;
                passages=saved.Cast<object>().Select(p=>p.GetType().GetProperty("Text")!.GetValue(p)!.ToString()!).ToArray();
                doc["id"]=Add(doc["id"]!.ToString());
                if(!DateTimeOffset.TryParse(doc["importedAt"]?.ToString(),out _))throw new IOException("Missing timestamp");
                doc.Remove("importedAt");
            }
            calls.Add(new{role,command,input,pick,replace,answer,error,passages,changed=revision!=f.App.Revision});
        }
        Profile("user");
        await Step("select",pick:"Relire.pdf");await Step("preview",new{page=1});await Step("import");
        Profile("tech");
        await Step("select");await Step("select",pick:"Liste.txt");await Step("preview",new{page=0});
        await Step("select",pick:"Texte.pdf");await Step("preview",new{page=1});
        await Step("select",pick:"Relire.pdf");
        await Step("preview",new{page=2,selection="incorrect"});await Step("preview",new{page=1001});
        await Step("preview",new{page=1});await Step("preview",new{page=3});
        await Step("import",new{confirmed=true,text="Trop tôt"});
        await Step("preview",new{page=2},replace:"Texte.pdf");
        await File.WriteAllBytesAsync(Path.Combine(root,"Relire.pdf"),files["Relire.pdf"]);
        if(Environment.GetEnvironmentVariable("GLPI_PROBE_NATIVE_OCR")=="1"){
            await Step("preview",new{page=2});
            if(review=="")throw new IOException("No Windows OCR receipt");
        }else ReviewForImport();
        await Step("import",new{confirmed=true,review="incorrect",text="Sans preuve"});
        await Step("import",new{confirmed=false,text="Refus"});
        await Step("import",new{confirmed=true,text="   "});
        await Step("import",new{confirmed=true,text="X\0Y"});
        var masked=new{confirmed=true,text="  Atelier 19/03/2026, ١٥:٣٠  "};
        await Step("import",masked);await Step("import",masked);
        ReviewForImport();await Step("import",masked);
        ReviewForImport();await Step("import",new{confirmed=true,numbersVerified=true,text=masked.text});
        Profile("admin");await Step("select",pick:"Relire.pdf");await Step("preview",new{page=1});
        Profile("user");await Step("preview",new{page=2});await Step("import",masked);
        var extract=typeof(PilotApplication).Assembly.GetType("GlpiPilot.Core.RelaisDocumentTextReader")!
            .GetMethod("Extract",BindingFlags.Static|BindingFlags.NonPublic)!;
        var texts=files.Where(kv=>kv.Key.EndsWith(".pdf",StringComparison.Ordinal)).Select(kv=>
            extract.Invoke(null,[kv.Value,kv.Key,CancellationToken.None])).ToArray();
        await File.WriteAllBytesAsync(path,JsonSerializer.SerializeToUtf8Bytes(new{files,calls,texts},Json));
    }
}
