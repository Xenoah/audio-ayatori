#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateRange(1, 1000)]
    [int]$Iterations = 100,

    [string]$PipeName = 'AudioAyatori.PortControl.v1',

    [ValidateRange(1, 30)]
    [int]$StateTimeoutSeconds = 10,

    [switch]$SkipAudioEndpointCheck,

    [switch]$SkipBuild
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-WindowsHost
$createdIds = [Collections.Generic.List[Guid]]::new()
$prefix = "E2E-$PID-$([DateTime]::UtcNow.ToString('HHmmss'))-"
$probeBuilt = [bool]$SkipBuild

function Get-ProbeEndpoints {
    $endpoints = @(Invoke-AudioProbe -Arguments @('list') -SkipBuild:$script:probeBuilt)
    $script:probeBuilt = $true
    return $endpoints
}

function Get-Ports {
    $response = Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
        requestId = [Guid]::NewGuid().ToString('D')
        operation = 'list'
    })
    Assert-PortControlSucceeded -Response $response -Operation 'LIST'
    if ($null -eq $response.PSObject.Properties['ports'] -or $null -eq $response.ports) {
        return @()
    }
    return @($response.ports)
}

function Wait-Port {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][bool]$Present
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $ports = @(Get-Ports)
        $matching = @($ports | Where-Object { [string]$_.name -eq $Name })
        if (($Present -and $matching.Count -eq 1 -and [int]$matching[0].state -eq 2) -or
            (-not $Present -and $matching.Count -eq 0)) {
            return $matching
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)

    $state = if ($Present) { 'appear' } else { 'disappear' }
    throw "Port '$Name' did not $state in LIST within $StateTimeoutSeconds seconds."
}

function Wait-NewEndpointPair {
    param(
        [Parameter(Mandatory)][string[]]$BaselineRenderIds,
        [Parameter(Mandatory)][string[]]$BaselineCaptureIds
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $endpoints = @(Get-ProbeEndpoints)
        $render = @($endpoints | Where-Object {
            [string]$_.flow -eq 'render' -and
            [string]$_.name -like '*Audio Ayatori Input*' -and
            [string]$_.id -notin $BaselineRenderIds
        })
        $capture = @($endpoints | Where-Object {
            [string]$_.flow -eq 'capture' -and
            [string]$_.name -like '*Audio Ayatori Output*' -and
            [string]$_.id -notin $BaselineCaptureIds
        })
        if ($render.Count -eq 1 -and $capture.Count -eq 1) {
            return [pscustomobject]@{ Render = $render[0]; Capture = $capture[0] }
        }
        if ($render.Count -gt 1 -or $capture.Count -gt 1) {
            throw 'Lifecycle E2E observed more than one new endpoint pair.'
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)

    throw 'Lifecycle E2E did not observe a new active render/capture pair.'
}

function Wait-EndpointsAbsent {
    param(
        [Parameter(Mandatory)][string]$RenderId,
        [Parameter(Mandatory)][string]$CaptureId
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $ids = @(Get-ProbeEndpoints | ForEach-Object { [string]$_.id })
        if ($RenderId -notin $ids -and $CaptureId -notin $ids) {
            return
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)

    throw 'Lifecycle E2E observed a ghost endpoint after REMOVE.'
}

$initialPorts = @(Get-Ports)
if ($initialPorts.Count -ge 8) {
    throw 'Lifecycle E2E requires one free cable slot; all 8 slots are in use.'
}
$baselineEndpoints = @()
$baselineRenderIds = @()
$baselineCaptureIds = @()
if (-not $SkipAudioEndpointCheck) {
    $baselineEndpoints = @(Get-ProbeEndpoints)
    $baselineRenderIds = @($baselineEndpoints | Where-Object {
        [string]$_.flow -eq 'render'
    } | ForEach-Object { [string]$_.id })
    $baselineCaptureIds = @($baselineEndpoints | Where-Object {
        [string]$_.flow -eq 'capture'
    } | ForEach-Object { [string]$_.id })
}
try {
    for ($iteration = 1; $iteration -le $Iterations; $iteration++) {
        $name = "$prefix$iteration"
        $createResponse = Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
            requestId = [Guid]::NewGuid().ToString('D')
            operation = 'create'
            name = $name
            sampleRate = 48000
            channels = 2
        })
        Assert-PortControlSucceeded -Response $createResponse -Operation "CREATE iteration $iteration"

        $created = @($createResponse.ports)
        if ($created.Count -ne 1) {
            throw "CREATE iteration $iteration did not return one cable descriptor."
        }
        $id = [Guid]::Parse([string]$created[0].portId)
        $createdIds.Add($id)

        $matching = @(Wait-Port -Name $name -Present $true)
        if ([string]$matching[0].portId -ne $id.ToString('D')) {
            throw "CREATE and LIST returned different IDs for '$name'."
        }
        if ([int]$matching[0].sampleRate -ne 48000 -or [int]$matching[0].channels -ne 2) {
            throw "LIST returned the wrong fixed format for '$name'."
        }
        $pair = $null
        if (-not $SkipAudioEndpointCheck) {
            $pair = Wait-NewEndpointPair `
                -BaselineRenderIds $baselineRenderIds `
                -BaselineCaptureIds $baselineCaptureIds
        }

        $removeResponse = Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
            requestId = [Guid]::NewGuid().ToString('D')
            operation = 'remove'
            portId = $id.ToString('D')
        })
        Assert-PortControlSucceeded -Response $removeResponse -Operation "REMOVE iteration $iteration"
        [void](Wait-Port -Name $name -Present $false)
        if ($null -ne $pair) {
            Wait-EndpointsAbsent `
                -RenderId ([string]$pair.Render.id) `
                -CaptureId ([string]$pair.Capture.id)
        }
        [void]$createdIds.Remove($id)
    }
}
finally {
    foreach ($id in @($createdIds)) {
        try {
            $cleanup = Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
                requestId = [Guid]::NewGuid().ToString('D')
                operation = 'remove'
                portId = $id.ToString('D')
            })
            if ($null -ne $cleanup.PSObject.Properties['ok'] -and [bool]$cleanup.ok) {
                [void]$createdIds.Remove($id)
            }
        }
        catch {
            Write-Warning "Cleanup could not remove E2E port ${id}: $($_.Exception.Message)"
        }
    }
}

$finalPorts = @(Get-Ports)
$initialIds = @($initialPorts | ForEach-Object { [string]$_.portId } | Sort-Object)
$finalIds = @($finalPorts | ForEach-Object { [string]$_.portId } | Sort-Object)
if (($initialIds -join '|') -ne ($finalIds -join '|')) {
    throw "Port set differs after stress test. Before='$($initialIds -join ',')'; after='$($finalIds -join ',')'."
}
if (-not $SkipAudioEndpointCheck) {
    $initialEndpointIds = @($baselineEndpoints | ForEach-Object {
        [string]$_.id
    } | Sort-Object)
    $finalEndpointIds = @(Get-ProbeEndpoints | ForEach-Object {
        [string]$_.id
    } | Sort-Object)
    if (($initialEndpointIds -join '|') -ne ($finalEndpointIds -join '|')) {
        throw 'Endpoint set differs after lifecycle stress test.'
    }
}

[pscustomobject]@{
    Ok = $true
    Iterations = $Iterations
    InitialPortCount = $initialPorts.Count
    FinalPortCount = $finalPorts.Count
    LeakedTestPorts = $createdIds.Count
    AudioEndpointCheck = -not [bool]$SkipAudioEndpointCheck
}
