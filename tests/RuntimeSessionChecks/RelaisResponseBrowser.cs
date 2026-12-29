using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Playwright;

// Scripted DOM observations keep the real browser readers and scope checks in the path.
internal sealed class RelaisResponseBrowser
{
    internal BrowserService Service { get; } = new();
    internal List<RelaisPublicFaqHit> Faq { get; } = [];
    internal Func<string, RelaisPublicFaqHit, bool> FaqMatches { get; set; } = (_, _) => true;
    /// <summary>The knowledge base, as a technician finds it. A failure stands for a GLPI that does not answer.</summary>
    internal List<GlpiArticle> Articles { get; } = [];
    internal Exception? ArticleFailure { get; set; }
    /// <summary>What the person had typed in the search of the knowledge base, and what was put back there.</summary>
    internal string Typed { get; set; } = "";
    internal List<string> PutBack { get; } = [];
    internal Dictionary<string, (string Title, string Solution)> Tickets { get; } = new(StringComparer.Ordinal);
    /// <summary>The tickets of the list that are not settled yet, each with the lines that GLPI shows of it.</summary>
    internal Dictionary<string, string[][]> Pending { get; } = new(StringComparer.Ordinal);
    /// <summary>The whole treatment of a ticket, where its solution alone is not enough.</summary>
    internal Dictionary<string, ExtractionResult> Timelines { get; } = new(StringComparer.Ordinal);
    internal List<string> Events { get; } = [];
    internal bool SupportsDescription { get; init; }
    /// <summary>GLPI hides tickets from this account by a filter that it may not lift.</summary>
    internal bool Narrowed { get; init; }
    /// <summary>GLPI also proves which account reads: what is read can then be kept for the next questions.</summary>
    internal bool Recognized { get; init; }
    internal List<(string Field, string Value)> TextSearches { get; } = [];
    internal Func<string, Exception?>? ReadFailure { get; set; }
    internal string Scope { get; set; } = "scope-initial";
    private readonly IBrowserContext _context;
    private event EventHandler<IPage>? PageOpened;
    private readonly List<IPage> _pages = [];
    private string _faqSearch = "";

    internal RelaisResponseBrowser()
    {
        _context = CleanupForwarder.Create<IBrowserContext>(null!, (method, args) =>
        {
            if (method.Name == "add_Page") PageOpened += (EventHandler<IPage>?)args![0];
            if (method.Name == "remove_Page") PageOpened -= (EventHandler<IPage>?)args![0];
            if (method.Name.StartsWith("add_", StringComparison.Ordinal) || method.Name.StartsWith("remove_", StringComparison.Ordinal)) return (true, null);
            return method.Name switch
            {
                "get_Pages" => (true, _pages.Where(page => !page.IsClosed).ToArray()),
                "get_Browser" => (true, null),
                nameof(IBrowserContext.NewPageAsync) => (true, Task.FromResult(NewPage())),
                nameof(IBrowserContext.NewCDPSessionAsync) => (true, Task.FromException<ICDPSession>(new PlaywrightException("No browser behind this page."))),
                nameof(IBrowserContext.SetDefaultTimeout) or nameof(IBrowserContext.SetDefaultNavigationTimeout) => (true, null),
                nameof(IBrowserContext.CloseAsync) => (true, Task.WhenAll(_pages.Select(page => page.CloseAsync()))),
                _ => throw new InvalidOperationException("Unexpected context call: " + method.Name)
            };
        });
        Service.AttachForTesting(_context, SessionFixture.SourceA);
    }

    internal Task ConnectAsync(AppSettings settings) => Service.ConnectRelaisSupportAsync(settings, default);

