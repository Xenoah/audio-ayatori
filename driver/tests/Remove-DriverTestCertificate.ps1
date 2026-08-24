#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9A-Fa-f]{40}$')]
    [string]$Thumbprint,

    [switch]$RemovePrivateKeyCertificate
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
$normalized = $Thumbprint.ToUpperInvariant()
$stores = @('Root', 'TrustedPublisher')
if ($RemovePrivateKeyCertificate) {
    $stores += 'My'
}

foreach ($storeName in $stores) {
    $path = "Cert:\LocalMachine\$storeName\$normalized"
    if (Test-Path -LiteralPath $path) {
        if ($PSCmdlet.ShouldProcess($path, 'Remove Audio Ayatori test certificate')) {
            Remove-Item -LiteralPath $path -Force
        }
    }
}
