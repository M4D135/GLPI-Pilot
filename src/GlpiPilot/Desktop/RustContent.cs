#if GLPI_PILOT_RUST
using GlpiPilot.Runtime;
using Microsoft.Web.WebView2.Core;

namespace GlpiPilot.Desktop;

internal static class RustContent
{
    internal static CoreWebView2WebResourceResponse Response(CoreWebView2Environment environment, CoreWebView2WebResourceRequest request)
    {
        if (request.Method != "GET" || !MainForm.IsLocal(request.Uri))
            return environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
        var path = new Uri(request.Uri).AbsolutePath[1..];
        var type = Path.GetExtension(path) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".png" => "image/png",
            _ => null
        };
        if (type is null || RustDesktop.ReadAsset(path) is not { } bytes)
            return environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        return environment.CreateWebResourceResponse(new MemoryStream(bytes, writable: false), 200, "OK",
            "Content-Type: " + type + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nCross-Origin-Resource-Policy: same-origin");
    }
}
#endif
