using System.Globalization;

namespace GlpiPilot.Core;

/// <summary>What BGE actually did for one question. Creating a vector is preparation; only comparing it with a ticket, a sheet or a
/// memory counts as using the search by meaning. The same instance follows tool calls and the usual path after a component fails.</summary>
internal sealed class RelaisMeaningRun
{
    private readonly object _gate = new();
    private readonly HashSet<string> _tickets = new(StringComparer.Ordinal), _sheets = new(StringComparer.Ordinal), _memory = new(StringComparer.Ordinal), _documents = new(StringComparer.Ordinal);
    private bool _attempted, _empty;
    private int _calls, _texts, _active;
    private string _fallback = "";
    private string _question = "";
    private byte[]? _questionVector;

    // This cache belongs to one turn. Reuse only the exact input the local model saw,
    // never a related query, a reformulated question or a vector from another turn.
    internal void RememberQuestion(string text, byte[] vector) => Change(() => { _question = text; _questionVector = vector; });

    internal byte[]? QuestionVector(IReadOnlyList<string> texts)
    {
        lock (_gate) return texts.Count == 1 && texts[0] == _question ? _questionVector : null;
    }

    internal Action<RelaisComponent>? Changed { get; set; }
    internal RelaisComponent View { get { lock (_gate) return Snapshot(); } }

    internal void Starting() => Change(() => { _attempted = true; _calls++; _active++; });
    internal void Prepared(int texts) => Change(() => { _texts += texts; _active = Math.Max(0, _active - 1); });
    internal void Unavailable(string reason, bool pending = false) => Change(() =>
    {
        _attempted = true;
        if (pending) _active = Math.Max(0, _active - 1);
        _fallback = reason;
    });
    internal void Tickets(IEnumerable<string> keys) => Compared(_tickets, keys);
    internal void Sheets(IEnumerable<string> keys) => Compared(_sheets, keys);
    internal void Memory(IEnumerable<string> keys) => Compared(_memory, keys);
    internal void Documents(IEnumerable<string> keys) => Compared(_documents, keys);

    private void Compared(HashSet<string> target, IEnumerable<string> keys) => Change(() =>
    {
        _attempted = true;
        var found = keys.ToList();
        if (found.Count == 0) _empty = true;
        else target.UnionWith(found);
    });

    private RelaisComponent Snapshot()
    {
        var used = _tickets.Count + _sheets.Count + _memory.Count + _documents.Count > 0;
        var compared = new[] { Count(_tickets.Count, "ticket", "tickets"), Count(_sheets.Count, "fiche intégrée", "fiches intégrées"), Count(_memory.Count, "souvenir", "souvenirs"), Count(_documents.Count, "document", "documents") }
            .Where(text => text.Length > 0);
        var detail = used ? "BGE a comparé le sens de votre demande avec " + string.Join(", ", compared) + "." : "";
        string state;
        if (_active > 0) { state = "working"; detail = "BGE prépare la recherche par le sens."; }
        else if (_fallback.Length > 0)
        {
            state = "fallback";
            detail = (detail.Length > 0 ? detail + " " : "") + _fallback + " La recherche continue avec les mots.";
        }
        else if (used) state = "used";
        else if (_empty) { state = "fallback"; detail = "BGE a préparé la demande, mais aucun contenu indexé n’est prêt pour cette recherche. Les mots sont utilisés."; }
        else
        {
            state = "skipped";
            detail = _questionVector is not null ? "BGE a préparé le vecteur de la question. Aucune comparaison avec des sources n’a eu lieu."
                : _attempted ? "BGE a préparé des textes. Aucune comparaison avec des sources n’a eu lieu."
                : "Cette demande n’a pas utilisé la recherche par le sens.";
        }
        return new(state, detail, Calls: _calls, Texts: _texts, Tickets: _tickets.Count, Sheets: _sheets.Count, Memory: _memory.Count, Documents: _documents.Count);
    }

    private static string Count(int count, string one, string many) => count == 0 ? "" : count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            // Tool calls may overlap: publish in the order of the evidence. A closed page never interrupts a search.
            try { Changed?.Invoke(Snapshot()); }
            catch (Exception) { }
        }
    }
}
