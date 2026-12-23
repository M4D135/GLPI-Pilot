using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>What the assistant was asked to keep: a sentence a person typed, never a text of a ticket nor of an answer. Who said it, when,
/// and from which conversation or passage, go with it.</summary>
internal sealed record RelaisMemoryItem
{
    /// <summary>An instruction shown above an answer, a correction shown the same way, a word of the house, a solution that worked or not.</summary>
    internal const string Instruction = "consigne", Correction = "correction", Vocabulary = "vocabulaire", Solution = "solution";
    internal const string Active = "actif", Replaced = "remplace";

    public string Kind { get; init; } = "";
    /// <summary>The sentence typed. For a solution, the question it answered.</summary>
    public string Text { get; init; } = "";
    /// <summary>A word of the house and what it means.</summary>
    public string Term { get; init; } = "";
    public string Meaning { get; init; } = "";
    /// <summary>The piece a solution was read from, as the search knows it, and whether it worked.</summary>
    public string Target { get; init; } = "";
    public bool Works { get; init; }
    public string Conversation { get; init; } = "";
    /// <summary>The message it was asked in.</summary>
    public string Message { get; init; } = "";
    /// <summary>A short, explicitly confirmed search context for a manual correction.</summary>
    public string Context { get; init; } = "";
    [JsonIgnore] public string RecallText => Context.Length == 0 ? Text : Context;
    /// <summary>The ticket it was kept under, which the session must still see, and the fingerprint of the passage shown then.</summary>
    public string Ticket { get; init; } = "";
    public string Passage { get; init; } = "";
    public string Author { get; init; } = "";
    public string Installation { get; init; } = "";
    /// <summary>Kept by an end user: never served with what a technician kept, nor the other way round.</summary>
    public bool Public { get; init; }
    /// <summary>Whose it is in the space of end users: the proven GLPI account, as a hash. A workstation may be shared.</summary>
    public string Owner { get; init; } = "";

    [JsonIgnore] public string Id { get; init; } = "";
    [JsonIgnore] public string State { get; init; } = Active;
    [JsonIgnore] public DateTimeOffset CreatedAt { get; init; }
    [JsonIgnore] public string Replaces { get; init; } = "";
    [JsonIgnore] public long Uses { get; init; }
    [JsonIgnore] public DateTimeOffset? UsedAt { get; init; }
    /// <summary>The vector of its text, when the weights in use made it.</summary>
    [JsonIgnore] public byte[]? Vector { get; init; }

    [JsonIgnore] public bool IsActive => State == Active;
    [JsonIgnore] public bool IsNote => Kind is Instruction or Correction;
    /// <summary>The number of the ticket it is tied to.</summary>
    [JsonIgnore] public string TicketId => Ticket.Length == 0 ? "" : Ticket[(Ticket.LastIndexOf(':') + 1)..];
}

/// <summary>A sentence kept that concerns a question, as it is shown above the answer.</summary>
public sealed record RelaisMemoryNote(string Id, string Kind, string Text, DateTimeOffset Date)
{
    public string Thread { get; init; } = "";
    public string Match { get; init; } = "";
}

/// <summary>What the memory does not keep, and why, in words for the person who asked.</summary>
internal class RelaisMemoryRefusedException(string message) : InvalidOperationException(message);
/// <summary>What was forgotten, and comes back only where the person asks for it again.</summary>
internal sealed class RelaisMemoryForgottenException(string message) : RelaisMemoryRefusedException(message);

/// <summary>How much the memory holds, and from when it speaks. Measured with the weights of the search by meaning on invented sentences: an
/// instruction and a question it concerns are at .53 to .79, those that have nothing in common below .58.</summary>
internal static class RelaisMemoryThresholds
{
    internal const int Text = 600, Term = 80, Context = 180, Items = 500;
    /// <summary>How many of the versions a memory replaced are kept.</summary>
    internal const int Versions = 10;
    /// <summary>An instruction is close enough alone, or a little less when it shares a word with the question. Without vectors, it shares two.</summary>
    internal const double Note = .60, NoteShared = .52;
    internal const int Notes = 3, NoteWords = 2, WordCharacters = 3;
    /// <summary>Two questions about one product are close whatever its trouble: a solution that worked only moves up, and one that did not is
    /// left out only where the question is nearly the same.</summary>
    internal const double Worked = .72, Failed = .86, WorkedWeight = .7;
    internal const int Solutions = 3, Expansions = 3, VectorsAtOnce = 8;
    /// <summary>How many tickets one question asks GLPI for, to know whether the session still sees what is tied to them.</summary>
    internal const int Checks = 4;
    /// <summary>Words in a row that make a copy of a text, how much of a sentence may be one, and the row that is one alone.</summary>
    internal const int CopiedWords = 5, CopiedRow = 8;
    internal const double Copied = .6;
    /// <summary>A meaning of a word of the house is short: from there it may be a sentence of a ticket.</summary>
    internal const int MeaningWords = 6;
    /// <summary>Texts shown since the start, against which a sentence is read.</summary>
    internal const int Shown = 120;
    /// <summary>What waits for a confirmation at once, and how long a preview holds.</summary>
    internal const int Pending = 20;
    internal static readonly TimeSpan PreviewLife = TimeSpan.FromMinutes(10);
}

