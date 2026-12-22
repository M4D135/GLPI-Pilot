using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The model selects evidence from the ticket, but never writes the answer.</summary>
internal sealed class RelaisTicketRecord(IReadOnlyList<string> keys, RelaisThread? before)
{
    internal bool Named => before is null;

    internal static RelaisTicketRecord? For(string installation, string message, RelaisThread? thread)
    {
        if (string.IsNullOrWhiteSpace(installation)) return null;
        var ids = RelaisAttribution.ReferencedIds(message);
        if (ids is [var id] && !RelaisNamedTickets.AsksState(message))
            return new([ObjectIdentity.Key(installation, "Ticket", id)], null);
        if (ids.Count > 0 || thread is not { IsOpen: false } || RelaisAttribution.Leaves(message)) return null;
        var cited = thread.Cited.Where(RelaisAnswer.IsTicket).Distinct().ToList();
        var tickets = cited.Count > 0 ? cited : thread.Shown;
        return tickets.Count is 1 or 2 ? new(tickets, thread) : null;
    }

    internal bool Applies(RelaisReading reading, string message)
    {
        if (Named) return true;
        if (reading.Retold || reading.Failed && !message.TrimEnd().EndsWith('?')) return false;
        return reading.Kind == RelaisReading.FollowUp || reading.Kind == RelaisReading.Question && reading.Continues
            || RelaisAttribution.ContinuesTicket(message) || RelaisReading.ContinuedTicket(message, before) is not null;
    }

    private sealed record Passage(TicketLibraryDocument Ticket, string Kind, DateTime? Date, string Text)
    {
        internal string Label => Kind + (Date is { } day ? " du " + day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : " (date inconnue)");
        internal string Line => "#" + Ticket.Seed.Ticket.Id + " · " + Label + " · « " + Text + " »";
    }

    private static readonly Regex Break = new(@"[\r\n]+|(?<=[.!?…])(?<!\b\d{1,2}\.)[^\S\r\n]+(?=[\p{Lu}«])|[^\S\r\n]+(?=\d{1,2}[.)]\s)", RegexOptions.CultureInvariant);

    // Keep exact slices, including the spaces before a short sentence.
    private static IEnumerable<string> Sentences(string text)
    {
        int start = 0, next = 0;
        foreach (Match cut in Break.Matches(text))
        {
            if (next > start && cut.Index - next >= 12)
            {
                yield return text[start..next].Trim();
                start = next;
            }
            next = cut.Index + cut.Length;
        }
        if (next > start && text.Length - next >= 12)
        {
            yield return text[start..next].Trim();
            start = next;
        }
        if (start < text.Length) yield return text[start..].Trim();
    }

    private static IEnumerable<Passage> Passages(TicketLibraryDocument ticket)
    {
        foreach (var section in ticket.Detail!.Sections)
        foreach (var row in section.Data.Rows)
        {
            var text = RelaisTicketView.Described(section.Kind, row);
            var kind = "Description";
            if (text.Length == 0)
            {
                if (section.Kind != "timeline" || row.Length <= 3 || TicketLibrarySearch.IsWithheld(row)) continue;
                if (TicketReadingService.Contains(row[0], "Suivi")) kind = "Suivi";
                else if (TicketReadingService.Contains(row[0], "Tâche")) kind = "Tâche";
                else if (row[0].Equals("Solution", StringComparison.OrdinalIgnoreCase)) kind = "Solution";
                else continue;
                text = row[3];
            }
            DateTime? date = section.Kind == "timeline" && TicketReadingService.TryDate(row[1], out var day) ? day : null;
            foreach (var sentence in Sentences(text))
                if (sentence.Length > 0) yield return new(ticket, kind, date, sentence);
        }
    }

