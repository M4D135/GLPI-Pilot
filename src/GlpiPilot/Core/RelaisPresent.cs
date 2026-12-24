using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Kept tickets tell what was recorded, never what is happening now. A question about the present state says so, with the date of
/// the latest known ticket when available.</summary>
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

    internal static RelaisLocalAnswer ForDisplay(string question, RelaisLocalAnswer answer, string before)
    {
        var notice = string.Join(' ', new[] { before, answer.Notice, Notice(question, answer) }.Where(part => part.Length > 0));
        // The card falls back to ReadAt. Keep it for the notice above, never as the date of an undated ticket.
        if (answer.Sources.Any(s => s.SolvedAt is null && s.ReadAt is not null))
            answer = answer with { Sources = answer.Sources.Select(s => s.SolvedAt is null ? s with { ReadAt = null } : s).ToList() };
        return notice.Length > 0 ? answer with { Notice = notice } : answer;
    }

    internal static string Notice(string question, RelaisLocalAnswer answer)
    {
        // A ticket told in a few lines was just read, and says itself how old it is.
        if (!Asks(question) || answer.Talk.Length > 0) return "";
        if (answer.Sources.Count == 0 && answer.Similar is [] or [{ Date: null }]) return "";
        const string warning = "Les tickets disent ce qui a été noté, pas l’état actuel. ";
        static string Date(DateTimeOffset date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var dates = answer.Similar.Select(ticket => ticket.Date).Concat(answer.Sources.Select(source => source.SolvedAt)).ToList();
        if (dates.Max() is { } latest)
            return warning + (dates.Contains(null) ? "La dernière date de ticket connue est le " : "Le plus récent montré ici remonte au ")
                + Date(latest) + ".";
        var read = answer.Sources.Max(source => source.ReadAt);
        return warning + (dates.Count == 1 ? "Date du ticket inconnue" : "Dates des tickets inconnues")
            + (read is { } observed ? " (relevé du " + Date(observed) + ")." : ".");
    }
}
