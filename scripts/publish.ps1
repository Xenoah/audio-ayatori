[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root "artifacts/$Runtime"

if (Test-Path $output) {
    Remove-Item -Recurse -Force $output
}

dotnet restore (Join-Path $root "AudioAyatori.sln") --locked-mode
dotnet test (Join-Path $root "AudioAyatori.sln") -c Release --no-restore
dotnet restore (Join-Path $root "src/AudioAyatori.App/AudioAyatori.App.csproj") `
    -r $Runtime `
    --locked-mode
dotnet publish (Join-Path $root "src/AudioAyatori.App/AudioAyatori.App.csproj") `
    -c Release `
    -r $Runtime `
    --self-contained true `
    --no-restore `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $output

Copy-Item (Join-Path $root "LICENSE") $output
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.md") $output
Copy-Item -Recurse (Join-Path $root "licenses") (Join-Path $output "licenses")
Copy-Item (Join-Path $root "README.md") $output

Write-Host "Published: $output"
