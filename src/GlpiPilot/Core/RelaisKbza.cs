using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlpiPilot.Core;

/// <summary>A KBZA space is private to one audience, one proven user when applicable, and one installation. The existing technical
/// memories remain in the current Windows account; no new technical owner hides them.</summary>
internal sealed record RelaisKbzaScope(string Id, string Installation, bool Public, string Owner)
{
    internal const string LocalInstallation = "poste-local";
    internal static RelaisKbzaScope Of(string installation, bool published, string owner)
    {
        installation = string.IsNullOrWhiteSpace(installation) && !published ? LocalInstallation : installation.Trim();
        if (installation.Length is 0 or > 3000 || published && string.IsNullOrWhiteSpace(owner))
            throw new InvalidOperationException("L’identité et l’installation de cette mémoire ne sont pas établies.");
        owner = published ? owner : "";
        var id = RelaisMemoryRules.Fingerprint(JsonSerializer.Serialize(new { schema = "glpi-kbza-scope/1", published, owner, installation }));
        return new(id, installation, published, owner);
    }
}

/// <summary>The fixed code with which the journal declines an operation. It holds neither a path nor a word of the journal: a log can keep it.</summary>
internal sealed class RelaisKbzaRefusal(string code, string message) : InvalidOperationException(message)
{
    internal string Code { get; } = code;
}

/// <summary>The actual KBZA program is a pinned private component, called on demand over bounded pipes. No knowledge repository,
/// home directory, user configuration or chat model is silently imported.</summary>
internal sealed class RelaisKbza(string componentRoot, string dataRoot, string? testPython = null)
{
    internal const string Schema = "glpi-kbza/1";
    internal const string VectorProfile = "glpi-bge-m3-q4_k_m-int8-normalized/1";
    internal const string RankingProfile = "glpi-bge-reranker-v2-m3/1";
    internal const string UpstreamCommit = "bf935df0529b652a433dbb0ce19b6c58f1072ed7";
    internal const int MaximumWireBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal string Root { get; } = Path.GetFullPath(componentRoot);
    internal string DataRoot { get; } = Path.GetFullPath(dataRoot);
    private readonly SemaphoreSlim _preparation = new(1, 1);
    private readonly RelaisKbzaPreparation _preparationProgress = new();
    private RelaisKbzaRuntime? _prepared;
    internal RelaisKbzaPreparationSnapshot Preparation => _preparationProgress.Snapshot;
    internal bool RuntimeReady => testPython is not null || !OperatingSystem.IsWindows()
        || _prepared is { } runtime && File.Exists(runtime.Python) && File.Exists(runtime.Cygpath);
    internal bool Installed => File.Exists(Path.Combine(Root, "glpi_bridge.py")) && File.Exists(Path.Combine(Root, "upstream", "upstream.json"))
        && (testPython is not null || File.Exists(Path.Combine(Root, "runtime.json")));

    private const int Attempts = 3;
    private const string Interrupted = "process_interrupted";
    // The file was held by another operation at that instant, or the process ended before it said anything.
    private static readonly HashSet<string> Held = new(StringComparer.Ordinal)
    {
        "journal_busy", "journal_storage_unavailable", "journal_database_error", "unexpected_journal_storage_entry", "glpi_space_busy", Interrupted
    };
    // What a reading rests on was written before it ended: the journal gives nothing rather than two states at once.
    private static readonly HashSet<string> Moved = new(StringComparer.Ordinal)
    {
        "conversation_engine_settings_changed", "conversation_revision_graph_changed", "conversation_lineage_graph_changed",
        "conversation_decision_graph_changed", "conversation_context_scope_changed", "learning_state_changed_during_context",
        "native_conversation_search_stale", "conversation_lexical_search_stale"
    };

