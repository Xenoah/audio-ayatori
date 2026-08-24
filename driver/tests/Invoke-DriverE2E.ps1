#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PipeName = 'AudioAyatori.PortControl.v1',

    [ValidateRange(1, 1000)]
    [int]$StressIterations = 100,

    [ValidateRange(4800, 2880000)]
    [int]$Frames = 96000,

    [ValidateRange(0, 0.1)]
    [double]$Tolerance = 0,

    [ValidateRange(1, 60)]
    [int]$StateTimeoutSeconds = 15,

    [ValidateRange(2, 60)]
    [int]$BusyHoldSeconds = 5,

    [switch]$SkipBusyRemovalCheck,

    [switch]$SkipServiceSecurityCheck,

    [switch]$SkipPersistenceCheck
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
$testName = "E2E-Cable-$PID-$([DateTime]::UtcNow.ToString('HHmmss'))"
$createdPortId = [Guid]::Empty
$holdJob = $null
$readyFile = Join-Path ([IO.Path]::GetTempPath()) "AudioAyatori-E2E-$PID.ready"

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

function Wait-TestPort {
    param([Parameter(Mandatory)][bool]$Present)

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $matching = @(Get-Ports | Where-Object { [string]$_.name -eq $testName })
        if (($Present -and $matching.Count -eq 1) -or (-not $Present -and $matching.Count -eq 0)) {
            return $matching
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)

    $verb = if ($Present) { 'appear' } else { 'disappear' }
    throw "Test port '$testName' did not $verb in LIST within $StateTimeoutSeconds seconds."
}

function Get-ProbeEndpoints {
    return @(Invoke-AudioProbe -Arguments @('list') -SkipBuild)
}

function Wait-NewEndpointPair {
    param(
        [Parameter(Mandatory)][string[]]$BaselineRenderIds,
        [Parameter(Mandatory)][string[]]$BaselineCaptureIds
    )

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $all = @(Get-ProbeEndpoints)
        $render = @($all | Where-Object {
            [string]$_.flow -eq 'render' -and
            [string]$_.name -like '*Audio Ayatori Input*' -and
            [string]$_.id -notin $BaselineRenderIds
        })
        $capture = @($all | Where-Object {
            [string]$_.flow -eq 'capture' -and
            [string]$_.name -like '*Audio Ayatori Output*' -and
            [string]$_.id -notin $BaselineCaptureIds
        })
        if ($render.Count -eq 1 -and $capture.Count -eq 1) {
            return [pscustomobject]@{ Render = $render[0]; Capture = $capture[0] }
        }
        if ($render.Count -gt 1 -or $capture.Count -gt 1) {
            throw "More than one new Audio Ayatori endpoint matched. Render=$($render.Count), capture=$($capture.Count); stop concurrent cable changes and retry."
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Windows did not publish one new Audio Ayatori render/capture pair within $StateTimeoutSeconds seconds."
}

function Wait-EndpointsRemoved {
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

    throw 'Removed cable still has one or more active Windows audio endpoints.'
}

function Wait-EndpointSet {
    param([Parameter(Mandatory)][string[]]$ExpectedIds)

    $expected = @($ExpectedIds | Sort-Object)
    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $actual = @(Get-ProbeEndpoints | ForEach-Object {
            [string]$_.id
        } | Sort-Object)
        if (($expected -join '|') -eq ($actual -join '|')) {
            return $actual
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)

    throw 'Windows endpoint set did not return to its E2E baseline.'
}

function Send-Remove {
    param([Parameter(Mandatory)][Guid]$Id)

    return Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
        requestId = [Guid]::NewGuid().ToString('D')
        operation = 'remove'
        portId = $Id.ToString('D')
    })
}

function Wait-ActiveCableStreams {
    param([Parameter(Mandatory)][Guid]$Id)

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $matching = @(Get-Ports | Where-Object {
            [string]$_.portId -eq $Id.ToString('D')
        })
        if ($matching.Count -eq 1 -and
            [int]$matching[0].state -eq 2 -and
            [int]$matching[0].activeRenderStreams -eq 1 -and
            [int]$matching[0].activeCaptureStreams -eq 1) {
            return $matching[0]
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)

    throw 'LIST did not report one active render and capture stream before REMOVE.'
}

