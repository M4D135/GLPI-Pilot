using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;

/// <summary>What the model of a pack writes when a technician asks for a text, at the door of the Assistant page. A person reads it: no mark tells a good
/// mail from a bad one. One request a line, ⏎ for a new line; « &gt; » before a request changes the text just written.</summary>
internal static class ExamTexts
{
    /// <summary>Invented tickets that are not settled yet, or were settled twice: every ticket of the invented library is closed.</summary>
    internal static async Task FillAsync(TicketLibraryStore store)
    {
        static string[] Row(string kind, string date, string text, string mark = "", string audience = "") => [kind, date.Length == 0 ? "" : "2026-03-" + date, "Technicien synthétique", text, mark, audience];
        foreach (var (id, title, status, code, rows) in new (string, string, string, int, string[][])[]
        {
            ("90001", "Portillon nord : badge refusé", "En cours (attribué)", 2,
            [
                Row("Description initiale", "03 08:12", "Bonjour, depuis lundi matin le badge du gardien est refusé au portillon nord. Il doit faire le tour par l'accueil. Merci de votre aide."),
                Row("Suivi", "03 10:40", "Lecteur contrôlé sur place : le voyant reste rouge, même avec le badge de test."), Row("Suivi", "03 11:00", "Le code du coffre est ZX-81.", "Privé", "Privée"),
                Row("Suivi", "04 09:15", "Le fournisseur envoie un lecteur neuf, livraison annoncée mardi."), Row("Tâche", "04 09:20", "Monter le lecteur neuf dès sa livraison.", "À faire")
            ]),
            ("90002", "VPN lent en télétravail", "En attente", 4,
            [
                Row("Description initiale", "09 13:30", "Le VPN est très lent depuis la semaine dernière, les fichiers du partage Achats mettent dix minutes à s'ouvrir."),
                Row("Suivi", "09 15:02", "Débit mesuré : 2 Mbit/s par le VPN, 90 Mbit/s sans."), Row("Suivi", "10 08:45", "Demande transmise à l'équipe réseau, nous attendons leur réponse.")
            ]),
            ("90003", "Arrivée d'un acheteur le 2 avril", "Nouveau", 1, [Row("Description initiale", "16 17:20", "Merci de prévoir un poste portable, un compte de messagerie et l'accès au dossier Achats pour une arrivée le 2 avril.")]),
            ("90004", "Écran de l'accueil qui clignote", "Résolu", 5,
            [
                Row("Description initiale", "11 09:00", "L'écran de l'accueil clignote toutes les cinq minutes."), Row("Solution", "11 14:00", "Câble vidéo remplacé.", "Solution refusée"),
                Row("Suivi", "12 08:30", "Le clignotement est revenu ce matin, avec le câble neuf."), Row("Solution", "13 16:10", "Carte graphique remplacée, écran stable depuis.")
            ])
        })
        {
            var date = new DateTimeOffset(2026, 3, 16, 18, 0, 0, TimeSpan.Zero);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(id, "https://assistance.example/glpi/front/ticket.form.php?id=" + id), Title = title, StatusCode = code, Status = status, Category = "Essai",
                LastModifiedRaw = "2026-03-16 18:00:00", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1)
            };
            await store.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new() { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = [.. rows], Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }
    }

    internal static async Task RunAsync(Func<string, object?, Task<JsonElement>> call, string file, int part, int parts, string output, Action<string> say)
    {
        // A change goes with the text it changes: both are asked on the same computer.
        var groups = new List<List<string>>();
        foreach (var line in (await File.ReadAllLinesAsync(file)).Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#'))
            if (line[0] == '>' && groups.Count > 0) groups[^1].Add(line[1..].Trim()); else groups.Add([line]);
        var written = new List<object>();
        foreach (var group in groups.Where((_, index) => index % parts == part - 1))
        {
            var draft = "";
            foreach (var request in group.Select(line => line.Replace("⏎", "\n", StringComparison.Ordinal)))
            {
                var clock = Stopwatch.StartNew();
                string text, mark = "", talk = "";
                try
                {
                    var answer = await call("assistant.ask", new { question = request, requestId = Guid.NewGuid().ToString("N"), memory = false, history = false, rerank = true, reasoning = "balanced", draft });
                    string Said(string name) => answer.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                    (text, mark, talk) = (Said("message"), string.Join(' ', Said("mark"), Said("notice")).Trim(), Said("talk"));
                }
                catch (Exception error) { text = "ERREUR : " + error.Message; }
                say(string.Create(CultureInfo.InvariantCulture, $"{clock.Elapsed.TotalSeconds:0.0} s · {(talk == "text" ? "texte" : "autre voie")}"));
                Console.WriteLine("    demande : " + request.ReplaceLineEndings("⏎") + (draft.Length > 0 ? "   (sur le texte précédent)" : ""));
                Console.WriteLine("    rendu   : " + text.ReplaceLineEndings("⏎"));
                Console.WriteLine("    mention : " + mark);
                written.Add(new { demande = request, texte = text, mention = mark, voie = talk, secondes = Math.Round(clock.Elapsed.TotalSeconds, 1) });
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(written, ExamSummary.Plain));
                draft = talk == "text" ? text : draft;
            }
        }
        say(written.Count + " textes demandés");
    }
}
