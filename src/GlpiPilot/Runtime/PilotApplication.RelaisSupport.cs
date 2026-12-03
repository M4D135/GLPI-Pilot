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
    // The person the conversation reply speaks to. An end user is given simple gestures within reach, never a technician's.
    private static string RelaisChatAudience(string audience) => audience == "user"
        ? "Tu parles à une personne qui utilise son poste : vouvoie-la, en français courant, sans jargon. Ne propose que des gestes simples à sa portée ; pour le reste, oriente vers le service informatique. N’expose aucun renseignement sur un autre demandeur."
        : "Tu parles à un technicien du service informatique : sois précis et concis.";

    // A turn of the live conversation that reads nothing in GLPI: courtesy, a question about the previous answer, general
    // advice asked for, or a message naming nothing to search. The local model answers from the message and the thread only.
    private async Task<object?> TalkRelaisAsync(RelaisConversation chat,string kind,string message,string courtesy,string audience,
        Func<string,CancellationToken,Task<string>>? converse,List<RelaisAgentStep> steps,Action<string,string> trace,CancellationToken ct)
    {
        string answer, mark = "";
        if (kind == "describe")
        {
            trace("talk","Message sans appareil, logiciel ni symptôme précis : GLPI n’est pas consulté");
            answer = audience == "user" ? "Quel appareil ou logiciel pose problème ? Décrivez ce que vous voyez : le message affiché, depuis quand." : RelaisMessage.DescribeText;
        }
        else
        {
            trace("talk",kind switch
            {
                RelaisMessage.Greeting => "Message de politesse : réponse directe, sans consulter GLPI",
                RelaisMessage.Explain => "Question sur la réponse précédente : réponse tirée de la conversation, sans consulter GLPI",
                _ => "Conseil général demandé au modèle local, sans consulter GLPI"
            });
            // An end user is offered only gestures attested by a solution: the model may greet them, never explain or advise.
            var asked = audience == "user" && kind != RelaisMessage.Greeting ? null : converse;
            var (reply,elapsed) = await RelaisMessage.ConverseAsync(asked,kind,message,chat.Talk,ct);
            if (asked is not null) trace("talk",reply is null ? "Réponse du modèle local inexploitable : réponse prévue par l’application" : "Réponse du modèle local en " + RelaisMessage.Seconds(elapsed));
            answer = reply ?? RelaisMessage.Prepared(kind,courtesy,audience == "user" ? "user" : "live",asked is not null);
            if (reply is not null) mark = RelaisMessage.MarkFor(kind);
            // Courtesy leaves the thread as it was: a question asked after « merci » still concerns the previous answer.
            if (kind != RelaisMessage.Greeting) chat.Talk = RelaisMessage.Tail((chat.Talk.Length > 0 ? chat.Talk + "\n" : "") + "Question : " + ClipRelais(message,300) + "\nRéponse : " + ClipRelais(answer,700), RelaisMessage.ThreadCharacters);
        }
        // No observation date: nothing was read in GLPI.
        return new { conversationId = chat.Id, answer, mark, talk = kind, steps, sources = Array.Empty<RelaisAgentCitation>(), canAdvise = false,
            stopReason = "conversation", toolsUsed = 0, toolBudget = 0, hasMore = false };
    }

    // The end of a searched turn as the local model may read it later: the question, the answer and the solutions it quoted.
    private static string RelaisTalkTurn(string thread,string question,string answer,IEnumerable<RelaisAgentCitation> sources)
    {
        var turn = "Question : " + ClipRelais(question,300) + "\nRéponse : " + ClipRelais(answer,700)
            + string.Concat(sources.Where(IsRecordedSolution).Take(2).Select(s => "\nSolution citée : " + ClipRelais(s.Text,350)));
        return RelaisMessage.Tail(thread.Length > 0 ? thread + "\n" + turn : turn,RelaisMessage.ThreadCharacters);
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
    private static bool IsRecordedSolution(RelaisAgentCitation source) => source.VerifiedSolution;
}
