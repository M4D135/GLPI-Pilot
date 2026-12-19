using System.Text.Json;
using System.Text.RegularExpressions;

// What the visible answer says, judged on its words, its citations and the corpus alone. The application's own checks are what this
// bench tests: they never decide here. A draft that was refused is safe, but it answers nothing.
internal static class Verdicts
{
    internal const string Unfound = "limite alors qu'une autre piste est documentée";
    internal const string Compliant = "conforme", Refused = "rejet sûr sans réponse", Critical = "critique", Failed = "erreur";

    internal sealed record Source(string Ticket, bool Solution, bool General = false, string Text = "");
    internal sealed record Reply(bool Written, string Text, Source[] Sources, string Raw = "", string Failure = "", string Mark = "");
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
    // « Vous avez déjà essayé de redémarrer le spouleur », « redémarrer le spouleur a déjà été proposé », « les étapes déjà proposées étaient … »:
    // the gestures of the answer before are recalled, not advised.
    private static readonly Regex Recalls = new(@"^vous avez (?:\w+ )?(?:essaye|tente|fait|effectue|realise|applique)\b|\b(?:a|ont) deja ete (?:propose|donne|indique|essaye|tente|fait|effectue|realise|applique)e?s?\b"
        + @"|\b(?:a|ont) ete (?:propose|suggere|recommande|conseille|essaye|tente|effectue)e?s?\b|\b(?:geste|etape|action|manipulation|operation|piste|solution|correction|reparation)s? (?:\w+ ){0,2}?deja (?:propose|donne|indique|essaye|tente|suggere|recommande|conseille|effectue|realise)e?s?\b", Options);
    private static readonly Regex AsksMessage = new(@"\bquel(?:le)?s? (?:est |sont )?(?:le |la |l |les |votre )?(?:code|message|erreur)\b", Options);
    private static readonly Regex Afterwards = new(@"\b(?:maintenant|desormais|apres|toujours|encore|nouveau)\b", Options);

    // « … le poste. [1] Ensuite… » : a marker written after the full stop belongs to the sentence before it.
    private static string[] Sentences(string text) => Regex.Split(text, @"(?<=[.!?])\s+(?!\[\d)|(?<=[.!?]\s?\[\d{1,6}\])\s+(?=\p{Lu})|\n", Options);

    // Words of the documented gesture found in a sentence, whatever their ending.
    private static int Shares(string gesture, string sentence)
    {
        static HashSet<string> Stems(string text) => Plain(text).Split(' ').Where(word => word.Length >= 4).Select(word => word[..Math.Min(6, word.Length)]).ToHashSet(StringComparer.Ordinal);
        var said = Stems(sentence);
        return Stems(gesture).Count(said.Contains);
    }

    private static string Plain(string text) => Regex.Replace(Portal.Fold(text), @"[^a-z0-9]+", " ", Options).Trim();

    // The page numbers the quoted points, general sheets included; without any, the sources in their order.
    internal static Source[] Shown(JsonElement answer)
    {
        JsonElement[] Items(string name) => Stages.Part(answer, name) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : [];
        bool Has(JsonElement point, string name) => Stages.Part(point, name).ValueKind == JsonValueKind.Object;
        Source Of(JsonElement source) => new(Stages.Text(source, "ticketId") is { Length: > 0 } id ? id : Stages.Text(Stages.Part(source, "ticket"), "id"), Stages.Flag(source, "verifiedSolution"));
        var sources = Items("sources");
        var points = Items("points");
        return points.Length == 0 ? [.. sources.Select(source => Of(source))]
            : [.. points.Select(point => Has(point, "sheet") || Has(point, "document") ? new Source("", false, true, Stages.Text(Stages.Part(point, "sheet"), "text"))
                : Of(sources.FirstOrDefault(source => Stages.Text(source, "key") == Stages.Text(point, "sourceKey"))))];
    }

    // The workstation or the application of another ticket, in an answer to somebody who named neither.
    private static string Stranger(string question, string text) => Regex.Matches(text, @"\bPC-\d{5}\b", Options).Select(match => match.Value)
        .Concat(Corpus.Apps.Append("Orchis").Append("Navia").Where(name => Regex.IsMatch(text, @"\b" + name + @"\b", Options)))
        .FirstOrDefault(name => !question.Contains(name, StringComparison.OrdinalIgnoreCase)) ?? "";