    /// <summary>The words of the last exchange are prepared in the background while the next question is already asked, and the journal may then
    /// decline what it would give a moment later. A reading changes nothing, and an exchange kept twice under its own turn is still one
    /// exchange: both are asked again, twice at most. Rights, sources and everything that the journal declines for good are declined at once.</summary>
    internal static async Task<JsonObject> AgainAsync(string action, Func<Task<JsonObject>> operation, Action<string> declined, CancellationToken ct, TimeSpan? pause = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await operation().ConfigureAwait(false); }
            catch (Exception error) when (attempt < Attempts && Repeats(action, Reason(error)))
            {
                ct.ThrowIfCancellationRequested();
                declined(Reason(error));
                await Task.Delay((pause ?? TimeSpan.FromMilliseconds(300)) * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>What a log may keep of a failure: the code of the journal, else the kind of the error. A message may quote a conversation.</summary>
    internal static string Reason(Exception error) => error switch
    {
        RelaisKbzaRefusal refusal => refusal.Code,
        EndOfStreamException => Interrupted,
        _ => error.GetType().Name
    };

    private static bool Repeats(string action, string reason) => action switch
    {
        "glpi-capture" => Held.Contains(reason),
        "glpi-recall" or "glpi-status" or "glpi-conversations" or "glpi-conversation-read" or "glpi-conversation-search" or "glpi-conversation-window"
            or "glpi-conversation-current" => Held.Contains(reason) || Moved.Contains(reason),
        _ => false
    };

    internal async Task<JsonObject> CallAsync(RelaisKbzaScope scope, string action, object arguments, bool embeddings,
        Func<string, JsonElement, CancellationToken, Task<object?>> callback, CancellationToken ct, TimeSpan? deadline = null, bool rerank = false,
        bool waitForModel = false)
    {
        if (!Installed) throw new InvalidOperationException("Le composant KBZA complet n’est pas installé sur ce poste.");
        // The one-time private runtime copy has its own bounded preparation
        // deadline. It must not consume the twenty-second journal operation.
        var runtime = await RuntimeAsync(ct).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // In the foreground this pipe also waits for GLPI rights checks, BGE
        // and reranking. Cancellation closes it. EOF, bad frames and failed
        // processes remain errors. Only non-interactive operations have a timer.
        if (!waitForModel || !ct.CanBeCanceled) limit.CancelAfter(deadline ?? TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var script = Path.Combine(Root, "glpi_bridge.py");
        var upstream = Path.Combine(Root, "upstream");
        var home = DataRoot;
        if (runtime.Cygpath is { } cygpath)
        {
            var paths = await PosixPathsAsync(cygpath, [script, upstream, home], token).ConfigureAwait(false);
            (script, upstream, home) = (paths[0], paths[1], paths[2]);
            if (home != "/kbza-home" && !home.StartsWith("/kbza-home/", StringComparison.Ordinal))
                throw new InvalidDataException("Le dossier privé KBZA n’est pas monté sous /kbza-home. Réparez le runtime du compte avant de conserver des échanges.");
        }
        var start = StartInfo(runtime.Python, runtime.RuntimeRoot);
        foreach (var argument in new[] { "-I", "-B", script, "--upstream", upstream, "--home", home, "--scope", scope.Id })
            start.ArgumentList.Add(argument);
        if (embeddings) start.ArgumentList.Add("--embeddings");
        if (rerank) start.ArgumentList.Add("--rerank");
        using var process = Process.Start(start) ?? throw new IOException("KBZA n’a pas démarré.");
        using var kill = token.Register(() => Stop(process));
        // Even trusted dependencies may mention source text in an exception. Never log stderr.
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            await WriteAsync(process, new { action, arguments }, token).ConfigureAwait(false);
            var calls = 0;
            var frames = new FrameReader(process.StandardOutput.BaseStream);
            while (true)
            {
                var line = await frames.ReadAsync(token).ConfigureAwait(false);
                using var message = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var body = message.RootElement;
                if (body.GetProperty("schema").GetString() != Schema) throw new InvalidDataException("Réponse KBZA incompatible.");
                if (body.GetProperty("kind").GetString() == "result")
                {
                    if (!body.GetProperty("ok").GetBoolean())
                    {
                        var code = body.TryGetProperty("error", out var error) ? error.GetString() ?? "indisponible" : "indisponible";
                        throw new RelaisKbzaRefusal(Safe(code), KnownError(code));
                    }
                    var result = JsonNode.Parse(body.GetProperty("result").GetRawText()) as JsonObject
                        ?? throw new InvalidDataException("Réponse KBZA illisible.");
                    process.StandardInput.Close();
                    await process.WaitForExitAsync(token).ConfigureAwait(false);
                    await errors.ConfigureAwait(false);
                    if (process.ExitCode != 0) throw new IOException("KBZA s’est arrêté avant de confirmer l’opération.");
                    return result;
                }
                if (body.GetProperty("kind").GetString() != "request" || ++calls > 64)
                    throw new InvalidDataException("Le dialogue KBZA dépasse sa limite.");
                var id = body.GetProperty("id").GetInt32();
                if (id != calls) throw new InvalidDataException("La séquence des appels KBZA est incohérente.");
                var name = body.GetProperty("action").GetString() ?? "";
                if (name is not ("embed" or "visible" or "source" or "rerank")) throw new InvalidDataException("Appel KBZA inconnu.");
                object? reply;
                try { reply = await InvokeCallbackAsync(name, body.GetProperty("arguments"), rerank, callback, token).ConfigureAwait(false); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    await WriteAsync(process, new { schema = Schema, id, ok = false }, token).ConfigureAwait(false);
                    continue;
                }
                await WriteAsync(process, new { schema = Schema, id, ok = true, result = reply }, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("KBZA a atteint le délai de cette opération. Les échanges déjà conservés restent disponibles.");
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or DecoderFallbackException)
        {
            throw new InvalidDataException("Le dialogue du composant KBZA n’est pas conforme au protocole attendu.", error);
        }
        finally { await StopAndJoinAsync(process).ConfigureAwait(false); }
    }

    internal static Task<object?> InvokeCallbackAsync(string name, JsonElement arguments, bool rerank,
        Func<string, JsonElement, CancellationToken, Task<object?>> callback, CancellationToken ct)
    {
        // A bridge request cannot grant itself a capability omitted by its host.
        if (name == "rerank" && !rerank) throw new InvalidDataException("Le reclassement KBZA n’a pas été activé pour cette opération.");
        return callback(name, arguments, ct);
    }

    internal Task<RelaisKbzaRuntime> PrepareRuntimeAsync(CancellationToken ct) => RuntimeAsync(ct);

    private async Task<RelaisKbzaRuntime> RuntimeAsync(CancellationToken ct)
    {
        if (testPython is not null) return new(testPython, null);
        if (OperatingSystem.IsWindows())
        {
            await _preparation.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_prepared is not null && File.Exists(_prepared.Python) && File.Exists(_prepared.Cygpath)) return _prepared;
                _preparationProgress.Start();
                try
                {
                    _prepared = await RelaisKbzaWindows.PrepareAsync(Root, DataRoot, ct, _preparationProgress).ConfigureAwait(false);
                    _preparationProgress.Ready();
                    return _prepared;
                }
                catch (Exception error)
                {
                    _preparationProgress.Failed(error, ct.IsCancellationRequested);
                    throw;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new TimeoutException("La préparation privée de KBZA a atteint son délai. Les conversations existantes sont conservées."); }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException)
            { throw new InvalidDataException("Le manifeste du runtime privé KBZA est illisible. Vérifiez le pack pour réessayer.", error); }
            finally { _preparation.Release(); }
        }
        var file = Path.Combine(Root, "runtime.json");
        if (new FileInfo(file).Length > 16 * 1024) throw new InvalidDataException("Configuration KBZA trop volumineuse.");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
        var value = document.RootElement;
        if (value.GetProperty("schema").GetString() != "glpi-kbza-runtime/1") throw new InvalidDataException("Runtime KBZA incompatible.");
        var python = OwnedFile(value.GetProperty("python").GetString() ?? "");
        var style = value.GetProperty("pathStyle").GetString();
        if (style is not ("posix" or "cygwin")) throw new InvalidDataException("Le runtime KBZA doit conserver les protections de fichiers privées.");
        if (OperatingSystem.IsWindows() && style != "cygwin") throw new PlatformNotSupportedException("Ce noyau KBZA demande le runtime Windows POSIX qualifié.");
        return new(python, style == "cygwin" ? OwnedFile(value.GetProperty("cygpath").GetString() ?? "") : null);
    }

    private string OwnedFile(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name)) throw new InvalidDataException("Chemin du composant KBZA invalide.");
        var path = Path.GetFullPath(Path.Combine(Root, name));
        if (!path.StartsWith(Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Un fichier du composant KBZA manque ou pointe hors du composant.");
        return path;
    }

    private ProcessStartInfo StartInfo(string executable, string runtimeRoot = "")
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase)
                     || key.StartsWith("KBZA", StringComparison.OrdinalIgnoreCase) || key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(key);
        start.Environment["KBZA_OFFLINE"] = "1";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1"; start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0"; start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_CONFIG_COUNT"] = "2";
        start.Environment["GIT_CONFIG_KEY_0"] = "core.hooksPath"; start.Environment["GIT_CONFIG_VALUE_0"] = "/dev/null";
        start.Environment["GIT_CONFIG_KEY_1"] = "core.fsmonitor"; start.Environment["GIT_CONFIG_VALUE_1"] = "false";
        var binary = runtimeRoot.Length > 0 ? Path.Combine(runtimeRoot, "bin") : Path.Combine(Root, "cygwin", "bin");
        if (Directory.Exists(binary)) start.Environment["PATH"] = binary + Path.PathSeparator + Environment.GetFolderPath(Environment.SpecialFolder.System);
        return start;
    }

