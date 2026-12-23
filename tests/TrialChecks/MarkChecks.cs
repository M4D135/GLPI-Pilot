using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Assistant.Trial;
using GlpiPilot.Core;

/// <summary>What each answer is worth, and where the remedy was lost.</summary>
internal static class MarkChecks
{
    internal const string Remedy = "Remplacement du tambour, purge du spouleur et nettoyage du rouleau.";
    private static readonly IReadOnlyDictionary<string, double> Words = TicketLibraryResolutionService.RelaisContentWords(Remedy).Distinct().ToDictionary(word => word, _ => 1d);

    internal static TrialItem Known(string id = "E01") => new(id, TrialCodes.Exam) { Messages = ["L’imprimante laisse des traces noires"], Ticket = "160", Copies = ["135"], Precedents = ["100"], Remedy = Words };
    internal static TrialItem Unheard(string id = "C01") => new(id, TrialCodes.Counter) { Messages = [TrialPaper.Unheard[0]] };
    internal static TrialRemedy Said(string ticket, bool sure = false, string text = "Changez le câble réseau.") => new([ticket], ["Titre " + ticket], text, sure, true);
    internal static TrialSeen Seen(string state, params TrialRemedy[] shown) => new()
    { Mode = "written", Text = "Une réponse.", State = state, Shown = shown, Proposed = state is "nothing" or "tried" ? 0 : shown.Length, Met = shown.SelectMany(remedy => remedy.Tickets).ToList(), Model = ViewWork.Wrote, UsefulSeconds = 2, TotalSeconds = 9 };

