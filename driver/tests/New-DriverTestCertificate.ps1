#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Subject = 'CN=Audio Ayatori Driver Test',

    [ValidateRange(1, 10)]
    [int]$YearsValid = 2,

    [string]$OutputDirectory = (Join-Path (Join-Path $PSScriptRoot '..\..') 'artifacts\driver-test-certificate'),

    [switch]$Trust
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
Write-Warning 'This creates a TEST-ONLY code-signing certificate. Never use it for a public release or on a production workstation.'

$certificate = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject $Subject `
    -CertStoreLocation 'Cert:\LocalMachine\My' `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -HashAlgorithm SHA256 `
    -KeyExportPolicy NonExportable `
    -NotAfter ([DateTimeOffset]::Now.AddYears($YearsValid).DateTime)

if ($null -eq $certificate -or -not $certificate.HasPrivateKey) {
    throw 'Windows did not create a usable code-signing certificate with a private key.'
}

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$resolvedOutput = (Resolve-Path -LiteralPath $OutputDirectory).Path
$cerPath = Join-Path $resolvedOutput 'AudioAyatori.Driver.Test.cer'
Export-Certificate -Cert $certificate -FilePath $cerPath -Force | Out-Null

if ($Trust) {
    & (Join-Path $PSScriptRoot 'Install-DriverTestCertificate.ps1') -CertificatePath $cerPath
}

[pscustomobject]@{
    Subject = $certificate.Subject
    Thumbprint = $certificate.Thumbprint
    CertificatePath = $cerPath
    PrivateKeyStore = 'Cert:\LocalMachine\My'
    Trusted = [bool]$Trust
    NotAfter = $certificate.NotAfter
}
