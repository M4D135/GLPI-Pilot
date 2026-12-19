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
    // Only a complete, subjectless reply can continue the incident automatically.
    // A named new problem, a source restriction or an action must keep its own route.
    private static bool LiveRetryFeedback(string text) => FailedSupportAttempt(text) ||
        Regex.IsMatch(DashboardService.Normalize(text),
            @"^(?:non )?(?:(?:ca|cela) (?:n a (?:toujours )?(?:pas (?:suffi|marche|fonctionne)|rien change)|(?:ne )?suffit (?:toujours )?pas)|" +
            @"toujours (?:pareil|le meme probleme)|(?:(?:c|ce) (?:n )?est |c |toujours )?(?:pas|non) resolu[e]?|pas regle|sans succes|pas mieux|(?:une )?autre (?:piste|solution)|une alternative)$",
            RegexOptions.CultureInvariant);

    // Take the technician's words from this live conversation only. The model's answer,
    // a restored history and a remembered issue from another topic are never a search query.
    private static string RetryQuestion(RelaisConversation chat)
    {
        // A request to explain the previous answer can replace PreviousQuestion.
        // Recover only the operator's in-session issue, tied to this exact thread.
        if (chat.SupportIssue.Length > 0 && chat.Thread is { IsOpen: false, Root.Length: > 0 } thread &&
            thread.Root == RelaisVectors.Cut(chat.SupportIssue, RelaisThread.QuestionCharacters) &&
            thread.Question == RelaisVectors.Cut(chat.PreviousQuestion, RelaisThread.QuestionCharacters))
            return chat.SupportIssue;
        return chat.PreviousQuestion;
    }

    private static string LiveIncidentForRetry(RelaisConversation chat)
    {
        if (chat.Audience == "user" || chat.Thread is not { IsOpen: false } ||
            chat.SupportIssue.Length == 0 && chat.Scope.Length == 0) return "";
        var previous = RetryQuestion(chat);
        if (previous.Length == 0 || LiveRetryFeedback(previous) || SplitRelaisRequest(previous).Action.Length > 0 ||
            RelaisAgentProtocol.NamesStatus(previous) || RelaisConversationEvidence.Requested(previous)) return "";
        return RelaisIncidentSubject(previous, null);
    }

    private async Task<object> RetryRelaisIncidentAsync(RelaisTurn turn, string subject, CancellationToken ct)
    {
        var chat = turn.Chat;
        var thread = chat.Thread ?? throw new InvalidOperationException("La conversation a changé.");
        if (chat.Scope.Length > 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), chat.Scope, ct);
        if (FindRelaisConversation(chat.Id) != chat || SessionLocked)
            throw new RelaisScopeChangedException("La session a changé avant la relance.");

        // Search and attribute the original problem, not the feedback. Failed + FollowUp
        // excludes every ticket already offered for this topic before GLPI chooses its candidates.
        turn.Reading = new(RelaisReading.FollowUp, subject, turn.Question, Failed: true);
        if (_relaisExecution.Value is { } execution)
        {
            execution.FollowUpIncident = turn.Request;
            execution.AlternativeRequested = true;
            execution.PreparedIncident = true;
        }
        RelaisJournal.Understood(turn.Reading, turn.Question);
        if (OpenCodeControlsChat) ReportRelaisComponent("opencode", "working", "Préparation des nouveaux résultats GLPI pour OpenCode.");
        turn.Stage("Je cherche une autre solution dans GLPI");
        turn.Trace("retry", "Reprise du problème initial dans GLPI en écartant les pistes déjà proposées.");
        var tried = chat.Citations.Where(c => c.VerifiedSolution && c.TicketId.Length > 0 &&
                thread.Said.Contains(RelaisTicketKey(c.TicketId, c.Url)))
            .Select(c => c.Text).Concat(chat.Cited.Where(p => !OpenCodeControlsChat || thread.Said.Contains(p.Key)).Select(p => p.Source.Text))
            .Select(text => RelaisVectors.Flat(text)).Where(text => text.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        turn.ExcludedRemedies = tried;
        // « Redémarrage du spouleur sur le poste » of another ticket is what « redémarrez le spouleur d'impression » already told.
        static string Remedy(RelaisAgentCitation source) => source.Context is { Anchor.Length: > 0 } context ? context.Anchor : source.Text;
        var remedies = new RelaisDraftReview.Remedies(turn.Request, chat.Citations.Where(c => c.VerifiedSolution && c.TicketId.Length > 0 &&
                thread.Said.Contains(RelaisTicketKey(c.TicketId, c.Url)))
            .Concat(chat.Cited.Where(p => !OpenCodeControlsChat || thread.Said.Contains(p.Key)).Select(p => p.Source)).Select(source => Remedy(source)).Distinct());
        turn.ToldRemedies = remedies;
        turn.Vector = await RelaisAnswer.VectorAsync(turn.Talk, turn.Question, ct);
        var found = await SearchRelaisPiecesAsync(turn, ct, liveFirst: true);
        // A second ticket may simply copy the same procedure, verbatim or in other words.
        var focus = new RelaisTitleFocus(turn.Request, []);
        var alternatives = await ReportedAlikeAsync(turn.Talk.Rank, turn.Request, focus, SameIncidentFirst(focus, found, p => p.Source.VerifiedSolution && p.Source.TicketId.Length > 0 &&
            !thread.Said.Contains(p.Key) && tried.Add(RelaisVectors.Flat(p.Source.Text)) && remedies.Adds(Remedy(p.Source))), ct);
        ct.ThrowIfCancellationRequested();
        if (chat.Scope.Length > 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), chat.Scope, ct);
        if (FindRelaisConversation(chat.Id) != chat || SessionLocked || !ReferenceEquals(chat.Thread, thread))
            throw new RelaisScopeChangedException("Le contexte de la conversation a changé pendant la relance.");

        var result = alternatives.Count == 0 ? null
            : await WriteRelaisAsync(turn, alternatives, advise: false, ct, searched: true);
        if (result is null)
        {
            var message = turn.SearchIncomplete || RelaisTurnFacts.Current is { HasConsulted: false }
                ? "La recherche dans GLPI est incomplète. Je n’ai pas pu vérifier d’autre solution. "
                : "Je n’ai trouvé aucune autre solution vérifiable dans les tickets GLPI consultés. ";
            result = AnsweredRelais(turn, [], message + RelaisMissingDetail(turn.Question), subject, (_, _) => "");
        }
        // Keep the original incident for subsequent attempts and an explicit draft.
        chat.SupportIssue = turn.Request;
        if (chat.Thread is { } current)
            chat.Thread = current with { Root = RelaisVectors.Cut(turn.Request, RelaisThread.QuestionCharacters) };
        return result;
    }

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
    // A restriction requires an explicit scope or an instruction to exclude a source.
    // In particular, "pas de ticket créé" merely states what happened.
    private static bool RelaisDocumentsOnly(string normalized) => Regex.IsMatch(normalized,
        @"\b(?:(?:documents?|docs?|guides?|manuels?|pdf|archives?) (?:seuls?|uniquement|seulement|exclusivement)|"
        + @"(?:uniquement|seulement|exclusivement|limite toi|restreins toi|ne cherche que|ne consulte que|en te limitant) (?:dans |selon |sur |a |aux? |d apres )?(?:les? |la |mes |mon |ce |ces |nos |notre |des )?(?:documents?|docs?|guides?|manuels?|pdf|archives?)|"
        + @"(?:sans (?:interroger |consulter |utiliser |chercher dans )?|ne (?:cherche|consulte|interroge|utilise|lis|regarde) pas (?:dans )?|ignore |evite )(?:les |des |le )?(?:glpi|tickets?)(?! (?:cree|ouvert|existant)))\b",
        RegexOptions.CultureInvariant);

    // « Cherche hors ligne » restricts the sources. « L’imprimante apparaît hors ligne », « les fichiers modifiés hors ligne ne remontent
    // plus » tell the breakdown itself.
    private static readonly Regex RelaisOffline = new(
        @"\b(?:cherche\w*|recherche\w*|repond\w*|regarde\w*|consulte\w*|uniquement|seulement|cache|bibliotheque|tickets?|fiches?) (?:\w+ ){0,2}hors (?:ligne|connexion)\b|^hors (?:ligne|connexion)\b",
        RegexOptions.CultureInvariant);

    private static bool RelaisFileIncident(string text) => !RelaisDocumentsOnly(text) &&
        Regex.IsMatch(text, @"\b(?:documents?|fichiers?|dossiers?)\b") &&
        !Regex.IsMatch(text, @"\b(?:historique|conversations?|souvenirs?|memoire|kbza|rappelle|selon|d apres|uniquement|seulement)\b") && !RelaisOffline.IsMatch(text) &&
        Regex.IsMatch(text, @"\b(?:synchronis\w*|ouvr\w*|charg\w*|telecharg\w*|sauvegard\w*|partag\w*) (?:pas|plus|jamais)|\b(?:erreur|echec|impossible|bloqu\w*)\b");

    // A concrete incident in the technical live chat. Never turn a history lookup, an explicit
    // source restriction or a continuation about a particular ticket into a broad title search.
    private static string RelaisIncidentSubject(string question, RelaisThread? thread)
    {
        if (RelaisMessage.NamesTicket(question) || RelaisReading.ContinuedTicket(question, thread) is not null
            || ParseRelaisCommand(question).Kind != "search") return "";
        var text = DashboardService.Normalize(question);
        if (RelaisFileIncident(text)) return Regex.IsMatch(text, @"\bsynchronis\w*") ? "synchronisation documents" : "documents";
        if (RelaisMessage.Read(question, thread?.Text ?? "").Kind != RelaisMessage.Search ||
            RelaisDocumentsOnly(text) || Regex.IsMatch(text, @"\b(?:combien|historique|conversations?|souvenirs?|memoire(?! (?:insuffisante?|saturee?|pleine|vive))|kbza|rappelle|fiches? conservees?)\b", RegexOptions.CultureInvariant) ||
            RelaisOffline.IsMatch(text)) return "";
        var terms = RelaisMessage.Distinctive(question);
        if (!terms.Any(t => t.Code) && !RelaisSymptom.IsMatch(text) && !Regex.IsMatch(text, @"\b(?:problemes?|impossible|panne|erreur|echec|incident|bloque|plante|coupe|souci|depanner|resoudre|solution|(?:fonctionne|marche|arrive|synchronise|repond|imprime|demarre|ouvre|connecte) (?:pas|plus|jamais)|connexion|deconnexions?|connecter|tickets?|decroche|instable|deconnecte|tombe|refuse|injoignable|lent|lenteur|fige|indisponible|inaccessible|expire|echoue|perte|ecran noir)\b", RegexOptions.CultureInvariant)) return "";
        if (!terms.Any(t => t.Subject) && Regex.IsMatch(text, @"\btunnel\b", RegexOptions.CultureInvariant))
            return ""; // an unqualified tunnel need not be a VPN
        var named = terms.Where(t => t.Subject).ToArray();
        // Keep only searchable title terms. In particular a generic symptom alone is not a query.
        var keywords = string.Join(' ', (named.Length > 0 ? named : terms).Select(t => t.Text));
        return string.Join(' ', DistinctiveSupportTerms(TicketLibraryResolutionService.RelaisTerms(keywords)));
    }

    // What a device or a program does, or no longer does, told without any word for a breakdown: « le scanner n’envoie plus… », « Orchis
    // affiche une page blanche ». The first two persons and the general verbs stay out: « je ne veux pas », « ce n’est pas urgent ».
    private static readonly Regex RelaisSymptom = new(
        @"\b(?:page blanche|clignot\w*|que faire)\b"
        + @"|(?<!\bje )(?<!\btu )(?<!\bvous )(?<!\bnous )(?<!\bon )\b(?:ne|n) (?:s |se )?(?!(?:est|sont|a|ont|faut|dit|veut|veux|peut|peuvent|peux|sais|sait|doit|doivent|suis|vois|voit|trouve|trouvons|comprends|concerne|suffit) )[a-z]{2,}[a-rt-y] (?:plus|pas|jamais)\b"
        + @"|\bn est (?:plus|pas) (?:accessible|reconnue?|disponible|detectee?|visible|alimentee?)\b"
        + @"|\breste(?:nt)? (?:(?:toujours|encore|tout|toute|completement) )?(?:noire?s?|blancs?|blanches?|figee?s?|allumee?s?|eteinte?s?|bloquee?s?|coincee?s?|muets?|muettes?|vides?|grisee?s?)\b"
        + @"|\bse (?:fige|ferme|coupe|verrouille|deconnecte|bloque|deregle)(?:nt)?\b|\b(?:apparai(?:t|ssent)|passe(?:nt)?|est|sont) (?:comme )?hors (?:ligne|connexion)\b|\bdisparai(?:t|ssent)\b"
        + @"|(?<=[a-z0-9] )(?<!\bje )(?<!\bqui )(?<!\bn )affiche(?:nt)? (?!(?:moi|nous|les|tous|toutes|la liste|le tableau)\b)", RegexOptions.CultureInvariant);

    // Whatever the intent model leans to, « le scanner n’envoie plus les numérisations vers le dossier » is a breakdown to look for, not a
    // request for the scanners or for the modules of the portal.
    private static bool ReportsRelaisIncident(string question, RelaisThread? thread) =>
        !RelaisShown.IsMatch(DashboardService.Normalize(question)) && RelaisIncidentSubject(question, thread).Length > 0;
    private static readonly Regex RelaisShown = new(
        @"^(?:(?:bonjour|bonsoir|salut) )?(?:(?:peux tu|pouvez vous|pourriez vous|merci de|je (?:veux|voudrais|souhaite)) )?(?:me |nous )?"
        + @"(?:(?:liste|montre|affiche|donne|filtre|compte|exporte|trouve|retrouve|cherche|recherche|ouvre)(?:r|z)?(?! (?:moi )?(?:comment|pourquoi|une? solution|la solution|des solutions))|combien"
        + @"|(?:(?:les|mes|nos|tous les|toutes les) )?(?:\d+ )?(?:derniere?s? )?(?:\d+ )?(?:tickets|incidents|demandes)"
        + @"|(?:quel(?:le)?s?|dans quel(?:le)?s?) (?:sont (?:les |mes |nos )?)?(?:tickets?|incidents?|demandes?|modules?|rubriques?|objets?|ordinateurs?|imprimantes?|equipements?|logiciels?|postes?|techniciens?|groupes?))\b",
        RegexOptions.CultureInvariant);

    // What asks for more than the documented fix keeps the tools of the model: a comparison, a count, a document, a ticket to prepare, a
    // second request. « Mon compte est bloqué », « internet ne marche plus » and « Orchis ne s’ouvre plus » ask for nothing else.
    private static readonly Regex RelaisSecondRequest = new(
        @"\b(?:compar\w*|listes?|liste[rz]|exporte[rz]?|combien|tickets?|ensuite|puis|(?:d |une? |des )?autres? (?:solutions?|pistes?|cas|exemples?)"
        + @"|(?:compte|compter|comptez) (?:les|le nombre|combien)"
        + @"|(?:cree|creer|creez|ouvre|ouvrir|ouvrez|prepare|preparer|preparez|redige|rediger|redigez|modifie|modifier|modifiez|envoie|envoyer|envoyez)(?: (?:moi|lui|leur|nous))? (?:une?|le|la|ce|cette|mon|ma) (?:nouve\w+ )?(?:tickets?|demandes?|incidents?|mails?|messages?|reponses?|suivis?)"
        + @"|(?:cherche|recherche|regarde|verifie|trouve|consulte|selon|d apres)\w* (?:\w+ ){0,3}(?:documents?|documentation|internet|web))\b", RegexOptions.CultureInvariant);

    // Only choose among fixed questions. No GLPI text or model suggestion becomes
    // a diagnosis, or a proposed procedure, when the product alone is a match.
    private static readonly (string Pattern, string Step)[] RelaisApplicationSteps =
    [
        (@"\b(?:demarr\w*|lancem\w*|ouvrir|ouverture|s ouvre)\b", "à l’ouverture"),
        (@"\b(?:connex\w*|connect\w*|authentifi\w*|identifi\w*|mot de passe|acces)\b", "à la connexion"),
        (@"\b(?:enregistr\w*|sauvegard\w*)\b", "à l’enregistrement"),
        (@"\b(?:imprim\w*|impression)\b", "à l’impression"),
        (@"\b(?:export\w*|import\w*|telecharg\w*)\b", "pendant un transfert de fichier"),
        (@"\b(?:saisi\w*|formulair\w*)\b", "pendant la saisie"),
        (@"\b(?:valid\w*|confirmation)\b", "à la validation"),
        (@"\b(?:install\w*|mise a jour)\b", "pendant l’installation ou la mise à jour")
    ];

    private static string RelaisNearAnswer(string answer, string question, IReadOnlyList<RelaisTicketMention> nearby)
    {
        if (nearby.Count == 0 || answer is not (RelaisPrompts.Near or RelaisChatPolicy.Unknown) ||
            RelaisMessage.NamesTicket(question) || RelaisIncidentIntent.Query(question) is not null) return answer;
        var text = DashboardService.Normalize(question);
        if (!Regex.IsMatch(text, @"\b(?:appli|application|logiciel|progiciel|programme|portail|app|site web)\b") ||
            !Regex.IsMatch(text, @"\b(?:problemes?|soucis?|incident|panne|difficultes?|bug|dysfonctionnement|erreur|(?:marche|fonctionne) (?:pas|plus))\b") ||
            Regex.IsMatch(text, @"\b(?:tickets?|combien|liste|historique|code|erreur \w*\d+|lente?\w*|ralenti\w*|rame|plant\w*|fige\w*|bloqu\w*|crash\w*|ferme|ecran|affich\w*|impossible|refus\w*|indisponible|inaccessible|depuis|lorsque|quand|pendant)\b") ||
            RelaisMessage.Distinctive(question).Any(t => t.Code) ||
            RelaisApplicationSteps.Any(s => Regex.IsMatch(text, s.Pattern))) return answer;

        var steps = nearby.Select(ticket =>
        {
            var title = DashboardService.Normalize(ticket.Title);
            return RelaisApplicationSteps.FirstOrDefault(s => Regex.IsMatch(title, s.Pattern)).Step;
        }).Where(step => !string.IsNullOrEmpty(step)).Distinct().Take(2).ToArray();
        var choices = steps.Length == 0 ? "à l’ouverture, à la connexion" : string.Join(", ", steps);
        return RelaisPrompts.NearApplication + " Le problème se produit-il " + choices +
            " ou pendant une autre opération ? Précisez l’action tentée et le message exact, ou décrivez ce qui se passe à l’écran.";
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

    private static bool IsRecordedSolution(RelaisAgentCitation source) =>
        source.VerifiedSolution && !source.AdministrativeClosure && (source.TicketId.Length == 0 ||
            !RelaisAdministrativeClosure.Only(source.Context is { Anchor.Length: > 0 } c ? c.Anchor : source.Text));
}
