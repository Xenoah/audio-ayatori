#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageDirectory,

    [string]$HardwareId,

    [string]$CertificatePath,

    [string]$DevGenPath,

    [string]$DevConPath,

    [switch]$EnableTestSigning
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
if (-not (Test-Path -LiteralPath $PackageDirectory -PathType Container)) {
    throw "Driver package directory was not found: $PackageDirectory"
}
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$infFiles = @(Get-ChildItem -LiteralPath $package -Filter '*.inf' -File)
$catFiles = @(Get-ChildItem -LiteralPath $package -Filter '*.cat' -File)
if ($infFiles.Count -ne 1 -or $catFiles.Count -ne 1) {
    throw "Expected one INF and one signed CAT in '$package'. Run Build-Sign-TestDriver.ps1 first."
}

if (-not [string]::IsNullOrWhiteSpace($CertificatePath)) {
    & (Join-Path $PSScriptRoot 'Install-DriverTestCertificate.ps1') -CertificatePath $CertificatePath | Out-Host
}

$bootConfiguration = @(& bcdedit.exe /enum '{current}') -join [Environment]::NewLine
if ($LASTEXITCODE -ne 0) {
    throw 'bcdedit could not read the active boot entry.'
}
$testSigningEnabled = $bootConfiguration -match '(?im)^\s*testsigning\s+Yes\s*$'
if (-not $testSigningEnabled) {
    if ($EnableTestSigning) {
        Invoke-CheckedNative -FilePath 'bcdedit.exe' -ArgumentList @('/set', 'testsigning', 'on') `
            -FailureMessage 'Windows refused to enable test-signing mode. Secure Boot or device policy may prohibit it.'
        throw 'Test-signing mode was enabled, but it takes effect only after a reboot. Reboot the test PC, then run this script again without -EnableTestSigning.'
    }

    throw 'Windows test-signing mode is not enabled. On an isolated test PC, rerun with -EnableTestSigning and reboot. Do not disable Secure Boot as a distribution strategy.'
}

$resolvedHardwareId = if ([string]::IsNullOrWhiteSpace($HardwareId)) {
    Get-RootHardwareIdFromInf -InfPath $infFiles[0].FullName
} else {
    $HardwareId
}

$pnputil = Resolve-NativeTool -Name 'pnputil.exe'
Invoke-CheckedNative -FilePath $pnputil -ArgumentList @('/add-driver', $infFiles[0].FullName) `
    -FailureMessage 'PnPUtil could not stage the driver package.'

$devices = @(Get-AudioAyatoriDevices -HardwareId $resolvedHardwareId)
if ($devices.Count -eq 0) {
    $devgen = $null
    try {
        $devgen = Resolve-NativeTool -Name 'DevGen.exe' -ExplicitPath $DevGenPath -WdkTool
    }
    catch {
        if (-not [string]::IsNullOrWhiteSpace($DevGenPath)) { throw }
    }

    if ($null -ne $devgen) {
        Invoke-CheckedNative -FilePath $devgen -ArgumentList @('/add', '/bus', 'ROOT', '/hardwareid', $resolvedHardwareId) `
            -FailureMessage "DevGen could not create ROOT device '$resolvedHardwareId'."
    }
    else {
        $devcon = $null
        try {
            $devcon = Resolve-NativeTool -Name 'devcon.exe' -ExplicitPath $DevConPath -WdkTool
        }
        catch {
            if (-not [string]::IsNullOrWhiteSpace($DevConPath)) { throw }
        }
        if ($null -eq $devcon) {
            throw "The package is staged, but no '$resolvedHardwareId' device exists and neither DevGen.exe nor devcon.exe was found. Install WDK tools or pass -DevGenPath."
        }

        Invoke-CheckedNative -FilePath $devcon -ArgumentList @('install', $infFiles[0].FullName, $resolvedHardwareId) `
            -FailureMessage "DevCon could not create ROOT device '$resolvedHardwareId'."
    }
}

Invoke-CheckedNative -FilePath $pnputil -ArgumentList @('/scan-devices') `
    -FailureMessage 'PnPUtil device rescan failed.'

$deadline = [DateTime]::UtcNow.AddSeconds(15)
do {
    Start-Sleep -Milliseconds 500
    $devices = @(Get-AudioAyatoriDevices -HardwareId $resolvedHardwareId)
    $ready = @($devices | Where-Object { $_.ConfigManagerErrorCode -eq 0 })
} while ($ready.Count -eq 0 -and [DateTime]::UtcNow -lt $deadline)

if ($ready.Count -eq 0) {
    $summary = @($devices | ForEach-Object { "$($_.PNPDeviceID): ConfigManagerErrorCode=$($_.ConfigManagerErrorCode)" }) -join '; '
    throw "The ROOT device did not start within 15 seconds. Check Device Manager and C:\Windows\INF\setupapi.dev.log. $summary"
}

[pscustomobject]@{
    HardwareId = $resolvedHardwareId
    InfPath = $infFiles[0].FullName
    DeviceIds = @($ready.PNPDeviceID)
    Status = 'Started'
}
