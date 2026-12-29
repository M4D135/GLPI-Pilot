// The state, six handlers and review helpers below are verbatim from
// 6.3.1 PilotApplication.SimulationIntegrations. Only the test host is local.
using System.Text.Json;
using GlpiPilot.Core;
var result=await new Probe().Exercise();
File.WriteAllText(args.Single(),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}).Replace("\r\n","\n")+"\n");
class Probe{
    private string _simulationInstalledVersion = AppPaths.ApplicationVersion;
    private string? _simulationPreviousVersion;
    private string? _simulationSelectedArchive;
    private SimulationUpdatePlan? _simulationUpdatePlan;
    private object? _simulationUpdateOutcome;
    private const string SimulationArchiveHash = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string SimulationCommit = "2222222222222222222222222222222222222222";
    private sealed record SimulationUpdatePlan(string Token, string Version, string Edition, bool IsRollback, string Policy);


    private string _root="";
    private readonly Dictionary<string,Func<JsonElement,CancellationToken,Task<object?>>> calls=new();
    private void ReplaceSimulationOperation(string k,Func<JsonElement,CancellationToken,Task<object?>> f)=>calls.Add(k,f);
    private string DataPath(string name)=>Path.Combine(_root,name);
    private static void Publish(string _,object value){}
    private static string TerrainDigest(UpdatePolicy p)=>JsonSerializer.Serialize(p);
    private static bool Flag(JsonElement e,string k)=>e.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.True;
    private static string Text(JsonElement e,string k,int n)=>e.TryGetProperty(k,out var v)&&v.GetString() is string s&&s.Length<=n?s:"";
    private static T TerrainRead<T>(JsonElement e,string k,int max)=>e.GetProperty(k).Deserialize<T>()!;
    private void Register(){
        ReplaceSimulationOperation("update.state", (args, ct) => Task.FromResult<object?>(SimulationUpdateState()));
        ReplaceSimulationOperation("update.policy", (args, ct) =>
        {
            var policy = TerrainRead<UpdatePolicy>(args, "policy", 2000); policy.Validate(); ct.ThrowIfCancellationRequested();
            policy.Save(DataPath("update-policy.json")); _simulationUpdatePlan = null;
            return Task.FromResult<object?>(SimulationUpdateState());
        });
        ReplaceSimulationOperation("update.selectArchive", (args, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            _simulationSelectedArchive = "GLPI-Pilot_" + SimulationNextVersion() + "_PROD_SIMULATION.zip"; _simulationUpdatePlan = null;
            return Task.FromResult<object?>(new { name = _simulationSelectedArchive, bytes = 4096, sha256 = SimulationArchiveHash, commit = SimulationCommit, simulation = true });
        });
        ReplaceSimulationOperation("update.prepareLocal", (args, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (_simulationSelectedArchive is null) throw new InvalidOperationException("Choisissez d’abord le pack de démonstration.");
            if (Text(args, "sha256", 64) != SimulationArchiveHash || Text(args, "commit", 40) != SimulationCommit)
                throw new InvalidDataException("Les références saisies ne correspondent pas au pack de simulation. Reprenez les références affichées à sa sélection.");
            return Task.FromResult<object?>(PrepareSimulationUpdate(SimulationNextVersion(), "PROD", false));
        });
        ReplaceSimulationOperation("update.prepareRollback", (args, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Flag(args, "confirmed")) throw new InvalidDataException("Confirmez la préparation du retour arrière simulé.");
            var version = _simulationPreviousVersion ?? SimulationOlderVersion();
            return Task.FromResult<object?>(PrepareSimulationUpdate(version, "PROD", true));
        });
        ReplaceSimulationOperation("update.install", (args, ct) =>
        {
            ct.ThrowIfCancellationRequested(); var plan = _simulationUpdatePlan;
            if (plan is null || !Flag(args, "confirmed") || Text(args, "token", 40) != plan.Token || Text(args, "version", 32) != plan.Version)
                throw new InvalidOperationException("Confirmez le pack de simulation préparé et sa version.");
            if (plan.Policy != TerrainDigest(UpdatePolicy.Load(DataPath("update-policy.json"))))
                throw new InvalidOperationException("La politique a changé ; préparez de nouveau le scénario.");
            var previous = _simulationInstalledVersion; _simulationInstalledVersion = plan.Version; _simulationPreviousVersion = previous;
            _simulationUpdateOutcome = new
            {
                at = DateTimeOffset.Now, state = plan.IsRollback ? "simulation-rolled-back" : "simulation-installed", version = plan.Version,
                detail = plan.IsRollback ? "Retour arrière simulé terminé. L’installation réelle est inchangée." : "Mise à jour simulée terminée ; sauvegarde d’exemple disponible pour essayer le retour arrière.",
                backupPath = "Sauvegarde virtuelle de la simulation", simulation = true
            };
            _simulationUpdatePlan = null;
            Publish("update.progress", new { message = "Simulation · scénario terminé. L’application reste ouverte et aucun binaire réel n’a été remplacé." });
            return Task.FromResult<object?>(new { closing = false, version = plan.Version, simulation = true, state = SimulationUpdateState() });
        });
    }

    private object SimulationUpdateState() => new
    {
        version = _simulationInstalledVersion, actualVersion = AppPaths.ApplicationVersion,
        installRoot = "Installation virtuelle · simulation", policy = UpdatePolicy.Load(DataPath("update-policy.json")), windows = true,
        archive = _simulationSelectedArchive is null ? null : new { name = _simulationSelectedArchive },
        prepared = _simulationUpdatePlan is null ? null : SimulationPreparedReview(_simulationUpdatePlan),
        outcome = _simulationUpdateOutcome, automatic = false, simulation = true
    };
    private object PrepareSimulationUpdate(string version, string edition, bool rollback)
    {
        _simulationUpdatePlan = new(Guid.NewGuid().ToString("N"), version, edition, rollback, TerrainDigest(UpdatePolicy.Load(DataPath("update-policy.json"))));
        return SimulationPreparedReview(_simulationUpdatePlan);
    }
    private static object SimulationPreparedReview(SimulationUpdatePlan plan) => new
    {
        plan.Token, plan.Version, plan.Edition, commit = SimulationCommit, archiveSha256 = SimulationArchiveHash,
        files = 0, plan.IsRollback, simulation = true,
        signature = new { status = "simulation", publisher = "Exemple local", certificateSha256 = "", description = "Scénario simulé · aucune signature ni archive réelle contrôlée" },
        backup = "Sauvegarde virtuelle de la simulation"
    };
    private string SimulationNextVersion()
    {
        var current = Version.Parse(_simulationInstalledVersion);
        return new Version(current.Major, current.Minor, Math.Max(0, current.Build) + 1).ToString(3);
    }
    private string SimulationOlderVersion()
    {
        var current = Version.Parse(_simulationInstalledVersion);
        return new Version(current.Major, current.Minor, Math.Max(0, current.Build - 1)).ToString(3);
    }

    public async Task<object> Exercise(){
        _root=Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-").FullName;
        try{
            Register();
            async Task<JsonElement> Run(string k,object p)=>JsonSerializer.SerializeToElement(await calls["update."+k](JsonSerializer.SerializeToElement(p),default),new JsonSerializerOptions(JsonSerializerDefaults.Web));
            async Task<string> Fail(string k,object p){try{await Run(k,p);return "";}catch(Exception e)when(e is InvalidDataException or InvalidOperationException){return e.Message;}}
            var before=await Run("state",new{});
            var missing=await Fail("prepareLocal",new{});
            var archive=await Run("selectArchive",new{});
            var bad=await Fail("prepareLocal",new{});
            var plan=await Run("prepareLocal",archive);
            var unapproved=await Fail("install",plan);
            var req=new{token=plan.GetProperty("token"),version=plan.GetProperty("version"),confirmed=true};
            var install=await Run("install",req);
            var replay=await Fail("install",req);
            var undo=await Fail("prepareRollback",new{});
            var back=await Run("prepareRollback",new{confirmed=true});
            var done=await Run("install",new{token=back.GetProperty("token"),version=back.GetProperty("version"),confirmed=true});
            return new{missing,bad,unapproved,replay,undo,archive,initial=before.GetProperty("version"),next=install.GetProperty("version"),previous=done.GetProperty("version"),installed=install.GetProperty("state").GetProperty("outcome").GetProperty("state"),rolled=done.GetProperty("state").GetProperty("outcome").GetProperty("state"),signature=plan.GetProperty("signature")};
        }finally{Directory.Delete(_root,true);}
    }
}
