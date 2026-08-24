# Copyright (c) Xenoah.
# Shared helpers for the Audio Ayatori driver test lane.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-WindowsHost {
    if ($env:OS -ne 'Windows_NT') {
        throw 'This command requires Windows 10 2004 or later. Driver build, signing, installation, and WASAPI tests cannot run on this host.'
    }
}

function Assert-Administrator {
    Assert-WindowsHost
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script from an elevated PowerShell session (Run as administrator).'
    }
}

function Get-RepositoryRoot {
    return (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}

function Resolve-NativeTool {
    param(
        [Parameter(Mandatory)]
        [string]$Name,

        [string]$ExplicitPath,

        [switch]$WdkTool
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (-not (Test-Path -LiteralPath $ExplicitPath -PathType Leaf)) {
            throw "Tool '$Name' was not found at '$ExplicitPath'."
        }

        return (Resolve-Path -LiteralPath $ExplicitPath).Path
    }

    $command = Get-Command $Name -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }

    if ($WdkTool) {
        $kitsRoot = ${env:ProgramFiles(x86)}
        if (-not [string]::IsNullOrWhiteSpace($kitsRoot)) {
            $binRoot = Join-Path $kitsRoot 'Windows Kits\10\bin'
            if (Test-Path -LiteralPath $binRoot -PathType Container) {
                $candidates = @(
                    Get-ChildItem -LiteralPath $binRoot -Directory -ErrorAction SilentlyContinue |
                        Sort-Object Name -Descending |
                        ForEach-Object {
                            Join-Path $_.FullName "x64\$Name"
                            Join-Path $_.FullName "arm64\$Name"
                        }
                )
                $candidates += Join-Path $binRoot "x64\$Name"
                foreach ($candidate in $candidates) {
                    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                        return (Resolve-Path -LiteralPath $candidate).Path
                    }
                }
            }
        }
    }

    $kind = if ($WdkTool) { 'Windows Driver Kit (WDK)' } else { 'required toolchain' }
    throw "Could not find '$Name'. Install the $kind or pass its full path explicitly."
}

function Resolve-MSBuild {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        return Resolve-NativeTool -Name 'MSBuild.exe' -ExplicitPath $ExplicitPath
    }

    $command = Get-Command 'MSBuild.exe' -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        return $command.Source
    }

    $installerRoot = ${env:ProgramFiles(x86)}
    if (-not [string]::IsNullOrWhiteSpace($installerRoot)) {
        $vswhere = Join-Path $installerRoot 'Microsoft Visual Studio\Installer\vswhere.exe'
        if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
            $matches = @(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe')
            if ($LASTEXITCODE -eq 0 -and $matches.Count -gt 0) {
                return $matches[0]
            }
        }
    }

    throw 'MSBuild.exe was not found. Install Visual Studio 2022 with Desktop development with C++ and the Windows Driver Kit, or pass -MSBuildPath.'
}

function Invoke-CheckedNative {
    param(
        [Parameter(Mandatory)]
        [string]$FilePath,

        [Parameter(Mandatory)]
        [string[]]$ArgumentList,

        [string]$FailureMessage = 'Native command failed.'
    )

    & $FilePath @ArgumentList
    if ($LASTEXITCODE -ne 0) {
        throw "$FailureMessage Exit code: $LASTEXITCODE."
    }
}

function Get-RootHardwareIdFromInf {
    param([Parameter(Mandatory)][string]$InfPath)

    $text = Get-Content -LiteralPath $InfPath -Raw
    $match = [regex]::Match($text, '(?im)^\s*[^;\r\n=]+\s*=\s*[^,\r\n]+,\s*(?<id>ROOT\\[^,\s;]+)')
    if (-not $match.Success) {
        throw "No ROOT-enumerated hardware ID was found in '$InfPath'. Pass -HardwareId explicitly if this package is not ROOT-enumerated."
    }

    return $match.Groups['id'].Value
}

