param(
    [string]$Destination = (Join-Path $PSScriptRoot 'artifacts/win-x64-fg/NvidiaVfx'),
    [string]$Cache = (Join-Path $PSScriptRoot 'artifacts/nvidia-download')
)

$ErrorActionPreference = 'Stop'
$wheel = 'nvidia_vfx-0.2.0.0-cp312-abi3-win_amd64.whl'
$url = "https://pypi.nvidia.com/nvidia-vfx/$wheel"
$sha256 = 'CEBAA12411F7E22B39293205C5C4D07B8073D14CA1E0E7727EE4375207A36445'
$expectedLength = 435807359
New-Item -ItemType Directory -Path $Cache, $Destination -Force | Out-Null
$archive = Join-Path (Resolve-Path -LiteralPath $Cache) $wheel
if (!(Test-Path -LiteralPath $archive) -or (Get-Item -LiteralPath $archive).Length -lt $expectedLength) {
    curl.exe --fail --location --retry 2 --retry-all-errors --continue-at - --output $archive $url
    if ($LASTEXITCODE -ne 0) { throw 'La descarga de NVIDIA no terminó. Ejecuta el mismo comando para continuar.' }
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $sha256) {
    throw 'El SHA-256 del paquete NVIDIA no coincide.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
$root = (Resolve-Path -LiteralPath $Destination).Path
try {
    $components = @('cudart64_12.dll', 'NVCVImage.dll', 'nvngxruntime.dll',
        'NVVideoEffects.dll', 'nvVFXVideoFrameGeneration.dll')
    foreach ($name in $components) {
        $entry = $zip.GetEntry("nvvfx/libs/$name")
        if ($null -eq $entry) { throw "Falta $name en el paquete NVIDIA." }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $root $name), $true)
    }
    $notices = Join-Path $root 'Licenses'
    New-Item -ItemType Directory -Path $notices -Force | Out-Null
    foreach ($entry in $zip.Entries) {
        if ($entry.Name -and $entry.FullName.StartsWith('nvidia_vfx-0.2.0.0.dist-info/licenses/')) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $notices $entry.Name), $true)
        }
    }
}
finally {
    $zip.Dispose()
}
Write-Output "Runtime oficial de NVIDIA VFG en $root"