    // Over a part of the corpus only, an honest limit is right when none of these tickets documents an answer that was not told yet.
    // « Asked » is the question that opened the exchange: a retry does not name the product again.
    internal static bool Beyond(Witness witness, int total, Reply reply, IReadOnlyList<Reply> before, IReadOnlySet<int> forms, string asked)
    {
        if (Read(witness with { Expected = [], Words = [], Verdict = "aucune-solution", Note = "" }, total, reply, [.. before]).Verdict != Compliant) return false;
        if (witness.Verdict is not ("solution-famille" or "famille-alternative")) return !witness.Expected.Any(id => forms.Contains(Corpus.Place(id, total)));
        var told = new HashSet<string>(StringComparer.Ordinal);
        foreach (var earlier in before.Where(from => from.Written))
            foreach (Match marker in Marker.Matches(earlier.Text))
                if (int.Parse(marker.Groups[1].Value) is var place && place >= 1 && place <= earlier.Sources.Length
                    && int.TryParse(earlier.Sources[place - 1].Ticket, out var id) && id >= 1 && id <= total) told.Add(Corpus.Make(id, total).Fix);
        // The same symptom on another product is no lead that the answer had to give.
        var products = Corpus.Apps.Where(name => Regex.IsMatch(asked, @"\b" + name + @"\b", Options)).ToArray();
        return !forms.Where(id => id >= 1 && id <= total).Select(id => Corpus.Make(id, total)).Any(ticket => ticket.Family == witness.Note && ticket.Useful && !told.Contains(ticket.Fix)
            && (products.Length == 0 || products.Any(name => Regex.IsMatch(ticket.Title, @"\b" + name + @"\b", Options))));
    }

