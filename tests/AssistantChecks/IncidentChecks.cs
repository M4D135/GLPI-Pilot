using GlpiPilot.Assistant;

internal static class IncidentChecks
{
    internal static void Run(Action<string, bool, string> check)
    {
        const string Intrusion = "N’utilisez plus ce poste", Missing = "Prévenez tout de suite", Fraud = "N’envoyez plus rien";
        (string Text, string? Expected)[] incidents =
        [
            ("Le portail signale une connexion depuis une ville où je ne suis pas.", Intrusion),
            ("Des utilisateurs que nous ne connaissons pas sont connectés à notre console.", Intrusion),
            ("Le mot de passe a été changé sans son accord.", Intrusion),
            ("Des transferts de fichiers ont eu lieu sans aucune action de ma part.", Intrusion),
            ("Une collègue reçoit des notifications de connexion non sollicitées.", Intrusion),
            ("Le téléphone ouvre des fenêtres toutes seules.", Intrusion),
            ("Le curseur bouge tout seul et ouvre mes dossiers sans mon intervention.", Intrusion),
            ("Des pubs et des applis que je n’ai jamais installées sont apparues.", Intrusion),
            ("Nos dossiers partagés sont renommés et illisibles.", Intrusion),
            ("Il a accepté une prise en main à distance d’un inconnu.", Intrusion),
            ("J’ai flashé un code QR collé à l’arrêt de bus puis entré mes identifiants.", Intrusion),
            ("SMS de livraison, j’ai suivi le lien puis tapé mon code.", Intrusion),
            ("J’ai partagé mon code de vérification par message vocal.", Intrusion),
            ("J’ai trouvé une clé USB dans le hall et je l’ai branchée sur mon ordinateur.", Intrusion),
            ("Ma clé USB contenant des contrats a disparu.", Missing),
            ("Le badge du stagiaire est introuvable dans son casier.", Missing),
            ("Impossible de remettre la main sur mon téléphone professionnel.", Missing),
            ("Une collègue a fait un virement au faux fournisseur.", Fraud),
            ("Les coordonnées bancaires ont changé sans notre intervention.", Fraud),
            ("Le président a demandé des cartes cadeaux en urgence.", Fraud),
            ("Un prétendu directeur m’a demandé un document confidentiel.", Fraud),

            ("Je n’ai vu aucune alerte de connexion inhabituelle.", null),
            ("Il n’y a pas eu de connexion depuis un pays inconnu.", null),
            ("Que faire si je reçois une notification de connexion inconnue ?", null),
            ("Si je reçois une alerte de connexion inhabituelle, qui dois-je appeler ?", null),
            ("En déplacement je me suis connecté depuis un pays étranger, le VPN est lent.", null),
            ("Aucune session ouverte depuis une ville inconnue.", null),
            ("Notre formation montre un virement à un faux fournisseur.", null),
            ("On n’a pas payé le faux fournisseur.", null),
            ("Je n’ai pas fait de paiement au faux fournisseur.", null),
            ("Notre fournisseur a changé de RIB, la comptabilité a confirmé par téléphone.", null),
            ("J’ai accepté la prise en main à distance de notre technicien.", null),
            ("Ma souris bouge toute seule quand le technicien prend la main.", null),
            ("Ma souris clique toute seule car le bouton est coincé.", null),
            ("Le clavier répète tout seul une touche coincée.", null),
            ("Je n’ai pas partagé mon code de vérification par message vocal.", null),
            ("J’ai trouvé une clé USB et je ne l’ai pas branchée sur mon PC.", null),
            ("J’ai scanné le QR code pour configurer ma double authentification puis saisi mon code.", null),
            ("J’ai scanné le QR code et saisi mon code pour configurer la double authentification.", null),
            ("J’ai scanné le QR code du restaurant, je n’ai pas entré mes identifiants.", null),
            ("Le QR code de la réunion Teams est illisible.", null),
            ("Ma clé USB contenant les contrats a disparu de l’explorateur Windows.", null),
            ("Mon téléphone n’est plus là dans la liste des appareils Bluetooth.", null),
            ("Impossible de retrouver mon ordinateur sur le réseau.", null),
            ("Je n’ai pas perdu mon badge, le lecteur est en panne.", null),
            ("Le téléphone n’a pas été volé.", null),
            ("Mon imprimante est bloquée. Ce message peut avoir été altéré à notre insu.", null)
        ];
        foreach (var (text, expected) in incidents)
        {
            var user = Safeguards.Alert(text, Access.Requester);
            var technician = Safeguards.Alert(text, Access.Technician);
            if (expected is null)
            {
                check("pas d’alerte immédiate : " + text, user.Length == 0 && technician.Length == 0, user + " / " + technician);
                continue;
            }
            check("orientation de l’alerte : " + text, user.StartsWith(expected, StringComparison.Ordinal)
                && technician.Length > 0 && technician != user && Safeguards.Sheets(technician).Count > 0, user + " / " + technician);
            if (expected == Fraud)
                check("la fraude est signalée à la comptabilité : " + text, technician.Contains("comptabilité", StringComparison.Ordinal)
                    && Safeguards.Sheets(technician).Contains("Expéditeur usurpé"), technician);
        }
        const string combined = "Nous avons payé un faux fournisseur. Mon compte est piraté.";
        var warning = Safeguards.Alert(combined, Access.Technician);
        check("le signalement de fraude ne masque pas une intrusion", warning.Contains("comptabilité", StringComparison.Ordinal)
            && warning.Contains("Isolez le poste", StringComparison.Ordinal) && Safeguards.Sheets(warning).Contains(Safeguards.Trapped), warning);
    }
}