/// <summary>The rules of the memory, without any storage.</summary>
internal static class RelaisMemoryRules
{
    internal const string Forgotten = "Ce souvenir a été oublié, sur demande : il ne revient pas tout seul.";
    internal const string ForgottenSolution = "Ce retour a été oublié, sur demande : il ne revient pas tout seul.";
    internal const string Sealed = "La mémoire de ce poste a été chiffrée par un autre compte Windows : rien ne peut y être ajouté. « Tout effacer », dans Réglages › Assistant › Mémoire, permet d’en ouvrir une neuve.";
    internal const string Changed = "La mémoire a changé depuis cet aperçu. Relancez la demande.";
    internal const string CopiedText = "Cette phrase reprend un texte de ticket ou de réponse. À écrire autrement : la mémoire ne garde que ce qui est tapé ici.";
    internal const string Full = "La mémoire est pleine. Oubliez des souvenirs dans Réglages › Assistant › Mémoire.";
    internal const string Gone = "Ce souvenir n’existe plus.";

    /// <summary>Lower case without accents nor punctuation: what makes two sentences the same.</summary>
    internal static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format) continue;
            if (char.IsLetterOrDigit(ch)) folded.Append(char.ToLowerInvariant(ch));
            else if (folded.Length > 0 && folded[^1] != ' ') folded.Append(' ');
        }
        return folded.ToString().TrimEnd();
    }
    internal static string[] Words(string text) => Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>What identifies a memory in its space, whatever its case, accents or punctuation. An instruction and a correction that say
    /// the same are the same.</summary>
    internal static string Identity(RelaisMemoryItem item) => string.Join('\n', item.Public ? "public " + item.Owner : "interne", item.Installation, item.Kind switch
    {
        RelaisMemoryItem.Vocabulary => "mot\n" + Fold(item.Term) + "\n" + Fold(item.Meaning),
        RelaisMemoryItem.Solution => "solution\n" + item.Target + "\n" + (item.Works ? "oui" : "non") + "\n" + Fold(item.Text),
        RelaisMemoryItem.Correction when item.Context.Length > 0 => "correction\n" + item.Ticket + "\n" + Fold(item.Context) + "\n" + Fold(item.Text),
        _ => "phrase\n" + Fold(item.Text)
    });
    /// <summary>All that is left of a forgotten memory: it recognises that memory, and says nothing of it.</summary>
    internal static byte[] Mark(byte[] salt, RelaisMemoryItem item) => HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(Identity(item)));
    internal static string Fingerprint(string passage) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passage))).ToLowerInvariant();

    /// <summary>A memory as it may be kept, its spaces tidied, or the reason why it is not.</summary>
    internal static RelaisMemoryItem Checked(RelaisMemoryItem item)
    {
        static string Tidy(string text) => Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant).Trim();
        static string Bare(string text) => Tidy(text).Trim('«', '»', '"', '“', '”', '.', ' ', ' ');
        var kept = item with { Text = Tidy(item.Text), Context = item.Kind == RelaisMemoryItem.Correction ? Tidy(item.Context) : "", Term = Bare(item.Term), Meaning = Bare(item.Meaning), Message = RelaisVectors.Cut(Tidy(item.Message), RelaisMemoryThresholds.Text) };
        if (kept.Installation.Length == 0) throw new RelaisMemoryRefusedException("Choisissez une installation GLPI.");
        if (kept.Public && kept.Owner.Length == 0) throw new RelaisMemoryRefusedException("Session GLPI à rouvrir : ce profil ne retient que pour un compte reconnu.");
        if (!kept.Public) kept = kept with { Owner = "" };
        if (kept.Kind == RelaisMemoryItem.Vocabulary)
        {
            if (Words(kept.Term).Length == 0 || Words(kept.Meaning).Length == 0) throw new RelaisMemoryRefusedException("Indiquez le mot et ce qu’il veut dire.");
            if (kept.Term.Length > RelaisMemoryThresholds.Term || kept.Meaning.Length > RelaisMemoryThresholds.Term)
                throw new RelaisMemoryRefusedException($"Un mot et son sens tiennent chacun en {RelaisMemoryThresholds.Term} caractères.");
            if (Fold(kept.Term) == Fold(kept.Meaning)) throw new RelaisMemoryRefusedException("Le mot et son sens sont identiques.");
            kept = kept with { Text = $"« {kept.Term} » veut dire « {kept.Meaning} »", Target = "", Works = false };
        }
        else
        {
            if (kept.Kind is not (RelaisMemoryItem.Instruction or RelaisMemoryItem.Correction or RelaisMemoryItem.Solution)) throw new RelaisMemoryRefusedException("Type de souvenir inconnu.");
            if (Words(kept.Text).Length == 0) throw new RelaisMemoryRefusedException("Écrivez la phrase à retenir.");
            if (kept.Text.Length > RelaisMemoryThresholds.Text) throw new RelaisMemoryRefusedException($"Une phrase à retenir tient en {RelaisMemoryThresholds.Text} caractères.");
            if (kept.Kind == RelaisMemoryItem.Solution && kept.Target.Length is 0 or > 400) throw new RelaisMemoryRefusedException("La solution concernée n’est pas identifiée.");
            kept = kept.Kind == RelaisMemoryItem.Solution ? kept with { Term = "", Meaning = "" } : kept with { Term = "", Meaning = "", Target = "", Works = false };
        }
        if (kept.Context.Length > RelaisMemoryThresholds.Context || kept.Context.Length > 0 &&
            TicketLibraryResolutionService.RelaisContentWords(kept.Context).Distinct(StringComparer.Ordinal).Count() < 2)
            throw new RelaisMemoryRefusedException($"Indiquez un contexte précis : au moins deux mots utiles, {RelaisMemoryThresholds.Context} caractères au plus.");
        // A secret may be told as a word and its meaning, either way.
        string[] pair = kept.Kind == RelaisMemoryItem.Vocabulary ? [kept.Term + " est le " + kept.Meaning] : [];
        foreach (var text in new[] { kept.Text, kept.Term, kept.Meaning, kept.Message, kept.Context }.Concat(pair))
            if (RelaisMemorySecrets.Found(text) is { } secret)
                throw new RelaisMemoryRefusedException($"La mémoire ne garde aucun secret, et ce texte ressemble à {secret}. Retirez-le, puis recommencez.");
        return kept with { Conversation = RelaisVectors.Cut(kept.Conversation, 64), Author = RelaisVectors.Cut(kept.Author, 80) };
    }

    /// <summary>What a memory says in sentences, where a text of a ticket or of an answer could be.</summary>
    internal static IEnumerable<string> Sentences(RelaisMemoryItem item) => item.IsNote ? (item.Context.Length > 0 ? [item.Text, item.Context] : [item.Text])
        : item.Kind == RelaisMemoryItem.Vocabulary ? new[] { item.Term, item.Meaning }.Where(text => Words(text).Length >= RelaisMemoryThresholds.MeaningWords) : [];
    internal static bool Copies(RelaisMemoryItem item, IReadOnlyCollection<string> shown) => Sentences(item).Any(text => Copies(text, shown));

    /// <summary>Whether a sentence is mostly a copy of texts that were shown, or holds a long row of their words.</summary>
    internal static bool Copies(string text, IEnumerable<string> shown)
    {
        var words = Words(text);
        foreach (var source in shown)
        {
            var held = " " + Fold(source) + " ";
            // A few words are a copy only when they are the whole text.
            if (words.Length < RelaisMemoryThresholds.CopiedWords)
            {
                if (words.Length >= 3 && held == " " + string.Join(' ', words) + " ") return true;
                continue;
            }
            int rows = words.Length - RelaisMemoryThresholds.CopiedWords + 1, found = 0;
            for (var i = 0; i < rows; i++)
                if (held.Contains(" " + string.Join(' ', words.Skip(i).Take(RelaisMemoryThresholds.CopiedWords)) + " ", StringComparison.Ordinal)) found++;
            if (found >= rows * RelaisMemoryThresholds.Copied || Rows(words).Any(row => held.Contains(" " + row + " ", StringComparison.Ordinal))) return true;
        }
        return false;
    }

    /// <summary>Every row of words of a sentence that is a copy alone.</summary>
    internal static IEnumerable<string> Rows(string[] words)
    {
        for (var i = 0; i + RelaisMemoryThresholds.CopiedRow <= words.Length; i++) yield return string.Join(' ', words.Skip(i).Take(RelaisMemoryThresholds.CopiedRow));
    }

    /// <summary>Where a word of the house is said in a text: its words in a row, whatever their case, accents or plural.</summary>
    internal static bool Says(IReadOnlyList<string> said, string term)
    {
        var words = Words(term).Select(Single).ToArray();
        if (words.Length == 0) return false;
        for (var at = 0; at + words.Length <= said.Count; at++)
            if (words.Select((word, i) => said[at + i] == word).All(same => same)) return true;
        return false;
    }
    internal static string[] Said(string text) => Words(text).Select(Single).ToArray();
    private static string Single(string word) => word.Length > 3 ? word.TrimEnd('s', 'x') : word;

    internal static string Label(RelaisMemoryItem item) => item.Kind switch
    {
        RelaisMemoryItem.Vocabulary => "Vocabulaire",
        RelaisMemoryItem.Solution => item.Works ? "Solution qui a marché" : "Solution qui n’a pas marché",
        RelaisMemoryItem.Correction => "Correction",
        _ => "Consigne"
    };
    internal static string Day(DateTimeOffset date) => date.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("fr-FR"));
}
