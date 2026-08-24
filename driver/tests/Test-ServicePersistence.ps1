#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PipeName = 'AudioAyatori.PortControl.v1',

    [ValidateRange(5, 60)]
    [int]$StateTimeoutSeconds = 30,

    [switch]$SkipBuild
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
$serviceName = 'Audio Ayatori Control Service'
$testName = "Persistence-E2E-$PID-$([DateTime]::UtcNow.ToString('HHmmss'))"
$createdPortId = [Guid]::Empty
$probeBuilt = [bool]$SkipBuild

function Get-ProbeEndpoints {
    $endpoints = @(Invoke-AudioProbe -Arguments @('list') -SkipBuild:$script:probeBuilt)
    $script:probeBuilt = $true
    return $endpoints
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
            throw 'Concurrent endpoint changes made the persistence E2E ambiguous.'
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)

    throw 'Windows did not publish the persisted render/capture endpoint pair.'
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
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)

    throw 'Removed persistence cable still has an active Windows endpoint.'
}

function Get-ServicePorts {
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

function Wait-ServicePort {
    param(
        [Parameter(Mandatory)][Guid]$Id,
        [Parameter(Mandatory)][bool]$Present
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        try {
            $matching = @(Get-ServicePorts | Where-Object {
                [string]$_.portId -eq $Id.ToString('D')
            })
            if (($Present -and $matching.Count -eq 1) -or
                (-not $Present -and $matching.Count -eq 0)) {
                return $matching
            }
        }
        catch {
            if ([DateTime]::UtcNow -ge $deadline) {
                throw
            }
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)

    $verb = if ($Present) { 'restore' } else { 'remove' }
    throw "Service did not $verb cable $Id within $StateTimeoutSeconds seconds."
}

function Wait-DriverPortAbsent {
    param([Parameter(Mandatory)][Guid]$Id)

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $matching = @(Invoke-AudioProbe -Arguments @('driver-list') -SkipBuild | Where-Object {
            [string]$_.portId -eq $Id.ToString('D')
        })
        if ($matching.Count -eq 0) {
            return
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Driver still listed cable $Id after direct REMOVE."
}

function Assert-DesiredState {
    param(
        [Parameter(Mandatory)][Guid]$Id,
        [Parameter(Mandatory)][bool]$Present
    )

    $programData = [Environment]::GetFolderPath(
        [Environment+SpecialFolder]::CommonApplicationData)
    $configurationPath = Join-Path $programData 'AudioAyatori\virtual-cables.json'
    if (-not (Test-Path -LiteralPath $configurationPath -PathType Leaf)) {
        if (-not $Present) {
            return
        }
        throw "Desired-state file is missing: $configurationPath"
    }

    $configuration = Get-Content -LiteralPath $configurationPath -Raw | ConvertFrom-Json
    if ([int]$configuration.schemaVersion -ne 1) {
        throw 'Desired-state file has the wrong schemaVersion.'
    }
    $matching = @($configuration.cables | Where-Object {
        [string]$_.portId -eq $Id.ToString('D')
    })
    if (($Present -and $matching.Count -ne 1) -or
        (-not $Present -and $matching.Count -ne 0)) {
        throw "Desired-state presence for $Id does not match expected=$Present."
    }
}

function Send-Remove {
    param([Parameter(Mandatory)][Guid]$Id)

    $response = Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
        requestId = [Guid]::NewGuid().ToString('D')
        operation = 'remove'
        portId = $Id.ToString('D')
    })
    Assert-PortControlSucceeded -Response $response -Operation 'REMOVE persistence cable'
}

$windowsService = Get-Service -Name $serviceName -ErrorAction Stop
if ($windowsService.Status -ne 'Running') {
    throw "Windows service '$serviceName' must be running before the persistence test."
}
$baselinePorts = @(Get-ServicePorts)
if ($baselinePorts.Count -ge 8) {
    throw 'Persistence E2E requires one free cable slot; all 8 slots are in use.'
}
$baselineEndpoints = @(Get-ProbeEndpoints)
$baselineRenderIds = @($baselineEndpoints | Where-Object {
    [string]$_.flow -eq 'render'
} | ForEach-Object { [string]$_.id })
$baselineCaptureIds = @($baselineEndpoints | Where-Object {
    [string]$_.flow -eq 'capture'
} | ForEach-Object { [string]$_.id })
$restored = $null
$createdPair = $null
$restoredPair = $null

try {
    $create = Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
        requestId = [Guid]::NewGuid().ToString('D')
        operation = 'create'
        name = $testName
        sampleRate = 48000
        channels = 2
    })
    Assert-PortControlSucceeded -Response $create -Operation 'CREATE persistence cable'
    $created = @($create.ports)
    if ($created.Count -ne 1) {
        throw 'CREATE persistence cable did not return one descriptor.'
    }
    $createdPortId = [Guid]::Parse([string]$created[0].portId)
    [void](Wait-ServicePort -Id $createdPortId -Present $true)
    Assert-DesiredState -Id $createdPortId -Present $true
    $createdPair = Wait-NewEndpointPair `
        -BaselineRenderIds $baselineRenderIds `
        -BaselineCaptureIds $baselineCaptureIds

    Stop-Service -Name $serviceName
    (Get-Service -Name $serviceName).WaitForStatus(
        'Stopped',
        [TimeSpan]::FromSeconds($StateTimeoutSeconds))

    [void](Invoke-AudioProbe -Arguments @(
        'driver-remove', '--port-id', $createdPortId.ToString('D')
    ) -SkipBuild)
    Wait-DriverPortAbsent -Id $createdPortId
    Wait-EndpointsAbsent `
        -RenderId ([string]$createdPair.Render.id) `
        -CaptureId ([string]$createdPair.Capture.id)
    Assert-DesiredState -Id $createdPortId -Present $true

    Start-Service -Name $serviceName
    (Get-Service -Name $serviceName).WaitForStatus(
        'Running',
        [TimeSpan]::FromSeconds($StateTimeoutSeconds))
    $restored = @(Wait-ServicePort -Id $createdPortId -Present $true)
    if ([string]$restored[0].name -ne $testName) {
        throw 'The restored cable kept its ID but not its persisted name.'
    }
    Assert-DesiredState -Id $createdPortId -Present $true
    $restoredPair = Wait-NewEndpointPair `
        -BaselineRenderIds $baselineRenderIds `
        -BaselineCaptureIds $baselineCaptureIds

    Send-Remove -Id $createdPortId
    [void](Wait-ServicePort -Id $createdPortId -Present $false)
    Wait-EndpointsAbsent `
        -RenderId ([string]$restoredPair.Render.id) `
        -CaptureId ([string]$restoredPair.Capture.id)
    Assert-DesiredState -Id $createdPortId -Present $false
    $createdPortId = [Guid]::Empty
}
finally {
    $currentService = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($null -ne $currentService -and $currentService.Status -ne 'Running') {
        try {
            Start-Service -Name $serviceName
            (Get-Service -Name $serviceName).WaitForStatus(
                'Running',
                [TimeSpan]::FromSeconds($StateTimeoutSeconds))
        }
        catch {
            Write-Warning "Could not restart '$serviceName' during cleanup: $($_.Exception.Message)"
        }
    }
    if ($createdPortId -ne [Guid]::Empty) {
        try {
            $matching = @(Wait-ServicePort -Id $createdPortId -Present $true)
            if ($matching.Count -ne 0) {
                Send-Remove -Id $createdPortId
                [void](Wait-ServicePort -Id $createdPortId -Present $false)
                $createdPortId = [Guid]::Empty
            }
        }
        catch {
            Write-Warning "Could not remove persistence test cable ${createdPortId}: $($_.Exception.Message)"
        }
    }
}

$finalPorts = @(Get-ServicePorts)
$baselineIds = @($baselinePorts | ForEach-Object { [string]$_.portId } | Sort-Object)
$finalIds = @($finalPorts | ForEach-Object { [string]$_.portId } | Sort-Object)
if (($baselineIds -join '|') -ne ($finalIds -join '|')) {
    throw 'Persistence test left the service port set different from its baseline.'
}
$finalEndpointIds = @(Get-ProbeEndpoints | ForEach-Object { [string]$_.id } | Sort-Object)
$baselineEndpointIds = @($baselineEndpoints | ForEach-Object { [string]$_.id } | Sort-Object)
if (($baselineEndpointIds -join '|') -ne ($finalEndpointIds -join '|')) {
    throw 'Persistence test left the Windows endpoint set different from its baseline.'
}

[pscustomobject]@{
    Ok = $true
    RestoredPortId = [string]$restored[0].portId
    RestoredName = [string]$restored[0].name
    BaselinePortCount = $baselinePorts.Count
    FinalPortCount = $finalPorts.Count
}
