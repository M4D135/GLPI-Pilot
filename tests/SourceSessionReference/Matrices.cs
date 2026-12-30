using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Replay the 6.4 matrix widgets through the registered application API.
// The generated run ID and the rest of the profile never leave the fixture.
internal static class Matrices
{
    const string Get = "dashboard.get", Data = "dashboard.data", Rows = "dashboard.rows", Copy = "dashboard.copyIds";
    const string Groups = "group-status", Categories = "category-status", Types = "type-status";
    static JsonSerializerOptions Json => PilotApplication.Json;

    static object Slice(JsonElement run) => run.GetProperty("widgets").EnumerateArray().Select(w => new {
        id = w.GetProperty("id"), rowCount = w.GetProperty("rowCount"), content = w.GetProperty("content"),
        available = w.GetProperty("available"), unavailableReason = w.GetProperty("unavailableReason")
    }).ToArray();

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        var cases = new List<object>();
        foreach (var mode in new[] {"standard", "filtered", "noGroup", "noType", "noCategory",
            "noStatus", "noId", "unknown", "custom", "unmapped"})
        {
            await using var f = new SessionFixture(loadResult: false);
            if (!string.Equals(AppPaths.TestDataRoot, Path.GetFullPath(f.Root), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile), Path.Combine(Path.GetFullPath(f.Root), "settings.json"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The matrix probe requires a disposable session");
            string[] roles = ["id", "status", "group", "category", "type", "requester"];
            string[] headers = ["ID", "Statut", "Groupe", "Catégorie", "Type", "Demandeurs"];
            string[][] rows = [
                ["12", "Nouveau", "Sud;SUD | Nord", "Réseau", "incident", "Zulu"],
                ["9", "Nouveau", "nord", "Réseau", "1", "Alpha"],
                ["14", "En cours (Attribué)", "Est<br/>Nord", "Matériel", "2", "Zulu"],
                ["15", "En attente", "N/A", "Non renseignée", "Demande", "Julie"],
                ["16", "Résolu", "Sud", "Matériel", "Request", "Alpha"],
                ["17", "Clos", "Nord", "Réseau", "Incident", "Zulu"],
                ["18", "Indéterminé", "Est", "École > PC", "Autre", "Zulu"],
                ["19", "En cours (Planifié)", "Nord\nSud", "Aucun", "", "Bêta"],
                ["20", "Nouveau", "", "Audio", "Autre", "Bêta"]
            ];
            if (mode == "unknown") foreach (var row in rows) row[1] = "?";
            if (mode == "custom") { rows[0][2] = "Sud,Nord,sud"; rows[2][2] = "Est,Nord"; rows[7][2] = "Aucun"; }
            int omit = mode switch {
                "noId" => 0, "noStatus" => 1, "noGroup" => 2, "noCategory" => 3, "noType" => 4, _ => -1
            };
            var keep = Enumerable.Range(0, headers.Length).Where(i => i != omit).ToArray();
            var data = SessionFixture.Data();
            data.Headers.Clear(); data.Headers.AddRange(keep.Select(i => headers[i]));
            data.Rows.Clear(); data.Rows.AddRange(rows.Select(row => keep.Select(i => row[i]).ToArray()));
            var dashboard = f.App.Settings.Dashboard;
            var mappings = keep.ToDictionary(i => roles[i], i => headers[i]);
            if (mode == "unmapped") mappings["group"] = "Ancienne affectation technique";
            dashboard.ColumnMappings = mappings;
            if (mode == "custom") dashboard.MultiValueSeparators = ",";
            var keys = new[] { Groups, Categories, Types };
            dashboard.Layout = new() { ActiveBoardId = "summary", Boards = [
                new() { Id = "summary", Name = "Matrices", Widgets = keys.Select(k =>
                    new DashboardWidgetSettings {Id = "widget-" + k, Kind = "matrix", SourceKey = k}).ToList() }
            ]};
            f.App.Settings.Sources.Single(s => s.Id == SessionFixture.ProfileA).Capture(f.App.Settings);
            f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");
            var view = new {
                boardId = "summary",
                crossFilters = mode == "filtered" ? new object[] {
                    new {kind="matrix-row", sourceKey=Groups, values=new[]{"NORD","sud"}},
                    new {kind="matrix-row", sourceKey=Types, value="Demande", exclude=true}
                } : Array.Empty<object>()
            };
            var revision = f.App.Revision;
            var calls = new List<object>();
            var run = await f.Call(Get, view);
            var current = Slice(run);

            async Task Step(string op, string key, object args, string fault = "", string role = "tech")
            {
                var input = JsonSerializer.SerializeToNode(args, Json)!.AsObject();
                if (op == Get) input = JsonSerializer.SerializeToNode(view, Json)!.AsObject();
                else
                {
                    input["kind"] = "matrix"; input["key"] = key;
                    if (fault != "global") input["widgetId"] = fault == "widget" ? "missing" : "widget-" + key;
                    input["revision"] = revision + (fault == "revision" ? 1 : 0);
                    input["runId"] = fault == "run" ? "missing" : run.GetProperty("runId").GetString();
                    if (fault == "stale") await f.Call(Get, view);
                }
                var before = JsonSerializer.Serialize(f.App.Settings.Dashboard, Json);
                var clip = f.Host.Clipboard;
                object? result = null;
                string error = "";
                f.App.UseOperatorFixture(role);
                try
                {
                    var value = await f.Call(op, input);
                    result = op == Get ? Slice(value) : value;
                }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    error = e.Message;
                }
                finally { f.App.UseOperatorFixture("tech"); }
                bool unchanged = f.App.Revision == revision && JsonSerializer.Serialize(f.App.Settings.Dashboard, Json) == before
                    && f.Host.Clipboard == clip;
                if (!unchanged) throw new InvalidDataException("A read or refusal had a side effect");
                calls.Add(new {op, key, args, fault, role, error, result, unchanged});
            }

            var north = new {label="Nord", columnLabel="Nouveau"};
            await Step(Data, Groups, new {offset=1, limit=3});
            await Step(Rows, Groups, north);
            if (mode == "standard")
            {
                await Step(Data, Categories, new {offset=2, limit=3});
                await Step(Data, Types, new {offset=400, limit=5});
                await Step(Rows, Groups, new {label="Nord", columnLabel="Nouveau", offset=0, limit=1, sortKey="requester-site", columnOffset=1});
                await Step(Rows, Groups, new {label="nord", columnLabel="Nouveau"});
                await Step(Rows, Groups, new {label="Sans groupe", columnLabel="En attente"});
                await Step(Rows, Groups, new {label="Est", columnLabel="En attente"});
                await Step(Rows, Categories, new {label="École > PC", columnLabel="Non classé"});
                await Step(Rows, Categories, new {label="Matériel", columnLabel="Résolu"}, "global");
                await Step(Rows, Types, new {label="Incident", columnLabel="Nouveau"});
                await Step(Data, "absent", new {}, "global");
                await Step(Rows, "absent", north, "global");
                await Step(Data, Groups, new {offset=-1});
                await Step(Data, Groups, new {limit=501});
                await Step(Rows, Groups, new {label="Nord",columnLabel="Nouveau",limit=0});
                await Step(Rows, Groups, new {label="Nord",columnLabel="Nouveau",sortKey="other"});
                await Step(Rows, Groups, new {label=new string('x',1001)});
                await Step(Copy, Groups, north);
                await Step(Data, Groups, new {}, "widget");
                await Step(Rows, Groups, north, "revision");
                await Step(Data, Groups, new {}, "run");
                foreach (var op in new[] {Data, Rows, Copy, Get}) await Step(op, Groups, north, role:"user");
                await Step(Data, Groups, new {}, "stale");
            }
            if (mode == "noId") await Step(Copy, Groups, north);
            cases.Add(new {mode, data.Headers, data.Rows, mappings, dashboard.MultiValueSeparators, revision, view, current, calls});
        }
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(target, new {cases}, Json);
    }
}
