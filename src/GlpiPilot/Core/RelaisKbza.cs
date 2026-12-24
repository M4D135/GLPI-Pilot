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

/// <summary>The actual KBZA program is a pinned private component. One resident process serves one data folder over bounded pipes, one
/// request at a time, and ends with the application. No knowledge repository, home directory, user configuration or chat model is
/// silently imported.</summary>
internal sealed class RelaisKbza(string componentRoot, string dataRoot, string? testPython = null) : IDisposable
{
    internal const string Schema = "glpi-kbza/1";
    internal const string VectorProfile = "glpi-bge-m3-q4_k_m-int8-normalized/1";
    internal const string RankingProfile = "glpi-bge-reranker-v2-m3/1";
    internal const string UpstreamCommit = "1b553e8c8ede001b24e7371fd9442e1df656a889";
    internal const string Version = "2.36.16";
    /// <summary>An update lays its files over the pack and removes none: each version has its own folder, so that two never mix.</summary>
    internal const string Folder = "kbza-" + Version;
    internal const int MaximumWireBytes = 2 * 1024 * 1024;
    private const int MaximumCallbacks = 64;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    // A dead process is replaced and these are asked again: they change nothing, or the turn identifier makes a second capture a no-op.
    private static readonly HashSet<string> Repeatable = new(StringComparer.Ordinal)
    {
        "glpi-status", "glpi-capture", "glpi-recall", "glpi-conversations", "glpi-conversation-read", "glpi-conversation-search",
        "glpi-conversation-window", "glpi-conversation-current", "memory-views"
    };
    internal string Root { get; } = Path.GetFullPath(componentRoot);
    internal string DataRoot { get; } = Path.GetFullPath(dataRoot);
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly object _state = new();
    private Service? _service;
    private CancellationTokenSource? _background;
    private int _waiting;
    private bool _prepared, _formerRemoved, _disposed;
    internal bool Installed => File.Exists(Path.Combine(Root, "glpi_bridge.py")) && File.Exists(Path.Combine(Root, "upstream", "upstream.json"))
        && (testPython is not null || File.Exists(Path.Combine(Root, "runtime.json")));
    /// <summary>The process that would answer now, for checks and the memory page.</summary>
    internal int? ProcessId { get { lock (_state) return _service is { Child.Alive: true } running ? running.Child.Id : null; } }

    internal async Task<JsonObject> CallAsync(RelaisKbzaScope scope, string action, object arguments, bool embeddings,
        Func<string, JsonElement, CancellationToken, Task<object?>> callback, CancellationToken ct, TimeSpan? deadline = null, bool rerank = false,
        bool waitForModel = false, bool background = false)
    {
        if (!Installed) throw new InvalidOperationException("Le composant KBZA complet n’est pas installé sur ce poste.");
        // A projection waits for the engine that a question just reserved, and the question waits here: the projection gives way. Its
        // next callback is refused, KBZA keeps what is already projected, and a later run resumes.
        if (!background) lock (_state) { _waiting++; _background?.Cancel(); }
        try { await _turn.WaitAsync(ct).ConfigureAwait(false); }
        finally { if (!background) lock (_state) _waiting--; }
        using var yielded = background ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
        try
        {
            if (yielded is not null) lock (_state) { _background = yielded; if (_waiting > 0) yielded.Cancel(); }
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var result = await AskAsync(await ServiceAsync(ct).ConfigureAwait(false), scope, action, arguments, embeddings, rerank, callback,
                        ct, yielded?.Token ?? ct, waitForModel && ct.CanBeCanceled ? Timeout.InfiniteTimeSpan : deadline ?? TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    if (testPython is null && !_formerRemoved)
                    {
                        _formerRemoved = true;
                        _ = Task.Run(() => { RelaisKbzaWindows.RemoveFormerRuntime(DataRoot); RelaisKbzaWindows.RemoveFormerComponents(Root); }, CancellationToken.None);
                    }
                    return result;
                }
                catch (IOException) when (attempt == 0 && Repeatable.Contains(action)) { }
                catch (InvalidOperationException) when (yielded is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
                { throw new OperationCanceledException("Ce travail de fond a laissé la place à une question.", yielded.Token); }
            }
        }
        finally
        {
            if (yielded is not null) lock (_state) _background = null;
            _turn.Release();
        }
    }

