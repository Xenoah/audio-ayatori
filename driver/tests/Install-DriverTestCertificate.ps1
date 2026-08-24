#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$CertificatePath
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
if (-not (Test-Path -LiteralPath $CertificatePath -PathType Leaf)) {
    throw "Certificate file was not found: $CertificatePath"
}

$resolvedCertificate = (Resolve-Path -LiteralPath $CertificatePath).Path
$certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($resolvedCertificate)
Write-Warning "Trusting TEST certificate '$($certificate.Subject)' in LocalMachine Root and TrustedPublisher. Use only on an isolated driver-test PC."

foreach ($storeName in @('Root', 'TrustedPublisher')) {
    $store = [Security.Cryptography.X509Certificates.X509Store]::new(
        $storeName,
        [Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    try {
        $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        $existing = @($store.Certificates.Find(
            [Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint,
            $certificate.Thumbprint,
            $false))
        if ($existing.Count -eq 0) {
            $store.Add($certificate)
        }
    }
    finally {
        $store.Close()
    }
}

[pscustomobject]@{
    Subject = $certificate.Subject
    Thumbprint = $certificate.Thumbprint
    Stores = @('Cert:\LocalMachine\Root', 'Cert:\LocalMachine\TrustedPublisher')
}
