using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace GlpiPilot.Core;

/// <summary>Local Windows OCR, called only after an operator selects a page with no extractable text, or pastes a picture in a question.
/// The native reader receives the inspected bytes through a pipe. Neither the file path nor the text is executable input.</summary>
internal static class RelaisDocumentOcr
{
    internal const int MaximumText = 60000;

    // Windows PowerShell 5.1 exposes the Windows.Data.Pdf and Windows.Media.Ocr WinRT APIs without an extra SDK or network service.
    // Both scripts open the same way: the bytes of the page or of the picture arrive on the standard input, in $inputStream.
    private const string Opening = """
        $ErrorActionPreference = 'Stop'
        try {
            Add-Type -AssemblyName System.Runtime.WindowsRuntime,System.Drawing
            [void][Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType=WindowsRuntime]
            [void][Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType=WindowsRuntime]
            [void][Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType=WindowsRuntime]
            [void][Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
            [void][Windows.Graphics.Imaging.BitmapTransform, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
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
            $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
            if (!$engine) { exit 3 }

        """;
    private const string PageScript = Opening + """
            $pdf = Wait-PilotWinRT ([Windows.Data.Pdf.PdfDocument]::LoadFromStreamAsync($inputStream)) ([Windows.Data.Pdf.PdfDocument])
            $page = $pdf.GetPage([uint32]$env:GLPI_OCR_PAGE)
            $stream = [Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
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
    // Windows reads best where a word is about forty pixels high, and a capture of the screen shows them three times smaller:
    // a first reading measures the words, a second one reads the picture enlarged to that size.
    private const string PictureScript = Opening + """
            $decoder = Wait-PilotWinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($inputStream)) ([Windows.Graphics.Imaging.BitmapDecoder])
            $width = [double]$decoder.PixelWidth
            $height = [double]$decoder.PixelHeight
            if ($width -lt 1 -or $height -lt 1 -or $width * $height -gt 80000000) { exit 4 }
            $most = [Math]::Min([double][Windows.Media.Ocr.OcrEngine]::MaxImageDimension / [Math]::Max($width, $height), [Math]::Sqrt(24000000 / ($width * $height)))
            function Read-PilotPicture([double] $factor) {
                $factor = [Math]::Min($factor, $most)
                $size = [Windows.Graphics.Imaging.BitmapTransform]::new()
                $size.ScaledWidth = [uint32][Math]::Max(1, [Math]::Floor($width * $factor))
                $size.ScaledHeight = [uint32][Math]::Max(1, [Math]::Floor($height * $factor))
                $size.InterpolationMode = [Windows.Graphics.Imaging.BitmapInterpolationMode]::Fant
                $bitmap = Wait-PilotWinRT ($decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8,
                    [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied, $size, [Windows.Graphics.Imaging.ExifOrientationMode]::IgnoreExifOrientation,
                    [Windows.Graphics.Imaging.ColorManagementMode]::DoNotColorManage)) ([Windows.Graphics.Imaging.SoftwareBitmap])
                return Wait-PilotWinRT ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
            }
            $result = Read-PilotPicture 1
            $words = @($result.Lines | ForEach-Object { $_.Words } | ForEach-Object { [double]$_.BoundingRect.Height } | Sort-Object)
            $usual = 14
            if ($words.Count) { $usual = [Math]::Max(1, $words[[int][Math]::Floor($words.Count / 2)]) }
            $factor = [Math]::Min(4, 40 / $usual)
            if ($factor -gt 1.2) {
                $closer = Read-PilotPicture $factor
                if (@($closer.Lines).Count) { $result = $closer }
            }
            $body = ($result.Lines | ForEach-Object { $_.Text }) -join [Environment]::NewLine
            if ($body.Length -gt 60000) { exit 4 }
            [Console]::Out.WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$body)))
            exit 0
        } catch { exit 2 }
        """;

    internal static async Task<(string Preview, string Text)> ReadAsync(byte[] verifiedPdf, int page, CancellationToken ct)
    {
        const string unread = "Windows n’a pas pu lire cette page. Vérifiez le PDF et les langues OCR disponibles.";
        var lines = await RunAsync(PageScript, verifiedPdf, page, unread, "La lecture de cette page a dépassé deux minutes.", ct).ConfigureAwait(false);
        if (lines.Length < 2 || !lines[0].StartsWith("/9j/", StringComparison.Ordinal) || lines[0].Length > 5600000) throw new InvalidDataException(unread);
        return (lines[0], Told(lines[1]));
    }

    /// <summary>The words of a picture, a PNG or a JPEG, line by line as Windows found them. Empty when it holds none.</summary>
    internal static async Task<string> ReadPictureAsync(byte[] picture, CancellationToken ct) =>
        Told((await RunAsync(PictureScript, picture, 1, "Windows n’a pas pu lire cette image.", "La lecture de cette image a dépassé deux minutes.", ct).ConfigureAwait(false))[0]);

    private static string Told(string encoded)
    {
        var text = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        return text.Length <= MaximumText ? text : throw new InvalidDataException("Le texte reconnu dépasse la limite de relecture.");
    }

    private static async Task<string[]> RunAsync(string script, byte[] input, int page, string unread, string late, CancellationToken ct)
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
        foreach (var option in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script }) start.ArgumentList.Add(option);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Le lecteur Windows n’a pas démarré.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await process.StandardInput.BaseStream.WriteAsync(input, token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            var lines = (await output.ConfigureAwait(false)).Replace("\r", "", StringComparison.Ordinal).Split('\n');
            if (process.ExitCode == 3) throw new InvalidOperationException("Aucune langue de reconnaissance de texte n’est installée pour ce compte Windows.");
            return process.ExitCode == 0 ? lines : throw new InvalidDataException(unread);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException(late); }
        finally
        {
            if (!process.HasExited)
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
        }
    }
}