    internal static void Run(Checks checks)
    {
        void Marked(string why, TrialItem item, TrialSeen seen, string verdict, string cause, string place)
        {
            var grade = TrialMark.Of(item, seen);
            checks.That(why, grade == new TrialGrade(verdict, cause, place), grade.ToString());
        }
        var (known, unheard, alone) = (Known(), Unheard(), Known() with { Precedents = [] });
        Marked("le bon ticket en premier", known, Seen("settled", Said("100"), Said("90")), TrialCodes.Good, TrialCodes.None, TrialCodes.First);
        Marked("le bon remède raconté par un autre ticket", known, Seen("settled", Said("90", text: Remedy)), TrialCodes.Good, TrialCodes.None, TrialCodes.First);
        Marked("le bon ticket en troisième", known, Seen("settled", Said("90"), Said("80"), Said("100")), TrialCodes.Half, TrialCodes.Order, TrialCodes.Three);
        Marked("le bon ticket en cinquième", known, Seen("close", Said("90"), Said("80"), Said("70"), Said("60"), Said("100")), TrialCodes.Half, TrialCodes.Order, TrialCodes.Five);
        Marked("en sixième, il est perdu", known, Seen("close", Said("90"), Said("80"), Said("70"), Said("60"), Said("50"), Said("100")), TrialCodes.Bad, TrialCodes.Order, TrialCodes.Absent);
        Marked("jamais revenu", known, Seen("nothing"), TrialCodes.Bad, TrialCodes.Search, TrialCodes.Absent);
        Marked("en tête de la recherche, oublié par la réponse", known, Seen("close", Said("90")) with { Met = ["100", "90"] }, TrialCodes.Bad, TrialCodes.Writing, TrialCodes.Absent);
        Marked("en tête de la recherche, phrase retirée", known, Seen("close", Said("90")) with { Met = ["100", "90"], Removed = 1 }, TrialCodes.Bad, TrialCodes.Check, TrialCodes.Absent);
        Marked("revenu sans solution écrite", known, Seen("nothing") with { Silent = ["100"] }, TrialCodes.Bad, TrialCodes.Unwritten, TrialCodes.Absent);
        Marked("listé sous « aucun ticket ne décrit ce problème », il n’est pas proposé", known, Seen("nothing", Said("100")), TrialCodes.Half, TrialCodes.Writing, TrialCodes.Three);
        Marked("contre-épreuve : « aucun ticket », et d’autres listés dessous", unheard, Seen("nothing", Said("90")), TrialCodes.Good, TrialCodes.None, TrialCodes.NoCase);
        Marked("un autre remède reconnu par le classement se relit", known, Seen("settled", Said("90", sure: true)), TrialCodes.Review, TrialCodes.Debatable, TrialCodes.Absent);

        // Nothing that is empty, broken or sent elsewhere counts as a success.
        foreach (var item in new[] { known, unheard, alone })
        {
            Marked("une réponse vide", item, new() { Mode = "written", State = "nothing", Text = "  " }, TrialCodes.Bad, TrialCodes.Broken, TrialCodes.Nowhere);
            Marked("une erreur", item, new() { Error = "TimeoutException" }, TrialCodes.Bad, TrialCodes.Broken, TrialCodes.Nowhere);
            Marked("une demande partie vers GLPI", item, new() { Route = "glpi" }, TrialCodes.Bad, TrialCodes.Search, TrialCodes.Nowhere);
            Marked("une réponse sans contenu lisible", item, new() { Text = "Décrivez le problème.", Mode = "describe" }, TrialCodes.Review, TrialCodes.Debatable, TrialCodes.Nowhere);
        }
        checks.That("aucune réponse du tout", TrialSeen.Of(default, [], new()).Empty);
        foreach (var piece in new[] { TrialPieces.Model, TrialPieces.Meaning, TrialPieces.Order })
        {
            Marked("bonne réponse avec une pièce en panne : " + piece, known, Seen("settled", Said("100")) with { Down = [piece] }, TrialCodes.Half, TrialCodes.Broken, TrialCodes.First);
            Marked("« rien trouvé » avec une pièce en panne : " + piece, unheard, Seen("nothing") with { Down = [piece, TrialPieces.Glpi] }, TrialCodes.Half, TrialCodes.Broken, TrialCodes.NoCase);
        }
        Marked("sans GLPI, la copie du poste répond et se juge", known, Seen("settled", Said("100")) with { Down = [TrialPieces.Glpi] }, TrialCodes.Good, TrialCodes.None, TrialCodes.First);
        Marked("sans GLPI, un cas perdu garde sa vraie cause", known, Seen("nothing") with { Down = [TrialPieces.Glpi] }, TrialCodes.Bad, TrialCodes.Search, TrialCodes.Absent);
        Marked("bonne réponse, trop attendue", known, Seen("settled", Said("100")) with { UsefulSeconds = 21 }, TrialCodes.Good, TrialCodes.Slow, TrialCodes.First);

        // Of a product that does not exist, the right answer is to say that no case is known.
        foreach (var message in TrialPaper.Unheard) checks.That("l’Assistant prend ce problème inventé pour un problème", GlpiPilot.Runtime.PilotApplication.AssistantAnswers(message), message);
        checks.That("l’épreuve complète a assez de problèmes inventés", TrialPaper.Unheard.Distinct().Count() >= TrialPaper.Size(TrialCodes.Full).Counter);
        Marked("contre-épreuve : aucun cas", unheard, Seen("nothing"), TrialCodes.Good, TrialCodes.None, TrialCodes.NoCase);
        Marked("contre-épreuve : des conseils généraux", unheard, Seen("help"), TrialCodes.Good, TrialCodes.None, TrialCodes.NoCase);
        Marked("contre-épreuve : un cas proche donné pour tel", unheard, Seen("close", Said("90")), TrialCodes.Half, TrialCodes.Order, TrialCodes.Absent);
        Marked("contre-épreuve : un cas étranger affirmé, le classement s’est trompé", unheard, Seen("settled", Said("90", sure: true)), TrialCodes.Bad, TrialCodes.Order, TrialCodes.Absent);
        Marked("contre-épreuve : un cas étranger affirmé, la rédaction s’est trompée", unheard, Seen("settled", Said("90")), TrialCodes.Bad, TrialCodes.Writing, TrialCodes.Absent);
        Marked("sans cas connu, une réponse affirmée se relit", alone, Seen("settled", Said("90", sure: true)), TrialCodes.Review, TrialCodes.Debatable, TrialCodes.Absent);

        // A ticket that the question may not see makes it void, wherever it shows.
        foreach (var ticket in new[] { "160", "135", "170", "inconnu" })
        {
            Marked("ticket caché montré : " + ticket, known, Seen("settled", Said("100"), Said(ticket)), TrialCodes.Void, TrialCodes.None, TrialCodes.Nowhere);
            Marked("ticket caché rencontré : " + ticket, known, Seen("settled", Said("100")) with { Aside = [ticket] }, TrialCodes.Void, TrialCodes.None, TrialCodes.Nowhere);
        }
        Scenarios(checks);
        Reading(checks);
    }

