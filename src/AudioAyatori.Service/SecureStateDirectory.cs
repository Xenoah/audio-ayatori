using System.Security.AccessControl;
using System.Security.Principal;

namespace AudioAyatori.Service;

internal static class SecureStateDirectory
{
    private static readonly SecurityIdentifier LocalSystem =
        new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators =
        new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public static void Ensure(string path)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(path));
        if (!directory.Exists)
        {
            directory.Create(CreateSecurity());
            directory.Refresh();
        }

        if (!directory.Exists ||
            (directory.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException(
                "The Audio Ayatori state directory is missing or is a reparse point.");
        }

        var security = directory.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier
            ?? throw new UnauthorizedAccessException(
                "The Audio Ayatori state directory has no security identifier owner.");
        if (!owner.Equals(LocalSystem) && !owner.Equals(Administrators))
        {
            throw new UnauthorizedAccessException(
                "The Audio Ayatori state directory has an untrusted owner.");
        }

        if (!security.AreAccessRulesProtected)
        {
            throw new UnauthorizedAccessException(
                "The Audio Ayatori state directory inherits an unsafe ACL.");
        }

        var systemRights = (FileSystemRights)0;
        var administratorRights = (FileSystemRights)0;
        var systemInheritance = false;
        var administratorInheritance = false;
        var rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier));
        foreach (FileSystemAccessRule rule in rules)
        {
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (rule.IsInherited ||
                rule.AccessControlType != AccessControlType.Allow ||
                (!sid.Equals(LocalSystem) && !sid.Equals(Administrators)))
            {
                throw new UnauthorizedAccessException(
                    "The Audio Ayatori state directory grants access to an unexpected principal.");
            }

            if (sid.Equals(LocalSystem))
            {
                systemRights |= rule.FileSystemRights;
                systemInheritance |= InheritsToChildren(rule);
            }
            else
            {
                administratorRights |= rule.FileSystemRights;
                administratorInheritance |= InheritsToChildren(rule);
            }
        }

        if (!ContainsFullControl(systemRights) ||
            !ContainsFullControl(administratorRights) ||
            !systemInheritance ||
            !administratorInheritance)
        {
            throw new UnauthorizedAccessException(
                "The Audio Ayatori state directory ACL is incomplete.");
        }
    }

    public static void RejectReparsePointFile(string path)
    {
        var file = new FileInfo(path);
        file.Refresh();
        if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException(
                "The Audio Ayatori state file cannot be a reparse point.");
        }
    }

    private static DirectorySecurity CreateSecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(LocalSystem);
        AddFullControl(security, LocalSystem);
        AddFullControl(security, Administrators);
        return security;
    }

    private static void AddFullControl(
        DirectorySecurity security,
        SecurityIdentifier identity)
    {
        security.AddAccessRule(new FileSystemAccessRule(
            identity,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
    }

    private static bool ContainsFullControl(FileSystemRights rights) =>
        (rights & FileSystemRights.FullControl) == FileSystemRights.FullControl;

    private static bool InheritsToChildren(FileSystemAccessRule rule)
    {
        const InheritanceFlags required =
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        return (rule.InheritanceFlags & required) == required;
    }
}
