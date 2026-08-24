#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('create', 'list', 'remove')]
    [string]$Operation,

    [string]$Name,

    [Guid]$PortId,

    [string]$PipeName = 'AudioAyatori.PortControl.v1',

    [ValidateRange(100, 60000)]
    [int]$TimeoutMilliseconds = 5000
)

. (Join-Path $PSScriptRoot 'Common.ps1')

$requestId = [Guid]::NewGuid().ToString('D')
$request = switch ($Operation) {
    'create' {
        if ([string]::IsNullOrWhiteSpace($Name)) {
            throw '-Name is required for create.'
        }
        if ($Name.Length -gt 64) {
            throw '-Name may not exceed 64 characters.'
        }
        [pscustomobject]@{
            requestId = $requestId
            operation = 'create'
            name = $Name
            sampleRate = 48000
            channels = 2
        }
    }
    'remove' {
        if ($PortId -eq [Guid]::Empty) {
            throw '-PortId is required for remove.'
        }
        [pscustomobject]@{
            requestId = $requestId
            operation = 'remove'
            portId = $PortId.ToString('D')
        }
    }
    'list' {
        [pscustomobject]@{
            requestId = $requestId
            operation = 'list'
        }
    }
}

Invoke-PortControlRequest -Request $request -PipeName $PipeName -TimeoutMilliseconds $TimeoutMilliseconds
