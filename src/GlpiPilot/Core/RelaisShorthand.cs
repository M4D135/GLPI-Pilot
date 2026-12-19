using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The short and misspelled forms that technicians write in GLPI, as the word they stand for: « MAJ du pilote », « reset mdp »,
/// « suppr. du profil », « microphone » for « micro ». Only forms that mean one thing in a ticket. The text that is shown, indexed or cited never changes.</summary>
internal static class RelaisShorthand
{
    private static readonly Dictionary<string, string> Forms = new (string Word, string Short)[]
    {
        ("mise a jour", "maj update updates upgrade"), ("installation", "install instal instalation"),
        ("reinstallation", "reinstall reinstal reinst reinstalation"), ("desinstallation", "desinstall desinstal desinst desinstalation uninstall"),
        ("suppression", "suppr supression suppresion supresion"), ("supprime", "suprime supprimme"),
        ("redemarrage", "reboot restart redem redemarage redemmarage redemmarrage"), ("redemarre", "reboote redemare redemmarre redemmare"),
        ("reinitialisation", "reset reinit raz"), ("reinitialise", "resete resette"),
        ("synchronisation", "synchro sync"), ("resynchronisation", "resynchro resync"),
        ("remplacement", "rempl remplact rplt remplacment"), ("changement", "chgt chgmt"), ("modification", "modif modifs"),
        ("desactivation", "desact"), ("deblocage", "debloc"), ("deverrouillage", "deverr deverouillage unlock"), ("deverrouille", "deverouille"),
        ("configuration", "config configs conf cfg"), ("reconfiguration", "reconf reconfig"), ("renouvellement", "renouv renouvelement"),
        ("telechargement", "telech telecharg"), ("service", "svc"), ("serveur", "srv"), ("connexion", "cnx connex connection"), ("connexions", "connections"),
        ("application", "appli"), ("applications", "applis"), ("parametre", "param"), ("parametres", "params"),
        ("mot de passe", "mdp pwd"), ("certificat", "certif"), ("authentification", "auth authent"),
        ("micro", "microphone"), ("micros", "microphones"), ("spouleur", "spooler"), ("alimentation", "alim"), ("micrologiciel", "firmware"),
        ("station d accueil", "dock")
    }.SelectMany(form => form.Short.Split(' ').Select(key => (Key: key, form.Word))).ToDictionary(form => form.Key, form => form.Word, StringComparer.Ordinal);

    // The full stop of « suppr. du profil » belongs to the short form. At the end of a sentence it stays.
    private static readonly Regex Short = new(@"\b(?:" + string.Join('|', Forms.Keys.OrderByDescending(key => key.Length).ThenBy(key => key, StringComparer.Ordinal))
        + @")\b(?:\.(?=[ \t]+[a-z]))?", RegexOptions.CultureInvariant);

    // Two words for one, or a form that the words around it make clear: « fichiers temp », not « temp. du processeur ». « Active Directory » activates nothing.
    private static readonly (Regex Form, string Word)[] Spelled =
    [
        (new(@"\bwi[- ]fi\b", RegexOptions.CultureInvariant), "wifi"),
        (new(@"(?<=\b(?:fichiers?|dossiers?|repertoires?) )(?:temp|tmp)\b", RegexOptions.CultureInvariant), "temporaires"),
        (new(@"\bactive[- ]directory\b", RegexOptions.CultureInvariant), "ad")
    ];

    /// <summary>Takes a text in lower case and without accents.</summary>
    internal static string Expand(string folded) =>
        Spelled.Aggregate(Short.Replace(folded, m => Forms[m.Value.TrimEnd('.')]), (text, form) => form.Form.Replace(text, form.Word));
}
