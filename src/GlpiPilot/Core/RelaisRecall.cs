using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

/// <summary>What the memory does to one question, without a model and without a word more in its instructions: words of the house widen the
/// search, a solution that worked moves up, one that did not is left out, and instructions close to the question are shown above its
/// answer. Nothing kept, or nothing close, and the search is exactly what it is without it.</summary>
internal sealed class RelaisRecall(RelaisMemoryStore store)
{
    /// <summary>Whether the session still sees the ticket a memory is tied to. Without an answer, it is not served.</summary>
    internal Func<RelaisMemoryItem, CancellationToken, Task<bool>>? Sees { get; init; }
    /// <summary>The vectors of texts, as the question has its own.</summary>
    internal Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>>? Vectors { get; init; }
    /// <summary>The request that owns these comparisons, including a recall requested by OpenCode.</summary>
    internal RelaisMeaningRun? Meaning { get; init; }
    /// <summary>Whose memory it is in the space of end users.</summary>
    internal string Owner { get; init; } = "";
    /// <summary>Cited episodes from the actual KBZA journal, after the host revalidates their scope and sources.</summary>
    internal Func<string, bool, string, CancellationToken, Task<IReadOnlyList<RelaisMemoryNote>>>? Episodes { get; init; }

    // A turn may establish its portal scope while verifying the ticket behind a memory,
    // before the live assistant has created its first conversation.
    internal string LiveScope { get; set; } = "";
    private bool _prepared;
    internal void KeepForTurn() => _prepared = _settled;

    internal const string LeftOut = "Une solution notée « n’a pas marché » pour cette question est écartée.";
    private const string Behind = "Une solution notée « sans effet » pour cette question passe après les autres.";
    /// <summary>What failed once may be what settles the next ticket: the assistant of version 6 proposes it after the rest, where the former ways leave it out.</summary>
    internal bool KeepsFailed { get; init; }
    private readonly List<RelaisMemoryNote> _notes = [];
    private readonly List<RelaisMemoryNote> _episodes = [];
    private readonly List<string> _steps = [], _worked = [], _widened = [], _lines = [], _past = [];
    private readonly List<RelaisMemoryItem> _served = [];
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    internal string Omitted { get; init; } = "";
    private IReadOnlyList<RelaisMemoryItem> _kept = [];
    private readonly List<(string From, string To)> _swaps = [];
    private string _asked = "", _meant = "", _installation = "";
    private bool _published;
    private bool _found, _settled;

    /// <summary>The instructions to show above the answer, the closest first, then that a solution was left out.</summary>
    internal IReadOnlyList<RelaisMemoryNote> Notes => _episodes.Count == 0 ? _notes : [.. _notes, .. _episodes];
    /// <summary>What a person wrote and asked to keep, without the quotes of former conversations: a former answer proves nothing.</summary>
    internal IReadOnlyList<RelaisMemoryNote> Kept => _notes.Where(note => note.Kind != RelaisMemoryItem.Solution).ToList();
    /// <summary>The words of the house that the question says, each with the one the tickets may use.</summary>
    internal IReadOnlyList<(string From, string To)> Meanings => _swaps;
    /// <summary>What the memory did, for the detail of the answer.</summary>
    internal IReadOnlyList<string> Steps => _steps;
    /// <summary>What was kept that concerns the question, dated, one line each: data for an agent that reads it, never its instructions.</summary>
    internal IReadOnlyList<string> Lines => _lines;
    /// <summary>What earlier exchanges say. An answer may have copied it from a ticket: the person never asked to keep it.</summary>
    internal IReadOnlyList<string> Past => _past;
    /// <summary>The pieces that worked for such a question, and those that did not.</summary>
    internal IReadOnlyList<string> Worked => _worked;
    internal IReadOnlySet<string> Failed => _failed;
    /// <summary>What the words of the house in the question mean.</summary>
    internal IReadOnlyList<string> Widened => _widened;