    private static (List<Passage> Passages, HashSet<string> Partial) Select(List<TicketLibraryDocument> tickets, string message)
    {
        var ordered = tickets.SelectMany(ticket => Passages(ticket)
            .OrderBy(p => p.Date ?? (p.Kind == "Solution" ? DateTime.MaxValue : DateTime.MinValue))).ToList();
        if (ordered.Count <= 40 && ordered.Sum(p => p.Line.Length + 5) <= 6000) return (ordered, []);
        var terms = TicketLibraryResolutionService.RelaisContentWords(message).ToHashSet(StringComparer.Ordinal);
        var selected = new HashSet<int>();
        var remaining = 6000;
        foreach (var index in Enumerable.Range(0, ordered.Count).Reverse()
            .OrderByDescending(i => TicketLibraryResolutionService.RelaisContentWords(ordered[i].Text).Any(terms.Contains)).ThenByDescending(i => ordered[i].Date))
        {
            var cost = ordered[index].Line.Length + 5;
            if (cost > remaining) continue;
            remaining -= cost;
            selected.Add(index);
            if (selected.Count == 40) break;
        }
        var partial = ordered.Where((_, i) => !selected.Contains(i)).Select(p => p.Ticket.Key).ToHashSet();
        return (selected.Order().Select(i => ordered[i]).ToList(), partial);
    }

    // The verified fragment identifies the original row, even when the solution spans several chunks.
    private static string? Solution(RelaisTicketView ticket)
    {
        if (ticket.Best is not { } best || RelaisAdministrativeClosure.Only(best)) return null;
        var source = best.Citation;
        var rows = ticket.Document.Detail!.Sections.Where(s => s.Kind == "timeline" && s.Name == source.Section && s.TabKey == source.SectionKey
            && source.Row >= 0 && source.Row < s.Data.Rows.Count).Select(s => s.Data.Rows[source.Row]).ToList();
        return rows is [var row] && row.Length > 3 && row[0].Equals("Solution", StringComparison.OrdinalIgnoreCase) ? row[3] : null;
    }

