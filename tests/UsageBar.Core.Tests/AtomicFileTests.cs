using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace UsageBar.Core.Tests;

public sealed class AtomicFileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_staging_failure_keeps_the_previous_file_and_cleans_its_temporary_file(bool existing)
    {
        var dir = Directory.CreateTempSubdirectory("ub-atomic-");
        var path = Path.Combine(dir.FullName, "settings.json");
        try
        {
            if (existing) File.WriteAllText(path, "original");
            Assert.Throws<IOException>(() => AtomicFile.Write(path, output =>
            {
                output.Write(new byte[] { 1, 2, 3 });
                Assert.Equal(existing, File.Exists(path));
                if (existing) Assert.Equal("original", File.ReadAllText(path));
                throw new IOException("synthetic staging failure");
            }));
            if (existing) Assert.Equal("original", File.ReadAllText(path));
            else Assert.False(File.Exists(path));
            Assert.Equal(existing ? new[] { path } : Array.Empty<string>(), Directory.GetFiles(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Create_only_publication_refuses_a_destination_appearing_during_staging()
    {
        var dir = Directory.CreateTempSubdirectory("ub-atomic-");
        var path = Path.Combine(dir.FullName, "autostart.desktop");
        try
        {
            Assert.Throws<IOException>(() => AtomicFile.Write(path, output =>
            {
                output.Write(new byte[] { 1, 2, 3 });
                File.WriteAllText(path, "other writer");
            }, overwrite: false));
            Assert.Equal("other writer", File.ReadAllText(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_failed_windows_replacement_keeps_the_old_file_and_cleans_staging()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("ub-atomic-");
        var path = Path.Combine(dir.FullName, "settings.json");
        try
        {
            File.WriteAllText(path, "original");
            using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.Throws<IOException>(() => AtomicFile.WriteText(path, "replacement"));
            Assert.Equal("original", File.ReadAllText(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir.FullName));
            using var reader = new StreamReader(locked);
            Assert.Equal("original", reader.ReadToEnd());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Windows_staging_is_private_and_replacement_preserves_the_original_dacl()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("ub-atomic-");
        var path = Path.Combine(dir.FullName, "settings.json");
        try
        {
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            var directoryAcl = dir.GetAccessControl();
            directoryAcl.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            dir.SetAccessControl(directoryAcl);
            File.WriteAllText(path, "original");
            var security = new FileSecurity();
            security.SetAccessRuleProtection(true, false);
            using var identity = WindowsIdentity.GetCurrent();
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
            var originalDacl = new FileInfo(path).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            AtomicFile.Write(path, stream =>
            {
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                var staging = Assert.Single(Directory.GetFiles(dir.FullName, ".usagebar-*.tmp"));
                var acl = new FileInfo(staging).GetAccessControl();
                Assert.True(acl.AreAccessRulesProtected);
                Assert.DoesNotContain(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(), rule =>
                    OperatingSystem.IsWindows() && rule.IdentityReference == everyone && rule.AccessControlType == AccessControlType.Allow);
                stream.Write(new byte[] { 65, 66, 67 });
            });
            Assert.Equal("ABC", File.ReadAllText(path));
            Assert.Equal(originalDacl, new FileInfo(path).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir.FullName));
        }
        finally { dir.Delete(true); }
    }
}
