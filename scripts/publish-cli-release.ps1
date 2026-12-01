[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Version,

    [string] $OutputDirectory = "",

    [string] $Runtime = "linux-x64",

    # The CLI has its own packId and channels (linux-cli, win-cli): Velopack names the feed files by channel only
    # (releases.<channel>.json), so the GUI channels win/linux must stay the GUI's.
    [string] $Channel = "",

    [string] $ChecksumFileName = ""
)

$ErrorActionPreference = "Stop"

$PackId = "SosuBot.ClientRenderer.CLI"

$Version = $Version.Trim()
if ($Version.StartsWith("v", [System.StringComparison]::OrdinalIgnoreCase)) {
    $Version = $Version.Substring(1)
}

if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+([.-][0-9A-Za-z.-]+)?$') {
    throw "Invalid version '$Version'. Use MAJOR.MINOR.PATCH, for example 2.0.10."
}

$IsWindowsRuntime = $Runtime -like "win-*"
if ([string]::IsNullOrWhiteSpace($Channel)) {
    $Channel = if ($IsWindowsRuntime) { "win-cli" } else { "linux-cli" }
}
if ($Channel -in @("win", "linux")) {
    throw "Channel '$Channel' belongs to the GUI. Use win-cli or linux-cli for the CLI."
}
if ([string]::IsNullOrWhiteSpace($ChecksumFileName)) {
    $ChecksumFileName = "SHA256SUMS-$Channel.txt"
}
$MainExecutable = if ($IsWindowsRuntime) { "ClientRenderer.CLI.exe" } else { "ClientRenderer.CLI" }

$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$ProjectPath = [System.IO.Path]::Combine($RepositoryRoot, "ClientRenderer.CLI", "ClientRenderer.CLI.csproj")
$PublishDirectory = [System.IO.Path]::Combine(
    $RepositoryRoot,
    "ClientRenderer.CLI",
    "bin",
    "Release",
    "net9.0",
    $Runtime,
    "publish")

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $RepositoryRoot "release-assets-cli"
}
elseif (-not [System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $OutputDirectory = Join-Path $RepositoryRoot $OutputDirectory
}

if (Test-Path $PublishDirectory) {
    Remove-Item $PublishDirectory -Recurse -Force
}
if (Test-Path $OutputDirectory) {
    Remove-Item $OutputDirectory -Recurse -Force
}

New-Item -ItemType Directory -Path $PublishDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

$ReleaseDate = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")

# Self-contained: a render server needs no .NET runtime installed.
Write-Host "Publishing ClientRenderer.CLI $Version for $Runtime..."
$publishArguments = @(
    "publish",
    $ProjectPath,
    "--configuration", "Release",
    "--runtime", $Runtime,
    "--self-contained", "true",
    "--output", $PublishDirectory,
    "--nologo",
    "-p:Version=$Version",
    "-p:InformationalVersion=$Version",
    "-p:ReleaseDate=$ReleaseDate",
    "-p:DebugType=None",
    "-p:DebugSymbols=false"
)
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$MainExecutablePath = Join-Path $PublishDirectory $MainExecutable
if (-not (Test-Path $MainExecutablePath)) {
    throw "The published CLI executable was not found at '$MainExecutablePath'."
}

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    throw "The Velopack CLI (vpk) is not installed or is not available on PATH."
}

Write-Host "Packing Velopack release..."
$packArguments = @(
    "pack",
    "--packId", $PackId,
    "--packVersion", $Version,
    "--packTitle", "ClientRenderer CLI",
    "--packDir", $PublishDirectory,
    "--mainExe", $MainExecutable,
    "--outputDir", $OutputDirectory,
    "--channel", $Channel,
    "--runtime", $Runtime
)
& vpk @packArguments
if ($LASTEXITCODE -ne 0) {
    throw "vpk pack failed with exit code $LASTEXITCODE."
}

$Assets = Get-ChildItem -Path $OutputDirectory -File | Sort-Object Name
if ($Assets.Count -eq 0) {
    throw "Velopack did not produce any release assets in '$OutputDirectory'."
}

# The GUI assets go into the same GitHub Release, so no CLI asset may share a name with them.
$GuiAssetPattern = '^(SosuBot\.ClientRenderer[-.](?!CLI)|releases\.(win|linux)\.json$|assets\.(win|linux)\.json$|RELEASES(-linux)?$)'
$Clashing = $Assets | Where-Object { $_.Name -match $GuiAssetPattern }
if ($Clashing) {
    throw "These CLI assets would overwrite GUI assets: $($Clashing.Name -join ', ')"
}

$ChecksumLines = foreach ($Asset in $Assets) {
    $Hash = (Get-FileHash -Path $Asset.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$Hash *$($Asset.Name)"
}
$ChecksumLines | Set-Content -Path (Join-Path $OutputDirectory $ChecksumFileName) -Encoding ascii

Write-Host "Release assets created in $OutputDirectory"
$Assets | ForEach-Object { Write-Host " - $($_.Name)" }
