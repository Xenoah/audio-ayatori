# Audio Ayatori Control Service

The WPF application never opens the kernel driver. It sends one newline-delimited UTF-8 JSON request per connection to `\\.\pipe\AudioAyatori.PortControl.v1`. This LocalSystem service validates the request and performs the versioned `CREATE`, `LIST`, or `REMOVE` IOCTL.

The pipe DACL grants full control to LocalSystem and local administrators, and read/write to interactive logons. Network-only logons and anonymous users are not granted access. The driver package must independently restrict its control-device interface to SYSTEM/administrators; the pipe ACL is not a substitute for that driver security descriptor.

Desired cables are stored at `%ProgramData%\AudioAyatori\virtual-cables.json`. A background reconciler restores missing cable IDs after driver/SCM startup ordering settles; it never removes an untracked driver cable or overwrites an invalid configuration.

## Build and install on a test machine

```powershell
dotnet publish .\src\AudioAyatori.Service\AudioAyatori.Service.csproj `
  -c Release -r win-x64 --self-contained true

.\src\AudioAyatori.Service\Install-Service.ps1
```

Install the test-signed driver before starting the service. The installer copies the complete publish payload into ACL-protected `%ProgramFiles%\Audio Ayatori\Service`, provisions a non-reparse `%ProgramData%\AudioAyatori` directory writable only by SYSTEM/Administrators, registers the exact service name expected by `AddWindowsService`, uses LocalSystem for driver access, and starts automatically. It fails closed if an existing state directory has an unsafe owner or ACL. To remove only the service registration:

```powershell
.\src\AudioAyatori.Service\Uninstall-Service.ps1
```

Uninstalling the service intentionally leaves the installed payload and ProgramData desired-state file in place. Remove them separately only when a binary/configuration reset is explicitly wanted.

The repository-level `scripts\publish.ps1` publishes this service beside the app under
`artifacts\<runtime>\Service`. Run `Install-Service.ps1` from that directory so SCM points
at the self-contained binary that ships with the matching app build.
