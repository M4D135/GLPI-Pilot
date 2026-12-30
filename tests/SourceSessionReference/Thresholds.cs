using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Replay real registered commands in a disposable 6.4 session. Run IDs and
// generated object identities never enter the exported comparison document.
internal static class Thresholds
{
    const string Save = "dashboard.weatherSelection.save";
    const string Remove = "dashboard.weatherSelection.remove";
    const string Copy = "dashboard.business.copy";
    static JsonSerializerOptions Json => PilotApplication.Json;

    static void Isolated(SessionFixture f)
    {
        if (!string.Equals(AppPaths.TestDataRoot, Path.GetFullPath(f.Root), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(AppPaths.SettingsFile), Path.Combine(Path.GetFullPath(f.Root), "settings.json"), StringComparison.OrdinalIgnoreCase)
            || File.Exists(AppPaths.SettingsFile) && File.GetAttributes(AppPaths.SettingsFile).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("A disposable settings file is required");
    }

    static object? Rule(DashboardWeatherThresholdPolicy? p) => p is null ? null :
        new {p.Unit, p.DenominatorKey, p.WarningValue, p.CriticalValue, p.LowerIsBetter};

    static object? ThresholdState(DashboardBoardSettings? board)
    {
        if (board is null) return null;
        var widget = board.Widgets.FirstOrDefault(w => w.Kind == "metric" && w.Presentation == "weather-volume"
            && w.SourceKey == "active" && !w.Hidden && w.Filters.Count == 0);
        if (widget is null) return null;
        return new {
            policy = Rule(widget.WeatherThresholdPolicy),
            selections = widget.SelectionThresholds.Select(t => new {
                filters = t.Scope.CommonFilters.Select(x => x.SourceKey).ToArray(), rule = Rule(t)
            }).ToArray(),
            cross = board.SavedSelection?.CrossFilters.Select(x => x.SourceKey).ToArray(),
            focus = board.SavedSelection?.FocusKeys.ToArray()
        };
    }

    static object State(DashboardSettings d)
    {
        var layout = d.Layout;
        var active = layout.Boards.FindIndex(b => b.Id == layout.ActiveBoardId);
        return new {
            count = layout.Boards.Count, active,
            name = active < 0 ? null : layout.Boards[active].Name,
            weather = ThresholdState(d.Business.BoardOverrides.SingleOrDefault(b => b.Id == "business-weather")),
            copied = active < 0 ? null : ThresholdState(layout.Boards[active])
        };
    }

    static bool? Persisted(SessionFixture f)
    {
        Isolated(f);
        if (!File.Exists(AppPaths.SettingsFile)) return null;
        var saved = SettingsRecovery.Read(AppPaths.SettingsFile).Dashboard;
        var live = f.App.Settings.Dashboard;
        // Compare scopes and actual IDs locally, export only the equality bit.
        static string Projection(DashboardSettings d) => JsonSerializer.Serialize(
            new { d.Layout.ActiveBoardId, d.Layout.Boards, d.Business.BoardOverrides }, Json);
        return Projection(saved) == Projection(live);
    }

    static int Stock(JsonElement[] widgets) => Array.FindIndex(widgets, w =>
        w.GetProperty("settings").GetProperty("sourceKey").GetString() == "active"
        && w.GetProperty("settings").GetProperty("filters").GetArrayLength() == 0
        && w.TryGetProperty("weatherSelection", out var weather)
        && weather.ValueKind == JsonValueKind.Object && weather.GetProperty("canEdit").GetBoolean());

    static object ReadWeather(JsonElement run)
    {
        var widgets = run.GetProperty("widgets").EnumerateArray().ToArray();
        int index = Stock(widgets);
        if (index < 0) throw new InvalidDataException("Expected the editable stock widget");
        var w = JsonNode.Parse(widgets[index].GetRawText())!;
        var meta = w["weatherSelection"]!;
        var eval = meta["evaluation"];
        return new {
            configured = meta["configured"], editable = meta["canEdit"],
            mode = eval?["mode"], value = eval?["evaluatedValue"],
            numerator = eval?["numerator"], denominator = eval?["denominator"],
            state = w["content"]?["volumeWeather"]?["state"]
        };
    }

    static object CheckCopy(DashboardBoardSettings source, DashboardLayoutSettings previous,
        DashboardLayoutSettings current, JsonElement response)
    {
        var active = current.Boards.Single(b => b.Id == response.GetProperty("boardId").GetString());
        var old = previous.Boards.Append(source).Select(b => b.Id)
            .Concat(previous.Boards.Append(source).SelectMany(b => b.Widgets.Select(w => w.Id))).ToHashSet(StringComparer.Ordinal);
        var ids = active.Widgets.Select(w => w.Id).Prepend(active.Id).ToArray();
        var fresh = ids.Distinct(StringComparer.Ordinal).Count() == ids.Length
            && ids.All(id => Guid.TryParseExact(id, "N", out _) && !old.Contains(id));
        if (!fresh || active.Id != current.ActiveBoardId || current.Boards.Count != previous.Boards.Count + 1
            || active.Widgets.Count != source.Widgets.Count) throw new InvalidDataException("Incomplete dashboard copy");
        var expected = source.Copy();
        expected.Id = active.Id;
        expected.Name = active.Name;
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < expected.Widgets.Count; i++)
        {
            replacements.Add(expected.Widgets[i].Id, active.Widgets[i].Id);
            expected.Widgets[i].Id = active.Widgets[i].Id;
        }
        expected.Presentation?.RemapWidgets(replacements);
        var normalized = new DashboardLayoutSettings { ActiveBoardId = expected.Id, Boards = [expected] };
        normalized.Normalize();
        return new {
            fresh, widgets = active.Widgets.Count,
            placements = active.Presentation?.Slides.SelectMany(s => s.Items)
                .Select(p => active.Widgets.FindIndex(w => w.Id == p.WidgetId)).ToArray() ?? [],
            equivalent = JsonSerializer.Serialize(expected, Json) == JsonSerializer.Serialize(active, Json),
            previousUnchanged = JsonSerializer.Serialize(previous.Boards, Json)
                == JsonSerializer.Serialize(current.Boards.Take(previous.Boards.Count), Json)
        };
    }

