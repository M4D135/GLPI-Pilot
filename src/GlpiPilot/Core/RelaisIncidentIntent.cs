using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>A request to find incident records, including open ones, is answered from their symptoms.</summary>
internal static class RelaisIncidentIntent
{
    internal sealed record Request(string Text, IReadOnlyList<int> StatusCodes, bool AsksRemedy = false, bool OneExample = false, bool CheckPending = false);
    /// <summary>What the trial journal calls a message that describes a problem or asks for the tickets that do.</summary>
    internal const string Incident = "incident";

    private const string Active = @"(?:encore )?(?:ouverte?s?|actifs?|actives?)|en cours(?: \(?(?:attribues?|planifies?)\)?)?|en attente|en suspens";
    private const string Copula = @"(?:(?:qui\s+)?(?:sont|est|reste|restent)\s+)?";
    private const string State = Active + @"|resolus? (?:ou|et) (?:clos|clotures?|fermes?)|(?:(?:qui )?(?:ne sont|n['’]est) pas|non|pas) resolus?|nouveaux?|nouveau|attribues?|planifies?|resolus?|clos|clotures?|fermes?";
    private static readonly Regex TrailingState = new(@"(?:,?\s+(?:(?:qui sont|de statut|avec le statut|au statut|uniquement|seulement)\s+)?)(?<etat>" + State + @")\s*[?!.]*$", RegexOptions.CultureInvariant);
    // A group is a filter where a determiner names it (« du groupe réseau »), not in « un achat groupé ».
    private const string Assignment = @"technicien\w*|(?:du|au|aux|le|les|des|un|une|par|de|d['’]|mon|son|notre|votre|leur)\s+groupes?|assignes? (?:a|au)|attribues? (?:a|au)|demandeurs?|beneficiaires?|priorites?|categories?";
    private const string CalendarDate = @"(?:le|du|au)\s+(?:\d{1,2}[/-]\d{1,2}(?:[/-](?:20)?\d{2})?|\d{1,2}\s+(?:janvier|fevrier|mars|avril|mai|juin|juillet|aout|septembre|octobre|novembre|decembre)(?:\s+20\d{2})?)";
    private const string Period = @"dates?|depuis|hier|aujourd['’]hui|semaine|mois|(?:ce|cet|cette)\s+(?:matin|soir|nuit|journee|apres-midi)|(?:ces|les|des)\s+(?:\d+|[\p{L}-]+)\s+(?:dernier(?:e)?s?\s+)?(?:jours?|heures?)|(?:avant|apres|entre) le (?:\d|lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche)\w*|(?:en|annees?)\s+20\d{2}|" + CalendarDate;
    private static readonly Regex OtherFilters = new(@"\b(?:" + Assignment + "|" + Period + @")\b", RegexOptions.CultureInvariant);
    private static readonly Regex AssignmentFilters = new(@"\b(?:" + Assignment + @")\b", RegexOptions.CultureInvariant);
    private static readonly Regex PeriodFilters = new(@"\b(?:" + Period + @")\b", RegexOptions.CultureInvariant);
    private static readonly Regex DatedRecordClause = new(@"[,;]\s*(?:(?:qui )?(?:a|ont|est|sont)\s+(?:ete\s+)?)?(?:creee?s?|ouverte?s?|saisie?s?|enregistree?s?|cloturee?s?|fermee?s?|resolue?s?)\s+(?:(?:au cours|a partir)\s+(?:de\s+)?)?(?:" + Period + @")\b", RegexOptions.CultureInvariant);
    // A relative needs its own antecedent; a record's creation still qualifies the ticket.
    private static readonly Regex DescriptionClause = new(@"\S\s+(?<clause>(?:qui|que|dont|ou|est|sont|etait|etaient|reste|restent)\b)(?!\s+(?:(?:a|ont|est|sont)\s+)?(?:ete\s+)?(?:cree|ouvert|saisi|enregistre|cloture|ferme|resolu)\w*\b)", RegexOptions.CultureInvariant);

