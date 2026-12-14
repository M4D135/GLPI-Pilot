using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Kept tickets tell what was recorded, never what is happening now. A question about the present state says so, with the date of
/// the latest ticket shown: the rule of the KBZA memory for a dated observation.</summary>
internal static class RelaisPresent
{
    private const string Now = @"(?:en ce moment|actuellement|maintenant|aujourd['’]hui|a l['’]heure actuelle|a l['’]instant|a present)";
    private const string State = @"(?:en panne|hors service|en cours|en ligne|ouverte?s?|fermee?s?|resolue?s?|reglee?s?|reparee?s?|retablie?s?|corrigee?s?|terminee?s?|bloquee?s?|coupee?s?|revenue?s?|"
        + @"disponibles?|indisponibles?|accessibles?|inaccessibles?|operationnel(?:le)?s?)";
    private const string Inverted = @"(?:(?:est|sont|marche|marchent|fonctionne|fonctionnent|reste|restent)-(?:t-)?(?:il|elle|ils|elles|ce|on))";
    private static readonly Regex Asked = new(@"\b" + Inverted + @"\b(?:\s+\w+){0,2}?\s+" + State + @"\b"
        + @"|\best-ce qu(?:e\s|['’])[^?]*\b(?:toujours|encore)\s+(?:\w+\s+)?" + State + @"\b"
        + @"|\b(?:" + Inverted + @"|est-ce qu(?:e\b|['’])|y a-t-il|quel(?:le)?s?)[^?]*\b" + Now + @"\b|\bou en (?:est|sont)\b", RegexOptions.CultureInvariant);

    /// <summary>« Le serveur est-il toujours en panne ? », « Y a-t-il une coupure en ce moment ? », « Où en est le ticket 12 ? »: neither what to do, nor
    /// whether it ever happened.</summary>
    internal static bool Asks(string question) => TicketLibraryResolutionService.RelaisNormalize(question) is var text
        && Asked.IsMatch(text) && !RelaisIncidentIntent.Procedure.IsMatch(text);

    internal static string Notice(string question, RelaisLocalAnswer answer)
    {
        if (!Asks(question)) return "";
        var dates = answer.Similar.Select(ticket => ticket.Date)
            .Concat(answer.Sources.Select(source => source.SolvedAt ?? source.ReadAt))
            .OfType<DateTimeOffset>().ToList();
        return dates.Count == 0 ? "" : "Les tickets disent ce qui a été noté, pas l’état actuel. Le plus récent montré ici remonte au "
            + dates.Max().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + ".";
    }
}
