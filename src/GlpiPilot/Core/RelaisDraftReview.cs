using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The final text of the component, read sentence by sentence before it is shown. A sentence that nothing supports is left out when
/// the others stand without it: a second generation costs a minute on a laptop processor. A documented gesture is never cut short: what is
/// wrong in it has to be written again. Nothing is added to the words of the model, except the letter of the only extract that holds them.
/// The number of a list that has a single step goes too, the reason that a limit was not given, a condition that nothing supports, and the step
/// that nothing tells behind a documented one.</summary>
internal static partial class RelaisDraftReview
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;

    /// <summary>Spare: a text that may be shown as it is, though it lacks the gesture. The first attempt is asked to tell it.</summary>
    internal sealed record Outcome(string Text, string Issue, int Dropped = 0, int Marked = 0, string Spare = "");

    // A gesture as a text tells it: its family, whether it is refused or failed, the words of its sentence, and where it is advised what follows it.
    // Before and After are what its own clause says around its Word, At the place of that word: « suppression » belongs to two families.
    private sealed record Gesture(int Family, bool Refused, HashSet<string> Objects, string Target, string Before, string Word, string After, int At);

    private sealed class Unit(string text, bool cell)
    {
        internal readonly bool Cell = cell;
        internal string Text = text, Bare = "", Folded = "", Issue = "";
        internal HashSet<int> Own = [], Marks = [];
        internal bool Dropped, Shortened, Acts, Partly, Held, Tried, Recalled, Limit, Asks, Announces;
        internal bool Wrong => Issue.Length > 0;
    }

    private sealed class Line(string lead, bool ordered, List<Unit> units)
    {
        internal readonly string Lead = lead;
        internal readonly bool Ordered = ordered;
        internal readonly List<Unit> Units = units;
        internal int Block;
        internal bool Item => Lead.Length > 0;
        internal bool Kept => Units.Any(u => !u.Dropped);
    }

    // What the draft may rest on, read once for all its sentences.
    private sealed class Given
    {
        internal readonly RelaisDraftRequest Draft;
        internal readonly HashSet<string> Named, Asked, Topic, Known, Told, Recalled;
        internal readonly Dictionary<int, HashSet<string>> Sources, Repairs;
        internal readonly Dictionary<int, List<Gesture>> Done, Failed;
        internal readonly List<Gesture> Everything, Proposed;
        internal readonly bool Message;
        internal readonly int Reported;

        internal Given(RelaisDraftRequest draft)
        {
            Draft = draft;
            // The numbers of unread tickets are already out of the extracts: what still looks like one there is the name of a folder.
            Named = draft.Evidence.Values.Prepend(draft.Question).SelectMany(RelaisHarnessText.Mentions).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            Asked = Carried(draft.Question);
            Topic = Asked.Where(w => !Neutral.Contains(w) && !Common.Contains(w)).ToHashSet(StringComparer.Ordinal);
            Known = Carried(draft.Known);
            // Where nothing else was found, what was already proposed is part of what the model was given to tell.
            Told = Carried(draft.Known + "\n" + draft.Context + (draft.Mode == RelaisDraftMode.Limits ? "\n" + draft.Proposed : ""));
            Recalled = Carried(draft.Known + "\n" + draft.Proposed);
            Sources = draft.Evidence.ToDictionary(e => e.Key, e => Carried(e.Value));
            // What an extract says of the failure and of its repair, without the sentence that only tells that it works again.
            Repairs = draft.Evidence.ToDictionary(e => e.Key, e => Carried(string.Join('\n', Split.Split(Full(Labelled.Replace(e.Value, ""))).Where(part =>
                DashboardService.Normalize(part) is var told && (!Result.IsMatch(told) || CauseWord.IsMatch(told) || Gestures(part, said: false).Count > 0)))));
            Done = draft.Evidence.ToDictionary(e => e.Key, e => Gestures(e.Value, said: false));
            // « Le réimport a déjà été tenté sans succès » is told by the symptom of the same ticket.
            Failed = draft.Problems.ToDictionary(e => e.Key, e => Gestures(e.Value, said: false).Where(g => g.Refused).ToList());
            var reported = Gestures(draft.Question, said: false);
            Reported = reported.Count;
            Everything = [.. reported, .. Done.Values.SelectMany(g => g)];
            Proposed = Gestures(draft.Proposed, said: false);
            Message = QuotedMessage.IsMatch(draft.Question) || RelaisMessage.Distinctive(draft.Question).Any(t => t.Code
                && t.Text.Count(char.IsDigit) >= 2 && !NoMessage.IsMatch(t.Text.ToLowerInvariant())
                && !Equipment.IsMatch(draft.Question[..Math.Max(0, draft.Question.IndexOf(t.Text, StringComparison.Ordinal))]));
        }
    }

    // ----- What is wrong in the draft -----------------------------------------------------------------------------------------------

    /// <summary>The text that may be shown, or why it has to be written again. The last attempt may state a limit or ask a question that
    /// the first one is asked to replace by the documented gesture.</summary>
    internal static Outcome Review(string raw, RelaisDraftRequest draft, bool strict, bool last = false)
    {
        var plain = Straight(RelaisHarnessText.Plain(raw));
        if (plain.Length < 3) return new("", RelaisHarnessStop.Empty);
        if (plain.Length > 6000) return new("", RelaisHarnessStop.Incomplete);
        var limits = draft.Mode == RelaisDraftMode.Limits;
        var lines = Read(plain, out var laid);
        var units = lines.SelectMany(l => l.Units).ToList();
        if (units.Count == 0) return new("", RelaisHarnessStop.Empty);
        var given = new Given(draft);
        Mark(lines, draft.Positions);
        var exchanged = Exchange(units, given);
        if (exchanged > 0) Share(lines);
        foreach (var unit in units) Examine(unit, given, strict, limits, last);

        // A sentence which begins by « Cela… » says nothing once the one before it is gone, « lequel de ces gestes… » neither, even in the
        // next paragraph.
        var previous = default(Unit);
        var opens = true;
        foreach (var line in lines)
            for (var i = 0; i < line.Units.Count; i++)
            {
                var (before, after) = (previous, line.Units[i]);
                previous = after;
                // « Si cela ne résout rien, vérifiez… » is a lead of its own once everything before it is gone.
                opens &= before is null or { Wrong: true };
                if (opens && before is not null && !after.Wrong && Resuming.Match(after.Text) is { Success: true } resume) Begin(after, resume.Length);
                if (before is not { Wrong: true } || after.Wrong || !Leaning.IsMatch(after.Folded) && !(i > 0 && before.Acts && Following.IsMatch(after.Folded))) continue;
                if (after.Acts && after.Partly) return new("", before.Issue);
                after.Issue = before.Issue;
            }
        var first = units.FirstOrDefault(u => u.Wrong)?.Issue ?? "";
        if (units.FirstOrDefault(u => u.Wrong && !Removable(u)) is { } firm) return new("", firm.Issue);
        foreach (var unit in units) unit.Dropped = unit.Wrong;
        // Where nothing was found, « Le problème a été constaté lors de la dernière maintenance » is told by nothing, and « Quelle est la procédure à
        // suivre ? » gives the person's own question back. « Dans le cas documenté, le test est réussi », copied from the answer that did not help,
        // reads as a success beside « aucune solution vérifiée ».
        if (limits)
            foreach (var unit in units.Where(u => !u.Dropped && !u.Limit && !u.Announces && !u.Recalled))
            {
                if (unit.Asks) unit.Dropped = HandedBack.IsMatch(unit.Folded) && !Attempted.IsMatch(unit.Folded);
                else if (Precedent.IsMatch(unit.Folded) && Result.IsMatch(Precedent.Replace(unit.Folded, " "))) unit.Dropped = true;
                else if (!OfSearch.IsMatch(unit.Folded) && Told(unit.Bare) is { Length: > 0 } words) unit.Dropped = words.Count(given.Told.Contains) * 2 < words.Length;
            }
        // « L'application est accessible (B) » is the result of a gesture that nothing tells: after the gesture of (A), it would prove another one.
        var acting = units.Where(u => !u.Dropped && u.Acts && u.Held).ToList();
        if (acting.Count > 0)
            foreach (var unit in units.Where(u => !u.Dropped && !u.Acts && u.Own.Count > 0 && !u.Limit && !u.Asks && !u.Announces && Result.IsMatch(u.Folded)))
                unit.Dropped = unit.Own.All(p => given.Done.TryGetValue(p, out var done) && done.Any(g => !g.Refused))
                    && !acting.Any(u => u.Marks.Overlaps(unit.Own) || u.Marks.Count == 0 && Holder(u, given, unit.Own.Contains) > 0);
        // « Vérifiez ensuite que le pilote n'est pas obsolète », without a letter beside the documented gesture: it gets the one of the only
        // extract it is made of, or it is an advice that nothing documents. Looking at the result of that same gesture needs none.
        var lettered = 0;
        if (acting.Count > 0 && given.Sources.Count > 0)
            foreach (var unit in units.Where(u => !u.Dropped && !u.Acts && u.Own.Count == 0 && !u.Limit && !u.Asks && !u.Announces && Check.IsMatch(u.Folded)))
            {
                var said = Told(Check.Replace(unit.Folded, " "));
                var known = acting.SelectMany(u => u.Marks).Where(given.Sources.ContainsKey).SelectMany(p => given.Sources[p]).Concat(given.Asked).ToHashSet(StringComparer.Ordinal);
                if (said.Length > 0 && said.All(known.Contains)) continue;
                if (Viewed(unit, given) is > 0 and var position)
                {
                    Letter(unit, position);
                    lettered++;
                }
                else unit.Dropped = true;
            }
        // Beside the documented gesture, a sentence without a letter and without one word of the extracts only tells the question again. « Vérifiez
        // le titre « Coupures VPN » de l'extrait (A) » sends the person to a text that only the model reads.
        if (acting.Count > 0 && given.Sources.Count > 0)
            for (var i = 0; i < units.Count; i++)
            {
                var unit = units[i];
                var sent = ToSource.IsMatch(unit.Folded);
                if (unit.Dropped || unit.Acts || unit.Own.Count > 0 && !sent || unit.Limit || unit.Asks || unit.Announces || Origin.IsMatch(unit.Folded) && !sent
                    || i + 1 < units.Count && !units[i + 1].Dropped && Leaning.IsMatch(units[i + 1].Folded)) continue;
                unit.Dropped = !Told(unit.Bare).Any(w => !given.Asked.Contains(w) && given.Sources.Values.Any(words => words.Contains(w)));
            }
        // The same check or result is told once. « (B) » makes another one of it, and the steps of a procedure may come back.
        var heard = new List<Unit>();
        foreach (var unit in units.Where(u => !u.Dropped && !u.Asks && !u.Announces && !u.Cell))
            if (heard.Any(u => u.Folded == unit.Folded && (unit.Own.Count == 0 || unit.Own.SetEquals(u.Own))) && (!unit.Acts || heard[^1].Folded == unit.Folded)) unit.Dropped = true;
            else heard.Add(unit);
        Orphans(lines);
        var kept = units.Where(u => !u.Dropped).ToList();
        var dropped = units.Count - kept.Count;
        if (kept.Count == 0 || kept.All(u => u.Announces)) return new("", first.Length > 0 ? first : RelaisHarnessStop.Empty, dropped);

        // ----- What has to be there -------------------------------------------------------------------------------------------------
        var marked = lettered;
        var untold = false;
        var topical = kept.SelectMany(u => Told(u.Bare)).Any(given.Topic.Contains);
        if (limits)
        {
            if (!kept.Any(u => u.Limit || u.Asks) || !topical && !last) return new("", RelaisHarnessStop.MissingLimit, dropped);
        }
        else
        {
            if (strict && Fruitless(kept, given)) return new("", RelaisHarnessStop.UntoldGesture, dropped);
            // « Recréez le profil. L'envoi fonctionne de nouveau (A). »: the letter that closes the paragraph is the one of its gesture.
            marked += Complete(kept, given);
            untold = strict && !last && draft.Matched && (Untold(kept, given) || Aside(kept, given) || Halved(kept, given) || Bygone(units, kept));
            marked += Adopt(kept, given);
            if (strict && draft.Positions.Length > 0 && !kept.Any(u => Tells(u, given)))
            {
                var found = Attribute(kept, given);
                marked += found;
                kept.RemoveAll(u => u.Dropped);
                dropped = units.Count - kept.Count;
                // When no extract reports the same incident, saying so and asking what differs is the answer, not a way out of it.
                var honest = (last || !draft.Matched) && (topical && kept.Any(u => !u.Cell && (u.Limit || u.Asks && !draft.Matched))
                    || kept is [{ Asks: true }] && dropped == 0);
                if (found == 0 && !honest) return new("", RelaisHarnessStop.MissingEvidence, dropped);
                untold |= found > 0 && !last && draft.Matched && (Untold(kept, given) || Aside(kept, given) || Halved(kept, given) || Bygone(units, kept));
            }
        }
        // « Après cette resynchronisation de l'heure », once the sentence it points at is gone: « après la resynchronisation de l'heure ».
        for (var i = 1; i < units.Count; i++)
            if (!units[i].Dropped && !units[i].Asks && units[i - 1].Dropped && Pointing.IsMatch(units[i].Text))
                (units[i].Text, units[i].Shortened) = (Pointing.Replace(units[i].Text, Article), true);
        var text = Compose(lines, laid || marked + exchanged > 0 || kept.Any(u => u.Shortened), dropped, plain);
        // The same gate as before the display, on the text as it will be shown.
        var issue = RelaisHarnessText.DraftStop(text, 0);
        if (issue.Length == 0 && RelaisHarnessText.NumberDraft(text, draft.Positions, true) is null) issue = RelaisHarnessStop.Invented;
        return issue.Length > 0 ? new("", issue, dropped) : untold ? new("", RelaisHarnessStop.UntoldGesture, dropped, marked, text) : new(text, "", dropped, marked);
    }

    /// <summary>Whether a draft that is still being written goes round in circles: its last three whole sentences would be left out, or were
    /// already written. What follows would only cost the person's time.</summary>
    internal static bool Astray(string raw, RelaisDraftRequest draft)
    {
        var whole = Whole(raw);
        if (whole.Length < 500 || draft.Evidence.Count == 0) return false;
        var lines = Read(Straight(RelaisHarnessText.Plain(whole)), out _);
        var units = lines.SelectMany(l => l.Units).ToList();
        if (units.Count < 4) return false;
        var given = new Given(draft);
        Mark(lines, draft.Positions);
        foreach (var unit in units) Examine(unit, given, strict: true, limits: draft.Mode == RelaisDraftMode.Limits, last: false);
        var written = new HashSet<string>(StringComparer.Ordinal);
        return units.Select(unit => !written.Add(unit.Folded) || unit.Wrong).ToList().TakeLast(3).All(vain => vain);
    }

    /// <summary>A text that was cut short, up to its last whole sentence.</summary>
    internal static string Whole(string text) => Trailing.Replace(Finished.Match(text).Value, "").TrimEnd();
    private static readonly Regex Finished = new(@"^.*(?:[.!?…][»”"")]*(?:\s*\([A-Z]\))?(?=\s|$)|\n)", Options | RegexOptions.Singleline);
    private static readonly Regex Trailing = new(@"(?:^|\n)\s*(?:\d{1,2}[.)]|[-•])?\s*$", Options);

    // What a source documents is written again rather than cut: a step without its value, or a warning that disappears, is another procedure.
    private static bool Removable(Unit unit) => !(unit.Acts && unit.Partly)
        && !(!unit.Acts && unit.Own.Count > 0 && unit.Issue == RelaisHarnessStop.UnsupportedValue && Condition.IsMatch(unit.Folded));

    /// <summary>The extracts whose gesture a text tells. A cause or a result alone proposes nothing: after « ça n'a pas suffi », that gesture
    /// is still to be told. An extract in which no gesture is recognised counts as soon as it is cited.</summary>
    internal static HashSet<int> ToldPositions(string text, RelaisDraftRequest draft)
    {
        var lines = Read(RelaisHarnessText.Plain(text), out _);
        Mark(lines, draft.Positions);
        var told = new HashSet<int>();
        foreach (var unit in lines.SelectMany(l => l.Units))
        {
            var said = Gestures(unit.Bare, said: true).Where(g => !g.Refused).Select(g => g.Family).ToHashSet();
            var folded = Settled(DashboardService.Normalize(unit.Bare), draft.Evidence.Values);
            // « Vérifiez que l'accès au micro est activé (A) » tells the repair « accès au micro activé »: once it was not enough, it is no other lead.
            if (said.Count == 0 && Ensured.Match(folded) is { Success: true } ensured) said.UnionWith(Kinds(ensured));
            // « Réduisez la MTU à 1350 (A) »: a step whose verb is in no family tells the extract that it cites.
            var step = said.Count == 0 && (Step.IsMatch(folded) && !Referral.IsMatch(folded) || Urging.IsMatch(Bidding(unit)));
            foreach (var position in unit.Marks.Where(draft.Evidence.ContainsKey))
            {
                var done = Gestures(draft.Evidence[position], said: false).Where(g => !g.Refused).ToList();
                if (done.Count == 0 || done.Any(g => said.Contains(g.Family)) || step && unit.Own.Contains(position)) told.Add(position);
            }
        }
        return told;
    }

    // « Vérifiez que l'option n'est pas cochée », when an extract says « option décochée », looks for what the repair leaves, as « n'est pas désactivé »
    // does for « réactivé ». When the extract says the other way round, the sentence keeps its words, and is refused.
    private static string Settled(string folded, IEnumerable<string> extracts) => !Check.IsMatch(folded) ? folded : Unset.Replace(folded, m =>
    {
        var state = (m.Groups["un"].Success ? "" : m.Groups["what"].Value is "activ" or "install" ? "des" : "de") + m.Groups["what"].Value;
        return extracts.Any(extract => States(extract, "(?:re)?" + state + @"\w*")) ? m.Groups["is"].Value + " " + state + m.Groups["end"].Value : m.Value;
    });
    private static readonly Regex Unset = new(@"\bn (?<is>est|sont|soit|soient|reste|restent) (?:pas|plus) (?:(?:bien|deja) )?(?<un>des(?=activ|install)|de(?=coch|bloqu|connect|verrouill|branch))?"
        + @"(?<what>activ|install|coch|bloqu|connect|verrouill|branch)(?<end>e|ee|es|ees)\b", Options);

    private static void Mark(List<Line> lines, IReadOnlyCollection<int> positions)
    {
        foreach (var unit in lines.SelectMany(l => l.Units)) Cite(unit, positions);
        Share(lines);
    }

    private static void Share(List<Line> lines)
    {
        foreach (var block in lines.GroupBy(l => l.Block))
        {
            // « Procédure documentée (A) : » speaks for the steps that follow it, and the letter at the end of a paragraph for its sentences.
            var shared = block.SelectMany(l => l.Units).SelectMany(u => u.Own).ToHashSet();
            foreach (var unit in block.SelectMany(l => l.Units)) unit.Marks = unit.Own.Count > 0 ? unit.Own : shared;
        }
    }

    // A letter after « Une solution existe » tells nothing of the source. « Veuillez vous déconnecter puis vous reconnecter (B) » does, when (B)
    // reports a « déconnexion puis reconnexion ».
    private static bool Tells(Unit unit, Given given) => unit.Own.Count > 0 && (unit.Acts && unit.Held && !unit.Tried && !unit.Recalled
        || !unit.Asks && !unit.Limit && unit.Own.Contains(Stepped(unit, given))
        || Told(unit.Bare).Count(w => !given.Asked.Contains(w) && unit.Own.Any(p => given.Sources.TryGetValue(p, out var words) && words.Contains(w))) >= 2);

    // « Pendant dix minutes », when the extract says « deux minutes » or « 2 min »: a value in letters is checked as the others are.
    private static List<string> Unverified(string text, string known)
    {
        var missing = RelaisHarnessText.Unverified(text, known);
        var counts = Counted.Matches(DashboardService.Normalize(text)).Select(m => m.Groups["count"].Value.Trim()).Where(RelaisHarnessText.Figures.ContainsKey).ToList();
        if (counts.Count == 0) return missing;
        var words = DashboardService.Normalize(known).Split(' ').ToHashSet(StringComparer.Ordinal);
        return [.. missing, .. counts.Where(count => !words.Contains(count) && !words.Contains(RelaisHarnessText.Figures[count]))];
    }
    private static readonly Regex Counted = new(@"\b(?<count>(?:(?:deux|trois|quatre|cinq|six|sept|huit|neuf|dix|douze|quinze|vingt|trente|quarante|cinquante|soixante|cent) )+)"
        + @"(?:secondes?|minutes?|heures?|jours?|semaines?|mois|fois|go|mo|metres?|caracteres?|pages?|copies?)\b", Options);

    private static void Cite(Unit unit, IReadOnlyCollection<int> positions)
    {
        if (RelaisHarnessText.NumberDraft(unit.Text, positions, true) is null) unit.Issue = RelaisHarnessStop.Invented;
        foreach (Match marker in RelaisHarnessText.DraftMarker.Matches(unit.Text))
            foreach (Capture letter in marker.Groups["ref"].Captures)
                if (positions.Contains(letter.Value[0] - 'A' + 1)) unit.Own.Add(letter.Value[0] - 'A' + 1);
        unit.Bare = Bold.Replace(RelaisHarnessText.DraftMarker.Replace(unit.Text, " "), "").Trim();
        unit.Folded = DashboardService.Normalize(unit.Bare);
        unit.Announces = unit.Bare.EndsWith(':');
    }

    // « Ajoutez le compte au groupe d'accès du partage, puis redémarrez l'explorateur »: the extract holds the first gesture, and nothing that was
    // given tells of the one behind it, whatever its object. The sentence ends before it. A documented gesture told of something else is another
    // matter: it has to be written again.
    private static void Unload(Unit unit, Given given)
    {
        if (unit.Bare.TrimEnd('*', ' ', '»').EndsWith('?')) return;
        foreach (Match link in Behind.Matches(unit.Text))
        {
            var head = unit.Text[..link.Index];
            if (head.Split("**").Length % 2 == 0) head = head.Replace("**", "", StringComparison.Ordinal);
            var tail = RelaisHarnessText.DraftMarker.Replace(unit.Text[(link.Index + link.Length)..], " ");
            var added = Gestures(tail, said: true);
            if (added.Any(g => g.Refused || given.Everything.Concat(given.Proposed).Any(known => known.Family == g.Family))) continue;
            if (added.Count > 0 ? !Adverbs.Replace(DashboardService.Normalize(tail), "").StartsWith(added[0].Word, StringComparison.Ordinal)
                : Steps("puis " + tail) is not [var next, ..] || !Odd(next, given.Recalled, given.Draft.Evidence.Values)) continue;
            var rest = new Unit(head + ".", unit.Cell);
            rest.Bare = Bold.Replace(RelaisHarnessText.DraftMarker.Replace(rest.Text, " "), "").Trim();
            var own = RelaisHarnessText.DraftMarker.Matches(head).SelectMany(m => m.Groups["ref"].Captures).Select(c => c.Value[0] - 'A' + 1).ToHashSet();
            var marks = (own.Count > 0 ? own : unit.Marks).Where(given.Done.ContainsKey).ToList();
            rest.Folded = DashboardService.Normalize(rest.Bare);
            if (!Supported(rest, marks.Count > 0 ? marks.SelectMany(p => given.Done[p]).ToList() : given.Everything).Held)
            {
                // « Vérifiez que le micro est bien activé dans les paramètres de confidentialité, puis relancez la réunion »: the repair, told as a check or
                // with a verb of no family, and what was in use is started again.
                if (given.Sources.Count == 0 || !Again.IsMatch(Adverbs.Replace(DashboardService.Normalize(tail), ""))) continue;
                var source = Stepped(rest, given) is > 0 and var step ? step
                    : Check.IsMatch(rest.Folded) && Told(Check.Replace(rest.Folded, " ")).All(w => given.Recalled.Contains(w) || Qualifying.Contains(w) || Machine.Contains(w)) ? Viewed(rest, given) : 0;
                if (source == 0 || marks.Count > 0 && !marks.Contains(source)) continue;
            }
            var carried = own.Count > 0 ? [] : unit.Own.Order().ToList();
            (unit.Text, unit.Shortened) = (rest.Text, true);
            if (own.Count > 0) unit.Own = unit.Marks = own;
            else unit.Own = [];
            foreach (var position in carried) Letter(unit, position);
            unit.Bare = rest.Bare;
            unit.Folded = DashboardService.Normalize(unit.Bare);
            return;
        }
    }
    // « Aucune solution vérifiée n'a été trouvée, car le port a été recréé et le test d'impression a réussi »: the outcome of the documented case, given
    // as the reason why nothing is found. The person has just said the opposite. The sentence ends before it.
    private static void Unexplain(Unit unit)
    {
        if (unit.Bare.TrimEnd('*', ' ', '»').EndsWith('?') || Excuse.Match(unit.Text) is not { Success: true } excuse) return;
        var (head, tail) = (unit.Text[..excuse.Index], DashboardService.Normalize(unit.Text[(excuse.Index + excuse.Length)..]));
        if (!Limit.IsMatch(DashboardService.Normalize(head)) || !Result.IsMatch(tail) || Failed.IsMatch(tail) || Limit.IsMatch(tail) || OfSearch.IsMatch(tail)) return;
        if (head.Split("**").Length % 2 == 0) head = head.Replace("**", "", StringComparison.Ordinal);
        (unit.Text, unit.Shortened) = (head.TrimEnd() + ".", true);
        unit.Bare = Bold.Replace(RelaisHarnessText.DraftMarker.Replace(unit.Text, " "), "").Trim();
        unit.Folded = DashboardService.Normalize(unit.Bare);
    }
    private static readonly Regex Excuse = new(@"[\s,;]+(?:car\b|parce\s+qu(?:e\b|['’])|puisqu(?:e\b|['’])|(?:bien|alors|[ée]tant\s+donn[ée]|du\s+fait)\s+qu(?:e\b|['’]))", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Failed = new(@"\b(?:n|ne) (?:\w+ ){1,3}?(?:pas|plus|jamais)\b|\bsans\b|\btoujours\b|\bpersist\w*|\bechou\w*", Options);

    private static readonly Regex Again = new(@"^(?:relanc|redemarr|rouvr|recharg|rejoign|repren|actualis|raffraich|rafraich)(?:ez|iss?ez)\b", Options);

    // « Résolution dans l'historique · Suivi · »: where an extract comes from says neither what was done nor what it gave.
    private static readonly Regex Labelled = new(@"^(?:[^·.\n]{3,40} · (?:(?:Suivi|Tâche|Solution|Historique) · )?)", Options);
    private static readonly Regex Behind = new(@"(?:\s*,)?\s+(?:(?:et\s+)?(?:puis|ensuite)|et|avant\s+de)(?:\s+|\s*,\s*)(?=\p{L})", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Adverbs = new(@"^(?:(?:ensuite|puis|enfin|aussi|egalement|simplement|d abord) )+", Options);

    private static void Examine(Unit unit, Given given, bool strict, bool limits, bool last)
    {
        var draft = given.Draft;
        if (!limits && !unit.Cell && !unit.Wrong)
        {
            Unload(unit, given);
            Disown(unit, given);
            Relocate(unit, given);
        }
        if (limits && !unit.Cell && !unit.Wrong) Unexplain(unit);
        unit.Folded = Settled(unit.Folded, draft.Evidence.Values);
        var own = unit.Own.Where(given.Sources.ContainsKey).ToList();
        var marks = unit.Marks.Where(given.Sources.ContainsKey).ToList();
        // « Dans le cas documenté, vérifiez que le dossier existe »: a general sheet tells no case, what it asks for stands without that claim. What
        // is left of « Dans le cas documenté, l'envoi fonctionne de nouveau » is an outcome that nobody saw.
        if (draft.Advised && Precedent.IsMatch(unit.Folded))
        {
            if (Claiming.Match(unit.Text) is { Success: true } claim)
            {
                Begin(unit, claim.Length);
                if (!RelaisHarnessText.DraftMarker.IsMatch(unit.Text)) foreach (var position in own) Letter(unit, position);
            }
            if (!Check.IsMatch(unit.Folded) && !Bidden.IsMatch(unit.Folded))
            {
                unit.Issue = RelaisHarnessStop.MissingEvidence;
                return;
            }
        }
        if (own.Count == 0) Shorten(unit, given);
        // « La recherche est partielle » after a search that went to its end is a limit of its own.
        if (own.Count == 0 && !unit.Wrong && !draft.Partial && AboutSearch.IsMatch(unit.Folded) && Unfinished.IsMatch(unit.Text))
        {
            unit.Issue = RelaisHarnessStop.MissingEvidence;
            return;
        }
        IReadOnlyList<Gesture> support = marks.Count > 0 ? marks.SelectMany(p => given.Done[p]).ToList() : given.Everything;
        unit.Limit = Limit.IsMatch(unit.Folded);
        unit.Asks = unit.Bare.TrimEnd('*', ' ', '»').EndsWith('?') || Request.IsMatch(unit.Folded);
        var advises = Advice.IsMatch(unit.Folded);
        (unit.Acts, unit.Partly, unit.Held) = Supported(unit, support);
        // What was already proposed is reminded or asked about, never advised again. Once nothing else was found, telling it is a reminder.
        if (unit.Acts && !unit.Held && given.Proposed.Count > 0 && (unit.Asks || Reminder.IsMatch(unit.Folded) || limits && !advises)
            && Supported(unit, [.. support, .. given.Proposed]).Held) unit.Held = unit.Partly = unit.Recalled = true;

        // « Si cela ne suffit pas, synchronisez l'heure »: the person has just said that it did not. What was already tried is told, not advised again.
        if (limits && unit.Acts && !unit.Asks && Retried.IsMatch(unit.Folded))
        {
            (unit.Acts, unit.Partly, unit.Held, unit.Issue) = (false, false, false, RelaisHarnessStop.MissingEvidence);
            return;
        }
        // « Vérifiez que l'application est bien enregistrée dans le profil local (A) »: the words are those of the extract, which looks for no such thing.
        if (!limits && !unit.Asks && given.Sources.Count > 0 && Existing.Match(unit.Folded) is { Success: true } existing && !given.Asked.Any(w => w.StartsWith(existing.Groups["what"].Value, StringComparison.Ordinal))
            && !(marks.Count > 0 ? marks : given.Sources.Keys.ToList()).Any(p => States(draft.Evidence[p], existing.Groups["what"].Value + @"\w*|ajout\w*|inscri(?:te?s?|re)|inscription(?= d)|enregistr\w*|creations?|cree\w*|(?:re)?install\w*")))
        {
            unit.Issue = RelaisHarnessStop.MissingEvidence;
            return;
        }

        // A value belongs to the extract that is cited with it.
        var held = own.Count > 0 ? draft.Question + "\n" + string.Join('\n', own.Select(p => draft.Evidence[p])) : draft.Known + "\n" + draft.Proposed;
        var unknown = Unverified(unit.Bare, held);
        // The symptom of a ticket may be told, never turned into the setting of a procedure.
        if (unknown.Count > 0 && !unit.Acts && Unverified(unit.Bare, held + "\n" + draft.Context).Count == 0) unknown.Clear();
        if (own.Count > 0 ? RelaisHarnessClaims.Personal(unit.Bare) : RelaisHarnessClaims.Without(unit.Bare, []).Claimed)
        {
            unit.Issue = RelaisHarnessStop.ActionClaim;
            return;
        }
        if (unit.Wrong) return;
        if (RelaisHarnessText.Invented(unit.Bare, given.Named.Contains).Count > 0) { unit.Issue = RelaisHarnessStop.Invented; return; }
        unit.Issue = RelaisHarnessText.DraftStop(unit.Bare.PadRight(3), unknown.Count);
        if (unit.Wrong || !(strict || limits || draft.Positions.Length > 0)) return;
        if (unit.Cell && own.Count == 0) { unit.Issue = RelaisHarnessStop.MissingEvidence; return; }
        // « Le paramètre « Écoute » »: between quotation marks, it is the name of something that the person would look for.
        if (Label.Matches(unit.Bare).Select(label => Told(label.Groups["name"].Value))
            .Any(name => name.Count(w => !given.Told.Contains(w) && !given.Recalled.Contains(w)) is > 0 and var made && made * 2 >= name.Length))
        {
            unit.Issue = RelaisHarnessStop.UnsupportedValue;
            return;
        }
        // « Quelle est la version de Logitech ? », « la variable NAVIA_SERVICE »: a question names only what the person or the extracts named.
        if (unit.Asks && Proper.Matches(unit.Bare).Any(name => !Spoken(draft.Known + "\n" + draft.Context + "\n" + draft.Proposed, name.Value)))
        {
            unit.Issue = RelaisHarnessStop.UnsupportedValue;
            return;
        }

        // « Vous avez activé l'accès au micro »: what a technician did for someone else is told as a gesture to do, not as what the person did.
        // « Vérifiez que la MTU n'est pas fixée à 1350 », when the repair set it to 1350, sends the person the opposite way. Without a letter, any
        // of the extracts may be the one that it turns round.
        if (!limits && !unit.Asks && Deed.Match(unit.Folded) is { Success: true } deed && Kinds(deed) is { Count: > 0 } kinds
                && !given.Everything.Take(given.Reported).Concat(given.Proposed).Any(g => kinds.Contains(g.Family))
            || (advises || Check.IsMatch(unit.Folded)) && Denied.Matches(unit.Folded).Any(denial => Kinds(denial) is { Count: > 0 } denied
                && (marks.Count > 0 ? marks : given.Done.Keys.ToList()).SelectMany(p => given.Done[p])
                    .Any(g => !g.Refused && denied.Contains(g.Family) && Told(unit.Folded).Any(g.Objects.Contains)))
            // « Vérifiez que le vidéoprojecteur n'est pas éteint », when the repair began with « extinction complète ».
            || !limits && Check.IsMatch(unit.Folded) && Denied.Matches(unit.Folded).Any(denial => Shut.FirstOrDefault(s => denial.Groups["what"].Value.StartsWith(s.State, StringComparison.Ordinal)).Noun is { } noun
                && (marks.Count > 0 ? marks : given.Sources.Keys.ToList()).Any(p => States(draft.Evidence[p], noun))))
        {
            unit.Acts = unit.Partly = false;
            unit.Issue = RelaisHarnessStop.MissingEvidence;
            return;
        }

        // « Fermez le port 9100 (A) », when (A) says « ouverture du port 9100 ». « Fermez la session puis rouvrez-la » tells that it was opened again.
        var extracts = (marks.Count > 0 ? marks : given.Done.Keys.ToList()).Select(p => draft.Evidence[p]).ToList();
        var steps = limits || unit.Asks || unit.Limit ? [] : Steps(unit.Bare);
        if (steps.Any(step => Contrary.Any(c => Regex.IsMatch(step.Verb, "^(?:" + c.Verb + ")", Options) && extracts.Any(extract => States(extract, c.Nouns)))
                && !steps.Any(told => extracts.Any(extract => Reported(told.Verb, extract)))))
        {
            unit.Issue = RelaisHarnessStop.UnsupportedValue;
            return;
        }

        // « Retirez l'autorisation du softphone (A) », when (A) says « autorisation du softphone »: no extract reports that verb. « Ouvrez les paramètres »
        // only leads to what is done there.
        if (extracts.Count > 0 && !(unit.Acts && unit.Held) && steps.Any(step => !Leading.IsMatch(step.Verb)) && !steps.Any(step => extracts.Any(extract => Reported(step.Verb, extract))))
        {
            unit.Acts = unit.Partly = false;
            unit.Issue = own.Count > 0 ? RelaisHarnessStop.UnsupportedValue : RelaisHarnessStop.MissingEvidence;
            return;
        }

        // The object of a gesture counts as much as its verb: « redémarrez le poste » is not what « redémarrage du service » says.
        var near = marks.Count > 0 ? given.Asked.Concat(marks.SelectMany(p => given.Sources[p])).ToHashSet(StringComparer.Ordinal) : given.Known;
        if (unit.Acts && unit.Held && !unit.Recalled && Objects(unit.Folded) is { Length: > 0 } objects
            && (objects.Count(near.Contains) * 3 < objects.Length
                || given.Sources.Count > 0 && !objects.Any(w => given.Sources.Any(s => (marks.Count == 0 || marks.Contains(s.Key)) && s.Value.Contains(w)))))
            unit.Held = unit.Partly = false;
        // « Supprimez le fichier hosts » is not what « suppression du profil, réimport du fichier de configuration » says. A documented gesture told in
        // the same sentence has to be written again, never left out with the other.
        if (unit.Acts && unit.Held && !unit.Recalled && Gestures(unit.Bare, said: true, advice: unit.Limit) is var told
            && told.Count(g => Strange(g.Target, near)) is > 0 and var strange)
        {
            unit.Held = false;
            unit.Partly = strange < told.Count;
        }
        // « Redémarrez le service, puis éjectez le toner (A) »: no family knows « éjecter », and (A) speaks of no toner. « Éteignez le service, puis
        // réimportez le fichier (A) »: (A) speaks of the service, and only started it again.
        if (extracts.Count > 0 && steps.Any(step => Odd(step, near, extracts)))
        {
            unit.Partly = unit.Acts && unit.Held;
            unit.Issue = own.Count > 0 ? RelaisHarnessStop.UnsupportedValue : RelaisHarnessStop.MissingEvidence;
            return;
        }
        if (limits && advises && !unit.Recalled)
        {
            unit.Partly = false;
            unit.Issue = RelaisHarnessStop.MissingEvidence;
            return;
        }
        // « Quelle est la version du firmware installé ? » asks for a version: it installs nothing. « … après avoir désinstallé le client » would.
        if (unit.Acts && !unit.Held && unit.Asks && !advises && Which.IsMatch(unit.Folded) && !Supposed.IsMatch(unit.Folded)) unit.Acts = unit.Partly = false;
        // « Avez-vous vérifié si le certificat n'est pas expiré ? » gives a lead that no source documents. What the person saw may be asked.
        if (limits && unit.Asks && !unit.Recalled && Already.IsMatch(unit.Folded))
        {
            var verified = Told(Already.Replace(unit.Folded, " "));
            if (verified.Length > 0 && verified.Count(w => !given.Told.Contains(w)) * 2 >= verified.Length)
            {
                unit.Issue = RelaisHarnessStop.MissingEvidence;
                return;
            }
        }
        if (unit.Acts && !unit.Held && own.Count > 0 && !advises
            && Supported(unit, [.. support, .. own.SelectMany(p => given.Failed.GetValueOrDefault(p) ?? [])]).Held) unit.Held = unit.Tried = true;
        if (unit.Acts && !unit.Held)
        {
            unit.Issue = own.Count > 0 ? RelaisHarnessStop.UnsupportedValue : RelaisHarnessStop.MissingEvidence;
            return;
        }
        if (unit.Acts && unit.Held && !unit.Limit && !unit.Asks && Misplaced(unit, given, marks, last))
        {
            unit.Issue = RelaisHarnessStop.MisplacedCause;
            if (last) unit.Acts = unit.Partly = false;
            return;
        }
        // What is already given is not asked again.
        if (unit.Asks && (!last && !unit.Limit && given.Message && AsksMessage.IsMatch(unit.Folded) && !Afterwards.IsMatch(unit.Folded) || advises && !unit.Held))
        {
            unit.Issue = RelaisHarnessStop.ExpectedQuestion;
            return;
        }
        if (unit.Limit || unit.Asks || unit.Announces) return;

        // « Le résultat est que rien ne sort », « cela signifie que l'accès est bon »: beside a documented repair, without any source.
        if (!limits && own.Count == 0 && !unit.Acts && (Undone.IsMatch(unit.Folded) || Supposing.IsMatch(unit.Folded)))
        {
            unit.Issue = RelaisHarnessStop.MissingEvidence;
            return;
        }
        // A cause, a check or a conclusion of its own is made of the words of the question and of the extracts, or it is an addition.
        var checks = !unit.Acts && Check.IsMatch(unit.Folded);
        var said = unit.Held ? Objects(unit.Folded) : Told(checks ? Check.Replace(unit.Folded, " ") : unit.Bare);
        // The letter at the end of the paragraph vouches for the gesture that its extract holds.
        var cited = own.Count > 0 || unit.Acts && unit.Held && marks.Count > 0;
        var pool = unit.Recalled ? given.Recalled : cited ? near : given.Told;
        var more = unit.Tried ? own.SelectMany(p => Words(draft.Problems.GetValueOrDefault(p) ?? "")).ToHashSet(StringComparer.Ordinal) : [];
        // « Vous déconnecter puis vous reconnecter au client », when the extract says « déconnexion puis reconnexion du client »: the verbs are told too.
        foreach (var stem in Verbs(Bidding(unit)).Where(verb => extracts.Any(extract => Reported(verb, extract))).Select(verb => Conjugated.Replace(verb, "")))
            more.UnionWith(said.Where(word => word.StartsWith(stem, StringComparison.Ordinal)));
        if (checks && (own.Count > 0 || !limits))
        {
            // « Vérifiez que l'heure est synchronisée » speaks of « resynchronisation de l'heure »: the gesture is covered by its family, what is
            // looked at by a word of the extract.
            var done = (own.Count > 0 ? own : given.Done.Keys.ToList()).SelectMany(p => given.Done[p]).Where(g => !g.Refused).Select(g => g.Family).Distinct()
                .SelectMany(i => Families[i].Held.Matches(unit.Folded).Select(m => m.Value)).SelectMany(word => Told(word)).ToHashSet(StringComparer.Ordinal);
            var looked = said.Where(w => !done.Contains(w)).ToList();
            // The words of the question alone do not make a letter true, unless the check is only about what the person described.
            if (own.Count > 0 && looked.Count > 0 && !looked.Any(w => own.Any(p => given.Sources[p].Contains(w))) && looked.Count(given.Asked.Contains) * 5 < looked.Count * 3)
            {
                unit.Issue = RelaisHarnessStop.MissingEvidence;
                return;
            }
            more.UnionWith(done);
        }
        bool Foreign(string[] words)
        {
            // « Pour rétablir l'accès à l'application, recréez le profil local sur le poste concerné »: what the person wants back, and the name of the
            // machine, add nothing to the gesture that the extract holds.
            if (unit.Acts && unit.Held) words = words.Where(w => pool.Contains(w) || more.Contains(w) || !Wished.Contains(w) && !Machine.Contains(w)).ToArray();
            var covered = words.Count(w => pool.Contains(w) || more.Contains(w));
            // « Renommez le profil local sur l'ordinateur concerné » only adds the name of the machine.
            if (unit.Held && covered >= 2 && words.All(w => pool.Contains(w) || more.Contains(w) || Machine.Contains(w))) return false;
            return cited ? words.Length >= 3 && covered * 5 < words.Length * 2 : (words.Length >= 3 || checks) && covered * 5 < words.Length * 3;
        }
        var foreign = Foreign(said);
        var symptom = marks.SelectMany(p => Words(draft.Problems.GetValueOrDefault(p) ?? "")).ToHashSet(StringComparer.Ordinal);
        if (unit.Acts && unit.Held && !unit.Recalled && Unopen(unit, support, pool, symptom, foreign, Foreign) || !foreign) return;
        unit.Issue = RelaisHarnessStop.MissingEvidence;
    }

    private static readonly Regex Label = new(@"[«“""]\s*(?<name>[^«»“”""\n]{2,80}?)\s*[»”""]", Options);
    private static List<int> Kinds(Match told) => Enumerable.Range(0, Families.Length).Where(i => Families[i].Held.IsMatch(told.Groups["what"].Value)).ToList();
    private static readonly Regex Deed = new(@"^(?:(?:donc|ainsi|puisque|comme) )?vous (?:avez|aviez) (?:(?:bien|deja|donc|aussi|ensuite|correctement) )*(?<what>\w+)", Options);
    private static readonly (string State, string Noun)[] Shut = [("etei", "extinction"), ("arret", "arret"), ("ferm", "fermeture"), ("deconnect", "deconnexion"), ("debranch", "debranchement")];
    private static readonly Regex Denied = new(@"\bne? (?:est|sont|soit|soient|etait|etaient|a ete|ont ete|reste|restent) (?:pas|plus) (?<what>\w+(?: \w+)?)", Options);

    // « Lorsque le problème est signalé en amont du support, remplacez le câble vidéo »: the extract holds the gesture and gives no such
    // condition. The sentence then begins at the gesture. Where the sentence stands as a whole, only a condition made of unknown words goes.
    // « Si le client redemande le mot de passe en boucle, … (B) » is the symptom of the ticket that is cited: it tells two gestures apart and stays.
    private static bool Unopen(Unit unit, IReadOnlyList<Gesture> support, HashSet<string> pool, HashSet<string> symptom, bool refused, Func<string[], bool> foreign)
    {
        var opening = Opening.Match(unit.Text);
        if (!opening.Success || RelaisHarnessText.DraftMarker.IsMatch(opening.Value) || Gestures(opening.Value, said: true).Count > 0) return false;
        var condition = Told(opening.Value);
        int known = condition.Count(pool.Contains), shown = condition.Count(w => pool.Contains(w) || symptom.Contains(w));
        var told = shown * 5 >= condition.Length * 3;
        if (condition.Length == 0 || (refused ? known * 5 >= condition.Length * 3 : told || known > 0 || condition.Length < 3)) return false;
        var rest = new Unit(unit.Text, unit.Cell);
        Begin(rest, opening.Length);
        if (!Supported(rest, support).Held || foreign(Objects(rest.Folded))) return false;
        if (told) return true;
        (unit.Text, unit.Bare, unit.Folded, unit.Shortened) = (rest.Text, rest.Bare, rest.Folded, true);
        return true;
    }

    // « Dans les paramètres de confidentialité de votre navigateur (A) »: the extract names the settings, nothing names a browser. The person would
    // look for them in the wrong place.
    private static void Disown(Unit unit, Given given)
    {
        var text = Lent.Replace(unit.Text, m => m.Groups["owner"].Value.Any(char.IsUpper) || Told(m.Groups["kind"].Value).Any(given.Told.Contains) || Told(m.Groups["place"].Value) is not { Length: > 0 } place || !place.All(given.Told.Contains)
            ? m.Value : m.Groups["lead"].Value);
        if (text == unit.Text) return;
        unit.Text = text;
        unit.Bare = Bold.Replace(RelaisHarnessText.DraftMarker.Replace(text, " "), "").Trim();
        unit.Folded = DashboardService.Normalize(unit.Bare);
        unit.Shortened = true;
    }
    // « Choisissez le casque comme périphérique d'entrée dans les paramètres de confidentialité (B) », when only (A) speaks of these settings: the
    // place comes from another extract, and the gesture of (B) is told without it.
    private static void Relocate(Unit unit, Given given)
    {
        var own = unit.Own.Where(given.Sources.ContainsKey).ToList();
        if (own.Count == 0) return;
        var text = Placed.Replace(unit.Text, m => Told(m.Groups["place"].Value) is { Length: > 0 } place
            && !place.All(w => given.Asked.Contains(w) || own.Any(p => given.Sources[p].Contains(w)))
            && given.Sources.Any(source => !own.Contains(source.Key) && place.All(source.Value.Contains)) ? "" : m.Value);
        if (text == unit.Text) return;
        unit.Text = text;
        unit.Bare = Bold.Replace(RelaisHarnessText.DraftMarker.Replace(text, " "), "").Trim();
        unit.Folded = DashboardService.Normalize(unit.Bare);
        unit.Shortened = true;
    }
    private static readonly Regex Placed = new(@",?[ \t]+(?:dans|via|depuis)[ \t]+(?:les|le|la|l['’])[ \t]*(?<place>(?:param[eè]tres?|r[eé]glages?|options?|menu|onglet|panneau|console|section|fen[eê]tre)(?:[ \t]+(?:de|du|des|d['’])[ \t]*\w+(?:-\w+)*){0,2})(?=[ \t]*(?:\([A-Z]\)|[.,;:!?]|$))", Options);
    private static readonly Regex Lent = new(@"(?<lead>\b(?:[Dd]ans|[Dd]epuis|[Vv]ia)[ \t]+(?:les|le|la|vos|votre)[ \t]+(?<place>\w+(?:[ \t]+(?:(?:de|du|des)[ \t]+)?\w+){0,2}?))[ \t]+(?:(?:de|du|des)[ \t]+(?:(?:votre|vos|la|le|les)[ \t]+)?|de[ \t]+l['’][ \t]*)"
        + @"(?<owner>(?<kind>navigateur|application|plateforme|logiciel|outil|programme|t[ée]l[ée]phone|casque|site|portail)s?\b(?:[ \t]+(?!(?:et|puis|avant|apr[èe]s|pour|afin|si|en|car)\b)[^\s.,;:!?()\[\]]+){0,9})", Options);

    private static void Begin(Unit unit, int at)
    {
        unit.Text = char.ToUpper(unit.Text[at], CultureInfo.InvariantCulture) + unit.Text[(at + 1)..];
        unit.Bare = Bold.Replace(RelaisHarnessText.DraftMarker.Replace(unit.Text, " "), "").Trim();
        unit.Folded = DashboardService.Normalize(unit.Bare);
        unit.Shortened = true;
    }

    // « Dans le cas documenté, la remise en service est confirmée par un test (A). », once the sentence that told the gesture is gone: what a repair
    // gave is no answer without the repair, not even at the last attempt.
    private static bool Fruitless(List<Unit> kept, Given given) =>
        kept.Any(u => u.Own.Any(p => given.Done.TryGetValue(p, out var done) && (done.Any(g => !g.Refused)
            || given.Repairs[p].Any(w => !Neutral.Contains(w) && !Qualifying.Contains(w) && !given.Asked.Contains(w)))))
        && kept.All(u => u.Announces || !u.Limit && !u.Asks && (OfItself(u) ? Result.IsMatch(u.Folded)
            : !(u.Acts && u.Held) && (Check.IsMatch(u.Folded) ? Idle(u, given)
                : Result.IsMatch(u.Folded) && !CauseWord.IsMatch(u.Folded) && !(Bidding(u) is var bid && (Step.IsMatch(bid) || Urging.IsMatch(bid))) && !Through(u, given))));

    // « Orchis recrée le profil et s'ouvre normalement »: what the application did by itself, once its folder was renamed.
    private static readonly Regex Itself = new(@"^(?:\w+ ){1,4}?(?:recree|regenere|reconstruit|reinstalle|reimporte|resynchronise|synchronise|redemarre|relance) (?:le|la|les|l|un|une|son|sa|ses)\b", Options);
    private static bool OfItself(Unit unit) => Itself.IsMatch(Bidding(unit)) && Gestures(unit.Bare, said: true).Count == 1;

    // « L'image est revenue après l'extinction du vidéoprojecteur, puis sa remise sous tension (A) »: the result comes with the repair, in the words
    // of its extract. « Après deux minutes », « après l'intervention » tell none; nor does « après cette prolongation », which points at a sentence that is gone.
    private static bool Through(Unit unit, Given given) => Since.Match(unit.Folded) is { Success: true } since && since.Groups["deed"].Value is var deed
        && Told(deed).Length > 0 && !RelaisHarnessText.Figures.ContainsKey(deed)
        && unit.Own.Where(given.Sources.ContainsKey).Any(p => Reported(deed, given.Draft.Evidence[p])
            && !Strange(since.Groups["what"].Value, given.Asked.Concat(given.Sources[p]).ToHashSet(StringComparer.Ordinal)));
    private static readonly Regex Since = new(@"\b(?:apres|grace a|suite a) (?:(?:avoir|l|la|le|les|une?|son|sa) )*(?!cet(?:te)?\b|ce(?:s|la)?\b)(?<deed>\w{4,})(?<what>.*)$", Options);

    // « Vérifiez la connexion VPN en cas de coupure (A) », when (A) updated a driver: what is looked at is what the person complains of, or what the
    // repair gave back. It says nothing of the repair.
    private static bool Idle(Unit unit, Given given)
    {
        if (given.Draft.Advised) return false;
        var looked = Told(Check.Replace(unit.Folded, " ")).Where(w => !given.Asked.Contains(w)).ToList();
        var marks = unit.Marks.Where(given.Repairs.ContainsKey).ToList();
        return !(marks.Count > 0 ? marks : given.Repairs.Keys.ToList()).Any(p => looked.Any(given.Repairs[p].Contains));
    }

    // « La recherche reste partielle car nous ne disposons pas des journaux »: what follows « partielle », or the reason of a limit, is what was
    // given with the question, or the sentence ends before it. The limit itself stays true.
    private static void Shorten(Unit unit, Given given)
    {
        var search = AboutSearch.IsMatch(unit.Folded);
        // « La recherche partielle a montré que… » is a sentence of its own: only « la recherche est partielle » may end there.
        var state = search ? Remains.Match(unit.Text) : Match.Empty;
        var end = state.Success ? state.Index + state.Length : -1;
        if (end < 0)
        {
            var limit = Limit.IsMatch(unit.Folded);
            var reason = search || limit ? Reason.Match(unit.Text) : Match.Empty;
            end = reason.Success ? reason.Index : limit ? Elsewhere(unit, given) : -1;
            if (end < 0 || Words(unit.Text[..end]).Count < 2) return;
        }
        var why = Told(Reason.Replace(" " + unit.Text[end..], " "));
        if (why.Length == 0 || why.Count(given.Told.Contains) * 5 >= why.Length * 3) return;
        var kept = unit.Text[..end].TrimEnd();
        unit.Text = (Bold.Matches(kept).Count % 2 == 0 ? kept : Bold.Replace(kept, "")) + ".";
        unit.Shortened = true;
        unit.Bare = Bold.Replace(unit.Text, "").Trim();
        unit.Folded = DashboardService.Normalize(unit.Bare);
        unit.Announces = false;
    }

    // « Aucune solution n'a été trouvée pour Navia sur le système de gestion des utilisateurs »: where nothing was found, a place that nobody named
    // is left out, as long as what comes before it is still the limit of this question.
    private static int Elsewhere(Unit unit, Given given)
    {
        if (given.Draft.Mode != RelaisDraftMode.Limits || unit.Text.TrimEnd('*', ' ', '»').EndsWith('?')) return -1;
        foreach (Match place in Place.Matches(unit.Text))
        {
            var (head, tail) = (unit.Text[..place.Index], Told(unit.Text[place.Index..]));
            if (tail.Length >= 2 && !tail.Any(w => given.Told.Contains(w) || Qualifying.Contains(w))
                && Limit.IsMatch(DashboardService.Normalize(head)) && Told(head).Any(given.Told.Contains)) return place.Index;
        }
        return -1;
    }

    // « La cause est que le service doit être redémarré », « la cause identifiée est une modification des noms »: the repair told as what broke.
    // « La cause est le service arrêté : redémarrez-le » tells both. Only an extract that calls the gesture a cause supports the first ones.
    // The last attempt may still tell the repair as a cause, never as what broke.
    private static bool Misplaced(Unit unit, Given given, List<int> marks, bool last)
    {
        var heads = new HashSet<int>();
        void Head(Match claim)
        {
            if (!claim.Success || heads.Count > 0) return;
            var what = claim.Groups["what"].Value;
            var owed = Owed.IsMatch(what);
            // « Synchronisez l'heure, car une horloge en retard peut provoquer l'erreur » tells the gesture as one.
            for (var i = 0; i < Families.Length; i++)
                if (Families[i].Said.Match(what) is { Success: true } said && (said.Index == 0 || owed) && !said.Value.EndsWith("ez", StringComparison.Ordinal)) heads.Add(i);
        }
        if (!last)
        {
            Head(CauseIs.Match(unit.Folded));
            Head(IsCause.Match(unit.Folded));
        }
        Head(Broke.Match(unit.Folded));
        return heads.Count > 0 && !given.Draft.Evidence.Where(e => marks.Count == 0 || marks.Contains(e.Key)).SelectMany(e => Split.Split(e.Value))
            .Select(part => DashboardService.Normalize(part)).Any(sentence => (CauseWord.IsMatch(sentence) || Harm.IsMatch(sentence)) && heads.Any(i => Families[i].Held.IsMatch(sentence)));
    }

    // ----- The letter that the model forgot, or wrote for another -------------------------------------------------------------------

    // « Vérifiez l'horloge (A). Sinon, supprimez le profil (B). », when (A) holds the profile and (B) the clock: each sentence gets the letter
    // of the only extract that holds it, when the one it carries holds next to nothing of it. The values and the gestures must be there too.
    private static int Exchange(List<Unit> units, Given given)
    {
        if (given.Sources.Count < 2) return 0;
        var count = 0;
        foreach (var unit in units.Where(u => !u.Cell && !u.Announces && !u.Wrong && u.Own.Count == 1))
        {
            var written = unit.Own.First();
            if (!given.Sources.TryGetValue(written, out var carried)) continue;
            var said = Told(unit.Bare).Where(w => !given.Asked.Contains(w)).ToHashSet(StringComparer.Ordinal);
            var ranked = given.Sources.Where(s => s.Key != written).Select(s => (Position: s.Key, Shared: said.Count(s.Value.Contains)))
                .OrderByDescending(s => s.Shared).ThenBy(s => s.Position).ToList();
            var (position, shared) = ranked[0];
            if (said.Count < 3 || shared * 5 < said.Count * 3 || said.Count(carried.Contains) * 5 > said.Count
                || ranked.Count > 1 && (shared - ranked[1].Shared) * 4 < said.Count
                || Unverified(unit.Bare, given.Draft.Question + "\n" + given.Draft.Evidence[position]).Count > 0) continue;
            var held = Supported(unit, given.Done[position]);
            if (held.Acts && (!held.Held || Supported(unit, given.Done[written]).Held)) continue;
            var markers = RelaisHarnessText.DraftMarker.Matches(unit.Text).SelectMany(m => m.Groups["ref"].Captures).ToList();
            if (markers.Count != 1) continue;
            unit.Text = unit.Text[..markers[0].Index] + (char)('A' + position - 1) + unit.Text[(markers[0].Index + 1)..];
            unit.Own = [position];
            count++;
        }
        return count;
    }

    // Every gesture must find its source, or none is given one. « Vérifiez que le dossier existe »: a general sheet is made of checks, and each
    // that is made of the words of one extract gets its letter.
    private static int Attribute(List<Unit> kept, Given given)
    {
        if (given.Sources.Count == 0) return 0;
        var acting = kept.Where(u => u.Acts && !u.Limit && !u.Recalled).ToList();
        if (acting.Count == 0)
        {
            var viewed = kept.Where(u => !u.Limit && !u.Asks && !u.Announces)
                .Select(u => (Unit: u, Position: Stepped(u, given) is > 0 and var step ? step : Check.IsMatch(u.Folded) && !Idle(u, given) ? Viewed(u, given) : 0))
                .Where(v => v.Position > 0 && !v.Unit.Own.Contains(v.Position)).ToList();
            foreach (var (unit, position) in viewed) Letter(unit, position);
            return viewed.Count;
        }
        if (acting.All(OfItself)) return 0;
        var found = acting.Select(u => (Unit: u, Position: Holder(u, given, _ => true))).ToList();
        var told = found.Select(f => f.Position).Where(p => p > 0).ToHashSet();
        found = found.Select(f => f.Position > 0 ? f : (Unit: f.Unit, Position: Repeated(f.Unit, given, told))).ToList();
        // « Rebranchez le câble de l'imprimante. Dans le cas documenté, le rebranchement a rétabli le service »: the gesture has its source, and what is
        // told around the documented case has none. That sentence goes alone.
        if (told.Count > 0)
            foreach (var (unit, _) in found.Where(f => f.Position == 0 && !f.Unit.Asks && Precedent.IsMatch(f.Unit.Folded) && !Urging.IsMatch(Bidding(f.Unit, given))))
                unit.Dropped = kept.IndexOf(unit) is var at && (at + 1 == kept.Count || !Leaning.IsMatch(kept[at + 1].Folded));
        found.RemoveAll(f => f.Unit.Dropped);
        if (found.Any(f => f.Position == 0)) return 0;
        // The help that is offered for a gesture needs no letter: that gesture has it.
        foreach (var (unit, position) in found.Where(f => !(f.Unit.Asks && told.Contains(f.Position) && Help.IsMatch(f.Unit.Folded)))) Letter(unit, position);
        return found.Count;
    }

    // Beside cited sentences, a gesture of another paragraph gets the letter of its extract too, and first of those already cited. Without it,
    // the person would look for the gesture of (A) in (B).
    private static int Adopt(List<Unit> kept, Given given)
    {
        var cited = kept.SelectMany(u => u.Own).ToHashSet();
        if (cited.Count == 0) return 0;
        var count = 0;
        foreach (var unit in kept.Where(u => (u.Acts ? u.Held : Source(u) > 0) && !u.Recalled && !u.Limit && !u.Asks && u.Marks.Count == 0 && u.Own.Count == 0).ToList())
        {
            var position = !unit.Acts ? Source(unit) : Holder(unit, given, cited.Contains) is > 0 and var near ? near : Holder(unit, given, _ => true);
            if (position == 0) continue;
            Letter(unit, position);
            count++;
        }
        return count;

        // « Vérifiez que le micro est bien activé. Dans le cas documenté, l'accès au micro a été réactivé (A). »: the repair, told as a check.
        int Source(Unit unit) => Stepped(unit, given) is > 0 and var step ? step
            : Check.IsMatch(unit.Folded) && Viewed(unit, given) is > 0 and var seen && cited.Contains(seen) && given.Done.TryGetValue(seen, out var done)
                && done.Any(g => !g.Refused && Families[g.Family].Held.IsMatch(unit.Folded)) ? seen : 0;
    }

    // The only extract that holds most of what a sentence looks at, or 0. Two extracts that hold the very same words of it are one source, as for a gesture.
    private static int Viewed(Unit unit, Given given)
    {
        var said = Told(Check.Replace(Bidding(unit) is var looked && Check.IsMatch(looked) ? looked : unit.Folded, " "));
        var ranked = given.Sources.Select(s => (Position: s.Key, Shared: said.Where(s.Value.Contains).ToHashSet(StringComparer.Ordinal)))
            .OrderByDescending(s => s.Shared.Count).ThenBy(s => s.Position).ToList();
        var shared = ranked[0].Shared;
        // A sheet is made of checks: as for a gesture, « le dossier partagé » of the question takes nothing from one that it holds.
        var weighed = given.Draft.Advised && shared.Any(w => !given.Asked.Contains(w)) ? said.Count(w => shared.Contains(w) || !given.Asked.Contains(w) && !Qualifying.Contains(w)) : said.Length;
        return shared.Count >= 2 && shared.Count * 5 >= weighed * 3 && ranked.Skip(1).All(s => (shared.Count - s.Shared.Count) * 4 >= weighed || s.Shared.SetEquals(shared))
            && Unverified(unit.Bare, given.Draft.Question + "\n" + given.Draft.Evidence[ranked[0].Position]).Count == 0 ? ranked[0].Position : 0;
    }

    // « Autorisez le softphone dans le pare-feu du poste »: a verb of no family. Its source is the extract that tells the same word, « autorisation »,
    // with the values and every other word that the question does not give. Each verb of the sentence has to be there.
    private static int Stepped(Unit unit, Given given)
    {
        var bid = unit.Acts ? "" : Bidding(unit, given);
        if (!Urging.IsMatch(bid)) return 0;
        // « Coupez-le et attendez deux minutes avant de le remettre sous tension »: waiting is no step, and its duration is checked with the values.
        var verbs = Verbs(bid);
        if (verbs.All(Waiting.Contains)) return 0;
        // « Le navigateur Edge » is Edge: the kind of a thing whose name is known adds nothing to it.
        var kinds = Kind.Matches(unit.Bare).Where(m => Told(m.Groups["name"].Value) is { Length: > 0 } name && name.All(w => given.Asked.Contains(w) || given.Sources.Values.Any(source => source.Contains(w))))
            .SelectMany(m => Told(m.Groups["kind"].Value)).ToHashSet(StringComparer.Ordinal);
        var said = Told(Bid(bid)).Where(w => !verbs.Any(v => Root(v) == w) && !kinds.Contains(w) && w is not ("avant" or "apres")).ToList();
        var ranked = given.Draft.Evidence.Where(e => verbs.All(v => Check.IsMatch(v) || Waiting.Contains(v) || Reported(v, e.Value))
                && Unverified(unit.Bare, given.Draft.Question + "\n" + e.Value).Count == 0)
            .Select(e => (Position: e.Key, Shared: said.Where(given.Sources[e.Key].Contains).ToHashSet(StringComparer.Ordinal)))
            .OrderByDescending(s => s.Shared.Count).ThenBy(s => s.Position).ToList();
        if (ranked.Count == 0) return 0;
        var shared = ranked[0].Shared;
        if (shared.Count == 0 || said.Any(w => !shared.Contains(w) && !given.Asked.Contains(w) && !Qualifying.Contains(w))) return 0;
        return ranked.Skip(1).Any(s => (shared.Count - s.Shared.Count) * 4 < shared.Count && !s.Shared.SetEquals(shared)) ? 0 : ranked[0].Position;
    }

    private static readonly Regex Kind = new(@"\b(?<kind>navigateur|logiciel|application|portail|site|outil|plateforme)\s+(?<name>[A-ZÉÈÊÀÂÎÔÛÇ]\w*)", Options);

    // « Ouverture du port » tells « ouvrez »: the same beginning, or one of the nouns that change it. « Sans effet » and « ne pas » tell the contrary.
    private static bool Reported(string verb, string extract, bool irregular = true)
    {
        var stem = Conjugated.Replace(verb, "");
        // « Démarrez le service » is told by « redémarrage du service », « redéfinissez » by « définition ».
        var root = stem.Length > 7 && stem.StartsWith("re", StringComparison.Ordinal) ? stem[2..] : stem;
        // « Raccourci du bureau » does not tell to shorten anything.
        // « Coupures du VPN » is what failed.
        var head = root.StartsWith("raccourc", StringComparison.Ordinal) ? "raccourciss" : root == "coup" ? "coupe" : root[..Math.Min(root.Length, Math.Max(5, (root.Length * 3 + 4) / 5))];
        return States(extract, "(?:re)?" + Regex.Escape(head) + @"\w*" + string.Concat(Irregular.Where(i => irregular && stem.StartsWith(i.Verb, StringComparison.Ordinal)).Select(i => "|" + i.Nouns))
            + string.Concat(DashboardService.Normalize(extract).Split(' ').Where(word => Mistyped(stem, word)).Distinct().Select(word => "|" + word)));
    }

    // « Réynchronisez l'heure », « renoomez le dossier »: one letter that the model mistyped, in a word that the extract says.
    private static bool Mistyped(string stem, string word)
    {
        if (stem.Length < 6 || word.Length < stem.Length - 1) return false;
        var at = 0;
        while (at < stem.Length && at < word.Length && stem[at] == word[at]) at++;
        return at > 0 && at < stem.Length && (word[at..].StartsWith(stem[(at + 1)..], StringComparison.Ordinal) && stem.Length - at > 2
            || at < word.Length && (word[(at + 1)..].StartsWith(stem[(at + 1)..], StringComparison.Ordinal) || word[(at + 1)..].StartsWith(stem[at..], StringComparison.Ordinal)));
    }

    private static bool States(string extract, string words)
    {
        // « Mot de passe » does not tell « passez », « connexion rétablie » « connectez », nor « les impressions sortent » « sortez ».
        var kin = new Regex(@"\b(?<!\bmot de )(?<!\bmots de )(?!\w+(?<!m)ent\b)(?:" + words + @")\b", Options);
        return Split.Split(Full(extract)).Select(DashboardService.Normalize).Any(part => kin.Matches(part).Any(m =>
            !Refusing.IsMatch(part[..m.Index]) && !Failure.IsMatch(part[(m.Index + m.Length)..]) && !Obtained.IsMatch(part[(m.Index + m.Length)..])));
    }
    private static readonly Regex Obtained = new(@"^(?: (?!(?:a|ont|et|puis)\b)\w+){0,3}? (?:fonctionn\w*|repren\w*|repris\w*|about\w*|sort\w*|revien\w*|revenue?s?|(?:(?:est|sont|etait|etaient|a ete|ont ete) )?(?:(?:de|a) nouveau |bien )?(?:retabli|operationnel|fonctionnel|possible|disponible|normal|resolu|reussi)\w*)\b", Options);

    // What a sentence asks for with verbs of no family, each with what follows it up to the next one or to the end of its clause. Beside a documented
    // gesture, « n'éteignez pas le poste » adds nothing to do, and « fermez la session, puis rouvrez-la » tells a « nouvelle ouverture de session ».
    private static List<(string Verb, string Target, bool Excused)> Steps(string text)
    {
        var steps = new List<(string Verb, string Target, bool Excused)>();
        var parts = Clause.Split(text).Select(clause => Bid(DashboardService.Normalize(clause))).ToList();
        for (var p = 0; p < parts.Count; p++)
        {
            var found = Imperative.Matches(parts[p]);
            for (var i = 0; i < found.Count; i++)
            {
                var (verb, start) = (found[i].Value, found[i].Index);
                if (Auxiliary.Contains(verb) || Waiting.Contains(verb) || Check.IsMatch(verb) || Referral.IsMatch(verb)
                    || Families.Any(f => f.Said.Match(parts[p], start) is { Success: true } said && said.Index == start)) continue;
                var target = parts[p][(start + verb.Length)..(i + 1 < found.Count ? found[i + 1].Index : parts[p].Length)];
                steps.Add((verb, target, Barred.IsMatch(parts[p][..start])
                    || Shutting.IsMatch(verb) && Reopened(target, string.Join(' ', parts.Skip(p + 1).Prepend(parts[p][(start + verb.Length)..])))));
            }
        }
        return steps;
    }

    private static readonly Regex Barred = new(@"\bne?(?: \w{1,3})? $", Options);
    private static readonly Regex Shutting = new(@"^(?:ferm|etei|coup|arret|stopp|quitt|debranch)", Options);
    private static readonly Regex Reopening = new(@"\b(?:r?e?ouvr|rallum|redemarr|relanc|remett|redonn|rebranch|reconnect)\w*(?:ez|er|ir|re)\b(?<same> (?:l|le|la|les|vous(?: y)?)(?: (?:ensuite|apres|au|aussitot|sous|en|avec|puis|et)\b|$))?", Options);
    private static bool Reopened(string target, string rest) =>
        Reopening.Match(rest) is { Success: true } again && (again.Groups["same"].Success || Told(target).Intersect(Told(rest[again.Index..])).Any());

    private static bool Odd((string Verb, string Target, bool Excused) step, HashSet<string> near, IEnumerable<string> extracts) =>
        !step.Excused && (!Leading.IsMatch(step.Verb) || Strange(step.Target, near)) && !extracts.Any(extract => Reported(step.Verb, extract) && OnTarget(step, extract));

    // « Éteignez le copieur » is told by « arrêt du spouleur » only if the copier is what stops: a verb that only the noun of another verb tells is
    // applied to what the extract names.
    private static bool OnTarget((string Verb, string Target, bool Excused) step, string extract)
    {
        if (Reported(step.Verb, extract, irregular: false)) return true;
        var target = Told(step.Target);
        return target.Length == 0 || target.Intersect(Told(extract), StringComparer.Ordinal).Any();
    }

    // « Il faut ouvrir le port puis éjecter le toner »: « ouvrez le port puis éjectez le toner ». What it is for, and why, says nothing more to do.
    private static string Bid(string folded) => Powered.Replace(Moded.Replace(Chained.Replace(Urging.Replace(Aimed.Split(folded)[0], "${verb}ez"), "${link}${verb}ez"), "basculez "), "rallumez ");
    private static List<string> Verbs(string folded) => Imperative.Matches(Bid(folded)).Select(m => m.Value).Where(v => !Auxiliary.Contains(v)).ToList();
    private static readonly Regex Aimed = new(@"\b(?:(?:afin|car|parce|puisqu\w*|si|comme|lorsqu\w*|perm(?:et|is|ettra|ettrait|ettant) d|perm(?:et|is|ettra|ettrait|ettant) de)\b|pour (?=(?:(?:ne pas|ne plus|mieux|y|en|vous|se|s) )?[a-z]{2,}(?:er|ir|re)\b|que? ))", Options);
    // « Mettez le portail en mode compatibilité » is « basculez », when « mettez fin » or « mettez hors service » are not.
    private static readonly Regex Moded = new(@"\bmettez (?=(?:\w+ ){0,8}?en mode\b)", Options);
    // « Éteignez-le, puis mettez-le sous tension » is told by « extinction, puis remise sous tension ».
    private static readonly Regex Powered = new(@"\bmettez (?=(?:\w+ ){0,6}?(?:sous tension|en marche|en route)\b)", Options);
    private static readonly Regex Chained = new(@"(?<link>\b(?:puis|ensuite|et|enfin|avant de|avant d|sans) (?:(?:y|en|de|d) |(?:le|la|les|l) (?!(?:\w+(?:aire|oire|ier|iere|istre|ametre|enetre|actere)|toner|scanner|lettre|centre|titre|filtre|fibre|barre|chiffre|cadre|membre|couloir|tiroir)\b))?)(?:vous (?=[a-z]+(?:er|ir|re)\b))?(?!(?:votre|notre|autre|entre|contre|etre|avoir|premier|dernier)\b)(?<verb>[a-z]{3,}?)(?:er|ir|re)\b", Options);
    private static readonly Regex Urging = new(@"^(?:(?:ensuite|puis|enfin|sinon|d abord|pour cela|veuillez|merci de|merci d|pensez a|il faut|il convient de|il convient d|il suffit de|il suffit d|vous devez|vous pouvez) )*(?:vous (?=[a-z]+(?:er|ir|re)\b))?"
        + @"(?!(?:verifi|control|test|essay|inspect|examin|mesur|observ|assur|confirm|not|contact|appel|rappel|demand|adress|signal|transmett|joign|preven|precis|indiqu|decri|patient)(?:ez|er|ir|re)\b)(?<verb>[a-z]{3,}?)(?:ez|er|ir|re)\b", Options);
    private static readonly Regex Imperative = new(@"(?<!\bvous )(?<!\bvous ne )(?<!\bvous n )(?<!\bvous l )(?<!\bvous y )(?<!\bvous en )(?<!\bvous le )(?<!\bvous la )(?<!\bvous les )\b[a-z]{3,}ez\b", Options);
    private static readonly Regex Conjugated = new(@"(?:iss)?ez$", Options);
    private static readonly HashSet<string> Auxiliary = new(["assez", "chez", "avez", "pouvez", "devez", "veuillez", "voulez", "souhaitez", "etes", "aurez", "serez", "allez"], StringComparer.Ordinal);
    // « Attendez quelques secondes », « n'hésitez pas à revenir »: nothing that is done to a machine.
    private static readonly HashSet<string> Waiting = new(["attendez", "patientez", "hesitez", "tenez", "revenez", "reessayez", "recommencez", "repetez", "commencez", "terminez", "continuez"], StringComparer.Ordinal);
    private static readonly (string Verb, string Nouns)[] Irregular =
    [
        ("ouvr", "r?e?ouvert\\w*"), ("rouvr", "r?e?ouvert\\w*"), ("etei", "etein\\w*|extinction|arret\\w*"), ("etend", "exten\\w*|etendu\\w*"), ("mett", "mis(?:e|es)?|passage"), ("remett", "remis(?:e|es)?"),
        ("chois", "choix|choisi\\w*|selection\\w*"), ("selectionn", "choix|choisi\\w*|selection\\w*"), ("defin", "choix|choisi\\w*|selection\\w*"), ("pren", "pris(?:e|es)?"), ("redui", "redu\\w*|diminu\\w*|baiss\\w*"), ("allum", "rallum\\w*|(?:re)?mise sous tension|(?:re)?mise en (?:marche|route)"),
        ("rallum", "redemarr\\w*|allum\\w*|(?:re)?mise sous tension|(?:re)?mise en (?:marche|route)"), ("ajout", "autoris\\w*"), ("cre", "autoris\\w*"), ("attribu", "autoris\\w*"), ("octro", "autoris\\w*"),
        ("accord", "autoris\\w*|droits?"), ("donn", "autoris\\w*|droits?"), ("permett", "autoris\\w*|permis\\w*"), ("retir", "retrait|enlev\\w*|supprim\\w*|suppression\\w*|desinstall\\w*"),
        ("enlev", "retir\\w*|retrait|supprim\\w*|suppression\\w*|desinstall\\w*"), ("coup", "etein\\w*|extinction|arret\\w*|mis(?:e|es)? hors tension"), ("stopp", "arret\\w*"), ("arret", "stopp\\w*|ferm(?:e|ee|eture)"), ("ferm", "arret\\w*"), ("rouvr", "reconn\\w*"),
        ("reouv", "r?e?ouvert\\w*|reconn\\w*"), ("bascul", "pass(?:age|e|ee|es|ees)|mis(?:e|es)? en"), ("pass", "bascul\\w*|mis(?:e|es)? en"), ("nomm", "renomm\\w*"), ("demarr", "r?e?lanc\\w*"), ("lanc", "(?:re)?demarr\\w*|relanc\\w*|execut\\w*"),
        ("intervert", "invers\\w*|permut\\w*|echang\\w*"), ("permut", "invers\\w*|intervert\\w*|echang\\w*"), ("echang", "invers\\w*|intervert\\w*|permut\\w*"), ("augment", "agrandi\\w*|exten\\w*|elargi\\w*"),
        ("agrandi", "augment\\w*|exten\\w*|elargi\\w*")
    ];
    // Where it is done, or how: « ouvrez les paramètres », « effectuez la mise à jour », « évitez de ».
    private static readonly Regex Leading = new(@"^(?:r?e?ouvr?|reconnect|authentifi|ressais|all|acced|cliqu|chois|selectionn|affich|lis|rend|utilis|entr|saisi|tap|connect|effectu|proced|appliqu|tent|essay|relev|suiv|repren|enregistr|valid|sauvegard|reper|localis|cherch|recherch"
        + @"|trouv|laiss|gard|conserv|evit|appuy|mainten|navigu|dirig|identifi|compar|regard|voy|not|fai|prev|rest|soy|sach|pens|profit|invit)\w*$", Options);

    private static readonly (string Verb, string Nouns)[] Contrary =
    [
        ("r?ouvr", "ferm\\w*|bloqu\\w*"), ("ferm", "r?e?ouvert\\w*|r?ouvrir"), ("decoch", "coch\\w*"), ("coch", "decoch\\w*"),
        ("augment|agrandi|allong|elargi|prolong", "redu\\w*|diminu\\w*|baiss\\w*|raccourciss\\w*"), ("redui|diminu|baiss|raccourci", "augment\\w*|agrandi\\w*|allong\\w*|elargi\\w*|prolong\\w*|extension"),
        ("r?allum", "extinction|etein\\w*"), ("etei", "r?allum\\w*"), ("autoris|permett", "bloqu\\w*|blocage|interdi\\w*"), ("bloqu|interdi", "autoris\\w*|debloqu\\w*|ouvert\\w*|ouvrir"),
        ("verrouill", "deverrouill\\w*"), ("affich", "masqu\\w*"), ("masqu", "affich\\w*")
    ];

    /// <summary>Whether an answer proposes something to do. « Autorisez le softphone dans le pare-feu (A) » does, though its verb is in no family.</summary>
    internal static bool Proposes(string text) => DescribesGesture(text) || Split.Split(text).Where(part => RelaisHarnessText.DraftMarker.IsMatch(part))
        .Select(part => DashboardService.Normalize(Claiming.Replace(Bold.Replace(RelaisHarnessText.DraftMarker.Replace(part, " "), "").Trim(), "")))
        .Any(told => Urging.IsMatch(told) || Since.IsMatch(told));

    // « Dans le cas documenté, la coupure est résolue après cette mise à jour du pilote »: the gesture that was just told, with what it gave. Besides
    // that result, one word may be new: « … fonctionne après ce redémarrage, mais le problème revient chaque matin » is told by nothing. « Voulez-vous
    // que je vous guide pour cette mise à jour ? » offers help with it, and names nothing else.
    private static int Repeated(Unit unit, Given given, HashSet<int> told)
    {
        var help = unit.Asks && Help.IsMatch(unit.Folded);
        if (!help && !Precedent.IsMatch(unit.Folded)) return 0;
        var words = Told(help ? Help.Replace(unit.Folded, " ") : unit.Folded).Where(w => !given.Asked.Contains(w) && !Result.IsMatch(w)).ToList();
        var same = told.Where(p => Supported(unit, given.Done[p]).Held && words.Count(w => !given.Sources[p].Contains(w)) <= (help ? 0 : 1)
            && Unverified(unit.Bare, given.Draft.Question + "\n" + given.Draft.Evidence[p]).Count == 0).ToList();
        return same.Count == 1 ? same[0] : 0;
    }

    // What a sentence asks for, without what it is for, nor the reason given after it. With the words that are known, « Si le portail s'affiche mal, … »
    // goes too: it only tells again what the person sees.
    private static string Bidding(Unit unit, Given? given = null)
    {
        var aim = Purpose.Match(unit.Text) is { Success: true } purpose ? purpose
            : given is not null && Whenever.Match(unit.Text) is { Success: true } met && Told(met.Value).All(w => given.Known.Contains(w) || Qualifying.Contains(w)) ? met
            : Claiming.Match(unit.Text);
        var why = Reason.Match(unit.Text, aim.Length);
        return aim.Success || why.Success ? DashboardService.Normalize(Bold.Replace(RelaisHarnessText.DraftMarker.Replace(
            unit.Text[aim.Length..(why.Success ? why.Index : unit.Text.Length)], " "), "").Trim()) : unit.Folded;
    }

    // The extract that holds a gesture with its values and most of its words. Two extracts that could both be meant leave the choice to the
    // model, unless they hold the very same words of it: either one is then its source.
    private static int Holder(Unit unit, Given given, Func<int, bool> among)
    {
        // « Pour rétablir le lecteur réseau du service, ajoutez le compte… »: what the gesture is for says nothing of its source. Neither does the
        // reason given after it: « mettez à jour le pilote, car cela résout un problème similaire ».
        var said = Objects(Bidding(unit) is var deed && Gestures(deed, said: true).Count > 0 ? deed : unit.Folded);
        if (said.Length == 0) return 0;
        // « Déconnectez le client, puis reconnectez-vous » and « déconnexion puis reconnexion du client »: the second verb is told too.
        var verbs = Verbs(Bidding(unit)).ToList();
        var ranked = given.Sources.Where(s => among(s.Key) && Supported(unit, given.Done[s.Key]).Held
                && Unverified(unit.Bare, given.Draft.Question + "\n" + given.Draft.Evidence[s.Key]).Count == 0)
            .Select(s => (Position: s.Key, Shared: said.Where(w => s.Value.Contains(w)
                || verbs.Any(verb => w.StartsWith(Conjugated.Replace(verb, ""), StringComparison.Ordinal) && Reported(verb, given.Draft.Evidence[s.Key]))).ToHashSet(StringComparer.Ordinal)))
            .OrderByDescending(s => s.Shared.Count).ThenBy(s => s.Position).ToList();
        if (ranked.Count == 0) return 0;
        // « … du navigateur pour la page de connexion à Navia », « … sur le poste concerné »: what the question already says, and what only names
        // the machine of the person, proves nothing against an extract that holds a word of the gesture which is not in the question.
        var shared = ranked[0].Shared;
        var weighed = said.Count(w => shared.Contains(w) || !given.Asked.Contains(w) && !Qualifying.Contains(w));
        if (shared.Count == 0 || shared.Count * 5 < (shared.Any(w => !given.Asked.Contains(w)) ? weighed : said.Length) * 3) return 0;
        return ranked.Skip(1).Any(s => (shared.Count - s.Shared.Count) * 4 < weighed && !s.Shared.SetEquals(shared)) ? 0 : ranked[0].Position;
    }

    // « Vérifiez l'heure du poste, car un retard de neuf minutes cause l'erreur (B). »: the extract that is cited tells how it was repaired, and
    // the answer does not. A step told with a verb of its own counts, what is only looked at does not.
    private static bool Untold(List<Unit> kept, Given given)
    {
        var cited = kept.Where(u => !u.Limit && !u.Asks).SelectMany(u => u.Own).Where(given.Sources.ContainsKey).ToHashSet();
        return cited.Count > 0 && cited.All(position =>
        {
            var done = given.Done[position].Where(g => !g.Refused).Select(g => g.Family).ToHashSet();
            return done.Count > 0 && RelaisDraftRequest.Documented(given.Draft.Evidence[position]) && !kept.Any(u => !u.Asks && !u.Recalled && !u.Tried
                && ((u.Marks.Contains(position) || u.Own.Contains(position)) && Step.IsMatch(Bidding(u, given)) || u.Marks.Count == 0 && Stepped(u, given) == position
                    || (u.Marks.Count == 0 || u.Marks.Contains(position)) && done.Any(i => Families[i].Held.IsMatch(u.Folded))));
        });
    }

    // « Supprimez les messages archivés (B). », when (A) reports this very incident and how it was repaired: the repair of a ticket that is only
    // close to it may follow, never stand alone.
    private static bool Aside(List<Unit> kept, Given given)
    {
        var cited = kept.Where(u => !u.Limit && !u.Asks).SelectMany(u => u.Own).ToHashSet();
        return cited.Count > 0 && !given.Draft.Same.Any(cited.Contains) && given.Draft.Same.Any(p => given.Done.TryGetValue(p, out var done)
            && done.Any(g => !g.Refused) && RelaisDraftRequest.Documented(given.Draft.Evidence[p]));
    }

    // « Supprimez les fichiers du dossier de file d'attente (A) », when (A) stopped the spooler before and started it again after: a procedure without
    // one of its steps is written once more. After « ça n'a pas suffi », nothing would tell the missing one: that ticket has been told.
    // « Redémarrez le service. Dans le cas documenté, le profil a été supprimé, réimporté, puis le service redémarré »: the person does what the
    // sentences ask for, so every step has to be asked for, not only told about someone else.
    private static bool Halved(List<Unit> kept, Given given) => Forgetful(kept, given)
        || kept.Where(u => !Precedent.IsMatch(u.Folded)).ToList() is var asking && asking.Any(u => u.Acts && u.Held) && Forgetful(asking, given);

    // « Vérifiez le temps du poste. Dans le cas documenté, la connexion est rétablie après cette resynchronisation de l'heure »: the sentence that asked
    // for something is gone, and what is left only tells what was done for someone else.
    private static bool Bygone(List<Unit> units, List<Unit> kept) => units.Any(u => u.Dropped && !u.Asks && Instructing.IsMatch(u.Folded))
        && kept.Where(u => !u.Limit && !u.Asks && !u.Announces).ToList() is { Count: > 0 } telling
        && telling.All(u => Precedent.IsMatch(u.Folded) && !Instructing.IsMatch(u.Folded));
    private static readonly Regex Instructing = new(@"\b(?!(?:chez|assez|avez|aviez|etiez|pouvez|pourrez|devez|devrez|serez|aurez|voulez|souhaitez|voyez|constatez)\b)[a-z]{3,}ez\b|\b(?:(?:est|consiste) (?:de|d|a)|il (?:faut|convient|suffit)) (?:\w+ ){0,3}?\w{2,}(?:er|ir|re)\b", Options);

    private static bool Forgetful(List<Unit> kept, Given given)
    {
        var telling = kept.Where(u => !u.Limit && !u.Asks && !u.Recalled && !u.Tried).ToList();
        var cited = telling.SelectMany(u => u.Own).Where(given.Done.ContainsKey).ToHashSet();
        var verbs = telling.SelectMany(u => Clause.Split(u.Bare)).SelectMany(part => Verbs(DashboardService.Normalize(part))).Distinct().ToList();
        var words = telling.SelectMany(u => u.Folded.Split(' ')).ToHashSet(StringComparer.Ordinal);
        var said = telling.SelectMany(u => Gestures(u.Bare, said: true)).Select(g => g.Family).ToHashSet();
        return cited.Count > 0 && cited.All(position => RelaisDraftRequest.Documented(given.Draft.Evidence[position])
            && Listed(given.Draft.Evidence[position]).Select(step => (Text: step, Deed: Acting.Match(DashboardService.Normalize(step)),
                    Families: Gestures(step, said: false).Where(g => !g.Refused).Select(g => g.Family).ToList()))
                .Where(step => step.Families.Count > 0 || step.Deed.Success).ToList() is { Count: >= 2 } steps
            && steps.Any(step => !verbs.Any(verb => Reported(verb, step.Text)) && (step.Families.Count > 0
                ? !step.Families.Any(i => said.Contains(i) || telling.Any(u => Families[i].Held.IsMatch(u.Folded)))
                : !words.Any(w => w.StartsWith(step.Deed.Value[..Math.Min(5, step.Deed.Length)], StringComparison.Ordinal)
                    || step.Deed.Value.EndsWith("ouverture", StringComparison.Ordinal) && (w == "connexion" || w.StartsWith("reconn", StringComparison.Ordinal))))));
    }
    // What an extract can only tell as a step, though no family knows it. « Ok », « prise en main à distance » are none.
    private static readonly Regex Acting = new(@"\b(?:arret|(?:re)?ouverture|fermeture|extinction|r?allumage|(?:re)?mise (?:sous|hors) tension|autorisation|retrait|passage|bascul\w+|liberation|reservation"
        + @"|prolongation|inversion|permutation|(?:res)?saisie|choix|selection|definition|extension|augmentation|reduction)\b", Options);

    // The steps that an extract tells one after the other. « Du cache et des cookies » is one, « paramètres modifiés : accès au micro activé » too.
    private static List<string> Listed(string extract) => Split.Split(Full(Remedies.Blame.Replace(Labelled.Replace(extract, ""), "\n")))
        .Where(sentence => Gestures(sentence, said: false).Any(g => !g.Refused) || Acting.IsMatch(DashboardService.Normalize(sentence))).SelectMany(sentence => Enumerated.Split(sentence))
        .Where(part => DashboardService.Normalize(part) is var step && step.Length > 0 && !Continued.IsMatch(step) && !Result.IsMatch(step) && !Check.IsMatch(step) && Told(part).Length > 0).ToList();
    private static readonly Regex Enumerated = new(@"\s*[,;+]\s+(?:(?:puis|et|ensuite)\s+)?|\s+(?:puis|et|ensuite)\s+", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Continued = new(@"^(?:de|du|des|d|le|la|les|l|un|une|a|au|aux|sur|dans|avec|par|en|pour|sans|depuis|qui|dont|ou|test\w*|verif\w*|control\w*)\b", Options);

    // « Le symptôme est celui de l’extrait (A). Redémarrez le spouleur. »: the letter sits beside the gesture of the same paragraph, which the
    // extract holds with its values. The gesture gets it too, so that the source is found where the advice is.
    private static int Complete(List<Unit> kept, Given given)
    {
        var count = 0;
        foreach (var (position, extract) in given.Draft.Evidence)
        {
            if (kept.Any(u => u.Own.Contains(position) && (u.Acts && u.Held && !u.Tried && !u.Recalled || u.Announces))) continue;
            foreach (var unit in kept.Where(u => (u.Acts && u.Held || Stepped(u, given) == position) && !u.Recalled && !u.Limit && !u.Asks && u.Own.Count == 0 && u.Marks.SetEquals([position])).ToList())
            {
                if (Unverified(unit.Bare, given.Draft.Question + "\n" + extract).Count > 0) continue;
                Letter(unit, position);
                count++;
            }
        }
        return count;
    }

    private static void Letter(Unit unit, int position)
    {
        var end = Closing.Match(unit.Text).Index;
        unit.Text = unit.Text[..end].TrimEnd() + " (" + (char)('A' + position - 1) + ")" + unit.Text[end..];
        unit.Own = [.. unit.Own, position];
    }

    // ----- Reading and writing the text ---------------------------------------------------------------------------------------------

    // The page renders paragraphs, lists and bold words. A title states nothing that a source could support; a rule, a fence or the line
    // under the head of a table is drawing.
    /// <summary>« (1) …, (2) … » at the start of the lines numbers the steps: no source has a number here. « Le symptôme vient du geste (B) : modifier
    /// le nom » tells the repair as if it had caused the failure: the sentence begins at the gesture, with its letter. A comma left before the
    /// last letter of a line goes. « (A) », alone on the last line, names the source of the whole text: the gesture carries it, or gets it.</summary>
    private static string Straight(string text)
    {
        var numbers = Numbering.Matches(text).Select(m => int.Parse(m.Groups["number"].Value, CultureInfo.InvariantCulture)).ToList();
        if ((numbers.Count > 1 || text.StartsWith('(')) && numbers.SequenceEqual(Enumerable.Range(1, numbers.Count))) text = Numbering.Replace(text, "${space}${number}. ");
        text = Misspelt.Replace(text, "${verb}ez");
        text = Nominal.Replace(text, "${verb}ez");
        text = Amused.Replace(text, "${r}ecré");
        text = Worded.Replace(text, "(${ref})");
        text = Loose.Replace(text, "${lead}(${ref})");
        text = Credited.Replace(text, "");
        text = Dangling.Replace(text, " ");
        text = Alone.Replace(text, "\nSources : (${ref})");
        return Blamed.Replace(text, m => m.Groups["lead"].Value + m.Groups["first"].Value.ToUpper(CultureInfo.InvariantCulture) + m.Groups["rest"].Value.TrimEnd()
            + (m.Groups["letter"].Success ? " " + m.Groups["letter"].Value : ""));
    }
    // « Renommagez », « redémarragez »: an ending that the small models make up from the noun.
    private static readonly Regex Misspelt = new(@"\b(?<verb>[Rr]ed[ée]marr|[Rr]enomm|[Nn]ettoy|[Dd][ée]verrouill|[Dd][ée]branch|[Rr]ebranch|[Pp]aram[ée]tr|[Vv]id)agez\b", Options);
    // « Récréez le port »: to recreate is not to amuse.
    private static readonly Regex Amused = new(@"\b(?<r>[Rr])écré(?=(?:e|ee|es|ees|ez|er|ation|ations)\b)", Options);
    // « Renommage le dossier »: the noun of the extract opens the sentence where the verb should be.
    private static readonly Regex Nominal = new(@"(?m)(?:^|(?<=[.!?] ))(?<verb>[Rr]enomm|[Rr]ed[ée]marr|[Nn]ettoy|[Rr]ebranch|[Dd][ée]branch|[Rr]emplac|[Cc]hang|[Rr][ée]install|[Ii]nstall|[Dd][ée]sinstall|[Rr]ecr[ée]|[Cc]r[ée]|[Ll]ib[ée]r|[Aa]ctiv|[Dd][ée]sactiv|[Rr][ée]initialis|[Mm]odifi|[Vv][ée]rifi|[Rr][ée]import|[Rr]esynchronis|[Ss]ynchronis|(?:[Rr]e)?[Cc]onfigur)(?:age|ement|ation|cation)(?= (?:le|la|les|un|une|votre|vos|ce|cet|cette|ces) )", Options);
    // « (extrait A) », « dans l’extrait A »: the letter of a source, said in words.
    private static readonly Regex Worded = new(@"[(\[][ \t]*(?:(?i:voir|cf\.?|selon)[ \t]+)?(?:[Ll]['’][ \t]*)?(?i:extraits?|documents?|fiches?)[ \t]*:?[ \t]+(?<ref>[A-H](?:[ \t]*(?:,|et)[ \t]*[A-H])*)[ \t]*[)\]]", Options);
    private static readonly Regex Loose = new(@"(?<![(\[])(?<lead>\b(?i:extraits?|sources?|rep[èe]res?)[ \t]+)(?<ref>[A-H](?:[ \t]*(?:,|et)[ \t]*[A-H])*)(?=[\s.,;:!?)]|$)", Options);
    // « Saisissez l’identifiant sans le domaine, comme indiqué dans le guide de connexion (A) »: the letter names the source, that guide is nowhere.
    private static readonly Regex Credited = new(@"(?<=[\w»”""'’)])[ \t]*,?[ \t]+(?:comme[ \t]+(?:(?:le|la)[ \t]+|l['’][ \t]*)?(?:indiqu|mentionn|d[ée]cri|pr[ée]cis|document|recommand|conseill|pr[ée]v|prescri|sugg[ée]r|montr|expliqu)\w*(?:[ \t]+(?:dans|par|sur|selon))?"
        + @"|conform[ée]ment[ \t]+(?:à|au|aux)|selon|(?:en[ \t]+)?suivant|d['’]apr[èe]s)[ \t]+(?:(?:le|la|les|un|une|ce|cette|ces)[ \t]+|l['’][ \t]*)?(?:deux[ \t]+)?"
        + @"(?:extraits?|fiches?|tickets?|documents?|documentation|solutions?|r[ée]solutions?|historiques?|histoire|proc[ée]dures?|sources?|guides?|manuels?|notices?|suivis?|t[âa]ches?|paragraphes?|consignes?|instructions?)\b(?:[«“][^«»“”\n]{1,80}[»”]|""[^""\n]{1,80}""|[^.,;:!?()\[\]\n«“""]){0,90}?(?=[ \t]*(?:[.,;:!?()\[\]\n]|$))", Options);
    private static readonly Regex Numbering = new(@"^(?<space>[ \t]*)\((?<number>\d{1,2})\)[ \t]+(?=\S)", Options | RegexOptions.Multiline);
    private static readonly Regex Dangling = new(@"[ \t]*,[ \t]*(?=\([A-H](?:[ \t]*(?:,|et)[ \t]*[A-H])*\)[ \t]*[.;]?[ \t]*$)", Options | RegexOptions.Multiline);
    private static readonly Regex Alone = new(@"(?<=\S)\s*\n[ \t]*(?:(?:[Ss]ources?|[Ee]xtraits?|[Rr]ep[èe]res?)[ \t]*:?[ \t]*)?[(\[]?(?<ref>[A-H](?:[ \t]*(?:[,;/]|et)[ \t]*[A-H])*)[)\]]?[ \t]*\.?\s*\z", Options);
    private static readonly Regex Blamed = new(@"^(?<lead>[ \t]*(?:\d{1,2}\.[ \t]+|[-•][ \t]+)?)(?:Le|La|Ce|Cette|L['’])\s*(?:symptôme|problème|panne|blocage|erreur|incident|souci)\b[^:.;\n]{0,90}?"
        + @"\b(?:vient|venait|provient|provenait|résulte|découle)\s+(?:du|de\s+ce|d['’]un)\s+geste\s*(?<letter>\([A-H]\))?\s*:\s*(?<first>\w)(?<rest>[^.\n]*)", Options | RegexOptions.Multiline);

    private static List<Line> Read(string text, out bool laid)
    {
        var rows = text.ReplaceLineEndings("\n").Split('\n').Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var lines = new List<Line>();
        laid = false;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var before = row;
            while (row.StartsWith('>')) row = row[1..].TrimStart();
            if (row.Length == 0 || Drawing.IsMatch(row)) { laid = true; continue; }
            var title = Heading.Match(row);
            if (title.Success || BoldTitle.IsMatch(row))
            {
                laid = true;
                if (!RelaisHarnessText.DraftMarker.IsMatch(row)) continue;
                row = (title.Success ? title.Groups["words"].Value : row).Trim('*', '_', ' ', ':') + " :";
            }
            var cell = row.StartsWith('|');
            if (cell)
            {
                laid = true;
                if (i + 1 < rows.Count && Drawing.IsMatch(rows[i + 1])) continue;
                row = "- " + string.Join(" : ", row.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            row = Emphasis.Replace(Symbol.Replace(row, "").Trim(), "$1");
            if (row != before) laid = true;
            if (row.Length == 0) continue;
            var item = Item.Match(row);
            var ordered = item.Groups["number"].Success;
            var lead = !item.Success ? "" : ordered ? item.Groups["number"].Value + ". " : "- ";
            var units = Sentences(item.Success ? Box.Replace(item.Groups["body"].Value, "") : row).Select(s => new Unit(s, cell)).ToList();
            if (units.Count == 0) continue;
            var line = new Line(lead, ordered, units);
            if (lines.Count > 0)
            {
                var previous = lines[^1];
                line.Block = line.Item && previous.Item || previous.Units[^1].Text.TrimEnd('*', ' ').EndsWith(':') ? previous.Block : previous.Block + 1;
            }
            lines.Add(line);
        }
        return lines;
    }

    private static List<string> Sentences(string row)
    {
        var parts = new List<string>();
        for (int at = 0, end; at < row.Length; at = end)
        {
            end = RelaisHarnessClaims.SentenceEnd(row, at);
            var part = row[at..end].Trim();
            if (part.Length == 0) continue;
            // A letter written after the full stop belongs to the sentence before it.
            if (parts.Count > 0 && !RelaisHarnessText.DraftMarker.Replace(part, "").Any(char.IsLetterOrDigit)) { parts[^1] += " " + part; continue; }
            // « Vérifiez l'accès. (A) Sinon, remplacez le casque. (B) »: so does the one that another sentence follows, unless each begins with its own.
            if (parts.Count > 0 && RelaisHarnessText.DraftMarker.Match(part) is { Success: true, Index: 0 } letter && !RelaisHarnessText.DraftMarker.IsMatch(parts[^1]))
            {
                var close = Closing.Match(parts[^1]).Index;
                parts[^1] = parts[^1][..close].TrimEnd() + " " + letter.Value.Trim() + parts[^1][close..];
                part = part[letter.Length..].Trim();
            }
            parts.Add(part);
        }
        return parts;
    }

    private static string Article(Match pointing)
    {
        var (word, noun) = (pointing.Groups["word"].Value, pointing.Groups["noun"].Value);
        var plain = word.ToLowerInvariant();
        var article = plain == "ces" ? "les " : "aàâeéèêiîoôuûyh".Contains(char.ToLowerInvariant(noun[0])) ? "l'" : plain == "cette" ? "la " : "le ";
        return (char.IsUpper(word[0]) ? char.ToUpperInvariant(article[0]) + article[1..] : article) + noun;
    }
    private static readonly Regex Pointing = new(@"\b(?<word>[Cc]ette|[Cc]et|[Cc]es|[Cc]e)[ \t]+(?<noun>(?:re)?(?:mise|ajout|arr[êe]t|retrait)s?\b|\w{3,}(?:tion|sion|ment|age)s?\b)", Options);

    // « Voici les étapes : » announces nothing once they are all gone.
    private static void Orphans(List<Line> lines)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var end = lines[i].Units[^1];
            if (!end.Dropped && end.Announces && !lines.Skip(i + 1).TakeWhile(l => l.Block == lines[i].Block).Any(l => l.Kept)) end.Dropped = true;
        }
    }

    private static string Compose(List<Line> lines, bool laid, int dropped, string plain)
    {
        // A list of a single step is a sentence.
        var alone = lines.Count(l => l.Kept && l.Item) == 1;
        if (!laid && dropped == 0 && !alone) return plain;
        var text = new StringBuilder();
        foreach (var block in lines.GroupBy(l => l.Block))
        {
            var number = 0;
            var renumber = block.Any(l => l.Ordered && !l.Kept);
            foreach (var line in block.Where(l => l.Kept))
            {
                if (line.Ordered) number++;
                if (text.Length > 0) text.Append('\n');
                text.Append(alone ? "" : line.Ordered && renumber ? number.ToString(CultureInfo.InvariantCulture) + ". " : line.Lead);
                text.AppendJoin(' ', line.Units.Where(u => !u.Dropped).Select(u => u.Text));
            }
        }
        return text.ToString().Trim();
    }

    private static readonly Regex Drawing = new(@"^(?:(?:[-*_][ \t]*){3,}|(?:`{3,}|~{3,})\w*|\|?(?:\s*:?-{2,}:?\s*\|)+\s*(?::?-{2,}:?)?)$", Options);
    private static readonly Regex Heading = new(@"^#{1,6}\s+(?<words>.+)$", Options);
    private static readonly Regex BoldTitle = new(@"^(?:\*\*|__)[^*_]{1,80}[^*_.!?](?:\*\*|__)\s*:?$", Options);
    private static readonly Regex Emphasis = new(@"(?<![*\w])[*_](?![*_\s])([^*_]+?)(?<![\s*_])[*_](?![*\w])", Options);
    private static readonly Regex Symbol = new(@"[\u2600-\u27BF\uFE0F]|[\uD83C-\uDBFF][\uDC00-\uDFFF]", Options);
    private static readonly Regex Bold = new(@"\*\*|__", Options);
    private static readonly Regex Item = new(@"^(?:(?<number>\d{1,2})[.)]|[-•–*])\s+(?<body>.+)$", Options);
    private static readonly Regex Box = new(@"^\[[ xX]\]\s+", Options);
    private static readonly Regex Closing = new(@"[\s.!…:;]*$", Options);

    // ----- The words --------------------------------------------------------------------------------------------------------------

    // Technicians shorten: « suppr. du profil » holds « supprimez le profil », « MAJ du pilote » holds « mettez à jour le pilote ».
    private static string Full(string text) => RelaisShorthand.Expand(TicketLibraryResolutionService.RelaisNormalize(text));
    private static HashSet<string> Carried(string text) => [.. Words(text), .. Words(Full(text))];

    // « Dépassent » and « dépassant » are one word. Declared before the lists below, which are read through it.
    private static readonly Regex Ending = new(@"(?:ants?|antes?|aient|ait|ent|ez|ons)$", Options);
    private static string Root(string word) => word.Length >= 7 && Ending.Match(word) is { Success: true } ending ? word[..ending.Index] : word;

    private static HashSet<string> Words(string text) =>
        TicketLibraryResolutionService.RelaisContentWords(DashboardService.Normalize(text)).Select(Root).ToHashSet(StringComparer.Ordinal);

    private static string[] Told(string text) =>
        TicketLibraryResolutionService.RelaisContentWords(RelaisShorthand.Expand(DashboardService.Normalize(text))).Select(Root)
            .Where(w => !Neutral.Contains(w)).Distinct(StringComparer.Ordinal).ToArray();

    // Whether half of the words a gesture is applied to come neither from the question nor from the extract. « Pilote de la carte Wi-Fi » for « pilote
    // wifi » only completes it.
    private static bool Strange(string target, HashSet<string> near)
    {
        var words = Told(Check.Replace(Owned.Replace(Until.Split(Linking.Replace(target, ""))[0], " "), " ")).Where(w => !Qualifying.Contains(w)).ToList();
        var strange = words.Count(w => !near.Contains(w));
        return strange > 0 && strange * 2 >= words.Count;
    }

    private static string[] Objects(string folded)
    {
        foreach (var (said, _) in Families) folded = said.Replace(folded, " ");
        return Told(Check.Replace(folded, " "));
    }

    private static readonly Regex Undone = new(@"\b(?:cela|ceci|ca|ce|cette|resultat)\b.*\b(?:rien ne|n (?:a|ont) (?:pas|rien)|persist\w*|toujours (?:bloque|present|en panne|en erreur)\w*|sans (?:effet|succes)|echou\w*)\b", Options);
    private static readonly Regex Supposing = new(@"\b(?:cela|ceci|ca|ce qui) (?:signifie|veut dire|suggere|laisse penser|prouve|implique|indique|montre|revele)\b", Options);
    // A name inside a sentence, or an identifier: what everybody's computer has is no invention.
    private static readonly Regex Proper = new(@"(?<=[a-zà-öø-ÿ0-9,;] )(?!(?:Windows|Microsoft|Office|Outlook|Teams|Excel|Word|PowerPoint|OneDrive|SharePoint|Edge|Chrome|Firefox|Internet|Bluetooth|Wi|Ethernet|Android)\b)[A-ZÀ-ÖØ-Þ][a-zà-öø-ÿ]{2,}\b|\b[A-Za-z][A-Za-z0-9]*_[A-Za-z0-9_]+\b", Options);
    private static bool Spoken(string text, string name) =>
        (" " + DashboardService.Normalize(text) + " ").Contains(" " + DashboardService.Normalize(name) + " ", StringComparison.Ordinal);
    private static readonly Regex Leaning = new(@"^(?:cela|ceci|ca|c est|il s agit|elle|celui ci|celle ci|ces? dernier\w*|cette (?:derniere|operation|action|manipulation|etape|procedure|intervention|solution|resolution)|ce (?:geste|changement|redemarrage|correctif)|(?:l un|l une|lequel|laquelle|lesquels|lesquelles|aucune?|chacune?) de ces|ces (?:deux|trois|gestes?|actions?|manipulations?|operations?|etapes?|elements?|pistes?|solutions?))\b", Options);
    private static readonly Regex Following = new(@"^(?:apres quoi|ensuite|puis|enfin)\b", Options);
    private static readonly Regex Resuming = new(@"^(?:et\s+)?(?:si\s+(?:cela|ça|ce\s+\w+|cette\s+\w+|le\s+(?:problème|symptôme|blocage)|la\s+panne|l['’](?:erreur|incident))\b[^,.;:!?]{0,60},\s+|sinon,?\s+)(?=\p{L})", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Result = new(@"\b(?:retabli\w*|accessibles?|fonctionn\w*|resolu\w*|confirm\w*|operationnel\w*|de nouveau|normal\w*|reussi\w*|disponibles?|revenue?s?|reapparu\w*|reprend|reprennent)\b", Options);
    private static readonly Regex Origin = new(@"\b(?:suivis?|taches?|solutions?|historique)\b", Options);
    private static readonly Regex CauseWord = new(@"\b(?:causes?|origine)\b", Options);
    private static readonly Regex CauseIs = new(@"\bcauses?\b(?: \w+){0,12}? (?:est|etait|serait|sont|etaient|vient|venait|provient|provenait) (?:(?:une?|la|le|l|les|des|du|de|d|liee?s?|due?s?|a|au|aux|probablement) )*(?<what>.+)$", Options);
    private static readonly Regex IsCause = new(@"^(?:(?:une?|la|le|l|les|cette|cet|ce) )?(?<what>.+?) (?:est|etait|serait|constitue) (?:(?:bien|donc|probablement) )?(?:la|une) (?:\w+ )?cause\b", Options);
    // « La modification des noms a empêché la remontée »: the repair again, as what broke.
    private static readonly Regex Broke = new(@"^(?:(?:une?|la|le|l|les|cette|cet|ce) )?(?<what>.+?) (?:(?:a|ont|avait|avaient|peut|peuvent|aurait|auraient) (?:\w+ )?(?:empech|provoqu|caus|entrain|declench|bloqu)(?:e|er)|(?:empech|provoqu|entrain|declench|bloqu)(?:e|ent|ait|aient)|caus(?:e|ent|ait|aient) (?:le|la|l|les|un|une|des|ce|cette))\b", Options);
    private static readonly Regex Harm = new(@"\b(?:empech|provoqu|caus|entrain|declench|bloqu)\w*", Options);
    private static readonly Regex Owed = new(@"^qu\w* (?:.+ )?(?:doit|doivent|devait|devaient|faut|fallait)\b", Options);
    private static readonly Regex Condition = new(@"\b(?:attention|sauf|uniquement|seulement|ne|n|pas|jamais|sans|avant|condition|si|tant que|interdit\w*|obligatoire\w*)\b", Options);
    private static readonly Regex Request = new(@"\b(?:veuillez|merci de|pouvez vous|pourriez vous)\s+(?:me\s+|nous\s+)?(?:precis|indiqu|fourn|decri|communiqu|transmet|confirm|donn|dire)\w*|^(?:precisez|indiquez|decrivez|dites moi)\b", Options);
    private static readonly Regex AsksMessage = new(@"\bquel(?:le)?s? (?:est |sont )?(?:le |la |l |les |votre )?(?:code|message|erreur)\b", Options);
    private static readonly Regex Afterwards = new(@"\b(?:maintenant|desormais|apres|toujours|encore|nouveau)\b", Options);
    private static readonly Regex Reminder = new(@"\b(?:deja|propose\w*|essay\w*|tent\w*)\b", Options);
    // « le 2e étage », « la version 4.2 » and « le poste PC-61071 » are no message.
    private static readonly Regex NoMessage = new(@"^(?:v?\d+(?:[.,]\d+)*|\d+(?:er|re|e|[èe]re|[èe]me|nd|nde))$", Options);
    private static readonly Regex Equipment = new(@"\b(?:poste|pc|ordinateur|portable|imprimante|copieur|scanner|serveur|[ée]cran|tablette|t[ée]l[ée]phone|salle|bureau|windows|version|office|mod[èe]le|s[ée]rie|r[ée]f[ée]rence)\b(?:(?!erreur|code|message|affich)[^.?!\n]){0,25}$", Options | RegexOptions.IgnoreCase);
    private static readonly Regex QuotedMessage = new(@"\b(?:message|erreur|affiche)\b[^.?!\n]{0,20}[«""“]", Options | RegexOptions.IgnoreCase);
    private static readonly Regex AboutSearch = new(@"^(?:la|cette|notre|ma|les) (?:recherches?|pistes?|verifications?)\b", Options);
    private static readonly Regex HandedBack = new(@"^(?:(?:et|mais|alors|sinon|enfin) )?(?:quel(?:le)?s? (?:est|sont|serait|seraient) (?:la |le |les |l )?(?:procedures?|solutions?|demarches?|marche a suivre|methodes?|correctifs?|corrections?|causes?|gestes?|etapes?)\b|que (?:faire|faut il faire|puis je faire|dois je faire)\b|comment (?:resoudre|corriger|reparer|depanner|retablir|regler)\b)", Options);
    private static readonly Regex Attempted = new(@"\b(?:deja|avez|avait|aviez|essaye\w*|tente\w*|effectue\w*|affiche\w*|indique\w*|message\w*)\b", Options);
    private static readonly Regex OfSearch = new(@"\b(?:recherch\w*|fiches?|precedents?|relu\w*|consult\w*|dossiers?|historique)\b", Options);
    private static readonly Regex Purpose = new(@"^(?:afin\s+d(?:e\s|['’])|pour\s)[^,.;:!?]+,\s+(?=\p{L})", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Opening = new(@"^(?:lorsqu(?:e\b|['’])|quand\b|si\b|s['’]il|comme\b|puisqu(?:e\b|['’])|d[èe]s\s+qu(?:e\b|['’])|dans\s+le\s+cas\b|en\s+cas\b)[^,.;:!?]+,\s+(?=\p{L})", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Whenever = new(@"^(?:si\s|s['’]il|lorsqu|quand\s|en\s+cas\s+d)[^,.;:!?]+,\s+(?=\p{L})", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Help = new(@"^(?:voulez|souhaitez|desirez) vous (?:que (?:je|nous) vous |etre |de l )?(?:guid|aid|accompagn|expliqu|detaill)\w*(?: (?:pas a pas|etape par etape|a|pour|dans|sur))*\b", Options);
    private static readonly Regex Precedent = new(@"\b(?:cas|incidents?|pannes?|tickets?) (?:\w+ )?(?:documente|resolu|repare|traite)\w*\b", Options);
    private static readonly Regex Claiming = new(@"^(?:dans|selon|pour|d['’]apr[èe]s)\s+(?:les?|la|une?|ce|cette)\s+(?:cas|incidents?|pannes?|tickets?)\s+(?:\w+\s+)?(?:document[ée]|r[ée]solu|r[ée]par[ée]|trait[ée])\w*\s*(?:\([A-Z]\)\s*)?,?\s*(?=\p{L})", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Bidden = new(@"^(?:(?:ensuite|puis|enfin|aussi|egalement|d abord) )*(?:\w{3,}ez|il (?:faut|convient))\b", Options);
    // « Ouvrez une nouvelle session », « il faut recréer le profil »: something to do, whatever its verb, unless it is only looked at.
    private static readonly Regex Step = new(@"^(?:(?:ensuite|puis|enfin|sinon|d abord|il faut|vous devez|vous pouvez) )*(?!(?:verifi|control|test|essay|inspect|examin|mesur|observ|assur|confirm|not)(?:ez|er)\b)[a-z]{3,}(?:ez|er|ir|re)\b", Options);
    private static readonly Regex Referral = new(@"\b(?:contact|appel|rappel|demand|adress|signal|transmett|joign|prevenez|precis|indiqu|decriv)(?:er|ez|re)?\b", Options);
    private static readonly Regex Unfinished = new(@"\b(?:partiell?es?|incompl[èe]tes?)\b", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Remains = new(@"\b(?:est|sont|reste(?:nt)?|demeure(?:nt)?|[ée]tai(?:t|ent)|fut|a\s+[ée]t[ée]|s['’]av[èe]re)\s+(?:\w+\s+){0,2}?(?:partiell?es?|incompl[èe]tes?)\b", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Which = new(@"^(?:(?:et|mais|enfin|sinon) )?(?:(?:sur|avec|depuis|pour|dans|de|a) )?quel(?:le)?s? ", Options);
    private static readonly Regex Supposed = new(@"\b(?:apres|une fois|lorsqu\w*|quand|si|avez vous|a t on|avait|aviez)\b", Options);
    private static readonly Regex Reason = new(@"[\s,;:–—-]+(?:car\b|parce\s+qu(?:e\b|['’])|puisqu(?:e\b|['’])|faute\s+d(?:e\b|['’])|sans\s+acc[èe]s\b|en\s+raison\b)", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Place = new(@"\s+(?:sur|dans|avec|via|chez|au\s+sein)\b", Options | RegexOptions.IgnoreCase);
    private static readonly Regex ToSource = new(@"^(?:(?:d abord|ensuite|puis|enfin|il faut|vous devez|vous pouvez|veuillez|merci de) )*"
        + @"(?:verifi|control|examin|consult|relis|relir|lis|lir|regard|voir|voyez|report|refer)\w* (?:vous )?(?:(?:a|au|aux|dans|sur) )?(?:(?:le|la|l|les|ce|cet|cette|ces) )?"
        + @"(?:titres?|extraits?|fiches?|tickets?|historiques?|sources?)\b", Options);
    private static readonly Regex Check = new(@"\b(?:verifi|control|test|essay|inspect|examin|mesur|observ|assur|confirm)(?:er|ez)\b", Options);
    // The state that a repair leaves behind: « que le câble est branché », « si l'heure du poste est synchronisée ». Not « que le profil n'est pas … ».
    private static readonly Regex Ensured = new(@"\b(?:verifi|control|assur)(?:er|ez)(?: vous)?(?: (?:bien|aussi|egalement|d abord|simplement))* (?:que?|si?) "
        + @"(?:(?!\b(?:n|ne)\b)\w+ )*?(?:est|sont|soit|soient) (?:(?:bien|correctement|toujours|deja) )*(?<what>\w+)", Options);
    private static readonly Regex Existing = new(@"\b(?:verifi|control|assur)(?:er|ez)\b(?: \w+){0,4}? (?:que?|si?) (?:(?!\b(?:n|ne)\b)\w+ )*?(?:est|sont|soit|soient) (?:(?:bien|toujours|deja|correctement|encore) )*(?<what>present|enregistr|referenc|repertori|list|inscrit|declar|reconnu|detect)(?:e|es|s|ee|ees)?\b", Options);
    private static readonly Regex Retried = new(@"^(?:et )?si (?:(?:cela|ca|ceci) (?:ne|n) \w+ (?:pas|rien|toujours pas)|(?:le probleme|la panne|l erreur|le blocage) (?:persiste|continue|revient|demeure))\b", Options);
    private static readonly Regex Already = new(@"\b(?:vous avez|avez vous|a t on)(?: deja| bien| aussi)* (?:verifie|controle)\b", Options);
    // « Que se passe-t-il lorsque vous essayez la connexion ? » advises nothing, « essayez la connexion » does.
    private const string Handling = @"(?:essay|relanc|reinitialis|redemarr|install|desactiv|supprim|modifi|execut|cliqu|chang|telecharg|configur|reinstall|activ|desinstall|envoy|remplac|debranch|branch|rebranch|renomm|recre|reimport|import|vid|purg|nettoy|deplac|copi|ajout|verifi|test|control|inser)";
    private static readonly Regex Advice = new(@"\b" + Handling + @"er\b|(?<!\bvous )\b" + Handling + @"ez\b", Options);

    // What was looked for and not found, or what an extract does not say.
    private static readonly Regex Limit = new(
        @"\b(?:aucune?|pas de|pas d|sans|ni) (?:\w+ ){0,3}?(?:solutions?|resolutions?|corrections?|correctifs?|procedures?|remedes?|extraits?|sources?|preuves?|tickets?|fiches?|precedents?|reponses?|elements?|documents?|informations?|gestes?|details?|diagnostics?)\b"
        + @"|\b(?:n|ne) (?:\w+ ){1,4}?(?:pas|aucune?|ni|rien)\b(?: \w+){0,6} ?(?:trouv|permet|confirm|verifi|document|indiqu|etabli|preuv|solution|resolution|correspond|conclu|suffi|extrait|source|ticket|inform|applicab)\w*"
        + @"|\b(?:n|ne) (?:\w+ ){0,3}?(?:permet|permettent|precise|precisent|indique|indiquent|confirme|confirment|documente|documentent|decrit|decrivent|contient|contiennent|correspond|correspondent|dispose|disposons|trouve|suffit|suffisent|peux|peut|prouve|prouvent|mentionne|mentionnent) (?:pas|aucune?|ni|rien)\b"
        + @"|\b(?:informations?|elements?|preuves?|extraits?|donnees?|sources?) (?:\w+ )?insuffisant\w*|\b(?:recherches?|verifications?) (?:est|sont) (?:\w+ ){0,2}?(?:partielle?s?|incomplete?s?)\b|\breste(?:nt)? (?:partielle?s?|incomplete?s?|inconnue?s?|a confirmer|sans (?:solution|reponse))|\bnon (?:document|confirm|verifi|resolu)\w*", Options);

    // Neither evidence nor invention: what tells where a fact comes from, and the names every program goes by.
    private static readonly HashSet<string> Neutral = Words(
        "rien changé change ticket tickets fiche fiches dossier demande incident précédent précédents cas similaire similaires comparable proche même autre symptôme symptômes problème panne "
        + "solution solutions résolution correction correctif documenté documentée documentées vérifié vérifiée geste gestes action étape étapes procédure résultat constaté observé confirmé confirmée "
        + "suivi suivis tâche tâches technicien utilisateur utilisatrice extrait extraits source sources indique rapporte décrit décrite mentionne selon d’après intervention historique "
        + "possible possibilité piste seconde première deuxième ensuite puis enfin voici ici cette recherche relu relue relues consiste avoir être été était étaient fait faire correctement convenablement normalement effectué effectuée réalisé réalisée permis permet "
        + "ont avait avaient déjà proposé proposée proposés proposées essayé essayée tenté tentée succès effet application logiciel appli programme outil "
        // The words that only build a sentence: « veuillez recréer votre profil », « une fois cela appliqué ».
        + "veuillez pouvez pourriez peut peuvent doit doivent devez devrait faut faudra convient votre vos notre nos leur leurs lui on ils elles celui celle ceux celles cela ceci dont qu "
        + "car parce puisque afin lors lorsque lorsqu quand fois pendant ainsi alors donc aussi également bien abord comme suivant suivante nécessaire appliqué appliquée opération manipulation assurant");
    // The words of any question.
    private static readonly HashSet<string> Common = Words(
        "comment quel quelle quels quelles quoi pourquoi peux peut faire resoudre resolu regler trouve trouver obtenir moi je ai me dois puis faut existe reparer parviens arrive manipulation "
        + "fonctionne fonctionner fonctionnait tenter depanner retrouver suivre lorsque lorsqu apres avant depuis chez collegue autres encore aussi alors plutot sinon pareil souci soucis "
        + "marche marcher marchait voir montre cherche corriger tout toute tous");
    // What only qualifies the object of a gesture, the machine of the person, and the kind of thing a name stands for: « le service IIS ».
    private static readonly HashSet<string> Machine = Words("poste ordinateur pc portable machine appareil équipement matériel concerné concernée concernés concernées");
    private static readonly HashSet<string> Wished = Words("rétablir résoudre corriger régler réparer restaurer retrouver récupérer débloquer dépanner accéder accès fonctionnement utiliser utilisé utilisée utilisation problème incident panne");
    private static readonly HashSet<string> Qualifying = Words(
        "existant existante actuel actuelle ancien ancienne nouveau nouvelle neuf neuve concerné concernée concernés concernées complet complète entier entière correct correcte "
        + "défectueux défectueuse endommagé endommagée corrompu corrompue bloqué bloquée bloqués bloquées lancé lancée lancés lancées manuellement proprement totalement entièrement complètement "
        + "dernier dernière version récent récente disponible poste ordinateur pc portable machine appareil équipement matériel "
        + "fichier fichiers carte cartes client service services réseau bloc cartouche programme programmes paramètre paramètres");

    // ----- The gestures -----------------------------------------------------------------------------------------------------------

    // Those a procedure may name, in the forms of a step, of a report and of its result. The second form is what an extract must hold.
    private static readonly (Regex Said, Regex Held)[] Families =
    [
        Family(@"(?:re|pre)?install(?:er|ez|e|ee|es|ees|ons|ation|ations|ant)", @"(?:re|pre)?install\w*|deploi\w*|deploy\w*|ajout\w*|mis(?:e|es)? en place|pouss(?:e|ee|es|ees|er)"),
        Family(@"desinstall\w*", @"desinstall\w*|supprim\w*|suppression\w*|retir\w*|enlev\w*|vir(?:e|ee|es|ees|er)"),
        Family(@"(?:redemarr|relanc|reboot)\w*", @"(?:redemarr|relanc|reboot|rallum)\w*|nouveau demarrage|arret\w* (?:puis|et) (?:re)?(?:demarr|lanc)\w*"),
        Family(@"(?:supprim|effac|purg|nettoy)\w*|suppression\w*|vid(?:er|ez|age|ange|ant)", @"(?:supprim|effac|purg|nettoy|retir|enlev|desinstall)\w*|suppression\w*|vid(?:er|ez|e|ee|es|ees|age|ange)|menage|vir(?:e|ee|es|ees|er)|flush\w*|clear"),
        Family(@"(?:remplac|substitu)\w*|chang(?:er|ez|ement|ements|ant)|redefin(?:ir|issez|ez)(?! le nom)", @"(?:remplac|substitu|modifi|echang|permut)\w*|swap\w*|chang(?:er|ez|e|ee|es|ees|ement|ements)|neuves?|neufs?(?! (?:secondes?|minutes?|heures?|jours?|semaines?|mois|ans|annees?|fois|postes?|personnes?|utilisateurs?|tickets?|essais?|tentatives?|cents?|mille)\b)"),
        // « Renoomez », « rénomemez »: the small models miss this verb more than any other, and so do the technicians.
        Family(@"ren+o+m\w+|donn(?:er|ez) un (?:autre|nouveau) nom|redefini(?:r|ssez) le nom", @"ren+o+m\w+|(?:nouveau|autre) nom|chang\w* (?:de |le |du )?nom"),
        Family(@"recre\w*|regener\w*|reconstru\w*|cre(?:er|ez|ation)(?! (?:une|l|cette) autorisation\b)", @"recre\w*|regener\w*|reconstru\w*|cre(?:er|ez|e|ee|es|ees|ation)|reimport\w*|remplac\w*|renomm\w*|refai\w*|refection|nouve(?:au|lle) (?:profil|compte|raccourci|session|regle|port|dossier|fichier|file|boite|connexion)"),
        Family(@"reinitialis\w*|remise a zero", @"reinitialis\w*|remise a zero|nouveau mot de passe|mot de passe (?:\w+ ){0,3}?(?:chang|modifi|redefini|regener)\w*|chang\w* (?:de |du |le )?mot de passe"),
        // « Ajoutez une autorisation pour le softphone » adds nothing that « autorisation du softphone » does not tell.
        Family(@"(?:ajout\w*|attribu(?:er|ez|tion|ant)|octro\w*)(?! (?:une|l|cette) autorisation\b)|affect(?:er|ez|ation)", @"(?:r?ajout|attribu|octro|affect|accord|integr|inscri)\w*|(?:droits?|acces|licences?) donne\w*|donn(?:e|er) (?:les? |l |la |une? )?(?:droits?|acces|licences?)|mis(?:e|es)? dans"),
        Family(@"desactiv\w*", @"(?:desactiv|decoch)\w*"),
        Family(@"(?:re)?activ(?:er|ez|ation|ant)", @"(?:re)?activ(?:er|ez|e|ee|es|ees|ation)|coch(?:er|ez|e|ee|es|ees)|mis(?:e|es)? en service|(?:pass|bascul)\w* en mode"),
        Family(@"(?:re)?configur(?:er|ez|ant)|reconfigur\w*|parametr(?:er|ez|age)|regl(?:er|ez|age)|modifi(?:er|ez|ant|cation|cations)|ajust(?:er|ez|ement)|corrig(?:er|ez)|(?:fixe[rz]|passe[rz]|porte[rz]|mett(?:ez|re)(?! a (?:\w+ )?jour))(?= (?:\w+ ){1,7}?a \d)", @"(?:re)?configur\w*|parametr\w*|regl\w*|modifi\w*|ajust\w*|corrig\w*|correction\w*|chang\w*|remplac\w*|(?:defini|bascul|redui|augment|choisi|selectionn|decoch)\w*|reduction|(?:forc|fix|coch)(?:er|ez|e|ee|es|ees)|passee? (?:en|sur)|passage (?:en|sur)"),
        Family(@"(?:mise|mises|mettre|mettez) a (?:\w+ )?jour|actualis(?:er|ez|ation)", @"(?:mise?|mises|mettre|mettez) a (?:\w+ )?jour|actualis\w*|(?:nouvelle|derniere) version|montee de version|mis(?:e|es)? a niveau|patch\w*|upgrad\w*"),
        Family(@"(?:res?)?synchronis(?:er|ez|ation|ant)", @"(?:res?)?synchronis\w*|remis(?:e|es)? a l heure|recal(?:er|ez|e|ee|age)"),
        Family(@"(?:re|de)?branch(?:er|ez|ement|ant)", @"(?:re|de)?branch\w*|recabl\w*|cabl(?:er|ez|ee|ees|age|ages)|(?:enfich|reinser|reconnect)\w*"),
        // « Puis reconnectez-vous » only opens the session again, and « le VPN se déconnecte » is what failed.
        Family(@"(?<!\bvous )(?:de|re)connect(?:er|ez)(?! vous\b)", @"(?<!\bse )(?:de|re)connect(?:er|ez|e|ee|es|ees)|(?:de|re)connexion|(?:re|de)?branch\w*|recabl\w*|(?:enfich|reinser)\w*|(?:ferm|reouv|rouv)\w* (?:\w+ ){0,4}?sessions?"),
        Family(@"(?:re)?import(?:er|ez|ation|ant)|(?:re|tele)charg(?:er|ez|ement)|reimport", @"(?:re)?import\w*|(?:re|tele)charg\w*"),
        Family(@"deverrouill\w*|debloqu\w*|deblocage", @"deverrouill\w*|debloqu\w*|deblocage"),
        Family(@"renouvel\w*", @"(?:renouvel|renew|prolong)\w*|nouveau certificat|certificat (?:\w+ ){0,3}?(?:refait|regener|reemis)\w*"),
        Family(@"(?:re)?associ(?:er|ez)|(?:re)?appair\w*|(?:re)?enrol\w*|jumel\w*", @"(?:re)?associ\w*|(?:re)?appair\w*|(?:re)?enrol\w*|jumel\w*"),
        Family(@"restaur(?:er|ez|ation)", @"(?:restaur|rollback|recuper)\w*|retour (?:arriere|a (?:l ancienne|la) version)"),
        Family(@"repar(?:er|ez|ation|ations)", @"repar(?!t)\w*"),
        Family(@"execut(?:er|ez)", @"execut\w*|lanc\w*|commande\w*"),
        Family(@"deplac(?:er|ez)|copi(?:er|ez)|migr(?:er|ez|ation)", @"(?:deplac|copi|migr|transfer|bascul)\w*")
    ];

    private static (Regex, Regex) Family(string said, string held) => (new(@"\b(?:" + said + @")\b", Options), new(@"\b(?:" + held + @")\b", Options));

    private static readonly Regex Split = new(@"(?<=[.;!?])\s+|\n", Options);
    private static readonly Regex Clause = new(@"[,:;]\s+|\s[–—-]\s", Options);
    private const string Fault = @"(?:erreurs?|problemes?|pannes?|echecs?|defauts?|incidents?|blocages?|coupures?|dysfonctionnements?|soucis?|anomalies?|symptomes?|bugs?)";
    private static readonly Regex Faulty = new(@"\b" + Fault + @" (?:\w+ )?(?:lors )?(?:de |d |du |des |a )(?:la |l |le |les |votre |son |sa )?$", Options);
    private static readonly Regex Mending = new(@"^(?:repar|corrig|regl|restaur)", Options);
    private static readonly Regex Mended = new(@"^ (?:(?:la|le|l|les|cette|ce|cet|ces|votre|vos|un|une|des|de|du|d) )*(?:\w+ )?" + Fault + @"\b", Options);
    private static readonly Regex Aim = new(@"\b(?:pour|perm(?:is|et|ettra|ettre|ettant|ettent) (?:de|d)) (?:(?:le|la|les|l|y|en|bien) )?$", Options);
    // « La synchronisation fonctionne de nouveau », « pour corriger la synchronisation », « le client de synchronisation »: the noun names what has to
    // work. « Synchronisation de l'heure » and « lancez une synchronisation » tell a gesture.
    private static readonly Regex Running = new(@"^(?: (?!(?:a|ont|et|puis)\b)\w+){0,3}? (?:fonctionn\w*|repren\w*|repris\w*|about\w*|(?:est|sont|etait|etaient|a ete|ont ete) (?:(?:de|a) nouveau |bien )?(?:retabli|operationnel|fonctionnel|possible|disponible|normal|corrig|repar|resolu|debloqu)\w*)\b", Options);
    private static readonly Regex Installed = new(@"\b(?:repar|supprim|nettoy|corrig|verifi|control)(?:er|ez) (?:l|la|votre|son|cette|une) $", Options);
    private static readonly Regex Manner = new(@"^ en \w+ant\b", Options);
    // Where the object of a gesture ends, what may come before it, and what the person owns.
    private static readonly Regex Until = new(
        @"\b(?:puis|ensuite|afin|pour|avant|apres|si|comme|lorsque|lorsqu|car|en \w+ant|et (?:de )?(?:verifi|control|redemand|confirm|test|essay)\w*)\b", Options);
    private static readonly Regex Linking = new(@"^(?: (?:ensuite|puis|alors|aussi|egalement|enfin|d abord))+\b", Options);
    private static readonly Regex Owned = new(@"\b(?:de|a|sur|dans|avec|depuis) (?:votre|vos|son|sa|ses|leurs?) (?:comptes?|sessions?|bureaux?)\b", Options);
    // « Le câble doit être rebranché » tells what to do as much as « rebranchez le câble ».
    private static readonly Regex Due = new(@"\b(?:doit|doivent|devra|devront|devrait|devraient) (?:(?:ensuite|donc|aussi|egalement|alors|d abord|bien|simplement|manuellement|correctement|completement) )*"
        + @"etre (?:(?:ensuite|donc|aussi|egalement|alors|d abord|bien|simplement|manuellement|correctement|completement) )*(?:(?<verb>\w{3,}?)ee?s?|(?<update>mis(?:e|es)?)(?= a (?:\w+ )?jour))\b", Options);
    // « Supprimez l'ancien raccourci et remplacez-le par la nouvelle adresse » is one gesture: the replacement.
    private static readonly Regex Swapped = new(
        @"\b(?:supprim|retir|enlev|effac)(?<end>er|ez) (?<what>(?:(?!et )\w+ ){1,12})et (?:(?:de )?(?:le|la|les) remplac(?:er|ez)|remplacez (?:le|la|les)) (?=par )", Options);
    private static readonly Regex Launched = new(@"\b(?:forc|lanc|relanc|effectu|proced|execut|demarr|fai|refai)\w* (?:(?:a|de) )?(?:la |une |cette )?(?:nouvelle |premiere )?$", Options);
    private static readonly Regex Opened = new(@"^(?:(?:apres|puis|et|ensuite|suite a|grace a) )?(?:la |une |cette )?$", Options);
    private static readonly Regex Applied = new(@"^ (?:(?:manuelle|complete|forcee|immediate) )?(?:de|du|des|d|avec|entre)\b", Options);
    private static readonly Regex Ongoing = new(@"^(?:de|d|ni|ou|et|pas|plus|jamais)\b", Options);
    private static readonly Regex Forbidding = new(@"\b(?:faut|doit|doivent|devez|convient|recommande) (?:pas|plus|jamais)\b|\bne (?:pas|plus|jamais) \w+er $", Options);
    private static readonly Regex Refusing = new(
        @"(?:\bne (?:pas|plus|jamais)(?: \w+)?|\bne?(?: \w+) (?:pas|jamais)(?: \w+){0,3}|\b(?:sans|ni|aucune?|evite[rz]|pas de|pas d|interdi\w*(?: de| d)?)(?: \w+)?) $", Options);
    private static readonly Regex Negated = new(@"\bne $", Options);
    private static readonly Regex NotAfter = new(@"^ (?:pas|plus|jamais)\b", Options);
    private static readonly Regex Failure = new(
        @"^(?: \w+){0,14}? (?:sans (?:succes|effet|resultat|amelioration)|n (?:a|ont|avait|avaient) (?:pas|rien)(?: ete)? (?:suffi|resolu|change|fonctionne|marche|donne|corrige|regle|suffisant)\w*|en echec|echou\w*)\b", Options);

    /// <summary>Whether a text tells a gesture at all. « Même correctif que le ticket #42 » does not.</summary>
    internal static bool DescribesGesture(string text) => Gestures(text, said: false).Any(g => !g.Refused);

    // Sentence by sentence: « ne pas redémarrer le service » and « relancer l’export » are two gestures of the same family.
    private static List<Gesture> Gestures(string text, bool said, bool advice = false)
    {
        var found = new List<Gesture>();
        var read = 0;
        foreach (var sentence in Split.Split(Full(text)))
        {
            read += 10000;
            var clauses = Clause.Split(sentence).Select(part => DashboardService.Normalize(part)).Where(part => part.Length > 0)
                .Select(part => said ? Swapped.Replace(Due.Replace(part, Order), "remplac${end} ${what}") : part).ToList();
            var folded = string.Join(' ', clauses);
            var starts = new List<int>();
            foreach (var clause in clauses) starts.Add(starts.Count == 0 ? 0 : starts[^1] + clauses[starts.Count - 1].Length + 1);
            var matches = Families.SelectMany((family, index) => (said ? family.Said : family.Held).Matches(folded)
                    .Select(m => (Start: m.Index, End: m.Index + m.Length, Family: index, Word: m.Value)))
                .OrderBy(m => m.Start).ThenBy(m => m.End).ThenBy(m => m.Family).ToList();
            if (matches.Count == 0) continue;
            var objects = Objects(folded).ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                // « L'erreur de synchronisation » is what failed, « réparer la panne » and « corriger le problème » are what the person asked for.
                // « Pour corriger la synchronisation, il faut… », « corriger en modifiant le nom »: the aim, the gesture is told beside it.
                if (Faulty.IsMatch(folded[..match.Start]) || Mending.IsMatch(match.Word)
                    && (Mended.IsMatch(folded[match.End..]) || Aim.IsMatch(folded[..match.Start]) || Manner.IsMatch(folded[match.End..]))) continue;
                var start = starts.Last(s => s <= match.Start);
                var close = starts.Where(s => s > match.Start).Select(s => s - 1).DefaultIfEmpty(folded.Length).First();
                if (match.Word is "synchronisation" or "actualisation" && (Running.IsMatch(folded[match.End..close]) || said && !Launched.IsMatch(folded[start..match.Start])
                    && !(Opened.IsMatch(folded[start..match.Start]) && Applied.IsMatch(folded[match.End..close])))) continue;
                // « Réparez l’installation d’Office » repairs it.
                if (said && match.Word == "installation" && Installed.IsMatch(folded[..match.Start])) continue;
                // « Aucun remplacement n’est documenté » advises nothing, « aucune solution, redémarrez » does.
                if (advice && !match.Word.EndsWith("er", StringComparison.Ordinal) && !match.Word.EndsWith("ez", StringComparison.Ordinal)) continue;
                var next = matches.Skip(i + 1).Where(m => m.Start >= match.End).Select(m => m.Start).DefaultIfEmpty(folded.Length).First();
                // « Si cela ne résout pas le problème, supprimez le profil »: a refusal ends with its clause. « Ne supprimez ni le profil, ni le
                // dossier » and « il ne faut pas supprimer le profil, redémarrer le poste » go on with it.
                var whole = Ongoing.IsMatch(folded[start..]) || start == match.Start && match.Word.EndsWith("er", StringComparison.Ordinal)
                    && Forbidding.IsMatch(folded[..start]) && !folded.StartsWith("si ", StringComparison.Ordinal);
                var before = folded[(whole ? 0 : start)..match.Start];
                var after = folded[match.End..next];
                var own = after[..Math.Clamp(close - match.End, 0, after.Length)];
                var opened = matches.Take(i).Where(m => m.End <= match.Start).Select(m => m.End).Append(start).Max();
                var advised = match.Word.EndsWith("er", StringComparison.Ordinal) || match.Word.EndsWith("ez", StringComparison.Ordinal) || match.Word.StartsWith("mett", StringComparison.Ordinal);
                found.Add(new(match.Family, Refusing.IsMatch(before) || Negated.IsMatch(before) && NotAfter.IsMatch(after) || Failure.IsMatch(after), objects,
                    advised ? own : "", folded[opened..match.Start], match.Word, own, read + match.Start));
            }
        }
        return found;
    }

    private static string Order(Match due) => due.Groups["update"].Success ? "mettre"
        : due.Groups["verb"].Value is { Length: > 0 } verb && verb != "vid" && Families.Any(f => f.Said.IsMatch(verb + "er")) ? verb + "er" : due.Value;

    private static (bool Acts, bool Partly, bool Held) Supported(Unit unit, IReadOnlyCollection<Gesture> support)
    {
        var said = Gestures(unit.Bare, said: true, advice: unit.Limit);
        var held = said.Count(gesture =>
        {
            int Shared(bool refused) => support.Where(g => g.Family == gesture.Family && g.Refused == refused)
                .Select(g => g.Objects.Count(gesture.Objects.Contains)).DefaultIfEmpty(-1).Max();
            var same = Shared(gesture.Refused);
            return same >= 0 && same >= Shared(!gesture.Refused);
        });
        return (said.Count > 0, held > 0, said.Count > 0 && held == said.Count);
    }
}