    /// <summary>The vector a question is searched by. With a memory, its words of the house are explained first, then what concerns it is found.</summary>
    internal static async Task<byte[]?> VectorAsync(RelaisTalk talk, string installation, bool publicOnly, string words, string meaning, CancellationToken ct)
    {
        if (talk.Recall is not { } recall) return await RelaisAnswer.VectorAsync(talk, meaning, ct).ConfigureAwait(false);
        await recall.OpenAsync(installation, publicOnly, words, ct).ConfigureAwait(false);
        if (!recall._settled) recall._meant = meaning;
        var vector = await RelaisAnswer.VectorAsync(talk, recall.Explained(meaning), ct).ConfigureAwait(false);
        await recall.FindAsync(vector, ct, talk.Meaning).ConfigureAwait(false);
        return vector;
    }

    /// <summary>For an agent that searches several times and in its own words: what concerns the question as it was typed, found once. The
    /// searches that follow change nothing of it.</summary>
    internal static async Task SettleAsync(RelaisTalk talk, string installation, bool publicOnly, string question, CancellationToken ct)
    {
        if (talk.Recall is not { _settled: false } recall) return;
        if (!recall._found) await VectorAsync(talk, installation, publicOnly, question, question, ct).ConfigureAwait(false);
        recall._settled = true;
    }

    /// <summary>The question goes to another path, which finds what concerns it in its own words.</summary>
    internal void Reopen()
    {
        // A fallback after OpenCode must use the same verified context as the first attempt.
        if (!_prepared) (_settled, _found) = (false, false);
    }

