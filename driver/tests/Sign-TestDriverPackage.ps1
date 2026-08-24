#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageDirectory,

    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9A-Fa-f]{40}$')]
    [string]$CertificateThumbprint,

    [string[]]$OsIdentifiers = @('10_X64'),

    [string]$Inf2CatPath,

    [string]$SignToolPath,

    [uri]$TimestampUrl
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-WindowsHost
if (-not (Test-Path -LiteralPath $PackageDirectory -PathType Container)) {
    throw "Driver package directory was not found: $PackageDirectory"
}

$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$infFiles = @(Get-ChildItem -LiteralPath $package -Filter '*.inf' -File)
$sysFiles = @(Get-ChildItem -LiteralPath $package -Filter '*.sys' -File)
if ($infFiles.Count -ne 1) {
    throw "The package must contain exactly one INF at its root; found $($infFiles.Count) in '$package'."
}
if ($sysFiles.Count -eq 0) {
    throw "The package contains no SYS binary: $package"
}

$infText = Get-Content -LiteralPath $infFiles[0].FullName -Raw
foreach ($unresolvedToken in @('$ARCH$', '$KMDFVERSION$')) {
    if ($infText.Contains($unresolvedToken)) {
        throw "INF is not WDK-stamped; unresolved token '$unresolvedToken' remains in '$($infFiles[0].FullName)'."
    }
}

$thumbprint = $CertificateThumbprint.ToUpperInvariant()
$certificatePath = "Cert:\LocalMachine\My\$thumbprint"
if (-not (Test-Path -LiteralPath $certificatePath)) {
    throw "Signing certificate $thumbprint is not in Cert:\LocalMachine\My. Run New-DriverTestCertificate.ps1 on this test PC."
}
$certificate = Get-Item -LiteralPath $certificatePath
if (-not $certificate.HasPrivateKey) {
    throw "Certificate $thumbprint has no private key."
}

$inf2cat = Resolve-NativeTool -Name 'Inf2Cat.exe' -ExplicitPath $Inf2CatPath -WdkTool
$signtool = Resolve-NativeTool -Name 'SignTool.exe' -ExplicitPath $SignToolPath -WdkTool
$signArguments = @('sign', '/v', '/fd', 'SHA256', '/sm', '/sha1', $thumbprint)
if ($null -ne $TimestampUrl) {
    $signArguments += @('/tr', $TimestampUrl.AbsoluteUri, '/td', 'SHA256')
}

# Embedded signatures must be applied before Inf2Cat hashes the binaries.
foreach ($sys in $sysFiles) {
    Invoke-CheckedNative -FilePath $signtool -ArgumentList ($signArguments + $sys.FullName) `
        -FailureMessage "SignTool could not sign '$($sys.Name)'."
}

$catalogNameMatch = [regex]::Match($infText, '(?im)^\s*CatalogFile(?:\.[^=]+)?\s*=\s*(?<name>[^;\r\n]+)')
if (-not $catalogNameMatch.Success) {
    throw "INF '$($infFiles[0].Name)' has no CatalogFile directive."
}
$catalogName = $catalogNameMatch.Groups['name'].Value.Trim()
$catalogPath = Join-Path $package $catalogName
if (Test-Path -LiteralPath $catalogPath -PathType Leaf) {
    Remove-Item -LiteralPath $catalogPath -Force
}

$osArgument = '/os:' + ($OsIdentifiers -join ',')
Invoke-CheckedNative -FilePath $inf2cat -ArgumentList @('/driver:' + $package, $osArgument, '/uselocaltime', '/verbose') `
    -FailureMessage 'Inf2Cat rejected the driver package.'

if (-not (Test-Path -LiteralPath $catalogPath -PathType Leaf)) {
    throw "Inf2Cat succeeded but did not create expected catalog '$catalogPath'."
}

Invoke-CheckedNative -FilePath $signtool -ArgumentList ($signArguments + $catalogPath) `
    -FailureMessage "SignTool could not sign '$catalogName'."
Invoke-CheckedNative -FilePath $signtool -ArgumentList @('verify', '/v', '/kp', $catalogPath) `
    -FailureMessage "Kernel-policy signature verification failed for '$catalogName'."

[pscustomobject]@{
    PackageDirectory = $package
    InfPath = $infFiles[0].FullName
    CatalogPath = $catalogPath
    DriverBinaries = @($sysFiles.FullName)
    CertificateThumbprint = $thumbprint
    OsIdentifiers = $OsIdentifiers
}
