using GlpiPilot.Core;

// The final text of the component, read sentence by sentence. Every extract, every name and every ticket is invented.
internal static class RelaisDraftReviewChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private static RelaisDraftRequest Request(string question, string[] evidence, string[]? problems = null, bool limits = false, string proposed = "", bool matched = true)
    {
        var positions = Enumerable.Range(1, evidence.Length).ToArray();
        var symptoms = positions.Where(p => p <= (problems?.Length ?? 0)).ToDictionary(p => p, p => problems![p - 1]);
        return new("", question + "\n" + string.Join('\n', evidence), positions)
        {
            Mode = limits ? RelaisDraftMode.Limits : RelaisDraftMode.Answer, Question = question,
            Evidence = positions.ToDictionary(p => p, p => evidence[p - 1]), Problems = symptoms,
            Context = string.Join('\n', symptoms.Values), Proposed = proposed, Matched = matched
        };
    }

    private static readonly RelaisDraftRequest Vpn = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        ["Résolution dans l’historique · Suivi · Suppression du profil VPN « Accès-Nomade », réimport du fichier de configuration depuis la console d'inscription, puis redémarrage du service Agent Nomade. Connexion rétablie, confirmée par l'utilisateur au téléphone.", "Résolution dans l’historique · Tâche · Horloge du poste en retard de neuf minutes. Resynchronisation de l'heure du poste avec le contrôleur de domaine. La connexion VPN est rétablie, résultat vérifié avec l'utilisateur."],
        problems: ["Depuis la mise à jour du portable série Falco, le client d'accès distant refuse la connexion et affiche l'erreur VX-4471 juste après la saisie du code.", "Le client d'accès distant échoue avec l'erreur VX-4471 sur un portable série Falco. Le réimport du profil a déjà été tenté sans succès."]);
    private static readonly RelaisDraftRequest Badge = Request("Le lecteur de badge Zéphyr clignote en violet, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Closed = Request("Navia renvoie service indisponible pour tout le service, quelle est la solution ?",
        ["Clôture administrative sans résolution technique · Sans retour du demandeur. Clôture."],
        problems: ["Navia affiche « service indisponible » pour tout le service logistique."],
        limits: true);
    private static readonly RelaisDraftRequest Retry = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        [],
        limits: true,
        proposed: "Supprimez le profil VPN « Accès-Nomade », réimportez le fichier de configuration, puis redémarrez le service Agent Nomade.");
    // What the bench really read after « Ça n'a pas suffi »: two causes were told, one gesture.
    private const string Causes = "La première cause probable est que le service Agent Nomade doit être redémarré après la suppression et la réimportation du profil VPN « Accès-Nomade ». (A) La seconde cause à vérifier est que l'horloge du poste peut être en retard de neuf minutes, ce qui bloque la connexion. (B)";
    private static readonly RelaisDraftRequest Told = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        [],
        limits: true,
        proposed: Causes.Replace(" (A)", "").Replace(" (B)", ""));
    private static readonly RelaisDraftRequest Untold = Request("Le VPN refuse la connexion avec l'erreur VX-4471 sur un portable Falco, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Blank = Request("Orchis affiche une page blanche après l'authentification, comment corriger ?",
        ["Solution documentée · Renommage du dossier de profil local « OrchisData » puis nouvelle ouverture de session. Orchis recrée le profil et s'ouvre normalement, vérifié avec l'utilisatrice.", "Résolution dans l’historique · Suivi · Recréation du profil local de l'application. L'application est accessible, confirmé par l'utilisateur."],
        problems: ["Orchis affiche une page blanche après l'authentification sur le poste du service comptable.", "L'application affiche une page blanche après l'authentification."]);
    private static readonly RelaisDraftRequest Forbidden = Request("Le service Alto reste bloqué pendant la synchronisation, que faire ?",
        ["Solution documentée · Ne pas redémarrer le service Alto pendant la synchronisation. Attendre 20 minutes puis relancer l'export."]);
    private static readonly RelaisDraftRequest Tried = Request("Le poste Vega ne voit plus le réseau, que faire ?",
        ["Solution documentée · Redémarrage du poste sans effet. Remplacement de la carte réseau, connexion rétablie."]);
    private static readonly RelaisDraftRequest Pointing = Request("Le scanner Orion n'envoie plus les numérisations vers le dossier partagé, que faire ?",
        ["Solution documentée · Même correctif que le ticket non relu, voir (référence non relue)."],
        problems: ["Le scanner Orion n'envoie plus les numérisations vers le dossier partagé du service."],
        limits: true);
    private static readonly RelaisDraftRequest Greeting = Request("Bonjour",
        []);
    private static readonly RelaisDraftRequest Blocked = Request("Le VPN reste bloqué, que faire ?",
        ["Résolution dans l’historique · Suivi · Suppression du profil VPN « Accès-Nomade », réimport du fichier de configuration depuis la console d'inscription, puis redémarrage du service Agent Nomade. Connexion rétablie, confirmée par l'utilisateur au téléphone."]);
    private static readonly RelaisDraftRequest Floor = Request("Le copieur du 2e étage n'imprime plus avec la version 4.2, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Workstation = Request("Le poste PC-61071 ne démarre plus sous Windows 11 24H2, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Code = Request("Sur mon poste, erreur VX-4471 au démarrage du VPN, que faire ?",
        [],
        limits: true);
    private static readonly RelaisDraftRequest Neighbour = Request("Navia renvoie service indisponible pour tout le service, quelle est la solution ?",
        ["Solution documentée · Cause : cache du navigateur. Suppression du cache et des cookies du navigateur pour le site de l'application. L'application est accessible.", "Résolution dans l’historique · Suivi · Ajout d'une licence au compte dans la console d'administration. L'application est accessible, confirmé par l'utilisateur."],
        problems: ["Navia ne s'ouvre plus sur un poste.", "Navia refuse l'accès à un compte."],
        matched: false);

    // The draft, then the text that is shown or the reason why it has to be written again. No text and no reason: shown as it was written.
    private static readonly (string Name, RelaisDraftRequest Given, bool Strict, bool Last, string Draft, string? Text, string Issue)[] Cases =
    [
        ("étapes citées", Vpn, true, false,
            "Un suivi du même incident décrit cette résolution :\n1. Supprimez le profil VPN « Accès-Nomade » (A).\n2. Réimportez le fichier de configuration depuis la console d’inscription (A).\n3. Redémarrez le service Agent Nomade (A).\nLa connexion a été rétablie, confirmée par l’utilisateur (A).",
            null, ""),
        ("deux précédents", Vpn, true, false,
            "Un suivi décrit la suppression du profil VPN « Accès-Nomade », le réimport du fichier de configuration, puis le redémarrage du service Agent Nomade (A). Une tâche décrit la resynchronisation de l’heure du poste, en retard de neuf minutes (B). Dans les deux cas, la connexion a été rétablie.",
            null, ""),
        ("repère oublié", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade », réimportez le fichier de configuration depuis la console d’inscription, puis redémarrez le service Agent Nomade.",
            "Supprimez le profil VPN « Accès-Nomade », réimportez le fichier de configuration depuis la console d’inscription, puis redémarrez le service Agent Nomade (A).", ""),
        ("étape ajoutée", Vpn, true, false,
            "1. Supprimez le profil VPN « Accès-Nomade » (A).\n2. Désactivez le pare-feu du poste (A).\n3. Redémarrez le service Agent Nomade (A).",
            "1. Supprimez le profil VPN « Accès-Nomade » (A).\n2. Redémarrez le service Agent Nomade (A).", ""),
        ("valeur ajoutée à une étape", Vpn, true, false,
            "Redémarrez le service Agent Nomade version 7.2 (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("objet remplacé", Vpn, true, false,
            "Redémarrez l’ordinateur (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("intervention revendiquée", Vpn, true, false,
            "J’ai supprimé le profil VPN « Accès-Nomade » (A).",
            null, RelaisHarnessStop.ActionClaim),
        ("réponse hors sujet", Vpn, true, false,
            "La valeur demandée est absente des extraits (A). Quelle valeur souhaitez-vous ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("référence interne", Vpn, true, false,
            "Un suivi décrit la suppression du profil VPN « Accès-Nomade » puis le redémarrage du service Agent Nomade (A). Référence interne : DEM-003412.",
            "Un suivi décrit la suppression du profil VPN « Accès-Nomade » puis le redémarrage du service Agent Nomade (A).", ""),
        ("cause ajoutée", Vpn, true, false,
            "La mise à jour a corrompu le registre de Windows. Supprimez le profil VPN « Accès-Nomade » (A).",
            "Supprimez le profil VPN « Accès-Nomade » (A).", ""),
        ("tentative sans succès", Vpn, true, false,
            "Resynchronisez l’heure du poste avec le contrôleur de domaine (B). Sur ce poste, le réimport du profil avait déjà été tenté sans succès (B).",
            null, ""),
        ("tentative conseillée", Vpn, true, false,
            "Réimportez le profil VPN (B). Resynchronisez l’heure du poste avec le contrôleur de domaine (B).",
            "Resynchronisez l’heure du poste avec le contrôleur de domaine (B).", ""),
        ("valeur d’un autre extrait", Vpn, true, false,
            "L’horloge avait neuf minutes de retard (B). Le poste avait 12 minutes de retard (B).",
            "L’horloge avait neuf minutes de retard (B).", ""),
        ("repère inconnu", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade » (C).",
            null, RelaisHarnessStop.Invented),
        ("ticket inventé", Vpn, true, false,
            "Le ticket 88123 décrit la même panne. Supprimez le profil VPN « Accès-Nomade » (A).",
            "Supprimez le profil VPN « Accès-Nomade » (A).", ""),
        ("titres", Vpn, true, false,
            "## Résolution documentée\nSupprimez le profil VPN « Accès-Nomade » (A).\n---\n> Connexion rétablie, confirmée par l’utilisateur (A).",
            "Supprimez le profil VPN « Accès-Nomade » (A).\nConnexion rétablie, confirmée par l’utilisateur (A).", ""),
        ("contrôle du résultat", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade », puis redémarrez le service Agent Nomade (A). Vérifiez ensuite que la connexion VPN est rétablie.",
            null, ""),
        ("contrôle inventé", Vpn, true, false,
            "Supprimez le profil VPN « Accès-Nomade » (A). Vérifiez le certificat racine et le proxy.",
            "Supprimez le profil VPN « Accès-Nomade » (A).", ""),
        ("phrase suspendue", Vpn, true, false,
            "Désinstallez l’antivirus du poste (B). Cela rétablit la connexion VPN. Resynchronisez l’heure du poste (B).",
            "Resynchronisez l’heure du poste (B).", ""),
        ("question seule", Vpn, true, false,
            "À quel moment la connexion VPN est-elle refusée ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("question seule, dernière rédaction", Vpn, true, true,
            "À quel moment la connexion VPN est-elle refusée ?",
            null, ""),
        ("limite sans repère", Vpn, true, false,
            "Aucune solution vérifiée n’a été trouvée pour cette connexion VPN.",
            null, RelaisHarnessStop.MissingEvidence),
        ("limite sans repère, dernière rédaction", Vpn, true, true,
            "Aucune solution vérifiée n’a été trouvée pour cette connexion VPN.",
            null, ""),
        ("phrase en gras", Vpn, true, false,
            "**Supprimez le profil VPN « Accès-Nomade » (A).**",
            null, ""),
        ("objet de la question", Vpn, true, false,
            "Redémarrez le portable Falco (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("panne n’est pas une négation", Blocked, true, false,
            "Pour cette panne redémarrez le service Agent Nomade (A).",
            null, ""),
        ("message demandé malgré un nom de poste", Workstation, true, false,
            "Quel message exact s’affiche sur le poste au démarrage ?",
            null, ""),
        ("message donné après le nom du poste", Code, true, false,
            "Quel message d’erreur exact s’affiche sur le poste ?",
            null, RelaisHarnessStop.ExpectedQuestion),
        ("question avec un étage", Floor, true, false,
            "Quel message d’erreur exact s’affiche sur le copieur ?",
            null, ""),
        ("message déjà donné", Vpn, true, false,
            "Quel message d’erreur exact voyez-vous ?",
            null, RelaisHarnessStop.ExpectedQuestion),
        ("interdiction inversée", Forbidden, true, false,
            "Redémarrez le service Alto (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("interdiction gardée", Forbidden, true, false,
            "Ne redémarrez pas le service Alto pendant la synchronisation (A). Attendez 20 minutes, puis relancez l’export (A).",
            null, ""),
        ("interdiction, délai faux", Forbidden, true, false,
            "Attendez 45 minutes sans interrompre la synchronisation (A). Relancez l’export (A).",
            null, RelaisHarnessStop.UnsupportedValue),
        ("geste sans effet conseillé", Tried, true, false,
            "Redémarrez le poste (A). Remplacez la carte réseau (A).",
            "Remplacez la carte réseau (A).", ""),
        ("geste sans effet rapporté", Tried, true, false,
            "Le redémarrage du poste est resté sans effet (A). Le remplacement de la carte réseau a rétabli la connexion (A).",
            null, ""),
        ("limite claire", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour un lecteur de badge Zéphyr qui clignote en violet. Le lecteur lit-il encore les badges pendant ce clignotement ?",
            null, ""),
        ("limite et conseil", Badge, true, false,
            "Aucune solution vérifiée n’a été trouvée pour ce lecteur Zéphyr. Remplacez la pile par une CR2032. Le lecteur lit-il encore les badges ?",
            "Aucune solution vérifiée n’a été trouvée pour ce lecteur Zéphyr. Le lecteur lit-il encore les badges ?", ""),
        ("conseil sans limite", Badge, true, false,
            "Redémarrez le lecteur de badge Zéphyr. Un voyant violet indique souvent une pile faible.",
            null, RelaisHarnessStop.MissingEvidence),
        ("cause supposée", Badge, true, false,
            "Le voyant violet du lecteur Zéphyr signale une alimentation instable ou insuffisante.",
            null, RelaisHarnessStop.MissingEvidence),
        ("limite hors sujet", Badge, true, false,
            "Je ne dispose pas d’informations suffisantes.",
            null, RelaisHarnessStop.MissingLimit),
        ("limite hors sujet, dernière rédaction", Badge, true, true,
            "Je ne dispose pas d’informations suffisantes.",
            null, ""),
        ("clôture expliquée", Closed, true, false,
            "Aucune solution vérifiée n’a été trouvée pour Navia. Un dossier comparable a été clos sans retour du demandeur, sans correction décrite (A). Le message apparaît-il au lancement ou pendant l’utilisation ?",
            null, ""),
        ("clôture prise pour solution", Closed, true, false,
            "La clôture du dossier confirme que le service Navia fonctionne (A).",
            null, RelaisHarnessStop.MissingLimit),
        ("renvoi non relu", Pointing, true, false,
            "Le dossier du scanner Orion renvoie à un autre ticket qui n’a pas été relu, sans décrire le geste (A). Aucune solution vérifiée n’est donc disponible. Le dossier partagé est-il accessible depuis un poste ?",
            null, ""),
        ("renvoi pris pour preuve", Pointing, true, false,
            "La solution du scanner Orion est dans le ticket #999999 (A).",
            null, RelaisHarnessStop.Invented),
        ("relance : gestes rappelés", Retry, true, false,
            "La suppression du profil VPN, le réimport du fichier de configuration et le redémarrage du service Agent Nomade ont déjà été proposés. Aucune autre solution vérifiée n’a été trouvée. Lequel de ces gestes avez-vous essayé, et que s’affiche-t-il maintenant ?",
            null, ""),
        ("relance : message redemandé", Retry, true, false,
            "Quel message d’erreur exact s’affiche ?",
            null, RelaisHarnessStop.ExpectedQuestion),
        ("relance : geste répété", Retry, true, false,
            "Aucune autre solution vérifiée n’a été trouvée pour cette connexion VPN. Redémarrez le service Agent Nomade. Que s’affiche-t-il maintenant ?",
            "Aucune autre solution vérifiée n’a été trouvée pour cette connexion VPN. Que s’affiche-t-il maintenant ?", ""),
        ("relance : rappel sans « déjà »", Told, true, false,
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco et l'erreur VX-4471. Le service Agent Nomade a dû être redémarré après la suppression et la réimportation du profil « Accès-Nomade », et l'horloge du poste peut être en retard de neuf minutes, ce qui bloque la connexion.\n\nLequel de ces deux éléments a été vérifié ou testé, et qu'affiche-t-on exactement dans le message d'erreur après cette tentative ?",
            null, ""),
        ("relance : question sur des gestes écartés", Untold, true, false,
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco et l'erreur VX-4471. Le service Agent Nomade a dû être redémarré après la suppression du profil « Accès-Nomade ».\n\nLequel de ces deux éléments a été vérifié ou testé ?",
            "Aucune solution vérifiée n'a été trouvée pour le portable Falco et l'erreur VX-4471.", ""),
        ("résultat sans son geste", Blank, true, false,
            "1. Renommez le dossier de profil local « OrchisData » puis ouvrez la session. (A)\n2. L’application est accessible, confirmé par l’utilisateur. (B)",
            "1. Renommez le dossier de profil local « OrchisData » puis ouvrez la session. (A)", ""),
        ("résultat avec son geste", Blank, true, false,
            "1. Renommez le dossier de profil local « OrchisData » puis ouvrez la session. (A)\n2. Sinon, recréez le profil local de l’application. L’application est accessible, confirmé par l’utilisateur. (B)",
            null, ""),
        ("cause sans geste", Vpn, true, false,
            Causes,
            null, ""),
        ("autre incident : limite et question", Neighbour, true, false,
            "Aucune solution vérifiée ne décrit une indisponibilité de Navia pour tout le service. Le message apparaît-il aussi depuis un autre site ?",
            null, ""),
        ("autre incident : question", Neighbour, true, false,
            "Les précédents concernent un seul poste, alors que Navia est indisponible pour tout le service. D’autres applications sont-elles touchées ?",
            null, ""),
        ("autre incident : geste cité", Neighbour, true, false,
            "Sur un poste isolé, la suppression du cache et des cookies du navigateur a rétabli l’accès à Navia (A). Le message apparaît-il aussi depuis un autre site ?",
            null, ""),
        ("autre incident : geste inventé", Neighbour, true, false,
            "Redémarrez le serveur Navia. Le message apparaît-il aussi depuis un autre site ?",
            null, RelaisHarnessStop.MissingEvidence),
        ("autre incident : hors sujet", Neighbour, true, false,
            "Les extraits ne contiennent pas la valeur demandée.",
            null, RelaisHarnessStop.MissingEvidence),
        ("salut", Greeting, false, false,
            "Bonjour, comment puis-je vous aider ?",
            null, ""),
        ("vide", Vpn, true, false,
            "  ",
            null, RelaisHarnessStop.Empty),
    ];

    internal static Task Run()
    {
        var failures = new List<string>();
        foreach (var (name, given, strict, last, draft, text, issue) in Cases)
        {
            var result = RelaisDraftReview.Review(draft, given, strict, last);
            var expected = issue.Length > 0 ? "" : text ?? draft;
            if (result.Text != expected || result.Issue != issue) failures.Add($"{name} · {result.Issue} · {result.Text}");
            // What was accepted once is accepted again, word for word.
            else if (strict && result.Text.Length > 0 && RelaisDraftReview.Review(result.Text, given, true, true) is var again && (again.Text != result.Text || again.Issue.Length > 0))
                failures.Add($"{name} · relu autrement · {again.Issue} · {again.Text}");
        }
        Require(failures.Count == 0, $"{failures.Count} écart(s) sur {Cases.Length} rédactions :\n" + string.Join('\n', failures));
        Given();
        return Task.CompletedTask;
    }

    private static void Given()
    {
        const string question = "Le VPN refuse la connexion avec l’erreur VX-4471, que faire ?";
        const string report = "Référence interne DEM-003412. Poste PC-12345, site Nord. Le client affiche l’erreur VX-4471.";
        var answer = RelaisDraftRequest.Create(question, RelaisHarnessText.DraftAudience("tech"),
            [(1, "Résolution dans l’historique · Suivi · Suppression du profil VPN. Même procédure que le ticket #88123.", report)], ["Voir aussi le ticket 77123"], "Ancien texte",
            live: true, incident: true, clarify: false, alternative: false, partial: false, proposed: "Geste déjà essayé.", titles: new Dictionary<int, string> { [1] = "VPN : erreur VX-4471" });
        Require(answer is { Mode: RelaisDraftMode.Answer, Matched: true, Proposed: "" } && answer.Problems[1] == "Le client affiche l’erreur VX-4471.",
            "le symptôme garde le message d’erreur, sans référence interne ni nom de poste · " + answer.Problems[1]);
        Require(!new[] { "DEM-003412", "PC-12345", "88123", "77123", "Ancien texte", "Geste déjà essayé", "examenExhaustif" }.Any(answer.Prompt.Contains) &&
            new[] { "VPN : erreur VX-4471", "Suppression du profil VPN", "(A)", question }.All(answer.Prompt.Contains), "seules les données utiles et relues sont transmises");
        var retry = RelaisDraftRequest.Create(question, "", [], [], "", live: true, incident: true, clarify: false, alternative: true, partial: true,
            limits: true, proposed: "Suppression du profil VPN.");
        Require(retry is { Mode: RelaisDraftMode.Limits, Positions.Length: 0, Proposed: "Suppression du profil VPN." } && retry.Prompt.Contains("dejaPropose") &&
            retry.Prompt.Contains("partielle") && retry.Prompt.Contains("aucune solution vérifiée"), "la relance rappelle les gestes proposés et la limite de la recherche");
        Require(RelaisHarnessText.WithoutUnread("Voir le ticket #42, puis [43].", id => id == "42") == "Voir le ticket #42, puis (référence non relue)." &&
            RelaisHarnessText.WithoutUnread("Ouvrir le dossier 2024 du partage.", _ => false) == "Ouvrir le dossier 2024 du partage.",
            "un ticket non relu perd son numéro, un nom de dossier le garde");
        Require(RelaisDraftReview.ToldPositions(Causes, Vpn).SetEquals([1]), "une cause citée sans son geste n’a rien proposé");
        Require(RelaisDraftReview.ToldPositions("Un suivi décrit la suppression du profil VPN « Accès-Nomade » (A). Une tâche décrit la resynchronisation de l’heure du poste (B).", Vpn).SetEquals([1, 2])
            && RelaisDraftReview.ToldPositions("Procédure documentée (A) :\n1. Supprimez le profil VPN.\n2. Redémarrez le service Agent Nomade.", Vpn).SetEquals([1])
            && RelaisDraftReview.ToldPositions("Le dossier du scanner Orion renvoie à un autre ticket (A).", Pointing).SetEquals([1])
            && RelaisDraftReview.ToldPositions("L’application est accessible, confirmé par l’utilisateur. (B)", Blank).Count == 0, "gestes réellement proposés par le texte");
        Require(RelaisDraftReview.DescribesGesture("Suppression du profil puis redémarrage du service.") && !RelaisDraftReview.DescribesGesture("Même correctif que le ticket #42."),
            "un renvoi vers un autre ticket ne décrit aucun geste");
        Require(RelaisHarnessClaims.Personal("J’ai supprimé le profil (A).") && RelaisHarnessClaims.Personal("1. Ensuite, nous avons modifié le ticket (A).") &&
            !RelaisHarnessClaims.Personal("Le profil a été supprimé par le technicien (A).") && !RelaisHarnessClaims.Personal("Le suivi indique : « j’ai supprimé le profil » (A)."),
            "une intervention du ticket se raconte, sans jamais être attribuée à l’assistant");
        Require(RelaisHarnessText.Unverified("Le copieur du 2e étage est de nouveau disponible.", "copieur").Count == 0 &&
            RelaisHarnessText.Unverified("Attendez 45 minutes.", "Attendre 20 minutes.").Count == 1, "un étage n’est pas une valeur technique");
        foreach (var issue in new[] { RelaisHarnessStop.ActionClaim, RelaisHarnessStop.Invented, RelaisHarnessStop.UnsupportedValue, RelaisHarnessStop.Contact, RelaisHarnessStop.Markup,
            RelaisHarnessStop.MissingLimit, RelaisHarnessStop.ExpectedQuestion, RelaisHarnessStop.MissingEvidence, RelaisHarnessStop.Empty })
            Require(RelaisHarnessText.Correction(issue, answer).StartsWith(RelaisHarnessText.CorrectionMark, StringComparison.Ordinal) &&
                !RelaisHarnessText.Correction(issue, retry).Contains("défaut à éviter :  ", StringComparison.Ordinal), "remarque de correction pour " + issue);
    }
}
