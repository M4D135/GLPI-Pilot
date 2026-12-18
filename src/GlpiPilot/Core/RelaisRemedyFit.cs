using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

// A documented change can be genuine and still concern another device.
// Compare the work and its own confirmed result, never the whole timeline.
internal sealed class RelaisRemedyFit
{
    private static Regex Words(string alternatives) => new(@"\b(?:" + alternatives + @")\b", RegexOptions.CultureInvariant);
    private static readonly Regex Access = Words(@"vpn|tunnel\w*|connexions?|connecter|authentifi\w*|identifiants?|mot de passe|acces distant");
    private static readonly Regex Factor = Words(@"jetons?|tokens?|mfa|2fa|otp|authentificateurs?|double authentification|cle de securite");
    private static readonly Regex Power = Words(@"piles?(?! (?:tcp|reseau|logicielle|ip)\b)|batteries?|accumulateurs?|chargeurs?|bloc d alimentation");
    private static readonly Regex Printing = Words(@"imprimantes?|imprimer|impressions?|spouleurs?|toners?|cartouches? d encre|bourrage\w*");
    private static readonly Regex[] Devices =
    [
        Power, Printing, Words(@"claviers?|souris|touchpads?"), Words(@"moniteurs?|retro[ -]?eclairage|dalles?"),
        Words(@"casques?|microphones?|haut parleurs?|ecouteurs?"), Words(@"scanners?|numerisation|copieurs?")
    ];

    private readonly string _question;
    private readonly HashSet<string> _targets;
    // A named error is more discriminating than a product and a broad symptom
    // such as "impossible de se connecter". Preserve the original spelling for
    // the native GLPI filter and compare whole words in one ticket at a time.
    private static readonly Regex Diagnostic = new(
        @"\b(?:erreurs?|d[ée]fauts?|[ée]checs?)\s*(?:[:=-]\s*)?(?:(?:de\s+(?:(?:la|le)\s+|l['’])?|d['’]|du\s+)(?:non[ -]?)?(?<name>[\p{L}\d]{3,48})|(?:non[ -]?)?(?<name>conformit[ée]|certificats?|compliance|chiffrement|licences?|[a-z]{0,16}\d[a-z\d]{1,23}))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Compliance = Words(@"(?:non ?)?conform(?:ites?|es?)|(?:non ?)?complian(?:ce|t)");
    private readonly string _diagnostic;
    internal string DiagnosticTerm { get; }
    internal RelaisRemedyFit(string question)
    {
        _question = DashboardService.Normalize(question);
        _targets = RelaisMessage.SearchTerms(question).Where(t => t.Subject || t.Code)
            .Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        DiagnosticTerm = Diagnostic.Matches(question).Select(m => m.Groups["name"].Value)
            .FirstOrDefault(name => DashboardService.Normalize(name) is not ("connexion" or "connection" or "acces"
                or "type" or "code" or "mon" or "son" or "mes" or "ses" or "notre" or "votre" or "leur" or "cette" or "cet"
                or "lors" or "sur" or "apres" or "pour" or "avec" or "dans" or "depuis" or "service" or "serveur"
                or "application" or "logiciel" or "fonctionnement" or "demarrage" or "non" or "mise" or "mot" or "prise"
                or "reseau" or "chargement" or "session" or "client" or "site" or "compte" or "poste")) ?? "";
        _diagnostic = DashboardService.Normalize(DiagnosticTerm);
    }

    internal bool MatchesDiagnostic(params string?[] fields)
    {
        if (_diagnostic.Length == 0) return true;
        var compliance = Compliance.IsMatch(_diagnostic);
        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field)) continue;
            var value = DashboardService.Normalize(field);
            if (compliance ? Compliance.IsMatch(value) : value.Split(' ').Any(word => word == _diagnostic ||
                _diagnostic.Length >= 5 && _diagnostic.All(char.IsLetter) && (word == _diagnostic + "s" || _diagnostic == word + "s")))
                return true;
        }
        return false;
    }

    // Unknown or abbreviated actions are left to normal attribution. A distinct
    // physical repair needs an explicit link, e.g. a VPN token or a verified
    // return of the requested service in the same resolution.
    internal bool Conflicts(string action, string? confirmed = null)
    {
        // A GLPI « Solution » field can record an unsuccessful attempt. It can
        // still be read when the user explicitly asks about that ticket.
        if (RelaisHistoryProof.ReportsFailure(action) || confirmed != null && RelaisHistoryProof.ReportsFailure(confirmed))
            return true;
        if (_targets.Count == 0 && !Access.IsMatch(_question) && !Printing.IsMatch(_question)) return false;
        var text = DashboardService.Normalize(action);
        var distinct = Devices.Where(d => d.IsMatch(text) && !d.IsMatch(_question)).ToArray();
        if (distinct.Length == 0) return false;
        // Mentioning the requested product in an unrelated sentence (a heading,
        // a signature, another symptom) cannot turn a physical repair into a fix.
        bool NamesSubject(string part) => TicketLibraryResolutionService.RelaisContentWords(part).Any(_targets.Contains);
        var seenDevice = false;
        foreach (var sentence in RelaisHistoryProof.Sentences(action))
        {
            var normalized = DashboardService.Normalize(sentence);
            if (distinct.Any(d => d.IsMatch(normalized)))
            {
                seenDevice = true;
                if (distinct.Length == 1 && distinct[0] == Power && Access.IsMatch(_question) && Factor.IsMatch(normalized)) return false;
                if (NamesSubject(sentence)) return false;
            }
            else if (seenDevice && NamesSubject(sentence) && RelaisHistoryProof.Restored(sentence)) return false;
        }
        return string.IsNullOrWhiteSpace(confirmed) ||
            !RelaisHistoryProof.Sentences(confirmed).Any(s => NamesSubject(s) && RelaisHistoryProof.Restored(s));
    }
}
