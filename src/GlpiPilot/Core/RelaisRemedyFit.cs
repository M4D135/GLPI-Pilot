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
    internal RelaisRemedyFit(string question)
    {
        _question = DashboardService.Normalize(question);
        _targets = RelaisMessage.SearchTerms(question).Where(t => t.Subject || t.Code)
            .Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
    }

    // Unknown or abbreviated actions are left to normal attribution. A distinct
    // physical repair needs an explicit link, e.g. a VPN token or a verified
    // return of the requested service in the same resolution.
    internal bool Conflicts(string action, string? confirmed = null)
    {
        if (_targets.Count == 0 && !Access.IsMatch(_question) && !Printing.IsMatch(_question)) return false;
        var text = DashboardService.Normalize(action);
        var distinct = Devices.Where(d => d.IsMatch(text) && !d.IsMatch(_question)).ToArray();
        if (distinct.Length == 0) return false;
        if (distinct.Length == 1 && distinct[0] == Power && Access.IsMatch(_question) && Factor.IsMatch(text)) return false;
        if (TicketLibraryResolutionService.RelaisContentWords(action).Any(_targets.Contains)) return false;
        return string.IsNullOrWhiteSpace(confirmed) || !TicketLibraryResolutionService.RelaisContentWords(confirmed).Any(_targets.Contains);
    }
}