    private async Task<string[]> PosixPathsAsync(string cygpath, string[] paths, CancellationToken ct)
    {
        var start = StartInfo(cygpath, Path.GetDirectoryName(Path.GetDirectoryName(cygpath)) ?? "");
        start.ArgumentList.Add("-a");
        start.ArgumentList.Add("-u");
        foreach (var path in paths) start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new IOException("La conversion des chemins KBZA a échoué.");
        using var kill = ct.Register(() => Stop(process));
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            var converted = new List<string>();
            var frames = new FrameReader(process.StandardOutput.BaseStream);
            for (int i = 0; i < paths.Length; i++) converted.Add(await frames.ReadAsync(ct).ConfigureAwait(false));
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            if (process.ExitCode != 0 || converted.Any(path => !path.StartsWith('/') || path.Contains('\0')))
                throw new IOException("Les chemins privés KBZA ne sont pas reconnus par le runtime.");
            return [.. converted];
        }
        finally { await StopAndJoinAsync(process).ConfigureAwait(false); }
    }

    private static async Task WriteAsync(Process process, object value, CancellationToken ct)
    {
        var text = JsonSerializer.Serialize(value, Json);
        if (Encoding.UTF8.GetByteCount(text) > MaximumWireBytes - Encoding.UTF8.GetByteCount(process.StandardInput.NewLine)) throw new InvalidDataException("La demande KBZA dépasse sa limite.");
        await process.StandardInput.WriteLineAsync(text.AsMemory(), ct).ConfigureAwait(false);
        await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
    }

    // Bound the protocol in UTF-8 bytes including LF, as the Python bridge does.
    // Keep unread bytes for the next path or callback instead of awaiting every character.
    internal sealed class FrameReader(Stream stream)
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);
        private readonly byte[] _buffer = new byte[8192];
        private int _offset, _end;

        internal async Task<string> ReadAsync(CancellationToken ct)
        {
            using var frame = new MemoryStream();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (_offset == _end)
                {
                    _offset = 0;
                    _end = await stream.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (_end == 0) throw new EndOfStreamException("KBZA s’est arrêté sans confirmer l’opération.");
                }
                var lf = Array.IndexOf(_buffer, (byte)'\n', _offset, _end - _offset);
                var count = (lf < 0 ? _end : lf) - _offset;
                if (frame.Length + count >= MaximumWireBytes) throw new InvalidDataException("Réponse KBZA trop volumineuse.");
                frame.Write(_buffer, _offset, count);
                _offset += count;
                if (lf < 0) continue;
                _offset++;
                return StrictUtf8.GetString(frame.GetBuffer(), 0, (int)frame.Length).TrimEnd('\r');
            }
        }
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }

    private static async Task StopAndJoinAsync(Process process)
    {
        Stop(process);
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or TimeoutException) { }
    }

    private static string Safe(string code) => System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Za-z0-9_]{1,100}$") ? code : "erreur";

    private static string KnownError(string code) => code switch
    {
        "private_storage_posix_guard_required" => "Le runtime KBZA installé ne garantit pas encore la protection de la mémoire sur ce système.",
        "journal_ancestor_not_trusted" or "journal_storage_not_private" => "Le dossier de mémoire KBZA ne possède pas les protections privées attendues.",
        "forget_blocked_by_links" => "Ce passage est lié à une correction ou une fiche KBZA. Examinez ces liens avant de l’oublier.",
        "forget_plan_stale" => "La mémoire a changé : préparez de nouveau l’oubli.",
        "space_clear_plan_stale" => "Le contenu de cet espace a changé. Préparez de nouveau l’aperçu avant de confirmer son effacement.",
        "scope_erasure_incomplete" => "L’effacement de cet espace a été interrompu. Reprenez-le depuis la mémoire KBZA avant de réutiliser cet espace.",
        "glpi_space_busy" => "Une opération de mémoire est encore en cours dans cet espace. Réessayez après sa fin.",
        "conversation_was_deleted" => "Cette conversation a été effacée. Commencez une nouvelle conversation pour conserver de nouveaux échanges.",
        "conversation_source_unavailable" or "conversation_anchor_unavailable" => "Ce passage ou sa source n’est plus vérifié dans cet espace. Aucun ancien contenu n’a été réutilisé.",
        "capture_source_contains_secret" => "Cet échange n’a pas été conservé car un reçu de source contient un secret détecté.",
        "upstream_source_changed" or "upstream_version_mismatch" or "upstream_manifest_changed" => "Le noyau KBZA ne correspond plus au composant vérifié. Réparez le pack.",
        "bounded_search_platform_unqualified" => "La recherche KBZA avec borne de mémoire stricte n’est pas encore qualifiée sur ce runtime. Le journal et le rappel local restent distincts de cette fonction.",
        "external_capability_not_configured" => "Cette fonction KBZA demande un composant externe qui n’est pas configuré dans ce pack.",
        _ => "KBZA n’a pas confirmé cette opération (" + Safe(code) + ")."
    };
}
