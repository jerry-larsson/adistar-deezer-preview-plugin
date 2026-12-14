#Requires -Version 7.4
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(Mandatory, ParameterSetName='Publish')]
    [ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')]
    [string]$Tag,
    [Parameter(Mandatory, ParameterSetName='Publish')][string]$Notes,
    [Parameter(Mandatory, ParameterSetName='Publish')][string]$WindowsRuntime,
    [Parameter(Mandatory, ParameterSetName='Publish')][string]$LinuxRuntime,
    [Parameter(ParameterSetName='Check')][string]$Directory = (Join-Path $PSScriptRoot 'release')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = 'jerry-larsson/adistar-deezer-preview-plugin'
$publish = $PSCmdlet.ParameterSetName -eq 'Publish'
$previousRuntime = $env:AdistarRuntime
Push-Location $PSScriptRoot
try {
    if ($publish) {
        $Directory = Join-Path $PSScriptRoot 'release'
        $Notes = (Resolve-Path -LiteralPath $Notes).Path
        if (git status --porcelain) { throw 'Commit the release sources before publishing.' }
        $head = git rev-parse HEAD
        if ((gh api "repos/$repo/commits/main" --jq .sha) -ne $head) {
            throw 'Wait for GitHub main to match this checkout.'
        }
        foreach ($platform in 'windows-x64','linux-x64') {
            $runtime = if ($platform -eq 'linux-x64') { $LinuxRuntime } else { $WindowsRuntime }
            $env:AdistarRuntime = (Resolve-Path -LiteralPath $runtime).Path
            dotnet test (Get-Item tests/*.csproj).FullName -c Release
            ./package.ps1 -Platform $platform
        }
    }

    $files = foreach ($platform in 'windows-x64','linux-x64') {
        $file = Get-Item -LiteralPath (Join-Path $Directory "adistar-deezer-preview-plugin-$platform.zip")
        $zip = [IO.Compression.ZipFile]::OpenRead($file.FullName)
        try {
            $entry = $zip.GetEntry('preview-deezer/Adistar.Preview.Deezer.dll')
            if (!$entry -or !$entry.Length) { throw "Missing plugin DLL in $file" }
            $manifest = $zip.GetEntry('preview-deezer/Adistar.Preview.Deezer.deps.json')
            $reader = [IO.StreamReader]::new($manifest.Open())
            try { $target = ($reader.ReadToEnd() | ConvertFrom-Json -AsHashtable).runtimeTarget.name }
            finally { $reader.Dispose() }
            if (($platform -eq 'linux-x64') -ne $target.EndsWith('/linux-x64')) {
                throw "Incorrect runtime $target for $file"
            }
        } finally { $zip.Dispose() }
        $file
    }
    $checksums = foreach ($file in $files) {
        "$((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($file.Name)"
    }
    $checksums
    if (!$publish) { return }
    $sums = Join-Path $Directory 'SHA256SUMS.txt'
    $checksums | Set-Content -LiteralPath $sums -Encoding ascii
    $assets = @($files.FullName) + $sums
    # Keep incomplete uploads private. Never overwrite an existing release.
    gh release create $Tag -R $repo --target $head --draft --title "Adistar Deezer Preview Plugin $($Tag.Substring(1))" --notes-file $Notes @assets
    $draft = gh release view $Tag -R $repo --json assets,isDraft,targetCommitish | ConvertFrom-Json
    if (!$draft.isDraft -or $draft.targetCommitish -ne $head) { throw 'Unexpected release target.' }
    foreach ($path in $assets) {
        $name = Split-Path $path -Leaf
        $asset = @($draft.assets | Where-Object name -eq $name)
        $expected = "sha256:$((Get-FileHash -LiteralPath $path).Hash)"
        if ($asset.Count -ne 1 -or $asset[0].digest -ne $expected) {
            throw "GitHub digest mismatch for $name. Check the draft before publishing."
        }
    }
    gh release edit $Tag -R $repo --draft=false
} finally {
    $env:AdistarRuntime = $previousRuntime
    Pop-Location
}
