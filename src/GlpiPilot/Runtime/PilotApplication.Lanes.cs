using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // An operation is exclusive unless it is named here, after reading what its handler touches. A question reads the settings,
    // the loaded observation, the library file and the workplace document. The operations named below never use the GLPI browser,
    // never bump the revision, and replace these objects whole instead of changing them in place.
    private OperationLane LaneOf(string operation, JsonElement arguments) => operation switch
    {
        // They last as long as the model takes to write, and change nothing that another page shows.
        "assistant.ask" or "relais.agent.ask" or "library.relais.ask"
            or "relais.files.assist" or "relais.files.web" or "relais.pilot.navigate" => OperationLane.Question,

        // The frame of the application: reads of the memory, and the appearance, which no question reads.
        "session.get" or "settings.get" or "identity.get" or "operations.list" or "app.copy" or "app.appearance"
            or "workplace.reminders.check" or "library.collection.reception" => OperationLane.Beside,
        // The words of a picture pasted while a question runs: Windows reads them in a process of its own, from the bytes received.
        "assistant.picture.read" => OperationLane.Beside,
        // A setting that changes the source or the rules of the session waits, or stops the question (StopsQuestions).
        "settings.save" => ReadSentSettings(arguments) is { } sent
            && SourceContextSignature(Settings) == SourceContextSignature(sent)
            && SessionConfigurationSignature(Settings) == SessionConfigurationSignature(sent) ? OperationLane.Beside : OperationLane.Exclusive,

        // Home: projections of the loaded observation and of the workplace document.
        "workplace.overview" or "workplace.overview.rows" or "workplace.day.get" or "calendar.summary"
            or "dashboard.business.bootstrap" or "alerts.get" or "workplace.queue.move" => OperationLane.Beside,

        // Planning: rows of the loaded observation, and short transactions of the local team file. A resource or an identity
        // changes the settings of the session: it stays exclusive.
        "records.list" or "calendar.get" or "calendar.item" or "calendar.tickets" or "calendar.forTicket" or "calendar.conflicts.list"
            or "calendar.preview" or "calendar.suggest" or "calendar.save" or "calendar.shift" or "calendar.remove" or "calendar.undo" => OperationLane.Beside,

        // Library: reads of the local file, each on its own connection.
        "library.get" or "library.search" or "library.ticket" or "library.open" or "library.capture.latest" or "library.capture.entries"
            or "sharing.business.status" or "workspace.list" => OperationLane.Beside,

        // Tickets: the kept copies and the personal notes. Reading GLPI again, or preparing an action, uses the browser: exclusive.
        "workplace.get" or "workplace.scope" or "workplace.preferences.save" or "workplace.personal.save" or "workplace.draft.save"
            or "workplace.ticket.list" or "workplace.ticket.open" or "workplace.ticket.close" or "workplace.ticket.section" or "workplace.ticket.cell"
            or "workplace.ticket.position" or "workplace.ticket.search" or "workplace.ticket.insights" or "workplace.ticket.links"
            or "workplace.ticket.intelligence" or "workplace.ticket.recurrence" or "workplace.ticket.compare" => OperationLane.Beside,
        "records.schema" or "records.cell" or "records.columns" or "records.views" => OperationLane.Beside,

        // Dashboards: calculations on the loaded observation. The first view of the sites completes that observation: exclusive.
        "dashboard.get" => arguments.TryGetProperty("businessView", out var view) && view.ValueKind == JsonValueKind.String && view.ValueEquals("sites")
            && Locations is null ? OperationLane.Exclusive : OperationLane.Beside,
        "dashboard.data" or "dashboard.rows" or "dashboard.catalog" or "dashboard.layout.get" or "dashboard.selection.get" or "dashboard.history" => OperationLane.Beside,

        // Données, Réglages and the library wait for these before they show anything else: reads of local files, of the loaded
        // observation and of the index. Whatever starts or changes one of them is exclusive.
        "cache.state" or "records.quality" or "deployment.state" or "library.index.get" => OperationLane.Beside,

        // The trial asks one question after another: its page is read, graded and stopped meanwhile, each time under its own lock. What the tickets
        // taught is read from the library file; whatever starts, keeps or refuses a sheet is exclusive.
        "trial.state" or "trial.pause" or "trial.finish" or "trial.item" or "trial.grade" or "trial.report" or "trial.copy" or "trial.erase" or "study.view" => OperationLane.Beside,
        _ => OperationLane.Exclusive
    };

    // The person leaves the profile, the source or the file the question is about: its answer would belong to the session just left.
    private bool StopsQuestions(string operation, JsonElement arguments) => operation switch
    {
        "profile.select" or "profile.configure" or "sources.select" or "cache.restore" or "records.file.close" or "records.test.exit" or "app.demo" => true,
        "relais.agent.unload" => !IsTestMode,
        "settings.save" => ReadSentSettings(arguments) is { } sent && SourceContextSignature(Settings) != SourceContextSignature(sent),
        _ => false
    };

    private static AppSettings? ReadSentSettings(JsonElement arguments)
    {
        try
        {
            var sent = Read<AppSettings>(arguments.GetProperty("settings")).Copy();
            ForgetOtherSource(sent); return sent;
        }
        // The handler refuses an unreadable request with its own message.
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidDataException or InvalidOperationException or NullReferenceException) { return null; }
    }

    private static void ForgetOtherSource(AppSettings settings)
    {
        var profile = settings.Sources.SingleOrDefault(source => source.Id == settings.ActiveSourceId);
        if (profile is null || SnapshotStore.SourceKey(profile.Url) != SnapshotStore.SourceKey(settings.PortalUrl)) settings.ActiveSourceId = "";
    }
}
