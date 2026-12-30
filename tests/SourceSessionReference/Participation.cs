using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Use only a disposable synthetic session and its in-memory clipboard. Never
// export settings, session IDs, timestamps or the complete dashboard.
internal static class Participation
{
    const string Get = "dashboard.get", Data = "dashboard.data", Rows = "dashboard.rows", Copy = "dashboard.copyIds";
    static JsonSerializerOptions Json => PilotApplication.Json;

    static JsonElement Widget(JsonElement run, bool configured) =>
        run.GetProperty("widgets").EnumerateArray().Single(w =>
            w.GetProperty("settings").GetProperty("kind").GetString() == "participation" &&
            w.GetProperty("id").GetString()!.StartsWith("business-configured-", StringComparison.Ordinal) == configured);

    static object Slice(JsonElement w) => new {
        id = w.GetProperty("id"), available = w.GetProperty("available"),
        unavailableReason = w.GetProperty("unavailableReason"), rowCount = w.GetProperty("rowCount"),
        content = w.GetProperty("content")
    };

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        var cases = new List<object>();
        foreach (var mode in new[] {"authors", "comparison", "roster", "filtered", "noTask", "noFollowup",
            "noAssignment", "onlyAssignment", "noPeople", "noStatus", "noId"})
        {
            await using var f = new SessionFixture(loadResult: false);
            if (!string.Equals(AppPaths.TestDataRoot, Path.GetFullPath(f.Root), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile), Path.Combine(Path.GetFullPath(f.Root), "settings.json"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The participation probe requires a disposable session");
            string[] roles = ["id", "title", "status", "assignee", "followupAuthor", "taskAuthor", "requester"];
            string[] headers = ["ID", "Titre", "Statut", "Techniciens", "Suivis", "Tâches", "Demandeurs"];
            string[][] rows = [
                ["42", "A", "Nouveau", "Léo (2)", "Ana (1); ANA (1)<br/>Léo (2)", "Ana (1)", "Zulu"],
                ["42", "B", "En attente", "Ana (1)", "Ana (1)", "Léo (2)", "Alpha"],
                ["44", "C", "En cours (Attribué)", "Mila (4)", "Léo (3)", "Ann (1) | Noé", "Zulu"],
                ["45", "D", "Nouveau", "Aucun", "Non renseigné", "", ""],
                ["46", "E", "Résolu", "Ana (1)", "Noé", "Fermé", ""],
                ["47", "F", "Indéterminé", "Inconnu", "Inconnu", "", ""],
                ["", "G", "Nouveau", "Mila (4)", "Noé", "Ana (1)", "Bêta"],
                ["48", "H", "Nouveau", "Mila (4)", "Ana (1)", "Noe\u0301", "Zulu"]
            ];
            int[] omit = mode switch {
                "noTask" => [5], "noFollowup" => [4], "noAssignment" => [3], "onlyAssignment" => [4,5],
                "noPeople" => [3,4,5], "noStatus" => [2], "noId" => [0], _ => []
            };
            var keep = Enumerable.Range(0, headers.Length).Except(omit).ToArray();
            var data = SessionFixture.Data();
            data.Headers.Clear(); data.Headers.AddRange(keep.Select(i => headers[i]));
            data.Rows.Clear(); data.Rows.AddRange(rows.Select(row => keep.Select(i => row[i]).ToArray()));
            var dashboard = f.App.Settings.Dashboard;
            var mappings = keep.ToDictionary(i => roles[i], i => headers[i]);
            dashboard.ColumnMappings = mappings;
            bool configured = mode == "roster";
            var roster = new List<DashboardParticipationRosterEntry>();
            if (configured)
            {
                roster.AddRange([
                    new() { Identity = "ID:1", Name = "Équipe A", Aliases = ["Noé"] },
                    new() { Name = "Léo" }, new() { Identity = "4" }, new() { Identity = "NOM:Sans activité" }
                ]);
                dashboard.Layout.Boards.Add(new() { Id = "my-board", Name = "Équipe", Widgets = [
                    new() { Id = "authors", Kind = "participation", SourceKey = "authors", TopCount = 8, ParticipationRoster = roster }
                ]});
            }
            f.App.Settings.Sources.Single(s => s.Id == SessionFixture.ProfileA).Capture(f.App.Settings);
            f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");
            var view = new {
                businessView = mode == "comparison" ? "followup" : "participants",
                crossFilters = mode == "filtered" ? new object[] { new {kind="metric", sourceKey="active"} } : Array.Empty<object>()
            };
            var revision = f.App.Revision;
            var calls = new List<object>();
            var run = await f.Call(Get, view);
            var widget = Widget(run, configured);
            var current = Slice(widget);
            var people = widget.GetProperty("content").GetProperty("participants").EnumerateArray().ToArray();
            string Key(string identity) => people.Single(p => p.GetProperty("identity").GetString() == identity)
                .GetProperty("key").GetString()!;

            async Task Step(string op, object args, string fault = "", string role = "tech")
            {
                var input = JsonSerializer.SerializeToNode(args, Json)!.AsObject();
                if (op == Get) input = JsonSerializer.SerializeToNode(view, Json)!.AsObject();
                else
                {
                    input["kind"] = "participation";
                    input["widgetId"] = fault == "widget" ? "missing" : widget.GetProperty("id").GetString();
                    input["revision"] = revision + (fault == "revision" ? 1 : 0);
                    input["runId"] = fault == "run" ? "missing" : run.GetProperty("runId").GetString();
                    if (fault == "stale") await f.Call(Get, view);
                }
                var before = JsonSerializer.Serialize(dashboard, Json);
                var clip = f.Host.Clipboard;
                object? result = null;
                string error = "";
                f.App.UseOperatorFixture(role);
                try
                {
                    var value = await f.Call(op, input);
                    result = op == Get ? Slice(Widget(value, configured)) : value;
                }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    error = e.Message;
                }
                finally { f.App.UseOperatorFixture("tech"); }
                bool unchanged = f.App.Revision == revision && JsonSerializer.Serialize(dashboard, Json) == before;
                if (!unchanged || (op != Copy || error != "") && f.Host.Clipboard != clip)
                    throw new InvalidDataException("A read or refusal had a side effect");
                calls.Add(new {op, args, fault, role, error, result, clipboard = f.Host.Clipboard, unchanged});
            }

            await Step(Data, new {offset = 1, limit = 2});
            await Step(Rows, new {key = Key("unspecified"), part = "writers"});
            if (mode == "authors")
            {
                var key = Key("ID:1");
                foreach (var part in new[] { "followups", "tasks", "both", "writers", "assigned" })
                    await Step(Rows, new {key, part});
                var writers = new {key, part = "writers"};
                await Step(Rows, new {key, part = "writers", sortKey = "requester-site", offset = 1, limit = 2, columnOffset = 1});
                await Step(Copy, writers);
                await Step(Copy, new {key = Key("unspecified"), part = "assigned"});
                await Step(Rows, new {key = Key("unspecified"), part = "followups"});
                await Step(Rows, new {key, part = "other"});
                await Step(Rows, new {key, part = "both", sortKey = "other"});
                await Step(Rows, new {key, part = "both", limit = 101});
                await Step(Rows, new {key, part = "both", columnOffset = 16385});
                await Step(Copy, new {key = "foreign", part = "writers"});
                await Step(Data, new {offset = -1});
                await Step(Data, new {limit = 501});
                await Step(Data, new {}, "run");
                await Step(Rows, writers, "revision");
                await Step(Copy, writers, "widget");
                foreach (var op in new[] {Data, Rows, Copy, Get}) await Step(op, writers, role: "user");
                await Step(Copy, writers, "stale");
            }
            if (configured)
            {
                await Step(Copy, new {key = Key("roster:0"), part = "both"});
                await Step(Rows, new {key = Key("other"), part = "writers"});
                await Step(Copy, new {key = Key("roster:1"), part = "assigned"});
            }
            if (mode == "comparison") await Step(Rows, new {key = Key("ID:4"), part = "assigned"});
            if (mode == "noId") await Step(Copy, new {key = Key("ID:1"), part = "writers"});
            cases.Add(new {mode, data.Headers, data.Rows, mappings, roster, revision, view, current, calls});
        }
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(target, new {cases}, Json);
    }
}