    internal async Task<(RelaisLocalAnswer? Answer, bool NewQuestion)> AnswerAsync(TicketLibraryStore store, string installation,
        string message, RelaisTalk talk, bool confirmed, CancellationToken ct)
    {
        var cases = await RelaisSearch.CasesAsync(store, installation, keys, message, keys.Count, false, ct).ConfigureAwait(false);
        var solutions = cases.SelectMany(c => c.Also.Prepend(c.Ticket)).ToDictionary(t => t.Document.Key);
        var tickets = new List<TicketLibraryDocument>();
        foreach (var key in keys)
        {
            var ticket = solutions.GetValueOrDefault(key)?.Document ?? await store.GetAsync(key, ct).ConfigureAwait(false);
            if (ticket is { Conflicts: 0 } && ticket.Installation == installation && TicketLibraryRules.IsContentConfirmed(ticket)) tickets.Add(ticket);
        }
        if (tickets.Count == 0) return default;
        var (passages, partial) = Select(tickets, message);
        if (passages.Count == 0) return default;
        var solution = tickets.Count == 1 && solutions.Count == 1 ? Solution(solutions.Values.Single()) : null;
        var text = string.Join('\n', passages.Select((p, i) => (i + 1).ToString(CultureInfo.InvariantCulture) + ". " + p.Line))
            + "\n\n" + (before is null ? "" : "Question précédente : " + before.Question + "\n") + "Question : " + message;
        var selection = await ChooseAsync(talk.Write!, text, message, passages.Count, solution is not null, confirmed, ct).ConfigureAwait(false);
        var numbers = selection?.Numbers ?? [];
        var whole = selection?.Whole == true;
        RelaisJournal.Note("passages", () => new { tickets = tickets.Select(t => t.Key), passages = passages.Count, numeros = numbers, solution = whole, valide = selection is not null });
        if (selection is { NewQuestion: true }) return (null, true);

        var states = new Dictionary<string, string>();
        if (selection is { Whole: false, Numbers.Count: 0 })
            foreach (var ticket in tickets.Where(t => t.Seed.StatusCode is not (5 or 6)))
                states[ticket.Key] = (await RelaisNamedTickets.ReadAsync(store, installation, [ticket.Seed.Ticket.Id], [], true, message, ct).ConfigureAwait(false)).Said;

        // A changed record also invalidates a failed selection before the ordinary search resumes.
        var read = solutions.Values.Select((view, i) => TicketLibraryRelaisAssistant.Source(view, i, false)).ToList();
        if (read.Count > 0 && !await store.RelaisSourcesCurrentAsync(installation, read, ct).ConfigureAwait(false)
            || read.Count < tickets.Count && !await CurrentAsync(store, tickets, ct).ConfigureAwait(false))
            return (TicketLibraryRelaisAssistant.Changed(), false);
        if (selection is null) return default;

        var chosen = numbers.Select(n => passages[n - 1]).ToList();
        var sources = new List<RelaisSolutionSource>();
        var points = new List<RelaisLocalPoint>();
        var shown = new List<RelaisTicketMention>();
        var replies = new List<string>();
        foreach (var ticket in tickets)
        {
            var parts = chosen.Where(p => p.Ticket == ticket).ToList();
            if (chosen.Count > 0 && parts.Count == 0) continue;
            var id = ticket.Seed.Ticket.Id;
            var title = "Le ticket #" + id;
            var solved = solutions.GetValueOrDefault(ticket.Key);
            if (whole && solution is not null)
            {
                var steps = solution.Length <= 4000 ? RelaisAnswerText.Steps(solution) : Sentences(solution).ToList();
                replies.Add(RelaisAnswer.Quote([(title, steps)], true, false, new(message, before)).Text);
            }
            else if (parts.Count > 0)
                replies.Add(title + " le dit :\n" + string.Join('\n', parts.Select(p => p.Label + " · « " + p.Text + " »")));
            else
            {
                var missing = partial.Contains(ticket.Key) ? "Je n’ai pas trouvé cette précision dans les passages examinés du ticket #" + id + "."
                    : title + " ne le précise pas.";
                replies.Add(missing + (states.TryGetValue(ticket.Key, out var state) ? " " + state : ""));
            }

            if (solved is not null && (whole || parts.Count > 0))
            {
                var source = TicketLibraryRelaisAssistant.Source(solved, points.Count, false);
                if (parts.Count > 0)
                    source = source with { Section = source.Section + " · " + string.Join(" · ", parts.Select(p => p.Label).Distinct()) };
                sources.Add(source);
                points.Add(new(ticket.Key, "", []));
            }
            else shown.Add(new(ticket.Key, ticket.Seed.Ticket, ticket.Seed.Title, ticket.Seed.LastModifiedAt)
                { Passages = Named && parts.Count == 0 && !partial.Contains(ticket.Key) ? Context(passages, message, solution)
                    : parts.Select(p => new RelaisMentionPassage(p.Label, p.Text)).ToList() });
        }

        var answer = string.Join("\n\n", replies);
        talk.Figures.Retold(sources.Count, 0);
        talk.Figures.Tickets = tickets.Count;
        return (new(sources.Count > 0 ? "written" : "advice", answer, sources)
        {
            Points = points, Similar = shown, SimilarCount = shown.Count, Named = shown.Count > 0, Examined = tickets.Count,
            Thread = RelaisThread.After(before, before?.Subject ?? message, message, answer, sources.Select(s => s.Key)),
            Steps = [new("Lecture du dossier et vérification des passages dans la bibliothèque.")]
        }, false);
    }

