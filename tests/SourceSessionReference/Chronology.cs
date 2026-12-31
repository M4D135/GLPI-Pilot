using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Replay an archive to give the timeline and oldest-ticket widgets a common
// immutable reference clock. The clipboard belongs to the in-memory fixture.
internal static class Chronology
{
    const string Get = "dashboard.get", Data = "dashboard.data", Rows = "dashboard.rows", Copy = "dashboard.copyIds";
    const string Scope = "tickets", Groups = "groups", Trend = "timeline";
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
        foreach (var mode in new[] {"standard", "filtered", "noGroup", "noCreated", "noStatus", "noId", "unknown", "invalid", "empty", "noDates", "today"})
        {
            await using var f = new SessionFixture(loadResult: false);
            if (!string.Equals(AppPaths.TestDataRoot, Path.GetFullPath(f.Root), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile), Path.Combine(Path.GetFullPath(f.Root), "settings.json"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The chronology probe requires a disposable session");
            string[] roles = ["id","status","group","created","resolved","closed","title","priority","assignee","requester"];
            string[] headers = ["ID","Statut","Groupe","Ouverture","Résolution","Clôture","Titre","Priorité","Technicien","Demandeur"];
            var all = new List<string[]> {
                new[] { "42","Nouveau","Nord;NORD | Sud","23/09/2026 10:00","","","A","Haute","Jo","Zulu" },
                new[] { "9","En attente","nord","23/09/2026 10:00","","","B","","Ana","Alpha" },
                new[] { "9","En cours (Attribué)","Est<br/>Nord","23/09/2026 10:00","","","C","","","Alpha" },
                new[] { "1 000","En cours (Planifié)","Sud","22/09/2026 23:59","","","D","","","Bravo" },
                new[] { "55","Nouveau","Nord","Non renseigné","","","E","","","Zulu" },
                new[] { "56","Nouveau","Nord","31/02/2026","","","F","","","Alpha" },
                new[] { "57","Nouveau","Nord","2026-10-23","","","G","","","Zulu" },
                new[] { "58","Nouveau","N/A","22/10/2026 17:00","","","H","","","Bêta" },
                new[] { "59","Résolu","Nord","18/10/2026","21/10/2026 14:00","","I","","","Alpha" },
                new[] { "60","Clos","Sud","19/10/2026","20/10/2026","22/10/2026 08:00","J","","","Bêta" },
                new[] { "61","Indéterminé","Nord","20/10/2026","","","K","","","Zulu" },
                new[] { "","Nouveau","Sans date","","","","L","","","Zulu" },
                new[] { "abc","Nouveau","Nord","23/09/2026 10:00","","","M","","","Zulu" }
            };
            if (mode == "standard") for (int i=1;i<=8;i++)
                all.Add([$"{90+i}","Nouveau","Nord",$"{i:D2}/10/2026 08:00","","",$"Série {i}","","",""]);
            if (mode == "empty") all.Clear();
            if (mode == "today") all = [all[7]];
            if (mode == "unknown") foreach (var row in all) row[1] = "?";
            if (mode == "invalid") foreach (var row in all) { row[3] = "?"; row[4] = "0"; row[5] = ""; }
            int[] omit = mode switch {
                "noId" => [0], "noStatus" => [1], "noGroup" => [2], "noCreated" => [3], "noDates" => [3,4,5], _ => []
            };
            var keep = Enumerable.Range(0, headers.Length).Except(omit).ToArray();
            var data = SessionFixture.Data();
            data.Headers.Clear(); data.Headers.AddRange(keep.Select(i => headers[i]));
            data.Rows.Clear(); data.Rows.AddRange(all.Select(row => keep.Select(i => row[i]).ToArray()));
            var dashboard = f.App.Settings.Dashboard;
            var mappings = keep.ToDictionary(i => roles[i], i => headers[i]);
            dashboard.ColumnMappings = mappings;
            dashboard.Layout = new() { ActiveBoardId = "summary", Boards = [
                new() { Id = "summary", Name = "Chronologie", Widgets = [
                    new() { Id = Trend, Kind = Trend, SourceKey = "" },
                    new() { Id = Scope, Kind = "oldest", SourceKey = Scope, Title = "Tous les actifs" },
                    new() { Id = Groups, Kind = "oldest", SourceKey = Groups, TopCount = 3 }
                ] }
            ]};
            f.App.Settings.Sources.Single(s => s.Id == SessionFixture.ProfileA).Capture(f.App.Settings);
            var archive = new SnapshotDocument { Data=data, Dashboard=dashboard, Cities=new(), Queries=QueryLibrarySettings.CreateDefault() };
            f.App.LoadSessionFixture(data, archive);
            if (!f.App.IsHistorical) throw new InvalidDataException("A fixed archive clock is required");
            f.App.UseOperatorFixture("tech");
            var view = new {
                boardId = "summary",
                crossFilters = mode == "filtered" ? new object[] {
                    new { kind="matrix-row", sourceKey="group-status", value="Sud" }
                } : Array.Empty<object>()
            };
            var revision = f.App.Revision;
            var calls = new List<object>();
            var run = await f.Call(Get, view);
            var current = Slice(run);

            async Task Step(string op, string widget, object args, string fault = "", string role = "tech")
            {
                var input = JsonSerializer.SerializeToNode(args, Json)!.AsObject();
                if (op == Get) input = JsonSerializer.SerializeToNode(view, Json)!.AsObject();
                else
                {
                    input["kind"] = widget == Trend ? Trend : "oldest";
                    input["widgetId"] = fault == "widget" ? "missing" : widget;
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
                bool unchanged = f.App.Revision == revision && JsonSerializer.Serialize(f.App.Settings.Dashboard, Json) == before;
                if (!unchanged || (op != Copy || error != "") && f.Host.Clipboard != clip)
                    throw new InvalidDataException("A read or refusal had a side effect");
                calls.Add(new {op, widget, args, fault, role, error, result, clipboard=f.Host.Clipboard, unchanged});
            }

            var scope = new {key="scope:", part="stock"};
            await Step(Data, Groups, new {offset=1,limit=2});
            await Step(Rows, Scope, new {key="scope:",part="missing"});
            if (mode == "standard")
            {
                var group = run.GetProperty("widgets").EnumerateArray().Single(w=>w.GetProperty("id").GetString()==Groups)
                    .GetProperty("content").GetProperty("groups").EnumerateArray().Single(g=>g.GetProperty("label").GetString()=="Nord");
                var key = group.GetProperty("key").GetString();
                await Step(Data, Scope, new {offset=1});
                await Step(Data, Groups, new {offset=3,limit=2});
                foreach (var part in new[] {"stock","dated","missing","invalid","future"})
                {
                    await Step(Rows, Groups, new {key,part,limit=3});
                    await Step(Copy, Scope, new {key="scope:",part});
                }
                await Step(Rows, Groups, new {key,sortKey="requester-site",offset=1,limit=2,columnOffset=1});
                await Step(Rows, Groups, new {key="unassigned:",part="dated"});
                await Step(Copy, Groups, new {key,part="dated"});
                await Step(Copy, Groups, new {key,part="oldest"});
                await Step(Rows, Groups, new {key="group:NORD"});
                await Step(Rows, Groups, scope);
                await Step(Data, Groups, new {limit=0});
                await Step(Data, Groups, new {}, "widget");
                await Step(Rows, Scope, scope, "revision");
                await Step(Copy, Scope, scope, "run");
                foreach (var op in new[] {Data, Rows, Copy}) await Step(op, Trend, new {});
                foreach (var op in new[] {Data, Rows, Copy, Get}) await Step(op, Scope, scope, role:"user");
                await Step(Copy, Scope, scope, "stale");
            }
            if (mode == "noId" || mode == "empty") await Step(Copy, Scope, scope);
            if (mode == "noGroup") await Step(Rows, Groups, new {key="unassigned:"});
            cases.Add(new {mode, data.Headers, data.Rows, data.ExtractedAt, mappings, revision, view, current, calls});
        }
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(target, new {cases}, Json);
    }
}