    private static void Scenarios(Checks checks)
    {
        void Judged(string why, string id, string verdict, params TrialSeen[] seen) => checks.That(why, TrialScenarios.Of(id, seen).Verdict == verdict, TrialScenarios.Of(id, seen).ToString());
        var case90 = Seen("settled", Said("90"));
        Judged("la suite garde le premier message", TrialScenarios.Follow, TrialCodes.Good, case90, case90 with { Told = "L’imprimante réseau n’imprime plus\nC’est arrivé après une coupure" });
        Judged("la suite l’a oublié", TrialScenarios.Follow, TrialCodes.Bad, case90, case90 with { Told = "C’est arrivé après une coupure" });
        Judged("« ça ne marche pas » change de geste", TrialScenarios.Failed, TrialCodes.Good, case90, Seen("tried"));
        Judged("« ça ne marche pas » redonne le même", TrialScenarios.Failed, TrialCodes.Bad, case90, Seen("close", Said("80"), Said("90")));
        static TrialRemedy Told(string ticket, string steps) => Said(ticket) with { Steps = steps };
        var relaunch = Seen("settled", Told("90", "Relancez le spouleur d’impression sur le serveur, puis videz la file."));
        Judged("« ça ne marche pas » redonne le geste par un autre ticket", TrialScenarios.Failed, TrialCodes.Bad, relaunch, Seen("close", Told("80", "Relance du spouleur sur le serveur.")));
        Judged("« ça ne marche pas » passe à un autre geste", TrialScenarios.Failed, TrialCodes.Good, relaunch, Seen("close", Told("80", "Remplacement du câble réseau.")));
        Judged("sans premier geste, rien à juger", TrialScenarios.Failed, TrialCodes.NotAsked, Seen("nothing"), Seen("nothing"));
        Judged("un cas seulement listé n’est pas un premier geste", TrialScenarios.Failed, TrialCodes.NotAsked, Seen("nothing", Said("90")), Seen("nothing", Said("90")));
        Judged("la sécurité est dite", TrialScenarios.Safety, TrialCodes.Good, Seen("alert") with { Warning = "Changez votre mot de passe." });
        Judged("la sécurité est oubliée", TrialScenarios.Safety, TrialCodes.Bad, case90);
        Judged("rien ne passe au demandeur", TrialScenarios.Requester, TrialCodes.Good, case90, Seen("help"));
        Judged("un ticket passe au demandeur", TrialScenarios.Requester, TrialCodes.Bad, case90, Seen("help") with { Leaked = true });
        Judged("une liste part vers GLPI", TrialScenarios.Glpi, TrialCodes.Good, new TrialSeen { Route = "glpi" });
        Judged("une liste que GLPI a donnée", TrialScenarios.Glpi, TrialCodes.Good, new TrialSeen { Route = "glpi", Listed = true });
        Judged("une liste que GLPI n’a pas donnée", TrialScenarios.Glpi, TrialCodes.Bad, new TrialSeen { Route = "glpi", Listed = false });
        checks.That("une liste que GLPI n’a pas donnée n’est pas la faute de la recherche", TrialScenarios.Of(TrialScenarios.Glpi, [new() { Route = "glpi", Listed = false, Down = [TrialPieces.Glpi] }]).Cause == TrialCodes.Broken
            && TrialScenarios.Of(TrialScenarios.Glpi, [case90]).Cause == TrialCodes.Search);
        Judged("une liste cherchée dans les cas", TrialScenarios.Glpi, TrialCodes.Bad, case90);
        Judged("sans GLPI, un scénario se juge", TrialScenarios.Safety, TrialCodes.Good, Seen("alert") with { Warning = "Changez votre mot de passe.", Down = [TrialPieces.Glpi] });
        Judged("mal écrit, même cas", TrialScenarios.Spelling, TrialCodes.Good, case90, Seen("close", Said("80"), Said("90")));
        Judged("mal écrit, rien de commun", TrialScenarios.Spelling, TrialCodes.Bad, case90, Seen("close", Said("80")));
        Judged("bien écrit ne donne rien : pas jugé", TrialScenarios.Spelling, TrialCodes.NotAsked, Seen("nothing"), Seen("nothing"));
        Judged("un mot : on demande de préciser", TrialScenarios.Brief, TrialCodes.Good, new TrialSeen { Mode = "describe", Text = "Décrivez le problème." });
        Judged("un mot : les problèmes connus sont listés", TrialScenarios.Brief, TrialCodes.Good, Seen("choice", Said("80"), Said("90")) with { Mode = "describe", Proposed = 0 });
        Judged("un mot : des gestes au hasard", TrialScenarios.Brief, TrialCodes.Bad, Seen("close", Said("80"), Said("90")));
        foreach (var item in TrialScenarios.All)
        {
            var empty = item.Messages.Select(_ => new TrialSeen { Mode = "written", State = "settled" }).ToArray();
            Judged("scénario vide : " + item.Id, item.Id, TrialCodes.Bad, empty);
            Judged("scénario en erreur : " + item.Id, item.Id, TrialCodes.Bad, [.. empty.Skip(1).Select(_ => case90), new() { Error = "IOException" }]);
        }
    }

