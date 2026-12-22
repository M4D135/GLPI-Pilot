using GlpiPilot.Core;
using Microsoft.Playwright;

// The canary: invented secrets wherever a ticket can hide one, a model that repeats whatever it is given, and not one word that may come out.
// No model, no GLPI, no network. A real browser reads the pages of the four versions of GLPI.
var browserPath = Environment.GetEnvironmentVariable("GLPI_TEST_CHROMIUM");
if (string.IsNullOrWhiteSpace(browserPath)) { Console.Error.WriteLine("Définir GLPI_TEST_CHROMIUM vers un Chromium de test installé."); return 2; }
var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Canari-" + Guid.NewGuid().ToString("N"));
var (passed, failed) = (0, 0);
try
{
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = browserPath, Headless = true, Args = ["--no-sandbox", "--disable-dev-shm-usage"] });
    List<Nest> nests = [.. Nest.All(), .. await NativeTickets.ReadAsync(browser)];
    foreach (var nest in nests) await Check("Cœur : " + nest.Name, () => CoreCanary.AskAsync(nest, root));
    await Check("Porte : le technicien, sa conversation et son journal", () => DoorCanary.TechnicianAsync(nests));
    await Check("Porte : le technicien qui demande comme un demandeur", () => DoorCanary.RequesterAsync(nests));
    await Check("Porte : le compte demandeur", () => DoorCanary.RequesterAccountAsync(nests));
    await Check("Porte : un ticket lu dans GLPI pendant la question", () => DoorCanary.LiveAsync(nests));
}
finally { try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(root)) Directory.Delete(root, true); } catch (IOException) { } }
Console.WriteLine($"{passed} contrôles du canari réussis, {failed} en échec.");
return failed == 0 ? 0 : 1;

async Task Check(string name, Func<Task> run)
{
    try { await run(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception error) { failed++; Console.WriteLine("FAIL " + name + "\n  " + (error is InvalidOperationException ? error.Message : error)); }
}

internal static partial class Program
{
    internal static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    internal static void Silent(Ears ears, string word, string told) => Require(ears.Places(word) is not { Length: > 0 } places, "« " + word + " » est sorti (" + told + ") : " + ears.Places(word));
}
