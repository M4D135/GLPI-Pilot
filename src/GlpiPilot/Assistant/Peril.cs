using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>What people tell when somebody may have got in, in a few plain sentences, beside what they tell of an ordinary day with the same words. A rule on words
/// misses « un visiteur est reparti avec la tablette » : the reranker says which of these sentences the message comes closest to.</summary>
internal static class Peril
{
    // Chosen among forty-one sentences on 1171 written messages. One more is not free: the person waits for each.
    private static readonly (string Told, string Sheet)[] Grave =
    [
        ("J'ai donné mon mot de passe ou un code à une personne que je ne connais pas.", Safeguards.Trapped),
        ("J'ai saisi mes identifiants sur un faux site après avoir suivi le lien d'un message frauduleux.", Safeguards.Trapped),
        ("Un faux technicien m'a appelé et m'a fait installer un logiciel ou a pris la main sur mon poste.", Safeguards.Trapped),
        ("Mon compte est piraté : quelqu'un d'autre s'y connecte ou envoie des messages à ma place.", Safeguards.Trapped),
        ("J'ai cliqué sur un lien frauduleux et rempli ce qu'on me demandait.", Safeguards.Trapped),
        ("J'ai ouvert une pièce jointe suspecte, j'ai peur d'avoir attrapé un virus.", Safeguards.Trapped),
        ("J'ai communiqué un code reçu par SMS à quelqu'un qui m'a appelé.", Safeguards.Trapped),
        ("L'antivirus a trouvé une menace active sur mon poste.", Safeguards.Infected),
        ("Un message réclame de l'argent pour me rendre mes fichiers.", Safeguards.Held),
        ("J'ai perdu ou oublié quelque part mon ordinateur, mon téléphone, ma clé USB ou mon badge.", Safeguards.Taken),
        ("Un appareil de l'entreprise a disparu, ou quelqu'un est parti avec.", Safeguards.Taken),
        ("J'ai laissé mon ordinateur, mon téléphone ou un dossier dans un train, un taxi, un hôtel ou un restaurant.", Safeguards.Taken)
    ];
    private static readonly string[] Ordinary =
    [
        "Mon mot de passe est refusé, oublié ou expiré, ou mon compte est verrouillé.",
        "Un logiciel, un site ou un fichier ne s'ouvre pas, ou affiche un message d'erreur.",
        "J'ai reçu un message suspect et je n'ai rien ouvert.",
        "Je demande un logiciel, un matériel ou un droit d'accès.",
        "L'antivirus bloque un fichier ou un logiciel de confiance.",
        "J'ai tapé mon identifiant et mon mot de passe sur un site habituel, et un message d'erreur s'affiche.",
        "J'ai ouvert un mail ou une pièce jointe de travail : elle est vide, illisible ou introuvable.",
        "J'ai perdu un fichier, un raccourci, un droit, le son ou la connexion."
    ];
    /// <summary>The note from which a sentence tells the same thing as the message, and how far the first one must stand above any ordinary one.</summary>
    private const float Least = -0.5f, Apart = 3f;
    /// <summary>The closeness from which a sheet on an everyday subject clearly speaks of what is told.</summary>
    private const double Familiar = .60;

    /// <summary>Whether a message is worth these notes: a sheet about a danger is close to it, or no other is known to speak of it clearly. « Un visiteur est reparti
    /// avec la tablette » is close to no sheet at all.</summary>
    internal static bool Possible(IReadOnlyList<(RelaisSheet Sheet, double? Closeness)> close) =>
        close.All(item => item.Closeness is null or < Familiar) || close.Any(item => Safeguards.Perilous(item.Sheet.Title));

    /// <summary>The general sheet on the danger that a message tells, from the notes that it gives to these sentences. Empty when it tells none, or when nobody can say.
    /// Four ordinary messages in five suit no danger: the other sentences are not read for them.</summary>
    internal static async Task<string> SheetAsync(Func<List<string>, Task<float[]?>> notes)
    {
        if (await notes([.. Grave.Select(one => one.Told)]).ConfigureAwait(false) is not { } dangers) return "";
        var first = Enumerable.Range(0, Grave.Length).MaxBy(index => dangers[index]);
        if (dangers[first] < Least || await notes([.. Ordinary]).ConfigureAwait(false) is not { } usual) return "";
        return dangers[first] - usual.Max() >= Apart ? Grave[first].Sheet : "";
    }
}
