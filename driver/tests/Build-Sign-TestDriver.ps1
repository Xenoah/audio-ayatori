#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Solution = (Join-Path (Join-Path $PSScriptRoot '..\Acx\AudioAyatori') 'AudioAyatori.Driver.sln'),

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [ValidateSet('x64', 'ARM64')]
    [string]$Platform = 'x64',

    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9A-Fa-f]{40}$')]
    [string]$CertificateThumbprint,

    [string]$PackageDirectory = (Join-Path (Join-Path $PSScriptRoot '..\..') "artifacts\driver-test\$Platform\$Configuration"),

    [string]$MSBuildPath,

    [string]$Inf2CatPath,

    [string]$SignToolPath,

    [switch]$SkipBuild
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-WindowsHost
if (-not (Test-Path -LiteralPath $Solution -PathType Leaf)) {
    throw "Driver solution was not found: $Solution"
}

$resolvedSolution = (Resolve-Path -LiteralPath $Solution).Path
$solutionDirectory = Split-Path -Parent $resolvedSolution
if (-not $SkipBuild) {
    $msbuild = Resolve-MSBuild -ExplicitPath $MSBuildPath
    Invoke-CheckedNative -FilePath $msbuild -ArgumentList @(
        $resolvedSolution,
        '/m',
        '/restore',
        '/t:Build',
        "/p:Configuration=$Configuration",
        "/p:Platform=$Platform",
        '/p:SignMode=Off',
        '/verbosity:minimal',
        '/nologo'
    ) -FailureMessage 'The ACX driver build failed. Verify that Visual Studio C++, SDK, WDK, KMDF, and ACX 1.1 are installed.'
}

$sourceInfDirectory = $solutionDirectory.TrimEnd('\')
$infCandidates = @(
    Get-ChildItem -LiteralPath $solutionDirectory -Filter '*.inf' -File -Recurse |
        Where-Object {
            $_.DirectoryName.TrimEnd('\') -ne $sourceInfDirectory -and
            -not (Get-Content -LiteralPath $_.FullName -Raw).Contains('$ARCH$') -and
            -not (Get-Content -LiteralPath $_.FullName -Raw).Contains('$KMDFVERSION$')
        } |
        Sort-Object LastWriteTimeUtc -Descending
)
$sysCandidates = @(
    Get-ChildItem -LiteralPath $solutionDirectory -Filter '*.sys' -File -Recurse |
        Sort-Object LastWriteTimeUtc -Descending
)
if ($infCandidates.Count -eq 0 -or $sysCandidates.Count -eq 0) {
    throw "No WDK-stamped INF/SYS output was found below '$solutionDirectory'. Build the driver once and inspect the WDK output paths."
}

$inf = $infCandidates[0]
$matchingSys = @($sysCandidates | Where-Object BaseName -eq $inf.BaseName)
$sys = if ($matchingSys.Count -gt 0) { $matchingSys[0] } else { $sysCandidates[0] }

$fullPackagePath = [IO.Path]::GetFullPath($PackageDirectory)
$repositoryRoot = [IO.Path]::GetFullPath((Get-RepositoryRoot)).TrimEnd('\') + '\'
if (-not $fullPackagePath.StartsWith($repositoryRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "PackageDirectory must be inside the repository so cleanup cannot target an unrelated path: $fullPackagePath"
}
if ([IO.Path]::GetPathRoot($fullPackagePath).TrimEnd('\') -eq $fullPackagePath.TrimEnd('\')) {
    throw "Refusing to use a drive root as PackageDirectory: $fullPackagePath"
}

if (Test-Path -LiteralPath $fullPackagePath) {
    Remove-Item -LiteralPath $fullPackagePath -Recurse -Force
}
New-Item -ItemType Directory -Path $fullPackagePath -Force | Out-Null
Copy-Item -LiteralPath $inf.FullName -Destination (Join-Path $fullPackagePath $inf.Name)
Copy-Item -LiteralPath $sys.FullName -Destination (Join-Path $fullPackagePath $sys.Name)

$pdb = [IO.Path]::ChangeExtension($sys.FullName, '.pdb')
if (Test-Path -LiteralPath $pdb -PathType Leaf) {
    Copy-Item -LiteralPath $pdb -Destination (Join-Path $fullPackagePath (Split-Path $pdb -Leaf))
}

$osIdentifiers = if ($Platform -eq 'ARM64') { @('10_ARM64') } else { @('10_X64') }
& (Join-Path $PSScriptRoot 'Sign-TestDriverPackage.ps1') `
    -PackageDirectory $fullPackagePath `
    -CertificateThumbprint $CertificateThumbprint `
    -OsIdentifiers $osIdentifiers `
    -Inf2CatPath $Inf2CatPath `
    -SignToolPath $SignToolPath