function Get-AudioAyatoriDevices {
    param([Parameter(Mandatory)][string]$HardwareId)

    $escaped = $HardwareId.Replace('\', '\\')
    return @(
        Get-CimInstance -ClassName Win32_PnPEntity -ErrorAction Stop |
            Where-Object {
                $_.PNPDeviceID -eq $HardwareId -or
                $_.PNPDeviceID -like "$HardwareId\*" -or
                $_.PNPDeviceID -like "$escaped*"
            }
    )
}

function Invoke-PortControlRequest {
    param(
        [Parameter(Mandatory)]
        [psobject]$Request,

        [string]$PipeName = 'AudioAyatori.PortControl.v1',

        [ValidateRange(100, 60000)]
        [int]$TimeoutMilliseconds = 5000
    )

    Assert-WindowsHost
    $pipe = [IO.Pipes.NamedPipeClientStream]::new(
        '.',
        $PipeName,
        [IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::Asynchronous)
    $reader = $null
    $writer = $null
    try {
        $pipe.Connect($TimeoutMilliseconds)
        $utf8 = [Text.UTF8Encoding]::new($false)
        $reader = [IO.StreamReader]::new($pipe, $utf8, $false, 4096, $true)
        $writer = [IO.StreamWriter]::new($pipe, $utf8, 4096, $true)
        $writer.AutoFlush = $true

        $json = $Request | ConvertTo-Json -Depth 10 -Compress
        $writer.WriteLine($json)

        $readTask = $reader.ReadLineAsync()
        if (-not $readTask.Wait($TimeoutMilliseconds)) {
            throw "The service did not answer within $TimeoutMilliseconds ms."
        }

        $line = $readTask.Result
        if ([string]::IsNullOrWhiteSpace($line)) {
            throw 'The service closed the pipe without a JSON response.'
        }

        try {
            $response = $line | ConvertFrom-Json
        }
        catch {
            throw "The service returned invalid JSON: $line"
        }

        $responseRequestIdProperty = $response.PSObject.Properties['requestId']
        $requestRequestIdProperty = $Request.PSObject.Properties['requestId']
        $responseRequestId = if ($null -ne $responseRequestIdProperty) { [string]$responseRequestIdProperty.Value } else { '' }
        $requestRequestId = if ($null -ne $requestRequestIdProperty) { [string]$requestRequestIdProperty.Value } else { '' }
        if ([string]::IsNullOrWhiteSpace($responseRequestId) -or $responseRequestId -ne $requestRequestId) {
            throw "Response requestId '$responseRequestId' does not match '$requestRequestId'."
        }

        return $response
    }
    catch [TimeoutException] {
        throw "Could not connect to \\.\pipe\$PipeName within $TimeoutMilliseconds ms. Ensure AudioAyatori.Service is installed and running."
    }
    finally {
        if ($null -ne $writer) { $writer.Dispose() }
        if ($null -ne $reader) { $reader.Dispose() }
        $pipe.Dispose()
    }
}

function Assert-PortControlSucceeded {
    param(
        [Parameter(Mandatory)][psobject]$Response,
        [Parameter(Mandatory)][string]$Operation
    )

    $okProperty = $Response.PSObject.Properties['ok']
    if ($null -eq $okProperty -or -not [bool]$okProperty.Value) {
        $errorProperty = $Response.PSObject.Properties['errorCode']
        $messageProperty = $Response.PSObject.Properties['message']
        $errorCode = if ($null -ne $errorProperty) { [string]$errorProperty.Value } else { 'UNKNOWN' }
        $message = if ($null -ne $messageProperty) { [string]$messageProperty.Value } else { 'No message was supplied.' }
        throw "$Operation failed: $errorCode - $message"
    }
}

function Invoke-AudioProbe {
    param(
        [Parameter(Mandatory)][string[]]$Arguments,
        [string]$Configuration = 'Release',
        [switch]$SkipBuild
    )

    Assert-WindowsHost
    $dotnet = Resolve-NativeTool -Name 'dotnet.exe'
    $project = Join-Path $PSScriptRoot 'AudioAyatori.Driver.E2E\AudioAyatori.Driver.E2E.csproj'
    if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
        throw "Audio endpoint probe project is missing: $project"
    }

    if (-not $SkipBuild) {
        Invoke-CheckedNative -FilePath $dotnet -ArgumentList @(
            'build', $project, '--configuration', $Configuration, '--nologo'
        ) -FailureMessage 'The WASAPI E2E probe did not build. Install the .NET SDK selected by global.json.' |
            Out-Host
    }

    $output = @(& $dotnet run --project $project --configuration $Configuration --no-build --no-restore -- @Arguments)
    if ($LASTEXITCODE -ne 0) {
        throw "The WASAPI E2E probe failed with exit code $LASTEXITCODE.`n$($output -join [Environment]::NewLine)"
    }

    $raw = ($output -join [Environment]::NewLine).Trim()
    if ([string]::IsNullOrWhiteSpace($raw)) {
        throw 'The WASAPI E2E probe returned no result.'
    }

    try {
        return $raw | ConvertFrom-Json
    }
    catch {
        throw "The WASAPI E2E probe returned invalid JSON:`n$raw"
    }
}
