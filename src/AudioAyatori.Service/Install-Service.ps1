#requires -Version 5.1
#requires -RunAsAdministrator
[CmdletBinding()]
param(
    [string]$BinaryPath,
    [string]$InstallDirectory,
    [switch]$DoNotStart
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$serviceName = 'Audio Ayatori Control Service'
$expectedBinaryName = 'AudioAyatori.Service.exe'
$localSystemSid = [Security.Principal.SecurityIdentifier]::new(
    [Security.Principal.WellKnownSidType]::LocalSystemSid,
    $null)
$administratorsSid = [Security.Principal.SecurityIdentifier]::new(
    [Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid,
    $null)
$usersSid = [Security.Principal.SecurityIdentifier]::new(
    [Security.Principal.WellKnownSidType]::BuiltinUsersSid,
    $null)

function New-DirectoryAcl {
    param([switch]$AllowUsersReadExecute)

    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $acl.SetOwner($administratorsSid)
    $inheritance = (
        [Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
        [Security.AccessControl.InheritanceFlags]::ObjectInherit)
    foreach ($sid in @($localSystemSid, $administratorsSid)) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $sid,
            [Security.AccessControl.FileSystemRights]::FullControl,
            $inheritance,
            [Security.AccessControl.PropagationFlags]::None,
            [Security.AccessControl.AccessControlType]::Allow))
    }
    if ($AllowUsersReadExecute) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $usersSid,
            [Security.AccessControl.FileSystemRights]::ReadAndExecute,
            $inheritance,
            [Security.AccessControl.PropagationFlags]::None,
            [Security.AccessControl.AccessControlType]::Allow))
    }
    return $acl
}

function New-FileAcl {
    $acl = [Security.AccessControl.FileSecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $acl.SetOwner($administratorsSid)
    foreach ($sid in @($localSystemSid, $administratorsSid)) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $sid,
            [Security.AccessControl.FileSystemRights]::FullControl,
            [Security.AccessControl.AccessControlType]::Allow))
    }
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $usersSid,
        [Security.AccessControl.FileSystemRights]::ReadAndExecute,
        [Security.AccessControl.AccessControlType]::Allow))
    return $acl
}

function Assert-DirectoryIsNotReparsePoint {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }
    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer) {
        throw "Expected a directory but found another object: $Path"
    }
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Refusing to use a reparse-point directory: $Path"
    }
}

function Assert-StateDirectoryAcl {
    param([Parameter(Mandatory)][string]$Path)

    $acl = Get-Acl -LiteralPath $Path
    $owner = $acl.GetOwner(
        [Security.Principal.SecurityIdentifier])
    if (-not ($owner.Equals($localSystemSid) -or $owner.Equals($administratorsSid))) {
        throw "State directory has an untrusted owner: $Path"
    }
    if (-not $acl.AreAccessRulesProtected) {
        throw "State directory inherits an unsafe ACL: $Path"
    }

    $systemRights = [Security.AccessControl.FileSystemRights]0
    $administratorRights = [Security.AccessControl.FileSystemRights]0
    $systemInheritance = $false
    $administratorInheritance = $false
    $requiredInheritance = (
        [Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
        [Security.AccessControl.InheritanceFlags]::ObjectInherit)
    foreach ($rule in $acl.Access) {
        $sid = $rule.IdentityReference.Translate(
            [Security.Principal.SecurityIdentifier])
        if ($rule.IsInherited -or
            $rule.AccessControlType -ne [Security.AccessControl.AccessControlType]::Allow -or
            (-not $sid.Equals($localSystemSid) -and -not $sid.Equals($administratorsSid))) {
            throw "State directory grants access to an unexpected principal: $Path"
        }

        $inherits = ($rule.InheritanceFlags -band $requiredInheritance) -eq $requiredInheritance
        if ($sid.Equals($localSystemSid)) {
            $systemRights = $systemRights -bor $rule.FileSystemRights
            $systemInheritance = $systemInheritance -or $inherits
        }
        else {
            $administratorRights = $administratorRights -bor $rule.FileSystemRights
            $administratorInheritance = $administratorInheritance -or $inherits
        }
    }

    $fullControl = [Security.AccessControl.FileSystemRights]::FullControl
    if (($systemRights -band $fullControl) -ne $fullControl -or
        ($administratorRights -band $fullControl) -ne $fullControl -or
        -not $systemInheritance -or
        -not $administratorInheritance) {
        throw "State directory ACL is incomplete: $Path"
    }
}

function Set-SecureDirectory {
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$AllowUsersReadExecute,
        [switch]$RejectExistingInsecureAcl
    )

    $existed = Test-Path -LiteralPath $Path
    Assert-DirectoryIsNotReparsePoint -Path $Path
    $acl = New-DirectoryAcl -AllowUsersReadExecute:$AllowUsersReadExecute
    if (-not $existed) {
        $directory = [IO.DirectoryInfo]::new($Path)
        $directory.Create($acl)
        if ($RejectExistingInsecureAcl) {
            # If another principal won a creation race, the ACL-aware create
            # leaves that directory unchanged and this check fails closed.
            Assert-StateDirectoryAcl -Path $Path
        }
    }
    elseif ($RejectExistingInsecureAcl) {
        Assert-StateDirectoryAcl -Path $Path
    }

    Set-Acl -LiteralPath $Path -AclObject $acl
    Assert-DirectoryIsNotReparsePoint -Path $Path
}

