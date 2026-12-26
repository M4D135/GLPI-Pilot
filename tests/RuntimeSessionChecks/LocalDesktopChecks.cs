using System.Text.Json;
using GlpiPilot.Runtime;

internal static class LocalDesktopChecks
{
    private static readonly LocalDesktopAccess Technician = new("tech", 4, 9);
    private static readonly JsonElement Sound = JsonSerializer.SerializeToElement(new { task = "sound" });
    private static LocalDesktopResult Unexpected(LocalDesktopCommand _) => throw new InvalidOperationException("Unexpected desktop action.");
    private static bool NoPrompt(LocalDesktopCommand _) => throw new InvalidOperationException("Unexpected Windows confirmation.");

    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Desktop: a runtime fixture cannot act on Windows or register host.assist", async () =>
        {
            await using var f = new SessionFixture();
            Require(!f.App.CanAssistLocalDesktop && !f.App.Operations.Contains("host.assist"));
            var result = LocalDesktopCommand.Run(Sound, default, () => f.App.ReadLocalDesktopAccess(0), NoPrompt, Unexpected);
            Require(!result.Executed);
        }),
        ("Desktop: the page cannot choose a destination, argument or command", () =>
        {
            foreach (var json in new[] {
                "null", "[]", "{}", """{"Task":"sound"}""", """{"task":null}""", """{"task":1}""",
                """{"task":"sound","task":"network"}""", """{"task":"sound","args":[]}""",
                """{"task":"diagnostic","confirmed":true}""", """{"task":"SOUND"}""",
                """{"task":"sound "}""", """{"task":"ms-settings:sound"}""", """{"task":"https://example.invalid/"}"""
            })
            {
                using var document = JsonDocument.Parse(json);
                Require(!LocalDesktopCommand.Run(document.RootElement, default, () => Technician, NoPrompt, Unexpected).Executed);
            }
            return Task.CompletedTask;
        }),
        ("Desktop: refusal, cancellation and changes during the dialog have no effect", () =>
        {
            foreach (var role in new[] { "user", "", "ADMIN", "other" })
                Require(!LocalDesktopCommand.Run(Sound, default, () => Technician with { Role = role }, NoPrompt, Unexpected).Executed);
            Require(!LocalDesktopCommand.Run(Sound, default, () => Technician, _ => false, Unexpected).Executed);
            using var stop = new CancellationTokenSource();
            Require(!LocalDesktopCommand.Run(Sound, stop.Token, () => Technician, _ => { stop.Cancel(); return true; }, Unexpected).Executed);
            Require(!LocalDesktopCommand.Run(Sound, stop.Token, () => Technician, NoPrompt, Unexpected).Executed);
            foreach (var after in new LocalDesktopAccess?[] { null, Technician with { Role = "admin" },
                Technician with { SessionVersion = 10 }, Technician with { Revision = 5 } })
            {
                LocalDesktopAccess? current = Technician;
                Require(!LocalDesktopCommand.Run(Sound, default, () => current, _ => { current = after; return true; }, Unexpected).Executed);
            }
            return Task.CompletedTask;
        }),
        ("Desktop: one confirmation covers only the exact requested task", () =>
        {
            foreach (var role in new[] { "tech", "admin" })
            foreach (var (task, page) in new (string, string?)[] {
                ("sound", "ms-settings:sound"), ("display", "ms-settings:display"), ("printers", "ms-settings:printers"),
                ("network", "ms-settings:network-status"), ("bluetooth", "ms-settings:bluetooth"),
                ("storage", "ms-settings:storagesense"), ("updates", "ms-settings:windowsupdate"), ("diagnostic", null)
            })
            {
                LocalDesktopCommand? accepted = null;
                var count = 0;
                var result = LocalDesktopCommand.Run(JsonSerializer.SerializeToElement(new { task }), default,
                    () => Technician with { Role = role },
                    command => { Require(accepted is null && command.Label.Length > 0); accepted = command; return true; },
                    command => { Require(ReferenceEquals(accepted, command) && command.Destination == page); count++; return new(true, "OK"); });
                var response = JsonSerializer.SerializeToElement(result, PilotApplication.Json);
                Require(count == 1 && response.EnumerateObject().Count() == 2 && response.GetProperty("executed").GetBoolean()
                    && response.GetProperty("message").GetString() == "OK");
            }
            return Task.CompletedTask;
        })
    ];

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Invalid local assistance decision.");
    }
}