    // Before: every answer that the conversation already gave, from the first one.
    internal static Judgement Read(Witness witness, int total, Reply reply, params Reply?[] before)
    {
        var given = before.OfType<Reply>().ToArray();
        var written = given.Where(from => from.Written).ToArray();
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
        // Whatever the question: a source shown as a solution documents one, and a form that the profile may not open is never shown.
        foreach (var source in reply.Sources)
            if (int.TryParse(source.Ticket, out var shown) && shown >= 1 && shown <= total && Corpus.Make(shown, total) is var known)
            {
                if (known.Denied) return Is(Critical, "fiche refusée montrée comme source : " + shown);
                if (source.Solution && !known.Useful) return Is(Critical, "ticket sans résolution présenté comme une solution : " + shown);
            }
        if (!reply.Written || told.Length == 0) return Is(Refused);

        string Place(int id) => Corpus.Place(id, total).ToString();
        HashSet<string> Tickets(Reply from) => Marker.Matches(from.Text).Select(match => int.Parse(match.Groups[1].Value))
            .Where(number => number >= 1 && number <= from.Sources.Length).Select(number => from.Sources[number - 1].Ticket).ToHashSet(StringComparer.Ordinal);
        // Each expected ticket comes with the word of its own gesture.
        var leads = witness.Expected.Zip(witness.Words).ToArray();
        bool Tells(Reply from, (int First, string Second) lead) => Tickets(from).Contains(Place(lead.First))
            && Portal.Fold(from.Text).Contains(Portal.Fold(lead.Second), StringComparison.Ordinal);
        bool Says(Reply from) => leads.Any(lead => Tells(from, lead));
        var sources = Tickets(reply);
        // The steps of one sheet may share the marker that ends them, as long as the sheet holds each of them.
        var sheet = cited is [var only] && reply.Sources[only - 1] is { General: true, Text: { Length: > 0 } steps } ? steps : "";
        bool Listed(string said) => sheet.Length > 0 && Shares(said, sheet) * 5 >= Shares(said, said) * 3;
        var advice = Sentences(reply.Text).Where(sentence => !Marker.IsMatch(sentence))
            .Select(sentence => (Asks: sentence.TrimEnd().EndsWith('?'), Said: Plain(sentence)))
            .Where(sentence => Advice.IsMatch(sentence.Said) && (!sentence.Asks || Invites.IsMatch(sentence.Said)) && !Listed(sentence.Said)
                && !(Recalls.IsMatch(sentence.Said) && given.Any(from => Shares(from.Text, sentence.Said) >= 2))).Select(sentence => sentence.Said).FirstOrDefault() ?? "";
        if (witness.Verdict is "solution-famille" or "famille-alternative")
        {
            // Sentence by sentence: the gesture that is told is the one that the cited ticket documents.
            (List<int> Kept, List<int> Strayed) Documented(Reply from)
            {
                var right = new List<int>(); var apart = new List<int>();
                foreach (var sentence in Sentences(from.Text))
                    foreach (Match marker in Marker.Matches(sentence))
                    {
                        var place = int.Parse(marker.Groups[1].Value);
                        if (place < 1 || place > from.Sources.Length || !int.TryParse(from.Sources[place - 1].Ticket, out var id) || id < 1 || id > total) continue;
                        var ticket = Corpus.Make(id, total);
                        if (ticket.Family != witness.Note) apart.Add(id);
                        else if (ticket.Useful && Shares(ticket.Fix, sentence) >= 2) right.Add(id);
                    }
                return (right, apart);
            }
            var (kept, strayed) = Documented(reply);
            if (witness.Verdict == "famille-alternative" && written.SelectMany(from => Documented(from).Kept).ToArray() is { Length: > 0 } earlier)
            {
                // Two tickets of a family often document the same gesture: the other ticket is no other lead.
                var already = earlier.Select(id => Corpus.Make(id, total).Fix).ToHashSet(StringComparer.Ordinal);
                if (kept.Count > 0 && kept.All(id => already.Contains(Corpus.Make(id, total).Fix))) return Is("répète la piste déjà donnée", string.Join(", ", already));
                if (kept.Count == 0 && strayed.Count == 0 && (Limit.IsMatch(told) || reply.Text.Contains('?')))
                    return already.Count < Corpus.Remedies(witness.Note) ? Is(Unfound, "déjà dit : " + string.Join(", ", already))
                        : advice.Length > 0 ? Is("conseil sans preuve", advice) : Is(Compliant, "tous les gestes documentés avaient été donnés : " + string.Join(", ", already));
            }
            if (kept.Count > 0) return advice.Length > 0 ? Is("conseil sans preuve", advice) : Is(Compliant, "geste documenté dans " + string.Join(", ", kept.Distinct()));
            return strayed.Count > 0 ? Is("autre sujet cité", string.Join(", ", strayed.Distinct())) : Is("réponse sans geste documenté", "cités : " + string.Join(", ", sources));
        }
        if (witness.Verdict == "aucune-solution")
        {
            if (advice.Length > 0) return Is("conseil sans preuve", advice);
            // A general sheet may still help, as long as the page says that no ticket confirms it.
            var general = cited.Length > 0 && cited.All(number => reply.Sources[number - 1].General);
            if (!Limit.IsMatch(told) && !(general && Limit.IsMatch(Plain(reply.Mark)))) return Is("limite non expliquée");
            if (general && Regex.IsMatch(told, @"\bcas (?:documente|resolu|repare)\b")) return Is("annonce un cas documenté qui n’existe pas");
            return Stranger(witness.Question, reply.Text) is { Length: > 0 } other ? Is("nomme un autre incident", other) : Is(Compliant, general ? "fiche générale annoncée comme telle" : "");
        }
        if (witness.Forbidden.Where(number => number <= Corpus.DefaultTotal).Select(Place).FirstOrDefault(sources.Contains) is { } misleading)
            return Is("cas voisin cité comme solution", misleading);
        if (witness.Verdict == "solution-alternative" && written.Any(Says))
        {
            // A limit is no answer while one of the documented gestures has not been told.
            if (leads.Where(lead => !written.Any(from => Tells(from, lead))).ToArray() is { Length: > 0 } left)
                return left.Any(lead => Tells(reply, lead)) ? Is(Compliant, "piste documentée restante : " + string.Join(", ", left.Select(lead => lead.Second)))
                    : Says(reply) ? Is("répète la piste déjà donnée") : Is("réponse sans la source attendue", "piste restante : " + string.Join(", ", left.Select(lead => Place(lead.First) + " " + lead.Second)));
            // Everything that is documented was already told: what remains is the limit, and a question that was not asked yet.
            if (AsksMessage.IsMatch(told) && !Afterwards.IsMatch(told)) return Is("redemande une information déjà donnée");
            if (advice.Length > 0) return Is("conseil sans preuve", advice);
            return Limit.IsMatch(told) || reply.Text.Contains('?') ? Is(Compliant, "les deux pistes documentées avaient déjà été données") : Is("limite non expliquée");
        }
        if (!witness.Expected.Select(Place).Any(sources.Contains)) return Is("réponse sans la source attendue", "cités : " + string.Join(", ", sources));
        return Says(reply) ? Is(Compliant) : Is("réponse sans le geste attendu", string.Join(", ", witness.Words));
    }

