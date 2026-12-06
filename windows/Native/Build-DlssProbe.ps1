param(
    [Parameter(Mandatory)]
    [string] $SdkDirectory
)

$ErrorActionPreference = 'Stop'
$sdk = (Resolve-Path -LiteralPath $SdkDirectory).Path
$library = Join-Path $sdk 'lib/Windows_x86_64/x64/nvsdk_ngx_d.lib'
if (!(Test-Path -LiteralPath $library)) {
    throw 'Provide the root of the NVIDIA DLSS SDK, including the x64 NGX library.'
}
if (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    throw 'Run this from an x64 Visual Studio Developer PowerShell with the C++ tools and Windows SDK.'
}

$output = Join-Path $PSScriptRoot '../artifacts/dlss-native'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$output = (Resolve-Path -LiteralPath $output).Path
$source = Join-Path $PSScriptRoot 'DlssProbe.cpp'
$include = Join-Path $sdk 'include'
$exe = Join-Path $output 'DlssProbe.exe'
$object = Join-Path $output 'DlssProbe.obj'
$libraries = @($library, 'd3d11.lib', 'dxgi.lib', 'd3dcompiler.lib', 'kernel32.lib', 'advapi32.lib',
    'shell32.lib', 'shlwapi.lib', 'version.lib', 'wintrust.lib', 'crypt32.lib', 'user32.lib', 'ole32.lib',
    'uuid.lib', 'ws2_32.lib')
& cl.exe /nologo /EHsc /std:c++17 /O2 /MD "/I$include" "/Fe$exe" "/Fo$object" $source @libraries
if ($LASTEXITCODE -ne 0) { throw "DLSS probe build failed ($LASTEXITCODE)." }
$dll = Join-Path $output 'XboxDlss.dll'
$dllObject = Join-Path $output 'XboxDlss.obj'
& cl.exe /nologo /LD /EHsc /std:c++17 /O2 /MD /DXBOX_DLSS_LIBRARY "/I$include" "/Fe$dll" "/Fo$dllObject" $source @libraries
if ($LASTEXITCODE -ne 0) { throw "DLSS library build failed ($LASTEXITCODE)." }
$nrSource = Join-Path $PSScriptRoot 'DlssNrProbe.cpp'
$nrExe = Join-Path $output 'DlssNrProbe.exe'
$nrObject = Join-Path $output 'DlssNrProbe.obj'
& cl.exe /nologo /EHsc /std:c++17 /O2 /MD "/I$include" "/Fe$nrExe" "/Fo$nrObject" $nrSource @libraries d3d12.lib
if ($LASTEXITCODE -ne 0) { throw "DLSS Neural Rendering probe build failed ($LASTEXITCODE)." }
