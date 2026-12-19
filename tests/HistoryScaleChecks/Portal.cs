using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Web;
using Microsoft.Playwright;

// A simulated GLPI served through Playwright routes. It answers the requests the
// production readers really send: the native all-status list by pages of 1,000,
// the modification filter, title and description searches, the ID subset check,
// and ticket forms with their chronology. Nothing leaves the runner.
internal sealed class Portal
{
    internal const string Root = "https://glpi-fictif.example/glpi";
    internal const string List = Root + "/front/ticket.php";
    internal const int PageSize = 1000;
    private const string Header = "<div id='header_top' data-user-id='7'><span class='user-name'>tech.fictif</span> <span id='profile-selector'>Technicien</span> <span id='global_entity_select'>Entité racine (arborescence)</span></div>";
    private static readonly (string Key, string Label)[] Fields = [("1", "Titre"), ("2", "ID"), ("12", "Statut"), ("15", "Date d'ouverture"), ("19", "Dernière modification"), ("21", "Description")];

    private readonly int _total;
    // A lot serves one slice of the same corpus, under the same identifiers. The whole corpus is the slice from 1 to _total.
    private readonly int _first, _last;
    private readonly bool _log;
    private readonly string[] _titles;
    private readonly string[] _folded;
    private readonly byte[] _status;
    private readonly long[] _modified;
    private readonly bool[] _denied;
    private string[]? _descriptions;
    private readonly ConcurrentDictionary<int, Ticket> _changed = new();
    private readonly ConcurrentDictionary<int, byte> _removed = new();
    private readonly ConcurrentQueue<Func<Uri, int?>> _faults = new();
    private int _extra;

    internal long ListRequests, SyncPages, DeltaPages, SubsetQueries, Searches, Forms, Refused, Other, Faults;
    internal int Total => _last - _first + 1 + Volatile.Read(ref _extra) - _removed.Count;
    internal bool Offline { get; set; }
    // What each request asks for, in the order the application sends them: the offset of a page or the ticket of a form.
    internal Action<string, int>? Observed { get; set; }
    // A server failure that lasts until the scenario ends it.
    internal Func<Uri, bool>? Broken { get; set; }
    // Forms that GLPI lists and refuses to open, on top of the ones of the corpus.
    internal Func<int, bool>? Closed { get; set; }
    // Time a real server takes to build one page of 1,000 rows.
    internal int ListDelayMs { get; set; }
    internal object Counters() => new
    {
        listes = Interlocked.Read(ref ListRequests), pagesInventaire = Interlocked.Read(ref SyncPages), pagesModifications = Interlocked.Read(ref DeltaPages),
        verificationsParIdentifiants = Interlocked.Read(ref SubsetQueries), recherches = Interlocked.Read(ref Searches), fiches = Interlocked.Read(ref Forms),
        refus = Interlocked.Read(ref Refused), pannes = Interlocked.Read(ref Faults), autres = Interlocked.Read(ref Other)
    };

    internal Portal(int total, bool log, int first = 1, int last = 0)
    {
        _total = total; _log = log; _first = first; _last = last > 0 ? last : total;
        if (_first < 1 || _last < _first || _last > total) throw new ArgumentOutOfRangeException(nameof(first), $"Tranche {_first}-{_last} hors du corpus de {total} tickets.");
        _titles = new string[total + 1]; _folded = new string[total + 1];
        _status = new byte[total + 1]; _modified = new long[total + 1]; _denied = new bool[total + 1];
        Parallel.For(_first, _last + 1, id =>
        {
            var ticket = Corpus.Make(id, total);
            _titles[id] = ticket.Title; _folded[id] = Fold(ticket.Title); _status[id] = (byte)ticket.Status;
            _modified[id] = ticket.Modified.Ticks; _denied[id] = ticket.Denied;
        });
    }

    // What a complete and exact inventory must hold now, and how many of these forms the profile may not open.
    internal HashSet<int> Ids() => [.. Served().Where(id => !_removed.ContainsKey(id))];
    internal int Refusals() => Enumerable.Range(_first, _last - _first + 1).Count(id => _denied[id] && !_removed.ContainsKey(id));
    private IEnumerable<int> Served() => Enumerable.Range(_first, _last - _first + 1).Concat(Enumerable.Range(_total + 1, Volatile.Read(ref _extra)));

    internal Ticket? Get(int id)
    {
        if (id < 1 || _removed.ContainsKey(id)) return null;
        if (_changed.TryGetValue(id, out var changed)) return changed;
        return id >= _first && id <= _last ? Corpus.Make(id, _total) : null;
    }

    // Changes made on the simulated server after the first inventory.
    internal void Touch(int id, string text)
    {
        var ticket = Get(id) ?? throw new ArgumentOutOfRangeException(nameof(id));
        var now = DateTime.UtcNow;
        _changed[id] = ticket with { Modified = now, Timeline = [.. ticket.Timeline, new("followup", now, "Technicien 01", text)] };
    }

