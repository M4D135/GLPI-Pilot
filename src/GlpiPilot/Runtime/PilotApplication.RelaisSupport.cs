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

    // A turn of the live conversation that reads nothing in GLPI: it has no observation date.
    // A message taken for conversation that strict evidence left unanswered may be searched as a question: the page offers it.
    private static object RelaisReply(RelaisConversation chat,string kind,string answer,List<RelaisAgentStep> steps,bool searchable = false) =>
        new { conversationId = chat.Id, answer, talk = kind, steps, sources = Array.Empty<RelaisAgentCitation>(), stopReason = "conversation", hasMore = false, searchable };

    // A message that names nothing: what is missing is asked, and the next message continues it.
    private static object DescribeRelais(RelaisConversation chat,string message,string question,List<RelaisAgentStep> steps,Action<string,string> trace)
    {
        trace("talk","Message sans appareil, logiciel ni symptôme : GLPI n’est pas consulté");
        var answer = chat.Audience == "user" ? "Quel appareil ou logiciel pose problème ? Décrivez ce que vous voyez : le message affiché, depuis quand." : question;
        KeepRelaisTurn(chat,message,answer,[],RelaisPrompts.VagueSubject);
        return RelaisReply(chat,"describe",answer,steps);
    }

    // Without a model, the application words its replies to courtesy and to a question about the previous answer. Courtesy leaves
    // the thread as it was: a question asked after « merci » still concerns the previous answer.
    private static object TalkRelais(RelaisConversation chat,string kind,string courtesy,List<RelaisAgentStep> steps,Action<string,string> trace)
    {
        trace("talk",kind == RelaisMessage.Greeting ? "Message de politesse : GLPI n’est pas consulté" : "Question sur la réponse précédente : GLPI n’est pas consulté");
        return RelaisReply(chat,kind,RelaisMessage.Prepared(kind,courtesy,chat.Audience == "user" ? "user" : "live"),steps);
    }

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
    // A concrete incident in the technical live chat. Never turn a history lookup, an explicit
    // source restriction or a continuation about a particular ticket into a broad title search.
    private static string RelaisIncidentSubject(string question, RelaisThread? thread)
    {
        if (RelaisMessage.Read(question, thread?.Text ?? "").Kind != RelaisMessage.Search
            || RelaisMessage.NamesTicket(question) || RelaisReading.ContinuedTicket(question, thread) is not null
            || ParseRelaisCommand(question).Kind != "search") return "";
        var text = DashboardService.Normalize(question);
        if (Regex.IsMatch(text, @"\b(?:combien|historique|conversations?|souvenirs?|memoire|kbza|rappelle|fiches? conservees?|hors ligne|hors connexion|sans glpi|sans (?:les )?tickets?)\b|\b(?:dans|selon|depuis|d apres|uniquement|seulement|limite a) (?:le |la |les |ma |mes |mon |ce |ces |nos |notre |du |des |un |une )?(?:documents?|docs?|pdf|archives?|guides?|manuels?)\b|\b(?:ne (?:cherche|consulte|lis|regarde) pas|sans (?:interroger|chercher|consulter|utiliser)|ignore|evite)\b.{0,32}\b(?:glpi|tickets?)\b|\b(?:documents?|pdf) (?:seulement|uniquement)\b", RegexOptions.CultureInvariant)) return "";
        var terms = RelaisMessage.Distinctive(question);
        if (!terms.Any(t => t.Code) && !Regex.IsMatch(text, @"\b(?:problemes?|impossible|panne|erreur|echec|incident|bloque|plante|coupe|souci|depanner|resoudre|solution|(?:fonctionne|marche|arrive|synchronise|repond|imprime|demarre|ouvre|connecte) (?:pas|plus|jamais)|connexion|deconnexions?|connecter|tickets?|decroche|instable|deconnecte|tombe|refuse|injoignable|lent|lenteur|fige|indisponible|inaccessible|expire|echoue|perte|ecran noir)\b", RegexOptions.CultureInvariant)) return "";
        if (!terms.Any(t => t.Subject) && Regex.IsMatch(text, @"\btunnel\b", RegexOptions.CultureInvariant))
            return ""; // an unqualified tunnel need not be a VPN
        var named = terms.Where(t => t.Subject).ToArray();
        // Keep only searchable title terms. In particular a generic symptom alone is not a query.
        var keywords = string.Join(' ', (named.Length > 0 ? named : terms).Select(t => t.Text));
        return string.Join(' ', DistinctiveSupportTerms(TicketLibraryResolutionService.RelaisTerms(keywords)));
    }

    private static string RelaisMissingDetail(string question)
    {
        var normalized = DashboardService.Normalize(question);
        var code = RelaisMessage.Distinctive(question).Any(t => t.Code)
            || Regex.IsMatch(normalized, @"\b(?:erreur|code) \d{2,}\b", RegexOptions.CultureInvariant);
        if (code) return "Quelle version de l’application et quel système utilisez-vous ?";
        if (normalized.Contains("connexion", StringComparison.Ordinal) || normalized.Contains("connecter", StringComparison.Ordinal))
            return "Quel message s’affiche pendant la connexion, avant ou après l’identification ?";
        return "Quel message d’erreur s’affiche et à quelle étape ?";
    }

    private static bool IsRecordedSolution(RelaisAgentCitation source) => source.VerifiedSolution;
}