    private async Task<JsonObject> AskAsync(Service service, RelaisKbzaScope scope, string action, object arguments, bool embeddings, bool rerank,
        Func<string, JsonElement, CancellationToken, Task<object?>> callback, CancellationToken ct, CancellationToken yielded, TimeSpan deadline)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // In the foreground this pipe also waits for GLPI rights checks, BGE and reranking: a person never meets a timer.
        limit.CancelAfter(deadline);
        var token = limit.Token;
        var answered = false;
        try
        {
            var number = ++service.Requests;
            await WriteAsync(service, new { schema = Schema, id = number, scope = scope.Id, embeddings, rerank, action, arguments }, token).ConfigureAwait(false);
            for (var calls = 1; ; calls++)
            {
                var line = await service.Frames.ReadAsync(token).ConfigureAwait(false);
                using var message = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var body = message.RootElement;
                if (body.GetProperty("schema").GetString() != Schema) throw new InvalidDataException("Réponse KBZA incompatible.");
                if (body.GetProperty("kind").GetString() == "result")
                {
                    if (body.GetProperty("id").GetInt32() != number) throw new InvalidDataException("La réponse KBZA ne correspond pas à la demande.");
                    if (!body.GetProperty("ok").GetBoolean())
                    {
                        answered = true;
                        throw new InvalidOperationException(KnownError(body.GetProperty("error").GetString() ?? "indisponible"));
                    }
                    var result = JsonNode.Parse(body.GetProperty("result").GetRawText()) as JsonObject ?? throw new InvalidDataException("Réponse KBZA illisible.");
                    answered = true;
                    return result;
                }
                if (body.GetProperty("kind").GetString() != "request" || calls > MaximumCallbacks) throw new InvalidDataException("Le dialogue KBZA dépasse sa limite.");
                if (body.GetProperty("id").GetInt32() != calls) throw new InvalidDataException("La séquence des appels KBZA est incohérente.");
                var name = body.GetProperty("action").GetString() ?? "";
                if (name is not ("embed" or "visible" or "source" or "rerank")) throw new InvalidDataException("Appel KBZA inconnu.");
                object? reply;
                try
                {
                    using var step = CancellationTokenSource.CreateLinkedTokenSource(token, yielded);
                    step.Token.ThrowIfCancellationRequested();
                    reply = await InvokeCallbackAsync(name, body.GetProperty("arguments"), rerank, callback, step.Token).ConfigureAwait(false);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    await WriteAsync(service, new { schema = Schema, id = calls, ok = false }, token).ConfigureAwait(false);
                    continue;
                }
                await WriteAsync(service, new { schema = Schema, id = calls, ok = true, result = reply }, token).ConfigureAwait(false);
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
        // Stopping an operation is stopping its process: SQLite undoes an unfinished write and the next request starts another one.
        finally { if (!answered) End(service); }
    }

    internal static Task<object?> InvokeCallbackAsync(string name, JsonElement arguments, bool rerank,
        Func<string, JsonElement, CancellationToken, Task<object?>> callback, CancellationToken ct)
    {
        // A bridge request cannot grant itself a capability omitted by its host.
        if (name == "rerank" && !rerank) throw new InvalidDataException("Le reclassement KBZA n’a pas été activé pour cette opération.");
        return callback(name, arguments, ct);
    }

    private async Task<Service> ServiceAsync(CancellationToken ct)
    {
        lock (_state)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_service is { Child.Alive: true } running) return running;
            _service?.Child.Dispose();
        }
        var python = testPython;
        if (python is null)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("La mémoire KBZA demande Windows.");
            try { python = await RelaisKbzaWindows.PrepareAsync(Root, DataRoot, verified: _prepared, ct).ConfigureAwait(false); }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException)
            { throw new InvalidDataException("Le manifeste du moteur KBZA est illisible. Réparez le pack pour réessayer.", error); }
            _prepared = true;
        }
        // Nothing of the account enters the process: its home and its temporary folder are the private folder itself.
        var environment = new Dictionary<string, string> { ["KBZA_OFFLINE"] = "1", ["HOME"] = DataRoot, ["USERPROFILE"] = DataRoot, ["TEMP"] = DataRoot, ["TMP"] = DataRoot };
        if (Environment.GetEnvironmentVariable("SystemRoot") is { Length: > 0 } system) environment["SystemRoot"] = system;
        RelaisHarnessChild child;
        try
        {
            child = RelaisHarnessChild.Start(python, ["-I", "-B", Path.Combine(Root, "glpi_bridge.py"), "--upstream", Path.Combine(Root, "upstream"),
                "--home", testPython is null ? RelaisKbzaWindows.Whole(DataRoot) : DataRoot],
                Root, environment);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        { throw new InvalidOperationException("Le moteur de mémoire KBZA n’a pas démarré.", error); }
        lock (_state)
        {
            if (_disposed) { child.Dispose(); ObjectDisposedException.ThrowIf(true, this); }
            return _service = new(child);
        }
    }

    private void End(Service service)
    {
        lock (_state) if (_service == service) _service = null;
        service.Child.Dispose();
    }

    /// <summary>Frees the process once the request in progress is over. The next request starts another one.</summary>
    internal async Task StopAsync()
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            Service? service;
            lock (_state) { service = _service; _service = null; }
            if (service is null) return;
            service.Child.Stop(TimeSpan.FromSeconds(2));
            if (testPython is null) RelaisKbzaWindows.Settle(DataRoot);
        }
        finally { _turn.Release(); }
    }

    public void Dispose()
    {
        Service? service;
        lock (_state) { _disposed = true; service = _service; _service = null; }
        service?.Child.Dispose();
    }

    private sealed class Service(RelaisHarnessChild child)
    {
        internal RelaisHarnessChild Child { get; } = child;
        internal FrameReader Frames { get; } = new(child.Output);
        internal int Requests { get; set; }
    }

    private static async Task WriteAsync(Service service, object value, CancellationToken ct)
    {
        var frame = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (frame.Length >= MaximumWireBytes) throw new InvalidDataException("La demande KBZA dépasse sa limite.");
        await service.Child.Input.WriteAsync(frame, ct).ConfigureAwait(false);
        await service.Child.Input.WriteAsync("\n"u8.ToArray(), ct).ConfigureAwait(false);
        await service.Child.Input.FlushAsync(ct).ConfigureAwait(false);
    }

    // Bound the protocol in UTF-8 bytes including LF, as the Python bridge does.
    // Keep unread bytes for the next frame instead of awaiting every character.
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

    private static string KnownError(string code) => code switch
    {
        "journal_ancestor_not_trusted" or "journal_storage_not_private" => "Le dossier de mémoire KBZA ne possède pas les protections privées attendues.",
        "forget_blocked_by_links" => "Ce passage est lié à une correction. Examinez ce lien avant de l’oublier.",
        "forget_plan_stale" => "La mémoire a changé : préparez de nouveau l’oubli.",
        "space_clear_plan_stale" => "Le contenu de cet espace a changé. Préparez de nouveau l’aperçu avant de confirmer son effacement.",
        "scope_erasure_incomplete" => "L’effacement de cet espace a été interrompu. Reprenez-le depuis la mémoire KBZA avant de réutiliser cet espace.",
        "glpi_space_busy" => "Une opération de mémoire est encore en cours dans cet espace. Réessayez après sa fin.",
        "conversation_was_deleted" => "Cette conversation a été effacée. Commencez une nouvelle conversation pour conserver de nouveaux échanges.",
        "conversation_source_unavailable" or "conversation_anchor_unavailable" => "Ce passage ou sa source n’est plus vérifié dans cet espace. Aucun ancien contenu n’a été réutilisé.",
        "capture_source_contains_secret" => "Cet échange n’a pas été conservé car un reçu de source contient un secret détecté.",
        "upstream_source_changed" or "upstream_version_mismatch" or "upstream_manifest_changed" => "Le noyau KBZA ne correspond plus au composant vérifié. Réparez le pack.",
        "external_capability_not_configured" => "Cette fonction KBZA demande un composant externe qui n’est pas configuré dans ce pack.",
        _ => "KBZA n’a pas confirmé cette opération (" + (System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Za-z0-9_]{1,100}$") ? code : "erreur") + ")."
    };
}
