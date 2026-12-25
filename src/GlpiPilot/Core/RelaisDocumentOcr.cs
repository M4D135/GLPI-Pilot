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
    // Both scripts open the same way: the bytes of the page or of the picture arrive on the standard input, in $raw and, for Windows, in $inputStream.
    private const string Opening = """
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
    // The capture of a screen shows its words three times smaller than Windows reads them best. How it is enlarged matters more than how much, and no size
    // reads everything: a path is lost at one and found at another. A first reading measures the words. It confuses digits on small words, so it is kept only
    // when nothing was read larger; otherwise the larger reading that holds the most is kept.
    private const string PictureScript = Opening + """
            $image = [Drawing.Bitmap]::new($raw)
            $width = [double]$image.Width
            $height = [double]$image.Height
            if ($width * $height -gt 80000000) { exit 4 }
            $most = [Math]::Min([double][Windows.Media.Ocr.OcrEngine]::MaxImageDimension / [Math]::Max($width, $height), [Math]::Sqrt(12000000 / ($width * $height)))
            $gray = [Drawing.Imaging.ImageAttributes]::new()
            $gray.SetColorMatrix([Drawing.Imaging.ColorMatrix]::new([single[][]]@(
                [single[]]@(0.299, 0.299, 0.299, 0, 0), [single[]]@(0.587, 0.587, 0.587, 0, 0), [single[]]@(0.114, 0.114, 0.114, 0, 0),
                [single[]]@(0, 0, 0, 1, 0), [single[]]@(0, 0, 0, 0, 1))))
            $gray.SetWrapMode([Drawing.Drawing2D.WrapMode]::TileFlipXY)
            function Read-PilotPicture([double] $factor) {
                $wide = [int][Math]::Max(1, [Math]::Floor($width * $factor))
                $high = [int][Math]::Max(1, [Math]::Floor($height * $factor))
                $drawn = [Drawing.Bitmap]::new($wide, $high, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
                $paint = [Drawing.Graphics]::FromImage($drawn)
                $paint.Clear([Drawing.Color]::White)
                $paint.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $paint.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $paint.DrawImage($image, [Drawing.Rectangle]::new(0, 0, $wide, $high), 0, 0, $image.Width, $image.Height, [Drawing.GraphicsUnit]::Pixel, $gray)
                $paint.Dispose()
                $flow = [IO.MemoryStream]::new()
                $drawn.Save($flow, [Drawing.Imaging.ImageFormat]::Bmp)
                $drawn.Dispose()
                $flow.Position = 0
                $decoder = Wait-PilotWinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync([IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($flow))) ([Windows.Graphics.Imaging.BitmapDecoder])
                $bitmap = Wait-PilotWinRT ($decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8,
                    [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied)) ([Windows.Graphics.Imaging.SoftwareBitmap])
                return Wait-PilotWinRT ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
            }
            function Read-PilotText($read) { return ($read.Lines | ForEach-Object { $_.Text }) -join [Environment]::NewLine }
            function Measure-PilotText([string] $text) { return ($text -replace '[^\p{L}\p{Nd}]', '').Length }
            $first = Read-PilotPicture ([Math]::Min(1, $most))
            $words = @($first.Lines | ForEach-Object { $_.Words } | ForEach-Object { [double]$_.BoundingRect.Height } | Sort-Object)
            $usual = 10
            if ($words.Count) { $usual = [Math]::Max(1, $words[[int][Math]::Floor($words.Count / 2)]) }
            $factors = @(14, 23, 36 | ForEach-Object { [Math]::Min([Math]::Min(4, $_ / $usual), $most) } | Where-Object { $_ -gt 1.1 } | Select-Object -Unique)
            $body = ''
            foreach ($factor in $factors) {
                $text = Read-PilotText (Read-PilotPicture $factor)
                if ((Measure-PilotText $text) -gt (Measure-PilotText $body)) { $body = $text }
            }
            if (!$body) { $body = Read-PilotText $first }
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
