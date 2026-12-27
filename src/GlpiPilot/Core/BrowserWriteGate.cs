#if GLPI_PILOT_RUST
using Microsoft.Playwright;

namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    // One instance per form. Register before filling it so onchange handlers
    // cannot submit early. Never serialize the URL, POST data, cookies or token.
    private sealed class WriteGate(IFrame frame, string installation, bool create)
    {
        private readonly Uri _ajax = new(installation.TrimEnd('/') + "/ajax/");
        private int _available;
        private string _destination = "";
        private DateTimeOffset _expiry;
        private CancellationToken _cancellation;
        private IRequest? _sent;
        internal bool Consumed => Volatile.Read(ref _sent) != null;
        internal TaskCompletionSource<IResponse> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Arm(bool confirmed, DateTimeOffset expires, bool samePage, string destination,
            bool sameDestination, bool sameValue, bool unchanged, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var facts = new { confirmed, current = DateTimeOffset.UtcNow < expires, page = samePage,
                destination = destination.Length != 0 && sameDestination, value = sameValue, unchanged, cancelled = ct.IsCancellationRequested };
            if (!RustInterop.Call<bool>(new { kind = "glpiWrite", facts }))
                throw new InvalidOperationException("L’aperçu ou le formulaire a changé ou a expiré. Aucun envoi autorisé.");
            _destination = destination;
            _expiry = expires;
            _cancellation = ct;
            Interlocked.Exchange(ref _available, 1);
        }

        internal void Observe(object? sender, IResponse response)
        {
            if (ReferenceEquals(response.Request, Volatile.Read(ref _sent))) Response.TrySetResult(response);
        }

        private string Decide(IRequest request)
        {
            if (request.Method is "GET" or "HEAD" or "OPTIONS") return "read";
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.UserInfo.Length != 0) return "deny";
            var ajax = request.ResourceType is "xhr" or "fetch";
            var endpoint = ajax && url.GetLeftPart(UriPartial.Authority) == _ajax.GetLeftPart(UriPartial.Authority)
                && url.AbsolutePath.StartsWith(_ajax.AbsolutePath, StringComparison.Ordinal)
                ? url.AbsolutePath[_ajax.AbsolutePath.Length..] : "";
            var armed = Volatile.Read(ref _available) == 1;
            var facts = new { request.Method, navigation = request.IsNavigationRequest,
                sameFrame = request.Frame == frame, exactTarget = request.Url == _destination,
                ajax, endpoint, create, armed };
            var decision = RustInterop.Call<string>(new { kind = "glpiRoute", facts });
            if (decision != "submit") return decision;
            // Pure FFI calls may race. Only the winner can release the POST.
            if (!armed || Interlocked.CompareExchange(ref _available, 0, 1) != 1
                || _cancellation.IsCancellationRequested || DateTimeOffset.UtcNow >= _expiry) return "deny";
            Volatile.Write(ref _sent, request);
            return "submit";
        }

        internal async Task Handle(IRoute route)
        {
            string decision;
            try { decision = Decide(route.Request); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { decision = "deny"; }
            if (decision is "read" or "submit") await route.FallbackAsync();
            else await route.AbortAsync();
        }

        internal void Revoke() => Interlocked.Exchange(ref _available, 0);
    }
}
#endif
