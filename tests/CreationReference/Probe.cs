// Compile this probe only in the isolated 6.3.1 core test assembly.
using System.Text.Json;
using GlpiPilot.Core;
File.WriteAllText(args.Single(), BrowserService.CreationCases());

namespace GlpiPilot.Core {
public sealed partial class BrowserService {
    public static string CreationCases() {
        var cases = new List<object>();
        foreach (var (part, times, extra, body) in new (string,int,string,bool)[] {
            ("",1,"",false), (" \n",1,"",true), (" A \r\n",1,"",false), ("A\tB",1,"",false),
            ("A\u0085B",1,"",true), (" A\r\nB\tÉ ",1,"",true), ("A\rB",1,"",true),
            ("😀",125,"",false), ("😀",125,"A",false), ("😀",126,"",false),
            ("z",250,"",false), ("z",251,"",false), ("é",16000,"",true),
            ("é",16000,"z",true), ("😀",7999,"\r\nZ",true), ("😀",8000,"z",true) }) {
            string s = string.Concat(Enumerable.Repeat(part,times))+extra;
            string message="", value="";
            try { value=CheckCreateText(s,body?16000:250,body); }
            catch (InvalidOperationException ex) { message = ex.Message; }
            cases.Add(new {part,times,extra,body,message,length=value.Length,shortText=value.Length<=30?value:""});
        }
        const string prefix="https://glpi.invalid/support/front/";
        var receipts = new[]{"1","0","01","5 ","42#frag","42&action=x","-2","１２３","9999999999999999999","10000000000000000000",""}
            .Select(s=>prefix+"ticket.form.php?id="+s)
            .Append("https://glpi.invalid/front/ticket.form.php?id=42")
            .Select(url=>new {url,id=CreateReceiptUrl(url,prefix)?.Id??""});
        return JsonSerializer.Serialize(new { cases, receipts, unknown=UnknownCreate().Message })+"\n";
    }
}
}
