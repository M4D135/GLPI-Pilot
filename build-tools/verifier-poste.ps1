# Windows PowerShell 5.1 x64 or PowerShell 7 x64. Local inventory only.
[CmdletBinding()]
param(
    [string]$Pack = "$env:LOCALAPPDATA\GLPI-Pilot-Essai-W5",
    [switch]$VerifierEmpreintes
)

if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or ![Environment]::Is64BitProcess) {
    Write-Host 'Lancer ce contrôle sous Windows avec PowerShell 64 bits.'
    return
}

function Get-PosteInventory([string]$ClassName) {
    try { Get-CimInstance -ClassName $ClassName -ErrorAction Stop }
    catch { Write-Host "Information indisponible ($ClassName)." }
}

function Get-PosteVolume([string]$Path) {
    if ($Path -notmatch '^[A-Za-z]:\\') { return }
    try {
        $drive = [IO.DriveInfo]::new($Path.Substring(0, 3))
        if ($drive.DriveType -eq [IO.DriveType]::Fixed) { return $drive }
    } catch { return }
}

# Do not follow junctions, remote shares or placeholders, including paths from the registry.
function Get-PosteFile([string]$Path) {
    if (!(Get-PosteVolume $Path)) { return }
    try {
        $full = [IO.Path]::GetFullPath($Path)
        $current = $full.Substring(0, 3)
        foreach ($part in $full.Substring(3).Split('\')) {
            $current = [IO.Path]::Combine($current, $part)
            # RecallOnOpen and RecallOnDataAccess are missing from older .NET enums.
            $attributes = [IO.File]::GetAttributes($current)
            if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or
                ($attributes -band [IO.FileAttributes]::Offline) -or
                ([int]$attributes -band 0x00440000)) { return }
        }
        $file = [IO.FileInfo]::new($full)
        if ($file.Exists) { return $file }
    } catch { return }
}

function Show-PosteFile([string]$Name, [string]$Path) {
    $file = Get-PosteFile $Path
    if (!$file -or !$file.Length) { Write-Host "$Name — absent, vide ou inaccessible" }
    else { Write-Host "$Name — présent" }
}

function Show-VulkanManifest([string]$Source, [string]$Path) {
    $path = [Environment]::ExpandEnvironmentVariables($Path)
    if ($path.StartsWith('\SystemRoot\', [StringComparison]::OrdinalIgnoreCase)) {
        $path = $env:SystemRoot + $path.Substring('\SystemRoot'.Length)
    }
    $file = Get-PosteFile $path
    if ($file -and $file.Length) { Write-Host "Manifeste Vulkan ($Source) — $($file.Name) présent" }
    else { Write-Host "Manifeste Vulkan ($Source) déclaré, fichier non vérifié" }
}

Write-Host '--- Système et mémoire ---'
$os = Get-PosteInventory Win32_OperatingSystem
if ($os) {
    Write-Host "$($os.Caption) $($os.Version), build $($os.BuildNumber), $($os.OSArchitecture)"
    # Both CIM counters are in KiB.
    $total = $os.TotalVisibleMemorySize * 1KB
    $free = $os.FreePhysicalMemory * 1KB
    Write-Host ('RAM visible {0:N1} Gio, libre {1:N1} Gio' -f ($total / 1GB), ($free / 1GB))
    if ($total -lt 30GB) { Write-Host 'Moins de 30 Gio visibles, vérifier le choix du 35B.' }
    if ($free -lt 15537914144L + 3GB) { Write-Host 'Marge de 3 Gio insuffisante pour la puce intégrée à cet instant.' }
}
foreach ($cpu in (Get-PosteInventory Win32_Processor)) { Write-Host "Processeur — $($cpu.Name), architecture $($cpu.Architecture) (9 = x64)" }

Write-Host '--- Graphisme et Vulkan x64 ---'
$system = [Environment]::SystemDirectory
$loader = Get-PosteFile "$system\vulkan-1.dll"
if ($loader -and $loader.Length) {
    try { Write-Host "Chargeur vulkan-1.dll — $([Diagnostics.FileVersionInfo]::GetVersionInfo($loader.FullName).FileVersion)" }
    catch { Write-Host 'Chargeur vulkan-1.dll présent, version illisible.' }
} else { Write-Host 'Chargeur vulkan-1.dll absent, vide ou inaccessible.' }
foreach ($gpu in (Get-PosteInventory Win32_VideoController)) {
    Write-Host "$($gpu.Name) — pilote $($gpu.DriverVersion), état $($gpu.Status)"
    try {
        $driver = Get-ItemPropertyValue -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Enum\$($gpu.PNPDeviceID)" -Name Driver -ErrorAction Stop
        $names = Get-ItemPropertyValue -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Control\Class\$driver" -Name VulkanDriverName -ErrorAction Stop
        foreach ($name in $names) { Show-VulkanManifest $gpu.Name $name }
    } catch { Write-Host 'Déclaration VulkanDriverName non trouvée ou illisible pour cette carte.' }
}
try {
    $drivers = Get-Item -LiteralPath 'HKLM:\SOFTWARE\Khronos\Vulkan\Drivers' -ErrorAction Stop
    foreach ($name in $drivers.GetValueNames()) {
        if ($drivers.GetValue($name) -eq 0) { Show-VulkanManifest 'Khronos' $name }
    }
} catch { Write-Host 'Liste globale Khronos absente ou illisible.' }
Write-Host 'Ces indices ne prouvent pas le calcul Vulkan. Vérifier une génération dans le journal.'

Write-Host '--- Volumes locaux ---'
$local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData, [Environment+SpecialFolderOption]::DoNotVerify)
$models = "$local\GLPI-Pilot\Relais\models"
foreach ($entry in @{'Pack' = $Pack; 'Données' = $models; 'Temporaire' = $env:TEMP}.GetEnumerator()) {
    $volume = Get-PosteVolume $entry.Value
    if ($volume -and $volume.IsReady) {
        Write-Host ('{0} — {1} {2}, {3:N2} Gio libres' -f $entry.Key, $volume.Name, $volume.DriveFormat, ($volume.AvailableFreeSpace / 1GB))
        if ($entry.Key -eq 'Données' -and $volume.DriveFormat -ne 'NTFS') { Write-Host 'KBZA exige un disque fixe NTFS.' }
    } else { Write-Host "$($entry.Key) — chemin absolu sur disque fixe local requis ou volume indisponible" }
}

