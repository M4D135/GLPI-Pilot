using GlpiPilot.Assistant;

/// <summary>The order and the text of a message that asks for a translation or a change, as they are handed to the model: the message, the order, the text.
/// A message that leaves a doubt goes whole (-). ⏎ is a new line.</summary>
internal static class AssistantGivenTable
{
    private const string Lines = """
        Traduis en anglais : votre ordinateur est prêt, vous pouvez venir le chercher à l'accueil. ‖ Traduis ce texte en anglais. ‖ votre ordinateur est prêt, vous pouvez venir le chercher à l'accueil.
        Peux-tu traduire en espagnol « votre mot de passe a expiré » ? ‖ Traduis ce texte en espagnol. ‖ votre mot de passe a expiré
        Comment dit-on « clé USB » en anglais ? ‖ Traduis ce texte en anglais. ‖ clé USB
        Traduis en anglais bonne journée ‖ -
        Traduis ce mail :⏎Hello, my laptop is broken. ‖ Traduis ce texte en français. ‖ Hello, my laptop is broken.
        La coupure est à 12:30, traduis en anglais ‖ Traduis ce texte en anglais. ‖ La coupure est à 12:30
        Traduction de ce mail reçu en espagnol : gracias por todo ‖ Traduis ce texte en français. ‖ gracias por todo
        peux-tu traduire ce message en espagnol ? merci de votre aide ‖ Traduis ce texte en espagnol. ‖ merci de votre aide
        j'ai besoin de traduire ce mot : "panne" en italien ‖ Traduis ce texte en italien. ‖ panne
        fais-moi la traduction française de "please restart the computer" ‖ Traduis ce texte en français. ‖ please restart the computer
        traduis ce texte en chinois simplifié : bonjour ‖ traduis ce texte en chinois simplifié. ‖ bonjour
        traduis en arabe "bienvenue" stp ‖ Traduis ce texte en arabe. ‖ bienvenue
        Il m'a envoyé ça en anglais : "Your license expires next week", traduis-moi ça svp ‖ Traduis ce texte en français. ‖ Your license expires next week
        Voici l'erreur en anglais "Access denied for this user", traduis en français ‖ Traduis ce texte en français. ‖ Access denied for this user
        Phrase en néerlandais : "De update is voltooid", traduis ‖ Traduis ce texte en français. ‖ De update is voltooid
        ce texte en anglais, traduis-le : "la maintenance est terminée, vous pouvez vous reconnecter" ‖ Traduis ce texte en anglais. ‖ la maintenance est terminée, vous pouvez vous reconnecter
        le client a écrit en allemand, traduis en français : ich kann mich nicht anmelden ‖ Traduis ce texte en français. ‖ ich kann mich nicht anmelden
        "el servidor no responde" , traduis en français ‖ Traduis ce texte en français. ‖ el servidor no responde
        en anglais, cette phrase : merci de patienter pendant la mise à jour ‖ Traduis ce texte en anglais. ‖ merci de patienter pendant la mise à jour
        "please contact your system administrator" en français svp ‖ Traduis ce texte en français. ‖ please contact your system administrator
        Traduis en anglais : votre rendez-vous est à 14:30, salle B ‖ Traduis ce texte en anglais. ‖ votre rendez-vous est à 14:30, salle B
        Traduis en anglais votre rendez-vous est à 14:30 ‖ -
        Traduis en anglais bonjour Paul, voici les horaires : 8 h à 12 h ‖ -
        Traduis ce mail en anglais et ajoute une formule de politesse : bonjour, le poste est prêt ‖ Traduis ce mail en anglais et ajoute une formule de politesse. ‖ bonjour, le poste est prêt
        Traduis en anglais et en espagnol : le serveur sera coupé ce soir ‖ Traduis en anglais et en espagnol ‖ le serveur sera coupé ce soir
        Traduis-moi ça en anglais⏎⏎Bonjour,⏎⏎Objet : maintenance⏎Le serveur "SRV-01" sera coupé à 18:00.⏎⏎Cordialement ‖ Traduis ce texte en anglais. ‖ Bonjour,⏎⏎Objet : maintenance⏎Le serveur "SRV-01" sera coupé à 18:00.⏎⏎Cordialement
        Bonjour,⏎votre badge est prêt.⏎⏎Traduis en anglais ‖ Traduis ce texte en anglais. ‖ Bonjour,⏎votre badge est prêt.
        Un client espagnol nous a écrit ce matin. Traduis son message en français : La impresora no funciona desde ayer. ‖ Traduis ce texte en français. ‖ La impresora no funciona desde ayer.
        Un client m'a écrit : "My laptop does not start since this morning", traduis ‖ Traduis ce texte en français. ‖ My laptop does not start since this morning
        Traduis "bonjour" et "au revoir" en anglais ‖ -
        Traduis en anglais : "bonjour" et "au revoir" ‖ Traduis ce texte en anglais. ‖ "bonjour" et "au revoir"
        Traduis ce message d'erreur en français : The disk is full (0x80070070) ‖ Traduis ce texte en français. ‖ The disk is full (0x80070070)
        Tu peux me traduire ça stp ? Der Drucker druckt nicht mehr seit gestern. ‖ Traduis ce texte en français. ‖ Der Drucker druckt nicht mehr seit gestern.
        Traduis : добрий день, мій комп'ютер не працює ‖ Traduis ce texte en français. ‖ добрий день, мій комп'ютер не працює
        Traduis le texte ci-dessous en anglais.⏎Le technicien passera demain à 9 h. ‖ Traduis ce texte en anglais. ‖ Le technicien passera demain à 9 h.
        Corrige les fautes : les utilisateur on été prévenu ‖ Corrige les fautes ‖ les utilisateur on été prévenu
        Rends ce message plus poli et plus court : vous n'avez toujours pas rendu le portable, rendez-le demain ‖ Rends ce message plus poli et plus court ‖ vous n'avez toujours pas rendu le portable, rendez-le demain
        Résume ce mail en deux phrases : Bonjour, suite à la panne de ce matin, tout est rentré dans l'ordre. Le service reste vigilant. ‖ Résume ce mail en deux phrases ‖ Bonjour, suite à la panne de ce matin, tout est rentré dans l'ordre. Le service reste vigilant.
        Améliore ce texte. Bonjour, le copieur est réparé, vous pouvez imprimer. ‖ Améliore ce texte ‖ Bonjour, le copieur est réparé, vous pouvez imprimer.
        Ce mail n'est pas clair, corrige-le : "bonjour, votre poste est la" ‖ corrige-le ‖ bonjour, votre poste est la
        "Bonjour, votre poste est pret", corrige ça ‖ corrige ça ‖ Bonjour, votre poste est pret
        Il a écrit au client : "Vous devez tout recommencer de zéro, c'est normal", rends ça plus poli ‖ rends ça plus poli ‖ Vous devez tout recommencer de zéro, c'est normal
        je veux reformuler ça, rends-le plus poli : "arrête de spammer le support, fais une demande propre" ‖ je veux reformuler ça, rends-le plus poli ‖ arrête de spammer le support, fais une demande propre
        corrige l'orthographe de : "merci de redémarer votre poste et de nous dire si sa marche" ‖ corrige l'orthographe de ‖ merci de redémarer votre poste et de nous dire si sa marche
        Corrige ce mail :⏎Bonjour,⏎je vous informes que le badge et pret.⏎Merci : Paul ‖ Corrige ce mail ‖ Bonjour,⏎je vous informes que le badge et pret.⏎Merci : Paul
        Corrige ce mail. Garde un ton poli. ‖ -
        Corrige « je vous informes » dans ce mail : Bonjour, je vous informes que tout va bien ‖ -
        Trad en fr stp : the disk is full ‖ Traduis ce texte en français. ‖ the disk is full
        "Der Drucker funktioniert nicht mehr" corrige et traduis en francais ‖ Traduis ce texte en français. ‖ Der Drucker funktioniert nicht mehr
        traduis ca en francais "The server is down" ‖ Traduis ce texte en français. ‖ The server is down
        reformule ca stp⏎Le client attend depuis ce matin et il est fache ‖ reformule ca stp ‖ Le client attend depuis ce matin et il est fache
        corrige El equipo no arranca desde ayer por la manana ‖ -
        La connexion plante tout le temps reformule plus pro ‖ -
        shorten: We would like to inform you that the system will be unavailable during the update ‖ shorten ‖ We would like to inform you that the system will be unavailable during the update
        """;

    internal static void Check()
    {
        var wrong = new List<string>();
        var rows = Lines.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var row in rows)
        {
            var parts = row.Replace("⏎", "\n").Split(" ‖ ");
            var read = TextRequest.Read(parts[0]) is { } request ? GivenText.Of(request, parts[0]) : throw new InvalidOperationException("Demande de texte non lue : " + row);
            var said = read is null ? "-" : read.Order + " ‖ " + read.Text;
            if (said != string.Join(" ‖ ", parts.Skip(1))) wrong.Add(row + "  →  " + said.Replace("\n", "⏎"));
        }
        if (wrong.Count > 0) throw new InvalidOperationException($"{wrong.Count} messages mal séparés sur {rows.Length} :\n" + string.Join('\n', wrong));
        // What another request holds is never parted: the model needs all of it.
        foreach (var whole in new[] { "Rédige un mail : le serveur sera coupé demain", "C'est quoi un VLAN ?", "Traduis en anglais" })
            if (TextRequest.Read(whole) is { } request && GivenText.Of(request, whole) is not null) throw new InvalidOperationException("Message séparé à tort : " + whole);
    }
}
