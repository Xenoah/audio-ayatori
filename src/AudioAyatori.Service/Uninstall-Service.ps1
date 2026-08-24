#requires -Version 5.1
#requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$serviceName = 'Audio Ayatori Control Service'
$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -eq $service) {
    Write-Host "Service '$serviceName' is not installed."
    return
}

if (-not $PSCmdlet.ShouldProcess($serviceName, 'Stop and delete Windows service registration')) {
    return
}

if ($service.Status -ne 'Stopped') {
    Stop-Service -Name $serviceName -Force
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
}

& sc.exe delete $serviceName
if ($LASTEXITCODE -ne 0) {
    throw "sc.exe could not delete '$serviceName' (exit $LASTEXITCODE)."
}
