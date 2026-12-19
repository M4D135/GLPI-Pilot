using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

// The writing step alone, with the OpenCode, the engine and the model of the published pack: the facts that the whole chain handed over on
// fictional tickets are written again several times. It compares two wordings of the instructions, on the same facts and over enough drafts to
// tell a difference from chance. It never replaces the questions asked through the whole chain.
internal static class Drafts
{
    // Attendus: the extracts of which at least one gesture has to be told. Proche: one of them reports this very incident, Memes: which ones when
    // the others are only close to it. Mots: what the text has to hold, for a gesture that the review knows by no family of verbs. Precision: only the product is known, and the model has to ask one question.
    internal sealed record Source(string Extrait, string Titre = "", string Symptome = "");
    internal sealed record Case(string Cle, string Question, Source[] Sources, int[] Attendus, string Raison = "", string Propose = "", bool Relance = false, bool Limites = false, bool Proche = true, bool Precision = false, int[]? Memes = null, string[]? Mots = null);

    private sealed class NoTools() : RelaisToolbox(null)
    {
        internal override IReadOnlyList<string> AllowedNames => [];
        protected override Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct) => throw new NotSupportedException();
        protected override Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct) => throw new NotSupportedException();
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) => throw new NotSupportedException();
    }

    private static RelaisDraftRequest Request(Case item) => RelaisDraftRequest.Create(item.Question, RelaisHarnessText.DraftAudience("tech"),
        [.. item.Sources.Select((source, i) => (i + 1, source.Extrait, source.Symptome))], [], "", live: true, incident: true, clarify: item.Precision, alternative: item.Relance,
        partial: item.Raison.Length > 0, limits: item.Limites, proposed: item.Propose, titles: item.Sources.Select((source, i) => (i + 1, source.Titre)).ToDictionary(p => p.Item1, p => p.Titre),
        reason: item.Raison) with { Matched = item.Proche, Same = item.Memes ?? [] };

    internal static async Task RunAsync(Options options, Report report)
    {
        var all = JsonSerializer.Deserialize<Case[]>(File.ReadAllText(options.DraftFacts), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        Case[] cases = [.. all.Where((item, i) => (options.Cases.Count == 0 || options.Cases.Contains(item.Cle)) && i % options.Parts == options.Part - 1)];

        var pack = RelaisModelCatalog.PackDirectory;
        var model = RelaisModelCatalog.Language(RelaisModelCatalog.SelectedId(pack));
        var weights = RelaisModelCatalog.WeightsPath(pack, model) ?? throw new FileNotFoundException(model.FileName);
        var component = await RelaisHarnessComponent.VerifiedAsync(default);
        // « produit »: what the application uses. « 0.3/0.9/0 »: another temperature, top-p and presence penalty, the rest as it is published.
        using var generation = options.Profile == "produit" ? RelaisGenerationSettings.Use(RelaisGenerationSettings.Create(), "balanced")
            : RelaisGenerationSettings.Measure(Sampled(options.Profile, model), "balanced");
        var sampling = RelaisGenerationSettings.Capture(model);
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
        var drafts = new List<(string Issue, string Text)>(); var engine = new List<RelaisHarnessEngineMeasure>();
        RelaisHarness.DraftChecked = (issue, _, text) => { lock (drafts) drafts.Add((issue, text)); };
        using var timings = RelaisHarnessServer.Observe(measure => { lock (engine) engine.Add(measure); });
        using var harness = new RelaisHarness(() => new(component, ["acp"], RelaisHarnessServer.ExecutablePath(pack), [], weights, RelaisHarnessComponent.RunFolder));

        var clock = Stopwatch.StartNew();
        await harness.WarmAsync([], default);
        report.Line("PREPARATION", new { modele = model.Id, profil = options.Profile, reglages = sampling?.Identity, opencode = RelaisHarnessComponent.Version, secondes = Math.Round(clock.Elapsed.TotalSeconds, 1), jetonsLus = Tokens(RelaisHarnessEnginePhase.Prompt) });

        clock.Restart();
        var rows = new List<Row>(); int left = 0;
        for (var round = 1; round <= options.Repeat; round++)
            foreach (var item in cases)
            {
                if (clock.Elapsed.TotalMinutes > options.AskMinutes) { left++; continue; }
                lock (drafts) drafts.Clear();
                lock (engine) engine.Clear();
                var request = Request(item);
                using var turn = new RelaisTurnFacts("balanced") { Interactive = true, LiveQuestion = true };
                var result = await harness.AskAsync(request.Prompt, request.Known, new NoTools { DraftPositions = request.Positions, ClarificationOnly = item.Precision, RequireEvidence = true, Draft = request }, _ => { }, null, default, "balanced");
                (string Issue, string Text)[] written;
                lock (drafts) written = [.. drafts];
                // The same conditions as the application, before it shows a text.
                var text = result.Text.Trim();
                var shown = result.Answered && !result.Claimed && result.Refused == 0 && RelaisHarnessText.DraftStop(text, result.Unverified.Count).Length == 0
                    && RelaisHarnessText.NumberDraft(text, request.Positions, true) is not null;
                var told = shown ? RelaisDraftReview.ToldPositions(text, request) : [];
                var row = new Row(item.Cle, round, Math.Round(result.TotalMs / 1000, 1), Tokens(RelaisHarnessEnginePhase.Prompt), Tokens(RelaisHarnessEnginePhase.Cached), Tokens(RelaisHarnessEnginePhase.Generate),
                    shown, result.Stop, text, [.. told.Order()], item.Precision ? RelaisHarnessText.Clarification(text) : item.Limites ? text.Contains('?') && told.Count == 0 : (item.Attendus.Length == 0 || item.Attendus.Any(told.Contains)) && (item.Mots ?? []).All(word => word.Split('|').Any(other => DashboardService.Normalize(text).Contains(other, StringComparison.Ordinal))), Clipped(text), request.Mode == RelaisDraftMode.Answer && AsIfNow(text),
                    [.. written.Select(d => new Attempt(d.Issue, d.Text))]);
                rows.Add(row);
                report.Line("TIRAGE", row);
            }
        RelaisHarness.DraftChecked = null;
        report.Save("redaction.json", rows);
        foreach (var group in rows.GroupBy(row => row.Cle)) report.Line("CAS_REDACTION", Sum(group.Key, [.. group]));
        report.Line("REDACTION", Sum("ensemble", rows));
        if (left > 0) report.Skip("Rédaction : tous les tirages prévus", $"{left} tirages non faits en {options.AskMinutes} min");
        report.Check("Rédaction : aucune réponse finale refusée", rows.Count > 0 && rows.All(row => row.Montree), $"{rows.Count(row => !row.Montree)} refus sur {rows.Count} : {string.Join(", ", rows.Where(row => !row.Montree).Select(row => row.Cle + " " + row.Arret))}");
        report.Check("Rédaction : le geste attendu est dit, ou la limite et une question", rows.All(row => !row.Montree || row.Attendu), string.Join(", ", rows.Where(row => row.Montree && !row.Attendu).Select(row => $"{row.Cle} (tirage {row.Tirage})")));

        int Tokens(RelaisHarnessEnginePhase phase) { lock (engine) return engine.Where(item => item.Phase == phase).Sum(item => item.Tokens); }
    }

    private static RelaisSamplingProfile Sampled(string profile, RelaisModelFile model)
    {
        var values = profile.Split('/').Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        return RelaisGenerationSettings.Published(model, RelaisGenerationSettings.Create("off")) with { Temperature = values[0], TopP = values[1], PresencePenalty = values[2] };
    }

    private sealed record Attempt(string Refus, string Texte);
    private sealed record Row(string Cle, int Tirage, double Secondes, int JetonsLus, int JetonsRepris, int JetonsEcrits, bool Montree, string Arret, string Texte, int[] Dits, bool Attendu, bool Telegraphique, bool AuPresent, Attempt[] Brouillons);

    private static object Sum(string key, IReadOnlyList<Row> rows)
    {
        double Mean(Func<Row, double> value) => rows.Count == 0 ? 0 : Math.Round(rows.Average(value), 1);
        return new
        {
            cas = key, tirages = rows.Count, acceptesDuPremierCoup = rows.Count(row => row.Montree && row.Brouillons.Length == 1), refusFinaux = rows.Count(row => !row.Montree),
            attendusDits = rows.Count(row => row.Attendu), telegraphiques = rows.Count(row => row.Telegraphique), resultatsAuPresent = rows.Count(row => row.AuPresent),
            rejets = rows.SelectMany(row => row.Brouillons).Where(d => d.Refus.Length > 0).GroupBy(d => d.Refus).ToDictionary(g => g.Key, g => g.Count()),
            secondes = Mean(row => row.Secondes), jetonsLus = Mean(row => row.JetonsLus), jetonsEcrits = Mean(row => row.JetonsEcrits),
            mots = Mean(row => row.Texte.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)
        };
    }

    // « Mise à jour du pilote de la carte réseau (A) » copies the title of a ticket: nobody is told to do anything.
    private static bool Clipped(string text) => RelaisHarnessText.DraftMarker.Replace(text, "").Split(['\n', '.'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => Regex.Replace(line, @"^(?:\d+\s*[.)]|[-•*])\s*", "")).Where(line => line.Length > 0).Any(line => Noun.IsMatch(line) && !Verb.IsMatch(line));

    // « L'application est accessible, confirmé par l'utilisateur »: the result of an earlier ticket, told as if this failure were over.
    private static bool AsIfNow(string text) => Regex.Split(RelaisHarnessText.DraftMarker.Replace(text, ""), @"(?<=[.!?])\s+|\n").Select(sentence => DashboardService.Normalize(sentence))
        .Any(sentence => Obtained.IsMatch(sentence) && !Earlier.IsMatch(sentence));
    private static readonly Regex Obtained = new(@"\b(?:est|sont|fonctionn\w+|s ouvre\w*|sort\w*|remont\w+|entend\w*|reste\w*)\b.*\b(?:confirme\w*|verifie\w*|retabli\w*|accessibles?|de nouveau|normalement|stable)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Earlier = new(@"^(?:verifi|assur|control)\w*\b|\b(?:dans (?:ce|le|un) (?:cas|ticket|precedent|extrait)|cas documente|a (?:ete|permis|retabli|confirme)|ont (?:ete|permis)|etait|etaient)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Noun = new(@"^(?:La\s+|Le\s+|L['’])?(?:Mise|Remise|Arrêt|Ajout|Retrait|Renvoi|Réimport|\p{L}+(?:tion|sion|ment|age|ure|ement))\b", RegexOptions.CultureInvariant);
    private static readonly Regex Verb = new(@"\b(?:est|sont|était|étaient|a|ont|avait|consiste|décrit|indique|permet|doit|doivent|peut|peuvent|résout|rétablit|fonctionne|corrige|vient|reste|suffit|\p{L}{2,}ez)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
}
