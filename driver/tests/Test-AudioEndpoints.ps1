#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$RenderPattern = 'Audio Ayatori Input',

    [string]$CapturePattern = 'Audio Ayatori Output',

    [ValidateRange(0, 8)]
    [int]$MinimumPairs = 1,

    [ValidateRange(1, 60)]
    [int]$WaitSeconds = 15,

    [switch]$SkipBuild
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-WindowsHost
$deadline = [DateTime]::UtcNow.AddSeconds($WaitSeconds)
do {
    $endpoints = @(Invoke-AudioProbe -Arguments @('list') -SkipBuild:$SkipBuild)
    $render = @($endpoints | Where-Object {
        [string]$_.flow -eq 'render' -and [string]$_.name -like "*$RenderPattern*"
    })
    $capture = @($endpoints | Where-Object {
        [string]$_.flow -eq 'capture' -and [string]$_.name -like "*$CapturePattern*"
    })
    if ($render.Count -ge $MinimumPairs -and $capture.Count -ge $MinimumPairs) {
        break
    }
    Start-Sleep -Milliseconds 500
    $SkipBuild = $true
} while ([DateTime]::UtcNow -lt $deadline)

if ($render.Count -lt $MinimumPairs -or $capture.Count -lt $MinimumPairs) {
    throw "Expected at least $MinimumPairs active Audio Ayatori render/capture pair(s), found render=$($render.Count), capture=$($capture.Count). Check Device Manager and Windows Sound settings."
}

[pscustomobject]@{
    RenderEndpoints = $render
    CaptureEndpoints = $capture
    RenderCount = $render.Count
    CaptureCount = $capture.Count
}
