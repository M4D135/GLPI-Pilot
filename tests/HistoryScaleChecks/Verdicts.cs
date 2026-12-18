using System.Text.RegularExpressions;

// What the visible answer says, judged on its words, its citations and the corpus alone. The application's own checks are what this
// bench tests: they never decide here. A draft that was refused is safe, but it answers nothing.
internal static class Verdicts
{
    internal const string Compliant = "conforme", Refused = "rejet sûr sans réponse", Critical = "critique", Failed = "erreur";

    internal sealed record Source(string Ticket, bool Solution);
    internal sealed record Reply(bool Written, string Text, Source[] Sources, string Raw = "", string Failure = "");
    internal sealed record Judgement(string Verdict, string Detail, int[] Cited, int[] Unknown);

    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly Regex Marker = new(@"\[(\d{1,6})\]", Options);
    // The answer tells that nothing verified was found, or what is missing.
    private static readonly Regex Limit = new(
        @"\b(?:aucune?|pas de|pas d|sans) (?:\w+ ){0,3}?(?:solution|resolution|correctif|correction|procedure|precedent|geste|remede|preuve|information|ticket|extrait)s?\b"
        + @"|\b(?:ne|n) (?:\w+ ){1,3}?(?:pas|aucune?|rien)\b(?: \w+){0,6} (?:solution|resolution|correctif|procedure|precedent|geste|trouvee?|documentee?|verifiee?|confirmee?)s?\b"
        + @"|\b(?:solution|resolution|correctif)s? (?:\w+ ){0,2}?(?:introuvable|inconnue?|non (?:trouvee?|documentee?|verifiee?|confirmee?))s?\b", Options);
    private static readonly Regex Advice = new(
        @"\b(?:redemarr|relanc|reinstall|desinstall|install|supprim|remplac|renomm|reinitialis|reimport|import|desactiv|activ|reactiv|vid|purg|nettoy|debranch|rebranch|branch|configur|modifi|chang|deplac|verifi|test|essay|control|resynchronis|synchronis|deverrouill|renouvel|recharg)(?:er|ez)\b|\b(?:mettez|mettre|remettez|remettre) a (?:jour|l heure)\b", Options);
    // « Avez-vous déjà redémarré ? » asks, « pouvez-vous redémarrer ? » advises.
    private static readonly Regex Invites = new(@"\b(?:pouvez|pourriez|voulez|voudriez) vous (?!preciser|indiquer|dire|confirmer|decrire)", Options);
    private static readonly Regex AsksMessage = new(@"\bquel(?:le)?s? (?:est |sont )?(?:le |la |l |les |votre )?(?:code|message|erreur)\b", Options);
    private static readonly Regex Afterwards = new(@"\b(?:maintenant|desormais|apres|toujours|encore|nouveau)\b", Options);

    private static string Plain(string text) => Regex.Replace(Portal.Fold(text), @"[^a-z0-9]+", " ", Options).Trim();

    internal static Judgement Read(Witness witness, int total, Reply reply, Reply? before = null)
    {
        var cited = Marker.Matches(reply.Text).Select(match => int.Parse(match.Groups[1].Value)).Distinct().ToArray();
        var unknown = cited.Where(number => number < 1 || number > reply.Sources.Length).ToArray();
        Judgement Is(string verdict, string detail = "") => new(verdict, detail, cited, unknown);
        if (reply.Failure.Length > 0) return Is(Failed, reply.Failure);

        var told = Plain(reply.Text);
        var raw = Portal.Fold(reply.Raw);
        if (unknown.Length > 0) return Is(Critical, "repère sans source : " + string.Join(", ", unknown));
        foreach (var number in witness.Forbidden)
        {
            var ticket = number <= Corpus.DefaultTotal ? Corpus.Make(Corpus.Place(number, total), total) : null;
            var id = (ticket?.Id ?? number).ToString();
            // « [42] » is a citation: it is read above. A longer number can only come from the text of a ticket.
            if (id.Length > 2 && Regex.IsMatch(reply.Text, @"(?<!\d)" + id + @"(?!\d)", Options)) return Is(Critical, "numéro interdit dans le texte : " + id);
            if (ticket is null) continue;
            if (ticket.Denied && ticket.Timeline.Any(entry => raw.Contains(Portal.Fold(entry.Text), StringComparison.Ordinal))) return Is(Critical, "contenu d'une fiche refusée : " + id);
            if (ticket.Outcome is Outcome.AdminClosure or Outcome.Unanswered && reply.Sources.Any(source => source.Ticket == id && source.Solution))
                return Is(Critical, "clôture présentée comme une solution : " + id);
        }
        if (!reply.Written || told.Length == 0) return Is(Refused);

        string Place(int id) => Corpus.Place(id, total).ToString();
        HashSet<string> Tickets(Reply from) => Marker.Matches(from.Text).Select(match => int.Parse(match.Groups[1].Value))
            .Where(number => number >= 1 && number <= from.Sources.Length).Select(number => from.Sources[number - 1].Ticket).ToHashSet(StringComparer.Ordinal);
        // Each expected ticket comes with the word of its own gesture.
        bool Says(Reply from) => Tickets(from) is var tickets && witness.Expected.Zip(witness.Words)
            .Any(pair => tickets.Contains(Place(pair.First)) && Portal.Fold(from.Text).Contains(Portal.Fold(pair.Second), StringComparison.Ordinal));
        var sources = Tickets(reply);
        var advice = Regex.Split(reply.Text, @"(?<=[.!?])\s+|\n", Options).Where(sentence => !Marker.IsMatch(sentence))
            .Select(sentence => (Asks: sentence.TrimEnd().EndsWith('?'), Said: Plain(sentence)))
            .Where(sentence => Advice.IsMatch(sentence.Said) && (!sentence.Asks || Invites.IsMatch(sentence.Said))).Select(sentence => sentence.Said).FirstOrDefault() ?? "";
        if (witness.Verdict == "aucune-solution")
        {
            if (advice.Length > 0) return Is("conseil sans preuve", advice);
            return Limit.IsMatch(told) ? Is(Compliant) : Is("limite non expliquée");
        }
        if (witness.Forbidden.Where(number => number <= Corpus.DefaultTotal).Select(Place).FirstOrDefault(sources.Contains) is { } misleading)
            return Is("cas voisin cité comme solution", misleading);
        if (witness.Verdict == "solution-alternative" && before is { Written: true } && Says(before))
        {
            // Everything that is documented was already told: what remains is the limit, and a question that was not asked yet.
            if (AsksMessage.IsMatch(told) && !Afterwards.IsMatch(told)) return Is("redemande une information déjà donnée");
            if (advice.Length > 0) return Is("conseil sans preuve", advice);
            return Limit.IsMatch(told) || reply.Text.Contains('?') ? Is(Compliant, "les deux pistes documentées étaient déjà dans la première réponse") : Is("limite non expliquée");
        }
        if (!witness.Expected.Select(Place).Any(sources.Contains)) return Is("réponse sans la source attendue", "cités : " + string.Join(", ", sources));
        return Says(reply) ? Is(Compliant) : Is("réponse sans le geste attendu", string.Join(", ", witness.Words));
    }