    // « Je cherche à retrouver ce ticket », « je n’arrive pas à remettre la main sur l’incident ». A « dossier » said this way may be a folder.
    private const string Regain = @"(?:je\s+(?:re)?cherche\s+(?:a\s+(?:(?:re)?trouver|(?:re)?mettre\s+la\s+main\s+sur)\s+)?|(?:je\s+(?:voudrais|veux|souhaite|souhaiterais|tente|dois|essa[iy]e|n['’]\s*arrive\s+(?:pas|plus))|j['’]\s*(?:aimerais|essa[iy]e)|impossible)\s+(?:(?:a|de)\s+)?(?:(?:re)?trouver|(?:re)?mettre\s+la\s+main\s+sur)\s+)";
    private const string Regained = @"(?:tickets?|incidents?|signalements?)";
    private static readonly Regex Listing = new(
        @"^(?:(?:(?:dans\s+)?(?<which>quel(?:le)?s?)\s+|(?:(?:je\s+(?:cherche|recherche)|(?:peux-tu\s+|pouvez-vous\s+)?(?:retrouve[rz]?|trouve[rz]?|cherche[rz]?|liste[rz]?|montre[rz]?)(?:-moi)?|je\s+(?:veux|souhaite)\s+(?:retrouver|chercher|lister))\s+(?:(?:tous?\s+)?(?:les?|la|des|une?|d['’]anciens)\s+)))" +
        @"(?:tickets?|incidents?|dossiers?|depannages?|signalements?|demandes?)|" + Regain + @"(?:(?:les?|la|des|une?)\s+|l['’]\s*)" + Regained + @")\b(?:\s+" + Copula + @"(?<etat>" + State + @"))?\s*(?<sujet>.*)$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    // « … ou c’est nouveau ? », « … ou je suis le premier ? » is the other half of the question, not the state of the tickets wanted.
    private static readonly Regex Otherwise = new(@"[\s,]*\bou\s+(?:(?:bien|alors|sinon)\s+)?(?:(?:est-ce(?:\s+que\s+c['’]est)?|c['’]est|serait-ce|ce\s+serait)\s+(?:(?:quelque chose|un cas|un probleme|une panne|un souci)\s+(?:de\s+)?)?(?:tout\s+)?(?:nouve(?:au|lle)|inedit|(?:la|une)\s+premiere(?:\s+fois)?)|(?:est-ce\s+que\s+)?(?:je\s+suis|on\s+est|nous\s+sommes)\s+les?\s+(?:premiers?|seuls?)|pas(?:\s+(?:encore|du tout))?|non|jamais)(?=\s*(?:[?!.]|$))", RegexOptions.CultureInvariant);
    // « Je cherche ce ticket pour voir s’il y a une solution connue »: what the ticket is wanted for. Its recorded solution comes with it.
    private static readonly Regex Purpose = new(@"(?<=\b" + Regained + @"\b[^?!.;:]{0,60}?)[\s,]*\b(?:pour|afin\s+de)\s+(?:voir|savoir|verifier|regarder|connaitre|consulter|lire)\s+[^?!.;:]{0,50}\bsolutions?\b[^?!.;:]{0,30}(?=[?!.;:]|$)", RegexOptions.CultureInvariant);
    private const string Noun = @"(?:cas(?=\s+" + Copula + @"(?:" + Active + @")\b)|tickets?|incidents?|dossiers?|demandes?|signalements?|retours?\s+(?:d['’]\s*|des\s+|de\s+l['’]\s*)?(?:utilisat(?:eur|rice)s?|agents?|collegues?|usagers?))";
    // Whether a ticket exists, which one it is, whether it was opened or reported, or a request to find it.
    private const string Aside = @"(?:par le passe|a (?:votre|ta|ma) connaissance|quelque part|recemment|dans (?:la base|la bibliotheque|glpi|l['’]historique|les tickets|nos tickets)|deja|encore|aussi|egalement|jamais)";
    private const string Asides = @"(?:\s+|(?:(?:\s*,\s*|\s+)" + Aside + @")+(?:\s*,\s*|\s+))";
    private const string Exists = @"(?:est-ce qu['’]il y a|est-ce qu['’]il existe|s['’]il y a|s['’]il existe|y a[- ]t[- ]il|y-a-t-il|il y a|existe[- ]t[- ]il|il existe|avez-vous|avons[- ]nous|a[- ]t[- ]on|(?:est-ce que\s+)?vous avez|as-tu|(?:est-ce que\s+)?tu as|(?:est-ce qu['’]\s*)?on a|(?:est-ce que\s+)?quelqu['’]un a(?:[- ]t[- ]il)?|connaissez-vous|connais-tu|trouvez-vous|voyez-vous)" + Asides + @"(?:eu" + Asides + @")?(?:(?<one>une?)|des|d['’]autres|plusieurs|quelques)\s+" + Noun;
    private const string Which = @"(?:(?:dans|sous|avec|pour|a)\s+)?(?:quel(?:le)?s?|lequel|laquelle|lesquel(?:le)?s)\s+(?:(?:de ces|des)\s+)?" + Noun;
    private const string Have = @"(?:a(?:[- ]t[- ](?:il|elle|on))?|ont(?:[- ](?:ils|elles))?)";
    private const string Opened = @"(?:est-ce qu['’]\s*)?(?:un|une|des)\s+" + Noun + @"\s+" + Have + @"\s+(?:deja\s+)?ete\s+(?:ouvert|cree|fait|saisi|enregistre|declare|depose|signale)\w*";
    private const string Reported = @"(?:(?:est-ce (?:qu['’]\s*|que\s+))?(?:quelqu['’]un|un agent|un collegue|d['’]autres(?:\s+\p{L}+)?|on)\s+(?:l['’]\s*)?" + Have + @"\s+(?:deja\s+)?(?:(?:ouvert|cree|fait|saisi|depose|signale|remonte|declare|demande|rencontre|constate)\w*|eu|vu)\b(?:\s+(?:un|une|des|le|la|ce|cette)\s+" + Noun + @")?"
        + @"|(?:est-ce qu['’]\s*)?(?:(?:ca|cela|ce probleme|ce souci)\s+)?" + Have + @"\s+(?:deja\s+)?ete\s+(?:signale|remonte|declare)\w*)";
    private const string Find = @"(?:peux-tu\s+|pouvez-vous\s+|pourriez-vous\s+|merci de\s+)?(?:me\s+)?(?:retrouve[rz]?|trouve[rz]?|cherche[rz]?|recherche[rz]?|donne[rz]?|indique[rz]?|montre[rz]?)(?:-le|-la|-les|-moi)?\s+(?:moi\s+)?(?:ce|cet|cette|ces|le|la|les|un|une|des)\s+(?:(?:numero|reference)\s+(?:du|de la|des)\s+)?" + Noun;
    // A record qualified by its state can be a short request. A mention anywhere in a sentence could instead name a file folder.
    private const string ActiveAsk = @"(?:" + Find + @"|(?<question>(?:(?:tu|vous|on)\s+\p{L}+\s+)?(?:(?:une?|des|les?|la)\s+|l['’]\s*)?)" + Noun
        + @")\s+" + Copula + @"(?<etat>" + Active + @")(?=\W|$)";
    private static readonly Regex ActiveRecord = new(@"^(?<ask>" + ActiveAsk + @")\s*(?<sujet>.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline);
    // What may follow the request: the state asked for, and words pointing back to the description.
    private const string After = @"(?:\s+" + Copula + @"(?<etat>" + State + @"))?(?:\s+(?:a ce sujet|la[- ]dessus|sur ce sujet|sur ce point|sur ce probleme|pour (?:ca|cela)|qui en parle\w*|qui (?:le|la|les|en) (?:mentionne|decri|parle|trait)\w*|correspondant\w*|qui (?:y )?correspond\w*|similaires?|semblables?|de ce (?:type|genre)|comme (?:ca|celui-ci|celle-ci)|en parle\w*|parle\w* de (?:ca|cela)|(?:le|la|les|en) (?:mentionne|decri|trait)\w*|mentionne\w*|correspond\w*|concerne\w* (?:ca|cela)|traite\w* de (?:ca|cela)|s['’]y rapporte\w*|y fait reference|fait reference a (?:ca|cela)|(?:est-ce|c['’]est)\s+(?:signale|decrit|mentionne|consigne)\w*|(?:est|a ete|ont ete|sont)\s+(?:deja\s+)?(?:ouvert|cree|signale|enregistre)\w*|deja|encore|actuellement|en ce moment|svp|s['’]il (?:te|vous) plait))*";
    private static readonly Regex AnotherSubject = new(@"\b(?:et|puis|ainsi que)\s+(?:(?:(?:un|une|des)\s+autres?(?:\s+" + Noun + @")?|(?:un|une|des)\s+" + Noun + @")\s+)?(?:sur|pour|concernant|au sujet d(?:e|u|es)|a propos d(?:e|u|es))\b", RegexOptions.CultureInvariant);
    private static readonly Regex SameSubject = new("^" + After + @"\s*[?!.]*$", RegexOptions.CultureInvariant);
    private const string Return = Regain + @"(?:(?:cet?|ces|les?|la|des|une?)\s+|l['’]\s*)";
    // Right after a request for tickets, « ce dossier » is one of them.
    private static readonly Regex RepeatedRequest = new("^(?:" + Find + "|" + Return + Noun + "|" + Exists + "|" + Which + ")" + After + @"\s*[?!.]*$", RegexOptions.CultureInvariant);
    private static readonly Regex AnyRecord = new(@"\b" + Noun + @"\b", RegexOptions.CultureInvariant);
    private static readonly Regex RequestHead = new(@"\b(?:(?:" + Exists + "|" + Opened + "|" + Reported + "|" + Return + Regained + ")" + After + "|" + ActiveAsk + ")", RegexOptions.CultureInvariant);
    // « Un agent signale … : y a-t-il un ticket à ce sujet ? » The request closes the sentence; the subject precedes it.
    private static readonly Regex Narrated = new(@"^(?:(?:bonjour|bonsoir|salut)\b[\s,!.]*)?(?<sujet>.+?)\s*[:;,.?!]+\s*(?<ask>(?:" + Exists + "|" + Which + "|" + Opened + "|" + Reported + "|" + Find + "|" + Return + Regained + ")" + After + @")\s*[?!.]*$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    // « Y a-t-il un ticket sur … ? », « Quelqu’un a-t-il déjà signalé que … ? » The request opens the sentence.
    private static readonly Regex Asked = new(@"^(?:(?:bonjour|bonsoir|salut)\b[\s,!.]*)?(?:(?:je\s+(?:voudrais|veux|souhaite|souhaiterais|aimerais)\s+savoir|(?:pouvez-vous|peux-tu|pourriez-vous|pourrais-tu)\s+(?:me\s+)?(?:dire|indiquer|confirmer)|dites-moi|dis-moi)\s+)?(?<ask>(?:" + Exists + "|" + Opened + "|" + Reported + ")" + After
        + @")\s*,?\s*(?:(?:pour|sur|concernant|au sujet d(?:e|u|es)|a propos d(?:e|u|es)|lie(?:e|s|es)? a(?:u|ux)?|relati(?:f|fs|ve|ves) a(?:u|ux)?|que|qu['’]|qui (?:parle|concerne|mentionne|decri)\w*(?:\s+d(?:e|u|es))?)\s*)?(?<sujet>\S.{2,})$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex Statement = new(@"^(?:il y a|il existe|vous avez|tu as|on a)\b", RegexOptions.CultureInvariant);
    internal static readonly Regex Procedure = new(@"\b(?:comment|que faire|quoi faire|que dois-je faire|que faut-il faire|marche a suivre|procedure|quelle solution|une solution|la solution|des solutions|pourquoi|resoudre|corriger|reparer|depanner|quelles?\s+(?:etapes?|manipulations?)\s+(?:suivre|effectuer|realiser|faire))\b", RegexOptions.CultureInvariant);
    private static readonly Regex Quoted = new(@"«[^»]*»|“[^”]*”|""[^""]*""", RegexOptions.CultureInvariant);
    private static readonly Regex People = new(@"\b(?:technicien\w*|(?:du|au|aux|le|les|des|un|une|par|de|d['’]|mon|son|notre|votre|leur)\s+groupes?|assignes? (?:a|au)|attribues? (?:a|au)|priorites?|categories?)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Settled = new(@"^resolus?(?:\s|$)", RegexOptions.CultureInvariant);
    // « Un agent signale que … », « Un collègue a un vieux téléphone … » name who reports or owns it, not what to search for.
    private static readonly Regex Reporter = new(@"^(?:(?:un|une|l['’]|le|la|mon|ma|notre|nos|les|des)\s*)?(?:nouv(?:eau|el|elle|eaux|elles)\s+)?(?:agents?|utilisat(?:eur|rice)s?|collegues?|personnes?|usagers?|clients?|arrivant\w*|stagiaires?)\b(?:\s+[\p{L}'’-]+){0,3}?\s+(?:(?:signal\w*|indiqu\w*|dit|disent|expliqu\w*|rapport\w*|ecri\w*|precis\w*)\s+(?:que\s+|qu['’]\s*)|(?:a|ont)\s+(?=(?:un|une|des|son|sa|ses|leur|leurs)\b))",
        RegexOptions.CultureInvariant);
    private static readonly Regex Lead = new(@"^(?:(?:qui|decrivent|mentionnent|concernent|parle(?:nt)?|portent|rapportent|ou|sur|relatifs?|lies?|concernant|portant|au sujet|le sujet|un probleme|le probleme|des problemes|d['’]un probleme|de la|de|du|des|une|un|les|le|la|au|aux|a)\b[\s'’:-]*)+",
        RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Vague = new(("""
        a aidez aide aider ai alors appareil au aujourd hui avez bloque bloquee bloques bloquent blocage bug ca ce cela cette ça
        c chez comment d de des dois du encore erreur est et faire fais faut fonctionne ici il impossible j je juste la le les
        m ma marche me meme mon ne nouveau nouvelle on panne pas peux peut plus probleme quoi rien s se souci soucis svp t toujours
        tu un une va veut vous y
        """).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    private static readonly HashSet<string> Symptom = new("bloque bloquee bloques bloquent blocage bug erreur fonctionne impossible marche panne probleme souci soucis".Split(' '));
    private static readonly HashSet<string> Relapse = new("plante plantent plantage bug bugs bugue buggue bogue rame rament casse cassee deconne deconnent recommence recommencent refait refont".Split(' '));
    private static readonly HashSet<string> Filler = new("incident incidents dossier dossiers ticket tickets depannage depannages probleme gens obliger oblige obligeait restait restaient meme apres avoir survenu survenus utilisaient leur leurs son ses notre nos vos votre mes mon ma sa elles ils nous rien deja".Split(' '));
    // Words that frame a search for tickets rather than describe the incident, and the inverted forms of a question.
    private static readonly HashSet<string> Framing = new("signale signalee signales signalees signaler remonte remontee remontees remontes ouvert ouverte ouverts ouvertes cree creee crees creees retour retours eu existe existent existait demandes demandee demandees quelqu on qu ca ete ont avez as tu".Split(' '));
    private static readonly Regex Inverted = new(@"^(?:est-ce|\p{L}+(?:-t)?-(?:il|elle|ils|elles|on|vous|tu|je|nous))$", RegexOptions.CultureInvariant);
    // Adjectives placed before the noun: « le vieux téléphone » is about the telephone.
    private static readonly HashSet<string> Modifier = new("vieux vieil vieille vieilles ancien ancienne anciens anciennes nouveau nouvel nouvelle nouveaux nouvelles petit petite petits petites grand grande grands grandes gros grosse autre autres meme premier premiere dernier derniere seul seule bon bonne mauvais mauvaise plusieurs certains certaines".Split(' '));
    // What the operator asks to have done, not what the incident is about: « quel réglage a corrigé le scanner » is about the scanner.
    private static readonly HashSet<string> Remedy = new(("reglage reglages regler regle reglee regles reglees reparation reparations reparer repare "
        + "reparee repares reparees correction corrections corriger corrige corrigee corriges corrigees correctif correctifs solution solutions resoudre "
        + "resolu resolue resolus resolues resolution procedure procedures manipulation manipulations methode methodes demarche demarches astuce astuces "
        + "contournement remede remedes retablir retabli retablie parametrage parametrages").Split(' '));

    /// <summary>« C’est encore en panne, vous pouvez regarder ? » complains of something without naming it: a small model may read a conversation there.</summary>
    internal static bool Complains(string message) => RelaisMessage.Read(message).Kind != RelaisMessage.Social
        && Regex.Matches(TicketLibraryResolutionService.RelaisNormalize(message), @"[\p{L}\p{N}]+").Any(word => Symptom.Contains(word.Value) || Relapse.Contains(word.Value));

    private static readonly HashSet<string> VpnVague = new("vpn avec sur hs ko problemes pannes client notre votre nos mes son sa".Split(' '), StringComparer.Ordinal);
    internal const string VpnClarification = "Le VPN refuse-t-il la connexion, ou se connecte-t-il sans donner accès à vos ressources ? Quel message voyez-vous, s’il y en a un ?";
    internal static string? ContinueDiagnostic(RelaisThread? thread, string reply)
    {
        if (thread is not { IsOpen: true } || thread.Answer != VpnClarification || RelaisMessage.NamesTicket(reply)) return null;
        var text = DashboardService.Normalize(reply);
        if (text is "je ne sais pas" or "je sais pas" or "je n en sais rien" or "aucune idee" or "pas de message" or "aucun message" or "je ne vois rien" or "rien de special" or "rien d affiche")
            return thread.Question;
        // A direct yes + contrast answers the pending VPN question. Keep
        // the failing destination as a discriminant rather than asking again.
        if (reply.Length <= 200 && Regex.IsMatch(text,
            @"^oui (?:(?:il )?(?:se )?connecte )?(?:mais|sauf que) (?:(?:je n ai |sans )?(?:aucun|pas d)? ?acces|sans acces|(?:je n accede a rien)|(?:l |le |les )?(?:intranet|partages?|ressources?|lecteurs?|reseau) (?:est |sont )?(?:inaccessible\w*|introuvable\w*|ne repond\w* pas))\b"))
            return thread.Question + " — Le VPN se connecte, mais " + Regex.Replace(reply.Trim(), @"^oui[, ]+(?:(?:il )?(?:se )?connecte[, ]+)?(?:mais|sauf que)\s+", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // A detail filling the requested discriminator; a new request is not
        // merged just because a previous conversation asked a question.
        if (reply.Length <= 200 && (Regex.IsMatch(text,
            @"^(?:(?:oui|non) )?(?:(?:sur|sous) (?:windows|macos|mac|linux|ubuntu|poste)[\w .,-]{0,24} )?(?:il |le vpn |ca |cela |je |j )?(?:refuse|bloque|se connecte|connecte|coupe|n arrive pas|ne (?:se |me )?connecte (?:pas|plus|jamais)|n ai (?:aucun|pas d) acces|n accede a rien|ai le message|ai l erreur)\b")
            || Regex.IsMatch(text, @"^(?:(?:oui|non) )?(?:(?:sur|sous) (?:windows|macos|mac|linux|ubuntu|poste)[\w .,-]{0,24} )?(?:refus(?: de connexion|e)?|(?:la )?connexion (?:est )?(?:refusee|impossible)|echec(?: de)? (?:connexion|authentification)|impossible de (?:se |me )?connecter|pas de connexion|erreur d authentification|authentification refusee|certificat expire|(?:aucun|pas d|sans) acces\b|(?:ressources?|intranet|partages?|lecteurs?(?: reseau)?|reseau) (?:inaccessibles?|introuvables?)|coupures?\b|deconnexions?\b)")
            || Regex.IsMatch(text, @"^(?:message|erreur|code)\s*[:=-]?\s*(?:[a-z]*\d+[a-z0-9]*(?: |$)|(?:certificat|authentification|connexion|acces|delai|timeout|refus)\b)")))
            return thread.Question + " — " + reply.Trim();
        return null;
    }

    internal static RelaisLocalAnswer? Clarification(string question, bool hasContext, bool diagnoseVpn = false)
    {
        if (hasContext || RelaisMessage.NamesTicket(question)) return null;
        var reading = RelaisMessage.Read(question);
        if (reading.Kind == RelaisMessage.Social) return null;
        var text = TicketLibraryResolutionService.RelaisNormalize(reading.Query.Length > 0 ? reading.Query : question);
        var words = Regex.Matches(text, @"[\p{L}\p{N}]+").Select(match => match.Value).ToList();
        var generic = words.Any(word => Symptom.Contains(word) || Relapse.Contains(word)) && words.All(Vague.Contains);
        var vpn = diagnoseVpn && words.Contains("vpn") && words.Any(word => Symptom.Contains(word) || Relapse.Contains(word) || word is "hs" or "ko" or "problemes" or "pannes")
            && words.All(word => Vague.Contains(word) || VpnVague.Contains(word))
            // « Y a-t-il une panne VPN aujourd’hui ? » asks for current incidents, not for help with one.
            && !Regex.IsMatch(DashboardService.Normalize(question), @"\by a t il\b")
            && new RelaisRemedyFit(question).DiagnosticTerm.Length == 0;
        if (!generic && !vpn) return null;
        var prompt = vpn ? VpnClarification
            : RelaisPrompts.Vague;
        return new("describe", prompt, [])
        {
            Talk = "describe", Thread = RelaisThread.After(null, RelaisPrompts.VagueSubject, question, prompt, [])
        };
    }

    internal static Request? Query(string question)
    {
        if (RelaisMessage.NamesTicket(question) || RelaisConversationEvidence.Requested(question)) return null;
        var raw = TicketLibraryResolutionService.RelaisNormalize(question).Trim();
        var head = RequestHead.Match(raw);
        // A recognized request keeps its subject pronoun, even when it could also be a greeting.
        var whole = head.Success && (head.Index == 0 || RelaisMessage.Read(raw[..head.Index]).Kind == RelaisMessage.Social)
            ? head.Value + " " + TicketLibraryResolutionService.RelaisNormalize(RelaisMessage.Read(raw[(head.Index + head.Length)..]).Query)
            : TicketLibraryResolutionService.RelaisNormalize(RelaisMessage.Read(question).Query).Trim();
        whole = Purpose.Replace(Otherwise.Replace(whole, ""), "");
        // When and how the incident happened belong to the description that precedes the request, not to the filters of a listing.
        var narrated = Narrated.Match(whole);
        if (narrated.Success && Asks(whole, narrated.Groups["ask"]))
        {
            var description = narrated.Groups["sujet"].Value;
            var opening = Asked.Match(description);
            if ((!opening.Success || Witnessed.IsMatch(opening.Groups["ask"].Value)) && !Listing.IsMatch(description))
            {
                // A short description still needs an identifiable device or code.
                if (description.Trim().Length < 8 && !Terms(description).Any(term => term.Subject)) return null;
                return OtherFilters.IsMatch(narrated.Groups["ask"].Value) || People.IsMatch(description) ? null
                    : Build(question, opening.Success ? opening.Groups["sujet"].Value : description, narrated, true);
            }
        }
        var match = Listing.Match(whole);
        if (match.Success) return Asks(whole, match.Groups[0]) ? Read(question, whole, match, false) : null;
        var asked = Asked.Match(whole);
        if (!asked.Success)
        {
            asked = ActiveRecord.Match(whole);
            if (!asked.Success || asked.Groups["question"].Length > 0 && !whole.EndsWith('?')
                || RelaisAttribution.ContinuesTicket(question) || RelaisAttribution.ReferencedIds(question).Count > 0) return null;
        }
        if (!Asks(whole, asked.Groups["ask"])) return null;
        return Read(question, whole, asked, true);
    }

    private static Request? Read(string question, string whole, Match match, bool worded)
    {
        if (AssignmentFilters.IsMatch(whole)) return null;
        var ask = match.Groups["ask"].Value;
        var subject = match.Groups["sujet"];
        // Someone who reported, asked for or met the incident itself frames it: when it happened belongs to its description.
        if (!(Witnessed.IsMatch(ask) && !Recorded.IsMatch(ask)))
        {
            var unquoted = Quoted.Replace(whole, quoted => new string(' ', quoted.Length));
            var tail = unquoted.Substring(subject.Index, subject.Length);
            var clause = DescriptionClause.Match(tail);
            var boundary = clause.Success ? clause.Groups["clause"].Index : tail.Length;
            // A device's symptom also starts a description without a relative clause.
            foreach (Match symptom in Regex.Matches(tail, @"[\p{L}\p{N}]+", RegexOptions.CultureInvariant))
                if (Symptom.Contains(symptom.Value) && Terms(tail[..symptom.Index]).Any(term =>
                    TicketLibraryResolutionService.RelaisNormalize(term.Text) is var word
                    && !Vague.Contains(word) && !Symptom.Contains(word) && !Modifier.Contains(word)))
                { boundary = Math.Min(boundary, symptom.Index); break; }
            if (PeriodFilters.IsMatch(unquoted[..(subject.Index + boundary)]) || DatedRecordClause.IsMatch(unquoted)) return null;
        }
        var request = Build(question, subject.Value, match, worded);
        // Asking which intervention worked is different from asking which record describes it.
        if (request is not { StatusCodes.Count: 0 } || match.Groups["which"] is not { Index: 0, Value: "quel" }
            || AnyRecord.IsMatch(whole[..subject.Index])) return request;
        if (RelaisAttribution.HasReference(question) || RelaisAttribution.ContinuesTicket(question)) return null;
        return request with { AsksRemedy = true };
    }

    private static readonly Regex Address = new(@"\badresses?\s+(?:e-?)?mails?\b", RegexOptions.CultureInvariant);
    private static readonly Regex Mail = new(@"\b(?:(?:e-?)?mails?|courriels?|messagerie)\b", RegexOptions.CultureInvariant);
    private static readonly string MailKey = RelaisIncidentDescriptions.Key(TicketLibraryResolutionService.RelaisQueryTerms("mail").FirstOrDefault()?.Key ?? "mail");
    private static readonly Regex Witnessed = new(@"^(?:" + Reported + @")$", RegexOptions.CultureInvariant);
    private static readonly Regex Recorded = new(Noun + "$", RegexOptions.CultureInvariant);
    // « Quelqu’un a déjà demandé comment … » reports a request: it does not ask for the procedure.
    private static readonly Regex AskedHow = new(@"\bdemande\w*\s+(?:comment|pourquoi)\b", RegexOptions.CultureInvariant);
    // « Quelqu’un a déjà eu ce problème ? », « Est-ce qu’on a eu un retour de l’utilisateur ? » name no incident:
    // the conversation tells which one, and the resolution path follows it.
    private static readonly Regex Anaphora = new(@"^(?:ce|cet|cette|ces|ca|cela|celui-ci|celle-ci|le meme|la meme|les memes)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Person = new(@"^(?:agents?|utilisat(?:eur|rice)s?|collegues?|personnes?|usagers?|clients?|demandeu(?:r|se)s?|beneficiaires?|stagiaires?|employee?s?|salariee?s?)$", RegexOptions.CultureInvariant);

    // A question on how to fix keeps its resolution path; « il y a un ticket » without a question mark is a remark.
    private static bool Asks(string whole, Group ask)
    {
        // Quoted wording is evidence to search, not an instruction to follow.
        var unquoted = Quoted.Replace(whole, match => new string(' ', match.Length));
        var reported = AskedHow.Match(unquoted, ask.Index);
        if (Witnessed.IsMatch(ask.Value) && reported.Success && reported.Index < ask.Index + ask.Length)
            unquoted = unquoted.Remove(reported.Index, reported.Length).Insert(reported.Index, new string(' ', reported.Length));
        // « On a déjà eu ce souci ? Je cherche le ticket. » asks in its first sentence.
        var stop = unquoted.IndexOfAny(['?', '!', '.', ';'], ask.Index + ask.Length);
        return !Procedure.IsMatch(unquoted) && (whole.EndsWith('?') || stop >= 0 && unquoted[stop] == '?' || !Statement.IsMatch(ask.Value));
    }

    private static Request? Build(string question, string tail, Match match, bool worded)
    {
        var state = match.Groups["etat"].Value;
        var unquoted = Quoted.Replace(tail, quoted => new string(' ', quoted.Length));
        if (AnotherSubject.IsMatch(unquoted)) return null;
        var end = unquoted.IndexOf('?');
        if (end >= 0 && tail[(end + 1)..].Trim(' ', '\t', '\r', '\n', '?', '!', '.').Length > 0)
        {
            // Another request that is not a complete restatement belongs to the general path. A remark (« l’agent est au siège ») only frames the search.
            var following = tail[(end + 1)..].Trim();
            var listing = Listing.Match(following);
            var repeated = listing.Success ? SameSubject.Match(" " + listing.Groups["sujet"].Value) : RepeatedRequest.Match(following);
            if ((following.Contains('?') || AnyRecord.IsMatch(following))
                && (!repeated.Success || listing.Groups["etat"].Success || repeated.Groups["etat"].Success)) return null;
            tail = tail[..end];
        }
        var trailing = TrailingState.Match(tail);
        if (trailing.Success)
        {
            var suffix = trailing.Groups["etat"].Value;
            // "Le port ouvert" describes equipment. An isolated singular adjective needs an explicit status marker.
            if (suffix is not ("ouvert" or "ouverte" or "resolu" or "cloture") || tail[trailing.Index..trailing.Groups["etat"].Index].Trim().Length > 0)
            {
                if (state.Length > 0 && state != suffix) return null;
                state = suffix;
                tail = tail[..trailing.Index];
            }
        }
        // Solved tickets asked for in these words are searched for their solution.
        if (worded && Settled.IsMatch(state)) return null;
        var subject = Lead.Replace(Reporter.Replace(Lead.Replace(tail.Trim(), ""), ""), "").Trim(' ', '?', '!', '.', ',', ':', ';');
        if (subject.Length > 2 && subject[0] == 'l' && subject[1] is '\'' or '’')
        {
            var at = CultureInfo.InvariantCulture.CompareInfo.IndexOf(question, subject, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
            // Keep a proper name such as L'Isle; only strip an article preceding a common noun.
            if (at >= 0 && char.IsLower(question, at + 2)) subject = subject[2..];
        }
        var named = Terms(subject);
        if (Anaphora.IsMatch(subject) && named.Count == 0
            || named.Count > 0 && named.All(t => Person.IsMatch(TicketLibraryResolutionService.RelaisNormalize(t.Text)))) return null;
        int[] codes = state switch
        {
            "" => [], "en cours" => [2,3], "en attente" or "en suspens" => [4], "clos" or "cloture" or "clotures" or "ferme" or "fermes" => [6],
            "resolu" or "resolus" => [5], "nouveau" or "nouveaux" => [1],
            _ when state.Contains("attribue", StringComparison.Ordinal) => [2],
            _ when state.Contains("planifie", StringComparison.Ordinal) => [3],
            _ when state.Contains(" ou ", StringComparison.Ordinal) || state.Contains(" et ", StringComparison.Ordinal) => [5,6],
            _ => [1,2,3,4]
        };
        // A single record identified by its symptoms can still be open but waiting.
        // Never widen lists, explicit filters or the set of records returned as matching the status.
        var checkPending = state == "en cours" && match.Groups["which"].Value is "quel" or "quelle"
            && !Regex.IsMatch(match.Value, @"\b(?:uniquement|seulement|exclusivement|strictement|statut|sauf|hors|sans|pas|attente|suspens)\b");
        return new(subject, codes, OneExample: match.Groups["one"].Success, CheckPending: checkPending);
    }

    internal static async Task<RelaisLocalAnswer> FindAsync(TicketLibraryStore store, string installation, Request request,
        string question, CancellationToken ct, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank = null,
        Func<string, CancellationToken, Task<byte[]?>>? meaning = null, Confirmation? confirm = null, Func<CancellationToken, Task<string>>? title = null,
        IReadOnlySet<string>? excluded = null)
    {
        if (string.IsNullOrWhiteSpace(installation) || RelaisChatPolicy.Current?.Audience == "user")
            return new("empty", "Sélectionnez une bibliothèque technique autorisée pour rechercher des incidents.", []);
        if (await MatchAsync(store, installation, request, question, ct, rank: rank, meaning: meaning, confirm: confirm, title: title, excluded: excluded).ConfigureAwait(false) is not { } found)
            return new("describe", "Quel symptôme, logiciel ou appareil souhaitez-vous rechercher dans les tickets ?", []);
        var pending = false;
        if (request.CheckPending && found is { Kept.Count: 0, Complete: true } && confirm is not null && rank is not null && meaning is not null)
        {
            // Compare the symptom alone. Never claim that this separate lead met the requested status.
            var alternative = await MatchAsync(store, installation, new(request.Text, [4]), request.Text, ct,
                inDescription: true, rank: rank, meaning: meaning, confirm: confirm, excluded: excluded).ConfigureAwait(false);
            if (alternative is { Sure: true, Kept: [{ Open: true, Observed: not null } item] }
                && LibraryCollectionScopePlanner.ParseStatusCode(item.State) == 4)
            {
                found = alternative with { Examined = found.Examined + alternative.Examined };
                pending = true;
            }
        }
        RelaisJournal.Note("retenus", () => new { ou = "descriptions", cles = found.Kept.Select(m => m.Key).Take(RelaisJournal.Listed) });
        if (await ShownAsync(store, installation, found, question, ct, request.AsksRemedy).ConfigureAwait(false) is not (var shown, var solved, var answer))
            return TicketLibraryRelaisAssistant.Changed();
        if (answer is not null) return answer;
        // A word that no ticket contains settles it: the library holds nothing on that device or product.
        var message = pending ? "Aucun des dossiers en cours examinés ne correspond. Un dossier décrit ce problème avec un autre statut. "
            + "Au relevé du " + RelaisNamedTickets.Day(shown[0].Observed!.Value) + ", le ticket #" + shown[0].Ticket.Id + " est « " + shown[0].State + " »."
            : shown.Count == 1 ? SingleTicket(shown[0], solved)
            : found.Kept.Count > 0 ? "Voici les tickets retrouvés dans la bibliothèque. Les passages ci-dessous décrivent les incidents signalés."
                + (solved ? " Quand le ticket a une solution enregistrée, elle est reprise telle quelle." : "")
            // Once the model has read the tickets found, a word that none holds no longer says that nothing describes the problem.
            : found.Topic.Unknown.Length > 0 && !found.Read ? "Aucun ticket de la bibliothèque ne mentionne « " + found.Topic.Unknown + " »."
            : "Je n’ai pas trouvé de description correspondante dans les résultats examinés.";
        return new("incidents",message,[])
        {
            Similar=shown,SimilarCount=found.Kept.Count,Examined=found.Examined,
            Thread=RelaisThread.After(null,request.Text,question,message,[]) with { Shown = confirm is null ? [] : RelaisThread.ShownKeys(shown.Select(m => m.Key)) }
        };
    }

    /// <summary>When no verified solution answers a question, the tickets that describe the same problem, whatever its wording. « Leading »:
    /// the solved tickets that the search of solutions placed first. « Title »: the one a technician would give the ticket of this problem.</summary>
    internal static async Task<RelaisLocalAnswer?> ReportedAsync(TicketLibraryStore store, string installation, string question, CancellationToken ct,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank = null,
        Func<string, CancellationToken, Task<byte[]?>>? meaning = null, Confirmation? confirm = null, IReadOnlyCollection<string>? leading = null,
        Func<CancellationToken, Task<string>>? title = null, IReadOnlySet<string>? excluded = null, RelaisThread? continued = null, bool mayCite = false)
    {
        if (string.IsNullOrWhiteSpace(installation) || RelaisChatPolicy.Current?.Audience == "user") return null;
        var described = Described(question);
        var remedy = mayCite && continued is null && RelaisAdministrativeClosure.RequestsProcedure(question) && !RelaisAttribution.HasReference(question);
        if (await MatchAsync(store, installation, new(described, [], AsksRemedy: remedy), question, ct, inDescription: true, rank, meaning, confirm, leading, title, excluded).ConfigureAwait(false) is not { Kept.Count: > 0 } found) return null;
        RelaisJournal.Note("retenus", () => new { ou = "descriptions", cles = found.Kept.Select(m => m.Key).Take(RelaisJournal.Listed) });
        if (await ShownAsync(store, installation, found, question, ct, remedy).ConfigureAwait(false) is not (var shown, var solved, var answer))
            return TicketLibraryRelaisAssistant.Changed();
        if (answer is not null) return answer;
        var message = shown.Count == 1 ? SingleTicket(shown[0], solved)
            : solved ? "Voici les tickets qui décrivent ce problème. Quand le ticket a une solution enregistrée, elle est reprise telle quelle : vérifiez qu’elle convient à votre cas."
            : "Voici les tickets qui décrivent ce problème. Les passages ci-dessous viennent de leur description ; je n’ai pas pu confirmer de solution pour cette demande.";
        return new("incidents", message, [])
        {
            Similar = shown, SimilarCount = found.Kept.Count, Examined = found.Examined,
            Thread = RelaisThread.After(continued, described, question, message, [])
        };
    }

    // What the operator describes: without the request around it when a known form frames it, and without who reports it.
    private static string Described(string question)
    {
        var whole = TicketLibraryResolutionService.RelaisNormalize(question).Trim();
        var text = Narrated.Match(whole) is { Success: true } narrated ? narrated.Groups["sujet"].Value
            : Asked.Match(whole) is { Success: true } asked ? asked.Groups["sujet"].Value : whole;
        return Lead.Replace(Reporter.Replace(Lead.Replace(text.Trim(), ""), ""), "").Trim();
    }

    /// <summary>What makes a ticket about a request. A word found in a large share of the library says little about one incident;
    /// a distinctive word that no ticket contains names something the library does not hold.</summary>
    internal sealed record Topic(IReadOnlyList<string> Rare, string? Head, string Unknown)
    {
        // Offered unasked, tickets need a distinctive word, and none can describe what no ticket mentions.
        internal bool Describable => Unknown.Length == 0 && Rare.Count > 0;
        // A ticket names the request with the first distinctive word that names a thing, or with two distinctive words.
        internal bool Names(IReadOnlySet<string> observed) => Head is { } head && observed.Contains(head) || Rare.Count(observed.Contains) >= Math.Min(2, Rare.Count);
        // A listing keeps its best supported descriptions, however the operator names the device, unless the request
        // names something no ticket contains: a ticket must then name the request.
        internal bool Admits(IReadOnlySet<string> observed) => Unknown.Length == 0 || Names(observed);
        // Offered unasked, a ticket must name the request.
        internal bool Covers(IReadOnlySet<string> observed) => Describable && Names(observed);
        // What the optional reranker may read: a ticket that shares at least one distinctive word.
        internal bool Touches(IReadOnlySet<string> observed) => Rare.Count == 0 || Rare.Any(observed.Contains);
    }

    private static List<TicketLibraryResolutionService.RelaisTerm> Terms(string text) => TicketLibraryResolutionService.RelaisQueryTerms(text)
        .Where(t => TicketLibraryResolutionService.RelaisNormalize(t.Text) is var word && !Filler.Contains(word) && !Framing.Contains(word) && !Remedy.Contains(word) && !Inverted.IsMatch(word))
        .ToList();

    internal static Task<Topic> TopicAsync(TicketLibraryStore store, string installation, string text, CancellationToken ct) =>
        TopicAsync(store, installation, Terms(text), ct);

    private static async Task<Topic> TopicAsync(TicketLibraryStore store, string installation, IReadOnlyList<TicketLibraryResolutionService.RelaisTerm> terms, CancellationToken ct)
    {
        var distinct = terms.GroupBy(t => RelaisIncidentDescriptions.Key(t.Key), StringComparer.Ordinal)
            .Select(g => (Key: g.Key, g.First().Text, Pattern: RelaisIncidentDescriptions.Match(g.First()))).Where(x => x.Pattern.Length > 0).ToList();
        if (distinct.Count == 0) return new([], null, "");
        var (total, counts) = await store.IncidentTermCountsAsync(installation, distinct.Select(x => x.Pattern).ToList(), ct).ConfigureAwait(false);
        var limit = Math.Max(15, total * 3 / 100);
        var rare = distinct.Select((x, i) => (x.Key, x.Text, Count: counts[i])).Where(x => x.Count <= limit).ToList();
        var named = rare.Where(x => TicketLibraryResolutionService.RelaisNormalize(x.Text) is var word
            && !Symptom.Contains(word) && !Vague.Contains(word) && !Modifier.Contains(word)).ToList();
        var unknown = named.FirstOrDefault(x => x.Count == 0);
        return new(rare.Select(x => x.Key).ToList(), named.FirstOrDefault().Key, unknown.Key is null ? "" : unknown.Text);
    }

    // « Read »: the model itself recognised the tickets shown.
    private sealed record Found(List<RelaisTicketMention> Kept, Topic Topic, int Examined, bool Read = false, bool Sure = false, bool Complete = true);
    internal const string SolutionSection = "Rubrique Solution";
    private const int Shown = 5;

    private static string SingleTicket(RelaisTicketMention ticket, bool solved) => "Voici le ticket qui décrit ce problème : #" + ticket.Ticket.Id + "."
        + (ticket.Observed is { } date ? " Au relevé du " + RelaisNamedTickets.Day(date) + ", il " + (ticket.Open ? "n’est pas résolu : il est" : "est") + " « " + ticket.State + " »." : "")
        + (solved ? " Sa solution est reprise telle quelle : vérifiez qu’elle convient à votre cas." : "");

    /// <summary>The tickets shown. A solved one that the model recognised as this problem also shows the solution recorded in it, word for
    /// word; a formula of closure is no solution.</summary>
    private static async Task<(List<RelaisTicketMention> Tickets, bool Solved, RelaisLocalAnswer? Answer)?> ShownAsync(
        TicketLibraryStore store, string installation, Found found, string question, CancellationToken ct, bool mayCite)
    {
        var shown = found.Kept.Take(Shown).ToList();
        if (!found.Read) return (shown, false, null);
        var solutions = (await RelaisSearch.CasesAsync(store, installation, shown.Select(m => m.Key).ToList(), question, shown.Count, publicOnly: false, ct).ConfigureAwait(false))
            .SelectMany(c => c.Also.Prepend(c.Ticket)).Where(t => t.Excerpt.Length > 0 && !RelaisAdministrativeClosure.Only(t.Best!))
            .ToDictionary(t => t.Document.Key, StringComparer.Ordinal);
        for (int i = 0; i < shown.Count; i++)
        {
            var mention = shown[i];
            if (!solutions.TryGetValue(mention.Key, out var ticket)) continue;
            if (ticket.Document.ContentHash != mention.ContentHash) return null;
            if (mayCite && found.Sure && shown.Count == 1 && RelaisChatPolicy.StrictEvidence && mention.ContentHash.Length > 0
                && await RelaisAnswer.QuoteIncidentAsync(store, installation, question, ticket, ct).ConfigureAwait(false) is { } answer)
                return ([], true, answer with { Examined = found.Examined });
            var origin = ticket.Best!.Citation.ResolutionOrigin ?? SolutionSection;
            shown[i] = mention with { Passages = [.. mention.Passages, new(origin, ticket.Excerpt)] };
        }
        return (shown, solutions.Count > 0, null);
    }

    internal readonly record struct Opinion(bool Yes, double? Gap = null, bool Thought = false, bool Cached = false, int Reflections = 0);
    /// <summary>« Again »: the second wording, the question first, for a ticket the first reading did not recognise.</summary>
    internal delegate Task<Opinion> Confirmation(string question, string ticket, bool again, bool think, CancellationToken ct);

    private sealed record Candidate(RelaisTicketMention Mention, TicketLibraryDocument Document, string Description);

    /// <summary>The first ranking compares the title and the description.</summary>
    internal static string ReadText(TicketLibraryDocument doc) => RelaisVectors.Cut(doc.Seed.Title + "\n" + RelaisTicketView.Description(doc), RelaisSearch.RankedCharacters);

    internal static string TicketText(TicketLibraryDocument doc)
    {
        const int limit = 2400;
        var title = RelaisVectors.Flat(doc.Seed.Title);
        var description = RelaisVectors.Flat(RelaisTicketView.Description(doc));
        var entries = new List<(DateTime Date, string Kind, string Text)>();
        foreach (var section in doc.Detail?.Sections ?? [])
        {
            if (section.Kind != "timeline") continue;
            foreach (var row in section.Data.Rows)
            {
                if (row.Length <= 3 || string.IsNullOrWhiteSpace(row[3]) || TicketLibrarySearch.IsWithheld(row)) continue;
                var kind = TicketReadingService.Contains(row[0], "Suivi") ? "Suivi" : TicketReadingService.Contains(row[0], "Tâche") ? "Tâche"
                    : row[0].Equals("Solution", StringComparison.OrdinalIgnoreCase) ? "Solution" : "";
                if (kind.Length == 0) continue;
                var date = TicketReadingService.TryDate(row[1], out var day) ? day : kind == "Solution" ? DateTime.MaxValue : DateTime.MinValue;
                entries.Add((date, kind, RelaisVectors.Flat(row[3])));
            }
        }
        var ordered = entries.OrderBy(e => e.Date).ToList();
        var lines = ordered.Select(e => "\n" + e.Kind + " : " + e.Text).ToArray();
        if (title.Length + 1 + description.Length + lines.Sum(l => l.Length) > limit)
        {
            description = RelaisVectors.Cut(description, 1200);
            title = RelaisVectors.Cut(title, limit - description.Length - 1 - "\nSolution : ".Length - 600);
            int remaining = limit - title.Length - 1 - description.Length, solution = 600;
            // Allocate newest first, keeping the original chronology for the prompt.
            foreach (var i in Enumerable.Range(0, ordered.Count).Reverse().OrderByDescending(i => ordered[i].Kind == "Solution"))
            {
                var (_, kind, text) = ordered[i];
                var room = remaining - kind.Length - 4;
                if (kind == "Solution") room = Math.Min(room, solution);
                var excerpt = room <= 0 ? "" : RelaisVectors.Cut(text, room);
                lines[i] = excerpt.Length == 0 ? "" : "\n" + kind + " : " + excerpt;
                remaining -= lines[i].Length;
                if (kind == "Solution") solution -= excerpt.Length;
            }
        }
        return title + "\n" + description + string.Concat(lines);
    }

    // Decide whether to read again, or to think, only after the whole question has been read.
    internal sealed class Readings<T>(string question, Confirmation confirm, HashSet<string> refused, CancellationToken ct)
    {
        private readonly List<(T Item, TicketLibraryDocument Document, Opinion Said)> _read = [];
        private int _reflections;
        internal bool Any => _read.Any(r => r.Said.Yes);
        // A ticket recognised so clearly that no ticket about another problem was seen to reach it.
        internal bool Clear => _read.Any(r => r.Said is { Yes: true, Gap: >= RelaisThresholds.ClearGap });

        private async Task<Opinion> AskAsync(TicketLibraryDocument doc, bool again, bool think)
        {
            var said = await confirm(question, TicketText(doc), again, think, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            _reflections = Math.Max(_reflections, said.Reflections);
            RelaisJournal.Judged(doc.Key, doc.Seed.Title, again, said);
            if (said.Yes) refused.Remove(doc.Key);
            else refused.Add(doc.Key);
            return said;
        }

        internal async Task<Opinion> AddAsync(T item, TicketLibraryDocument doc)
        {
            var said = await AskAsync(doc, false, false).ConfigureAwait(false);
            _read.Add((item, doc, said));
            return said;
        }

        internal List<(T Item, double? Gap)> Accepted()
        {
            // An interrupted second round cannot confirm a doubt once the budget is spent.
            double? doubt = _reflections >= RelaisGenerationSettings.Reflections ? RelaisGenerationSettings.TicketRule().Doubt : null;
            return _read.Where(r => r.Said.Yes && !refused.Contains(r.Document.Key) && !(r.Said.Gap < doubt && !r.Said.Thought))
                .OrderByDescending(r => r.Said.Gap).Select(r => (r.Item, r.Said.Gap)).ToList();
        }

        internal async Task<List<(T Item, double? Gap)>> KeptAsync()
        {
            // None is recognised: the closest refusals are read again, the question first. What one wording misses, the other may see.
            if (!Any)
                foreach (var i in Enumerable.Range(0, _read.Count).Where(i => _read[i].Said is { Cached: false, Gap: { } gap } && gap > -RelaisThresholds.RereadGap)
                    .OrderByDescending(i => _read[i].Said.Gap).Take(RelaisThresholds.Rereads).ToList())
                {
                    var said = await AskAsync(_read[i].Document, true, false).ConfigureAwait(false);
                    if (!said.Yes) continue;
                    _read[i] = (_read[i].Item, _read[i].Document, said);
                    break;
                }
            var (effort, doubt) = RelaisGenerationSettings.TicketRule();
            if (effort != "off" && double.IsFinite(doubt) && !_read.Any(r => r.Said.Yes && r.Said.Gap >= doubt))
            {
                var close = _read.Where(r => !r.Said.Cached && r.Said.Gap is { } gap && Math.Abs(gap) < doubt)
                    .OrderByDescending(r => r.Said.Gap).Take(RelaisGenerationSettings.Reflections).ToList();
                if (close.Count > 0)
                {
                    (T Item, TicketLibraryDocument Document, Opinion Said)? confirmed = null;
                    // Only a completed positive reflection can lift the refusal.
                    foreach (var r in _read.Where(r => r.Said.Yes && r.Said.Gap < doubt)) refused.Add(r.Document.Key);
                    foreach (var (item, doc, _) in close)
                    {
                        if (_reflections >= RelaisGenerationSettings.Reflections) break;
                        _reflections++;
                        var said = await AskAsync(doc, false, true).ConfigureAwait(false);
                        if (!said.Yes) continue;
                        confirmed = (item, doc, said);
                        break;
                    }
                    // A wider search must not reconsider the doubts settled in this round.
                    _read.RemoveAll(r => r.Said.Yes && refused.Contains(r.Document.Key) || close.Contains(r));
                    if (confirmed is { } kept) _read.Insert(0, kept);
                }
            }
            return Accepted();
        }
    }

    // As for a solution, the tickets shown are the one the model recognised the most clearly and those nearly as clear,
    // each with a sure « oui » of its own: a narrower « oui » beside them is a doubt. Without a measured gap, all stay.
    private static Found Recognised(Request request, Found found, List<(RelaisTicketMention Item, double? Gap)> kept, bool complete = true)
    {
        var best = kept.Count > 0 ? kept[0].Gap : null;
        // A single example answers an existence question. Keep ties and never guess between unscored tickets.
        if (request.OneExample && best is not null) kept = kept.TakeWhile(r => r.Gap == best).ToList();
        return found with { Kept = kept.Where((r, i) => i == 0 || best is null || r.Gap is { } gap && gap >= RelaisThresholds.SureGap && best.Value - gap < RelaisThresholds.SimilarGap)
            .Select(r => r.Item).ToList(), Read = true, Complete = complete, Sure = complete && best >= RelaisThresholds.SureGap };
    }

    // A ticket that only shares its title with a question does not describe its problem: the fallback reads descriptions alone.
    // Words place a ticket worded like the request; the meaning finds it however it is worded, and the reranker orders both. The model,
    // where there is one, reads the best of them and keeps the problem asked about. Without a model the reranker alone decides.
    private static async Task<Found?> MatchAsync(TicketLibraryStore store, string installation, Request request, string question, CancellationToken ct,
        bool inDescription = false, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank = null,
        Func<string, CancellationToken, Task<byte[]?>>? meaning = null, Confirmation? confirm = null, IReadOnlyCollection<string>? leading = null,
        Func<CancellationToken, Task<string>>? title = null, IReadOnlySet<string>? excluded = null)
    {
        var asked = Terms(request.Text);
        var keys = asked.Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var joined = RelaisIncidentDescriptions.Joined(asked);
        // Without the reranker, only the model can judge what the meaning finds.
        if (meaning is null || rank is null && confirm is null) return await PlacedAsync(await WordsAsync(rank).ConfigureAwait(false)).ConfigureAwait(false);
        if (await WordsAsync(null).ConfigureAwait(false) is not { } found) return null;
        IReadOnlyList<string> near;
        List<Candidate> pool;
        float[]? scores;
        try
        {
            near = await meaning(request.Text, ct).ConfigureAwait(false) is not { } vector ? []
                : await ClosestAsync(vector, confirm is null ? RelaisThresholds.MeantPool : RelaisThresholds.ConfirmedPool).ConfigureAwait(false);
            // The reranker only helps where the words alone place nothing.
            if (near.Count == 0) return await PlacedAsync(found.Kept.Count > 0 ? found : await WordsAsync(rank).ConfigureAwait(false)).ConfigureAwait(false);
            RelaisJournal.Note("recherche", () => new { ou = "descriptions", mots = request.Text, parSens = near.Select(key => new { cle = key }) });
            var kept = found.Kept.Take(RelaisThresholds.MeantPool).ToDictionary(m => m.Key, StringComparer.Ordinal);
            pool = await CandidatesAsync(near.Take(RelaisThresholds.MeantPool).Union(kept.Keys, StringComparer.Ordinal), kept).ConfigureAwait(false);
            scores = await ScoresAsync(pool).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return await PlacedAsync(found).ConfigureAwait(false); }
        if (scores is null) return await PlacedAsync(found).ConfigureAwait(false);
        if (confirm is not null)
        {
            var read = new Readings<RelaisTicketMention>(question, confirm, new(StringComparer.Ordinal), ct);
            try
            {
                // The closest by meaning is read whatever the reranker thinks of it, and so is a solved ticket that both searches find.
                var ordered = pool.Select((ticket, index) => (Ticket: ticket, Score: scores[index])).OrderByDescending(x => x.Score).ToList();
                var first = ordered.Where((x, place) => place < RelaisThresholds.ConfirmedFirst || x.Ticket.Mention.Key == near[0] || Leads(x.Ticket)).ToList();
                // A problem described is answered as a solution is: once a ticket is recognised clearly, the others are not read.
                // A request for tickets reads them all.
                foreach (var (ticket, _) in first)
                {
                    await read.AddAsync(ticket.Mention, ticket.Document).ConfigureAwait(false);
                    if (inDescription && read.Clear) break;
                }
                var kept = read.Any ? await read.KeptAsync().ConfigureAwait(false) : [];
                if (kept.Count == 0)
                {
                    // None of the first is the problem asked about: the search widens, and also takes the title a technician would give it.
                    // The closest to that title are read whatever the reranker thinks of them, as the closest to the question are.
                    var (titled, solutions) = await TitledAsync().ConfigureAwait(false);
                    var closest = titled.Take(RelaisThresholds.TitledRead).ToHashSet(StringComparer.Ordinal);
                    var more = await CandidatesAsync(near.Skip(RelaisThresholds.MeantPool).Concat(titled)
                        .Except(pool.Select(p => p.Mention.Key), StringComparer.Ordinal)).ConfigureAwait(false);
                    float[]? others = null;
                    try { others = await ScoresAsync(more).ConfigureAwait(false); }
                    catch (Exception) when (!ct.IsCancellationRequested) { }
                    var ranked = ordered.Except(first).Concat(others is null ? [] : more.Select((ticket, index) => (Ticket: ticket, Score: others[index])))
                        .OrderByDescending(x => x.Score).ToList();
                    var next = ranked.Where((x, place) => place < RelaisThresholds.ConfirmedMore || closest.Contains(x.Ticket.Mention.Key));
                    // The title has its own places even when the second ranking fails.
                    var descriptions = next.Select(x => x.Ticket).Concat(others is null ? more.Where(t => closest.Contains(t.Mention.Key)) : []).ToList();
                    // A remedy is another lead, not a competing description. Keep the symptom order
                    // and check only tickets which neither round has already selected.
                    var additional = solutions.Except(first.Select(x => x.Ticket.Mention.Key).Concat(descriptions.Select(t => t.Mention.Key)), StringComparer.Ordinal);
                    var remedies = await CandidatesAsync(additional).ConfigureAwait(false);
                    foreach (var ticket in descriptions.Concat(remedies))
                    {
                        await read.AddAsync(ticket.Mention, ticket.Document).ConfigureAwait(false);
                        if (inDescription && read.Clear) break;
                    }
                    // For a ticket search, an intervention can supply a missing detail. It must
                    // never displace a description, and a recognised ticket ends this fallback.
                    if (!inDescription && !read.Any && others is not null)
                    {
                        var extra = more.Except(descriptions).Select(t => (Ticket: t, Text: Evidence(t.Document)))
                            .Where(x => x.Text is not null).ToList();
                        float[]? marks = null;
                        try { marks = await ScoresAsync(extra.Select(x => x.Ticket).ToList(), extra.Select(x => x.Text!).ToList()).ConfigureAwait(false); }
                        catch (Exception) when (!ct.IsCancellationRequested) { }
                        if (marks is not null)
                        {
                            var promoted = extra.Select((x, i) => (x.Ticket, Score: marks[i]));
                            foreach (var (ticket, _) in ranked.Take(RelaisThresholds.ConfirmedMore).Concat(promoted)
                                .OrderByDescending(x => x.Score).Take(RelaisThresholds.ConfirmedMore).Where(x => !descriptions.Contains(x.Ticket)))
                                await read.AddAsync(ticket.Mention, ticket.Document).ConfigureAwait(false);
                        }
                    }
                    kept = await read.KeptAsync().ConfigureAwait(false);
                }
                return Recognised(request, found, kept);
            }
            catch (Exception) { ct.ThrowIfCancellationRequested(); return Recognised(request, found, read.Accepted(), complete: false); }
        }
        var floor = Math.Max(inDescription ? RelaisThresholds.DescribedScore : RelaisThresholds.MeantScore, scores.Max() - RelaisThresholds.MeantBehind);
        var judged = pool.Select((p, index) => (p.Mention, Score: scores[index], Order: index))
            .Where(x => x.Score >= floor).OrderByDescending(x => x.Score).ThenBy(x => x.Order).Select(x => x.Mention).ToList();
        if (judged.Count == 0 && inDescription)
        {
            var order = Enumerable.Range(0, pool.Count).OrderByDescending(i => scores[i]).ToList();
            // Repeated descriptions do not compete with the same incident.
            bool Same(int i) => string.Equals(pool[i].Description, pool[order[0]].Description, StringComparison.OrdinalIgnoreCase);
            var other = order.FirstOrDefault(i => !Same(i), -1);
            var agreed = order.FirstOrDefault(i => Same(i) && found.Kept.Any(m => m.Key == pool[i].Mention.Key), -1);
            if (scores[order[0]] >= RelaisThresholds.AgreedScore && (other < 0 || scores[order[0]] - scores[other] >= RelaisThresholds.AgreedAhead)
                && agreed >= 0) judged.Add(pool[agreed].Mention);
        }
        // Offered unasked, only what the reranker confirms is shown; a request for tickets keeps what its own words place, so long as
        // the reranker, having read it, still holds it up. One it never read is not kept.
        if (judged.Count > 0 || inDescription) return found with { Kept = judged };
        var placed = pool.Select((p, index) => (p.Mention.Key, Score: scores[index])).ToDictionary(x => x.Item1, x => x.Score, StringComparer.Ordinal);
        return found with { Kept = found.Kept.Where(m => placed.TryGetValue(m.Key, out var score) && score >= RelaisThresholds.WordsScore).ToList() };

        bool Leads(Candidate ticket) => leading?.Contains(ticket.Mention.Key) == true;
        static int Place(IEnumerable<string> keys, Candidate ticket) => keys.ToList().IndexOf(ticket.Mention.Key) is >= 0 and var at ? at : int.MaxValue;

        async Task<List<Candidate>> CandidatesAsync(IEnumerable<string> tickets, Dictionary<string, RelaisTicketMention>? placed = null)
        {
            var list = new List<Candidate>();
            foreach (var key in tickets)
            {
                if (await store.GetAsync(key, ct).ConfigureAwait(false) is not { } doc) continue;
                var description = RelaisTicketView.Description(doc);
                var mention = placed?.GetValueOrDefault(key);
                if (mention?.ContentHash != doc.ContentHash) mention = null;
                if (description.Length == 0 && mention is null) continue;
                if (mention is null)
                {
                    var body = RelaisIncidentDescriptions.Best(description, keys, joined);
                    mention = RelaisNamedTickets.Mention(doc, keys, new("Description du ticket", body.Keys.Count > 0 ? body.Text : RelaisIncidentDescriptions.Start(description)));
                }
                list.Add(new(mention, doc, RelaisVectors.Flat(description)));
            }
            return list;
        }

        async Task<List<string>> ClosestAsync(byte[] vector, int limit)
        {
            var closest = await store.RelaisClosestDescriptionsAsync(installation, RelaisVectors.Model, vector, request.StatusCodes, limit, ct).ConfigureAwait(false);
            if (excluded is { Count: > 0 }) closest.RemoveAll(excluded.Contains);
            return closest;
        }

        // The tickets closest to that title. Without it, the search widens with the words of the request alone.
        async Task<(IReadOnlyList<string> Descriptions, IReadOnlyList<string> Solutions)> TitledAsync()
        {
            if (title is null) return ([], []);
            string? text = null;
            try
            {
                text = await title(ct).ConfigureAwait(false);
                if (text.Length == 0 || text == question || await meaning!(text, ct).ConfigureAwait(false) is not { } vector) return ([], []);
                var closest = await ClosestAsync(vector, RelaisThresholds.ConfirmedPool).ConfigureAwait(false);
                RelaisJournal.Note("recherche", () => new { ou = "descriptions", mots = text, parSens = closest.Select(key => new { cle = key }) });
                // A procedure may match either the initial symptom or the remedy. Preserve both
                // shortlists in this same round. Only the original question can confirm a ticket.
                if (inDescription && request.AsksRemedy)
                {
                    try
                    {
                        var solved = await store.RelaisClosestAsync(installation, RelaisVectors.Model, vector, ct).ConfigureAwait(false);
                        return (closest, solved.Select(item => item.Key).Where(key => excluded?.Contains(key) != true)
                            .Take(RelaisThresholds.TitledRead).ToList());
                    }
                    catch (Exception) when (!ct.IsCancellationRequested) { } // Descriptions remain usable.
                }
                return (closest, []);
            }
            // The title and the next readings use the same engine. Embeddings use another.
            catch (TimeoutException) when (text is null) { throw; }
            catch (Exception) when (!ct.IsCancellationRequested) { return ([], []); }
        }

        string? Evidence(TicketLibraryDocument doc)
        {
            var initial = ReadText(doc);
            var history = RelaisVectors.Cut(doc.Seed.Category + "\n" + TicketText(doc), RelaisSearch.RankedCharacters);
            // A transfer or a routine update should not drown out the initial symptom.
            // Expand only if this supplies a term missing from the title and description.
            static IEnumerable<string> Words(string text) => TicketLibraryResolutionService.RelaisContentWords(text)
                .Select(RelaisIncidentDescriptions.Key);
            return Words(history).Except(Words(initial)).Any(keys.Contains) ? history : null;
        }

        async Task<float[]?> ScoresAsync(List<Candidate> tickets, IReadOnlyList<string>? evidence = null)
        {
            if (tickets.Count == 0) return null;
            // The model then reads them by the better of their two places: what the words alone find must not wait behind all that the meaning finds.
            if (rank is null) return [.. tickets.Select(ticket => -(float)Math.Min(Place(near, ticket), Place(found.Kept.Select(m => m.Key), ticket)))];
            if (await rank(RelaisVectors.Cut(request.Text, RelaisSearch.RankedQuestion),
                evidence ?? tickets.Select(p => ReadText(p.Document)).ToList(), ct).ConfigureAwait(false) is not { } marks
                || marks.Length != tickets.Count || !marks.All(float.IsFinite)) return null;
            RelaisJournal.Note("classement", () => new { ou = "descriptions", tickets = tickets.Select((ticket, index) => (ticket.Mention, Score: marks[index])).OrderByDescending(x => x.Score)
                .Select(x => new { cle = x.Mention.Key, titre = x.Mention.Title, score = Math.Round(x.Score, 2) }) });
            return marks;
        }

        // What the words alone find, with the words used.
        async Task<Found?> WordsAsync(Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? order)
        {
            var words = await MatchWordsAsync(store, installation, request, ct, inDescription, order, excluded).ConfigureAwait(false);
            RelaisJournal.Note("recherche", () => new { ou = "descriptions", mots = asked.Select(t => t.Text), parMots = words?.Kept.Select(m => m.Key).Take(RelaisJournal.Listed) ?? [],
                examines = words?.Examined ?? 0, motInconnu = words?.Topic.Unknown ?? "" });
            return words;
        }

        // A search by words alone has no reranker to order the candidates.
        async Task<Found?> PlacedAsync(Found? words)
        {
            if (confirm is null || words is not { Kept.Count: > 0 }) return words;
            var read = new Readings<RelaisTicketMention>(question, confirm, new(StringComparer.Ordinal), ct);
            try
            {
                var placed = words.Kept.Take(RelaisThresholds.ConfirmedPlaced).ToDictionary(m => m.Key, StringComparer.Ordinal);
                foreach (var ticket in await CandidatesAsync(placed.Keys, placed).ConfigureAwait(false))
                {
                    await read.AddAsync(ticket.Mention, ticket.Document).ConfigureAwait(false);
                    if (inDescription && read.Clear) break;
                }
                return Recognised(request, words, await read.KeptAsync().ConfigureAwait(false));
            }
            catch (Exception) { ct.ThrowIfCancellationRequested(); return Recognised(request, words, read.Accepted(), complete: false); }
        }
    }

    internal static bool AllowsLocalLeads(string question)
    {
        if (RelaisAttribution.HasReference(question) || RelaisAttribution.ContinuesTicket(question)
            || RelaisConversationEvidence.Requested(question)) return false;
        var raw = Quoted.Replace(TicketLibraryResolutionService.RelaisNormalize(question), "");
        return !OtherFilters.IsMatch(raw) && !Regex.IsMatch(raw,
            @"\b(?:tickets?|incidents?|dossiers?|statuts?)\s+" + Copula + "(?:" + State + @")\b", RegexOptions.CultureInvariant);
    }

    // Supplemental leads have a separate candidate budget. They must match the title or
    // description itself, even when a solution fragment also happens to match in FTS.
    internal static async Task<List<RelaisTicketMention>> LocalLeadsAsync(TicketLibraryStore store, string installation, string question,
        CancellationToken ct, Request? scope = null, IReadOnlySet<string>? excluded = null)
    {
        if (string.IsNullOrWhiteSpace(installation) || RelaisChatPolicy.Current?.Audience == "user") return [];
        var parsed = scope ?? Query(question);
        if (parsed is null && !AllowsLocalLeads(question)) return [];
        var request = parsed ?? new Request(Described(question), []);
        var statuses = request.StatusCodes.Count == 0 ? new[] { 1, 2, 3, 4 } : request.StatusCodes.Where(code => code is >= 1 and <= 4).ToArray();
        if (statuses.Length == 0 || !await store.HasActiveReportsAsync(installation, ct).ConfigureAwait(false)) return [];
        var found = await MatchWordsAsync(store, installation, request with { StatusCodes = statuses }, ct,
            inDescription: false, rank: null, excluded: excluded).ConfigureAwait(false);
        if (found is not { Kept.Count: > 0 }) return [];
        var wanted = Terms(request.Text).Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var leads = new List<RelaisTicketMention>();
        foreach (var mention in found.Kept)
        {
            if (!mention.Open || mention.Passages.FirstOrDefault() is not { } passage) continue;
            var observed = TicketLibraryResolutionService.RelaisContentWords(mention.Title + " " + passage.Texte)
                .Select(RelaisIncidentDescriptions.Key).ToHashSet(StringComparer.Ordinal);
            if (wanted.Count(observed.Contains) * 2 < wanted.Count || !found.Topic.Names(observed)) continue;
            if (!await TicketLibraryRelaisAssistant.CurrentLeadAsync(store, installation, mention, ct).ConfigureAwait(false)) continue;
            leads.Add(mention with { Passages = [passage] });
            if (leads.Count == 3) break;
        }
        return leads;
    }

    private static async Task<Found?> MatchWordsAsync(TicketLibraryStore store, string installation, Request request, CancellationToken ct,
        bool inDescription, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank, IReadOnlySet<string>? excluded)
    {
        var terms = Terms(request.Text);
        if (terms.Count == 0) return null;
        var topic = await TopicAsync(store, installation, terms, ct).ConfigureAwait(false);
        // An optional reranker may still confirm a phrasing whose device word is absent from the library.
        if (inDescription && (rank is null ? !topic.Describable : topic.Rare.Count == 0)) return new([], topic, 0);
        var keys = terms.Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var joined = RelaisIncidentDescriptions.Joined(terms);
        // « Après saisie de son adresse mail » names an identifier, not the mail service the ticket would have to be about.
        var text = TicketLibraryResolutionService.RelaisNormalize(request.Text);
        var addressOnly = Mail.Matches(text).Count is > 0 and var mails && mails == Address.Matches(text).Count;
        var subjects = terms.Where(t => t.Subject && !(addressOnly && RelaisIncidentDescriptions.Key(t.Key) == MailKey)).Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var events = terms.Where(t => RelaisIncidentDescriptions.IsEvent(t.Key)).Select(t => RelaisIncidentDescriptions.Key(t.Key)).ToHashSet(StringComparer.Ordinal);
        var patterns = terms.Select(RelaisIncidentDescriptions.Match).Where(p => p.Length > 0).Distinct().ToList();
        var candidates = await store.IncidentCandidateKeysAsync(installation, patterns, request.StatusCodes, ct).ConfigureAwait(false);
        // Family matches broaden recall. Among equally well supported descriptions, keep the full-text
        // rank of the user's own words instead of letting the ticket identifier decide.
        var literal = await store.SearchAsync(new() { Installation = installation, Text = string.Join(" ", terms.Select(t => t.Text)), Limit = 10 }, ct).ConfigureAwait(false);
        var literalRanks = literal.Rows.Select((row, index) => (row.Key, index)).ToDictionary(x => x.Key, x => x.index, StringComparer.Ordinal);
        var matches = new List<(int Coverage, int Subjects, int InPassage, bool Lexical, bool Touched, bool Named, string Description, RelaisTicketMention Mention)>();
        foreach (var key in candidates.Union(literalRanks.Keys, StringComparer.Ordinal))
        {
            if (excluded?.Contains(key) == true) continue;
            var doc = await store.GetAsync(key, ct).ConfigureAwait(false);
            if (doc is null || doc.Installation != installation || !TicketLibraryRules.IsContentConfirmed(doc) || !doc.DetailComplete) continue;
            if (request.StatusCodes.Count > 0 && (doc.Seed.StatusCode is not int code || !request.StatusCodes.Contains(code))) continue;
            var description = RelaisTicketView.Description(doc);
            var title = RelaisIncidentDescriptions.Best(doc.Seed.Title, keys, joined);
            var body = RelaisIncidentDescriptions.Best(description, keys, joined);
            var observed = (inDescription ? body.Keys : body.Keys.Union(title.Keys)).ToHashSet(StringComparer.Ordinal);
            var named = observed.Count(subjects.Contains);
            if (observed.Count == 0 || subjects.Count > 0 && named == 0 || events.Count > 0 && !body.Keys.Overlaps(events)) continue;
            // A ticket that shares only a place or a common word with the request is not about it.
            var lexical = inDescription ? topic.Covers(observed) : topic.Admits(observed);
            var touched = rank is not null && topic.Touches(observed);
            var passage = body.Keys.Count > 0 ? new RelaisMentionPassage("Description du ticket", body.Text)
                : new RelaisMentionPassage("Titre du ticket", title.Text);
            var mention = RelaisNamedTickets.Mention(doc, keys, passage);
            matches.Add((observed.Count, named, body.Keys.Count, lexical, touched, topic.Names(observed), description, mention));
        }
        var ranked = matches.OrderByDescending(m => m.Coverage).ThenByDescending(m => m.Subjects).ThenByDescending(m => m.InPassage)
            .ThenBy(m => literalRanks.GetValueOrDefault(m.Mention.Key, int.MaxValue)).ToList();
        var supported = ranked.Where(m => m.Lexical).ToList();
        // One word that no ticket contains does not hide a description that holds most of the others, well ahead of any other ticket.
        if (supported.Count == 0 && topic.Unknown.Length > 0 && matches.OrderByDescending(m => m.InPassage).Take(2).ToList() is { Count: > 0 } led
            && led[0].InPassage >= 4 && led[0].InPassage * 2 > keys.Count && (led.Count == 1 || led[0].InPassage - led[1].InPassage >= 2)) supported = [led[0]];
        var best = supported.FirstOrDefault();
        var kept = supported.TakeWhile(m => m.Coverage == best.Coverage && m.Subjects == best.Subjects && m.InPassage == best.InPassage).ToList();
        // The first full-text result for the operator's own words stays beside a ticket that shares just one more
        // of them, when it holds most of them itself.
        if (kept.Count > 0 && topic.Rare.Count > 0)
            kept.AddRange(supported.Skip(kept.Count).Where(m => m.Named && m.Coverage >= best.Coverage - 1 && m.Coverage * 2 > keys.Count && m.Subjects == best.Subjects
                && literalRanks.GetValueOrDefault(m.Mention.Key, int.MaxValue) == 0));
        // The wording already establishes eligibility. Scores may change order within
        // that set, never displace a supported ticket with a weaker match.
        var supportedOrder = await RelaisRankRun.OrderAsync(rank, request.Text, kept.ToArray(),
            item => item.Mention.Title + "\n" + item.Description, ct).ConfigureAwait(false);
        var found = new Found(supportedOrder.Select(m => m.Mention).ToList(), topic, candidates.Count);
        if (rank is null || found.Kept.Count > 0) return found;
        var pool = ranked.Where(m => m.Touched).Take(RelaisThresholds.DescribedPool).ToList();
        if (pool.Count == 0) return found;
        var passages = pool.Select(m => RelaisVectors.Cut(m.Mention.Title + "\n" + m.Description, RelaisSearch.RankedCharacters)).ToList();
        float[]? scores;
        try { scores = await rank(RelaisVectors.Cut(request.Text, RelaisSearch.RankedQuestion), passages, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return found; }
        if (scores is null || scores.Length != passages.Count || scores.Any(score => !float.IsFinite(score))) return found;
        RelaisJournal.Note("classement", () => new { ou = "descriptions", tickets = pool.Select((m, index) => (m.Mention, Score: scores[index])).OrderByDescending(x => x.Score)
            .Select(x => new { cle = x.Mention.Key, titre = x.Mention.Title, score = Math.Round(x.Score, 2) }) });
        var floor = Math.Max(RelaisThresholds.DescribedScore, scores.Max() - RelaisThresholds.DescribedBehind);
        var ordered = pool.Select((m, index) => (m.Mention, Score: scores[index], Order: index))
            .Where(x => x.Score >= floor).OrderByDescending(x => x.Score).ThenBy(x => x.Order).Select(x => x.Mention).ToList();
        return new(ordered, topic, candidates.Count);
    }
}