    private IPage NewPage()
    {
        var address = "about:blank"; var closed = false; var searched = false; string? checkedScope = null;
        IPage page = null!;
        var events = new Dictionary<string, Delegate?>(StringComparer.Ordinal);
        var frame = CleanupForwarder.Create<IFrame>(null!, (method, args) =>
        {
            if (method.Name == nameof(IFrame.EvaluateAsync))
            {
                var argument = JsonSerializer.SerializeToElement(args!.Length > 1 ? args[1] : null);
                if (argument.ValueKind == JsonValueKind.Object && argument.TryGetProperty("mode", out _)) searched = true;
                return (true, Evaluate(method, args, address));
            }
            return method.Name switch
            {
                "get_Url" => (true, address),
                "get_IsDetached" => (true, false),
                "get_ParentFrame" => (true, null),
                "get_Page" => (true, page),
                _ => throw new InvalidOperationException("Unexpected frame call: " + method.Name)
            };
        });
        page = CleanupForwarder.Create<IPage>(null!, (method, args) =>
        {
            if (method.Name.StartsWith("add_", StringComparison.Ordinal))
            {
                var name = method.Name[4..]; events[name] = Delegate.Combine(events.GetValueOrDefault(name), (Delegate?)args![0]);
                return (true, null);
            }
            if (method.Name.StartsWith("remove_", StringComparison.Ordinal))
            {
                var name = method.Name[7..]; events[name] = Delegate.Remove(events.GetValueOrDefault(name), (Delegate?)args![0]);
                return (true, null);
            }
            switch (method.Name)
            {
                case "get_Url": return (true, address);
                case "get_IsClosed": return (true, closed);
                case "get_Context": return (true, _context);
                case "get_MainFrame": return (true, frame);
                case "get_Frames": return (true, new[] { frame });
                case nameof(IPage.OpenerAsync): return (true, Task.FromResult<IPage?>(null));
                case nameof(IPage.EvaluateAsync):
                    if (((string)args![0]!).Contains("JSON.stringify([controls,context])", StringComparison.Ordinal)) checkedScope = Scope;
                    return (true, Evaluate(method, args, address));
                case nameof(IPage.WaitForFunctionAsync): return (true, Task.FromResult(SearchHandle()));
                case nameof(IPage.CloseAsync):
                    if (!closed)
                    {
                        if (!searched && checkedScope is not null && new Uri(address).AbsolutePath.EndsWith("/front/ticket.php", StringComparison.Ordinal))
                            Events.Add("scope-check:" + checkedScope);
                        closed = true;
                        (events.GetValueOrDefault("Close") as EventHandler<IPage>)?.Invoke(page, page);
                    }
                    return (true, Task.CompletedTask);
                case nameof(IPage.GotoAsync):
                    address = (string)args![0]!;
                    var uri = new Uri(address);
                    var query = TicketReferenceResolver.ParseQuery(uri).ToDictionary(pair => pair.Key, pair => pair.Value);
                    if (uri.AbsolutePath.EndsWith("helpdesk.faq.php", StringComparison.Ordinal) && query.TryGetValue("contains", out var search)) _faqSearch = search;
                    if (uri.AbsolutePath.EndsWith("ticket.form.php", StringComparison.Ordinal))
                    {
                        var id = query["id"]; Events.Add("read:" + id);
                        if (ReadFailure?.Invoke(id) is { } error) return (true, Task.FromException<IResponse?>(error));
                    }
                    return (true, Task.FromResult<IResponse?>(null));
                default: throw new InvalidOperationException("Unexpected page call: " + method.Name);
            }
        });
        _pages.Add(page);
        PageOpened?.Invoke(_context, page);
        return page;
    }

    private IJSHandle SearchHandle() => CleanupForwarder.Create<IJSHandle>(null!, (method, _) => method.Name switch
    {
        nameof(IJSHandle.EvaluateAsync) => (true, Task.FromResult(_faqSearch)),
        nameof(IJSHandle.DisposeAsync) => (true, ValueTask.CompletedTask),
        _ => throw new InvalidOperationException("Unexpected search handle call: " + method.Name)
    });

