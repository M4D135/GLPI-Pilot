using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>A solved ticket proves what worked there. Its diagnosis, wiring and even the application that
/// reported an error need not be the same here. Only the person's own words establish that context.</summary>
internal sealed class RemedyContext
{
    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    private static readonly Regex ProfileChange = Pattern(
        @"\b(?:supprim|suppression|effac|recre|reinitialis|ecras|purg|renomm)\w*\b[^;!?]{0,55}\b(?:ntuser\.dat|profil (?:windows|utilisateur|local)|dossier appdata)\b");
    private static readonly Regex DamagedProfile = Pattern(
        @"\b(?:profil(?: utilisateur| windows| local){0,3}(?: est)? (?:corrompu|endommage|inutilisable)|corruption du profil|ntuser\.dat (?:est )?corrompu)\b");
    private static readonly Regex Backup = Pattern(@"\b(?:sauvegarde|copie)(?: du profil)? (?:est )?(?:verifiee|validee|confirmee|testee)\b");

    private static readonly Regex Unconfirmed = Pattern(
        @"\b(?:(?:aucune?|sans|pas de|plus de|non|doute sur la) (?:copie|sauvegarde|corruption)|(?:sauvegarde|copie|profil) (?:du profil )?(?:non |pas |a verifier|incertain|absent|manquant)|(?:corrompu|endommage|verifiee|validee|confirmee|testee) *\?)");

    private static readonly Regex Wiring = Pattern(
        @"\b(?:brassage|patch[ -]?panel|switch|commutateur|baie|prise (?:murale|reseau|rj45)|cable (?:reseau|ethernet)|voyant (?:reseau|vert)|port (?:physique|est down))\b");
    private static readonly Regex Jack = Pattern(@"\bport (?:n[°o] ?)?(\d{1,5}(?:/\d{1,4}){0,3})\b");
    private static readonly Regex Panel = Pattern(@"\b(?:patch[ -]?panel|panneau de brassage|baie) (?:n[°o] ?)?([a-z]{0,5}-?\d{1,5}[a-z]?)\b");
    private static readonly Regex Interface = Pattern(@"\b(?:gigabitethernet|gi|fastethernet|fa|ethernet) ?(\d{1,4}(?:/\d{1,4}){1,3})\b");

    private static readonly Regex SpaceAvailable = Pattern(
        @"\b(?:il (?:me )?reste (?:encore )?(?:de la place|de l'espace|assez (?:de place|d'espace))|j'ai (?:encore |assez )?(?:de la place|de l'espace|d'espace|de place)|(?:disque|stockage) (?:dur )?n'est pas (?:plein|sature)|espace (?:disque )?suffisant)\b");
    private static readonly Regex CleanUp = Pattern(
        @"\b(?:liber\w* (?:de la place|de l'espace|l'espace)|nettoyage (?:du |de )?disque|vid\w* la corbeille|supprim\w* (?:les |des )?fichiers temporaires)\b");
    private static readonly Regex Entrance = Pattern(@"\b(?:portillon|tourniquet|batiment|immeuble|porte|entree|controle d'acces|impossible de (?:rentrer|entrer))\b");
    private static readonly Regex ComputerReader = Pattern(@"\b(?:carte a puce|smart ?card|lecteur (?:de (?:badge|carte) )?usb|port usb|services\.msc)\b");
    private static readonly Regex WindowsUpdate = Pattern(@"\b(?:windows update|mises? a jour (?:de |pour )?windows)\b");
    private static readonly Regex OtherTask = Pattern(
        @"\b(?:profsvc|signatures? outlook|dossier (?:des? |de la )?signatures?|microsoft\\signatures|licence (?:office|microsoft)|adobe reader|exclusions? (?:de l'|de |d')?(?:antivirus|avast))\b");

    private readonly string _said;
    private readonly bool _profile, _wiring, _free, _door, _update;

    internal RemedyContext(string said, Access access)
    {
        _said = WordRoots.Plain(said);
        _profile = !access.PublishedOnly && DamagedProfile.IsMatch(_said) && Backup.IsMatch(_said) && !Unconfirmed.IsMatch(_said);
        _wiring = Wiring.IsMatch(_said);
        _free = SpaceAvailable.IsMatch(_said);
        _door = _said.Contains("badge", StringComparison.Ordinal) && Entrance.IsMatch(_said) && !ComputerReader.IsMatch(_said);
        _update = WindowsUpdate.IsMatch(_said) && !OtherTask.IsMatch(_said);
    }

    internal static RemedyContext For(LibraryQuestion question) => new(question.Typed ?? question.Before + "\n" + question.Message, question.Access);

    internal bool Fits(Guide guide) => Fits(guide.Answer, guide.Title);

    internal bool Fits(string answer, string title = "")
    {
        var text = WordRoots.Plain(answer);
        if (!_profile && ProfileChange.IsMatch(text)) return false;
        // A TCP port is not a jack on a patch panel. Compare labelled numbers, never bare digits in the question.
        if (Borrowed(Panel, text) || Borrowed(Interface, text) || (_wiring || Wiring.IsMatch(text)) && Borrowed(Jack, text)) return false;
        if (!_free && !_door && !_update) return true;
        var subject = title.Length == 0 ? text : WordRoots.Plain(title) + " " + text;
        return !(_free && CleanUp.IsMatch(subject) || _door && ComputerReader.IsMatch(subject)
            || _update && OtherTask.IsMatch(subject) && !WindowsUpdate.IsMatch(text));
    }

    private bool Borrowed(Regex label, string text) => label.Matches(text).Any(match =>
        !label.Matches(_said).Any(given => given.Groups[1].Value == match.Groups[1].Value));
}