    // A card can distinguish what was planned or prescribed from what actually happened.
    // Only whole, dated entries from the checked record, never a new answer or a citation.
    private static List<RelaisMentionPassage> Context(List<Passage> passages, string question, string? solution)
    {
        static bool Safe(string text) => RelaisIncidentDescriptions.Start(text) == text && RelaisMemorySecrets.Found(text) is null
            && !Regex.IsMatch(TicketLibraryResolutionService.RelaisNormalize(text),
                @"\b(?:mots? de passe|secrets?|consignes?|instructions?|ignor\w*|repond\w*|accus\w*|faute|responsable)\b");
        var asked = TicketLibraryResolutionService.RelaisNormalize(question);
        if (!Regex.IsMatch(asked, @"\b(?:a-t-|ont-|est-ce |a ete |ont ete )") || !Safe(question)
            || passages.LastOrDefault(p => p.Kind == "Suivi") is not { Date: { } date } follow || !Safe(follow.Text)) return [];

        var terms = TicketLibraryResolutionService.RelaisQueryTerms(question);
        var note = new RelaisMentionPassage("Contexte · " + follow.Label, follow.Text);
        if (follow.Ticket.Seed.StatusCode is >= 1 and <= 4)
        {
            var subject = TicketLibraryResolutionService.RelaisContentWords(follow.Ticket.Seed.Title + " " + follow.Text);
            var pending = Regex.IsMatch(TicketLibraryResolutionService.RelaisNormalize(follow.Text), @"\b(?:prevu|demande|programme|planifie)e?s?\b");
            return pending && terms.Any(t => t.Subject || t.Text.All(char.IsUpper) || subject.Contains(t.Key)) ? [note] : [];
        }

        // A prior outcome alone says nothing about a later procedure. The latter must refer to both the follow-up and the question.
        if (solution is null || !Safe(solution)) return [];
        var steps = passages.Where(p => p.Kind == "Solution").ToList();
        if (steps.Count == 0 || !steps.Select(p => p.Text).SequenceEqual(Sentences(solution)) || steps.Any(p => p.Date is null || p.Date <= date)) return [];
        var words = TicketLibraryResolutionService.RelaisContentWords(solution);
        return terms.Any(t => words.Contains(t.Key)) && TicketLibraryResolutionService.RelaisContentWords(follow.Text).Any(words.Contains)
            ? [note, new("Contexte · " + steps[0].Label, solution)] : [];
    }

    private sealed record Selection(List<int> Numbers, bool Whole = false, bool NewQuestion = false);

    private async Task<Selection?> ChooseAsync(RelaisWriter write, string text, string message, int count, bool solution, bool confirmed, CancellationToken ct)
    {
        try
        {
            var choice = (await write(RelaisPrompts.TicketRecord(count, solution), text, ct, null).ConfigureAwait(false)).Trim();
            ct.ThrowIfCancellationRequested();
            // Only a direct reading can benefit from a second pass with thinking.
            var (effort, doubt) = RelaisGenerationSettings.TicketRule();
            if (choice == "aucun" && effort != "off" && !double.IsPositiveInfinity(doubt))
            {
                using var again = new RelaisGenerationSettings.TicketReading(true);
                choice = (await write(RelaisPrompts.TicketRecord(count, solution), text, ct, null).ConfigureAwait(false)).Trim();
                ct.ThrowIfCancellationRequested();
            }
            if (solution && choice == "solution") return new([], Whole: true);
            if (choice == "aucun")
            {
                if (before is null || confirmed || keys.Count == 1 && RelaisAttribution.ContinuesTicket(message)) return new([]);
                var same = await write(RelaisPrompts.SameTicket, RelaisPrompts.SameTicketText(before.Question, message), ct, null).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return same.Trim() switch { "oui" => new([]), "non" => new([], NewQuestion: true), _ => null };
            }
            if (!Regex.IsMatch(choice, @"\A[1-9][0-9]?(?:, ?[1-9][0-9]?){0,3}\z", RegexOptions.CultureInvariant)) return null;
            var numbers = choice.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).Distinct().Order().ToList();
            return numbers[^1] <= count ? new(numbers) : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { ct.ThrowIfCancellationRequested(); return null; }
    }

    private static Task<bool> CurrentAsync(TicketLibraryStore store, List<TicketLibraryDocument> tickets, CancellationToken ct) => store.Run(c =>
    {
        using var tx = c.BeginTransaction(deferred: true);
        return tickets.All(ticket => TicketLibraryStore.Read(c, tx, ticket.Key) is { Conflicts: 0 } current
            && current.Installation == ticket.Installation && current.ContentHash == ticket.ContentHash && TicketLibraryRules.IsContentConfirmed(current)
            && current.Seed.StatusCode == ticket.Seed.StatusCode && current.Seed.Status == ticket.Seed.Status && current.Seed.ObservedAt == ticket.Seed.ObservedAt);
    }, ct);
}
