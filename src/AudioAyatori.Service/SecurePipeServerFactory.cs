using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AudioAyatori.Service;

public interface IPipeServerFactory
{
    NamedPipeServerStream Create();
}

public sealed class SecurePipeServerFactory : IPipeServerFactory
{
    public NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        AddAllowRule(security, WellKnownSidType.LocalSystemSid, PipeAccessRights.FullControl);
        AddAllowRule(security, WellKnownSidType.BuiltinAdministratorsSid, PipeAccessRights.FullControl);

        // INTERACTIVE deliberately excludes network-only logons. The WPF app
        // remains non-elevated while the service retains exclusive driver access.
        AddAllowRule(security, WellKnownSidType.InteractiveSid, PipeAccessRights.ReadWrite);

        return NamedPipeServerStreamAcl.Create(
            AudioAyatori.DriverClient.PortControlProtocol.PipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.WriteThrough,
            inBufferSize: 16 * 1024,
            outBufferSize: 16 * 1024,
            security,
            HandleInheritability.None,
            (PipeAccessRights)0);
    }

    private static void AddAllowRule(
        PipeSecurity security,
        WellKnownSidType sidType,
        PipeAccessRights rights)
    {
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(sidType, null),
            rights,
            AccessControlType.Allow));
    }
}
