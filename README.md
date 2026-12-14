# Adistar Deezer Preview Plugin

This optional plugin looks up an official preview by artist and song title after Adistar has exhausted the local and synchronized preview options. It uses Deezer search without a USDB account or plugin. Installing and enabling the plugin sends the selected artist and title to Deezer when a match is needed. Playback streams the short preview from Deezer's CDN.

## Install

Download **adistar-deezer-preview-plugin-linux-x64.zip** or **adistar-deezer-preview-plugin-windows-x64.zip** from the [latest release](https://github.com/jerry-larsson/adistar-deezer-preview-plugin/releases/latest). Use a version of Adistar that supports standalone preview plugins. Close Adistar and extract the package so that the executable has a sibling folder at `plugins/preview-deezer/` containing `Adistar.Preview.Deezer.dll`. Restart the game and enable **Settings → Plugins and sources → Search for previews online**. To remove the plugin, close the game and remove its folder.

## Matching and cache

The plugin compares normalized artist and title, including edition labels such as live, remix and radio edit. A plain album version can match an unqualified title. The game cache holds the matched track ID and signed preview URL. Repeat playback uses the cached URL until shortly before expiry, then refreshes it by track ID. A successful search with no matching preview is retained for one day. Service failures are retried after a short cooldown. Cached metadata lives in `deezer-preview-matches-v1` under the catalog cache directory.

## Build and test

Requires the .NET 10 SDK and an Adistar build exposing `IPreviewSourcePlugin` and `IPreviewSource`. The default reference is the Release catalog DLL in a sibling Adistar source checkout. Set `AdistarRuntime` to use another build.

```powershell
$env:AdistarRuntime = 'C:\path\to\data_Adistar_windows_x86_64'
dotnet test tests/Adistar.Preview.Tests.csproj
.\package.ps1 -Platform windows-x64

$env:AdistarRuntime = '/opt/Adistar/data_Adistar_linuxbsd_x86_64'
./package.ps1 -Platform linux-x64
```

The archives and SHA-256 checksums are written to `release/`. Packaging does not publish it.

## Disclaimer

This independent community plugin has no affiliation with or endorsement from Deezer. The MIT license covers the plugin code only. Deezer and the respective rights holders retain their rights in the service, recordings and artwork. The release contains no music. Installing this plugin grants no rights to use the service commercially, redistribute recordings or play them in public.

Deezer's developer terms describe private listening and require approval for applications offered online. This release does not establish that Deezer has approved Adistar or this plugin. Check the terms and obtain any permission required for your intended use. [Deezer developer terms](https://cdn-content.dzcdn.net/pdf/CGU-developers.pdf)

## Publish to GitHub

Use PowerShell 7.4+ and an authenticated GitHub CLI. Wait for the GitHub mirror to match the committed source. Replace `vX.Y.Z` with a new version. Use the runtime folders from the Windows and Linux builds of the same Adistar release.

```powershell
./publish.ps1 -Tag vX.Y.Z -Notes ../release-notes.md -WindowsRuntime C:\Adistar\data_Adistar_windows_x86_64 -LinuxRuntime C:\Adistar\data_Adistar_linuxbsd_x86_64
```

This command builds both platforms, checks each archive and uploads the ZIPs and `SHA256SUMS.txt` to a draft. It verifies all three GitHub digests before making the release public. Running `./publish.ps1` without arguments checks existing local packages without publishing. Manual releases through the GitHub website bypass these checks.
