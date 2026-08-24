# Audio Ayatori driver test lane

These scripts are for an isolated Windows driver-test PC. They do not turn a test-signed driver into a distributable driver. Public releases still require Microsoft Hardware Dashboard signing and the applicable HLK coverage.

## Prerequisites

- Windows 10 2004 or later
- Visual Studio 2022 C++ workload, Windows SDK, WDK, KMDF, and ACX 1.1
- .NET SDK selected by the repository `global.json`
- PowerShell 7 for publishing and the live workflow; the driver test scripts
  themselves also support an elevated Windows PowerShell 5.1 session
- `DevGen.exe` (preferred) or `devcon.exe` from WDK tools for the ROOT-enumerated parent
- an isolated test PC on which Windows test-signing mode is permitted

Do not disable Secure Boot as an end-user installation strategy. `-EnableTestSigning` only changes the test PC boot entry and deliberately stops so the operator can reboot explicitly.

## Build, sign, and install

```powershell
Set-Location <audio-ayatori-repository>

$certificate = .\driver\tests\New-DriverTestCertificate.ps1 -Trust

.\driver\tests\Build-Sign-TestDriver.ps1 `
    -CertificateThumbprint $certificate.Thumbprint `
    -Configuration Debug `
    -Platform x64

# First use on the isolated test PC only; this requires a reboot.
.\driver\tests\Install-TestDriver.ps1 `
    -PackageDirectory .\artifacts\driver-test\x64\Debug `
    -EnableTestSigning

# After reboot, install and verify that the ROOT control device starts.
.\driver\tests\Install-TestDriver.ps1 `
    -PackageDirectory .\artifacts\driver-test\x64\Debug
```

The final dynamic driver intentionally publishes no audio endpoint until the
service receives CREATE. The historical fixed-endpoint state is preserved in
the earlier staged commits, not in the final driver binary.

The package script signs each SYS before running `Inf2Cat`, signs the resulting CAT, and verifies the catalog with SignTool's kernel policy. It rejects unstamped `$ARCH$` or `$KMDFVERSION$` tokens.

## Dynamic control and E2E

`AudioAyatori.Service` must be installed and running. The test client talks to `\\.\pipe\AudioAyatori.PortControl.v1` using the repository's newline-delimited JSON contract.

Publish and install the matching LocalSystem service before the live gate:

```powershell
.\scripts\publish.ps1 -Runtime win-x64
.\artifacts\win-x64\Service\Install-Service.ps1
```

```powershell
# One request for diagnosis
.\driver\tests\Invoke-PortControl.ps1 -Operation list
$created = .\driver\tests\Invoke-PortControl.ps1 -Operation create -Name 'Manual cable'
.\driver\tests\Test-AudioEndpoints.ps1 -MinimumPairs 1
.\driver\tests\Invoke-PortControl.ps1 `
    -Operation remove `
    -PortId ([Guid]$created.ports[0].portId)

# Bit-exact 48 kHz/stereo/float PRBS through a known pair
.\driver\tests\Test-AudioLoopback.ps1 `
    -RenderEndpoint '<endpoint ID or unambiguous name>' `
    -CaptureEndpoint '<endpoint ID or unambiguous name>'

# 100 CREATE -> Ready -> endpoint pair -> REMOVE -> endpoint disappearance
.\driver\tests\Test-PortLifecycle.ps1 -Iterations 100

# Service hardening: SCM identity/path/ACL, restricted-token pipe access,
# direct-driver denial, and recovery from an idle pipe client.
.\driver\tests\Test-ServiceSecurity.ps1

# Persistence: CREATE, stop service, direct driver REMOVE, service restart,
# same-ID restoration, endpoint republication, and cleanup.
.\driver\tests\Test-ServicePersistence.ps1

# Complete gate: security, dynamic pair, PRBS, active-stream DEVICE_BUSY,
# endpoint removal, 100 lifecycle iterations, and persistence/reconciliation.
.\driver\tests\Invoke-DriverE2E.ps1 -StressIterations 100
```

The default PRBS tolerance is zero. Any sample conversion, gain, dropout, or discontinuity fails the loopback gate. A nonzero tolerance is diagnostic only and must not be used to claim bit-exact completion.

## Remove the test package and trust

```powershell
.\driver\tests\Uninstall-TestDriver.ps1 -Confirm:$false
.\driver\tests\Remove-DriverTestCertificate.ps1 `
    -Thumbprint $certificate.Thumbprint `
    -RemovePrivateKeyCertificate `
    -Confirm:$false
```

If the device is already absent, pass the Driver Store name explicitly, for example `-PublishedInfName oem42.inf`.

## What hosted CI can verify

GitHub-hosted Windows runners can parse these PowerShell files and compile the user-mode WASAPI probe. They cannot safely enable test-signing mode, install this kernel driver, expose physical audio endpoints, or run the live E2E gate. Run live driver tests on a disposable, interactive Windows test machine or a deliberately managed self-hosted runner.

The `Driver live E2E` workflow runs the same full gate only on a runner carrying
the `audio-ayatori-driver-test` label and protected by the `driver-test`
environment. That runner must already be elevated, interactive, disposable,
test-signing-enabled, and provisioned with the matching driver. The workflow
publishes and securely installs the service from the selected commit before it
runs the gate.