function Set-SecurePayloadAcl {
    param([Parameter(Mandatory)][string]$Path)

    Set-Acl -LiteralPath $Path -AclObject (New-DirectoryAcl -AllowUsersReadExecute)
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force -Recurse) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "The installed service payload contains a reparse point: $($item.FullName)"
        }
        if ($item.PSIsContainer) {
            Set-Acl -LiteralPath $item.FullName -AclObject (New-DirectoryAcl -AllowUsersReadExecute)
        }
        else {
            Set-Acl -LiteralPath $item.FullName -AclObject (New-FileAcl)
        }
    }
}

if ([string]::IsNullOrWhiteSpace($BinaryPath)) {
    $alongsideScript = Join-Path $PSScriptRoot $expectedBinaryName
    $projectPublish = Join-Path $PSScriptRoot 'bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\AudioAyatori.Service.exe'
    $BinaryPath = if (Test-Path -LiteralPath $alongsideScript -PathType Leaf) {
        $alongsideScript
    }
    else {
        $projectPublish
    }
}
$resolvedBinary = (Resolve-Path -LiteralPath $BinaryPath -ErrorAction Stop).Path
if ([IO.Path]::GetFileName($resolvedBinary) -ne $expectedBinaryName) {
    throw "Expected $expectedBinaryName, got: $resolvedBinary"
}

$programFiles = [Environment]::GetFolderPath(
    [Environment+SpecialFolder]::ProgramFiles)
if ([string]::IsNullOrWhiteSpace($programFiles)) {
    throw 'Windows did not provide a Program Files path.'
}
$expectedInstallDirectory = Join-Path $programFiles 'Audio Ayatori\Service'
if ([string]::IsNullOrWhiteSpace($InstallDirectory)) {
    $InstallDirectory = $expectedInstallDirectory
}
$trimSeparators = [char[]]@(
    [IO.Path]::DirectorySeparatorChar,
    [IO.Path]::AltDirectorySeparatorChar)
$InstallDirectory = [IO.DirectoryInfo]::new(
    [IO.Path]::GetFullPath($InstallDirectory)).FullName.TrimEnd($trimSeparators)
$expectedInstallDirectory = [IO.DirectoryInfo]::new(
    [IO.Path]::GetFullPath($expectedInstallDirectory)).FullName.TrimEnd($trimSeparators)
if (-not $InstallDirectory.Equals(
        $expectedInstallDirectory,
        [StringComparison]::OrdinalIgnoreCase)) {
    throw "InstallDirectory must be exactly '$expectedInstallDirectory'."
}
$installParent = Split-Path -Parent $InstallDirectory

