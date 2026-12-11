using System.Globalization;

namespace GlpiPilot.Core;

/// <summary>What the reranker actually did for one question, shared by every search of the question: how many searches it was given, how
/// many sources it ordered, and why it kept the order of a search when it did. A stopped question leaves it working, for the turn to mark.
/// A score orders sources; it proves nothing and gives no right.</summary>
internal sealed class RelaisRankRun
{
    private readonly object _gate = new();
    private int _calls, _ordered, _texts, _active;
    private string _kept = "";

    internal Action<RelaisComponent>? Changed { get; set; }
    internal RelaisComponent View { get { lock (_gate) return Snapshot(); } }

    internal void Starting() => Change(() => { _calls++; _active++; });
    internal void Ranked(int texts) => Change(() => { _active = Math.Max(0, _active - 1); _ordered++; _texts += texts; });
    internal void Kept(string reason) => Change(() => { _active = Math.Max(0, _active - 1); _kept = reason; });
    /// <summary>Asked for, but not possible for this question. A search already given to the reranker in the same question keeps its account.</summary>
    internal void Unavailable() => Change(() =>
    {
        if (_calls == 0) _kept = "Le reclasseur n’est pas disponible pour cette question : poids absents, moteur résident indisponible ou poste autre que Windows x64.";
    });

    private RelaisComponent Snapshot()
    {
        string state, detail;
        if (_active > 0) (state, detail) = ("working", "Le reclasseur ordonne les sources trouvées.");
        else if (_kept.Length > 0)
            (state, detail) = ("fallback", _kept + (_ordered > 0 ? " L’ordre de la recherche est conservé pour les sources qu’il n’a pas classées." : " L’ordre de la recherche est conservé."));
        else if (_ordered > 0)
            (state, detail) = ("used", "Le reclasseur a ordonné " + _texts.ToString(CultureInfo.InvariantCulture) + " sources trouvées avant le choix de celles qui sont lues.");
        else (state, detail) = ("skipped", "Cette question n’a pas eu de sources à ordonner.");
        return new(state, detail, Calls: _calls, Texts: _texts);
    }

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            // A closed page never interrupts a search.
            try { Changed?.Invoke(Snapshot()); }
            catch (Exception) { }
        }
    }
}
