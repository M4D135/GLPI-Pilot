using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

// What the assistant may not see while an examination question is asked: the ticket the question comes from, its copies, and every ticket
// opened after it. GLPI numbers its tickets in order, so a number is enough and no date is needed. Every door that gives a ticket back asks
// here, and the examination checks afterwards that nothing hidden came through. Without a veil nothing changes for anyone.
internal sealed class RelaisExamVeil : IDisposable
{
    private const string Function = "relais_veiled";
    private static readonly AsyncLocal<RelaisExamVeil?> Slot = new();
    private readonly RelaisExamVeil? _previous = Slot.Value;
    private readonly long _first;
    private readonly IReadOnlySet<string> _copies;
    private volatile bool _over;
    private int _met;

    internal RelaisExamVeil(string ticketId, IReadOnlySet<string> copies)
    {
        if (!long.TryParse(ticketId, NumberStyles.None, CultureInfo.InvariantCulture, out _first) || _first <= 0)
            throw new InvalidDataException("Numéro de ticket d’examen invalide.");
        _copies = copies;
        Slot.Value = this;
    }

    // Work started during the question keeps its context and may outlive it: once the question is over, nothing is hidden from it.
    private static RelaisExamVeil? Current => Slot.Value is { _over: false } veil ? veil : null;
    internal static bool Active => Current is not null;
    /// <summary>How many times a door met a hidden ticket: a figure of the report, never a number of ticket.</summary>
    internal int Met => Volatile.Read(ref _met);

    /// <summary>True for a ticket the current question may not see. A number that cannot be read is hidden: a doubt never reveals.</summary>
    internal static bool Hides(string ticketId) => Current is { } veil && veil.Covers(ticketId);

    /// <summary>The same question for a library key, which ends with the ticket number.</summary>
    internal static bool HidesKey(string key) => Current is { } veil && veil.Covers(key[(key.LastIndexOf(':') + 1)..]);

    internal bool Covers(string ticketId)
    {
        var hidden = !long.TryParse(ticketId, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number >= _first || _copies.Contains(ticketId);
        if (hidden) Interlocked.Increment(ref _met);
        return hidden;
    }

    /// <summary>A condition for a query that keeps only its first rows: hidden tickets must not take the place of visible ones.
    /// Empty without a veil, so that an ordinary question pays nothing.</summary>
    internal static string Filter(string keyColumn) => Active ? " AND " + Function + "(" + keyColumn + ")=0" : "";

    /// <summary>Makes <see cref="Filter"/> available on a connection opened during an examination question.</summary>
    internal static void Register(SqliteConnection connection)
    {
        if (Current is { } veil)
            connection.CreateFunction(Function, (string key) => veil.Covers(key[(key.LastIndexOf(':') + 1)..]) ? 1 : 0, isDeterministic: true);
    }

    public void Dispose()
    {
        _over = true;
        Slot.Value = _previous;
    }
}
