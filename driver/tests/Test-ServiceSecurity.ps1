#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PipeName = 'AudioAyatori.PortControl.v1',

    [ValidateRange(20, 60)]
    [int]$StarvationDeadlineSeconds = 30,

    [switch]$SkipBuild
)

. (Join-Path $PSScriptRoot 'Common.ps1')

Assert-Administrator
$serviceName = 'Audio Ayatori Control Service'
$localSystemSid = [Security.Principal.SecurityIdentifier]::new(
    [Security.Principal.WellKnownSidType]::LocalSystemSid,
    $null)
$administratorsSid = [Security.Principal.SecurityIdentifier]::new(
    [Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid,
    $null)
$usersSid = [Security.Principal.SecurityIdentifier]::new(
    [Security.Principal.WellKnownSidType]::BuiltinUsersSid,
    $null)

function Assert-SafeFileSystemAcl {
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$AllowUsersReadExecute,
        [switch]$RequireProtected
    )

    $item = Get-Item -LiteralPath $Path -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Protected path is a reparse point: $Path"
    }

    $acl = Get-Acl -LiteralPath $Path
    $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier])
    if (-not ($owner.Equals($localSystemSid) -or $owner.Equals($administratorsSid))) {
        throw "Protected path has an untrusted owner: $Path"
    }
    if ($RequireProtected -and -not $acl.AreAccessRulesProtected) {
        throw "Protected path inherits its DACL: $Path"
    }

    $systemRights = [Security.AccessControl.FileSystemRights]0
    $administratorRights = [Security.AccessControl.FileSystemRights]0
    $usersRights = [Security.AccessControl.FileSystemRights]0
    foreach ($rule in $acl.Access) {
        $sid = $rule.IdentityReference.Translate(
            [Security.Principal.SecurityIdentifier])
        if ($rule.AccessControlType -ne [Security.AccessControl.AccessControlType]::Allow) {
            throw "Protected path contains an unexpected deny ACE: $Path"
        }
        if ($sid.Equals($localSystemSid)) {
            $systemRights = $systemRights -bor $rule.FileSystemRights
        }
        elseif ($sid.Equals($administratorsSid)) {
            $administratorRights = $administratorRights -bor $rule.FileSystemRights
        }
        elseif ($AllowUsersReadExecute -and $sid.Equals($usersSid)) {
            $usersRights = $usersRights -bor $rule.FileSystemRights
        }
        else {
            throw "Protected path grants access to an unexpected principal: $Path"
        }
    }

    $fullControl = [Security.AccessControl.FileSystemRights]::FullControl
    if (($systemRights -band $fullControl) -ne $fullControl -or
        ($administratorRights -band $fullControl) -ne $fullControl) {
        throw "SYSTEM or Administrators lacks FullControl: $Path"
    }

    if ($AllowUsersReadExecute) {
        $readAndExecute = [Security.AccessControl.FileSystemRights]::ReadAndExecute
        $writeMask = (
            [Security.AccessControl.FileSystemRights]::Write -bor
            [Security.AccessControl.FileSystemRights]::Delete -bor
            [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor
            [Security.AccessControl.FileSystemRights]::ChangePermissions -bor
            [Security.AccessControl.FileSystemRights]::TakeOwnership)
        if (($usersRights -band $readAndExecute) -ne $readAndExecute -or
            ($usersRights -band $writeMask) -ne 0) {
            throw "Users do not have read/execute-only access: $Path"
        }
    }
}

$service = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
if ($null -eq $service) {
    throw "Windows service '$serviceName' is not installed."
}

$programFiles = [Environment]::GetFolderPath(
    [Environment+SpecialFolder]::ProgramFiles)
$installDirectory = Join-Path $programFiles 'Audio Ayatori\Service'
$installedBinary = Join-Path $installDirectory 'AudioAyatori.Service.exe'
$expectedCommand = '"{0}"' -f $installedBinary
if ($service.StartName -ne 'LocalSystem' -or
    $service.StartMode -ne 'Auto' -or
    $service.State -ne 'Running' -or
    -not $service.PathName.Trim().Equals(
        $expectedCommand,
        [StringComparison]::OrdinalIgnoreCase)) {
    throw "SCM identity/startup/state/path is invalid for '$serviceName'."
}

Assert-SafeFileSystemAcl -Path (Split-Path -Parent $installDirectory) `
    -AllowUsersReadExecute -RequireProtected
Assert-SafeFileSystemAcl -Path $installDirectory `
    -AllowUsersReadExecute -RequireProtected
foreach ($item in Get-ChildItem -LiteralPath $installDirectory -Force -Recurse) {
    Assert-SafeFileSystemAcl -Path $item.FullName `
        -AllowUsersReadExecute -RequireProtected
}

$programData = [Environment]::GetFolderPath(
    [Environment+SpecialFolder]::CommonApplicationData)
$stateDirectory = Join-Path $programData 'AudioAyatori'
Assert-SafeFileSystemAcl -Path $stateDirectory -RequireProtected
foreach ($item in Get-ChildItem -LiteralPath $stateDirectory -Force -Recurse) {
    Assert-SafeFileSystemAcl -Path $item.FullName
}

$restrictedResult = Invoke-AudioProbe -Arguments @(
    'security', '--pipe', $PipeName
) -SkipBuild:$SkipBuild
if (-not [bool]$restrictedResult.ok -or
    [int]$restrictedResult.directDriverError -ne 5) {
    throw 'The restricted-token pipe/driver boundary check failed.'
}

$blocker = [IO.Pipes.NamedPipeClientStream]::new(
    '.',
    $PipeName,
    [IO.Pipes.PipeDirection]::InOut,
    [IO.Pipes.PipeOptions]::None)
$watch = [Diagnostics.Stopwatch]::StartNew()
try {
    $blocker.Connect(5000)
    $response = Invoke-PortControlRequest `
        -PipeName $PipeName `
        -TimeoutMilliseconds ($StarvationDeadlineSeconds * 1000) `
        -Request ([pscustomobject]@{
            requestId = [Guid]::NewGuid().ToString('D')
            operation = 'list'
        })
    Assert-PortControlSucceeded -Response $response -Operation 'LIST after idle pipe client'
}
finally {
    $watch.Stop()
    $blocker.Dispose()
}
if ($watch.Elapsed.TotalSeconds -gt $StarvationDeadlineSeconds) {
    throw "An idle pipe client blocked the service for $($watch.Elapsed.TotalSeconds) seconds."
}

[pscustomobject]@{
    Ok = $true
    Service = [pscustomobject]@{
        Name = $service.Name
        StartName = $service.StartName
        StartMode = $service.StartMode
        State = $service.State
        PathName = $service.PathName
    }
    RestrictedToken = $restrictedResult
    IdleClientRecoverySeconds = [Math]::Round($watch.Elapsed.TotalSeconds, 3)
}
