using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace GlpiPilot.Core;

/// <summary>Reads a trial journal back: what does not hold, the step where an answer judged wrong was lost, a report that carries no text,
/// a private page, and the same questions to replay. A journal written by another version must stay readable: nothing missing throws.</summary>
internal static partial class RelaisJournalReview
{
    internal const string JournalFormat = "glpi-aipilot-journal/1", ReportFormat = "glpi-aipilot-journal-rapport/1";
    private const string Wrong = "erreur", Doubtful = "attention";
    internal const int SlowMs = 30_000;
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    // Accents stay readable in the page; what the browser could run does not.
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>Something that does not hold. A ticket is written #12345 in the detail, so that the report can replace it.</summary>
    internal sealed record Finding(string Code, string Gravity, string Detail);
    /// <summary>One question read back. Place names the step where an answer judged wrong was lost; Shown holds the numbers of its tickets.</summary>
    internal sealed record Entry(int Number, JsonObject Question, JsonObject? Verdict, IReadOnlyList<Finding> Findings, string Place, IReadOnlyList<string> Shown);
    internal sealed record Review(JsonObject Header, JsonObject? End, IReadOnlyList<Entry> Entries, int Unreadable);

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["ticket-hors-recherche"] = "Ticket montré sans avoir été cherché", ["ticket-refuse-montre"] = "Ticket refusé par le modèle, mais montré",
        ["numero-inconnu"] = "Numéro de ticket que rien ne lui a donné", ["dossier-ignore"] = "Dossier demandé et trouvé, absent de la réponse", ["dossier-absent"] = "Ticket nommé, absent de la bibliothèque du poste",
        ["citation-infidele"] = "Citation absente de sa source", ["texte-sans-source"] = "Texte rédigé sans aucune source", ["question-en-erreur"] = "Question en échec",
        ["accepte-non-montre"] = "Ticket accepté, mais pas montré", ["avis-contradictoire"] = "Avis opposés sur le même ticket", ["hesitation"] = "Décision prise de justesse",
        ["non-verifie"] = "Valeur absente des sources, déjà signalée", ["recherche-eloignee"] = "Mots cherchés étrangers à la question",
        ["composant-absent"] = "Composant absent ou remplacé", ["lent"] = "Réponse lente", ["rien-montre"] = "Bon candidat, mais rien de montré",
        ["instable"] = "Même question, autres tickets", ["etapes-omises"] = "Journal incomplet pour cette question"
    };
    private static readonly Dictionary<string, string> Places = new(StringComparer.Ordinal)
    {
        ["bibliotheque"] = "Ticket absent de la bibliothèque du poste", ["recherche"] = "Jamais trouvé par la recherche", ["lecture-des-resultats"] = "Trouvé, jamais comparé aux autres",
        ["classement"] = "Comparé, mais classé trop loin", ["avis-du-modele"] = "Lu, puis refusé par le modèle", ["affichage"] = "Accepté, mais pas montré", ["reponse"] = "Bon ticket ou texte présent, réponse à revoir"
    };
    internal static string Label(string code) => Labels.GetValueOrDefault(code, code);

    internal static Review Read(IEnumerable<string> lines)
    {
        JsonObject? header = null, end = null; var unreadable = 0;
        var asked = new List<JsonObject>(); var verdicts = new Dictionary<int, JsonObject>();
        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            JsonObject? line; string type;
            try
            {
                line = JsonNode.Parse(raw) as JsonObject;
                // JsonNode decodes escaped surrogate pairs only when a string is read.
                if (raw.Contains(@"\uD", StringComparison.OrdinalIgnoreCase)) CheckStrings(line);
                type = Text(line, "type");
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException) { (line, type) = (null, ""); }
            if (header is null)
            {
                if (type != "debut" || Text(line, "format") != JournalFormat) throw new InvalidDataException("Ce fichier n’est pas un journal de l’assistant.");
                header = line;
            }
            else if (type == "question") asked.Add(line!);
            else if (type == "avis" && line!["n"] is JsonValue value && value.TryGetValue(out int number) && number > 0
                && Text(line, "avis") is "bonne" or "incomplete" or "fausse") verdicts[number] = line;
            else if (type == "fin") end = line;
            else unreadable++;
        }
        if (header is null) throw new InvalidDataException("Ce fichier n’est pas un journal de l’assistant.");
        var entries = new List<Entry>();
        foreach (var question in asked)
        {
            entries.Add(Checked(question, verdicts.GetValueOrDefault(Whole(question, "n")), entries));
        }
        return new(header, end, entries, unreadable);
    }

    private static void CheckStrings(JsonNode? node)
    {
        if (node is JsonObject fields) foreach (var field in fields) CheckStrings(field.Value);
        else if (node is JsonArray items) foreach (var item in items) CheckStrings(item);
        else if (node is JsonValue value) value.TryGetValue<string>(out _);
    }

    private static Entry Checked(JsonObject question, JsonObject? verdict, List<Entry> before)
    {
        // What the conversation showed before is known to this question too.
        var conversation = Text(question, "conversation");
        var thread = conversation.Length == 0 ? [] : before.FindAll(entry => Text(entry.Question, "conversation") == conversation);
        var earlier = thread.SelectMany(entry => entry.Shown).ToHashSet(StringComparer.Ordinal);
        var steps = Items(question, "etapes").ToList(); var answer = question["reponse"] as JsonObject;
        var failure = question["erreur"] as JsonObject;
        var completed = answer is not null && failure is null;
        var asked = Text(question, "question"); var mode = Text(answer, "mode"); var kind = Text(Understood(steps), "genre"); var said = Said(answer);
        var wanted = Numbers(asked); var seen = steps.SelectMany(Tickets).ToHashSet(StringComparer.Ordinal); var shown = Shown(answer); var written = Numbers(said);
        var opinions = steps.Where(Decided).Select(step => (Ticket: Id(Text(step, "cle")), Yes: Text(step, "dit") == "oui", Gap: Number(step, "ecart"))).Where(o => o.Ticket.Length > 0).ToList();
        var last = opinions.GroupBy(o => o.Ticket).ToDictionary(group => group.Key, group => group.Last().Yes);
        var findings = new List<Finding>();
        void Find(string code, string gravity, string detail) => findings.Add(new(code, gravity, detail));
        void Named(string code, string gravity, IEnumerable<string> tickets) { var list = tickets.Distinct().ToList(); if (list.Count > 0) Find(code, gravity, string.Join(", ", list.Take(6).Select(id => "#" + id)) + (list.Count > 6 ? " et " + (list.Count - 6) + " de plus" : "")); }

        Named("ticket-hors-recherche", Wrong, shown.Where(id => !seen.Contains(id) && !wanted.Contains(id) && !earlier.Contains(id)));
        Named("ticket-refuse-montre", Wrong, shown.Where(id => last.TryGetValue(id, out var yes) && !yes));
        // A number may come from a text that the model read, or from the passages shown.
        if (written.Count > 0)
        {
            var read = string.Join('\n', steps.Where(step => Text(step, "etape") == "modele").Select(step => Text(step, "texte")).Concat(Pieces(steps).Select(piece => Text(piece, "texte"))).Concat(Items(answer, "sources").Select(Excerpt)));
            Named("numero-inconnu", Wrong, written.Where(id => !wanted.Contains(id) && !seen.Contains(id) && !shown.Contains(id) && !earlier.Contains(id) && !Regex.IsMatch(read, @"(?<!\d)" + id + @"(?!\d)")));
        }
        if (completed && mode is not ("" or "chat" or "describe" or "memory" or "empty" or "changed" or "action")) Named("dossier-ignore", Wrong, wanted.Where(id => seen.Contains(id) && !shown.Contains(id) && !written.Contains(id)));
        Named("dossier-absent", Doubtful, steps.Where(step => Text(step, "etape") == "dossier").SelectMany(Absent));
        var unfaithful = Unfaithful(answer, steps);
        if (unfaithful > 0) Find("citation-infidele", Wrong, Counted(unfaithful, "citation", "citations"));
        if (mode == "written" && !Items(answer, "sources").Any() && !Items(answer, "points").Any(Referenced) && string.IsNullOrWhiteSpace(Text(answer, "mark"))) Find("texte-sans-source", Wrong, "");
        // Older journals only carry the stop message.
        var stopped = failure?["arret"] is JsonValue flag && flag.TryGetValue(out bool stop) ? stop : Text(failure, "message") == "Question arrêtée.";
        if (Text(failure, "type") is { Length: > 0 } error && !stopped) Find("question-en-erreur", Wrong, error);

        if (completed && shown.Count < 5) Named("accepte-non-montre", Doubtful, last.Where(pair => pair.Value && !shown.Contains(pair.Key)).Select(pair => pair.Key));
        Named("avis-contradictoire", Doubtful, opinions.GroupBy(o => o.Ticket).Where(group => group.Select(o => o.Yes).Distinct().Count() > 1).Select(group => group.Key));
        if (opinions.Count(o => o.Gap is { } gap && Math.Abs(gap) < RelaisGenerationSettings.Doubt) is > 0 and var close) Find("hesitation", Doubtful, Counted(close, "avis", "avis"));
        if (Strings(answer, "unverified").Count(value => !string.IsNullOrWhiteSpace(value)) is > 0 and var doubtful) Find("non-verifie", Doubtful, Counted(doubtful, "valeur", "valeurs"));
        if (kind == "recherche")
        {
            var searches = steps.Where(step => Text(step, "etape") == "recherche").Select(Words).Where(words => !string.IsNullOrWhiteSpace(words));
            var searched = Roots(string.Join(' ', searches.DefaultIfEmpty(Words(Understood(steps)!))));
            var told = Roots(asked + " " + Text(thread.LastOrDefault()?.Question, "question"));
            if (searched.Count > 0 && told.Count > 0 && !searched.Any(word => told.Any(other => word.StartsWith(other, StringComparison.Ordinal) || other.StartsWith(word, StringComparison.Ordinal)))) Find("recherche-eloignee", Doubtful, "");
        }
        if (answer?["components"] is JsonObject components)
            foreach (var (name, component) in components) if (Text(component, "state").ToLowerInvariant() is "fallback" or "unavailable") Find("composant-absent", Doubtful, name);
        if (Number(question, "ms") is > SlowMs and var ms) Find("lent", Doubtful, (ms / 1000).ToString("0.0", French) + " s");
        var best = Best(steps);
        if (completed && kind is "recherche" or "suite" or RelaisIncidentIntent.Incident && mode is not ("" or "chat" or "describe" or "memory" or "changed" or "action") && shown.Count == 0 && best >= 0
            && !written.Overlaps(steps.Where(step => Text(step, "etape") == "classement").SelectMany(Tickets))) Find("rien-montre", Doubtful, "note " + best.Value.ToString("0.0", French));
        if (kind != "suite" && answer is not null && before.Find(entry => entry.Question["reponse"] is JsonObject && Text(Understood(Items(entry.Question, "etapes")), "genre") != "suite" && Text(entry.Question, "source") == Text(question, "source")
            && Plain(Text(entry.Question, "question")) == Plain(asked)) is { } twin && !twin.Shown.ToHashSet().SetEquals(shown)) Find("instable", Doubtful, "comme la question " + twin.Number);
        if (Whole(question, "omises") is > 0 and var omitted) Find("etapes-omises", Doubtful, Counted(omitted, "étape", "étapes"));
        return new(Whole(question, "n"), question, verdict, findings, Place(verdict, steps, shown, last, said), shown);
    }

    // Where the awaited ticket was lost. Without one, only what reached the answer can be told.
    private static string Place(JsonObject? verdict, List<JsonObject> steps, List<string> shown, Dictionary<string, bool> last, string said)
    {
        if (Text(verdict, "avis") is not ("fausse" or "incomplete")) return "";
        var awaited = Text(verdict, "attendu");
        if (awaited.Length == 0) return shown.Count > 0 || said.Length > 0 && Step(steps, "ecriture") is not null ? "reponse" : shown.Count == 0 && Step(steps, "recherche") is null && Step(steps, "glpi-recherche") is null ? "reponse" : "recherche";
        if (verdict!["connu"] is JsonValue known && known.TryGetValue(out bool kept) && !kept) return "bibliotheque";
        if (shown.Contains(awaited)) return "reponse";
        if (last.TryGetValue(awaited, out var yes)) return yes ? "affichage" : "avis-du-modele";
        if (steps.Where(step => Text(step, "etape") == "classement").SelectMany(Tickets).Contains(awaited)) return "classement";
        return steps.SelectMany(Tickets).Contains(awaited) ? "lecture-des-resultats" : "recherche";
    }

    // A quote cut by an ellipsis is checked piece by piece, in the excerpt shown or in what the model read of the same ticket.
    private static int Unfaithful(JsonObject? answer, List<JsonObject> steps)
    {
        var texts = Items(answer, "sources").Select(source => (Key: Text(source, "key"), Text: Excerpt(source))).Concat(Pieces(steps).Select(piece => (Key: Text(piece, "cle"), Text: Text(piece, "texte"))))
            .Where(source => source.Key.Length > 0).GroupBy(source => source.Key).ToDictionary(group => group.Key, group => group.Select(source => Blanks().Replace(source.Text, " ")).ToList());
        return Items(answer, "points").Count(point => point["sheet"] is not JsonObject && point["document"] is not JsonObject && point["conversation"] is not JsonObject && texts.TryGetValue(Text(point, "sourceKey"), out var passages)
            && Cuts().Split(Blanks().Replace(Text(point, "quote"), " ")).Select(piece => piece.Trim()).Any(piece => piece.Length >= 8 && !passages.Any(text => text.Contains(piece, StringComparison.OrdinalIgnoreCase))));
    }

    private static string Code(string value, params string[] allowed) => value.Length == 0 || allowed.Contains(value, StringComparer.Ordinal) ? value : "autre";
    private static string Source(Entry entry) => Code(Text(entry.Question, "source"), "cache", "live");
    private static string Date(string value) => value.Length == 0 || DateTimeOffset.TryParseExact(value,
        ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _) ? value : "autre";
    private static readonly string[] Models = ["aucun modèle installé", .. RelaisModelCatalog.ChatIds.Concat([
        RelaisModelCatalog.DefaultId, RelaisModelCatalog.FastId, RelaisModelCatalog.PortableId, RelaisModelCatalog.BalancedId,
        RelaisModelCatalog.ExpertId, RelaisModelCatalog.BonsaiId]).Select(id => RelaisModelCatalog.Language(id).Name)];

    /// <summary>What may leave the workstation: figures, findings and steps, with an alias for each ticket. The texts are added only when asked for.</summary>
    internal static JsonObject Report(Review review, bool texts)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        string Alias(string id) { if (id.Length == 0) return ""; if (!aliases.TryGetValue(id, out var alias)) aliases[id] = alias = "T" + (aliases.Count + 1); return alias; }
        string Detail(Finding finding) => finding.Code is "question-en-erreur" or "composant-absent" ? "" : Marked().Replace(finding.Detail, match => Alias(match.Groups[1].Value));
        var rows = new JsonArray();
        foreach (var entry in review.Entries)
        {
            var steps = Items(entry.Question, "etapes").ToList(); var answer = entry.Question["reponse"] as JsonObject;
            var last = steps.Where(Decided).GroupBy(step => Text(step, "cle")).Select(group => Text(group.Last(), "dit")).ToList();
            var row = new JsonObject
            {
                ["n"] = entry.Number, ["source"] = Source(entry), ["genre"] = Code(Text(Understood(steps), "genre"), "conversation", "recherche", "suite", "vague", "incident"),
                ["mode"] = Code(Text(answer, "mode"), "chat", "describe", "memory", "empty", "changed", "action", "written", "sources", "incidents", "advice", "clarify", "undocumented"),
                ["mots"] = Text(entry.Question, "question").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length,
                ["dureeS"] = Seconds(entry), ["etapes"] = Spent(entry.Question, steps), ["vus"] = steps.SelectMany(Tickets).Distinct().Count(), ["meilleureNote"] = Best(steps) is { } best ? Math.Round(best, 2) : null,
                ["avisOui"] = last.Count(said => said == "oui"), ["avisNon"] = last.Count(said => said == "non"), ["montres"] = new JsonArray([.. entry.Shown.Select(id => (JsonNode)Alias(id))]),
                ["attendu"] = Alias(Text(entry.Verdict, "attendu")), ["avis"] = Code(Text(entry.Verdict, "avis"), "bonne", "incomplete", "fausse"), ["perdu"] = entry.Place,
                ["constats"] = new JsonArray([.. entry.Findings.Select(finding => (JsonNode)new JsonObject { ["code"] = finding.Code, ["gravite"] = finding.Gravity, ["detail"] = Detail(finding) })])
            };
            if (texts) { row["question"] = RelaisBench.Mask(Text(entry.Question, "question")); row["reponse"] = RelaisBench.Mask(Said(answer)); row["commentaire"] = RelaisBench.Mask(Text(entry.Verdict, "commentaire")); }
            rows.Add(row);
        }
        int Judged(string verdict) => review.Entries.Count(entry => Text(entry.Verdict, "avis") == verdict);
        int With(string gravity) => review.Entries.Count(entry => entry.Findings.Any(finding => finding.Gravity == gravity));
        JsonObject Tally(IEnumerable<string> names) => new(names.GroupBy(name => name).OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal).Select(group => KeyValuePair.Create(group.Key, (JsonNode?)group.Count())));
        var times = review.Entries.Select(Seconds).Order().ToArray();
        double At(double share) => times.Length == 0 ? 0 : times[Math.Clamp((int)Math.Ceiling(share * times.Length) - 1, 0, times.Length - 1)];
        var version = Text(review.Header, "application"); var commit = Text(review.Header, "commit");
        return new()
        {
            ["format"] = ReportFormat, ["application"] = Regex.IsMatch(version, @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ? version : "autre",
            ["commit"] = commit.Length == 0 || commit.Length == 40 && commit.All(char.IsAsciiHexDigit) ? commit : "autre", ["modele"] = Code(Text(review.Header, "modele"), Models),
            ["source"] = new JsonArray([.. review.Entries.Select(Source).Distinct().Select(source => (JsonNode)source)]),
            ["raisonnement"] = new JsonArray([.. review.Entries.Select(entry => Code(Text(entry.Question["reglages"], "reasoning"), "balanced", "fast", "deep")).Where(level => level.Length > 0).Distinct().Select(level => (JsonNode)level)]),
            ["debut"] = Date(Text(review.Header, "debut")), ["fin"] = Date(Text(review.End, "fin")), ["complet"] = review.End is not null, ["lignesIllisibles"] = review.Unreadable, ["textesInclus"] = texts,
            ["totaux"] = new JsonObject
            {
                ["questions"] = review.Entries.Count, ["jugees"] = review.Entries.Count(entry => Text(entry.Verdict, "avis").Length > 0), ["bonnes"] = Judged("bonne"), ["incompletes"] = Judged("incomplete"), ["fausses"] = Judged("fausse"),
                ["erreurs"] = With(Wrong), ["attentions"] = With(Doubtful), ["dureeMedianeS"] = At(.5), ["dureeP90S"] = At(.9), ["dureeMaxS"] = At(1), ["ticketsMontres"] = review.Entries.Sum(entry => entry.Shown.Count),
                ["parConstat"] = Tally(review.Entries.SelectMany(entry => entry.Findings.Select(finding => finding.Code).Distinct())), ["parEtape"] = Tally(review.Entries.Select(entry => entry.Place).Where(place => place.Length > 0))
            },
            ["questions"] = rows
        };
    }

    internal static string Markdown(JsonObject report)
    {
        static string Cell(object? value) => (value?.ToString() ?? "").Replace("|", "/").Replace("\r", " ").Replace("\n", " ");
        var totals = (JsonObject)report["totaux"]!; var text = new StringBuilder("# Journal d’essai de l’assistant\n\n");
        text.Append("Application ").Append(Cell(report["application"])).Append(", modèle ").Append(Cell(report["modele"])).Append(report["complet"]!.GetValue<bool>() ? ".\n" : ". Le journal s’arrête sans ligne de fin.\n")
            .Append("\n| Questions | Jugées | Bonnes | Incomplètes | Fausses | Avec erreur | À vérifier | Durée médiane | Durée P90 | Durée max |\n| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |\n")
            .Append($"| {totals["questions"]} | {totals["jugees"]} | {totals["bonnes"]} | {totals["incompletes"]} | {totals["fausses"]} | {totals["erreurs"]} | {totals["attentions"]} | {totals["dureeMedianeS"]} s | {totals["dureeP90S"]} s | {totals["dureeMaxS"]} s |\n");
        void Table(string title, string name, Dictionary<string, string> labels)
        {
            if (totals[name] is not JsonObject { Count: > 0 } counts) return;
            text.Append("\n## ").Append(title).Append("\n\n| Code | Sens | Questions |\n| --- | --- | ---: |\n");
            foreach (var (code, count) in counts) text.Append($"| `{Cell(code)}` | {labels.GetValueOrDefault(code, "")} | {count} |\n");
        }
        Table("Où les réponses ont été perdues", "parEtape", Places); Table("Constats", "parConstat", Labels);
        text.Append("\n## Questions\n\n| N° | Durée | Compris | Mode | Vus | Montrés | Attendu | Avis | Perdu | Constats |\n| ---: | ---: | --- | --- | ---: | --- | --- | --- | --- | --- |\n");
        foreach (var row in Items(report, "questions"))
            text.Append($"| {row["n"]} | {row["dureeS"]} s | {Cell(row["genre"])} | {Cell(row["mode"])} | {row["vus"]} | {string.Join(" ", Strings(row, "montres"))} | {Cell(row["attendu"])} | {Cell(row["avis"])} | {Cell(row["perdu"])} | ")
                .Append(string.Join(" ; ", Items(row, "constats").Select(finding => Cell(finding["code"]) + (Text(finding, "detail") is { Length: > 0 } detail ? " (" + Cell(detail) + ")" : "")))).Append(" |\n");
        return text.ToString();
    }

    /// <summary>The whole trial, question by question, for the person who recorded it. It stays on the workstation: it holds texts of GLPI.</summary>
    internal static string Html(Review review)
    {
        static string E(string? text) => Encoder.Encode(text ?? "");
        static string Few(string? text, int length) => E(text is { Length: > 0 } && text.Length > length ? text[..length] + "…" : text);
        var totals = (JsonObject)Report(review, texts: false)["totaux"]!; var page = new StringBuilder();
        page.Append("""
            <!doctype html><html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Journal d’essai de l’assistant</title><style>
            :root{color-scheme:light dark;--line:#8884;--soft:#8881;--bad:#c0392b;--warn:#b9770e}body{font:15px/1.5 system-ui,sans-serif;max-width:1050px;margin:24px auto;padding:0 16px}
            h1{font-size:22px}h3{font-size:13px;margin:14px 0 4px;opacity:.75}details{border:1px solid var(--line);border-radius:10px;padding:10px 14px;margin:10px 0}summary{cursor:pointer;font-weight:600}
            table{border-collapse:collapse;width:100%;font-size:13px}td,th{border-bottom:1px solid var(--line);padding:4px 8px;text-align:left;vertical-align:top}pre{white-space:pre-wrap;background:var(--soft);padding:8px 10px;border-radius:8px;margin:4px 0;font:inherit;font-size:14px}
            .erreur{color:var(--bad);font-weight:600}.attention{color:var(--warn)}.note{opacity:.7;font-size:13px}</style></head><body>
            """);
        page.Append("<h1>Journal d’essai").Append(Text(review.Header, "nom") is { Length: > 0 } name ? " · " + E(name) : "").Append("</h1><p class=\"note\">Page privée : elle contient des textes de GLPI. Elle reste sur ce poste.</p><p>")
            .Append(E(Text(review.Header, "debut"))).Append(" · ").Append(E(Text(review.Header, "modele"))).Append(" · ").Append(totals["questions"]).Append(" questions, ").Append(totals["jugees"]).Append(" jugées, ").Append(totals["bonnes"]).Append(" bonnes · ")
            .Append(totals["erreurs"]).Append(" avec erreur, ").Append(totals["attentions"]).Append(" à vérifier · durée médiane ").Append(totals["dureeMedianeS"]).Append(" s</p>");
        foreach (var entry in review.Entries)
        {
            var steps = Items(entry.Question, "etapes").ToList(); var answer = entry.Question["reponse"] as JsonObject; var verdict = Text(entry.Verdict, "avis");
            void Part(string title, string html) { if (html.Length > 0) page.Append("<h3>").Append(title).Append("</h3>").Append(html); }
            page.Append("<details").Append(entry.Findings.Any(finding => finding.Gravity == Wrong) || verdict is "fausse" or "incomplete" ? " open" : "").Append("><summary>").Append(entry.Number).Append(" · ").Append(Few(Text(entry.Question, "question"), 140))
                .Append(verdict.Length > 0 ? " · " + E(verdict) : "").Append(" · ").Append(Seconds(entry).ToString("0.0", French)).Append(" s</summary>");
            Part("Contrôles", string.Concat(entry.Findings.Select(finding => "<div class=\"" + E(finding.Gravity) + "\">" + E(Label(finding.Code)) + (finding.Detail.Length > 0 ? " : " + E(finding.Detail) : "") + "</div>"))
                + (entry.Place.Length > 0 ? "<div class=\"erreur\">" + E(Places[entry.Place]) + "</div>" : ""));
            Part("Avis de l’opérateur", entry.Verdict is null ? "" : "<div>" + E(verdict) + (Text(entry.Verdict, "attendu") is { Length: > 0 } awaited ? " · ticket attendu : " + E(awaited) : "") + "</div>" + (Text(entry.Verdict, "commentaire") is { Length: > 0 } comment ? "<pre>" + E(comment) + "</pre>" : ""));
            Part("Demandé", "<pre>" + E(Text(entry.Question, "question")) + "</pre>");
            if (Understood(steps) is { } read) Part("Compris", "<div>" + string.Join(" · ", new[] { Text(read, "genre"), "recherche : " + Text(read, "recherche"), "sujet : " + Text(read, "sujet"), "dossier : " + Id(Text(read, "dossier")) }.Where(told => !told.EndsWith(": ", StringComparison.Ordinal)).Select(E)) + "</div>");
            Part("Cherché", string.Concat(steps.Where(step => Text(step, "etape") == "recherche").Select(step => "<div>" + E(Text(step, "ou")) + " · « " + E(Words(step)) + " » · " + Strings(step, "parMots").Count() + " par les mots, " + Items(step, "parSens").Count() + " par le sens</div>"))
                + string.Concat(steps.Where(step => Text(step, "etape") == "dossier").SelectMany(step => Items(step, "tickets").Select(hit => "#" + Id(Text(hit, "cle")) + " trouvé, « " + Text(hit, "etat") + " » au relevé du " + Text(hit, "releve"))
                    .Concat(Absent(step).Select(id => "#" + id + " absent de la bibliothèque"))).Select(line => "<div>Ticket nommé · " + E(line) + "</div>"))
                + string.Concat(steps.Where(step => Text(step, "etape") == "glpi-recherche").Select(step => "<div>GLPI · " + E(step["demande"]?.ToJsonString(RelaisBench.Compact)) + " · " + E(step["total"]?.ToString()) + " résultats</div>")));
            var judged = steps.Where(Decided).GroupBy(step => Id(Text(step, "cle"))).ToDictionary(group => group.Key, group => group.Last());
            var found = steps.Where(step => Text(step, "etape") == "classement").SelectMany(step => Items(step, "tickets")).Concat(judged.Values).GroupBy(hit => Id(Text(hit, "cle"))).Where(group => group.Key.Length > 0).Take(40).ToList();
            Part("Trouvé", found.Count == 0 ? "" : "<table><tr><th>Ticket</th><th>Titre</th><th>Note</th><th>Avis</th><th>Écart</th><th>Montré</th></tr>" + string.Concat(found.Select(hit => "<tr><td>" + E(hit.Key) + "</td><td>" + E(Text(hit.First(), "titre")) + "</td><td>"
                + E(Number(hit.First(), "score")?.ToString("0.0", French)) + "</td><td>" + E(Text(judged.GetValueOrDefault(hit.Key), "dit")) + "</td><td>" + E(Number(judged.GetValueOrDefault(hit.Key), "ecart")?.ToString("0.0", French)) + "</td><td>" + (entry.Shown.Contains(hit.Key) ? "oui" : "") + "</td></tr>")) + "</table>");
            Part("Lu pour répondre", string.Concat(Pieces(steps).Select(piece => "<pre>" + E(Text(piece, "titre")) + "\n" + Few(Text(piece, "texte"), 300) + "</pre>")));
            Part("Répondu", (Said(answer) is { Length: > 0 } said ? "<pre>" + E(said) + "</pre>" : "") + string.Concat(Items(answer, "sources").Concat(Items(answer, "similar")).Select(item => "<pre>" + E(TicketOf(item)) + " · " + E(Text(item, "title") + Text(item, "label")) + "\n"
                + Few(Excerpt(item) + string.Join('\n', Items(item, "passages").Select(passage => Text(passage, "section") + " : " + Text(passage, "texte"))), 900) + "</pre>")) + (Text(entry.Question["erreur"], "message") is { Length: > 0 } failed ? "<div class=\"erreur\">" + E(failed) + "</div>" : ""));
            Part("Durées", "<div>" + string.Join(" · ", Spent(entry.Question, steps).Select(pair => E(pair.Key) + " " + E(pair.Value?.ToString()) + " s")) + "</div>");
            page.Append("</details>");
        }
        return page.Append("</body></html>").ToString();
    }

    /// <summary>The questions of the trial for the test bench, with the tickets the operator awaits or approved.</summary>
    internal static string Questions(Review review)
    {
        var list = new JsonArray(); var before = "";
        foreach (var entry in review.Entries)
        {
            var text = Text(entry.Question, "question").Trim(); var answer = entry.Question["reponse"] as JsonObject;
            if (text.Length is 0 or > 2000 || answer is null || Text(answer, "mode") == "action") continue;
            var conversation = Text(entry.Question, "conversation"); var verdict = Text(entry.Verdict, "avis"); var awaited = Text(entry.Verdict, "attendu");
            var expected = awaited.Length > 0 ? entry.Place == "bibliotheque" ? [] : [awaited] : verdict == "bonne" ? entry.Shown.Take(20).ToArray() : Array.Empty<string>();
            var question = new JsonObject { ["id"] = "j" + entry.Number.ToString("000", CultureInfo.InvariantCulture), ["question"] = text, ["categorie"] = "journal", ["confidentiel"] = true };
            if (before.Length > 0 && before == conversation && Text(Understood(Items(entry.Question, "etapes")), "genre") == "suite") question["enchaine"] = true;
            if (expected.Length > 0) question["attendu"] = new JsonObject { ["ticketsCites"] = new JsonArray([.. expected.Select(id => (JsonNode)id)]) };
            list.Add(question); before = conversation;
            if (list.Count == RelaisBench.MaxQuestions) break;
        }
        return new JsonObject { ["format"] = RelaisBench.QuestionFormat, ["questions"] = list }.ToJsonString(RelaisBench.Indented);
    }

    // Time spent by step: each note ends what came before it. The measures of the engine fall inside a call to the model.
    private static JsonObject Spent(JsonObject question, List<JsonObject> steps)
    {
        double start = 0, read = 0, search = 0, rerank = 0, judge = 0, write = 0, at = 0;
        foreach (var step in steps)
        {
            if (Text(step, "etape") is "moteur" || Number(step, "ms") is not { } now) continue;
            var spent = Math.Max(0, now - at); at = Math.Max(at, now);
            switch (Text(step, "etape") == "modele" ? Text(step, "consigne") : Text(step, "etape"))
            {
                case "demarrage": start += spent; break;
                case "reclassement" or "classement": rerank += spent; break;
                case "lecture" or "relance": read += spent; break;
                case "avis" or "avis-relu": judge += spent; break;
                case "redaction" or "conseil" or "conversation" or "ecriture": write += spent; break;
                default: search += spent; break;
            }
        }
        static double S(double ms) => Math.Round(ms / 1000, 1);
        return new()
        {
            ["demarrage"] = S(start), ["lecture"] = S(read), ["recherche"] = S(search),
            ["reclassement"] = S(rerank), ["avis"] = S(judge), ["redaction"] = S(write),
            ["autre"] = S(Math.Max(0, (Number(question, "ms") ?? 0) - at))
        };
    }

    private static IEnumerable<string> Tickets(JsonObject step)
    {
        IEnumerable<string> keys = Text(step, "etape") switch
        {
            "avis" => [Text(step, "cle")], "glpi-fiche" => [Text(step, "numero")], "retenus" => Strings(step, "cles"), "choix" => Strings(step, "lus").Concat(Strings(step, "retenus")),
            "recherche" => Strings(step, "parMots").Concat(Items(step, "parSens").Select(hit => Text(hit, "cle"))).Concat(Strings(step, "exacts")), "classement" or "dossier" => Items(step, "tickets").Select(hit => Text(hit, "cle")),
            "pieces" => Items(step, "pieces").Where(piece => Text(piece, "genre") == "ticket").Select(piece => Text(piece, "cle")), "glpi-recherche" => Items(step, "tickets").Select(hit => Text(hit, "numero")), _ => []
        };
        return keys.Select(Id).Where(id => id.Length > 0);
    }
    private static List<string> Shown(JsonObject? answer) => Items(answer, "sources").Concat(Items(answer, "similar")).Select(TicketOf).Where(id => id.Length > 0).Distinct().ToList();
    private static string TicketOf(JsonObject item) => Id((item["ticket"] is JsonObject ticket ? Text(ticket, "id") : Text(item, "ticketId")) is { Length: > 0 } id ? id : Text(item, "key"));
    // The number of a ticket, from its key in the library or from the number GLPI gives.
    private static string Id(string key)
    {
        var at = key.LastIndexOf(":ticket:", StringComparison.Ordinal);
        var id = at < 0 ? key : key[(at + 8)..];
        return id.Length is > 0 and <= 10 && id.All(char.IsAsciiDigit) ? id : "";
    }
    private static IEnumerable<string> Absent(JsonObject step)
    {
        if (step["absents"] is not JsonArray missing) yield break;
        foreach (var value in missing.OfType<JsonValue>())
        {
            var id = value.TryGetValue(out long number) && number > 0 ? number.ToString(CultureInfo.InvariantCulture) : value.TryGetValue(out string? text) ? text : null;
            if (id is { Length: > 0 and <= 10 } && id.All(char.IsAsciiDigit)) yield return id;
        }
    }
    private static bool Decided(JsonObject step) => Text(step, "etape") == "avis" && Text(step, "dit") is "oui" or "non";
    private static bool Referenced(JsonObject point) => !string.IsNullOrWhiteSpace(Text(point, "sourceKey")) || !string.IsNullOrWhiteSpace(Text(point["sheet"], "text"))
        || !string.IsNullOrWhiteSpace(Text(point["document"], "documentId")) || !string.IsNullOrWhiteSpace(Text(point["conversation"], "conversationId"));
    private static HashSet<string> Numbers(string text) => RelaisAttribution.ReferencedIds(TicketPrefix().Replace(text, "ticket ")).ToHashSet(StringComparer.Ordinal);
    private static IEnumerable<JsonObject> Pieces(IEnumerable<JsonObject> steps) => steps.Where(step => Text(step, "etape") == "pieces").SelectMany(step => Items(step, "pieces"));
    private static string Said(JsonObject? answer) => Text(answer, "answer") is { Length: > 0 } live ? live : Text(answer, "message");
    private static string Excerpt(JsonObject source) => Text(source, "excerpt") is { Length: > 0 } excerpt ? excerpt : Text(source, "text");
    private static string Words(JsonObject step) => Strings(step, "mots").ToList() is { Count: > 0 } words ? string.Join(' ', words) : Text(step, "mots");
    private static double? Best(IEnumerable<JsonObject> steps) => steps.Where(step => Text(step, "etape") == "classement").SelectMany(step => Items(step, "tickets")).Max(hit => Number(hit, "score"));
    private static double Seconds(Entry entry) => Math.Round((Number(entry.Question, "ms") ?? 0) / 1000, 1);
    private static string Counted(int count, string one, string many) => count + " " + (count > 1 ? many : one);
    private static JsonObject? Step(IEnumerable<JsonObject> steps, string name) => steps.FirstOrDefault(step => Text(step, "etape") == name);
    // What the words settled first may give way to what the model read: the last one led the answer.
    private static JsonObject? Understood(IEnumerable<JsonObject> steps) => steps.LastOrDefault(step => Text(step, "etape") == "lecture");

    private static string Fold(string text) => new([.. text.Normalize(NormalizationForm.FormD).Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark).Select(char.ToLowerInvariant)]);
    private static string Plain(string text) => Regex.Replace(Fold(text), @"[^\p{L}\p{Nd}]+", " ").Trim();
    private static HashSet<string> Roots(string text) => LongWords().Matches(Fold(text)).Select(match => match.Value[..Math.Min(5, match.Value.Length)]).ToHashSet(StringComparer.Ordinal);

    private static string Text(JsonNode? node, string name) => (node as JsonObject)?[name] is JsonValue value && value.TryGetValue(out string? text) ? text ?? "" : "";
    private static double? Number(JsonNode? node, string name)
    {
        if ((node as JsonObject)?[name] is not JsonValue value) return null;
        if (!value.TryGetValue(out double number) && !double.TryParse(Text(node, name), NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return null;
        return double.IsFinite(number) ? number : null;
    }
    private static int Whole(JsonNode? node, string name) => (node as JsonObject)?[name] is JsonValue value
        && (value.TryGetValue(out int number) || int.TryParse(Text(node, name), NumberStyles.None, CultureInfo.InvariantCulture, out number)) && number >= 0 ? number : 0;
    private static IEnumerable<JsonObject> Items(JsonNode? node, string name) => ((node as JsonObject)?[name] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static IEnumerable<string> Strings(JsonNode? node, string name) => ((node as JsonObject)?[name] as JsonArray)?.OfType<JsonValue>().Select(value => value.TryGetValue(out string? text) ? text ?? "" : "").Where(text => text.Length > 0) ?? [];

    [GeneratedRegex(@"(?:#\s+|\b(?:ticket|dossier|incident|fiche)s?\s+(?:n\s*[°ºo]\s*\.?\s*|num[ée]ro\s+)?(?:#\s*)?)(?=[0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TicketPrefix();
    [GeneratedRegex(@"#([0-9]+)")] private static partial Regex Marked();
    [GeneratedRegex(@"\s+")] private static partial Regex Blanks();
    [GeneratedRegex(@"\[…\]|\[\.\.\.\]|…|\.\.\.")] private static partial Regex Cuts();
    [GeneratedRegex(@"[a-z0-9]{4,}")] private static partial Regex LongWords();
}