    /// <summary>What an agent asks of the memory about a subject of its own, under the same rules. The instructions it finds are shown above the
    /// answer like those of the question; nothing it asks changes the searches.</summary>
    internal RelaisRecalling Recalling(string installation, bool publicOnly) => async (subject, ct) =>
    {
        var meaning = Meaning ?? new();
        var apart = new RelaisRecall(store) { Sees = Sees, Vectors = Vectors, Meaning = meaning, Owner = Owner, Episodes = Episodes, Omitted = Omitted };
        await VectorAsync(new() { Vectors = Vectors, Meaning = meaning, Recall = apart }, installation, publicOnly, subject, subject, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _served.AddRange(apart._served.Where(item => _served.All(known => known.Id != item.Id)));
        _steps.AddRange(apart._steps.Except(_steps, StringComparer.Ordinal));
        _notes.AddRange(apart._notes.Where(note => note.Kind != RelaisMemoryItem.Solution && _notes.All(known => known.Id != note.Id)));
        _episodes.AddRange(apart._episodes.Where(note => _episodes.All(known => known.Id != note.Id)));
        return [.. apart._served.Select(item => new RelaisRecalled(item.Id, RelaisMemoryRules.Label(item).ToLowerInvariant(), item.Text, item.CreatedAt, item.TicketId)),
            .. apart._episodes.Select(item => new RelaisRecalled(item.Id, RelaisRecalled.Exchange, item.Text, item.Date))];
    };

    /// <summary>A text said with what its words of the house mean, in their place: once for each of them.</summary>
    internal IReadOnlyList<string> Rewordings(string text)
    {
        var words = Regex.Matches(text, @"[\p{L}\p{N}]+", RegexOptions.CultureInvariant);
        var said = words.Select(word => RelaisMemoryRules.Said(word.Value) is [var one] ? one : "").ToArray();
        var texts = new List<string>();
        foreach (var (from, to) in _swaps)
        {
            var sought = RelaisMemoryRules.Said(from);
            for (var at = 0; at + sought.Length <= said.Length; at++)
            {
                if (!sought.Select((word, i) => said[at + i] == word).All(same => same)) continue;
                var last = words[at + sought.Length - 1];
                texts.Add(text[..words[at].Index] + to + text[(last.Index + last.Length)..]);
                break;
            }
        }
        return texts;
    }

    /// <summary>A text followed by what its words of the house mean.</summary>
    internal string Explained(string text) => _widened.Count == 0 ? text : text + " (" + string.Join(", ", _widened) + ")";
    /// <summary>The same for a search by words, where they are only more words.</summary>
    internal static string Words(RelaisRecall? recall, string words) => recall is not { Widened.Count: > 0 } ? words : words + " " + string.Join(' ', recall.Widened);
    /// <summary>A search of the full text, and what else it may find. Each part keeps its own rules: an error code stays literal.</summary>
    internal static string Match(RelaisRecall? recall, string match)
    {
        if (recall is not { Widened.Count: > 0 }) return match;
        return string.Join(" OR ", recall.Widened.Select(TicketLibraryResolutionService.RelaisFts).Prepend(match).Where(part => part.Length > 0));
    }
    /// <summary>What was left out of a search.</summary>
    internal static bool Leaves(RelaisRecall? recall, string key) => recall is not null && recall._failed.Contains(key);

    /// <summary>Reads what is kept for one space and one installation, and the words of the house a question says. A memory that cannot be
    /// read never prevents an answer.</summary>
    internal async Task OpenAsync(string installation, bool publicOnly, string asked, CancellationToken ct)
    {
        if (_settled) return;
        if (installation.Length == 0 && !publicOnly) installation = RelaisKbzaScope.LocalInstallation;
        (_kept, _asked, _meant, _found) = ([], asked, asked, false);
        (_installation, _published) = (installation, publicOnly);
        _swaps.Clear(); _notes.Clear(); _episodes.Clear(); _steps.Clear(); _served.Clear(); _worked.Clear(); _widened.Clear(); _failed.Clear(); _lines.Clear(); _past.Clear();
        try { _kept = await store.ServedAsync(installation, publicOnly, ct, publicOnly ? Owner : "").ConfigureAwait(false); }
        catch (Exception error) when (Unreadable(error)) { ct.ThrowIfCancellationRequested(); _steps.Add("Mémoire : illisible pour le moment, la réponse se fait sans elle."); }
        _kept = _kept.Where(item => item.Id != Omitted).ToArray();
        var said = RelaisMemoryRules.Said(asked);
        foreach (var item in _kept.Where(item => item.Kind == RelaisMemoryItem.Vocabulary).OrderByDescending(item => item.Term.Length))
        {
            if (_widened.Count == RelaisMemoryThresholds.Expansions) break;
            // A word of the house reads its meaning, and the meaning reads the word: tickets say one or the other.
            bool term = RelaisMemoryRules.Says(said, item.Term), meaning = RelaisMemoryRules.Says(said, item.Meaning);
            if (term == meaning || !await SeesAsync(item, ct).ConfigureAwait(false)) continue;
            _widened.Add(term ? item.Meaning : item.Term);
            _swaps.Add(term ? (item.Term, item.Meaning) : (item.Meaning, item.Term));
            _lines.Add($"Vocabulaire retenu le {RelaisMemoryRules.Day(item.CreatedAt)} : {item.Text}");
            Tell(item, $"Mémoire : « {item.Term} » veut dire « {item.Meaning} » (retenu le {RelaisMemoryRules.Day(item.CreatedAt)}).");
        }
        if (Episodes is { } episodes)
        {
            try
            {
                _episodes.AddRange((await episodes(installation, publicOnly, asked, ct).ConfigureAwait(false)).Where(n => n.Id != Omitted));
                _past.AddRange(_episodes.Select(note => note.Text));
                if (_episodes.Count > 0) _steps.Add("KBZA : échanges et propositions antérieurs retrouvés, avec leurs sources et leur rôle d’origine.");
            }
            catch (Exception error) when (error is not RelaisScopeChangedException && (Unreadable(error) || error is TimeoutException))
            { ct.ThrowIfCancellationRequested(); _steps.Add("KBZA : rappel indisponible pour cette question ; aucun souvenir non vérifié n’a été utilisé."); }
        }
    }

    internal IReadOnlyList<(string From, string To)>? Aliases(string question, RelaisKbzaScope scope) =>
        question == _asked && scope.Installation == _installation && scope.Public == _published && scope.Owner == Owner ? _swaps : null;

    /// <summary>Finds what concerns the question, from its vector when there is one, from its words otherwise.</summary>
    internal async Task FindAsync(byte[]? vector, CancellationToken ct, RelaisMeaningRun? meaning = null)
    {
        if (_settled) return;
        _found = true;
        var ranked = _kept.Where(item => item.Kind != RelaisMemoryItem.Vocabulary).ToList();
        if (ranked.Count == 0) return;
        if (vector is not null) ranked = await WithVectorsAsync(ranked, ct, meaning ?? Meaning).ConfigureAwait(false);
        var asked = TicketLibraryResolutionService.RelaisContentWords(_asked).ToHashSet(StringComparer.Ordinal);
        // The message alone, without the words a model adds to search it.
        var meant = TicketLibraryResolutionService.RelaisContentWords(_meant).ToHashSet(StringComparer.Ordinal);
        var variants = Rewordings(_asked).Concat(Rewordings(_meant))
            .Select(words => TicketLibraryResolutionService.RelaisContentWords(words).ToHashSet(StringComparer.Ordinal)).ToList();
        var subjects = TicketLibraryResolutionService.RelaisQueryTerms(_asked).Where(term => term.Subject).Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
        var close = ranked.Select(item => (Item: item, Closeness: vector is null || item.Vector is null ? (double?)null : RelaisVectors.Cosine(vector, item.Vector),
            Words: TicketLibraryResolutionService.RelaisContentWords(item.RecallText))).OrderByDescending(x => x.Closeness ?? 0).ThenByDescending(x => x.Words.Count(asked.Contains)).ThenByDescending(x => x.Item.CreatedAt).ToList();
        if (vector is not null) (meaning ?? Meaning)?.Memory(close.Where(item => item.Closeness is not null).Select(item => item.Item.Id));

        // What changes the answer is found first: GLPI is asked for a few tickets only.
        RelaisMemoryItem? left = null;
        foreach (var (item, closeness, words) in close.Where(x => x.Item.Kind == RelaisMemoryItem.Solution))
        {
            if (_worked.Count + _failed.Count == RelaisMemoryThresholds.Solutions) break;
            // The same question in other words is close by its meaning; without vectors, only the same words are the same question.
            var same = words.Length > 0 && (meant.SetEquals(words) || asked.SetEquals(words) || variants.Any(v => v.SetEquals(words)));
            var concerns = same || closeness is { } c && c >= (item.Works ? RelaisMemoryThresholds.Worked : RelaisMemoryThresholds.Failed);
            if (!concerns || _worked.Contains(item.Target) || _failed.Contains(item.Target) || !await SeesAsync(item, ct).ConfigureAwait(false)) continue;
            if (item.Works) _worked.Add(item.Target);
            else if (_failed.Add(item.Target)) left ??= item;
            Tell(item, item.Works ? $"Mémoire : une solution qui a marché (retenu le {RelaisMemoryRules.Day(item.CreatedAt)}) compte davantage dans la recherche."
                : $"Mémoire : une solution qui n’a pas marché pour cette question (retenu le {RelaisMemoryRules.Day(item.CreatedAt)}) {(KeepsFailed ? "passe après les autres" : "est écartée")}.");
        }
        var corrected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (item, closeness, words) in close.Where(x => x.Item.IsNote)
            .OrderByDescending(x => x.Item.Kind == RelaisMemoryItem.Correction ? x.Item.CreatedAt : DateTimeOffset.MinValue))
        {
            if (_notes.Count == RelaisMemoryThresholds.Notes) break;
            var shared = words.Where(word => word.Length >= RelaisMemoryThresholds.WordCharacters && asked.Contains(word)).ToList();
            var said = RelaisMemoryRules.Said(item.Text);
            var alias = _swaps.Any(pair => RelaisMemoryRules.Says(said, pair.To) || RelaisMemoryRules.Says(said, pair.From));
            var concerns = alias || (closeness is { } c ? c >= RelaisMemoryThresholds.Note || c >= RelaisMemoryThresholds.NoteShared && shared.Count > 0
                : shared.Count >= RelaisMemoryThresholds.NoteWords || shared.Any(subjects.Contains));
            if (item.Context.Length > 0)
            {
                var scoped = words.ToHashSet(StringComparer.Ordinal);
                var subset = scoped.Count >= 2 && (scoped.IsSubsetOf(asked) || scoped.IsSubsetOf(meant) || variants.Any(scoped.IsSubsetOf));
                var sharedCount = scoped.Count(asked.Contains);
                var contextSubjects = TicketLibraryResolutionService.RelaisQueryTerms(item.Context)
                    .Where(term => term.Subject || term.Code).Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
                var paraphrase = vector is null && scoped.Count >= 3 && sharedCount >= 2 && sharedCount * 4 >= scoped.Count * 3
                    && (contextSubjects.Count == 0 || contextSubjects.IsSubsetOf(asked));
                // Product overlap alone is deliberately insufficient. Require shared context as well as matching polarity.
                concerns = SameNegativeMarkers(item.Context, _asked) && (subset || paraphrase || closeness is >= RelaisMemoryThresholds.Failed &&
                    sharedCount >= 2 && sharedCount * 2 >= scoped.Count);
            }
            if (!concerns || !await SeesAsync(item, ct).ConfigureAwait(false)) continue;
            if (item.Kind == RelaisMemoryItem.Correction && item.Target.Length > 0 && !corrected.Add(item.Target)) continue;
            _notes.Add(new(item.Id, item.Kind, item.Text, item.CreatedAt)
            { Match = item.Context.Length > 0 ? "Correction retenue appliquée" : item.Replaces.Length > 0 ? "Dernière version, remplace le conseil antérieur" : alias ? "Vocabulaire local validé" : "" });
            _lines.Add($"{RelaisMemoryRules.Label(item)} retenue le {RelaisMemoryRules.Day(item.CreatedAt)} : {item.Text}");
            Tell(item, $"Mémoire : {(item.Kind == RelaisMemoryItem.Correction ? "correction" : "consigne")} retenue le {RelaisMemoryRules.Day(item.CreatedAt)}, consultable avec la réponse.");
        }
        // Said above the answer too: who reads « aucun ticket » must know that one was left out.
        if (left is not null) _notes.Add(new(left.Id, left.Kind, KeepsFailed ? Behind : LeftOut, left.CreatedAt));
    }

