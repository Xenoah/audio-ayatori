#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$RenderEndpoint,

    [Parameter(Mandatory)]
    [string]$CaptureEndpoint,

    [ValidateRange(4800, 2880000)]
    [int]$Frames = 96000,

    [ValidateRange(0, 0.1)]
    [double]$Tolerance = 0,

    [switch]$SkipBuild
)

. (Join-Path $PSScriptRoot 'Common.ps1')

$arguments = @(
    'loopback',
    '--render', $RenderEndpoint,
    '--capture', $CaptureEndpoint,
    '--frames', $Frames.ToString([Globalization.CultureInfo]::InvariantCulture),
    '--tolerance', $Tolerance.ToString([Globalization.CultureInfo]::InvariantCulture)
)
Invoke-AudioProbe -Arguments $arguments -SkipBuild:$SkipBuild