    public static async Task Run(string path)
    {
        if (File.Exists(path)) throw new IOException("Expected a new output file");
        var steps = new List<object>();
        var data = SessionFixture.Data();
        data.Rows.AddRange([
            ["43", "Observation B", "En attente", "85", "Seconde observation"],
            ["44", "Observation C", "Résolu", "86", "Troisième observation"]
        ]);
        var weather = new { businessView = "weather" };
        var active = new { businessView = "weather", crossFilters = new[] { new { kind = "metric", sourceKey = "active" } } };
        foreach (var loaded in new[] { false, true })
        {
            await using var f = new SessionFixture(loadResult: false);
            Isolated(f);
            if (loaded) f.App.LoadSessionFixture(data);
            f.App.UseOperatorFixture("tech");

            async Task Step(string op, object args, string fault = "", string role = "tech", object? scope = null)
            {
                Isolated(f);
                var input = JsonSerializer.SerializeToNode(args, Json)!.AsObject();
                var view = op == Copy || !loaded ? null : scope ?? weather;
                var widget = -1;
                DashboardBoardSettings? source = null;
                if (view is not null)
                {
                    var model = await f.Call("dashboard.get", view);
                    var widgets = model.GetProperty("widgets").EnumerateArray().ToArray();
                    widget = fault == "other" ? Array.FindIndex(widgets, w =>
                        w.GetProperty("settings").GetProperty("kind").GetString() == "note") : Stock(widgets);
                    if (widget < 0) throw new InvalidDataException("Expected a visible fixture widget");
                    input["widgetId"] = fault == "missing" ? "absent" : widgets[widget].GetProperty("id").GetString();
                    input["runId"] = fault == "run" ? "absent" : model.GetProperty("runId").GetString();
                    if (fault == "stale") await f.Call("dashboard.get", view);
                }
                if (op != Copy)
                {
                    if (view is null) { input["runId"] = "absent"; input["widgetId"] = "absent"; }
                    input["revision"] = f.App.Revision + (fault == "revision" ? 1 : 0);
                }
                else if (input["businessView"]?.GetValue<string>() is "weather" or "groups")
                {
                    var native = await f.Call("dashboard.layout.get", input);
                    source = native.GetProperty("boards")[0].Deserialize<DashboardBoardSettings>(Json)!;
                }
                var revision = f.App.Revision;
                var original = JsonSerializer.Serialize(f.App.Settings.Dashboard, Json);
                var before = f.App.Settings.Dashboard.Layout.Copy();
                var error = "";
                JsonElement answer = default;
                f.App.UseOperatorFixture(role);
                f.Events.Clear();
                try { answer = await f.Call(op, input); }
                catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException)
                {
                    error = e.Message;
                }
                finally { f.App.UseOperatorFixture("tech"); }
                var events = f.Events.Select(e => e.Name)
                    .Where(s => s is "settings.changed" or "session.changed").ToArray();
                var delta = f.App.Revision - revision;
                var saved = error.Length == 0 && answer.GetProperty("saved").GetBoolean();
                var current = f.App.Settings.Dashboard;
                var unchanged = original == JsonSerializer.Serialize(current, Json);
                var persisted = Persisted(f);
                if (role == "user" && saved || !saved && (!unchanged || events.Length > 0 || delta != 0))
                    throw new InvalidDataException("Refused operation changed the session");
                if (saved && (persisted != true || op != Copy &&
                    (answer.GetProperty("revision").GetInt64() != f.App.Revision || !answer.TryGetProperty("settings", out _))))
                    throw new InvalidDataException("The saved state could not be reloaded");
                var copy = saved && op == Copy ? CheckCopy(source!, before, current.Layout, answer) : null;
                var state = State(current);
                var after = view is null ? null : ReadWeather(await f.Call("dashboard.get", view));
                steps.Add(new { loaded, op, role, view, widget, fault, args, saved, error, delta, events,
                    unchanged, persisted, state, after, copy });
            }

            var count = new { warningValue = 1, criticalValue = 2 };
            var reusable = new { mode = "widget", unit = "percent", denominatorKey = "source-total",
                warningValue = 50, criticalValue = 75, lowerIsBetter = true };
            if (!loaded)
            {
                await Step(Save, count, "noRun");
                await Step(Remove, new {}, "noRun");
                await Step(Copy, new {});
                await Step(Copy, new {businessView = "absent"});
                await Step(Copy, new {businessView = "groups"});
                await Step(Copy, new {businessView = "groups"});
                continue;
            }

            await Step(Save, count, role: "user");
            await Step(Remove, new {}, role: "user");
            await Step(Copy, weather, role: "user");
            await Step(Save, count, "revision");
            await Step(Remove, new {}, "run");
            await Step(Save, count, "missing");
            await Step(Remove, new {}, "other");
            await Step(Save, new {mode = "board"});
            await Step(Remove, new {mode = "other"});
            await Step(Save, new {warningValue = 2});
            await Step(Save, new {warningValue = -1, criticalValue = 2});
            await Step(Save, new {warningValue = 4, criticalValue = 2});
            await Step(Save, new {unit = "percent", warningValue = 25, criticalValue = 101});
            await Step(Save, new {denominatorKey = "absent", warningValue = 0, criticalValue = 1});
            await Step(Save, new {mode = "widget", warningValue = 1, criticalValue = 2});
            await Step(Save, reusable);
            await Step(Save, count);
            await Step(Save, new {mode = "selection", unit = "count", warningValue = 2,
                criticalValue = 2, lowerIsBetter = false});
            await Step(Remove, new {}, "stale", scope: active);
            await Step(Save, new {mode = "selection", unit = "percent", denominatorKey = "selection-total",
                warningValue = 80, criticalValue = 60, lowerIsBetter = false}, scope: active);
            await Step(Copy, weather);
            await Step(Remove, new {mode = "selection"});
            await Step(Remove, new {mode = "widget"});
            await Step(Remove, new {}, scope: active);
            await Step(Remove, new {});
        }
        if (steps.Count != 31) throw new InvalidDataException("Incomplete reference");
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(target, new {data.Headers, data.Rows, steps}, Json);
    }
}
