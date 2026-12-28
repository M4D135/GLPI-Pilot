using GlpiPilot.Core;
using System.Text;
using System.Text.Json;
var cases = new List<object>();
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var options = new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
void Csv(string body,Encoding? encoding=null){
    var file = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".csv");
    File.WriteAllText(file,body,encoding??new UTF8Encoding(false));
    try{
        var data=NativeCsvImportService.Read(file,"",null,100000,false);
        cases.Add(new{bytes=File.ReadAllBytes(file),data.Headers,data.Rows,data.Complete});
    }catch(InvalidDataException){cases.Add(new{bytes=File.ReadAllBytes(file),invalid=true});}
    finally{File.Delete(file);}
}
Csv("ID;Titre;Statut;\r\n1;\"Écran; éteint\";Nouveau;\r\n\r\n2;\"double \"\"entrée\"\"\r\ndeux\";Clos;\r\n",Encoding.UTF8);
Csv("id; ID ;ID (2);;Texte;\n42;autre;2;;;test");
Csv("ID;Titre;Titre;;\n42;a;b;c;");
Csv("ID\tTitre\n43\tCâble",Encoding.Unicode);
Csv("ID,Titre\n44,Après",Encoding.BigEndianUnicode);
Csv("ID;Titre\n45;Réseau",Encoding.GetEncoding(1252));
Csv("sep=;\r\nID;Titre,autre\r\n46;A,B");
Csv("ID;Titre\n47;=1+2");
Csv("ID;Titre\n");
Csv("ID;Titre,Ville\n42;Note,Paris");
Csv("ID;Titre\n42;A\n44");
Csv("ID;Titre\n42;\"oubli");
Csv("<html><title>Login</title></html>");
Csv("{\"id\":42}");
Csv("");
Csv("Titre\r\n\r\n\"\"\r\nCourt\r\n\"\"");
Csv("Titre\n\"\"\n\n\"mot\nsuite\"\n");
Csv("ID;Titre\n0;\"\"\n\n1;\"X;Y\"\n2;\"a\"\"b\"");
Csv("Titre;TITRE;titre (2);Titre (3)\na;b;c;d");
Csv("ID;Titre\n0;un\n1;deux\n2;trois\n3;quatre");
Csv("Titre\n\"a\"b");
Csv("Titre\n\"a\";");

var states = new List<object>();
void Map(string[] headers,string key="",string value=""){
    var settings=new DashboardSettings();
    if(key.Length>0)settings.ColumnMappings[key]=value;
    var result=DashboardService.ResolveColumns(headers,settings);
    states.Add(new{headers,key,value,result=result.Select(c=>new object?[]{c.Role,c.Index,c.Header,c.State})});
}
Map(DashboardService.Roles.Select(r=>r.Aliases.First()).ToArray());
Map(new[]{"Tickets - Général - ID","Ticket > Titre","État","Ticket : Lieu : Code postal","Lieu - Ville","Description","Date d'ouverture","Techniciens","Assigned to - Group"});
Map(new[]{"Demandeur - ID","Matériel - ID","Client - Statut","Nom","État (2)"});
Map(new[]{"ID","ID (2)","Titre","Title","Date d’ouverture","Objet (3)","Date de clôture"});
Map(new[]{"ID","ID (2)","ID (3)"},"id","ID (2)");
Map(new[]{"ID","ID (2)"},"id","Id");
Map(new[]{"Titre","Demande"},"title","Demande");
Map(new[]{"Date d’ouverture"},"created","DATE D'OUVERTURE");
Map(new[]{"Ticket ID","Type"},"id","ID");
Map(new[]{"ID","Titre"},"id","Introuvable");
Map(new[]{"Échéance","Échéance (2)"},"due","Echeance");
Map(new[]{"ID","Title","Sujet"},"title","Titre");
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{roles=DashboardService.Roles,cases,states},options));
