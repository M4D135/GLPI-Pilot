using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record SupportDraft(string Title,string Description);
    private static string AudiencePrompt(string audience) => audience switch
    {
        "user" => "Tu aides une personne qui utilise son poste. Vouvoie-la, parle en français courant. Propose uniquement des gestes à sa portée attestés par une solution. Oriente vers le service informatique si la procédure est réservée à un technicien. N’expose aucun renseignement sur un autre demandeur.",
        "admin" => "Tu assistes l’administrateur du service informatique. Identifie le périmètre, les prérequis, les droits et les preuves disponibles. Distingue une observation d’une hypothèse. N’annonce aucune modification sans reçu du formulaire GLPI.",
        _ => "Tu assistes un technicien du service informatique. Décris le diagnostic, la procédure documentée et le contrôle de résolution. Distingue les faits corroborés des étapes à vérifier."
    };
    private static readonly Regex NewTicketRequest = new(@"^\s*(?:(?:peux-tu|pouvez-vous|merci de)\s+)?(?:cr[ée]{1,2}[rz]?|ouvr(?:e|ir|ez)|pr[ée]par(?:e|er|ez)|d[ée]clar(?:e|er|ez))\s+(?:(?:moi|nous)\s+)?(?:un|une|le|ma)\s+(?:nouve(?:au|lle)\s+)?(?:ticket|demande|incident)\b\s*(?:(?:pour|sur)\s+|[:–-]\s*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static bool FailedSupportAttempt(string text) => Regex.IsMatch(DashboardService.Normalize(text),
        @"^(?:non[, ]+)?(?:(?:ca|cela) (?:ne )?(?:marche|fonctionne) (?:toujours )?pas|(?:le )?probleme persiste|toujours (?:la meme erreur|en panne)|cela n a rien change)[.! ]*$");
    private static bool IsSupportQuestion(string text) => Regex.IsMatch(DashboardService.Normalize(text),
        @"\b(?:ne (?:fonctionne|marche|demarre|repond) (?:plus|pas)|impossible de|je n arrive pas|je ne peux (?:plus|pas)|comment (?:resoudre|depanner|corriger)|besoin d aide|j ai (?:un probleme|une panne|un souci))\b");
    private static SupportDraft DraftFromRequest(string question,string previous)
    {
        var summary = NewTicketRequest.Replace(question,"",1).Trim(' ','.','?',':');
        if (summary.Length == 0) summary = previous.Trim();
        if (summary.Length == 0) return new("Demande d’assistance","");
        var title = Regex.Replace(summary,@"\s+"," ").Trim();
        return new(ClipRelais(title,150),summary);
    }
    private static readonly HashSet<string> SupportStop = new(StringComparer.Ordinal)
    {
        "bonjour","merci","aidez","aider","peux","pouvez","vous","moi","nous","pour","comment","avec","quand","apres","depuis","depanner","resoudre",
        "probleme","panne","souci","incident","impossible","plus","rien","marche","fonctionne","arrive","peut","aucun","besoin","aide",
        "mon","mes","une","les","des","est","pas","sur","dans","que","qui","fait","faire","solution","solutions","trouve","cherche","recherche"
    };
    private static readonly HashSet<string> SupportBroad = new(StringComparer.Ordinal)
    {
        "imprimante","imprimantes","imprimer","impression","ecran","poste","ordinateur","reseau","connexion","acces","internet",
        "fichier","fichiers","dossier","logiciel","application","messagerie","mail","telephone","compte","session","message","utilisateur"
    };
    private static string[] SupportWords(string question) => Regex.Matches(DashboardService.Normalize(question),@"[a-z0-9][a-z0-9.-]*")
        .Select(m => m.Value.TrimEnd('.')).Where(w => w.Length >= 3 && !SupportStop.Contains(w)).Distinct().Take(8).ToArray();
    private static string SupportSearchText(string question) => ClipRelais(string.Join(" ",SupportWords(question)),160);
    // GLPI matches a title criterion as one contiguous substring, so title searches
    // use single words: codes first, then specific words before broad device names.
    private static string[] DistinctiveSupportTerms(string question) => SupportWords(question).Where(w => w.Length <= 64)
        .OrderByDescending(w => w.Any(char.IsAsciiDigit)).ThenBy(SupportBroad.Contains).ThenByDescending(w => w.Length).ToArray();
    private static bool IsRecordedSolution(RelaisAgentCitation source) => source.VerifiedSolution;
}
