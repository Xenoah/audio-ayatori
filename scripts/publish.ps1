#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
$output = Join-Path $artifacts $Runtime
$serviceOutput = Join-Path $output "Service"
$symbols = Join-Path $artifacts "$Runtime-symbols"

function Invoke-Dotnet {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & dotnet @Arguments
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        throw "dotnet exited with code ${exitCode}: dotnet $($Arguments -join ' ')"
    }
}

foreach ($path in @($output, $symbols)) {
    if (Test-Path $path) {
        Remove-Item -Recurse -Force $path
    }
}

Invoke-Dotnet -Arguments @(
    "restore",
    (Join-Path $root "AudioAyatori.sln")
)
Invoke-Dotnet -Arguments @(
    "test",
    (Join-Path $root "AudioAyatori.sln"),
    "-c", "Release",
    "--no-restore"
)
Invoke-Dotnet -Arguments @(
    "restore",
    (Join-Path $root "src/AudioAyatori.App/AudioAyatori.App.csproj"),
    "-r", $Runtime
)
Invoke-Dotnet -Arguments @(
    "publish",
    (Join-Path $root "src/AudioAyatori.App/AudioAyatori.App.csproj"),
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", "true",
    "--no-restore",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-o", $output
)
Invoke-Dotnet -Arguments @(
    "restore",
    (Join-Path $root "src/AudioAyatori.Service/AudioAyatori.Service.csproj"),
    "-r", $Runtime
)
Invoke-Dotnet -Arguments @(
    "publish",
    (Join-Path $root "src/AudioAyatori.Service/AudioAyatori.Service.csproj"),
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", "true",
    "--no-restore",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-o", $serviceOutput
)

$pdbFiles = @(Get-ChildItem -Path $output -Filter "*.pdb" -File -Recurse)
if ($pdbFiles.Count -eq 0) {
    throw "The publish output did not contain symbol files."
}

foreach ($pdb in $pdbFiles) {
    $relativePath = [System.IO.Path]::GetRelativePath($output, $pdb.FullName)
    $symbolPath = Join-Path $symbols $relativePath
    $symbolDirectory = Split-Path -Parent $symbolPath
    New-Item -ItemType Directory -Path $symbolDirectory -Force | Out-Null
    Move-Item -Path $pdb.FullName -Destination $symbolPath
}

Copy-Item (Join-Path $root "LICENSE") $output
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.md") $output
Copy-Item -Recurse (Join-Path $root "licenses") (Join-Path $output "licenses")
Copy-Item (Join-Path $root "README.md") $output
Copy-Item (Join-Path $root "CHANGELOG.md") $output

Write-Host "Published: $output"
Write-Host "Control service: $serviceOutput"
Write-Host "Symbols: $symbols"