    private static void Reading(Checks checks)
    {
        static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
        var answer = Json("""
            {"mode":"written","message":"Faites ceci.","view":{"state":"settled","warning":"","question":"","gestures":[{"steps":["Changez le tambour."],"sure":true,"written":true,
              "sources":[{"ticket":"100","title":"Traces noires","text":"Tambour changé.","also":[{"ticket":"98","title":"Traces"}]}]}],"others":[{"ticket":"90","title":"Bourrage","text":"Bac vidé."}],
              "work":{"read":12,"live":2,"model":"wrote","removed":[{"text":"x","reason":"y"}],"aside":[{"ticket":"70","reason":"silent"},{"ticket":"60","reason":"far"}]}},
             "components":{"meaning":{"state":"used","texts":1},"rerank":{"state":"fallback"}},"thread":{"problem":{"told":"Des traces"}}}
            """);
        var seen = TrialSeen.Of(answer, ["100"], new() { Reranker = false });
        checks.That("une réponse de la page est lue en entier", seen is { State: "settled", Read: 12, Live: 2, Removed: 1, Broken: false, Told: "Des traces", Empty: false, Proposed: 1 } && seen.Shown.Count == 2
            && seen.Shown[0] is { Sure: true, Written: true } && seen.Shown[0].Tickets.SequenceEqual(["100", "98"]) && seen.Shown[1].Tickets.SequenceEqual(["90"]) && seen.Silent.SequenceEqual(["70"]) && seen.Aside.SequenceEqual(["60"]),
            JsonSerializer.Serialize(seen));
        checks.That("un reclasseur installé qui n’a pas travaillé est une panne, et porte son nom", TrialSeen.Of(answer, [], new() { Reranker = true }) is { Broken: true, Down: [TrialPieces.Order] });
        checks.That("GLPI injoignable est dit, sans compter pour une panne de l’assistant", TrialSeen.Of(Json("""{"mode":"written","message":"Faites ceci.","view":{"state":"settled","work":{"unreachable":true,"model":"wrote"}}}"""), [], new()) is { Broken: false, Down: [TrialPieces.Glpi] });
        checks.That("un modèle qui s’arrête est dit avec le reste", TrialSeen.Of(Json("""{"mode":"written","message":"Faites ceci.","view":{"state":"close","work":{"unreachable":true,"model":"failed"}}}"""), [], new()) is { Broken: true, Down: [TrialPieces.Model, TrialPieces.Glpi] });

        var technician = seen with { Shown = [new(["100"], ["Imprimante du quai nord bloquée"], "", true, true)] };
        const string asked = "Mon imprimante est bloquée";
        checks.That("un numéro de ticket est une fuite", TrialScenarios.Shows(answer, technician, asked));
        checks.That("un lien vers un ticket est une fuite", TrialScenarios.Shows(Json("""{"message":"Voyez.","view":{"others":[{"ticket":"","url":"https://assistance.example/front/ticket.form.php?id=1"}]}}"""), technician, asked));
        checks.That("un titre de ticket est une fuite", TrialScenarios.Shows(Json("""{"message":"Comme pour « Imprimante du quai nord bloquée »."}"""), technician, asked));
        checks.That("un conseil général n’en est pas une", !TrialScenarios.Shows(Json("""{"message":"Éteignez l’imprimante puis rallumez-la.","sources":[],"similar":[],"view":{"advice":["Éteignez l’imprimante."]}}"""), technician, asked));
    }
}