Write-Host '--- Pack Windows x64 autonome (.NET 10 inclus) ---'
# Depuis la 6.0, le dossier de KBZA porte sa version.
$kbza = @(Get-ChildItem -LiteralPath "$Pack\wad\components" -Directory -Filter 'kbza-*' -ErrorAction SilentlyContinue)[-1]
$kbzaFolder = if ($kbza) { $kbza.Name } else { 'kbza' }
foreach ($item in @('GLPI-Pilot.exe', 'wad\web\index.html', "wad\components\$kbzaFolder\runtime.json",
    'wad\relais\bin\llama-completion.exe', 'wad\relais\bin\llama.dll', 'wad\relais\bin\ggml.dll',
    'wad\relais\bin\ggml-base.dll', 'wad\relais\bin\ggml-cpu-x64.dll', 'wad\relais\bin\libomp.dll',
    'wad\relais\graphics\ggml-vulkan.dll', 'wad\relais\decision\runtime\openvino_intel_npu_plugin.dll')) {
    Show-PosteFile $item "$Pack\$item"
}
foreach ($dll in @('msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')) {
    Show-PosteFile "Indice Visual C++ x64 (système) $dll" "$system\$dll"
}
$fixed = "$Pack\wad\runtime\webview2"
$webview = Get-PosteFile "$fixed\msedgewebview2.exe"
if ($webview -and $webview.Length) {
    Write-Host 'Exécutable WebView2 fixe présent dans le pack.'
    Show-PosteFile 'WebView2 fixe (msedge.dll)' "$fixed\msedge.dll"
} else {
    Write-Host 'WebView2 fixe non détecté. Vérifier le pack PROD ou Evergreen pour PROD-LIGHT.'
    $client = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    $versions = foreach ($key in @('HKLM:\SOFTWARE\WOW6432Node', 'HKLM:\SOFTWARE', 'HKCU:\SOFTWARE')) {
        $pv = (Get-ItemProperty -LiteralPath "$key\$client" -Name pv -ErrorAction SilentlyContinue).pv
        if ($pv -and $pv -ne '0.0.0.0') { $pv }
    }
    if ($versions) { Write-Host "WebView2 Evergreen déclaré — $versions" }
    else { Write-Host 'WebView2 Evergreen non détecté dans le registre.' }
}

# Match the offline layout in the guide. Never combine shards from different directories.
function Show-PosteWeights([string]$Folder, [string]$Name, [long]$Bytes, [string]$Sha256) {
    $file = Get-PosteFile "$Folder\$Name"
    if (!$file) {
        Write-Host "$Name — absent ou inaccessible, $Bytes octets attendus"
    } elseif ($file.Length -ne $Bytes) {
        Write-Host "$Name — taille incorrecte, $($file.Length) octets sur $Bytes attendus"
    } elseif ($VerifierEmpreintes) {
        try {
            $hash = Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop
            if ($hash.Hash -eq $Sha256) { Write-Host "$Name — $Bytes octets, SHA-256 conforme" }
            else { Write-Host "$Name — $Bytes octets, SHA-256 INCORRECT" }
        } catch { Write-Host "$Name — $Bytes octets, SHA-256 illisible" }
    } else { Write-Host "$Name — $Bytes octets, taille conforme, empreinte non vérifiée" }
}

Write-Host '--- %LOCALAPPDATA%\GLPI-Pilot\Relais\models (compte courant) ---'
Show-PosteWeights $models 'qwen4-35b-a3b-gsq-rco-iq3_xxs-00001-of-00002.gguf' 15537914144L '6c9edd5ee7913f23bb57160408b0f9c7acf9d92354b84dcaba7bdbc0a0e5b033'
Show-PosteWeights $models 'qwen4-35b-a3b-gsq-rco-iq3_xxs-00002-of-00002.gguf' 21760487616L '537fac733dd303202d4d13e517fd27eb0726b4e6452a45ae6540fa5db067ba0e'
Show-PosteWeights $models 'bge-reranker-v2-m3-q8_0.gguf' 635676416 'a43c7c9b11a4c1517e5bf95151960e1621d1b72f7a493364b01e386cf1aaa1d3'
Write-Host '--- Recherche par le sens dans le pack ---'
Show-PosteWeights "$Pack\wad\knowledge\embeddings" 'bge-m3-q4_k_m.gguf' 437778496 '6d39681b26c61279ac1f82db35a04a05009e94c415b51c858ff571489a82fc06'
