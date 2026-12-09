[CmdletBinding()]
param([string]$AdistarRuntime)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $folder = Join-Path (Join-Path 'dist' ([guid]::NewGuid().ToString('N'))) 'preview-deezer'
    $properties = @()
    if ($AdistarRuntime) { $properties += "-p:AdistarRuntime=$AdistarRuntime" }
    dotnet publish src/Deezer.csproj -c Release -o $folder -p:DebugType=None @properties
    if ($LASTEXITCODE) { throw 'Preview plugin build failed.' }
    Copy-Item README.md,LICENSE $folder
    New-Item -ItemType Directory -Force release | Out-Null
    $zip = 'release/adistar-preview-deezer.zip'
    Compress-Archive -LiteralPath $folder -DestinationPath $zip -Force
    Get-Item $zip
} finally { Pop-Location }
