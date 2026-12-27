#if GLPI_PILOT_RUST
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    // The persistent browser can expose a null Browser property. API-only
    // fixtures have neither a browser nor a driver. Never retry a failed GET.
    private bool UseChromiumStream(IBrowserContext context) =>
        _channel is BrowserChannels.Edge or BrowserChannels.Chrome && (_playwright != null || context.Browser != null);

    // Rust drives GET, redirect, pull and write. The session, URLs and handles
    // live here. Each GET owns an empty target, never a tab used by the operator.
    private async Task ReadAuthenticatedAsync(IBrowserContext context, Uri address, Func<Uri, string, Uri>? redirect,
        Stream output, Func<bool> current, CancellationToken token)
    {
        bool knowledge = redirect is null;
        var hop = new PausedGet(this, context, Check, token);
        Exception? failure = null;
        var scratch = new byte[65536];
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (!current()) throw new InvalidOperationException(ChangedSession);
        }
        int Exchange(int operation, IntPtr pointer, int capacity)
        {
            try
            {
                Check();
                if (capacity is <= 0 or > 65536) throw new InvalidDataException();
                switch (operation)
                {
                    case 1:
                        if (hop.Started)
                        {
                            if (redirect == null || string.IsNullOrWhiteSpace(hop.Location)) throw new InvalidDataException();
                            address = redirect(address, hop.Location);
                            hop.DisposeAsync().AsTask().GetAwaiter().GetResult();
                            hop = new PausedGet(this, context, Check, token);
                        }
                        var head = hop.BeginAsync(address).GetAwaiter().GetResult();
                        Check();
                        if (head.Length > capacity) throw new InvalidDataException();
                        Marshal.Copy(head, 0, pointer, head.Length);
                        return head.Length;
                    case 2:
                        int count = hop.ReadAsync(scratch, capacity).GetAwaiter().GetResult();
                        Check();
                        Marshal.Copy(scratch, 0, pointer, count);
                        return count;
                    case 3:
                        Marshal.Copy(pointer, scratch, 0, capacity);
                        output.Write(scratch, 0, capacity);
                        return capacity;
                    default: throw new InvalidDataException();
                }
            }
            catch (Exception error)
            {
                // No exception can cross the reverse P/Invoke boundary.
                failure = error;
                return -1;
            }
        }
        try
        {
            // Do not block the UI or the browser event dispatcher. Always join
            // the native invocation before disposing the stream or releasing the gate.
            int result = await Task.Run(() => RustInterop.Download(knowledge, Exchange), token);
            Check();
            if (failure is PlaywrightException or JsonException or FormatException or ChannelClosedException)
                throw new InvalidOperationException("La lecture de la réponse GLPI a été interrompue.");
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            if (result == -4 || result == -5 && hop.Location != null && Uri.TryCreate(address, hop.Location, out var next)
                && (IsAuthenticationUrl(next.AbsoluteUri) || next.AbsolutePath.EndsWith("/index.php", StringComparison.OrdinalIgnoreCase)))
            {
                InvalidateSession(context);
                throw new InvalidOperationException("Reconnectez-vous au portail GLPI.");
            }
            if (result < 0) throw new InvalidDataException(result switch
            {
                -2 when knowledge => "La réponse de la base de connaissances dépasse 2 Mio.",
                -2 => "Ce document dépasse 50 Mio. Ouvrez-le directement dans GLPI.",
                -5 => "La redirection GLPI n’est pas autorisée.",
                -6 => "La session GLPI ne permet pas de lire cette ressource.",
                -7 => "Le contenu reçu est incomplet.",
                _ => "Réponse GLPI invalide."
            });
            if (output.Position != result) throw new InvalidDataException("La taille reçue est incohérente.");
        }
        finally { await hop.DisposeAsync(); }
    }

    private sealed class PausedGet(BrowserService owner, IBrowserContext context, Action check, CancellationToken token) : IAsyncDisposable
    {
        private IPage? _page;
        private ICDPSession? _session;
        private Task<JsonElement?>? _navigation;
        private string? _request, _stream;
        private bool _end;
        public bool Started => _page != null;
        public string? Location { get; private set; }

        private Task<JsonElement?> Send(string method, Dictionary<string, object>? args = null)
        {
            check();
            return _session!.SendAsync(method, args).WaitAsync(token);
        }

        public async Task<byte[]> BeginAsync(Uri target)
        {
            check();
            _page = await owner.NewWorkPageAsync(context, token);
            owner.OwnTicketPage(_page, interactive: false);
            _session = await CdpSessionAsync(context.NewCDPSessionAsync(_page)).WaitAsync(token);
            var events = Channel.CreateBounded<JsonElement>(2);
            _page.Close += (_, _) => events.Writer.TryComplete();
            _session.Event("Fetch.requestPaused").OnEvent += (_, args) =>
            {
                if (!args.HasValue || !events.Writer.TryWrite(args.Value)) events.Writer.TryComplete();
            };
            await Send("Network.setCacheDisabled", new() { ["cacheDisabled"] = true });
            await Send("Network.setBypassServiceWorker", new() { ["bypass"] = true });
            var tree = await Send("Page.getFrameTree");
            var main = tree!.Value.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            await Send("Fetch.enable", new() { ["patterns"] = new[] {
                new { urlPattern = "*", requestStage = "Request" }, new { urlPattern = "*", requestStage = "Response" }
            } });
            check();
            _navigation = _session.SendAsync("Page.navigate", new() { ["url"] = target.AbsoluteUri });
            async Task<JsonElement> PauseAsync()
            {
                var waiting = events.Reader.ReadAsync(token).AsTask();
                if (await Task.WhenAny(waiting, _navigation) != waiting)
                {
                    await _navigation;
                    throw new InvalidDataException("La requête GLPI n’a pas pu être interceptée.");
                }
                var e = await waiting;
                check();
                var req = e.GetProperty("request");
                if (e.GetProperty("resourceType").GetString() != "Document" ||
                    e.GetProperty("frameId").GetString() != main || req.GetProperty("method").GetString() != "GET" ||
                    req.GetProperty("url").GetString() != target.AbsoluteUri || e.TryGetProperty("responseErrorReason", out _))
                    throw new InvalidDataException("La requête GLPI a changé.");
                return e;
            }
            var first = await PauseAsync();
            if (first.TryGetProperty("responseStatusCode", out _)) throw new InvalidDataException();
            _request = first.GetProperty("requestId").GetString()!;
            await Send("Fetch.continueRequest", new() { ["requestId"] = _request, ["interceptResponse"] = true });
            var response = await PauseAsync();
            if (response.GetProperty("requestId").GetString() != _request || !response.TryGetProperty("responseStatusCode", out var status))
                throw new InvalidDataException("La réponse GLPI ne correspond pas à la demande.");
            // Never forward the browser's Cookie or Set-Cookie fields.
            var headers = response.GetProperty("responseHeaders");
            string? Single(string name)
            {
                string? value = null;
                foreach (var header in headers.EnumerateArray())
                {
                    if (!name.Equals(header.GetProperty("name").GetString(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (value != null) throw new InvalidDataException("En-tête GLPI ambigu.");
                    value = header.GetProperty("value").GetString()?.Trim();
                }
                return value;
            }
            Location = Single("location");
            var mime = Single("content-type")?.Split(';')[0].Trim();
            var encoding = Single("content-encoding");
            long? length = null;
            if (Single("content-length") is { } declared)
            {
                if (!long.TryParse(declared, NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                    throw new InvalidDataException("Taille de réponse GLPI invalide.");
                length = size;
            }
            return JsonSerializer.SerializeToUtf8Bytes(new {
                status = status.GetInt32(), length,
                location = !string.IsNullOrWhiteSpace(Location),
                encoded = encoding != null && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase),
                html = string.Equals(mime, "text/html", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(mime, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase)
            });
        }

        public async Task<int> ReadAsync(byte[] buffer, int capacity)
        {
            if (_end) return 0;
            if (_stream == null)
            {
                var opened = await Send("Fetch.takeResponseBodyAsStream", new() { ["requestId"] = _request! });
                _stream = opened!.Value.GetProperty("stream").GetString()!;
            }
            var reply = await Send("IO.read", new() { ["handle"] = _stream, ["size"] = capacity });
            var chunk = reply!.Value;
            var data = chunk.GetProperty("data").GetString()!;
            _end = chunk.GetProperty("eof").GetBoolean();
            int n;
            if (chunk.TryGetProperty("base64Encoded", out var encoded) && encoded.GetBoolean())
            {
                if (!Convert.TryFromBase64String(data, buffer.AsSpan(0, capacity), out n)) throw new InvalidDataException();
            }
            else
            {
                if (Encoding.UTF8.GetByteCount(data) > capacity) throw new InvalidDataException();
                n = Encoding.UTF8.GetBytes(data, buffer);
            }
            if (n == 0 && !_end) throw new InvalidDataException("Flux GLPI interrompu.");
            return n;
        }

        public async ValueTask DisposeAsync()
        {
            if (_page == null) return;
            try
            {
                // Never disable Fetch with a pending redirect: it would resume it.
                if (_stream != null && _end) await _session!.SendAsync("IO.close", new() { ["handle"] = _stream });
                if (_request != null && (_stream == null || _end))
                    await _session!.SendAsync("Fetch.failRequest", new() { ["requestId"] = _request, ["errorReason"] = "Aborted" });
            }
            catch (PlaywrightException) { }
            finally
            {
                // During a partial read only close the owned target. Sending Fetch
                // commands before EOF can race an outstanding IO.read.
                try
                {
                    if (!_page.IsClosed) await _page.CloseAsync(new() { RunBeforeUnload = false });
                }
                catch (PlaywrightException) when (_page.IsClosed || token.IsCancellationRequested)
                {
                    token.ThrowIfCancellationRequested();
                }
                finally
                {
                    if (_navigation != null)
                        try { await _navigation; } catch (PlaywrightException) { }
                }
            }
        }
    }
}
#endif
