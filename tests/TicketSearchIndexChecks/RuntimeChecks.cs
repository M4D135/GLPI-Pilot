using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

internal static class RuntimeChecks
{
    internal static async Task RunAsync(string root)
    {
        var oldRoot = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_ROOT"); var oldMode = Environment.GetEnvironmentVariable("GLPI_PILOT_TEST_MODE");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1"); Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", root);
        try
        {
            var settings = new AppSettings { PortalUrl = "https://glpi-index.invalid/glpi/front/ticket.php" };
            await using var app = new PilotApplication(new NoDialogs(), (_, _) => { }, settings);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); bool hold = true; int calls = 0;
            Func<AppSettings, TicketSearchIndexState, bool, CancellationToken, Task<TicketSearchIndexPage>> scripted = async (_, state, verify, ct) =>
            {
                Interlocked.Increment(ref calls);
                if (!verify && state.NextStart == 2 && hold) { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
                return new("runtime-scope", 6, verify ? 0 : state.NextStart, 2,
                    Enumerable.Range((verify ? 0 : state.NextStart) + 1, 2).Select(id => new TicketLibrarySeed
                    { Ticket = new(id.ToString(), "https://glpi-index.invalid/glpi/front/ticket.form.php?id=" + id), Title = "Ticket " + id, Status = "Clos", StatusCode = 6 }).ToArray());
            };
            typeof(PilotApplication).GetProperty("TicketSearchIndexTestPage", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(app, scripted);
            async Task<JsonElement> Call(string name, object value) => JsonSerializer.SerializeToElement(await app.ExecuteAsync(name, JsonSerializer.SerializeToElement(value)), PilotApplication.Json);
            await Call("library.index.start", new { filter = new TicketSearchIndexFilter() });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var progress = await Call("library.index.get", new { });
            Check(progress.GetProperty("state").GetProperty("indexed").GetInt32() == 2, "background start releases operation semaphore; completed page visible while next page waits");
            var pauseTask = (Task<IDisposable>)typeof(PilotApplication).GetMethod("PauseTicketSearchIndexAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(app, [CancellationToken.None])!;
            using (await pauseTask.WaitAsync(TimeSpan.FromSeconds(5)))
            {
                int before = calls; await Task.Delay(300); Check(calls == before, "chat pause cancels the browser step and blocks another native page"); hold = false;
            }
            for (int i = 0; i < 80; i++)
            {
                progress = await Call("library.index.get", new { });
                if (!progress.GetProperty("activity").GetProperty("running").GetBoolean()) break;
                await Task.Delay(50);
            }
            Check(progress.GetProperty("state").GetProperty("complete").GetBoolean() && progress.GetProperty("state").GetProperty("indexed").GetInt32() == 6,
                "after chat pause, exact title index resumes and completes without a language model");
            await Call("profile.select", new { audience = "user" });
            bool denied = false; try { await Call("library.index.search", new { text = "Ticket" }); } catch (InvalidOperationException) { denied = true; }
            Check(denied, "user chatbot profile cannot access the technical title index");
        }
        finally { Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", oldRoot); Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", oldMode); }
    }
    private static void Check(bool value, string label) { if (!value) throw new Exception(label); Console.WriteLine("PASS " + label); }
    private sealed class NoDialogs : IPilotHost
    {
        public Task<string?> OpenFileAsync(string title, string filter) => Task.FromResult<string?>(null);
        public Task<string?> SaveFileAsync(string title, string filter, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task SetClipboardAsync(string text) => Task.CompletedTask;
        public Task OpenExternalAsync(string url) => Task.CompletedTask;
        public Task CloseAsync() => Task.CompletedTask;
        public Task<byte[]> CapturePngAsync() => Task.FromResult(Array.Empty<byte>());
        public Task PrintPdfAsync(string path) => Task.CompletedTask;
        public Task<bool> NotifyAsync(string title, string message) => Task.FromResult(false);
    }
}
