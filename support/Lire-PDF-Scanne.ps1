#requires -Version 5.1
# Windows PowerShell, poste local. Une page à la fois, sans transmission ni import automatique.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Runtime.WindowsRuntime
[void][Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
[void][Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType=WindowsRuntime]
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
function Read-PilotPdfPage([int]$index) {
    $page = $pdf.GetPage([uint32]$index)
    $stream = [Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
    $bitmap = $null
    try {
        $size = $page.Size
        if ($size.Width -gt 4096 -or $size.Height -gt 4096) { throw 'Page trop grande. Exportez une page plus petite.' }
        $draw = [System.WindowsRuntimeSystemExtensions]::AsTask($page.RenderToStreamAsync($stream))
        [void]$draw.GetAwaiter().GetResult()
        $stream.Seek(0)
        $decoder = Wait-PilotWinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $bitmap = Wait-PilotWinRT ($decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8,
            [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied)) ([Windows.Graphics.Imaging.SoftwareBitmap])
        $result = Wait-PilotWinRT ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
        $stream.Seek(0)
        $net = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream)
        try {
            $image = [System.Drawing.Image]::FromStream($net)
            try {
                if ($preview.Image) { $preview.Image.Dispose() }
                $preview.Image = [System.Drawing.Bitmap]::new($image)
            } finally { $image.Dispose() }
        } finally { $net.Dispose() }
        $editor.Text = ($result.Lines | ForEach-Object { $_.Text }) -join [Environment]::NewLine
    } finally {
        if ($bitmap) { $bitmap.Dispose() }
        $stream.Dispose()
        $page.Dispose()
    }
}
$window = [Windows.Forms.Form]::new()
try {
    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
    if (!$engine) { throw 'Aucune langue OCR n’est installée sur ce poste.' }
    $open = [Windows.Forms.OpenFileDialog]::new()
    $open.Filter = 'Document PDF|*.pdf'
    if ($open.ShowDialog() -ne 'OK') { return }
    $file = Get-Item -LiteralPath $open.FileName
    if ($file.Length -gt 50MB -or $file.FullName.StartsWith('\\')) { throw 'Choisissez un fichier local de 50 Mio au maximum.' }
    $source = Wait-PilotWinRT ([Windows.Storage.StorageFile]::GetFileFromPathAsync($file.FullName)) ([Windows.Storage.StorageFile])
    $pdf = Wait-PilotWinRT ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($source)) ([Windows.Data.Pdf.PdfDocument])
    $window.Text = 'GLPI-Pilot · Reconnaissance locale du texte'
    $window.Width = 1080
    $window.Height = 800
    $bar = [Windows.Forms.FlowLayoutPanel]::new()
    $bar.Dock = 'Top'
    $bar.AutoSize = $true
    $number = [Windows.Forms.NumericUpDown]::new()
    $number.Minimum = 1
    $number.Maximum = [decimal]$pdf.PageCount
    $number.Value = 1
    $read = [Windows.Forms.Button]::new()
    $read.AutoSize = $true
    $read.Text = "Lire la page sur $($pdf.PageCount)"
    $check = [Windows.Forms.CheckBox]::new()
    $check.AutoSize = $true
    $check.Text = 'J’ai vérifié le texte et les nombres incertains sur l’image'
    $save = [Windows.Forms.Button]::new()
    $save.AutoSize = $true
    $save.Text = 'Enregistrer la page relue en TXT'
    $save.Enabled = $false
    $split = [Windows.Forms.SplitContainer]::new()
    $split.Dock = 'Fill'
    $preview = [Windows.Forms.PictureBox]::new()
    $preview.Dock = 'Fill'
    $preview.SizeMode = 'Zoom'
    $editor = [Windows.Forms.TextBox]::new()
    $editor.Multiline = $true
    $editor.ScrollBars = 'Vertical'
    $editor.Dock = 'Fill'
    $split.Panel1.Controls.Add($preview)
    $split.Panel2.Controls.Add($editor)
    $bar.Controls.AddRange(@($number,$read,$check,$save))
    $window.Controls.AddRange(@($split,$bar))
    $window.Add_Shown({ $split.SplitterDistance = [int]($split.Width / 2) })
    $number.Add_ValueChanged({ $editor.Clear(); $editor.Enabled = $false; $check.Checked = $false; $check.Enabled = $false })
    $editor.Add_TextChanged({ $check.Checked = $false })
    $check.Enabled = $false
    $check.Add_CheckedChanged({ $save.Enabled = $check.Checked -and $editor.Text.Trim().Length -gt 0 })
    $read.Add_Click({
        $check.Checked = $false
        $check.Enabled = $false
        $editor.Clear()
        try {
            Read-PilotPdfPage ([int]$number.Value - 1)
            $editor.Enabled = $true
            $check.Enabled = $true
            if (!$editor.Text.Trim()) { [void][Windows.Forms.MessageBox]::Show('Aucun texte reconnu. Relisez directement le document.') }
        } catch { [void][Windows.Forms.MessageBox]::Show('Lecture impossible. Vérifiez la page, la langue OCR et la protection du PDF.') }
    })
    $save.Add_Click({
        if (!$check.Checked -or !$editor.Text.Trim()) { return }
        $dialog = [Windows.Forms.SaveFileDialog]::new()
        $dialog.Filter = 'Texte|*.txt'
        $dialog.FileName = "$($file.BaseName)-page-$($number.Value).txt"
        if ($dialog.ShowDialog() -eq 'OK' -and [System.IO.Path]::GetExtension($dialog.FileName) -eq '.txt') {
            $content = "Transcription OCR relue · $($file.Name) · page $($number.Value)" + [Environment]::NewLine + $editor.Text
            [System.IO.File]::WriteAllText($dialog.FileName, $content, [System.Text.Encoding]::UTF8)
        }
    })
    [void]$window.ShowDialog()
} catch {
    [void][Windows.Forms.MessageBox]::Show('OCR indisponible. Utilisez Windows PowerShell 5.1, une langue OCR installée et un PDF local lisible de moins de 50 Mio.')
} finally { $window.Dispose() }
