using System.Text.Json;
using GlpiPilot.Core;
var opt=new JsonSerializerOptions(JsonSerializerDefaults.Web);
var dir=Directory.CreateTempSubdirectory("pilot-context-");
try
{
    var file=Path.Combine(dir.FullName,"profiles.json");
    var cases = new List<object>();
    var initial=RelaisChatPolicy.Load(file);
    void Step(RelaisChatConfiguration input)
    {
        string outcome;
        try{
            RelaisChatPolicy.Checked(input);
            RelaisChatPolicy.Save(file,input,input.Revision);
            outcome="saved";
        }
        catch(InvalidDataException){outcome="invalid";}
        catch(InvalidOperationException){outcome="stale";}
        var after=RelaisChatPolicy.Load(file);
        cases.Add(new{input,outcome,after,technical=RelaisChatPolicy.Snapshot(after,"technical"),user=RelaisChatPolicy.Snapshot(after,"user")});
    }
    var sample=initial with{MainContext=" Équipe fictive\r\nSite de test ",Technical=new(" Privé "," Zone maintenance "," Relire la fiche. "),User=new(" Aide "," Accueil\u2028Nord "," Une consigne. ")};
    Step(sample);
    Step(sample);
    var b=RelaisChatPolicy.Load(file);
    Step(b with{MainContext=new string('x',4001)});
    Step(b with{Technical=b.Technical with{Rules=new string('x',3001)}});
    Step(b with{User=b.User with{Context=new string('a',2999)+"😀"}});
    Step(b with{User=b.User with{Name=" "}});
    Step(b with{Technical=b.Technical with{Name=new string('z',81)}});
    Step(b with{User=b.User with{Rules="a\0b"}});
    Step(b with{User=b.User with{Context=new string('a',2998)+"😀",Name=new string('n',80)}});
    Step(b with{Revision=3,MainContext="Site modifié",User=new("Accueil","Secrétariat","Question simple"),Technical=new("Poste","Interne","Citer les sources")});
    var clean=RelaisChatPolicy.Load(file);
    Step(clean);
    File.WriteAllText(args.Single(),JsonSerializer.Serialize(new{initial,cases},opt));
}
finally{ dir.Delete(true); }
