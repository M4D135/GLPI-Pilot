// On the pinned AssistantChecks extraction only. The workbook contains synthetic values only.
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using GlpiPilot.Core;

var work = Directory.CreateTempSubdirectory("gp-classeur-");
try {
    var name = "Paramètres";
    XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
    string[][] data = [
        ["Paramètres météo"],["Périmètre","Étiquette","Valeurs","Activé","Orange","Rouge","Note"],
        ["Global","Ouverts","","oui","4","8","Tous"],
        ["Groupe","Exploitation","Nord|Sud|Nord","0","10","20","Équipes"],
        ["Catégorie","Réseau","VPN","true","1","2"],
        ["","72"],["Nom du site","Variantes reconnues"],["Bureau Nord","Bureau Nord; Entrée;entree|N"],
        ["Atelier","Local A|A"],[],["Analyse et actions"],["","   Vérifier les stocks   "]
    ];
    var file = Path.Combine(work.FullName, "exemple.xlsx");
    void Build() {
        using var output = File.Create(file);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create);
        void Write(string part, XElement doc) {
            var entry = archive.CreateEntry(part);
            entry.LastWriteTime = new DateTimeOffset(2020,1,1,0,0,0,TimeSpan.Zero);
            using var stream = entry.Open();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(doc.ToString(SaveOptions.DisableFormatting));
        }
        Write("xl/workbook.xml",new XElement(sheet+"workbook",new XElement(sheet+"sheets",new XElement(sheet+"sheet", new XAttribute("name",name),new XAttribute(rel+"id","rId1")))));
        Write("xl/_rels/workbook.xml.rels",new XElement(pkg+"Relationships", new XElement(pkg+"Relationship",new XAttribute("Id","rId1"),new XAttribute("Target","worksheets/sheet1.xml"),new XAttribute("Type",rel.NamespaceName+"/worksheet"))));
        Write("xl/worksheets/sheet1.xml",new XElement(sheet+"worksheet",new XElement(sheet+"sheetData",
            data.Select((row,i)=>new XElement(sheet+"row",new XAttribute("r",i+1),i==3?new XAttribute("hidden","1"):null,
            row.Select((v,k)=>new XElement(sheet+"c",new XAttribute("r",$"{(char)('A'+k)}{i+1}"),new XAttribute("t","inlineStr"),new XElement(sheet+"is",new XElement(sheet+"t",v)))))))));
    }
    Build();
    var valid = WorkbookPilotImportService.Inspect(file);
    var profile = valid.Profile ?? throw new Exception(string.Join(" / ",valid.Warnings));
    var settings = new AppSettings();
    settings.Cities.Sites.Add(new SiteDefinition { Id = new string('a',32), Name = "BUREAU NORD", Aliases = new() {"Accueil"} });
    var next = profile.ApplyTo(settings);
    var bytes = File.ReadAllBytes(file);
    data[2][5] = "4"; Build();
    var refused = WorkbookPilotImportService.Inspect(file);
    if(refused.Profile != null) throw new Exception("Échec attendu pour deux seuils égaux");
    var result = new { workbook = bytes, profile, merged = next.Cities.Sites, refused = refused.Warnings };
    File.WriteAllBytes(args.Single(), JsonSerializer.SerializeToUtf8Bytes(result, TeamWorkspaceCodec.Json));
    Console.WriteLine("OK Excel • règles, visibilité, sites, fusion, seuils");
} finally { work.Delete(true); }