$programData = [Environment]::GetFolderPath(
    [Environment+SpecialFolder]::CommonApplicationData)
if ([string]::IsNullOrWhiteSpace($programData)) {
    throw 'Windows did not provide a ProgramData path.'
}
$stateDirectory = Join-Path $programData 'AudioAyatori'

$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($null -ne $existing -and $existing.Status -ne 'Stopped') {
    Stop-Service -Name $serviceName -Force
    $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
}

$installRoot = $installParent
Assert-DirectoryIsNotReparsePoint -Path $installRoot
Set-SecureDirectory -Path $installRoot -AllowUsersReadExecute
Set-SecureDirectory -Path $InstallDirectory -AllowUsersReadExecute
Set-SecureDirectory -Path $stateDirectory -RejectExistingInsecureAcl
Assert-StateDirectoryAcl -Path $stateDirectory

$sourceDirectory = [IO.DirectoryInfo]::new(
    (Split-Path -Parent $resolvedBinary)).FullName.TrimEnd($trimSeparators)
Assert-DirectoryIsNotReparsePoint -Path $sourceDirectory
$directorySeparator = [string][IO.Path]::DirectorySeparatorChar
$sourcePrefix = $sourceDirectory + $directorySeparator
$installPrefix = $InstallDirectory + $directorySeparator
if ($sourceDirectory.Equals(
        $InstallDirectory,
        [StringComparison]::OrdinalIgnoreCase) -or
    $sourcePrefix.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $installPrefix.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The service publish source and protected install directory must not overlap.'
}
$sourceItems = @(Get-ChildItem -LiteralPath $sourceDirectory -Force -Recurse)
if (@($sourceItems | Where-Object {
        ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0
    }).Count -ne 0) {
    throw "The service publish directory contains a reparse point: $sourceDirectory"
}

Get-ChildItem -LiteralPath $InstallDirectory -Force | ForEach-Object {
    Remove-Item -LiteralPath $_.FullName -Recurse -Force
}
Get-ChildItem -LiteralPath $sourceDirectory -Force | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $InstallDirectory -Recurse -Force
}
Set-SecurePayloadAcl -Path $InstallDirectory

$installedBinary = Join-Path $InstallDirectory $expectedBinaryName
if (-not (Test-Path -LiteralPath $installedBinary -PathType Leaf)) {
    throw "The installed service binary is missing: $installedBinary"
}

$quotedBinary = '"{0}"' -f $installedBinary
if ($null -eq $existing) {
    $scArguments = @(
        'create', $serviceName,
        'binPath=', $quotedBinary,
        'start=', 'auto',
        'obj=', 'LocalSystem',
        'DisplayName=', $serviceName)
}
else {
    $scArguments = @(
        'config', $serviceName,
        'binPath=', $quotedBinary,
        'start=', 'auto',
        'obj=', 'LocalSystem',
        'DisplayName=', $serviceName)
}
& sc.exe @scArguments
if ($LASTEXITCODE -ne 0) {
    throw "sc.exe could not install/configure '$serviceName' (exit $LASTEXITCODE)."
}

& sc.exe description $serviceName 'Creates, removes, and restores Audio Ayatori ACX virtual cables.'
if ($LASTEXITCODE -ne 0) {
    throw "sc.exe could not set the service description (exit $LASTEXITCODE)."
}

if (-not $DoNotStart) {
    Start-Service -Name $serviceName
    (Get-Service -Name $serviceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(20))
}

$installedService = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
$registeredCommand = $installedService.PathName.Trim()
if ($installedService.StartName -ne 'LocalSystem' -or
    $installedService.StartMode -ne 'Auto' -or
    -not $registeredCommand.Equals($quotedBinary, [StringComparison]::OrdinalIgnoreCase)) {
    throw "SCM registered an unexpected identity, startup mode, or binary path for '$serviceName'."
}
$installedService | Select-Object Name, State, StartMode, StartName, PathName
