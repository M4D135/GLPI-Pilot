using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace GlpiPilot.Core;

/// <summary>Local Windows OCR, called only after an operator selects a page with no extractable text.
/// The native reader receives the inspected bytes through a pipe. Neither the file path nor the text is executable input.</summary>
internal static class RelaisDocumentOcr
{
    internal const int MaximumText = 60000;

    // Windows PowerShell 5.1 exposes the Windows.Data.Pdf and Windows.Media.Ocr WinRT APIs without an extra SDK or network service.
    private const string Recognize = """
        $ErrorActionPreference = 'Stop'
        try {
            Add-Type -AssemblyName System.Runtime.WindowsRuntime,System.Drawing
            [void][Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType=WindowsRuntime]
            [void][Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType=WindowsRuntime]
            [void][Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType=WindowsRuntime]
            [void][Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
            [void][Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
            [void][Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime]
            [void][Windows.Media.Ocr.OcrResult, Windows.Foundation, ContentType=WindowsRuntime]
            function Wait-PilotWinRT($operation, [Type] $type) {
                $method = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
                    $_.Name -eq 'AsTask' -and $_.GetParameters().Length -eq 1 -and $_.IsGenericMethodDefinition -and
                    $_.GetGenericArguments().Length -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
                } | Select-Object -First 1
                $task = $method.MakeGenericMethod($type).Invoke($null, @($operation))
                return $task.GetAwaiter().GetResult()
            }
            $raw = [IO.MemoryStream]::new()
            [Console]::OpenStandardInput().CopyTo($raw)
            $raw.Position = 0
            $inputStream = [IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($raw)
            $pdf = Wait-PilotWinRT ([Windows.Data.Pdf.PdfDocument]::LoadFromStreamAsync($inputStream)) ([Windows.Data.Pdf.PdfDocument])
            $page = $pdf.GetPage([uint32]$env:GLPI_OCR_PAGE)
            $stream = [Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
            $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
            if (!$engine) { exit 3 }
            $size = $page.Size
            $bound = [Math]::Min(2048, [int][Windows.Media.Ocr.OcrEngine]::MaxImageDimension)
            $factor = $bound / [Math]::Max([double]$size.Width, [double]$size.Height)
            $options = [Windows.Data.Pdf.PdfPageRenderOptions]::new()
            $options.DestinationWidth = [uint32]($size.Width * $factor)
            $options.DestinationHeight = [uint32]($size.Height * $factor)
            if (!$options.DestinationWidth -or !$options.DestinationHeight) { exit 4 }
            $draw = [System.WindowsRuntimeSystemExtensions]::AsTask($page.RenderToStreamAsync($stream, $options))
            [void]$draw.GetAwaiter().GetResult()
            $stream.Seek(0)
            $decoder = Wait-PilotWinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
            $bitmap = Wait-PilotWinRT ($decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8,
                [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied)) ([Windows.Graphics.Imaging.SoftwareBitmap])
            $result = Wait-PilotWinRT ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
            $body = ($result.Lines | ForEach-Object { $_.Text }) -join [Environment]::NewLine
            $stream.Seek(0)
            $net = [IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream)
            $image = [Drawing.Image]::FromStream($net)
            $jpeg = [IO.MemoryStream]::new()
            $image.Save($jpeg, [Drawing.Imaging.ImageFormat]::Jpeg)
            if ($body.Length -gt 60000 -or $jpeg.Length -gt 4194304) { exit 4 }
            [Console]::Out.WriteLine([Convert]::ToBase64String($jpeg.ToArray()))
            [Console]::Out.WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$body)))
            exit 0
        } catch { exit 2 }
        """;

    internal static async Task<(string Preview, string Text)> ReadAsync(byte[] verifiedPdf, int page, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("L’OCR local nécessite Windows.");
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(executable)) throw new InvalidOperationException("Windows PowerShell 5.1 est nécessaire à la reconnaissance locale.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.ASCII, StandardInputEncoding = new UTF8Encoding(false)
        };
        start.Environment.Remove("PSModulePath");
        start.Environment["GLPI_OCR_PAGE"] = (page - 1).ToString(CultureInfo.InvariantCulture);
        foreach (var option in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", Recognize }) start.ArgumentList.Add(option);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Le lecteur Windows n’a pas démarré.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await process.StandardInput.BaseStream.WriteAsync(verifiedPdf, token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            var lines = (await output.ConfigureAwait(false)).Replace("\r", "", StringComparison.Ordinal).Split('\n');
            if (process.ExitCode == 3) throw new InvalidOperationException("Aucune langue de reconnaissance de texte n’est installée pour ce compte Windows.");
            if (process.ExitCode != 0 || lines.Length < 2 || !lines[0].StartsWith("/9j/", StringComparison.Ordinal) || lines[0].Length > 5600000)
                throw new InvalidDataException("Windows n’a pas pu lire cette page. Vérifiez le PDF et les langues OCR disponibles.");
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(lines[1]));
            if (text.Length > MaximumText) throw new InvalidDataException("Le texte reconnu dépasse la limite de relecture.");
            return (lines[0], text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("La lecture de cette page a dépassé deux minutes."); }
        finally
        {
            if (!process.HasExited)
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
        }
    }
}
