namespace GlpiPilot.Assistant;

/// <summary>What people tell when somebody may have got in, in a few plain sentences, beside what they tell of an ordinary day with the same words. A rule on words
/// misses « un visiteur est reparti avec la tablette » : the reranker says which of these sentences the message comes closest to.</summary>
internal static class Peril
{
    private static readonly (string Told, string Sheet)[] Grave =
    [
        ("J'ai donné mon mot de passe ou un code à une personne que je ne connais pas.", Safeguards.Trapped),
        ("J'ai saisi mes identifiants sur un faux site après avoir suivi le lien d'un message frauduleux.", Safeguards.Trapped),
        ("J'ai ouvert la pièce jointe d'un mail piégé.", Safeguards.Trapped),
        ("Un faux technicien m'a appelé et m'a fait installer un logiciel ou a pris la main sur mon poste.", Safeguards.Trapped),
        ("Mon compte est piraté : quelqu'un d'autre s'y connecte ou envoie des messages à ma place.", Safeguards.Trapped),
        ("Mon ordinateur est infecté par un virus.", Safeguards.Infected),
        ("Mes fichiers sont chiffrés et on me demande de payer une rançon.", Safeguards.Held),
        ("On m'a volé mon ordinateur portable, mon téléphone, ma tablette ou ma clé USB.", Safeguards.Taken),
        ("J'ai perdu ou oublié quelque part mon ordinateur, mon téléphone, ma clé USB ou mon badge.", Safeguards.Taken)
    ];
    private static readonly string[] Ordinary =
    [
        "Mon mot de passe est refusé, oublié ou expiré, ou mon compte est verrouillé.",
        "Un logiciel, un site ou un fichier ne s'ouvre pas, ou affiche un message d'erreur.",
        "J'ai reçu un message suspect et je n'ai rien ouvert.",
        "Je demande un logiciel, un matériel ou un droit d'accès.",
        "Un appareil ne marche plus : écran, imprimante, son, réseau, téléphone, clé USB.",
        "L'antivirus bloque un fichier ou un logiciel de confiance."
    ];
    /// <summary>The note from which a sentence tells the same thing as the message, and how far the first one must stand above any ordinary one.</summary>
    private const float Least = 0f, Apart = 0f;

    internal static List<string> Told => [.. Grave.Select(one => one.Told), .. Ordinary];

    /// <summary>The general sheet on the danger that a message tells, from the notes that it gives to these sentences. Empty when it tells none.</summary>
    internal static string Sheet(IReadOnlyList<float> notes)
    {
        var first = Enumerable.Range(0, Grave.Length).MaxBy(index => notes[index]);
        return notes[first] >= Least && notes[first] - notes.Skip(Grave.Length).Max() >= Apart ? Grave[first].Sheet : "";
    }
}
