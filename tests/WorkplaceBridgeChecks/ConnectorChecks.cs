using Microsoft.Playwright;

// The original browser fixtures intercept every request, including the native
// pager POST. They never use a real profile, GLPI account, or listening port.
internal static class ConnectorChecks
{
    internal static async Task<int> RunAsync(bool creation, bool streamsOnly = false)
    {
        string? executable = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM");
        if (!File.Exists(executable)) throw new InvalidOperationException("Set GLPI_TEST_CHROMIUM before running the GLPI connectors.");
        var root = Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-Connectors-").FullName;
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE", "1");
        Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT", root);
        try
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = executable, Headless = true });
#if GLPI_PILOT_RUST
            if (streamsOnly || creation) await GlpiPilot.Core.BrowserService.CheckAuthenticatedStreamsAsync(browser);
            if (streamsOnly) return 0;
#else
            if (creation) await GlpiPilot.Core.BrowserService.CheckKnowledgeStreamsAsync(browser);
#endif
            if (creation)
            {
                await GlpiPilot.Core.BrowserService.CheckTransportAsync(browser);
                await TicketCreateChecks.RunAsync(browser, new GlpiPilot.Runtime.WorkplaceTestHost());
                return 0;
            }
            var tests = NativePageLimitChecks.Create(browser).ToList();
            tests.Insert(0, ("Native page evidence", () =>
            {
                if (NativePageLimitPolicyChecks.Run() != 0) throw new InvalidOperationException("Native page evidence");
                return Task.CompletedTask;
            }));
            tests.Insert(1, ("Ticket index, resume and filters", () => BrowserChecks.RunAsync(root)));
#if GLPI_PILOT_RUST
            tests.Insert(0, ("Request parameters", GlpiPilot.Core.BrowserService.CheckConnectorPairs));
            tests.Insert(1, ("Strict ticket references", GlpiPilot.Core.BrowserService.CheckConnectorIdentity));
#endif
            int failures = 0;
            foreach (var test in tests)
            {
                try { await test.Run(); Console.WriteLine("PASS connector " + test.Name); }
                catch (Exception error) { failures++; Console.WriteLine("FAIL connector " + test.Name + "\n" + error); }
            }
            Console.WriteLine($"{tests.Count - failures}/{tests.Count} GLPI connector scenarios passed.");
            return failures == 0 ? 0 : 1;
        }
        finally { Directory.Delete(root, true); }
    }
}
