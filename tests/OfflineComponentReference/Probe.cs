// Run only with a fresh, isolated 6.3.1 test profile. The markers are inert text.
using GlpiPilot.Core;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

var root=Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-").FullName;
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
if(AppPaths.DataRoot!=root)throw new IOException("Isolation required");
try{
    var rows=new List<object>();
    foreach(var id in PackComponents.Known){
        var path=Path.Combine(root,id+".zip");
        var payload=id switch{
            "webview2-fixed"=>new[]{"runtime/webview2/msedgewebview2.exe"},
            "firefox"=>new[]{".local-browsers/firefox-123/firefox/firefox.exe"},
            "playwright-driver"=>new[]{".playwright/node/win32_x64/node.exe",".playwright/package/cli.js"},
            _=>throw new InvalidDataException()
        };
        var body=Encoding.ASCII.GetBytes("fiction");
        long count=payload.Length*body.Length;
        using(var z=ZipFile.Open(path,ZipArchiveMode.Create)){
            string list="";
            void Add(string name,byte[] buffer){
                var e=z.CreateEntry(name,CompressionLevel.NoCompression);
                e.LastWriteTime=new DateTimeOffset(2025,1,1,12,0,0,TimeSpan.Zero);
                using var output=e.Open();
                output.Write(buffer);
                list+=Convert.ToHexString(SHA256.HashData(buffer))+"  "+name+"\n";
            }
            foreach(var name in payload) Add(name,body);
            Add("component.json",JsonSerializer.SerializeToUtf8Bytes(new{id,version="1.2.3",bytes=count}));
            Add("SHA256SUMS.txt",Encoding.UTF8.GetBytes(list));
        }
        var bytes=File.ReadAllBytes(path);
        string digest=Convert.ToHexString(SHA256.HashData(bytes));
        bool Rejected(string sha){
            try{PackComponents.Install(path,sha);return false;}
            catch(InvalidDataException){return true;}
        }
        bool absent=Rejected(""),wrong=Rejected(new string('f',64));
        var item=PackComponents.Install(path,digest);
        var status=PackComponents.Status(id,root);
        rows.Add(new{archive=bytes,absent,wrong,id=item.Id,version=item.Version,bytes=item.Bytes,hash=digest,
            status.Installed,status.Available,status.Optional,status.Status});
    }
    File.WriteAllText(args.Single(),JsonSerializer.Serialize(rows,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
}finally{Directory.Delete(root,true);}
