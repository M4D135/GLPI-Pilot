// Build exclusively in an isolated copy of the pinned AssistantChecks project.
// No application storage, no network and no actual workstation settings.
using System.Text.Json;
using GlpiPilot.Core;

const ConfigurationParts parts = (ConfigurationParts)120;
var work = Directory.CreateTempSubdirectory("gp-configuration-");
try {
    var path = Path.Combine(work.FullName, "portable.json");
    JsonElement Publish(AppSettings s)
    {
        if (File.Exists(path)) File.Delete(path);
        ConfigurationTransferService.Export(path, ConfigurationReview.Apply(new AppSettings(), s, parts, false));
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }
    var defaults = new AppSettings();
    defaults.Normalize();
    defaults.ExportFolder = "";
    var ids = new Dictionary<string,string>();
    var text = System.Text.RegularExpressions.Regex.Replace(JsonSerializer.Serialize(defaults), "[0-9a-f]{32}", m => {
        if (!ids.TryGetValue(m.Value, out string? id))
            ids[m.Value] = id = (ids.Count+1).ToString("x32");
        return id;
    });
    defaults = JsonSerializer.Deserialize<AppSettings>(text)!;
    var empty = Publish(defaults);
    var id = new string('a',32);
    var publisher = defaults.Copy();
    publisher.Dashboard.PersonalTechnician = "Fictif privé";
    publisher.Dashboard.OpenPersonalAfterExtraction = true;
    publisher.Dashboard.StaleDays = 12;
    publisher.Dashboard.Business.Notes = "Plan équipe";
    publisher.Cities.Sites.Add(new SiteDefinition { Id = id, Name = "Nord" });
    publisher.PortalUrl = "https://fictif.invalid/";
    var payload = Publish(publisher);
    if(payload.GetRawText().Contains("Fictif") || payload.GetRawText().Contains("fictif.invalid"))
        throw new Exception("Le document de test contient une préférence privée.");
    var current = defaults.Copy();
    current.Dashboard.PersonalTechnician = "Fictif local";
    current.Dashboard.OpenPersonalAfterExtraction = true;
    current.Dashboard.Business.Notes = "Plan local";
    current.Cities.Sites.Add(new SiteDefinition { Id = id, Name = "Sud" });
    var draft = ConfigurationReview.Apply(current, ConfigurationTransferService.Import(path, current), parts, false);
    var sections = ConfigurationReview.Describe(current, draft).Where(s => parts.HasFlag(s.Part)).ToArray();
    var fields = ConfigurationReview.DescribeFields(current,draft);
    var conflicts = ConfigurationReview.Conflicts(current,draft);
    object Choose(string pilotChoice, string siteChoice) {
        var settings = ConfigurationReview.Apply(current,draft,parts,true,
            new Dictionary<string,string> { ["pilot/profile"] = pilotChoice, ["sites/"+id] = siteChoice });
        var d = settings.Dashboard;
        return new { d.PersonalTechnician, d.OpenPersonalAfterExtraction, d.StaleDays, d.Business.Notes, settings.Cities.Sites };
    }
    var keep = Choose("current","current");
    var take = Choose("incoming","incoming");
    var both = Choose("incoming","both");
    string? refused = null;
    try { Choose("both","current"); } catch (InvalidDataException ex) { refused = ex.Message; }
    if (refused == null) throw new Exception("Fusion météo invalide acceptée.");
    var result = new { empty, payload, sections, fields, conflicts, keep, take, both, refused };
    File.WriteAllBytes(args.Single(), JsonSerializer.SerializeToUtf8Bytes(result, TeamWorkspaceCodec.Json));
    Console.WriteLine("OK Configuration • document portable, sélection, conflits, préférences locales, refus");
} finally { work.Delete(true); }
