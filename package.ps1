[CmdletBinding()]
param(
    [string]$AdistarRuntime,
    [ValidateSet('windows-x64', 'linux-x64')]
    [string]$Platform = $(if ($IsLinux) { 'linux-x64' } else { 'windows-x64' })
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $stage = Join-Path 'dist' ([guid]::NewGuid().ToString('N'))
    $folder = Join-Path $stage 'preview-deezer'
    $target = if ($Platform -eq 'linux-x64') { @('-r', 'linux-x64', '--self-contained', 'false') } else { @() }
    if ($AdistarRuntime) { $target += "-p:AdistarRuntime=$AdistarRuntime" }
    dotnet publish src/Deezer.csproj -c Release -o $folder -p:DebugType=None @target
    if ($LASTEXITCODE) { throw 'Plugin build failed.' }
    Copy-Item README.md,LICENSE $folder
    if (Test-Path notices) { Copy-Item -Recurse notices $folder }
    New-Item -ItemType Directory -Force release | Out-Null
    $zip = "release/adistar-deezer-preview-plugin-$Platform.zip"
    Compress-Archive -LiteralPath $folder -DestinationPath $zip -Force
    Get-ChildItem release/adistar-deezer-preview-plugin-*-x64.zip | Sort-Object Name | ForEach-Object {
        "$((Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $($_.Name)"
    } | Set-Content release/SHA256SUMS.txt -Encoding ascii
} finally { Pop-Location }