    // « Arriver à », « pouvoir » and the auxiliaries carry a negation that bears on the next word: « n’arrive pas à me connecter », « n’a pas accès ».
    private static readonly HashSet<string> Carriers = new(("a ai as ont avons avez avait avaient etait etaient est sont y peux peut peuvent pouvons pouvez "
        + "arrive arrives arrivent arrivons arrivez arrivait parviens parvient parvenons reussis reussit").Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> Links = new("d de du des l le la les un une a au aux en me m se s nous vous plus toujours".Split(' '), StringComparer.Ordinal);

    /// <summary>What a sentence denies: « le VPN ne se connecte pas, aucun accès » denies the connection and the access.</summary>
    private static (bool Has, HashSet<string> Targets) Polarity(string text)
    {
        var has = false;
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clause in Regex.Split(text, @"[,;.!?\r\n]+|\b(?:mais|puis|sauf)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var words = RelaisMemoryRules.Words(clause);
            void Next(int from)
            {
                for (var j = from + 1; j < Math.Min(words.Length, from + 5); j++)
                {
                    if (Links.Contains(words[j])) continue;
                    if (TicketLibraryResolutionService.RelaisContentWords(words[j]) is [var key, ..]) { targets.Add(key); return; }
                }
            }
            for (var i = 0; i < words.Length; i++)
            {
                var w = words[i];
                // A refused or failed connection is denied as « ne se connecte pas » denies it.
                if (Regex.IsMatch(w, "^(?:refus|echou|echec)", RegexOptions.CultureInvariant))
                {
                    if (words.Any(word => TicketLibraryResolutionService.RelaisCanonical(word) == "connexion")) { has = true; targets.Add("connexion"); }
                    continue;
                }
                if (w == "impossible") { has = true; Next(i); continue; }
                if (w is not ("pas" or "sans" or "jamais" or "aucun" or "aucune" or "non" or "plus")) continue;
                var followedByDe = i + 1 < words.Length && words[i + 1] is "d" or "de" or "du" or "des";
                var ne = w is "pas" or "jamais" or "plus" && !followedByDe
                    ? Array.FindLastIndex(words, i, Math.Min(i + 1, 5), x => x is "ne" or "n") : -1;
                // « En plus » and « plus lent » deny nothing.
                if (w == "plus" && ne < 0 && !followedByDe) continue;
                has = true;
                string[] denied = ne < 0 ? [] : TicketLibraryResolutionService.RelaisContentWords(
                    string.Join(' ', words[(ne + 1)..i].Where(word => !Carriers.Contains(word))));
                if (denied.Length > 0) targets.UnionWith(denied);
                else Next(i);
            }
        }
        return (has, targets);
    }

    // What is denied counts, not the presence of a negation: « mon imprimante ne marche pas » and « je ne sais pas » contradict no context.
    private static bool SameNegativeMarkers(string context, string asked)
    {
        var (left, right) = (Polarity(context), Polarity(asked));
        var said = TicketLibraryResolutionService.RelaisContentWords(context).ToHashSet(StringComparer.Ordinal);
        // The question denies what the context affirms: another incident. « N’imprime pas » denies no printer, whose word it shares.
        if (right.Targets.Except(left.Targets).Any(word => said.Contains(word) && word is not ("imprimer" or "scanner"))) return false;
        return left.Targets.Count == 0 || left.Targets.Overlaps(right.Targets) || right.Has && right.Targets.Count == 0;
    }

    /// <summary>Counts what was served, once the answer is given.</summary>
    internal async Task CountAsync(CancellationToken ct)
    {
        try { await store.UsedAsync(_served.Select(item => item.Id).Distinct(StringComparer.Ordinal).ToList(), ct).ConfigureAwait(false); }
        catch (Exception error) when (Unreadable(error)) { ct.ThrowIfCancellationRequested(); }
    }

    internal static bool Unreadable(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or SqliteException or Win32Exception or CryptographicException or UnauthorizedAccessException or PlatformNotSupportedException;

    private void Tell(RelaisMemoryItem item, string step) { _served.Add(item); _steps.Add(step); }
    private async Task<bool> SeesAsync(RelaisMemoryItem item, CancellationToken ct) => item.Ticket.Length == 0 || Sees is not null && await Sees(item, ct).ConfigureAwait(false);

    // Sentences kept before the search by meaning was installed, or with other weights, get their vectors a few at a time.
    private async Task<List<RelaisMemoryItem>> WithVectorsAsync(List<RelaisMemoryItem> items, CancellationToken ct, RelaisMeaningRun? meaning)
    {
        var missing = items.Where(item => item.Vector is null).OrderByDescending(item => item.CreatedAt).Take(RelaisMemoryThresholds.VectorsAtOnce).ToList();
        if (missing.Count == 0 || Vectors is null) return items;
        try
        {
            if (await RelaisAnswer.VectorsAsync(new() { Vectors = Vectors, Meaning = meaning ?? new() }, missing.Select(item => item.RecallText).ToArray(), ct).ConfigureAwait(false) is not { } made) return items;
            var vectors = missing.Select((item, i) => (item.Id, Vector: made[i])).ToDictionary(x => x.Id, x => x.Vector, StringComparer.Ordinal);
            await store.VectorsAsync(vectors, ct).ConfigureAwait(false);
            return items.Select(item => vectors.TryGetValue(item.Id, out var vector) ? item with { Vector = vector } : item).ToList();
        }
        catch (Exception error) when (RelaisAnswer.Failed(error) || Unreadable(error)) { ct.ThrowIfCancellationRequested(); return items; }
    }
}
