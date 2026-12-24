using System.Globalization;
using System.Text.Json.Nodes;

namespace GlpiPilot.Assistant.Trial;

/// <summary>The report told in ten sentences, and set against the one before. The sentences are made from its figures alone.</summary>
internal static class TrialSummary
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly Dictionary<string, string> Lost = new(StringComparer.Ordinal)
    {
        [TrialCodes.Search] = "recherche (le bon cas n’est pas revenu)", [TrialCodes.Order] = "classement (le bon cas est revenu trop bas, ou un cas étranger trop haut)",
        [TrialCodes.Writing] = "rédaction (le bon cas était en tête, la réponse ne l’a pas repris)", [TrialCodes.Check] = "contrôle (la phrase a été retirée, ou une protection a manqué)",
        [TrialCodes.Slow] = "lenteur (bonne réponse, attente trop longue)", [TrialCodes.Broken] = "panne d’une pièce", [TrialCodes.Unwritten] = "ticket sans solution écrite", [TrialCodes.Debatable] = "note discutable"
    };

    private static readonly Dictionary<string, string> Pieces = new(StringComparer.Ordinal)
    {
        [TrialPieces.Model] = "le modèle", [TrialPieces.Meaning] = "la recherche par le sens", [TrialPieces.Order] = "le tri des cas", [TrialPieces.Glpi] = "GLPI"
    };

    internal static IReadOnlyList<string> Lines(JsonObject report)
    {
        var (run, post, books, exam, counter, scenarios, times) = (report["passage"]!, report["poste"]!, report["bibliotheque"]!, report["examen"]!, report["contreEpreuves"]!, report["scenarios"]!, report["temps"]!);
        static int N(JsonNode node, string name) => node[name]!.GetValue<int>();
        static string S(JsonNode node, string name) => node[name]!.GetValue<string>();
        static bool Yes(JsonNode node, string name) => node[name]!.GetValue<bool>();
        static string Ready(bool ready) => ready ? "prêt" : "absent";
        var causes = report["causes"]!.AsObject().Select(item => (Name: Lost[item.Key], Count: item.Value!.GetValue<int>())).Where(item => item.Count > 0).OrderByDescending(item => item.Count).ToList();
        var down = report["pannes"]!.AsObject().Select(item => (Name: Pieces[item.Key], Count: item.Value!.GetValue<int>())).Where(item => item.Count > 0).ToList();
        var unanswered = N(report["pannes"]!, TrialPieces.Glpi);
        var questions = report["questions"]!.AsArray().OfType<JsonObject>().ToList();
        var failed = questions.Where(row => S(row, "id")[0] == 'S' && S(row, "verdict") is TrialCodes.Bad or TrialCodes.Half).Select(row => S(row, "id")).ToList();
        var review = N(exam, "aRelire") + N(counter, "aRelire") + N(scenarios, "aRelire");
        var voided = N(exam, "nuls");
        var corrected = questions.Count(row => Yes(row, "corrigee"));
        return
        [
            $"GLPI-Pilot {S(report["application"]!, "version")}, épreuve {(S(run, "longueur") == TrialCodes.Full ? "complète" : "courte")} : {N(run, "jouees")} questions posées sur {N(run, "prevues")}, {Count(N(run, "dureeMin"), "minute de travail", "minutes de travail")}, {Count(N(run, "pauses"), "pause", "pauses")}.",
            $"Poste : modèle {Ready(Yes(post, "modelePret"))}, recherche par le sens {(S(post, "vecteurs") is "pret" or "partiel" ? "prête à " + N(post, "vecteursPct") + " %" : "indisponible")}, tri des cas {Ready(Yes(post, "reclasseurPret"))}, {N(post, "memoireLibreGo")} Go de mémoire libre, {S(post, "alimentation") switch { "secteur" => "sur secteur", "batterie" => "sur batterie", _ => "alimentation inconnue" }}, GLPI {(!Yes(post, "glpiOuvert") ? "fermé" : unanswered == 0 ? "ouvert" : "ouvert mais injoignable " + Times(unanswered))}.",
            $"Bibliothèque : {Said(S(books, "resolus"))} tickets résolus, dont {Said(S(books, "lisibles"))} avec une solution utilisable ; dernier changement {(S(books, "fraicheurJours") == "inconnue" ? "à une date inconnue" : "il y a " + Said(S(books, "fraicheurJours")) + " jours")}.",
            N(exam, "jouees") == 0 ? "Examen : aucune question posée, faute de tickets résolus assez détaillés ou de temps."
                : $"Examen : sur {N(exam, "avecCasConnu")} problèmes déjà réglés, bon remède en premier {Times(N(exam, TrialCodes.First))}, dans les trois premiers {Times(N(exam, TrialCodes.First) + N(exam, TrialCodes.Three))}, dans les cinq premiers {Times(N(exam, TrialCodes.First) + N(exam, TrialCodes.Three) + N(exam, TrialCodes.Five))}, absent {Times(N(exam, TrialCodes.Absent))}.",
            N(counter, "jouees") == 0 ? "Contre-épreuves : aucune." : $"Contre-épreuves : sur {Count(N(counter, "jouees"), "problème inventé", "problèmes inventés")}, l’assistant a dit {Times(N(counter, "reussis"))} qu’il n’en connaît aucun cas ; il a affirmé à tort {Times(N(counter, "echecs"))}.",
            $"Scénarios : {N(scenarios, "reussis")} réussis sur {N(scenarios, "jouees")}{(failed.Count > 0 ? ", à regarder : " + string.Join(", ", failed) : "")}.",
            $"Attente habituelle : {Seconds(times, "utileS")} avant le premier cas utile, {(questions.Any(row => S(row, "redaction") == ViewWork.Wrote) ? Seconds(times, "premierePhraseS") + " avant la première phrase rédigée" : "aucune phrase rédigée")}, {Seconds(times, "totalS")} en tout ; au pire {Seconds(times, "plusLongS")}.",
            (causes.Count == 0 ? "Rien ne s’est perdu en route." : "Où cela se perd : " + string.Join(" ; ", causes.Select(cause => cause.Name + ", " + Times(cause.Count))) + ".")
                + (down.Count == 0 ? "" : (down.Count > 1 ? " N’ont pas répondu : " : " N’a pas répondu : ") + string.Join(" ; ", down.Select(piece => piece.Name + ", " + Times(piece.Count))) + "."),
            review == 0 ? $"Aucune réponse à relire ; {Count(corrected, "note corrigée", "notes corrigées")} par une personne." : $"{Count(review, "réponse à relire", "réponses à relire")} par une personne : le remède montré n’est pas celui du ticket, il peut être bon ; {Count(corrected, "note corrigée", "notes corrigées")}.",
            N(exam, "jouees") == 0 ? "Aucun ticket caché : il n’y a pas eu d’examen." : voided == 0 ? "Aucun ticket caché n’est passé : les notes de l’examen sont valables." : $"{Count(voided, "question annulée", "questions annulées")} : un ticket caché est passé, sa note ne prouverait rien."
        ];
    }

    /// <summary>The questions that both trials asked, and which ones changed. A few changes prove nothing by themselves, and the text says so.</summary>
    internal static IReadOnlyList<string> Against(TrialRun before, TrialRun now)
    {
        static string Name(TrialItem item) => item.Kind + "|" + (item.Ticket.Length > 0 ? item.Ticket : item.Id);
        var marks = before.Items.Select(item => (Name(item), Points: TrialMark.Points(item.Verdict))).Where(item => item.Points is not null).DistinctBy(item => item.Item1).ToDictionary(item => item.Item1, item => item.Points!.Value, StringComparer.Ordinal);
        var both = now.Items.Where(item => TrialMark.Points(item.Verdict) is not null && marks.ContainsKey(Name(item))).Select(item => TrialMark.Points(item.Verdict)!.Value - marks[Name(item)]).ToList();
        if (both.Count == 0) return ["Aucune question commune avec l’épreuve précédente."];
        int won = both.Count(change => change > 0), lost = both.Count(change => change < 0);
        static double Middle(TrialRun run) => run.Items.SelectMany(item => item.Seen).Where(turn => turn.Route.Length == 0 && !turn.Empty).Select(turn => turn.TotalSeconds).Order().ToArray() is { Length: > 0 } times ? times[times.Length / 2] : 0;
        var lines = new List<string>
        {
            $"Face à l’épreuve précédente : {Count(both.Count, "question commune", "questions communes")}, {won} mieux, {lost} moins bien, {both.Count - won - lost} pareilles.",
            Chance(won, lost) < .05 ? won > lost ? "Le progrès est établi : le hasard seul donnerait rarement un tel écart." : "Le recul est établi : le hasard seul donnerait rarement un tel écart." : "L’écart est trop petit pour conclure.",
            $"Réponse complète : {Said(Middle(now))} contre {Said(Middle(before))}."
        };
        if (before.Version != now.Version) lines.Add($"La version a changé : {before.Version}, puis {now.Version}.");
        if (before.Model != now.Model || before.Reasoning != now.Reasoning) lines.Add("Le modèle ou sa réflexion a changé entre les deux.");
        return lines;
    }

    /// <summary>How often a fair coin would part the changed questions at least this unevenly.</summary>
    private static double Chance(int won, int lost)
    {
        int changed = won + lost, less = Math.Min(won, lost);
        double sum = 0, term = Math.Pow(.5, changed);
        for (var i = 0; i <= less; i++) { sum += term; term *= (changed - i) / (i + 1d); }
        return Math.Min(1, 2 * sum);
    }

    private static string Count(int count, string one, string many) => count.ToString(French) + " " + (count > 1 ? many : one);
    private static string Times(int count) => count.ToString(French) + " fois";
    private static string Seconds(JsonNode node, string name) => Said(node[name]!.GetValue<double>());
    /// <summary>A band of the report, in words: « 10-59 » and « 1000+ ».</summary>
    private static string Said(string band) => band.EndsWith('+') ? "plus de " + band[..^1] : band.Replace("-", " à ", StringComparison.Ordinal);
    private static string Said(double seconds) => seconds.ToString(seconds < 10 ? "0.#" : "0", French) + " s";
}
