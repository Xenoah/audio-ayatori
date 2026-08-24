#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [string]$HardwareId = 'ROOT\AudioAyatori',

    [string]$PublishedInfName,

    [switch]$ForceDeletePackage
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
$pnputil = Resolve-NativeTool -Name 'pnputil.exe'
$devices = @(Get-AudioAyatoriDevices -HardwareId $HardwareId)
$publishedNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

if (-not [string]::IsNullOrWhiteSpace($PublishedInfName)) {
    [void]$publishedNames.Add($PublishedInfName)
}
foreach ($device in $devices) {
    $signedDrivers = @(
        Get-CimInstance -ClassName Win32_PnPSignedDriver -Filter "DeviceID='$($device.PNPDeviceID.Replace("'", "''"))'" -ErrorAction SilentlyContinue
    )
    foreach ($signedDriver in $signedDrivers) {
        if (-not [string]::IsNullOrWhiteSpace([string]$signedDriver.InfName)) {
            [void]$publishedNames.Add([string]$signedDriver.InfName)
        }
    }
}

foreach ($device in $devices) {
    if ($PSCmdlet.ShouldProcess($device.PNPDeviceID, 'Remove test ROOT device')) {
        Invoke-CheckedNative -FilePath $pnputil -ArgumentList @('/remove-device', [string]$device.PNPDeviceID) `
            -FailureMessage "PnPUtil could not remove '$($device.PNPDeviceID)'. Stop all streams and retry."
    }
}

foreach ($infName in $publishedNames) {
    if ($infName -notmatch '^oem\d+\.inf$') {
        throw "Refusing to delete unexpected published INF name '$infName'. Expected oemNN.inf."
    }
    if ($PSCmdlet.ShouldProcess($infName, 'Delete test driver package from Driver Store')) {
        $arguments = @('/delete-driver', $infName, '/uninstall')
        if ($ForceDeletePackage) { $arguments += '/force' }
        Invoke-CheckedNative -FilePath $pnputil -ArgumentList $arguments `
            -FailureMessage "PnPUtil could not delete '$infName'."
    }
}

if ($publishedNames.Count -eq 0) {
    Write-Warning 'No published INF name could be resolved. The device was absent or WMI did not expose its package. Pass -PublishedInfName oemNN.inf to remove the staged package explicitly.'
}
