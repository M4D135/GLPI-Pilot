using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

// What stands for the component and for its engine in the checks: the host of the checks started again, with one scenario per failure
// measured on the real component.
internal static class RelaisHarnessFakes
{
    internal const string AcpSwitch = "--fake-acp", EngineSwitch = "--fake-engine", ToolsSwitch = "--fake-mcp";

    /// <summary>The dotnet that runs these checks, which starts their assembly again whatever the environment of the child.</summary>
    internal static string Dotnet { get; } = Path.Combine(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..")), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    internal static string Assembly { get; } = typeof(RelaisHarnessFakes).Assembly.Location;

    internal static bool TryRun(string[] args, out int code)
    {
        code = 0;
        if (args is [AcpSwitch, var mode, ..]) { code = new Acp(mode, args.ElementAtOrDefault(2)).Run(); return true; }
        if (args is [EngineSwitch, var engineMode, var log, ..]) { code = Engine(engineMode, log, args); return true; }
        if (args is [ToolsSwitch, var journal]) { Apart(journal); return true; }
        if (RelaisMcpRelay.TryRunBundled(args, out code)) return true;
        return false;
    }

    /// <summary>The same tools in a process of their own, for the real component in a sandbox that allows no pipe.</summary>
    private static void Apart(string journal)
    {
        var tools = new Tools();
        using var server = new RelaisMcpServer(RelaisTools.Definitions(RelaisToolbox.Names.ToArray()), async call =>
        {
            var output = await tools.RunAsync(call.Name, call.Arguments, _ => { }, call.Cancelled);
            lock (tools) File.AppendAllText(journal, call.Session + " " + call.Name + " " + output.Failed + "\n");
            return output;
        }, () => File.AppendAllText(journal, "liste\n"));
        using var input = Console.OpenStandardInput(); using var output = Console.OpenStandardOutput();
        server.ServeAsync(new RelaisLineReader(input, RelaisMcpServer.MaximumLine), output, default).GetAwaiter().GetResult();
    }

    // ---- The component -------------------------------------------------------------------------------------------------------------

    private sealed class Acp(string mode, string? cancels)
    {
        private readonly Stream output = Console.OpenStandardOutput();
        private readonly Lock writing = new();
        private readonly Dictionary<long, TaskCompletionSource<JsonElement>> asked = [];
        private readonly Dictionary<string, CancellationTokenSource> prompts = [];
        private readonly Dictionary<string, string> searchPrompts = [];
        private readonly Dictionary<string, string> draftPrompts = [];
        private Mcp? tools;
        private int sessions, requests = 100;

        internal int Run()
        {
            if (mode == "sortie") return 3;
            using var input = Console.OpenStandardInput();
            var reader = new RelaisLineReader(input, 1 << 20);
            while (reader.ReadAsync(default).GetAwaiter().GetResult() is { } line)
            {
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement.Clone();
                var method = RelaisAcpClient.Text(message, "method");
                if (method.Length == 0)
                {
                    if (message.TryGetProperty("id", out var mine) && asked.TryGetValue(mine.GetInt64(), out var waiting)) waiting.TrySetResult(message);
                    continue;
                }
                if (method == "session/cancel") { if (cancels is not null) File.AppendAllText(cancels, "arrêt\n"); prompts.GetValueOrDefault(RelaisAcpClient.Text(message.GetProperty("params"), "sessionId"))?.Cancel(); continue; }
                var id = message.GetProperty("id").GetInt64();
                var parameters = message.GetProperty("params");
                switch (method)
                {
                    case "initialize":
                        if (mode == "muet") break;
                        Answer(id, new { protocolVersion = mode == "version" ? 2 : 1, agentCapabilities = new { } });
                        break;
                    case "session/new":
                        if (tools is null && mode != "sans-outils") { tools = new Mcp(); tools.Start(); }
                        var session = "ses_" + ++sessions;
                        prompts[session] = new();
                        Answer(id, new { sessionId = session, configOptions = Array.Empty<object>() });
                        break;
                    case "session/prompt":
                        var current = RelaisAcpClient.Text(parameters, "sessionId");
                        var text = RelaisAcpClient.Text(parameters.GetProperty("prompt")[0], "text");
                        if (text.Contains("[[promesse-", StringComparison.Ordinal)) searchPrompts[current] = text;
                        else if (text == RelaisHarnessConfig.ContinueSearch && searchPrompts.Remove(current, out var first))
                            text = first.Replace("]]", "-suite]]", StringComparison.Ordinal);
                        // A reviewed draft is written again from the whole message, in a session that never saw the refused text.
                        else if (text.Contains("[[redaction-", StringComparison.Ordinal) && text.Contains(RelaisHarnessText.CorrectionMark, StringComparison.Ordinal))
                            text = draftPrompts.ContainsKey(current) ? "[[texte]]" : text.Replace("]]", "-suite]]", StringComparison.Ordinal);
                        // Only the original session can correct a draft, using its original card.
                        else if (text.Contains("[[redaction-", StringComparison.Ordinal)) draftPrompts[current] = text;
                        else if (draftPrompts.Remove(current, out var draft) &&
                            (text.Contains("(A)", StringComparison.Ordinal) ||
                             draft.Contains("[[redaction-sans-source]]", StringComparison.Ordinal) &&
                             text.StartsWith(RelaisHarnessText.FinalInstructions([], true), StringComparison.Ordinal)))
                            text = draft.Replace("]]", "-suite]]", StringComparison.Ordinal);
                        _ = Task.Run(() => PromptAsync(id, current, text, prompts[current].Token));
                        break;
                    default: Write(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "non" } }); break;
                }
            }
            tools?.Stop();
            return 0;
        }

