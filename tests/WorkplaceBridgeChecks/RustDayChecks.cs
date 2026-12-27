#if GLPI_PILOT_RUST
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using static WorkAssert;

internal static partial class RustDesktopChecks
{
    private static Task Day()
    {
        var now = new DateTimeOffset(2026, 12, 27, 8, 30, 0, TimeSpan.FromHours(1));
        var utc = now.ToUniversalTime();
        DateTimeOffset?[] times = [null, utc.AddTicks(-1), now.ToOffset(TimeSpan.FromHours(-5)), utc.AddTicks(1)];
        bool?[] states = [null, false, true];
        var cases = (from mine in new[] { false, true }
                     from active in states
                     from options in Enumerable.Range(0, 8)
                     from reminder in times
                     from ack in times
                     from snooze in times
                     select (mine, active, saved: (options & 1) != 0, p: new PersonalTicket {
                         Pinned = (options & 2) != 0, QueueOrder = (options & 4) != 0 ? 0 : null,
                         ReminderAt = reminder, ReminderAcknowledgedAt = ack, SnoozedUntil = snooze
                     })).ToArray();
        foreach (var scope in Enumerable.Range(0, 7))
        {
            var expected = new List<(int Row, bool Due)>();
            for (int i = 0; i < cases.Length; ++i)
            {
                var (mine, active, saved, p) = cases[i];
                bool snoozed = p.SnoozedUntil > now;
                bool due = p.ReminderAt <= now && (!p.ReminderAcknowledgedAt.HasValue || p.ReminderAcknowledgedAt < p.ReminderAt) && !snoozed;
                if (scope switch
                {
                    1 => mine, 2 => p.QueueOrder.HasValue, 3 => p.Pinned, 4 => due, 5 => snoozed, 6 => saved,
                    _ => !snoozed && (p.QueueOrder.HasValue || due || mine && active != false || p.Pinned)
                }) expected.Add((i, due));
            }
            var actual = RustDesktop.Day(Enumerable.Range(0, cases.Length), i =>
                RustDesktop.DayFacts.From(cases[i].p, cases[i].mine, cases[i].active, cases[i].saved), scope, now, default);
            Check(expected.SequenceEqual(actual), $"Day scope {scope} mismatch");
        }
        return Task.CompletedTask;
    }

    private static Task Briefing()
    {
        var now = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        var before = now.AddDays(-1);
        var old = new PersonalDayObservation("key", "42", "Réseau", "Nouveau", "", false, null);
        var urgent = old with { Status = "En attente", Due = now.AddMinutes(-1).ToString("O"), Mine = true, Priority = 4 };
        var closed = urgent with { Key = "closed", Id = "43", Status = "Clos" };
        var appeared = urgent with { Key = "new", Id = "44", Due = "sans date", Priority = 3 };
        var previous = new[] { old, urgent, closed };
        var current = new[] { urgent, appeared, closed, urgent with { Key = "other", Id = "45", Due = now.ToString("O") } };
        void Compare(PersonalDayObservation[] observation, string scope, DateTimeOffset? at, bool complete)
        {
            var expected = TicketDailyBriefing.Build(previous, "source", before, observation, scope, before, at, now, complete);
            var actual = TicketDailyBriefing.Build(previous, "source", before, observation, scope, before, at, now, complete, RustDesktop.Briefing);
            Check(expected.Summary == actual.Summary && expected.Lines.SequenceEqual(actual.Lines), "Briefing mismatch");
        }
        Compare(current, "source", now, true);
        Compare(current, "other", now, false);
        Compare(current, "source", before.AddTicks(-1), true);
        Compare(current, "source", null, true);
        Compare([], "source", now, true);
        // Long quiet prefix followed by changes across two batch boundaries.
        var batch = Enumerable.Range(0, 5001).Select(i => old with { Key = "id" + i, Id = i.ToString() }).ToArray();
        foreach (var i in new[] { 511, 512, 1024, 4999, 5000 }) batch[i] = urgent with { Key = batch[i].Key, Id = batch[i].Id };
        Compare(batch, "source", before.ToOffset(TimeSpan.FromHours(-5)), false);
        Compare(Enumerable.Repeat(urgent, 1200).ToArray(), "source", now, true);
        return Task.CompletedTask;
    }
}
#endif
