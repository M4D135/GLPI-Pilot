using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record OperatorState(string Assigned,string Active,string[] Choices,bool CanConfigure);
    private AdministrationCapabilities.Assignment _assignment = AdministrationCapabilities.Deployment();
    private string? _preferredAudience;
    private static string OperatorFile => Path.Combine(AppPaths.DataRoot,"operator-profile.json");

    private string? ReadAudience()
    {
        try
        {
            if (File.Exists(OperatorFile) && new FileInfo(OperatorFile).Length <= 128)
                {
                var saved = JsonSerializer.Deserialize<string>(File.ReadAllText(OperatorFile));
                return AdministrationCapabilities.Choices(_assignment.Ceiling).Contains(saved) ? saved : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

#if GLPI_PILOT_RUST
    private string CurrentAudience => OperatorView().Active;
    private OperatorState OperatorView()
    {
        var assignment = _assignment;
        return RustDesktop.Call<OperatorState>(new { kind = "profile", assignment.Ceiling,
            assignment.Initial, assignment.CanConfigure, preferred = _preferredAudience });
    }
#else
    private string CurrentAudience => _preferredAudience switch
    {
        "user" => "user",
        "tech" when _assignment.Ceiling is "tech" or "admin" => "tech",
        "admin" when _assignment.Ceiling == "admin" => "admin",
        _ => _assignment.Initial
    };

    private OperatorState OperatorView() => new(_assignment.Ceiling, CurrentAudience,
        AdministrationCapabilities.Choices(_assignment.Ceiling), _assignment.CanConfigure);
#endif
    private bool ConversationOnly => CurrentAudience == "user";
#if !GLPI_PILOT_RUST
    private static bool UserOperation(string name) => name is "app.bootstrap" or "app.close" or "session.get" or "profile.select" or "profile.configure"
        or "operations.cancel" or "assistant.ask" or "assistant.picture.read" or "relais.agent.unload" or "relais.agent.resume" or "relais.warm" or "relais.agent.status" or "relais.agent.ask" or "relais.agent.connect"
        or "relais.chat.status" or "relais.generation.status"
        or "relais.kbza.status" or "relais.kbza.operation"
        or "relais.memory.list" or "relais.memory.save" or "relais.memory.dismiss" or "relais.memory.feedback" or "relais.memory.correct"
        or "relais.memory.forget.preview" or "relais.memory.clear.preview" or "relais.memory.forget"
        or "relais.ticket.create.prepare" or "relais.ticket.create.confirm" or "relais.ticket.create.cancel";
#else
    private static bool UserOperation(string name) =>
        RustDesktop.Call<bool>(new { kind = "userOperation", name });
#endif
    private void CheckOperatorOperation(string operation)
    {
        if (ConversationOnly && !UserOperation(operation))
            throw new InvalidOperationException("Cette opération nécessite le profil Technicien ou Administrateur.");
    }
    private void RegisterOperatorProfiles()
    {
        Register("session.get",(_,_) => Task.FromResult<object?>(SessionState()));
        Register("profile.select",(args,_) => SetOperatorProfileAsync(Text(args,"audience",16),false));
        Register("profile.configure",(args,_) => SetOperatorProfileAsync(Text(args,"assigned",16),true));
    }
    private async Task<object?> SetOperatorProfileAsync(string role,bool configure)
    {
        if (SessionLocked || IsTestMode || !AdministrationCapabilities.IsProfile(role))
            throw new InvalidOperationException("Changement de profil indisponible dans cette session.");
#if GLPI_PILOT_RUST
        if (!RustDesktop.Call<bool>(new { kind = "canSelect", _assignment.Ceiling, target = role,
            configure, _assignment.CanConfigure, locked = SessionLocked, simulation = IsTestMode }))
            throw new InvalidOperationException(configure ? "La configuration du poste nécessite un administrateur Windows."
                : "Ce profil dépasse l’affectation du compte Windows.");
#endif
        if (configure)
        {
            if (!_assignment.CanConfigure) throw new InvalidOperationException("La configuration du poste nécessite un administrateur Windows.");
            AdministrationCapabilities.Configure(role);
            _assignment = AdministrationCapabilities.Deployment();
        }
        var deployment = _assignment;
        if (!AdministrationCapabilities.Choices(deployment.Ceiling).Contains(role))
        {
            if (!configure) throw new InvalidOperationException("Ce profil dépasse l’affectation du compte Windows.");
            role = deployment.Initial; // A SID-specific policy takes precedence over the workstation default.
        }
        var previousAudience = CurrentAudience;
        var file = OperatorFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(role)); File.Move(temp,file,true); }
        finally { File.Delete(temp); }
        _preferredAudience = role;
        ReconsiderRelaisDocumentWork();
        ReconsiderTicketSearchIndexWork();
        EditorOpen = false;
        ClearRelaisFiles();
        _relaisChats.Clear(); _relaisActionProof = null;
        Revision++; InvalidatePreparedActions();
        if (previousAudience != role || configure) await Browser.ForgetRelaisSupportSessionAsync().ConfigureAwait(false);
        var session = SessionState();
        Publish("session.changed",session);
        return new { profile = OperatorView(),session };
    }
}