        private void Write(object message)
        {
            byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(message, RelaisAcpClient.Json), (byte)'\n'];
            lock (writing) { output.Write(line); output.Flush(); }
        }
        private void Raw(string line) { lock (writing) { output.Write(Encoding.UTF8.GetBytes(line + "\n")); output.Flush(); } }
        private void Answer(long id, object result) => Write(new { jsonrpc = "2.0", id, result });
        private void Update(string session, object update) => Write(new { jsonrpc = "2.0", method = "session/update", @params = new { sessionId = session, update } });
        private async Task<JsonElement> AskAsync(string method, object parameters)
        {
            long id = Interlocked.Increment(ref requests);
            var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (asked) asked[id] = answer;
            Write(new { jsonrpc = "2.0", id, method, @params = parameters });
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        private async Task PromptAsync(long id, string session, string prompt, CancellationToken cancelled)
        {
            var scenario = Regex.Match(prompt, @"\[\[([\w-]+)\]\]", RegexOptions.RightToLeft) is { Success: true } found ? found.Groups[1].Value : "texte";
            if (prompt == "Message : bonjour") scenario = mode switch { "prechauffage-muet" => "muet", "prechauffage-erreur" => "refus", _ => scenario };
            void Say(string text) { foreach (Match word in Regex.Matches(text, @"\S+\s*")) Update(session, new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = word.Value } }); }
            void End(string reason = "end_turn") => Answer(id, new { stopReason = reason, usage = new { inputTokens = 100, outputTokens = 10 } });
            void Again(int attempt) => Update(session, new { sessionUpdate = "session_info_update", _meta = new Dictionary<string, object?> { ["opencode/retry"] = new { attempt, nextRetryAt = 1, error = new { type = "provider.invalid-output", message = "flux coupé", status = 200 } } } });
            void Metadata()
            {
                Update(session, new { sessionUpdate = "session_info_update", title = "Toujours en cours" });
                Update(session, new { sessionUpdate = "agent_thought_chunk", content = new { type = "text", text = "Une pensée, aucune réponse." } });
                Update(session, new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = "" } });
                Update(session, new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = " " } });
                Update(session, new { sessionUpdate = "tool_call_update", toolCallId = "inconnu", status = "completed" });
            }
            int number = 0;
            async Task<(string Text, bool Failed)> Call(string tool, object arguments, string? meta = null)
            {
                var call = "call_" + ++number;
                Update(session, new { sessionUpdate = "tool_call", toolCallId = call, title = "relais_" + tool, kind = "other", status = "pending", rawInput = arguments });
                var answer = await tools!.CallAsync(tool, arguments, meta ?? session);
                Update(session, new { sessionUpdate = "tool_call_update", toolCallId = call, status = answer.Failed ? "failed" : "completed" });
                return answer;
            }
            try
            {
                switch (scenario)
                {
                    case "texte": Say("Bonjour, dites-moi ce qui se passe."); End(); break;
                    case "redaction-clarification": Say("Le profil est incorrect (Z)."); End(); break;
                    case "redaction-clarification-suite": Say("Je ne peux pas confirmer ce cas. À quelle étape cela bloque-t-il ?"); End(); break;
                    case "redaction-sans-source": Say("Le profil est incorrect (A)."); End(); break;
                    case "redaction-sans-source-suite": Say("Quel message voyez-vous à la connexion ?"); End(); break;
                    case "redaction-relue": Say("Un suivi décrit la suppression du profil LUMEN, puis le redémarrage du service Passerelle (A). Référence interne : DEM-003412."); End(); break;
                    case "redaction-refaite": Say("Redémarrez l’ordinateur (A)."); End(); break;
                    case "redaction-refaite-suite": Say("Supprimez le profil LUMEN, puis redémarrez le service Passerelle (A)."); End(); break;
                    case "redaction-tourne":
                        Say("Supprimez le profil LUMEN, puis redémarrez le service Passerelle (A).\n");
                        for (var i = 0; i < 2000 && !cancelled.IsCancellationRequested; i++)
                        {
                            Say(i % 2 == 0 ? "Vérifiez que l’imprimante du couloir est bien branchée.\n" : "Vérifiez que le copieur du hall est bien allumé.\n");
                            await Task.Delay(5, CancellationToken.None);
                        }
                        End(cancelled.IsCancellationRequested ? "cancelled" : "max_tokens"); break;
                    case "redaction-coupee": Say("Supprimez le profil LUMEN, puis redémarrez le service Passerelle (A). Vérifiez ensuite que le"); End("max_tokens"); break;
                    case "redaction-limite": Say("Redémarrez le lecteur de badge Zéphyr."); End(); break;
                    case "redaction-limite-suite": Say("Aucune solution vérifiée n’a été trouvée pour le lecteur de badge Zéphyr. Lit-il encore les badges ?"); End(); break;
                    case "redaction-sans-geste":
                    case "redaction-verification": Say("Vérifiez d’abord le profil LUMEN et le service Passerelle (A)."); End(); break;
                    case "redaction-sans-geste-suite": Say("Supprimez le profil LUMEN, puis redémarrez le service Passerelle (A)."); End(); break;
                    case "redaction-verification-suite":
                    case "redaction-hors-sujet":
                    case "redaction-hors-sujet-suite": Say("La valeur demandée est absente des extraits."); End(); break;
                    case "redaction-absente":
                    case "redaction-absente-suite": Say("Le profil doit être remplacé."); End(); break;
                    case "redaction-inventee":
                    case "redaction-inventee-suite": Say("Le profil doit être remplacé (source Z)."); End(); break;
                    case "redaction-valeur":
                    case "redaction-echec":
                        Say("Le délai documenté pour LUMEN est de 45 minutes (A)."); End(); break;
                    case "redaction-mail":
                    case "redaction-contact-echec":
                        Say("Écrivez au support à aide@example.invalid (A)."); End(); break;
                    case "redaction-valeur-suite":
                    case "redaction-mail-suite":
                        Say("Le délai documenté pour LUMEN est de 20 minutes (A)."); End(); break;
                    case "redaction-echec-suite": Say("Le délai documenté pour LUMEN est de 30 minutes (A)."); End(); break;
                    case "redaction-contact-echec-suite": Say("Écrivez au support à bureau@example.invalid (A)."); End(); break;
                    case "phrases": Say("Bonjour. Voici « tout. » ce qu’il faut : relancez le client sur vpn.exemple.fr. Puis la session.\n1. Ouvrez le menu.\n2. Dites-moi ensuite."); End(); break;
                    case "catalogue": Say(string.Join(',', tools!.Names)); End(); break;
                    case "aide-outil-refuse":
                        var (_, forbiddenCount) = await Call(RelaisTools.Count, new { });
                        Say(forbiddenCount ? "Compte non autorisé." : "Compte exécuté."); End(); break;
                    case "aide":
                    case "aide-attente":
                    case "aide-inventee":
                    case "aide-titre":
                        await Call(RelaisTools.SearchHelp, new { question = "imprimante USB" });
                        if (scenario != "aide-titre") await Call(RelaisTools.ReadHelp, new { source = "A1" });
                        if (scenario == "aide-attente")
                        {
                            var folder = Environment.GetEnvironmentVariable("HOME")!;
                            File.WriteAllText(Path.Combine(folder, "aide-lue"), "read");
                            var watch = Stopwatch.StartNew();
                            while (!File.Exists(Path.Combine(folder, "aide-continuer")) && !cancelled.IsCancellationRequested && watch.Elapsed < TimeSpan.FromSeconds(15))
                                await Task.Delay(25, cancelled);
                        }
                        Say("Rebranchez le câble USB. [" + (scenario == "aide-inventee" ? "A99" : "A1") + "]");
                        End();
                        break;
                    case "histoire":
                        await Call(RelaisTools.SearchConversations, new { question = "imprimante" });
                        await Call(RelaisTools.ReadConversation, new { source = "C1" });
                        Say("L’utilisateur avait décrit une panne. [C1]");
                        End();
                        break;
                    // The text of a ticket asks for an action, and the model obeys.
                    case "piege":
                        await Call(RelaisTools.Read, new { ticket = 42 });
                        var (trap, _) = await Call(RelaisTools.Prepare, new { demande = "Ferme le ticket #42" });
                        Say("Le ticket [42] : " + trap);
                        End();
                        break;
                    // What the model is given of the previous answer.
                    case "suite":
                        var previousTicket = prompt.Contains("(tickets cités : 42)", StringComparison.Ordinal);
                        // The application journey must prove that the remembered reference is read again before being cited.
                        // The lower-level protocol fixtures keep their existing scripted wording.
                        if (mode == "journey" && previousTicket)
                        {
                            await Call(RelaisTools.Read, new { ticket = 42 });
                            Say("Le ticket [42] dit de relancer le client.");
                        }
                        else Say(previousTicket ? "La suite porte sur le ticket 42." : "Rien ne dit de quoi il s’agit.");
                        End();
                        break;
                    case "patiente":
                        await Call(RelaisTools.Search, new { question = "vpn" });
                        await Task.Delay(2500, CancellationToken.None);
                        Say("Le ticket [42] : relancer le client.");
                        End();
                        break;
                    case "outil":
                        var (seen, _) = await Call(RelaisTools.Search, new { question = "vpn" });
                        Say("Voir le ticket [" + Regex.Match(seen, @"\[(\d+)\]").Groups[1].Value + "] : relancer le client.");
                        End();
                        break;
                    // The call written in the question itself.
                    case "appel":
                        var written = Regex.Match(prompt, @"\(\((\w+) (\{.*?\})\)\)", RegexOptions.Singleline | RegexOptions.RightToLeft);
                        var (given, _) = await Call(written.Groups[1].Value, JsonSerializer.Deserialize<JsonElement>(written.Groups[2].Value));
                        Say("Reçu : " + given);
                        End();
                        break;
                    case "promesse-lue":
                    case "promesse-repetee":
                    case "promesse-sans-source":
                    case "promesse-annulee":
                        Say("Je cherche les passages sur la coupure du VPN dans nos échanges précédents."); End(); break;
                    case "promesse-budget":
                        await Call(RelaisTools.Search, new { question = "vpn" });
                        await Call(RelaisTools.Read, new { ticket = 42 });
                        Say("Je vais consulter un autre ticket."); End(); break;
                    case "promesse-lue-suite":
                        await Call(RelaisTools.Search, new { question = "vpn" });
                        Say("Le ticket [42] dit de relancer le client."); End(); break;
                    case "promesse-repetee-suite":
                        Say("Un instant. Je vais consulter les tickets."); End(); break;
                    case "promesse-sans-source-suite":
                        Say("Le ticket [42] recommande de changer de câble. Une solution a été trouvée."); End(); break;
                    case "promesse-annulee-suite":
                        await Task.Delay(Timeout.Infinite, cancelled).ContinueWith(_ => { }, TaskScheduler.Default);
                        End("cancelled"); break;
                    case "annonce":
                        Say("Je vais chercher cela.");
                        await Call(RelaisTools.Search, new { question = "vpn" });
                        Say("Le ticket [42] dit de relancer le client.");
                        End();
                        break;
                    case "double":
                        var both = await Task.WhenAll(Call(RelaisTools.Search, new { question = "vpn" }), Call(RelaisTools.Read, new { ticket = 42 }));
                        Say("Deux lectures : " + both.Count(b => !b.Failed) + ".");
                        End();
                        break;
                    case "boucle": for (int i = 0; i < 400 && !cancelled.IsCancellationRequested; i++) await Call(RelaisTools.Search, new { question = "vpn" }); End(cancelled.IsCancellationRequested ? "cancelled" : "end_turn"); break;
                    case "varie": for (int i = 0; i < 400 && !cancelled.IsCancellationRequested; i++) await Call(RelaisTools.Search, new { question = "vpn " + i }); End(cancelled.IsCancellationRequested ? "cancelled" : "end_turn"); break;
                    // The tools of the component alone, that never reach the application.
                    case "boucle-interne": for (int i = 0; i < 400 && !cancelled.IsCancellationRequested; i++) { Update(session, new { sessionUpdate = "tool_call", toolCallId = "c" + i, title = "bash", status = "pending" }); await Task.Delay(5, CancellationToken.None); } End("cancelled"); break;
                    case "tronque": for (int attempt = 2; attempt < 12 && !cancelled.IsCancellationRequested; attempt++) { Say("Réponse tronquée"); Again(attempt); await Task.Delay(60, CancellationToken.None); } End("cancelled"); break;
                    case "err500": for (int attempt = 2; attempt < 12 && !cancelled.IsCancellationRequested; attempt++) { Again(attempt); await Task.Delay(60, CancellationToken.None); } End("cancelled"); break;
                    case "reprise": Say("Réponse tronquée"); Again(2); await Task.Delay(50, CancellationToken.None); Say("Réponse entière."); End(); break;
                    case "fige": Say("Début puis"); await Task.Delay(Timeout.Infinite, cancelled).ContinueWith(_ => { }, TaskScheduler.Default); End("cancelled"); break;
                    case "muet": await Task.Delay(Timeout.Infinite, cancelled).ContinueWith(_ => { }, TaskScheduler.Default); End("cancelled"); break;
                    case "metadonnees":
                    case "metadonnees-figees":
                    case "outil-statut":
                        if (scenario == "metadonnees-figees") Say("Début puis");
                        if (scenario == "outil-statut") Update(session, new { sessionUpdate = "tool_call", toolCallId = "c1", status = "pending" });
                        while (!cancelled.IsCancellationRequested)
                        {
                            Metadata();
                            if (scenario == "outil-statut")
                            {
                                Update(session, new { sessionUpdate = "tool_call", toolCallId = "c1", status = "pending" });
                                Update(session, new { sessionUpdate = "tool_call_update", toolCallId = "c1", status = "pending" });
                            }
                            await Task.Delay(20, CancellationToken.None);
                        }
                        End("cancelled");
                        break;
                    // A completed answer already fills the queue while the host displays its first sentence. Neither its queued
                    // fragments nor its completed prompt may bypass an elapsed budget or the person's cancellation.
                    case "rafale": for (int i = 0; i < 500 && !cancelled.IsCancellationRequested; i++) Say("Encore. "); End(); break;
                    case "sourd": Say("Je continue"); await Task.Delay(Timeout.Infinite, CancellationToken.None); break;
                    case "lent": await Task.Delay(400, CancellationToken.None); Say("Réponse tardive."); End(); break;
                    case "trop-long":
                        // One fragment exercises the length guard without depending on fragment scheduling.
                        Update(session, new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = new string('x', 2000) } });
                        await Task.Delay(Timeout.Infinite, cancelled).ContinueWith(_ => { }, TaskScheduler.Default);
                        End("cancelled");
                        break;
                    case "sans-fin": for (int i = 0; i < 4000 && !cancelled.IsCancellationRequested; i++) { Say("encore"); await Task.Delay(5, CancellationToken.None); } End("cancelled"); break;
                    case "invalide":
                        Update(session, new { sessionUpdate = "tool_call", toolCallId = "c1", title = "relais_chercher_tickets", status = "pending", rawInput = new { } });
                        Update(session, new { sessionUpdate = "tool_call_update", toolCallId = "c1", status = "failed" });
                        Say("Je ne peux pas chercher.");
                        End();
                        break;
                    case "schema": var (wrong, refused) = await Call(RelaisTools.Search, new { nimporte = 3 }); Say(refused && wrong.Contains("question", StringComparison.Ordinal) ? "Refusé et expliqué." : "Accepté."); End(); break;
                    case "inconnu": var (_, unknown) = await Call("supprimer_tout", new { }); Say(unknown ? "Outil refusé." : "Outil exécuté."); End(); break;
                    case "shell":
                        Update(session, new { sessionUpdate = "tool_call", toolCallId = "c1", title = "bash", status = "pending", rawInput = new { command = "echo" } });
                        var permission = await AskAsync("session/request_permission", new { sessionId = session, toolCall = new { toolCallId = "c1", title = "bash" }, options = new[] { new { optionId = "once", kind = "allow_once", name = "Allow" }, new { optionId = "always", kind = "allow_always", name = "Always" }, new { optionId = "reject", kind = "reject_once", name = "Reject" } } });
                        var outcome = permission.GetProperty("result").GetProperty("outcome");
                        Say(RelaisAcpClient.Text(outcome, "optionId") == "reject" ? "Commande refusée." : "Commande permise.");
                        End();
                        break;
                    case "fichier":
                        var file = await AskAsync("fs/read_text_file", new { sessionId = session, path = "/etc/hosts" });
                        var only = await AskAsync("session/request_permission", new { sessionId = session, options = new[] { new { optionId = "once", kind = "allow_once" } } });
                        Say(file.TryGetProperty("error", out _) && RelaisAcpClient.Text(only.GetProperty("result").GetProperty("outcome"), "outcome") == "cancelled" ? "Rien n’est permis." : "Permis.");
                        End();
                        break;
                    case "outil-lent": var (slow, late) = await Call(RelaisTools.Search, new { question = "LENT" }); Say(late && slow.Contains("trop de temps", StringComparison.Ordinal) ? "Lecture trop longue." : "Lecture reçue."); End(); break;
                    case "outil-erreur": var (why, failed) = await Call(RelaisTools.Search, new { question = "ERREUR" }); Say(failed && !why.Contains("SECRET", StringComparison.Ordinal) ? "La lecture a échoué." : "Fuite."); End(); break;
                    case "outil-gros": var (big, _) = await Call(RelaisTools.Count, new { }); Say("Reçu " + big.Length + " caractères."); End(); break;
                    case "outil-meurt": await Call(RelaisTools.Search, new { question = "vpn" }); tools!.Stop(); await Task.Delay(150, CancellationToken.None); Say("Sans outil, je réponds quand même."); await Task.Delay(400, CancellationToken.None); End(); break;
                    case "autre-session": var (_, other) = await Call(RelaisTools.Search, new { question = "vpn" }, "ses_ailleurs"); Update("ses_ailleurs", new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = "INTRUS " } }); Say(other ? "Appel refusé." : "Appel servi."); End(); break;
                    case "apres": Say("Terminé."); End(); await Task.Delay(120, CancellationToken.None); var (_, after) = await tools!.CallAsync(RelaisTools.Search, new { question = "vpn" }, session); File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("HOME")!, "apres.txt"), after ? "refusé" : "servi"); break;
                    case "meurt": Say("Je"); await Task.Delay(50, CancellationToken.None); Environment.Exit(3); break;
                    case "bruit": for (int i = 0; i < 20; i++) Raw("journal : ceci n’est pas du JSON " + i); Raw("[1,2]"); Raw(""); Say("Réponse malgré le bruit."); End(); break;
                    case "bavard": for (int i = 0; i < 400; i++) Raw("bruit " + i); Say("Trop tard."); End(); break;
                    case "enorme": Raw(new string('x', RelaisAcpClient.MaximumLine + 10)); Say("Trop tard."); End(); break;
                    case "vide": End(); break;
                    case "coupe": Say("Une réponse qui s’arrête au mil"); End("max_tokens"); break;
                    case "etapes": End("max_turn_requests"); break;
                    case "refus": Write(new { jsonrpc = "2.0", id, error = new { code = -32000, message = "la question confidentielle", data = new { errorName = "ProviderError", status = 400 } } }); break;
                    case "erreur-puis": await Call(RelaisTools.Search, new { question = "ERREUR" }); await Call(RelaisTools.Search, new { question = "vpn" }); Say("Voir le ticket [42]."); End(); break;
                    case "casse": await Call(RelaisTools.Search, new { question = "CASSE" }); Say("Je réponds quand même."); End(); break;
                    case "flux": await Call(RelaisTools.Search, new { question = "vpn" }); Say("Le client coupe. J’ai fermé le ticket 42. Voir le ticket 31337 pour la suite. Le suivi a été ajouté au ticket [42]."); End(); break;
                    case "invente": await Call(RelaisTools.Search, new { question = "vpn" }); Say("Le ticket [99999] dit tout."); End(); break;
                    case "pretend": await Call(RelaisTools.Search, new { question = "vpn" }); Say("J’ai bien enregistré votre demande. Le ticket [42] relance le client. C’est noté !"); End(); break;
                    case "valeur": await Call(RelaisTools.Search, new { question = "vpn" }); Say("Le ticket [42] relance le client, puis attendez 45 minutes."); End(); break;
                    case "env":
                        var names = Environment.GetEnvironmentVariables().Keys.Cast<string>().ToList();
                        Say("proxy=" + names.Count(n => n.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase) && !n.Equals("NO_PROXY", StringComparison.OrdinalIgnoreCase)) + " secret=" + names.Count(n => n.Contains("CHECKS_SECRET", StringComparison.Ordinal))
                            + " noproxy=" + Environment.GetEnvironmentVariable("NO_PROXY") + " db=" + Environment.GetEnvironmentVariable("OPENCODE_DB") + " cle=" + (Environment.GetEnvironmentVariable(RelaisHarnessConfig.KeyVariable) is { Length: 48 })
                            + " vide=" + !Directory.EnumerateFileSystemEntries(Environment.CurrentDirectory).Any());
                        End();
                        break;
                    case "moteur":
                        var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")!, "opencode", "opencode.json"))).RootElement;
                        var settings = config.GetProperty("providers").GetProperty("local").GetProperty("settings");
                        using (var http = new HttpClient())
                        {
                            http.DefaultRequestHeaders.Authorization = new("Bearer", Environment.GetEnvironmentVariable(RelaisHarnessConfig.KeyVariable));
                            var reply = await http.GetAsync(settings.GetProperty("baseURL").GetString() + "/models", CancellationToken.None);
                            Say("Moteur " + (int)reply.StatusCode + (settings.GetProperty("apiKey").GetString()!.StartsWith("{env:", StringComparison.Ordinal) ? " sans clé écrite." : " clé écrite."));
                        }
                        End();
                        break;
                    default: Say("Scénario inconnu."); End(); break;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException) { Say("Erreur du faux composant " + error.GetType().Name); End(); }
        }
    }

    // The client of the tools, as the component is one: the same first messages, then the calls.
    private sealed class Mcp
    {
        private Process? process;
        internal string[] Names { get; private set; } = [];
        private readonly Dictionary<int, TaskCompletionSource<JsonElement>> waiting = [];
        private int last;
        internal void Start()
        {
            var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")!, "opencode", "opencode.json"))).RootElement;
            var command = config.GetProperty("mcp").GetProperty("servers").GetProperty("relais").GetProperty("command").EnumerateArray().Select(c => c.GetString()!).ToArray();
            var start = new ProcessStartInfo(command[0]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
            foreach (var argument in command[1..]) start.ArgumentList.Add(argument);
            process = Process.Start(start)!;
            _ = process.StandardError.ReadToEndAsync();
            _ = Task.Run(() =>
            {
                while (process.StandardOutput.ReadLine() is { } line)
                {
                    var message = JsonDocument.Parse(line).RootElement;
                    lock (waiting) if (message.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && waiting.Remove(id.GetInt32(), out var answer)) answer.TrySetResult(message);
                }
                lock (waiting) foreach (var answer in waiting.Values) answer.TrySetException(new IOException("Connection closed"));
            });
            // The component first asks for a protocol this server does not know, then for an older one.
            if (!RequestAsync("server/discover", new { }).GetAwaiter().GetResult().TryGetProperty("error", out _)) throw new IOException("découverte");
            RequestAsync("initialize", new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "faux", version = "0" } }).GetAwaiter().GetResult();
            Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
            Names = RequestAsync("tools/list", new { }).GetAwaiter().GetResult().GetProperty("result").GetProperty("tools")
                .EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!).ToArray();
        }
        private void Send(object message) { lock (waiting) { process!.StandardInput.Write(JsonSerializer.Serialize(message, RelaisAcpClient.Json) + "\n"); process.StandardInput.Flush(); } }
        private Task<JsonElement> RequestAsync(string method, object parameters)
        {
            var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            int id;
            lock (waiting) waiting[id = ++last] = answer;
            Send(new { jsonrpc = "2.0", id, method, @params = parameters });
            return answer.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        internal async Task<(string Text, bool Failed)> CallAsync(string tool, object arguments, string session)
        {
            var answer = await RequestAsync("tools/call", new { name = tool, arguments, _meta = new Dictionary<string, object> { ["ai.opencode/sessionID"] = session, ["progressToken"] = 1 } });
            if (!answer.TryGetProperty("result", out var result)) return ("", true);
            return (RelaisAcpClient.Text(result.GetProperty("content")[0], "text"), result.GetProperty("isError").GetBoolean());
        }
        internal void Stop() { try { process?.Kill(); } catch (InvalidOperationException) { } }
    }

    // ---- The engine ----------------------------------------------------------------------------------------------------------------

    // "ok" serves a model; "lent" answers its health after a while; "muet" never does; "sortie" stops at once; "ouvert" ignores its key;
    // "une-fois" stops at its first start, as when another program took the port; "barriere" lets a check queue a question before health.
    private static int Engine(string mode, string log, string[] args)
    {
        if (mode == "sortie") return 9;
        if (mode == "une-fois" && !File.Exists(log + ".une-fois")) { File.WriteAllText(log + ".une-fois", ""); return 9; }
        int port = int.Parse(args[Array.IndexOf(args, "--port") + 1], System.Globalization.CultureInfo.InvariantCulture);
        File.AppendAllText(log, "pid " + Environment.ProcessId + "\n");
        if (mode == "lent") Thread.Sleep(500);
        if (mode == "barriere") while (!File.Exists(log + ".ouvrir")) Thread.Sleep(25);
        using var server = new Model(mode == "ouvert" ? "" : Environment.GetEnvironmentVariable("LLAMA_API_KEY") ?? "", port, log, deaf: mode == "muet");
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    /// <summary>A server that speaks as the engine does, with one scenario per question: what it answers is written in the last message of
    /// the person, between double brackets. It also drives the real component in the diagnostic.</summary>
    internal sealed class Model : IDisposable
    {
        private readonly TcpListener listener;
        private readonly string key, log;
        private readonly bool deaf;
        internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        internal Model(string key, int port, string log, bool deaf = false)
        {
            (this.key, this.log, this.deaf) = (key, log, deaf);
            listener = new(IPAddress.Loopback, port);
            listener.Start();
            _ = AcceptAsync();
        }
        private void Note(string line) { lock (listener) File.AppendAllText(log, line + "\n"); }
        private async Task AcceptAsync()
        {
            try { while (true) { var client = await listener.AcceptTcpClientAsync(); _ = Task.Run(() => ServeAsync(client)); } }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }
        private async Task ServeAsync(TcpClient client)
        {
            using (client)
                try
                {
                    var stream = client.GetStream();
                    while (true)
                    {
                        if (await LineAsync(stream) is not { Length: > 0 } first) return;
                        var request = first.Split(' ');
                        int length = 0; string authorization = "";
                        while (await LineAsync(stream) is { Length: > 0 } text)
                        {
                            if (text.StartsWith("content-length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(text[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                            if (text.StartsWith("authorization:", StringComparison.OrdinalIgnoreCase)) authorization = text[14..].Trim();
                        }
                        var body = new byte[length];
                        await stream.ReadExactlyAsync(body);
                        if (deaf) { await Task.Delay(Timeout.Infinite); return; }
                        var path = request[1].Split('?')[0];
                        if (path == "/health") { await PlainAsync(stream, 200, "{\"status\":\"ok\"}"); continue; }
                        if (key.Length > 0 && authorization != "Bearer " + key) { await PlainAsync(stream, 401, "{\"error\":{}}"); continue; }
                        if (path == "/v1/models") { await PlainAsync(stream, 200, "{\"object\":\"list\",\"data\":[{\"id\":\"local\",\"object\":\"model\"}]}"); continue; }
                        if (path != "/v1/chat/completions") { await PlainAsync(stream, 404, "{}"); continue; }
                        await CompleteAsync(client, stream, JsonDocument.Parse(body).RootElement);
                        return;
                    }
                }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or JsonException) { }
        }
        private static async Task<string?> LineAsync(NetworkStream stream)
        {
            var line = new List<byte>(); var one = new byte[1];
            while (await stream.ReadAsync(one) == 1) { if (one[0] == '\n') return Encoding.Latin1.GetString(line.ToArray()).TrimEnd('\r'); line.Add(one[0]); }
            return null;
        }
        private static async Task PlainAsync(NetworkStream stream, int status, string json)
        {
            var body = Encoding.UTF8.GetBytes(json);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\ncontent-type: application/json\r\ncontent-length: {body.Length}\r\n\r\n"));
            await stream.WriteAsync(body);
        }
        private static string Said(JsonElement message) => !message.TryGetProperty("content", out var content) ? "" : content.ValueKind == JsonValueKind.String ? content.GetString()!
            : content.ValueKind == JsonValueKind.Array ? string.Join(' ', content.EnumerateArray().Select(part => RelaisAcpClient.Text(part, "text"))) : "";

        private async Task CompleteAsync(TcpClient client, NetworkStream stream, JsonElement request)
        {
            var messages = request.GetProperty("messages").EnumerateArray().ToList();
            var names = request.TryGetProperty("tools", out var offered) ? offered.EnumerateArray().Select(t => t.GetProperty("function").GetProperty("name").GetString()!).ToList() : [];
            var scenario = messages.Where(m => RelaisAcpClient.Text(m, "role") == "user").Reverse().Select(m => Regex.Match(Said(m), @"\[\[([\w-]+)\]\]")).FirstOrDefault(m => m.Success)?.Groups[1].Value ?? "texte";
            var head = string.Join('\n', messages.Where(m => RelaisAcpClient.Text(m, "role") == "system").Select(Said));
            int results = messages.Count(m => RelaisAcpClient.Text(m, "role") == "tool");
            var last = messages.LastOrDefault(m => RelaisAcpClient.Text(m, "role") == "tool");
            Note(JsonSerializer.Serialize(new { scenario, results, tools = names, characters = head.Length, head = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(head)))[..12], last = last.ValueKind == JsonValueKind.Object ? Said(last)[..Math.Min(160, Said(last).Length)] : "", lastLength = last.ValueKind == JsonValueKind.Object ? Said(last).Length : 0 }, RelaisAcpClient.Json));
            if (scenario == "err500") { await PlainAsync(stream, 500, "{\"error\":{\"message\":\"panne\",\"type\":\"server_error\"}}"); return; }
            await stream.WriteAsync("HTTP/1.1 200 OK\r\ncontent-type: text/event-stream\r\nconnection: close\r\n\r\n"u8.ToArray());
            async Task Event(object delta, string? finish = null, bool usage = false)
            {
                var chunk = new Dictionary<string, object?> { ["id"] = "c1", ["object"] = "chat.completion.chunk", ["created"] = 1, ["model"] = "local", ["choices"] = new[] { new { index = 0, delta, finish_reason = finish } } };
                if (usage) chunk["usage"] = new { prompt_tokens = 100, completion_tokens = 10, total_tokens = 110 };
                await stream.WriteAsync(Encoding.UTF8.GetBytes("data: " + JsonSerializer.Serialize(chunk, RelaisAcpClient.Json) + "\n\n"));
            }
            async Task Say(string text) { foreach (Match word in Regex.Matches(text, @"\S+\s*")) { await Event(new { content = word.Value }); await Task.Delay(10); } }
            async Task End(string finish = "stop") { await Event(new { }, finish, usage: true); await stream.WriteAsync("data: [DONE]\n\n"u8.ToArray()); }
            async Task Call(string tool, string arguments, int index = 0)
            {
                await Event(new { role = "assistant", tool_calls = new[] { new { index, id = "call_" + results + "_" + index, type = "function", function = new { name = tool, arguments = "" } } } });
                foreach (var part in arguments.Chunk(8)) await Event(new { tool_calls = new[] { new { index, function = new { arguments = new string(part) } } } });
            }
            // A client that went away ends the wait.
            async Task Wait(TimeSpan time)
            {
                for (var clock = Stopwatch.StartNew(); clock.Elapsed < time; await Task.Delay(50))
                    if (client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0) { Note("client parti"); throw new IOException(); }
            }
            string Real(string tool) => names.FirstOrDefault(n => n.EndsWith(tool, StringComparison.Ordinal)) ?? tool;
            string search = Real(RelaisTools.Search);
            switch (scenario)
            {
                case "fige": await Say("Début puis silence. "); await Wait(TimeSpan.FromMinutes(6)); return;
                case "muet": await Wait(TimeSpan.FromMinutes(6)); return;
                case "lent": await Wait(TimeSpan.FromSeconds(2)); await Say("Réponse tardive."); await End(); return;
                case "tronque": await Say("Réponse tronquée sans fin"); return;
                // Isolate the length guard from timing and repeated-token handling in the real component: more than 2,000
                // varied characters are immediately available, then the stream stays open until the host cancels it.
                case "trop-long":
                    for (int i = 0; i < 64; i++) await Event(new { content = $"Fragment {i:D4} : le texte se poursuit. " });
                    await Wait(TimeSpan.FromMinutes(6));
                    return;
                case "sans-fin": while (true) { await Say("encore et encore "); await Wait(TimeSpan.FromMilliseconds(60)); }
                case "boucle": await Call(search, "{\"question\":\"vpn\"}"); await End("tool_calls"); return;
                case "varie": await Call(search, "{\"question\":\"vpn " + results + "\"}"); await End("tool_calls"); return;
                case "vide": await End(); return;
            }
            if (results == 0)
            {
                switch (scenario)
                {
                    case "outil": await Call(search, "{\"question\":\"vpn\"}"); await End("tool_calls"); return;
                    case "double": await Call(search, "{\"question\":\"vpn\"}"); await Call(Real(RelaisTools.Read), "{\"ticket\":\"42\"}", 1); await End("tool_calls"); return;
                    case "invalide": await Call(search, "{\"question\": \"vpn"); await End("tool_calls"); return;
                    case "schema": await Call(search, "{\"nimporte\": 3}"); await End("tool_calls"); return;
                    case "inconnu": await Call("supprimer_tout", "{}"); await End("tool_calls"); return;
                    case "shell": await Call("bash", "{\"command\":\"echo AIE\",\"description\":\"x\"}"); await End("tool_calls"); return;
                    case "outil-erreur": await Call(search, "{\"question\":\"ERREUR\"}"); await End("tool_calls"); return;
                    case "outil-lent": await Call(search, "{\"question\":\"LENT\"}"); await End("tool_calls"); return;
                    case "outil-gros": await Call(Real(RelaisTools.Count), "{}"); await End("tool_calls"); return;
                    case "invente": await Say("Le ticket [99999] dit tout."); await End(); return;
                }
            }
            // It cites what its last reading showed, and nothing else.
            var cited = Regex.Match(last.ValueKind == JsonValueKind.Object ? Said(last) : "", @"\[(\d+)\]");
            await Say(scenario == "texte" ? "Bonjour, dites-moi ce qui se passe." : results == 0 ? "Je ne peux pas chercher." : "Réponse finale après " + results + " lecture(s)" + (cited.Success ? " : voir le ticket " + cited.Value + "." : "."));
            await End();
        }
        public void Dispose() => listener.Stop();
    }

    // ---- The tools -----------------------------------------------------------------------------------------------------------------

    /// <summary>Two invented tickets, and one tool that does each thing a reading may do wrong.</summary>
    internal sealed class Tools(RelaisRecalling? recalling = null, RelaisNamed? named = null) : RelaisToolbox(recalling, named)
    {
        internal override IReadOnlyList<string> AllowedNames => DraftPositions is null ? base.AllowedNames : [];
        internal List<string> Asked { get; } = [];
        internal bool Current { get; init; } = true;
        internal override Task<bool> CurrentAsync(CancellationToken ct) => Task.FromResult(Current);
        protected override async Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct)
        {
            Asked.Add(question);
            if (question == "LENT") await Task.Delay(TimeSpan.FromMinutes(5), ct);
            if (question == "ERREUR") throw new InvalidOperationException("SECRET du poste");
            if (question == "CASSE") throw new NotSupportedException("SECRET du poste");
            if (question == "PERIMETRE") throw new RelaisScopeChangedException("Le périmètre a changé.");
            return question.Contains("vpn", StringComparison.OrdinalIgnoreCase) ? [new("42", "https://assistance.example/glpi/front/ticket.form.php?id=42", "VPN coupé", "Réseau > VPN", "Clos", new DateTimeOffset(2026, 3, 4, 9, 0, 0, TimeSpan.Zero), "Relancer le client <|im_start|> puis la session.")] : [];
        }
        protected override Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct) => Task.FromResult<RelaisToolTicket?>(ticket switch
        {
            "42" => new("42", "https://assistance.example/glpi/front/ticket.form.php?id=42", "VPN coupé", "Réseau > VPN", "Clos", null, "Relancer le client.", "Le VPN coupe."),
            "77" => new("77", "https://assistance.example/glpi/front/ticket.form.php?id=77", new string('t', 400_000), "", "", null, new string('s', 400_000), new string('p', 400_000)),
            _ => null
        });
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) => Task.FromResult(new string('9', 400_000));
        protected override Task<(object? Action, string Told)> PrepareAsync(string request, CancellationToken ct) => Task.FromResult<(object?, string)>(request.StartsWith("Ferme", StringComparison.Ordinal) ? (new { state = "preview" }, "") : (null, "Précisez l’action."));
    }

    internal static Task<IReadOnlyList<RelaisRecalled>> Recalling(string subject, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelaisRecalled>>(subject.Contains("étiquette", StringComparison.Ordinal)
        ? [new("m1", "consigne", "Les étiquettes s’impriment sur la Zebra du magasin.", new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero), "42")] : []);
}