    private object Evaluate(MethodInfo method, object?[]? args, string address)
    {
        var script = (string)args![0]!;
        if (!method.IsGenericMethod)
        {
            return Task.FromResult<JsonElement?>(null);
        }
        var argument = JsonSerializer.SerializeToElement(args.Length > 1 ? args[1] : null);
        object? value;
        if (script.Contains("account.flat(2)", StringComparison.Ordinal)) value = "support-identity";
        else if (script.Contains("JSON.stringify([controls,context])", StringComparison.Ordinal))
        {
            Events.Add("scope:" + Scope);
            value = Recognized && argument.TryGetProperty("observed", out var observed) && observed.ValueKind == JsonValueKind.True ? JsonSerializer.Serialize(new[] { Scope, "compte-essai" }) : Scope;
        }
        else if (script.Contains("_glpi_tab:'Knowbase$1'", StringComparison.Ordinal) && method.GetGenericArguments()[0] == typeof(string))
        {
            if (argument.TryGetProperty("query", out var restored) && restored.ValueKind == JsonValueKind.String)
            {
                Typed = restored.GetString()!;
                PutBack.Add(Typed);
            }
            value = Typed;
        }
        else if (script.Contains("_glpi_tab:'Knowbase$1'", StringComparison.Ordinal))
        {
            Events.Add("articles");
            Typed = argument.GetProperty("query").GetString()!;
            if (ArticleFailure is not null) return Task.FromException<string[][]?>(ArticleFailure);
            value = Articles.Select(article => new[] { article.Id, article.Title, RelaisVectors.Cut(article.Text, 60), article.Url, article.Published ? "1" : "" }).ToArray();
        }
        else if (script.Contains("_glpi_tab:'KnowbaseItem$1'", StringComparison.Ordinal))
        {
            var id = argument.GetProperty("id").GetString();
            Events.Add("article:" + id);
            value = Articles.Single(article => article.Id == id) is var whole ? new[] { whole.Title, whole.Text } : null;
        }
        else if (script.Contains("table td .kb", StringComparison.Ordinal))
            value = Faq.Where(article => FaqMatches(_faqSearch, article)).Select(article => new[] { article.Url, article.Title, "FAQ publiée" }).ToArray();
        else if (script.Contains("table.tab_cadre_fixe td #kbanswer", StringComparison.Ordinal))
            value = Faq.FirstOrDefault(article => article.Url == address) is { } hit ? new[] { hit.Title, hit.Text } : null;
        else if (script.Contains("#c_menu a[href]", StringComparison.Ordinal)) value = true;
        else if (script.Contains("o.value === '21'", StringComparison.Ordinal) && script.Contains("description|contenu|content", StringComparison.Ordinal))
            value = SupportsDescription;
        else if (script.StartsWith("arg => JSON.stringify((", StringComparison.Ordinal))
        {
            object payload;
            if (argument.TryGetProperty("mode", out _)) payload = new { ready = true, documentReady = true, restoreUrl = SessionFixture.SourceA };
            // The field picker returns native field descriptors via ReadJsonAsync.
            // A search result can embed the same helper and must keep its own response.
            else if (script.Contains("result.push({Field:id,History:''})", StringComparison.Ordinal)
                && !argument.TryGetProperty("criteria", out _))
                payload = SupportsDescription
                    ? new[] { new { Field = "21", History = "" }, new { Field = "24", History = "" } }
                    : Array.Empty<object>();
            else if (script.Contains("const empty={Field", StringComparison.Ordinal))
                payload = new { Field = argument.GetProperty("field").GetString(), Operator = "equals", Choices = Array.Empty<object>(), Remote = false };
            else if (script.Contains("const fail=Error=>({Error,Total", StringComparison.Ordinal))
            {
                var criteria = argument.GetProperty("criteria").EnumerateArray();
                foreach (var item in criteria)
                    if (item.GetProperty("field").GetString() is { } field && field is "1" or "21")
                        TextSearches.Add((field, item.GetProperty("value").GetString()!));
                var id = criteria.Where(item => item.GetProperty("field").GetString() == "2")
                    .Select(item => item.GetProperty("value").GetString()).FirstOrDefault();
                Events.Add("search:" + (id ?? ""));
                var rows = Tickets.Where(item => id is null || item.Key == id)
                    .Select(item => new RelaisLiveHit(item.Key, item.Value.Title, Pending.ContainsKey(item.Key) ? "En cours (attribué)" : "Résolu", TicketUrl(item.Key))
                        { Settled = criteria.Any(criterion => criterion.GetProperty("field").GetString() == "24") ? item.Value.Solution : null }).ToArray();
                payload = new { Error = "", Total = rows.Length, Size = 100, Rows = rows, Narrowed };
            }
            else if (script.Contains("window.__glpiPilotTicket.inspect", StringComparison.Ordinal))
            {
                var id = TicketId(address);
                payload = new { ready = true, identityConfirmed = true, title = Tickets[id].Title,
                    sections = new[] { new { name = "Traitement", selector = ".timeline", kind = "timeline" } } };
            }
            else if (script.Contains("window.__glpiPilotTicket.read", StringComparison.Ordinal))
            {
                var id = TicketId(address);
                var lines = Timelines.TryGetValue(id, out var told) ? told.Rows.ToArray() : Pending.GetValueOrDefault(id) ?? [Row(Tickets[id].Solution)];
                payload = new { found = true, matches = 1, totalRows = lines.Length, headers = told?.Headers.ToArray() ?? Headers, rows = lines };
            }
            else if (script.Contains("window.__glpiPilotTicket.observe", StringComparison.Ordinal)) payload = Array.Empty<object>();
            else throw new InvalidOperationException("Unexpected JSON observation.");
            value = JsonSerializer.Serialize(payload);
        }
        else if (method.GetGenericArguments()[0] == typeof(bool)) value = false;
        else throw new InvalidOperationException("Unexpected page observation.");
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(method.GetGenericArguments()[0]).Invoke(null, [value])!;
    }

    internal static string TicketUrl(string id) => ObjectIdentity.Installation(SessionFixture.SourceA) + "/front/ticket.form.php?id=" + id;
    private static string TicketId(string address) => TicketReferenceResolver.ParseQuery(new Uri(address)).Single(pair => pair.Key == "id").Value;
    internal static string[] Headers => ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"];
    internal static string[] Row(string solution) => ["Solution", "2026-03-01 09:00", "", solution, "", "Publique"];
}
