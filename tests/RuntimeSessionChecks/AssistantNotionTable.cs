using GlpiPilot.Assistant;

/// <summary>What a request for an explanation asks about: the name that nothing general explains, or none (-). A small model makes the first one up; the
/// second one any model has read about. The names are invented.</summary>
internal static class AssistantNotionTable
{
    private const string Lines = """
        - | VPN c'est quoi exactement
        - | le DNS ça sert à quoi
        - | proxy kesako ?
        - | différence entre cache et cookies ?
        - | un pare-feu ça fait quoi
        - | phishing definition de
        - | malware vs virus c'est quoi la différence
        - | ransomware ça veut dire quoi ?
        - | antivirus, à quoi ça sert ?
        - | le chiffrement c'est quoi
        - | SSO kesako
        - | MFA c'est quoi
        - | backup ça veut dire quoi ?
        - | RAID explique-moi
        - | RAM c'est quoi
        - | BIOS vs UEFI différence entre les deux ?
        - | un pilote ça sert à quoi ?
        - | processeur c'est quoi
        - | DHCP explique moi stp
        - | IP statique vs dynamique, différence ?
        - | LAN c'est quoi
        - | WAN kesako ?
        - | intranet ça veut dire quoi
        - | le cloud à quoi sert ?
        - | SaaS définition de
        - | API c'est quoi
        - | JSON kesako ?
        - | PDF à quoi ça sert
        - | Outlook c'est quoi ?
        - | Teams ça veut dire quoi
        - | Git kesako
        - | un bug c'est quoi
        - | Windows Update ça sert à quoi
        - | Linux définition de
        - | macOS c'est quoi ?
        - | Android kesako ?
        - | USB-C c'est quoi
        - | HDMI à quoi ça sert ?
        - | boot c'est quoi
        - | Secure Boot kesako ?
        - | TPM ça veut dire quoi ?
        - | BitLocker explique-moi
        - | Active Directory c'est quoi
        - | LDAP kesako ?
        - | GPO ça sert à quoi ?
        - | Exchange c'est quoi
        - | OneDrive à quoi ça sert ?
        - | NAS kesako
        - | VLAN c'est quoi ?
        - | IPv4 vs IPv6 différence entre ?
        - | NAT ça veut dire quoi
        - | ping explique moi
        - | SSH c'est quoi ?
        - | FTP kesako ?
        - | HTTPS ça veut dire quoi ?
        - | certificat SSL à quoi ça sert ?
        - | DNS over HTTPS kesako
        - | WireGuard c'est quoi ?
        - | RDP ça veut dire quoi ?
        - | VDI kesako ?
        - | Docker c'est quoi
        - | hyperviseur ça sert à quoi ?
        - | partition disque kesako ?
        - | formatage c'est quoi
        - | NTFS vs FAT32 différence entre les deux ?
        - | sauvegarde incrémentielle ça veut dire quoi ?
        - | logs journalisation kesako ?
        - | DMZ c'est quoi
        - | VoIP à quoi ça sert ?
        - | 5G c'est quoi
        - | GPU kesako ?
        - | NVMe ça veut dire quoi ?
        - | PowerShell c'est quoi
        - | registre Windows kesako ?
        - | switch ça sert à quoi ?
        - | routeur c'est quoi ?
        - | modem kesako ?
        - | point d'accès Wi-Fi ça veut dire quoi ?
        - | DDoS c'est quoi
        - | XSS kesako ?
        - | SQL injection ça veut dire quoi ?
        - | un patch c'est quoi ?
        - | EDR à quoi ça sert ?
        - | SIEM kesako ?
        - | Zero Trust c'est quoi
        - | authentification biométrique ça veut dire quoi ?
        - | clé publique / privée différence entre ?
        - | hash c'est quoi ?
        - | AES kesako ?
        - | SHA-256 ça sert à quoi ?
        - | virus vs malware, différence ?
        - | spyware c'est quoi
        - | rootkit kesako ?
        - | botnet ça veut dire quoi ?
        - | Horizon kesako ?
        Pégase | Pégase ça veut dire quoi
        GIPRO | GIPRO définition de ?
        apollo | apollo à quoi ça sert ?
        Nadia | Nadia c'est quoi
        ATLAS-2 | ATLAS-2 kesako ?
        Tourterelle | La Tourterelle ça veut dire quoi
        SIGMA | SIGMA c'est quoi ?
        Kévin | Kévin kesako ?
        ORION-9 | ORION-9 ça sert à quoi
        Phare | Le Phare c'est quoi ?
        ZEPHYR | ZEPHYR kesako
        biblio | biblio ça veut dire quoi ?
        NEXUS-4 | NEXUS-4 à quoi ça sert ?
        Jardin | Le Jardin kesako ?
        VECTO | VECTO c'est quoi ?
        chaton | chaton ça veut dire quoi
        Marc | Marc kesako ?
        SRV-DEV-08 | SRV-DEV-08 c'est quoi
        Forge | La Forge à quoi ça sert ?
        LUMEN | LUMEN kesako ?
        poulailler | poulailler c'est quoi ?
        Inès | Inès ça veut dire quoi
        BASTION-3 | BASTION-3 kesako ?
        KAIRO | KAIRO à quoi ça sert ?
        grenouille | grenouille kesako
        Hugo | Hugo c'est quoi ?
        DB-INT-22 | DB-INT-22 ça veut dire quoi ?
        Atelier | L'Atelier kesako ?
        NOVAE | NOVAE c'est quoi
        escargot | escargot à quoi ça sert ?
        Léa | Léa kesako ?
        Vieux Chêne | Le Vieux Chêne ça veut dire quoi ?
        ORBIS | ORBIS kesako ?
        papillon | papillon c'est quoi ?
        Théo | Théo à quoi ça sert ?
        - | La Source c'est quoi ?
        TESSA | TESSA ça veut dire quoi
        hirondelle | hirondelle kesako ?
        PRINT-07 | PRINT-07 à quoi ça sert ?
        - | Le Magasin kesako ?
        CIBRE | CIBRE c'est quoi ?
        tournesol | tournesol ça veut dire quoi ?
        Emma | Emma kesako ?
        VPN-EXT-5 | VPN-EXT-5 c'est quoi
        Gare | La Gare à quoi ça sert ?
        POLAR | POLAR kesako ?
        renard | renard c'est quoi ?
        Louis | Louis ça veut dire quoi
        MAIL-ARCH-2 | MAIL-ARCH-2 kesako ?
        ZENITH | ZENITH à quoi ça sert ?
        ZORBEK-12 | C'est quoi ZORBEK-12 ?
        Tourterelle | explique-moi le fonctionnement de Tourterelle
        Orion | différence entre Orion et Pégase
        - | C'est quoi le DCHP ?
        - | c quoi un firwall
        - | C'est quoi la DSI ?
        ZORBEK | Je dois former un stagiaire demain. C'est quoi le plus simple ? Explique-moi ce qu'est ZORBEK.
        - | Explique-moi à quoi sert le VPN quand on travaille de chez soi, avec des mots que ma grand-mère comprendrait
        - | C'est quoi AES-256 ?
        - | C'est quoi .NET ?
        - | C'est quoi le C# ?
        - | C'est quoi la norme 802.1x ?
        SRV01 | Qu'est-ce qu'un serveur SRV01 ?
        - | c'est quoi Office 365
        - | Que veut dire MFA ?
        KOBALT-7 | c'est quoi le serveur KOBALT-7 ?
        Brelan | à quoi sert l'appli Brelan ?
        ZEPHYR | c'est quoi l'équipe ZEPHYR
        Moustache | à quoi sert le script Moustache ?
        Totem | qu'est ce que la borne Totem ?
        Plume | explique moi l'appli Plume
        ORANGE-42 | c'est quoi le serveur ORANGE-42
        Kiki | à quoi sert l'outil Kiki ?
        projet Zorro | tu peux me dire c'est quoi le projet Zorro
        Bouleau | définition de la salle Bouleau
        Poules | c'est quoi l'équipe des Poules
        Pipistrelle | à quoi sert le script Pipistrelle ?
        Pépé | qu'est-ce que la borne Pépé
        Fonceur | explique moi l'appli Fonceur
        MIO-3 | c'est quoi le serveur MIO-3 ?
        projet Carotte | à quoi sert le projet Carotte
        Cactus | définition de la salle du Cactus
        Bravo | c'est quoi l'équipe Bravo
        Vache | à quoi sert le script Vache ?
        Loustic | qu'est ce que la borne Loustic ?
        Nougat | explique moi l'appli Nougat
        TILT-9 | c'est quoi le serveur TILT-9
        projet Hérisson | à quoi sert le projet Hérisson ?
        Lapins | définition de la salle des Lapins
        Louis | c'est quoi l'équipe Louis
        Chaussette | à quoi sert le script Chaussette ?
        Zigzag | explique moi l'appli Zigzag
        """;

    internal static void Check()
    {
        var wrong = new List<string>();
        var rows = Lines.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var row in rows)
        {
            var parts = row.Split(" | ", 2);
            var name = TextRequest.Read(parts[1]) is { Kind: TextRequest.Explain } ? Notions.Unknown(parts[1]) is { Length: > 0 } found ? found : "-" : "(non lu)";
            if (name != parts[0]) wrong.Add(row + "  →  " + name);
        }
        if (wrong.Count > 0) throw new InvalidOperationException($"{wrong.Count} noms mal lus sur {rows.Length} :\n" + string.Join('\n', wrong));
        // A name is found whatever its accents and its capitals, and never inside another word.
        if (!Notions.Named("Le serveur pegase, au sous-sol", "Pégase") || Notions.Named("Relance de SRV-PEGASE-2", "Pégase") || Notions.Named("Les orioniens", "Orion")
            || !Notions.Named("Panne sur srv prd 17 ce matin", "SRV-PRD-17") || !Notions.Named("ZORBEK12 redémarre", "Zorbek 12") || Notions.Named("ZORBEK-123", "ZORBEK-12")) throw new InvalidOperationException("Un nom est cherché de travers.");
    }
}
