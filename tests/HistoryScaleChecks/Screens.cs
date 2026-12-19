using System.Diagnostics;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

// What a person sees and does in the window: the answer and its cards, the button that stops, a setting saved during a conversation.
internal static class Screens
{
    private static string Cut(string text, int length = 900) => text.Length <= length ? text : text[..length] + "…";

    internal static object Told(Window.Turn turn) => new
    {
        texte = Cut(turn.Screen.Text), mention = turn.Screen.Mark, libelle = turn.Screen.Label, erreur = turn.Screen.Error, comparaison = Cut(turn.Screen.Comparison, 400),
        reperes = turn.Screen.References, fiches = turn.Screen.Cards.Select(card => card.Number + " · " + Cut(card.Title, 90) + (card.Shown ? "" : " (repliée)")).ToArray(),
        proches = turn.Screen.Near, suites = turn.Screen.Next, separateurs = turn.Dividers, etapes = turn.Steps, demande = turn.Request.ValueKind == JsonValueKind.Object ? (object)turn.Request : null
    };

    internal static async Task CheckAsync(Window window, Window.Turn turn, string key, string text, Verdicts.Source[] sources, Report report)
    {
        try { await window.CaptureAsync(Path.Combine(report.Folder, $"ecran-{key}.png")); }
        catch (PlaywrightException error) { report.Line("CAPTURE", new { key, error.Message }); }
        var screen = turn.Screen;
        report.Check($"Fenêtre · {key} : l'avancement est visible pendant l'attente", turn.Steps.Count > 2, string.Join(" | ", turn.Steps.Take(12).Select(step => $"{step.Seconds} s {Cut(step.Text, 70)}")));
        if (text.Length == 0) { report.Line("ECRAN_SANS_REDACTION", new { key, ecran = Cut(screen.Whole, 1500) }); return; }
        var (told, seen) = (Window.Layout(text), Window.Layout(screen.Text));
        report.Check($"Fenêtre · {key} : la réponse affichée est celle de l'application", told == seen, told == seen ? $"{seen.Length} caractères" : Difference(told, seen));
        bool Right(Window.Card card) => int.TryParse(card.Number, out var number) && number >= 1 && number <= sources.Length
            && (sources[number - 1].Ticket.Length == 0 || card.Title.Contains(sources[number - 1].Ticket, StringComparison.Ordinal));
        report.Check($"Fenêtre · {key} : chaque repère ouvre la fiche de son ticket", turn.LinksOpen && screen.Cards.All(Right) && screen.References.All(number => screen.Cards.Any(card => card.Number == number)),
            $"{screen.References.Length} repères, {screen.Cards.Length} fiches affichées pour {sources.Length} sources");
    }

    private static string Difference(string told, string seen)
    {
        var at = 0;
        while (at < told.Length && at < seen.Length && told[at] == seen[at]) at++;
        static string Around(string text, int at) => text[Math.Max(0, at - 30)..Math.Min(text.Length, at + 60)].Replace('\n', '⏎');
        return $"au caractère {at} : application « {Around(told, at)} », écran « {Around(seen, at)} »";
    }

    // The button of the page as soon as the model works, or in the search when it has not begun within a minute.
    internal static async Task CancelAsync(Session session, Window window, string question, TimeSpan ceiling, Report report)
    {
        var turn = await window.AskAsync(question, false, ceiling, (seconds, step) => seconds > 60 || step.Contains(RelaisHarness.Thinking, StringComparison.Ordinal));
        var watch = Stopwatch.StartNew();
        await session.Call("relais.agent.status", new { });
        var free = watch.Elapsed.TotalSeconds;
        var clicked = turn.Steps.LastOrDefault(step => step.Text == Window.Stopping)?.Seconds ?? -1;
        report.Line("ARRET_ECRAN", new { etapes = turn.Steps, ecran = Cut(turn.Screen.Whole), libreApresSecondes = Math.Round(free, 1) });
        report.Check("Fenêtre · bouton Arrêter : l'écran confirme l'arrêt", clicked >= 0 && turn.Screen.Whole.Contains("Réponse arrêtée", StringComparison.Ordinal),
            clicked >= 0 ? $"{turn.Steps.Last().Seconds - clicked:F1} s après le clic" : "le banc n'a pas cliqué : réponse terminée avant");
        report.Check("Fenêtre · bouton Arrêter : l'application répond de nouveau sans attendre la fin de la rédaction", free < 20, $"{free:F1} s");
    }

    // A setting that leaves the source as it is renews the views, like a table collected again. The conversation goes on.
    internal static async Task SaveBetweenAsync(Session session, Window window, Report report)
    {
        var (before, revision) = (await window.MessagesAsync(), session.App.Revision);
        var settings = session.App.Settings.Copy(); settings.MaxRows++;
        var error = "";
        try { await session.App.ExecuteAsync("settings.save", JsonSerializer.SerializeToElement(new { settings, revision }, PilotApplication.Json)); }
        catch (Exception problem) when (problem is not OperationCanceledException) { error = problem.Message; }
        await Task.Delay(3000);
        var after = await window.MessagesAsync();
        report.Check("Fenêtre · réglage enregistré pendant la conversation : l'échange reste affiché", error.Length == 0 && session.App.Revision > revision && before > 0 && after == before,
            $"{before} messages avant, {after} après, révision {revision} puis {session.App.Revision} {error}");
    }

    // What the application did meanwhile, in its own order: a collection at opening holds the questions back.
    internal static void Operations(string key, IReadOnlyList<(double Seconds, string Name, JsonElement Data)> events, Report report)
    {
        var told = events.Where(item => item.Name == "operation.state").Select(item => $"{item.Seconds:F1} s {(Stages.Flag(item.Data, "busy") ? "début" : "fin")} {Stages.Text(item.Data, "operation")}").ToArray();
        report.Line("OPERATIONS", new { key, revisions = events.Where(item => item.Name == "session.changed").Select(item => $"{item.Seconds:F1} s · {Stages.Int(item.Data, "revision")} · {Stages.Int(item.Data, "rows")} lignes").ToArray(), operations = told.Take(60).ToArray() });
    }

    internal static void Finish(Window window, Report report)
    {
        report.Line("FENETRE_FIN", new { operations = window.Operations, erreurs = window.Errors.Take(10).ToArray(), externes = window.ExternalRequests });
        report.Check("Fenêtre : aucune erreur de script", window.Errors.IsEmpty, string.Join(" ; ", window.Errors.Take(3)));
        report.Check("Fenêtre : aucune requête hors de l'application", window.ExternalRequests == 0, window.ExternalRequests.ToString());
    }
}