    internal int Append(string title, string description)
    {
        var id = _total + Interlocked.Increment(ref _extra);
        var now = DateTime.UtcNow;
        _changed[id] = new(id, title, 1, 0, now, now, "Demandeur 0001", description, [], [], Outcome.Open, "ajout", "", false);
        return id;
    }

    internal void Remove(int id) => _removed[id] = 0;
    // A ticket taken back from the bin shifts every later row by one.
    internal void Restore(int id) => _removed.TryRemove(id, out _);
    // One-shot server faults: the function returns an HTTP status for the request it wants to break.
    internal void Fault(Func<Uri, int?> fault) => _faults.Enqueue(fault);

    internal static string Fold(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark) builder.Append(char.ToLowerInvariant(letter));
        return builder.ToString();
    }

    private static string H(string text) => WebUtility.HtmlEncode(text);
    private string Title(int id) => id <= _total && !_changed.ContainsKey(id) ? _titles[id] : Get(id)!.Title;
    private int Status(int id) => id <= _total && !_changed.ContainsKey(id) ? _status[id] : Get(id)!.Status;
    private long Modified(int id) => id <= _total && !_changed.ContainsKey(id) ? _modified[id] : Get(id)!.Modified.Ticks;

    private string Description(int id)
    {
        if (id > _total || _changed.ContainsKey(id)) return Fold(Get(id)!.Description);
        var all = _descriptions;
        if (all is null)
        {
            all = new string[_total + 1];
            Parallel.For(1, _total + 1, index => all[index] = Fold(Corpus.Make(index, _total).Description));
            _descriptions = all;
        }
        return all[id];
    }

    internal async Task HandleAsync(IRoute route)
    {
        var request = route.Request;
        var uri = new Uri(request.Url);
        if (uri.Host != "glpi-fictif.example" || Offline)
        {
            Interlocked.Increment(ref Other);
            if (Offline) Observed?.Invoke("coupure", 0);
            await route.AbortAsync();
            return;
        }
        if (Broken is { } broken && broken(uri))
        {
            Interlocked.Increment(ref Faults);
            Observed?.Invoke("panne", 0);
            await route.FulfillAsync(new() { Status = 500, ContentType = "text/html; charset=utf-8", Body = "<html><body>Erreur simulée.</body></html>" });
            return;
        }
        foreach (var fault in _faults)
        {
            if (fault(uri) is not { } status) continue;
            // Each fault is consumed by the first request it matches.
            var kept = _faults.Where(item => !ReferenceEquals(item, fault)).ToArray();
            while (_faults.TryDequeue(out _)) { }
            foreach (var item in kept) _faults.Enqueue(item);
            Interlocked.Increment(ref Faults);
            await route.FulfillAsync(new() { Status = status, ContentType = "text/html; charset=utf-8", Body = "<html><body>Erreur simulée.</body></html>" });
            return;
        }
        var path = uri.AbsolutePath;
        if (path == "/glpi/front/ticket.php" && request.Method == "GET")
        {
            Interlocked.Increment(ref ListRequests);
            if (ListDelayMs > 0) await Task.Delay(ListDelayMs);
            await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = ListPage(uri) });
        }
        else if (path == "/glpi/front/ticket.form.php" && request.Method == "GET")
        {
            var query = HttpUtility.ParseQueryString(uri.Query);
            var ticket = int.TryParse(query["id"], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? Get(id) : null;
            if (ticket is null || ticket.Denied || Closed?.Invoke(id) == true)
            {
                Interlocked.Increment(ref Refused);
                Observed?.Invoke("refus", id);
                await route.FulfillAsync(new() { Status = 403, ContentType = "text/html; charset=utf-8", Body = "<html><body>" + Header + "<div class='center error'>Accès refusé</div></body></html>" });
                return;
            }
            Interlocked.Increment(ref Forms);
            Observed?.Invoke("fiche", id);
            await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = FormPage(ticket) });
        }
        else if (path == "/glpi/ajax/search.php" && request.Method == "POST")
        {
            var form = HttpUtility.ParseQueryString(request.PostData ?? "");
            await route.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = Operator(0, form["field"] ?? "12", "") + ValueControl(0, form["field"] ?? "12", "") });
        }
        else { Interlocked.Increment(ref Other); await route.AbortAsync(); }
    }

    private sealed record Criterion(string Field, string Operator, string Value, string Link);

    private static string Select(string name, string selected, IEnumerable<(string Key, string Label)> options, string id = "") =>
        "<select " + (id.Length > 0 ? "id='" + id + "' " : "") + "name='" + H(name) + "'>" + string.Concat(options.Select(option =>
            "<option value='" + H(option.Key) + "'" + (option.Key == selected ? " selected" : "") + ">" + H(option.Label) + "</option>")) + "</select>";

    private static string Operator(int index, string field, string requested)
    {
        // GLPI labels its number operator "est" whether it submits "equals" or "contains".
        var usual = field switch { "1" or "21" => ("contains", "contient"), "15" or "19" => ("lessthan", "avant"), _ => ("equals", "est") };
        var chosen = requested.Length == 0 || requested == usual.Item1 ? usual : field == "2" && requested == "contains" ? ("contains", "est") : (requested, requested);
        return Select($"criteria[{index}][searchtype]", chosen.Item1, [chosen]);
    }

    private static string ValueControl(int index, string field, string value) => field == "12"
        ? Select($"criteria[{index}][value]", value.Length == 0 ? "notold" : value,
            new[] { ("notold", "Non clos"), ("old", "Résolus et clos"), ("all", "Tous") }.Concat(Enumerable.Range(1, 6).Select(code => (code.ToString(CultureInfo.InvariantCulture), Corpus.StatusLabels[code]))))
        : "<input type='text' name='criteria[" + index + "][value]' value='" + H(value) + "'>";

    private Func<int, bool> Test(Criterion criterion)
    {
        var value = criterion.Value;
        switch (criterion.Field)
        {
            case "12":
                if (value == "all") return _ => true;
                if (value == "notold") return id => Status(id) <= 4;
                if (value == "old") return id => Status(id) >= 5;
                return int.TryParse(value, out var code) ? id => Status(id) == code : _ => false;
            case "1": { var term = Fold(value); return id => (id <= _total && !_changed.ContainsKey(id) ? _folded[id] : Fold(Title(id))).Contains(term, StringComparison.Ordinal); }
            case "21": { var term = Fold(value); return id => Description(id).Contains(term, StringComparison.Ordinal); }
            case "2": return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var wanted) ? id => id == wanted : _ => false;
            case "19":
                return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var before) ? id => Modified(id) < before.Ticks : _ => false;
            case "15":
                return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var opened) ? id => (Get(id)?.Created ?? DateTime.MaxValue) < opened : _ => false;
            default: return _ => false;
        }
    }

    private string ListPage(Uri uri)
    {
        var query = HttpUtility.ParseQueryString(uri.Query);
        var criteria = new List<Criterion>();
        for (var index = 0; query[$"criteria[{index}][field]"] is { } field; index++)
            criteria.Add(new(field, query[$"criteria[{index}][searchtype]"] ?? "", query[$"criteria[{index}][value]"] ?? "", query[$"criteria[{index}][link]"] ?? ""));
        if (criteria.Count == 0) criteria.Add(new("12", "equals", "notold", ""));
        var start = int.TryParse(query["start"], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

        if (criteria.All(item => item.Field == "2")) { Interlocked.Increment(ref SubsetQueries); Observed?.Invoke("identifiants", criteria.Count); }
        else if (criteria[0] is { Field: "12", Value: "all" } && criteria.Count == 1) { Interlocked.Increment(ref SyncPages); Observed?.Invoke("inventaire", start); }
        else if (criteria.Any(item => item.Field == "19")) { Interlocked.Increment(ref DeltaPages); Observed?.Invoke("modifications", start); }
        else if (criteria.Any(item => item.Field is "1" or "21")) { Interlocked.Increment(ref Searches); Observed?.Invoke("recherche", start); }

        var page = new List<int>(Math.Min(PageSize, 64));
        var count = 0;
        if (criteria.All(item => item.Field == "2"))
        {
            foreach (var id in criteria.Select(item => int.TryParse(item.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var wanted) ? wanted : 0)
                .Where(candidate => Get(candidate) is not null).Distinct().Order())
                if (count++ >= start && page.Count < PageSize) page.Add(id);
        }
        else if (criteria.Count == 1 && criteria[0] is { Field: "12", Value: "all" } && _removed.IsEmpty)
        {
            count = Total;
            page.AddRange(Served().Skip(start).Take(PageSize));
        }
        else
        {
            var tests = criteria.Select(Test).ToArray();
            foreach (var id in Served())
            {
                if (_removed.ContainsKey(id)) continue;
                var keep = tests[0](id);
                for (var index = 1; index < tests.Length; index++)
                    keep = criteria[index].Link switch
                    {
                        "OR" => keep || tests[index](id),
                        "AND NOT" => keep && !tests[index](id),
                        "OR NOT" => keep || !tests[index](id),
                        _ => keep && tests[index](id)
                    };
                if (keep && count++ >= start && page.Count < PageSize) page.Add(id);
            }
        }

        var controls = new StringBuilder();
        for (var index = 0; index < criteria.Count; index++)
        {
            var item = criteria[index];
            var known = Fields.Any(field => field.Key == item.Field) ? Fields : [.. Fields, (item.Field, "Champ " + item.Field)];
            controls.Append(Select($"criteria[{index}][field]", item.Field, known, index == 0 ? "criterion-field" : ""));
            if (index > 0) controls.Append(Select($"criteria[{index}][link]", item.Link.Length == 0 ? "AND" : item.Link, [("AND", "Et"), ("OR", "Ou"), ("AND NOT", "Et pas"), ("OR NOT", "Ou pas")]));
            if (index == 0) controls.Append("<span id='criterion-value'>");
            controls.Append(Operator(index, item.Field, item.Operator)).Append(ValueControl(index, item.Field, item.Value));
            if (index == 0) controls.Append("</span>");
        }
        var rows = new StringBuilder(page.Count * 160);
        foreach (var id in page)
        {
            var ticket = id > _total || _changed.ContainsKey(id) ? Get(id)! : null;
            rows.Append("<tr><td><a href='ticket.form.php?id=").Append(id).Append("'>").Append(H(ticket?.Title ?? _titles[id])).Append("</a></td><td>")
                .Append(H(Corpus.StatusLabels[ticket?.Status ?? _status[id]])).Append("</td><td>")
                .Append(Corpus.Stamp(ticket?.Created ?? Corpus.CreatedAt(id))).Append("</td><td>")
                .Append(Corpus.Stamp(ticket?.Modified ?? new DateTime(_modified[id]))).Append("</td></tr>");
        }
        const string change = "<script>document.getElementById('criterion-field').addEventListener('change',async e=>{document.getElementById('criterion-value').innerHTML=await(await fetch('/glpi/ajax/search.php',{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded'},body:'action=display_searchoption&field='+encodeURIComponent(e.target.value)+'&itemtype=Ticket'})).text()})</script>";
        return "<!doctype html><html lang='fr'><head><meta charset='utf-8'><title>Tickets - GLPI</title></head><body>" + Header
            + "<a href='/glpi/front/logout.php'>Déconnexion</a>"
            + "<form name='searchformticket' class='search-form-container' method='get' action='ticket.php'>" + controls
            + "<input type='hidden' name='is_deleted' value='0'><input type='hidden' name='as_map' value='0'><input type='hidden' name='browse' value='0'>"
            + "<a class='search-reset' href='ticket.php?reset=reset'>Vider</a></form>"
            + $"<form data-search-itemtype='Ticket' data-start='{start}' data-count='{count}' data-limit='{PageSize}'>"
            + "<table class='search-results'><thead><tr><th data-searchopt-id='1'>Titre</th><th data-searchopt-id='12'>Statut</th><th data-searchopt-id='15'>Date d'ouverture</th><th data-searchopt-id='19'>Dernière modification</th></tr></thead><tbody>"
            + rows + "</tbody></table></form>" + change + "</body></html>";
    }

    private static string Item(string kind, DateTime at, string author, string text) =>
        "<div class='h_item' data-visibility='public'><div class='h_info'><div class='h_date'>" + at.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
        + "</div><div class='h_user'><span class='h_user_name'>" + H(author) + "</span></div></div><div class='h_content " + kind
        + "'><div class='displayed_content'><div class='rich_text_container'><p>" + H(text) + "</p></div></div></div></div>";

    private string FormPage(Ticket ticket)
    {
        var timeline = new StringBuilder(Item("ITILContent", ticket.Created, ticket.Requester, ticket.Description));
        foreach (var entry in ticket.Timeline)
            timeline.Append(Item(entry.Kind switch { "task" => "ITILTask", "solution" => "ITILSolution", _ => "ITILFollowup" }, entry.At, entry.Author, entry.Text));
        var log = "";
        if (_log && ticket.Log.Count > 0)
            log = "<h2>Historique</h2><table class='tab_cadre_fixehov'><thead><tr><th>Date</th><th>Utilisateur</th><th>Modification</th></tr></thead><tbody>"
                + string.Concat(ticket.Log.Select(entry => "<tr><td>" + entry.At.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) + "</td><td>" + H(entry.Author) + "</td><td>" + H(entry.Text) + "</td></tr>"))
                + "</tbody></table>";
        return "<!doctype html><html lang='fr'><head><meta charset='utf-8'><title>Ticket - GLPI</title></head><body>" + Header
            + "<a href='/glpi/front/logout.php'>Déconnexion</a><div id='itil-form' role='tabpanel'><form name='form' action='ticket.form.php?id=" + ticket.Id + "'>"
            + "<input type='hidden' name='id' value='" + ticket.Id + "'><label for='name'>Titre</label><input id='name' name='name' value='" + H(ticket.Title) + "'></form>"
            + "<div class='timeline_history'>" + timeline + "</div>" + log + "</div></body></html>";
    }
}