function Remove-WhenIdle {
    param([Parameter(Mandatory)][Guid]$Id)

    $deadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
    do {
        $response = Send-Remove -Id $Id
        $okProperty = $response.PSObject.Properties['ok']
        if ($null -ne $okProperty -and [bool]$okProperty.Value) {
            return $response
        }
        $errorProperty = $response.PSObject.Properties['errorCode']
        $messageProperty = $response.PSObject.Properties['message']
        $description = @(
            if ($null -ne $errorProperty) { [string]$errorProperty.Value }
            if ($null -ne $messageProperty) { [string]$messageProperty.Value }
        ) -join ' '
        if ($description -notmatch '(?i)busy') {
            Assert-PortControlSucceeded -Response $response -Operation 'REMOVE after stream close'
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Port remained busy for more than $StateTimeoutSeconds seconds after the E2E streams closed."
}

$baselinePorts = @(Get-Ports)
if ($baselinePorts.Count -ge 8) {
    throw 'Full E2E requires one free cable slot; all 8 slots are in use.'
}
# First call builds the probe; later polling uses --no-build.
$baselineEndpoints = @(Invoke-AudioProbe -Arguments @('list'))
$baselineRenderIds = @($baselineEndpoints | Where-Object { [string]$_.flow -eq 'render' } | ForEach-Object { [string]$_.id })
$baselineCaptureIds = @($baselineEndpoints | Where-Object { [string]$_.flow -eq 'capture' } | ForEach-Object { [string]$_.id })
$loopbackResult = $null
$busyResult = 'Skipped'
$securityResult = 'Skipped'
$persistenceResult = 'Skipped'
$pair = $null

if (-not $SkipServiceSecurityCheck) {
    $securityResult = & (Join-Path $PSScriptRoot 'Test-ServiceSecurity.ps1') `
        -PipeName $PipeName `
        -SkipBuild
}

try {
    $create = Invoke-PortControlRequest -PipeName $PipeName -Request ([pscustomobject]@{
        requestId = [Guid]::NewGuid().ToString('D')
        operation = 'create'
        name = $testName
        sampleRate = 48000
        channels = 2
    })
    Assert-PortControlSucceeded -Response $create -Operation 'CREATE for audio E2E'
    $createdDescriptors = @($create.ports)
    if ($createdDescriptors.Count -ne 1) {
        throw 'CREATE for audio E2E did not return one cable descriptor.'
    }
    $createdPortId = [Guid]::Parse([string]$createdDescriptors[0].portId)
    $listed = @(Wait-TestPort -Present $true)
    if ([string]$listed[0].portId -ne $createdPortId.ToString('D')) {
        throw 'CREATE and LIST returned different cable IDs.'
    }
    $pair = Wait-NewEndpointPair -BaselineRenderIds $baselineRenderIds -BaselineCaptureIds $baselineCaptureIds

    $loopbackResult = & (Join-Path $PSScriptRoot 'Test-AudioLoopback.ps1') `
        -RenderEndpoint ([string]$pair.Render.id) `
        -CaptureEndpoint ([string]$pair.Capture.id) `
        -Frames $Frames `
        -Tolerance $Tolerance `
        -SkipBuild

    if (-not $SkipBusyRemovalCheck) {
        if (Test-Path -LiteralPath $readyFile) {
            Remove-Item -LiteralPath $readyFile -Force
        }
        $dotnet = Resolve-NativeTool -Name 'dotnet.exe'
        $probeProject = Join-Path $PSScriptRoot 'AudioAyatori.Driver.E2E\AudioAyatori.Driver.E2E.csproj'
        $holdJob = Start-Job -ArgumentList @(
            $dotnet,
            $probeProject,
            [string]$pair.Render.id,
            [string]$pair.Capture.id,
            $readyFile,
            $BusyHoldSeconds
        ) -ScriptBlock {
            param($DotNetPath, $ProjectPath, $RenderId, $CaptureId, $ReadyPath, $Seconds)
            $arguments = @(
                'run', '--project', $ProjectPath,
                '--configuration', 'Release',
                '--no-build', '--no-restore', '--',
                'hold', '--render', $RenderId,
                '--capture', $CaptureId,
                '--ready-file', $ReadyPath,
                '--seconds', [string]$Seconds
            )
            $output = @(& $DotNetPath @arguments)
            if ($LASTEXITCODE -ne 0) {
                throw "Endpoint hold probe failed with exit code $LASTEXITCODE. $($output -join [Environment]::NewLine)"
            }
            return $output
        }

        $readyDeadline = [DateTime]::UtcNow.AddSeconds($StateTimeoutSeconds)
        while (-not (Test-Path -LiteralPath $readyFile) -and [DateTime]::UtcNow -lt $readyDeadline) {
            if ($holdJob.State -in @('Completed', 'Failed', 'Stopped')) {
                $holdOutput = @(Receive-Job -Job $holdJob -ErrorAction SilentlyContinue)
                throw "Endpoint hold probe ended before opening both streams. $($holdOutput -join [Environment]::NewLine)"
            }
            Start-Sleep -Milliseconds 100
        }
        if (-not (Test-Path -LiteralPath $readyFile)) {
            throw "Endpoint hold probe did not become ready within $StateTimeoutSeconds seconds."
        }

        [void](Wait-ActiveCableStreams -Id $createdPortId)

        $busyResponse = Send-Remove -Id $createdPortId
        $busyOkProperty = $busyResponse.PSObject.Properties['ok']
        if ($null -eq $busyOkProperty -or [bool]$busyOkProperty.Value) {
            $createdPortId = [Guid]::Empty
            throw 'REMOVE did not return ok=false while render/capture streams were active.'
        }
        $busyErrorProperty = $busyResponse.PSObject.Properties['errorCode']
        $busyMessageProperty = $busyResponse.PSObject.Properties['message']
        $busyErrorCode = if ($null -eq $busyErrorProperty) {
            ''
        } else {
            [string]$busyErrorProperty.Value
        }
        $busyResult = @(
            $busyErrorCode
            if ($null -ne $busyMessageProperty) { [string]$busyMessageProperty.Value }
        ) -join ' - '
        if ($busyErrorCode -cne 'device_busy') {
            throw "REMOVE was rejected during active streams, but errorCode was not exactly device_busy: $busyResult"
        }

        if (-not (Wait-Job -Job $holdJob -Timeout ($BusyHoldSeconds + 10))) {
            throw 'Endpoint hold probe did not exit after its requested duration.'
        }
        $holdOutput = @(Receive-Job -Job $holdJob)
        if ($holdJob.State -ne 'Completed') {
            throw "Endpoint hold probe failed: $($holdOutput -join [Environment]::NewLine)"
        }
        Remove-Job -Job $holdJob
        $holdJob = $null
    }

    [void](Remove-WhenIdle -Id $createdPortId)
    $createdPortId = [Guid]::Empty
    [void](Wait-TestPort -Present $false)
    Wait-EndpointsRemoved -RenderId ([string]$pair.Render.id) -CaptureId ([string]$pair.Capture.id)
}
finally {
    if ($null -ne $holdJob) {
        Stop-Job -Job $holdJob -ErrorAction SilentlyContinue
        Remove-Job -Job $holdJob -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $readyFile) {
        Remove-Item -LiteralPath $readyFile -Force -ErrorAction SilentlyContinue
    }
    if ($createdPortId -ne [Guid]::Empty) {
        try {
            [void](Remove-WhenIdle -Id $createdPortId)
        }
        catch {
            Write-Warning "E2E cleanup could not remove ${createdPortId}: $($_.Exception.Message)"
        }
    }
}

$stressResult = & (Join-Path $PSScriptRoot 'Test-PortLifecycle.ps1') `
    -Iterations $StressIterations `
    -PipeName $PipeName `
    -StateTimeoutSeconds $StateTimeoutSeconds `
    -SkipBuild

$baselineEndpointIds = @($baselineEndpoints | ForEach-Object {
    [string]$_.id
} | Sort-Object)
[void](Wait-EndpointSet -ExpectedIds $baselineEndpointIds)

if (-not $SkipPersistenceCheck) {
    $persistenceResult = & (Join-Path $PSScriptRoot 'Test-ServicePersistence.ps1') `
        -PipeName $PipeName `
        -StateTimeoutSeconds ([Math]::Max(30, $StateTimeoutSeconds)) `
        -SkipBuild
}

$finalPorts = @(Get-Ports)
$baselineIds = @($baselinePorts | ForEach-Object { [string]$_.portId } | Sort-Object)
$finalIds = @($finalPorts | ForEach-Object { [string]$_.portId } | Sort-Object)
if (($baselineIds -join '|') -ne ($finalIds -join '|')) {
    throw 'Full E2E left the service port set different from its baseline.'
}

[pscustomobject]@{
    Ok = $true
    Audio = $loopbackResult
    BusyRemoval = $busyResult
    LifecycleStress = $stressResult
    ServiceSecurity = $securityResult
    ServicePersistence = $persistenceResult
    BaselinePortCount = $baselinePorts.Count
    FinalPortCount = $finalPorts.Count
}
