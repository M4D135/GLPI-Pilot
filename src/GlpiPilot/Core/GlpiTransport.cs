namespace GlpiPilot.Core;

/// <summary>Commands for the existing authenticated browser. No session data in the protocol.</summary>
internal static class GlpiTransport
{
    internal sealed record Plan(int TimeoutMs, int MaxRedirects);

    internal sealed record Transfer(string Next, int Remaining, int TimeoutMs);

    internal static Transfer Advance(string phase, int seconds, int remaining, bool current,
        int status = 0, bool location = false, bool html = false, long? length = null)
    {
#if GLPI_PILOT_RUST
        object state = phase switch
        {
            "response" => new { @event = phase, status, location, html, length },
            "body" => new { @event = phase, length },
            "start" => new { @event = phase },
            _ => throw new ArgumentOutOfRangeException(nameof(phase))
        };
        return RustInterop.Call<Transfer>(new { kind = "documentTransfer", state, seconds, remaining, current });
#else
        var plan = Begin("document", seconds);
        if (!current || remaining > plan.MaxRedirects) return new("stale", remaining, plan.TimeoutMs);
        if (phase == "start") return new("get", plan.MaxRedirects, plan.TimeoutMs);
        var next = phase switch
        {
            "response" => Download(status, remaining, location, html, length),
            "body" => length is >= 0 and <= 52428800 ? "save" : "oversize",
            _ => throw new ArgumentOutOfRangeException(nameof(phase))
        };
        return new(next, next == "redirect" ? remaining - 1 : remaining, plan.TimeoutMs);
#endif
    }

    internal static Plan Begin(string request, int seconds)
    {
#if GLPI_PILOT_RUST
        return RustInterop.Call<Plan>(new { kind = "glpiPlan", request, seconds });
#else
        return request switch
        {
            "document" => new(Math.Clamp(seconds, 10, 3600) * 1000, 3),
            "search" => new(Math.Clamp(seconds, 5, 120) * 1000, 0),
            "form" or "action" => new(Math.Clamp(seconds, 5, 600) * 1000, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };
#endif
    }

    internal static string Server(int status)
    {
#if GLPI_PILOT_RUST
        return RustInterop.Call<string>(new { kind = "glpiServer", status });
#else
        return status switch
        {
            502 or 503 or 504 => "gateway", >= 500 => "server", 401 => "login", 403 => "denied",
            404 => "missing", >= 400 => "refused", _ => "answered"
        };
#endif
    }

    internal static string Download(int status, int remaining, bool location, bool html, long? length)
    {
#if GLPI_PILOT_RUST
        return RustInterop.Call<string>(new { kind = "glpiDownload", status, remaining, location, html, length });
#else
        if (status is >= 300 and < 400) return remaining > 0 && location ? "redirect" : "stop";
        if (status is < 200 or >= 300) return "refused";
        if (html) return "html";
        return length > 50 * 1024 * 1024 ? "oversize" : "body";
#endif
    }
}
