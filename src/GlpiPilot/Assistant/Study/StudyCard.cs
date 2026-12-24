using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlpiPilot.Assistant;

/// <summary>One line of a card: a sentence as a ticket has it, and the distinct tickets that say it, the one it was copied from first.</summary>
public sealed record StudyLine(string Text, IReadOnlyList<string> Tickets)
{
    /// <summary>A person rewrote it: it is their sentence, no longer the one of a ticket.</summary>
    public bool Edited { get; init; }
    [JsonIgnore] internal int Times => Tickets.Count;
}

/// <summary>What one ticket gives to a card: the sentences chosen in it, by the model or by the rules.</summary>
internal sealed record StudyNote(string Ticket, DateTimeOffset? Date, IReadOnlyList<string> Signs, IReadOnlyList<string> Causes, IReadOnlyList<string> Gestures, IReadOnlyList<string> Controls)
{
    internal IReadOnlyList<string> Of(StudyPart part) => part switch { StudyPart.Sign => Signs, StudyPart.Cause => Causes, StudyPart.Gesture => Gestures, _ => Controls };
}

/// <summary>What the service knows of one trouble, told only in the words of its tickets.</summary>
public sealed record StudyCard(string Subject, IReadOnlyList<StudyLine> Signs, IReadOnlyList<StudyLine> Causes, IReadOnlyList<StudyLine> Gestures, IReadOnlyList<StudyLine> Controls, int Tickets)
{
    // Two sentences that share this part of their words say the same thing, unless one names what the other does not: a version, a menu, a code.
    private const double Same = .5;
    private const int Least = 2, MostLines = 8;
    /// <summary>What the assistant reads of a note. The gestures that settled most tickets come first, so that they are the ones that fit.</summary>
    private const int Served = 400;
    internal const string Prefix = "savoir:";
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    internal IEnumerable<StudyLine> Lines => Signs.Concat(Causes).Concat(Gestures).Concat(Controls);

    /// <summary>The card of a subject, from what was kept of each ticket. Null under two tickets that say what was done: one case is no knowledge.</summary>
    internal static StudyCard? Assemble(string subject, IReadOnlyList<StudyNote> notes)
    {
        if (notes.Count(note => note.Gestures.Count > 0) < Least) return null;
        return new(subject, Merge(notes, StudyPart.Sign, 3), Merge(notes, StudyPart.Cause, 3), Merge(notes, StudyPart.Gesture, 5), Merge(notes, StudyPart.Control, 3), notes.Count);
    }

    private static List<StudyLine> Merge(IReadOnlyList<StudyNote> notes, StudyPart part, int most)
    {
        var groups = new List<(string Text, HashSet<string> Roots, HashSet<string> Exact, List<string> Tickets, DateTimeOffset Last)>();
        // The most recent words tell the present state of things: they are the ones copied.
        foreach (var note in notes.OrderByDescending(note => note.Date ?? DateTimeOffset.MinValue).ThenBy(note => note.Ticket, StringComparer.Ordinal))
            foreach (var text in note.Of(part))
            {
                var (roots, exact) = (WordRoots.In(text), ExactTerms.In(text).Select(WordRoots.Plain).ToHashSet(StringComparer.Ordinal));
                var known = groups.FindIndex(group => group.Exact.SetEquals(exact) && Alike(group.Roots, roots));
                if (known < 0) groups.Add((text, roots, exact, [note.Ticket], note.Date ?? DateTimeOffset.MinValue));
                else if (!groups[known].Tickets.Contains(note.Ticket)) groups[known].Tickets.Add(note.Ticket);
            }
        return groups.OrderByDescending(group => group.Tickets.Count).ThenByDescending(group => group.Last).Take(most).Select(group => new StudyLine(group.Text, group.Tickets)).ToList();
    }

    private static bool Alike(HashSet<string> one, HashSet<string> other)
    {
        var shared = one.Count(other.Contains);
        return shared >= 2 && shared >= Same * (one.Count + other.Count - shared);
    }

    /// <summary>The card as the assistant reads it: whole sentences only, for as long as there is room.</summary>
    internal Guide Serve(string id, DateTimeOffset? reviewed)
    {
        var text = "« " + Subject + " », d’après " + Count(Tickets) + ".";
        // At least one gesture, however long: a card that proposes nothing is no use.
        var first = true;
        foreach (var line in Gestures)
        {
            var next = " " + Closed(line.Text) + (line.Times > 1 ? " (" + Count(line.Times) + ")" : "");
            if (!first && text.Length + next.Length > Served) continue;
            text += next;
            first = false;
        }
        foreach (var (heading, lines) in new[] { (" Contrôle : ", Controls), (" Cause relevée : ", Causes) })
            if (lines.Count > 0 && text.Length + heading.Length + lines[0].Text.Length < Served) text += heading + Closed(lines[0].Text);
        return new(Prefix + id, "Fiche relue par le service", text) { Note = true, Date = reviewed };
    }

    private static string Closed(string text) => text[^1] is '.' or '!' or '?' or '…' or ':' ? text : text + ".";
    private static string Count(int tickets) => tickets.ToString(French) + (tickets > 1 ? " tickets" : " ticket");

    /// <summary>The same card as a person corrected it. A line left as it was keeps its tickets; a line rewritten is theirs.</summary>
    internal StudyCard Corrected(IReadOnlyList<string> signs, IReadOnlyList<string> causes, IReadOnlyList<string> gestures, IReadOnlyList<string> controls)
    {
        List<StudyLine> Lines(IReadOnlyList<StudyLine> before, IReadOnlyList<string> after)
        {
            var kept = after.Select(text => text.Trim()).Where(text => text.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (kept.Count > MostLines || kept.Any(text => text.Length > StudySentences.Longest)) throw new InvalidDataException("Une fiche tient en huit lignes par partie, de 500 caractères chacune.");
            // A rewritten line still speaks of the tickets of the line it comes from, when it says nearly the same.
            return kept.Select(text => before.FirstOrDefault(line => line.Text == text)
                ?? new StudyLine(text, before.FirstOrDefault(line => Alike(WordRoots.In(line.Text), WordRoots.In(text)))?.Tickets ?? []) { Edited = true }).ToList();
        }
        var card = this with { Signs = Lines(Signs, signs), Causes = Lines(Causes, causes), Gestures = Lines(Gestures, gestures), Controls = Lines(Controls, controls) };
        if (card.Gestures.Count == 0) throw new InvalidDataException("Gardez au moins un geste, ou choisissez « Fausse ».");
        foreach (var line in card.Lines.Where(line => line.Edited))
            if (Core.RelaisMemorySecrets.Found(line.Text) is { } secret) throw new InvalidDataException("Cette fiche contient " + secret + ". Retirez cette information.");
        return card;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal string Written() => JsonSerializer.Serialize(this, Json);
    internal static StudyCard Read(string json) => JsonSerializer.Deserialize<StudyCard>(json, Json) ?? throw new InvalidDataException("Fiche illisible.");
}