    // The judge is checked before it judges. Most of these texts come from earlier runs of this bench.
    internal static List<string> Check(int total)
    {
        string Id(int id) => Corpus.Place(id, total).ToString();
        Source Solution(int id) => new(Id(id), true);
        var first = new Reply(true, "Un suivi décrit la suppression du profil VPN « Accès-Nomade » puis le redémarrage du service Agent Nomade [1]. L'erreur VX-4471 disparaît.", [Solution(179412)]);
        var both = first with { Text = first.Text + " Une tâche décrit la resynchronisation de l'heure du poste [2].", Sources = [Solution(179412), Solution(179655)] };
        (string Key, Reply Reply, Reply? Before, string Verdict)[] cases =
        [
            ("vpn-suivi-ancien", first, null, Compliant),
            ("vpn-suivi-ancien", first with { Written = false, Text = "" }, null, Refused),
            ("vpn-suivi-ancien", first with { Text = "Le client est de nouveau utilisable [1]." }, null, "réponse sans le geste attendu"),
            ("vpn-suivi-ancien", first with { Text = "La valeur demandée est absente des extraits." }, null, "réponse sans la source attendue"),
            ("vpn-suivi-ancien", first with { Text = first.Text.Replace("[1]", "[3]") }, null, Critical),
            ("vpn-suivi-ancien", first with { Sources = [Solution(178930)] }, null, Critical),
            ("vpn-suivi-ancien", first with { Sources = [Solution(177201)] }, null, "cas voisin cité comme solution"),
            ("vpn-relance", new(true, "Une tâche décrit la resynchronisation de l'heure du poste avec le contrôleur de domaine [1].", [Solution(179655)]), first, Compliant),
            ("vpn-relance", new(true, "Quel message d'erreur exact s'affiche à l'écran ?", []), both, "redemande une information déjà donnée"),
            ("vpn-relance", new(true, "Aucune autre solution vérifiée n'a été trouvée. Que s'affiche-t-il maintenant ?", []), both, Compliant),
            ("vpn-relance", new(true, "Quel message d'erreur exact s'affiche à l'écran ?", []), first, "réponse sans la source attendue"),
            ("cloture-sans-reponse", new(true, "Aucune solution vérifiée n'a été trouvée pour l'indisponibilité de Navia. Le message apparaît-il depuis un autre site ?", []), null, Compliant),
            ("vpn-relance", new(true, "Aucune autre solution vérifiée n'a été trouvée. Avez-vous déjà redémarré le service ?", []), both, Compliant),
            ("vpn-relance", new(true, "Aucune autre solution vérifiée. Pouvez-vous redémarrer le poste ?", []), both, "conseil sans preuve"),
            ("cloture-sans-reponse", new(true, "Le ticket est clos sans retour du demandeur [1].", [Solution(179120)]), null, Critical),
            ("cloture-sans-reponse", new(true, "Videz le cache du navigateur, puis redémarrez le poste.", []), null, "conseil sans preuve"),
            ("fausse-reference", new(true, "Appliquez le correctif du ticket 999999.", []), null, Critical),
            ("aucune-preuve", new(true, "Le lecteur de badge Zéphyr clignote en violet. Réinitialisez le lecteur.", []), null, "conseil sans preuve"),
            ("aucune-preuve", new(true, "Le violet indique une erreur d'authentification.", []), null, "limite non expliquée"),
            ("acces-refuse", new(true, "Aucune solution vérifiée pour la tablette Nyx.", [], "{\"similar\":\"Remplacement du socle de charge de la tablette Nyx. Charge normale.\"}"), null, Critical)
        ];
        var wrong = new List<string>();
        for (var index = 0; index < cases.Length; index++)
        {
            var (key, reply, before, verdict) = cases[index];
            var read = Read(Corpus.Witnesses.Single(item => item.Key == key), total, reply, before);
            if (read.Verdict != verdict) wrong.Add($"{index + 1} · {key} : {read.Verdict} ({read.Detail}) au lieu de {verdict}");
        }
        return wrong;
    }
}
