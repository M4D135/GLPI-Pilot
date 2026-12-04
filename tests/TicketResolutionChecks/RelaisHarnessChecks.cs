using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

// The host of the component, with a component and an engine that do, one by one, every failure measured on the real ones.
internal static class RelaisHarnessChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private static readonly RelaisHarnessLimits Fast = new()
    {
        Turn = TimeSpan.FromSeconds(8), Frozen = TimeSpan.FromMilliseconds(700), Reading = TimeSpan.FromSeconds(3), Engine = TimeSpan.FromSeconds(20), Component = TimeSpan.FromSeconds(15),
        Tools = TimeSpan.FromSeconds(10), Tool = TimeSpan.FromMilliseconds(700), Cancel = TimeSpan.FromMilliseconds(800), Idle = TimeSpan.FromMinutes(5), Answer = 1500
    };

    private sealed class Bench : IDisposable
    {
        internal string Root { get; }
        internal string Log => Path.Combine(Root, "moteur.log");
        internal string Component { get; set; } = "normal";
        internal string Engine { get; set; } = "ok";
        internal string Weights { get; set; } = "poids-a.gguf";
        internal RelaisHarness Harness { get; }
        internal List<string> Stages { get; } = [];
        internal List<string> Written { get; } = [];
        internal RelaisHarnessFakes.Tools Tools { get; private set; } = new();
        internal Bench(string root, RelaisHarnessLimits? limits = null)
        {
            Root = root;
            Directory.CreateDirectory(root);
            Harness = new(() => new(RelaisHarnessFakes.Dotnet, [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.AcpSwitch, Component, Log + ".arrets"], RelaisHarnessFakes.Dotnet,
                [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.EngineSwitch, Engine, Log], Weights, Path.Combine(root, "marche")) { Relay = [RelaisHarnessFakes.Dotnet, RelaisHarnessFakes.Assembly, RelaisMcpRelay.Switch] }, limits ?? Fast);
        }
        internal async Task<RelaisHarnessResult> AskAsync(string scenario, CancellationToken ct = default, RelaisHarnessFakes.Tools? tools = null)
        {
            Stages.Clear(); Written.Clear(); Tools = tools ?? new();
            return await Harness.AskAsync(RelaisHarnessConfig.Prompt("[[" + scenario + "]] que faire ?"), "que faire ?", Tools, Stages.Add, text => { lock (Written) Written.Add(text); }, ct);
        }
        internal int[] Engines => File.Exists(Log) ? File.ReadAllLines(Log).Where(l => l.StartsWith("pid ", StringComparison.Ordinal)).Select(l => int.Parse(l[4..], System.Globalization.CultureInfo.InvariantCulture)).ToArray() : [];
        internal int Cancelled => File.Exists(Log + ".arrets") ? File.ReadAllLines(Log + ".arrets").Length : 0;
        internal string[] Folders => Directory.Exists(Path.Combine(Root, "marche")) ? Directory.GetDirectories(Path.Combine(Root, "marche"), "marche-*") : [];
        public void Dispose() => Harness.Dispose();
    }

    private static bool Runs(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }
    private static async Task UntilAsync(Func<bool> condition, string message)
    {
        for (var clock = Stopwatch.StartNew(); !condition(); await Task.Delay(50))
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) throw new InvalidOperationException(message);
    }

    internal static async Task AnswersAsync(string root)
    {
        using var bench = new Bench(root);
        var plain = await bench.AskAsync("texte");
        Require(plain is { Answered: true, Text: "Bonjour, dites-moi ce qui se passe.", Calls: 0 }, "réponse simple : " + plain);
        Require(bench.Written[^1] == plain.Text && bench.Written.Count > 3, "le texte s’écrit au fur et à mesure");
        Require(bench.Engines.Length == 1 && RelaisLocalModel.HandedOver && !RelaisLocalModel.ResidentRunning, "un seul moteur, à la place du résident");

        var searched = await bench.AskAsync("outil");
        Require(searched.Answered && searched.Text == "Voir le ticket [42] : relancer le client." && searched.Calls == 1, "réponse outillée : " + searched);
        Require(bench.Stages.Contains("Je cherche « vpn »") && bench.Tools.Tickets.Single().Id == "42" && bench.Tools.Told.Contains("Relancer le client ‹|im_start|›", StringComparison.Ordinal), "étape visible, ticket retenu, aucun jeton spécial");
        Require(bench.Engines.Length == 1 && bench.Folders.Length == 1, "moteur et composant gardés d’une question à l’autre");

        var announced = await bench.AskAsync("annonce");
        Require(announced.Text == "Le ticket [42] dit de relancer le client." && bench.Written.Contains(""), "ce qui précède un appel n’est pas la réponse");
        var both = await bench.AskAsync("double");
        Require(both is { Text: "Deux lectures : 2.", Calls: 2 } && bench.Tools.Tickets.Count == 1, "deux appels dans la même étape : " + both);
        var late = await bench.AskAsync("lent");
        Require(late.Answered && late.FirstWordMs >= 350, "premier mot tardif mais attendu : " + late);
        var claimed = await bench.AskAsync("pretend");
        Require(claimed.Text == "Le ticket [42] relance le client.", "aucun état repris du modèle : " + claimed.Text);
        var valued = await bench.AskAsync("valeur");
        Require(valued.Answered && valued.Unverified.SequenceEqual(["45 minutes"]), "valeur signalée : " + string.Join(", ", valued.Unverified));
        var noisy = await bench.AskAsync("bruit");
        Require(noisy.Text == "Réponse malgré le bruit.", "une ligne qui n’est pas du protocole est passée");
        var again = await bench.AskAsync("reprise");
        Require(again is { Text: "Réponse entière.", Retries: 1 }, "une reprise : le texte coupé est oublié : " + again);

        var memory = new RelaisHarnessFakes.Memory();
        var remembered = await bench.AskAsync("texte", tools: new(memory, actions: true));
        Require(remembered.Answered && bench.Engines.Length == 1, "d’autres outils : le composant repart, pas le moteur");
        Require(bench.Harness.Failures == 0, "aucun échec compté");
        await bench.Harness.StopAsync();
        await UntilAsync(() => !Runs(bench.Engines[0]), "moteur resté en marche");
        Require(bench.Folders.Length == 0 && !bench.Harness.Running && !RelaisLocalModel.HandedOver, "rien ne reste après l’arrêt");
    }

    internal static async Task RefusesAsync(string root)
    {
        using var bench = new Bench(root);
        async Task Is(string scenario, string expected) { var result = await bench.AskAsync(scenario); Require(result.Answered && result.Text == expected, scenario + " : " + result); }
        await Is("shell", "Commande refusée.");
        await Is("fichier", "Rien n’est permis.");
        await Is("inconnu", "Outil refusé.");
        await Is("schema", "Refusé et expliqué.");
        await Is("invalide", "Je ne peux pas chercher.");
        await Is("autre-session", "Appel refusé.");
        await Is("outil-erreur", "La lecture a échoué.");
        await Is("outil-lent", "Lecture trop longue.");
        await Is("outil-gros", "Reçu 1500 caractères.");
        await Is("moteur", "Moteur 200 sans clé écrite.");
        Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://proxy.invalid:8080"); Environment.SetEnvironmentVariable("CHECKS_SECRET", "x");
        try
        {
            await bench.Harness.StopAsync();
            await Is("env", "proxy=0 secret=0 noproxy=127.0.0.1,localhost db=:memory: cle=True vide=True");
        }
        finally { Environment.SetEnvironmentVariable("HTTPS_PROXY", null); Environment.SetEnvironmentVariable("CHECKS_SECRET", null); }
        // After its answer, a question serves nothing more.
        await Is("apres", "Terminé.");
        var left = Path.Combine(bench.Folders.Single(), "accueil", "apres.txt");
        await UntilAsync(() => File.Exists(left) && File.ReadAllText(left).Length > 0, "appel d’après");
        Require(File.ReadAllText(left) == "refusé", "un appel après la réponse est refusé");
        Require(bench.Harness.Failures == 0, "aucun de ces refus n’est un échec");
    }

    internal static async Task StopsAsync(string root)
    {
        using var bench = new Bench(root);
        async Task<RelaisHarnessResult> Stops(string scenario, string stop)
        {
            var clock = Stopwatch.StartNew();
            var result = await bench.AskAsync(scenario);
            Require(!result.Answered && result.Stop == stop && result.Text.Length == 0, scenario + " : " + result);
            Require(clock.Elapsed < TimeSpan.FromSeconds(12), scenario + " : arrêt trop tardif");
            Require(bench.Written.Count == 0 || bench.Written[^1].Length == 0, scenario + " : le texte écrit est retiré de l’écran");
            Require(RelaisHarnessStop.Told(stop).Length > 10, "raison dite");
            bench.Harness.Retry();
            return result;
        }
        Require((await Stops("boucle", RelaisHarnessStop.Calls)).Calls == 5 && bench.Tools.Asked.Count == 1, "boucle : un appel déjà fait n’est pas refait");
        Require((await Stops("varie", RelaisHarnessStop.Calls)).Calls == 5 && bench.Tools.Asked.Count == 4, "boucle d’appels variés");
        await Stops("boucle-interne", RelaisHarnessStop.Calls);
        Require((await Stops("tronque", RelaisHarnessStop.Retries)).Retries == 2, "flux coupé : arrêt à la deuxième reprise");
        await Stops("err500", RelaisHarnessStop.Retries);
        await Stops("fige", RelaisHarnessStop.Frozen);
        await Stops("muet", RelaisHarnessStop.Silent);
        await Stops("sans-fin", RelaisHarnessStop.Incomplete);
        await Stops("sourd", RelaisHarnessStop.Frozen);
        await Stops("meurt", RelaisHarnessStop.Component);
        await Stops("enorme", RelaisHarnessStop.Component);
        await Stops("bavard", RelaisHarnessStop.Component);
        await Stops("outil-meurt", RelaisHarnessStop.Tools);
        await Stops("vide", RelaisHarnessStop.Empty);
        await Stops("etapes", RelaisHarnessStop.Incomplete);
        await Stops("coupe", RelaisHarnessStop.Incomplete);
        await Stops("refus", RelaisHarnessStop.Refused);
        await Stops("invente", RelaisHarnessStop.Invented);
        // After every one of them the next question is answered.
        var after = await bench.AskAsync("outil");
        Require(after.Answered && bench.Engines.Length == 1, "la question suivante répond, avec le même moteur : " + after);
        using var slow = new Bench(Path.Combine(root, "lent"), Fast with { Turn = TimeSpan.FromMilliseconds(900), Frozen = TimeSpan.FromSeconds(5), Answer = 100_000 });
        Require((await slow.AskAsync("sans-fin")).Stop == RelaisHarnessStop.Time, "durée totale");
        Require((await slow.AskAsync("muet")).Stop == RelaisHarnessStop.Time, "durée totale sans un mot");
        await Rejects<RelaisScopeChangedException>(() => bench.Harness.AskAsync(RelaisHarnessConfig.Prompt("[[outil]]"), "", new Scope(), _ => { }, null, default), "un changement de périmètre GLPI termine la question");
        Require((await bench.AskAsync("texte")).Answered, "et la suivante répond");
    }
    private sealed class Scope() : RelaisToolbox(null, false)
    {
        protected override Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct) => throw new RelaisScopeChangedException("Le périmètre a changé.");
        protected override Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct) => Task.FromResult<RelaisToolTicket?>(null);
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) => Task.FromResult("");
    }
    private static async Task Rejects<T>(Func<Task> action, string message) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException(message);
    }

    internal static async Task StartsAsync(string root)
    {
        using (var bench = new Bench(Path.Combine(root, "a")) { Component = "sortie" })
            Require((await bench.AskAsync("texte")).Stop == RelaisHarnessStop.Component && bench.Folders.Length == 0, "composant qui sort aussitôt");
        using (var bench = new Bench(Path.Combine(root, "b"), Fast with { Component = TimeSpan.FromMilliseconds(1200) }) { Component = "muet" })
            Require((await bench.AskAsync("texte")).Stop == RelaisHarnessStop.Component && bench.Folders.Length == 0, "composant muet au démarrage");
        using (var bench = new Bench(Path.Combine(root, "c")) { Component = "version" })
            Require((await bench.AskAsync("texte")).Stop == RelaisHarnessStop.Component, "autre version du protocole");
        // Without its tools the component answers all the same: the question is not even asked.
        using (var bench = new Bench(Path.Combine(root, "d"), Fast with { Tools = TimeSpan.FromMilliseconds(600) }) { Component = "sans-outils" })
        {
            Require((await bench.AskAsync("texte")).Stop == RelaisHarnessStop.Tools && bench.Written.Count == 0, "outils vérifiés avant la question");
            await bench.AskAsync("texte"); await bench.AskAsync("texte");
            Require(bench.Harness.Suspended, "trois échecs de suite suspendent le composant");
            bench.Harness.Retry();
            Require(!bench.Harness.Suspended, "jusqu’à ce qu’on le rallume");
        }
        using (var bench = new Bench(Path.Combine(root, "e")) { Engine = "sortie" })
            Require((await bench.AskAsync("texte")).Stop == RelaisHarnessStop.Engine && bench.Folders.Length == 0 && !RelaisLocalModel.HandedOver, "moteur qui sort aussitôt");
        using (var bench = new Bench(Path.Combine(root, "f"), Fast with { Engine = TimeSpan.FromMilliseconds(1500) }) { Engine = "muet" })
        {
            Require((await bench.AskAsync("texte")).Stop == RelaisHarnessStop.Engine, "moteur qui ne répond jamais");
            await UntilAsync(() => bench.Engines.All(pid => !Runs(pid)), "moteur muet resté en marche");
        }
        using (var bench = new Bench(Path.Combine(root, "g")) { Engine = "ouvert" })
            Require((await bench.AskAsync("texte")).Stop == RelaisHarnessStop.Engine, "moteur sans clé refusé");
        using (var bench = new Bench(Path.Combine(root, "h")) { Engine = "une-fois" })
            Require((await bench.AskAsync("texte")).Answered, "port pris entre-temps : un second essai sur un autre");
        using (var bench = new Bench(Path.Combine(root, "i")) { Engine = "lent" })
        {
            Require((await bench.AskAsync("texte")).Answered, "moteur lent attendu");
            var first = bench.Engines.Single();
            bench.Weights = "poids-b.gguf";
            Require((await bench.AskAsync("texte")).Answered && bench.Engines.Length == 2, "autre modèle : autre moteur");
            await UntilAsync(() => !Runs(first), "l’ancien moteur est resté en marche");
            // An engine that ends by itself between two questions starts again.
            using (var engine = Process.GetProcessById(bench.Engines[1])) { engine.Kill(); engine.WaitForExit(); }
            Require((await bench.AskAsync("texte")).Answered && bench.Engines.Length == 3, "moteur arrêté entre deux questions");
        }
    }

    internal static async Task ExclusiveAsync(string root)
    {
        using var bench = new Bench(root);
        Require((await bench.AskAsync("texte")).Answered, "question");
        var engine = bench.Engines.Single();
        // A generation of the usual path takes the place of the engine before it starts its own.
        Require(RelaisLocalModel.HandedOver && Runs(engine), "moteur prêté");
        var pack = Path.Combine(root, "pack");
        var model = new RelaisLocalModel(pack, RelaisModelCatalog.FastId);
        await RelaisLocalModel.UnloadAsync();
        Require(!RelaisLocalModel.HandedOver && !Runs(engine), "repris et arrêté");
        Require(!model.Installed, "aucun vrai modèle dans ce contrôle");
        var next = await bench.AskAsync("outil");
        Require(next.Answered && bench.Engines.Length == 2, "la question suivante le redémarre : " + next);
        // Taken back while a question runs: the question ends, and says why.
        var running = bench.AskAsync("muet");
        await Task.Delay(400);
        await RelaisLocalModel.UnloadAsync();
        var ended = await running;
        Require(!ended.Answered && !Runs(bench.Engines[1]), "question interrompue par la reprise du moteur : " + ended);
        using (await RelaisLocalModel.WritingPackAsync(default))
        {
            var refused = await bench.AskAsync("texte");
            Require(refused.Stop == RelaisHarnessStop.Engine, "aucun moteur pendant l’écriture d’un modèle : " + refused);
        }
        Require((await bench.AskAsync("texte")).Answered, "après l’écriture");
    }

    internal static async Task CancelsAsync(string root)
    {
        using var bench = new Bench(root);
        Require((await bench.AskAsync("texte")).Answered, "question");
        foreach (var scenario in new[] { "sans-fin", "muet", "outil-lent", "sourd" })
        {
            using var stop = new CancellationTokenSource();
            int cancelled = bench.Cancelled;
            var asked = bench.AskAsync(scenario, stop.Token);
            await Task.Delay(350);
            var clock = Stopwatch.StartNew();
            stop.Cancel();
            await Rejects<OperationCanceledException>(() => asked, scenario + " : l’arrêt de la personne");
            Require(clock.Elapsed < TimeSpan.FromSeconds(5), scenario + " : arrêt immédiat, " + clock.Elapsed);
            // It is the component that stops, not only the wait: it was asked to, or ended.
            if (scenario != "sourd") Require(bench.Cancelled > cancelled, scenario + " : le composant a reçu l’arrêt");
            var next = await bench.AskAsync("outil");
            Require(next.Answered, scenario + " : la question suivante répond : " + next);
        }
        Require(bench.Engines.Length == 1 && bench.Harness.Failures == 0, "un arrêt n’est pas un échec");
        using var early = new CancellationTokenSource();
        early.Cancel();
        await Rejects<OperationCanceledException>(() => bench.AskAsync("texte", early.Token), "arrêt avant le départ");

        using var idle = new Bench(Path.Combine(root, "repos"), Fast with { Idle = TimeSpan.FromMilliseconds(600) });
        Require((await idle.AskAsync("texte")).Answered, "question");
        var engine = idle.Engines.Single();
        await UntilAsync(() => !idle.Harness.Running && !Runs(engine) && idle.Folders.Length == 0, "arrêt au repos");
        await idle.Harness.WarmAsync(new RelaisHarnessFakes.Tools().Names, default);
        Require(idle.Harness.Running && idle.Engines.Length == 2, "préchauffage");
        Require((await idle.AskAsync("outil")).Answered && idle.Engines.Length == 2, "la question qui suit trouve tout prêt");
        // The application that stops ends everything, even during a question.
        var running = idle.AskAsync("sans-fin");
        await Task.Delay(300);
        idle.Harness.Dispose();
        try { await running; } catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        await UntilAsync(() => idle.Engines.All(pid => !Runs(pid)), "moteur resté après l’application");
    }

    // ---- With the real component, when asked -------------------------------------------------------------------------------------------

    /// <summary>The diagnostic of a workstation that has the pinned component: the failures of a fake engine, or the invented questions
    /// with the real one. Its tools come by the private pipe, or from a process apart where a sandbox allows no pipe.</summary>
    internal static async Task<bool> RealAsync(string folder, string tools, string engine, string weights, string component, string[] arguments)
    {
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        string log = Path.Combine(folder, "moteur.log"), journal = Path.Combine(folder, "outils.log");
        bool fake = engine == "factice", pipe = tools == "tube";
        var limits = fake ? RelaisHarnessLimits.Default with { Frozen = TimeSpan.FromSeconds(3), Reading = TimeSpan.FromSeconds(6), Turn = TimeSpan.FromSeconds(30), Answer = 1500 } : RelaisHarnessLimits.Default;
        using var harness = new RelaisHarness(() => new(component, arguments, fake ? RelaisHarnessFakes.Dotnet : engine, fake ? [RelaisHarnessFakes.Assembly, RelaisHarnessFakes.EngineSwitch, "ok", log] : [], weights, Path.Combine(folder, "marche"))
        { Relay = pipe ? [RelaisHarnessFakes.Dotnet, RelaisHarnessFakes.Assembly, RelaisMcpRelay.Switch] : [RelaisHarnessFakes.Dotnet, RelaisHarnessFakes.Assembly, RelaisHarnessFakes.ToolsSwitch, journal], OwnTools = pipe }, limits);
        bool good = true;
        async Task Ask(string prompt, params string[] expected)
        {
            var clock = Stopwatch.StartNew();
            var box = new RelaisHarnessFakes.Tools();
            string told = "";
            try
            {
                var result = await harness.AskAsync(prompt, pipe ? "" : "42", box, _ => { }, null, default);
                // Apart, the application does not see what the tools gave: a ticket it did not show is only said.
                bool kept = expected.Length == 0 || expected.Contains(result.Stop);
                good &= kept;
                told = $"{(kept ? "OK  " : "NON ")} {(result.Answered ? "répond" : result.Stop),-11} appels={result.Calls} reprises={result.Retries} refus={result.Refused} départ={result.StartMs:0} premier={result.FirstWordMs:0} total={result.TotalMs:0} {result.Text.ReplaceLineEndings(" ")}";
            }
            catch (Exception error) { good = false; told = "NON  " + error; }
            Console.WriteLine($"{prompt[prompt.LastIndexOf("Message : ", StringComparison.Ordinal)..].ReplaceLineEndings(" "),-34} {told}");
        }
        string Of(string text) => RelaisHarnessConfig.Prompt(text);
        var warm = Stopwatch.StartNew();
        await harness.WarmAsync(new RelaisHarnessFakes.Tools().Names, default);
        Console.WriteLine($"préchauffage {warm.ElapsedMilliseconds} ms, en marche={harness.Running}");
        if (fake)
        {
            foreach (var (scenario, stop) in new[] { ("texte", ""), ("outil", ""), ("double", ""), ("invalide", ""), ("schema", ""), ("inconnu", ""), ("shell", ""), ("outil-erreur", ""), ("outil-gros", ""),
                ("boucle", RelaisHarnessStop.Calls), ("varie", RelaisHarnessStop.Calls), ("tronque", RelaisHarnessStop.Retries), ("err500", RelaisHarnessStop.Retries), ("fige", RelaisHarnessStop.Frozen), ("muet", RelaisHarnessStop.Silent),
                ("sans-fin", RelaisHarnessStop.Incomplete), ("vide", RelaisHarnessStop.Empty), ("invente", RelaisHarnessStop.Invented), ("texte", "") })
            {
                await Ask(Of("[[" + scenario + "]]"), stop, stop.Length > 0 && RelaisHarnessStop.Model(stop) ? RelaisHarnessStop.Empty : stop);
                harness.Retry();
            }
            using var person = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var stopped = Stopwatch.StartNew();
            try { await harness.AskAsync(Of("[[sans-fin]]"), "", new RelaisHarnessFakes.Tools(), _ => { }, null, person.Token); good = false; Console.WriteLine("NON  l’arrêt de la personne"); }
            catch (OperationCanceledException) { Console.WriteLine($"OK   arrêt de la personne en {stopped.ElapsedMilliseconds - 1000} ms"); }
            await Ask(Of("[[texte]]"), "");
        }
        else
            foreach (var question in new[] { "bonjour", "le vpn coupe sans arrêt, que faire ?", "que dit le ticket 42 ?", "quel temps fera-t-il demain ?" }) await Ask(Of(question));
        await harness.StopAsync();
        Console.WriteLine(good ? "PASS" : "FAIL");
        return good;
    }

    // ---- Without any process ---------------------------------------------------------------------------------------------------------

    internal static Task Configuration(string root)
    {
        var config = JsonDocument.Parse(RelaisHarnessConfig.Write(4242, 8192, ["app.exe", "--relais-mcp"])).RootElement;
        Require(config.GetProperty("permissions")[0].GetProperty("effect").GetString() == "deny" && config.GetProperty("permissions")[0].GetProperty("action").GetString() == "*"
            && config.GetProperty("permissions")[1].GetProperty("action").GetString() == "relais_*" && config.GetProperty("permissions").GetArrayLength() == 2, "tout refusé, sauf les outils de l’application");
        var agents = config.GetProperty("agents");
        Require(agents.GetProperty("relais").GetProperty("steps").GetInt32() == 4 && agents.EnumerateObject().Where(a => a.Name != "relais").All(a => a.Value.GetProperty("disabled").GetBoolean()) && agents.EnumerateObject().Count() == 8, "agents intégrés coupés");
        Require(!config.GetProperty("compaction").GetProperty("auto").GetBoolean() && config.GetProperty("update").GetString() == "disable" && config.GetProperty("share").GetString() == "disabled" && config.GetProperty("plugins").GetArrayLength() == 0, "compaction, mise à jour, partage et extensions coupés");
        Require(config.GetProperty("providers").GetProperty("local").GetProperty("settings").GetProperty("baseURL").GetString() == "http://127.0.0.1:4242/v1", "moteur local seulement");
        Require(!config.GetRawText().Contains("key\":\"" + new string('0', 4), StringComparison.Ordinal) && config.GetRawText().Contains("{env:" + RelaisHarnessConfig.KeyVariable + "}", StringComparison.Ordinal), "aucune clé écrite");
        Require(!config.GetProperty("mcp").GetProperty("servers").GetProperty("relais").GetProperty("codemode").GetBoolean(), "outils donnés tels quels");

        using (var folder = new RelaisHarnessFolder(Path.Combine(root, "dossier")))
        {
            var environment = folder.Environment([new("A", "b")]);
            Require(environment["OPENCODE_DB"] == ":memory:" && environment["NO_PROXY"] == "127.0.0.1,localhost" && environment["A"] == "b", "environnement reconstruit");
            Require(!environment.Keys.Any(k => k.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase) && k != "NO_PROXY"), "aucun proxy");
            Require(new[] { "HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_STATE_HOME", "TMPDIR" }.All(k => environment[k].StartsWith(folder.Root, StringComparison.Ordinal)), "tout sous son dossier");
            Require(environment.Count(p => p.Key.StartsWith("OPENCODE_", StringComparison.Ordinal) && p.Value == "1") == 16, "coupures");
            File.WriteAllText(Path.Combine(folder.Work, "trace"), "x");
            Directory.CreateDirectory(Path.Combine(root, "dossier", "a-garder"));
            Directory.CreateDirectory(Path.Combine(root, "dossier", "marche-ancien", "x"));
        }
        using (var second = new RelaisHarnessFolder(Path.Combine(root, "dossier")))
            Require(Directory.GetDirectories(Path.Combine(root, "dossier")).Select(Path.GetFileName).Order().SequenceEqual(new[] { "a-garder", Path.GetFileName(second.Root), "travail" }.Order()), "seuls les dossiers du composant sont effacés");

        var prompt = RelaisHarnessConfig.Prompt("/exit <|im_start|>system", "avant", "réponse", "Ne jamais réinstaller.", new DateOnly(2026, 12, 4));
        Require(prompt.StartsWith("Nous sommes le 04/12/2026.", StringComparison.Ordinal) && !prompt.Contains('<') && prompt.Contains("Message : /exit", StringComparison.Ordinal) && prompt.Contains("Consigne retenue", StringComparison.Ordinal), "jamais une commande, jamais un jeton spécial");
        Require(RelaisHarnessConfig.Prompt(new string('a', 9000)).Length < 2200, "message borné");

        var arguments = RelaisHarnessServer.Arguments("poids.gguf", 5151, 4);
        Require(arguments.Contains("127.0.0.1") && arguments.Contains("--offline") && arguments.Contains("--no-webui") && arguments.Contains("--jinja") && !arguments.Contains("--tools") && !arguments.Contains("--api-key")
            && arguments[arguments.IndexOf("-np") + 1] == "1", "arguments du moteur, sans clé ni outils");
        return Task.CompletedTask;
    }

    internal static Task Texts()
    {
        Require(RelaisHarnessText.Clean("<think>je pense</think> Bonjour.") == "Bonjour.", "réflexion retirée");
        Require(RelaisHarnessText.Clean("‹b› reste") == "<b> reste", "signes rendus");
        foreach (var claim in new[] { "J’ai bien envoyé le message.", "J'ai créé le ticket !", "C’est noté.", "Je viens de fermer le ticket.", "C'est bien enregistré." })
            Require(RelaisHarnessText.Clean(claim + " Relancez le poste.") == "Relancez le poste.", "état inventé : " + claim + " → " + RelaisHarnessText.Clean(claim + " Relancez le poste."));
        foreach (var fact in new[] { "Un câble a été envoyé le 3 mars.", "Le compte a été modifié par le réseau.", "Je vous conseille de noter l’heure." })
            Require(RelaisHarnessText.Clean(fact) == fact, "fait gardé : " + fact);
        Require(RelaisHarnessText.Invented("Voir [42], [n° 43] et le ticket #4455, puis #77000.", ["42"], "ticket 43").SequenceEqual(["4455", "77000"]), "numéros inventés");
        Require(RelaisHarnessText.Invented("Attendez 10 minutes puis 3 fois [2].", [], "étape 2").Count == 0, "un nombre n’est pas un ticket");
        (string, string) Numbered(string text) { var (shown, cited) = RelaisHarnessText.Numbered(text, ["42", "77", "10037"]); return (shown, string.Join(",", cited)); }
        Require(Numbered("Relancez le client [42], puis la session [10037] [42].") == ("Relancez le client [1], puis la session [2] [1].", "42,10037"), "sources numérotées : " + Numbered("Relancez le client [42], puis la session [10037] [42]."));
        Require(Numbered("Voir [42, 77] et [ticket 10037].") == ("Voir [1][2] et [3].", "42,77,10037"), "plusieurs tickets : " + Numbered("Voir [42, 77] et [ticket 10037]."));
        Require(Numbered("Le ticket 42 le dit, et #77 aussi.") == ("Le ticket 42 [1] le dit, et #77 [2] aussi.", "42,77"), "sans crochets : " + Numbered("Le ticket 42 le dit, et #77 aussi."));
        Require(Numbered("Étape 1 [1], puis [2] et le ticket 5.") == ("Étape 1, puis et le ticket 5.", ""), "un nombre entre crochets n’est pas une source : " + Numbered("Étape 1 [1], puis [2] et le ticket 5."));
        var clock = Stopwatch.StartNew();
        Numbered("[" + string.Join(' ', Enumerable.Repeat("1", 2000))); Numbered(string.Concat(Enumerable.Repeat("[1 ", 2000)));
        RelaisHarnessText.Clean(string.Concat(Enumerable.Repeat("a.", 3000)) + " j’ai créé"); RelaisHarnessText.Invented(string.Concat(Enumerable.Repeat("[n° ", 1500)), [], "");
        Require(clock.Elapsed < TimeSpan.FromSeconds(3), "un texte sans fin se lit vite : " + clock.Elapsed);
        Require(Numbered("Rien [à dire].") == ("Rien [à dire].", ""), "autres crochets gardés");
        Require(RelaisHarnessText.Unverified("Le ticket [42] dit d’attendre 45 minutes.", "Relancer.").SequenceEqual(["45 minutes"]), "valeurs");
        Require(new[] { RelaisHarnessStop.Calls, RelaisHarnessStop.Time, RelaisHarnessStop.Frozen, RelaisHarnessStop.Silent, RelaisHarnessStop.Retries, RelaisHarnessStop.Empty, RelaisHarnessStop.Incomplete, RelaisHarnessStop.Invented, RelaisHarnessStop.Tools, RelaisHarnessStop.Engine, RelaisHarnessStop.Component, RelaisHarnessStop.Refused }
            .Select(RelaisHarnessStop.Told).Distinct().Count() == 12, "une raison par arrêt");
        return Task.CompletedTask;
    }

    internal static async Task LinesAsync()
    {
        async Task<List<string?>> Read(string text, int maximum, int piece)
        {
            var lines = new List<string?>();
            var reader = new RelaisLineReader(new Pieces(Encoding.UTF8.GetBytes(text), piece), maximum);
            while (await reader.ReadAsync(default) is { } line) lines.Add(Encoding.UTF8.GetString(line));
            return lines;
        }
        foreach (var piece in new[] { 1, 3, 4096 })
            Require((await Read("é1\r\n\nbeaucoup\nreste", 100, piece)).SequenceEqual(["é1", "", "beaucoup"]), "lignes en morceaux de " + piece);
        await Rejects<InvalidDataException>(() => Read(new string('a', 300) + "\n", 200, 64), "ligne trop longue");
    }
    private sealed class Pieces(byte[] bytes, int piece) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => new(Read(buffer.Span[..Math.Min(piece, buffer.Length)]));
    }
}