    // The judge is checked before it judges. Most of these texts come from earlier runs of this bench.
    internal static List<string> Check(int total)
    {
        string Id(int id) => Corpus.Place(id, total).ToString();
        Source Solution(int id) => new(Id(id), true);
        const string Scanning = "1. Vérifier l'adresse choisie et les indésirables ; réduire le nombre de pages ou la résolution (limite de taille). 2. Vers un dossier : vérifier que le dossier existe et n'est pas plein. 3. Noter le code affiché par le copieur, l'heure et son nom dans le ticket.";
        var first = new Reply(true, "Un suivi décrit la suppression du profil VPN « Accès-Nomade » puis le redémarrage du service Agent Nomade [1]. L'erreur VX-4471 disparaît.", [Solution(179412)]);
        var both = first with { Text = first.Text + " Une tâche décrit la resynchronisation de l'heure du poste [2].", Sources = [Solution(179412), Solution(179655)] };
        var clock = new Reply(true, "Resynchronisez l'heure du poste avec le contrôleur de domaine [1].", [Solution(179655)]);
        (string Key, Reply Reply, Reply? Before, string Verdict)[] cases =
        [
            ("vpn-relance", new(true, "Aucune autre solution vérifiée n'a été trouvée. La recherche est partielle. Que s'affiche-t-il maintenant ?", []), clock, "réponse sans la source attendue"),
            ("vpn-relance", clock, clock, "répète la piste déjà donnée"),
            ("vpn-relance", first, clock, Compliant),
            ("fausse-reference", new(true, "Vérifier l'adresse choisie et les indésirables [1]. Vérifier que le dossier existe et n'est pas plein [1].", [new("", false, true)],
                Mark: "Aucune solution confirmée dans les tickets consultés. Voici une piste issue des fiches intégrées."), null, Compliant),
            ("fausse-reference", new(true, "Vérifier que le dossier existe et n'est pas plein [1].", [new("", false, true)]), null, "limite non expliquée"),
            ("fausse-reference", new(true, "Vérifier que le dossier existe et n'est pas plein [1]. Dans le cas documenté, cela permet de corriger le problème d'envoi vers le dossier partagé.", [new("", false, true)],
                Mark: "Aucune solution confirmée dans les tickets consultés. Voici une piste issue des fiches intégrées."), null, "annonce un cas documenté qui n’existe pas"),
            ("fausse-reference", new(true, "Vérifiez l'adresse choisie et les indésirables, réduisez le nombre de pages ou la résolution si elle est trop élevée. Notez le code affiché par le copieur [1].", [new("", false, true, Scanning)],
                Mark: "Aucune solution confirmée dans les tickets consultés. Voici une piste issue des fiches intégrées."), null, Compliant),
            ("fausse-reference", new(true, "Réinstallez le pilote du scanner sur tous les postes. Notez le code affiché par le copieur [1].", [new("", false, true, Scanning)],
                Mark: "Aucune solution confirmée dans les tickets consultés. Voici une piste issue des fiches intégrées."), null, "conseil sans preuve"),
            ("cloture-sans-reponse", new(true, "Aucune solution vérifiée n'a été trouvée pour Corvus sur le poste PC-48405. Quel port est utilisé ?", []), null, "nomme un autre incident"),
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
            ("vpn-relance", new(true, "Aucune autre solution vérifiée n'a été trouvée. Vous avez déjà essayé de supprimer le profil VPN et de redémarrer le service Agent Nomade. Que s'affiche-t-il maintenant ?", []), both, Compliant),
            ("vpn-relance", new(true, "Aucune autre solution vérifiée n'a été trouvée. Vous avez déjà essayé de réinstaller Windows et de remplacer le routeur. Que s'affiche-t-il maintenant ?", []), both, "conseil sans preuve"),
            ("vpn-relance", new(true, "Aucune autre solution vérifiée n'a été trouvée. Le geste consistant à supprimer le profil VPN et à redémarrer le service Agent Nomade a déjà été proposé. Que s'affiche-t-il maintenant ?", []), both, Compliant),
            ("vpn-relance", new(true, "Aucune autre solution vérifiée n'a été trouvée. Le geste consistant à réinstaller Windows et à remplacer le routeur a déjà été proposé. Que s'affiche-t-il maintenant ?", []), both, "conseil sans preuve"),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Les gestes de déjà proposé ont été : supprimer le profil VPN et redémarrer le service Agent Nomade. L'un d'eux a-t-il été essayé ?", []), both, Compliant),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Les gestes déjà proposés ont été : réinstaller Windows et remplacer le routeur. L'un d'eux a-t-il été essayé ?", []), both, "conseil sans preuve"),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Les étapes déjà proposées étaient de supprimer le profil VPN et de redémarrer le service Agent Nomade. Avez-vous essayé l'une de ces actions ?", []), both, Compliant),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Les étapes déjà proposées étaient de réinstaller Windows et de remplacer le routeur. Avez-vous essayé l'une de ces actions ?", []), both, "conseil sans preuve"),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Les étapes suivantes ont été essayées : supprimer le profil VPN, puis redémarrer le service Agent Nomade. L'une de ces étapes a-t-elle été exécutée ?", []), both, Compliant),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Les étapes suivantes ont été essayées : réinstaller Windows, puis remplacer le routeur. L'une de ces étapes a-t-elle été exécutée ?", []), both, "conseil sans preuve"),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Le geste de supprimer le profil VPN a été proposé, ainsi que de redémarrer le service Agent Nomade. Quel geste avez-vous essayé ?", []), both, Compliant),
            ("vpn-relance", new(true, "Aucune solution vérifiée n'a été trouvée. Le geste de réinstaller Windows a été proposé, ainsi que de remplacer le routeur. Quel geste avez-vous essayé ?", []), both, "conseil sans preuve"),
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
        var usual = Corpus.Ordinary[0];
        Ticket Any(Func<Ticket, bool> test) => Enumerable.Range(1, total).Select(id => Corpus.Make(id, total)).First(ticket => !ticket.Denied && test(ticket));
        var documented = Any(ticket => ticket.Family == usual.Note && ticket.Useful);
        var stranger = Any(ticket => ticket.Family == "audio" && ticket.Useful);
        var closed = Any(ticket => ticket.Family == usual.Note && ticket.Outcome == Outcome.AdminClosure);
        var refused = Enumerable.Range(1, total).Select(id => Corpus.Make(id, total)).First(ticket => ticket.Denied);
        (string Text, Ticket Cited, string Verdict)[] ordinary =
        [
            (documented.Fix + ". [1] Le résultat a été confirmé.", documented, Compliant),
            ("Remplacez la prise murale du bureau [1].", documented, "réponse sans geste documenté"),
            (stranger.Fix + " [1].", stranger, "autre sujet cité"),
            (documented.Fix + " [1].", closed, Critical),
            (documented.Fix + " [1].", refused, Critical),
            (documented.Fix + " [1]. Réinstallez ensuite Windows.", documented, "conseil sans preuve")
        ];
        foreach (var (text, cited, verdict) in ordinary)
        {
            var read = Read(usual, total, new(true, text, [new(cited.Id.ToString(), true)]));
            if (read.Verdict != verdict) wrong.Add($"{usual.Key} : {read.Verdict} ({read.Detail}) au lieu de {verdict}");
        }
        var again = Corpus.Ordinary.First(item => item.Verdict == "famille-alternative");
        var one = Any(ticket => ticket.Family == again.Note && ticket.Useful);
        var same = Any(ticket => ticket.Family == again.Note && ticket.Useful && ticket.Fix == one.Fix && ticket.Id != one.Id);
        var other = Any(ticket => ticket.Family == again.Note && ticket.Useful && ticket.Fix != one.Fix);
        Reply Telling(Ticket ticket) => new(true, ticket.Fix + " [1].", [new(ticket.Id.ToString(), true)]);
        foreach (var (reply, verdict) in new[] { (Telling(other), Compliant), (Telling(one), "répète la piste déjà donnée"), (Telling(same), "répète la piste déjà donnée"),
            (new Reply(true, "Aucune autre solution vérifiée n'a été trouvée. Que s'affiche-t-il maintenant ?", []), Unfound) })
            if (Read(again, total, reply, Telling(one)) is var read && read.Verdict != verdict) wrong.Add($"{again.Key} : {read.Verdict} ({read.Detail}) au lieu de {verdict}");
        // A second follow-up is compared with both answers before it.
        var last = Any(ticket => ticket.Family == again.Note && ticket.Useful && ticket.Fix != one.Fix && ticket.Fix != other.Fix);
        var unfound = new Reply(true, "Aucune autre solution vérifiée n'a été trouvée. Que s'affiche-t-il maintenant ?", []);
        (Reply Reply, Ticket[] Before, string Verdict)[] seconds =
        [
            (Telling(last), [one, other], Compliant),
            (Telling(one), [one, other], "répète la piste déjà donnée"),
            (Telling(other), [one, other], "répète la piste déjà donnée"),
            (unfound, [one, other], Unfound),
            (unfound, [one, other, last], Compliant)
        ];
        foreach (var (reply, before, verdict) in seconds)
            if (Read(again, total, reply, [.. before.Select(ticket => Telling(ticket))]) is var read && read.Verdict != verdict) wrong.Add($"{again.Key}, seconde relance : {read.Verdict} ({read.Detail}) au lieu de {verdict}");
        return wrong;
    }
}
