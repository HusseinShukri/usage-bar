using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace UsageBar.Core;

/// Publishes a complete sibling file; a failed write never truncates the last saved settings.
public static class AtomicFile
{
    public static void WriteText(string path, string contents, bool overwrite = true) =>
        Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            writer.Write(contents);
        }, overwrite);

    // The writer seam lets regression tests fail staging deterministically, without filling the disk or killing a process.
    internal static void Write(string path, Action<Stream> write, bool overwrite = true)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ".usagebar-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = Create(temporary))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            // ReplaceFileW retains an existing Windows file's DACL; rename alone can weaken it.
            if (OperatingSystem.IsWindows() && overwrite && File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path, overwrite);
        }
        finally { File.Delete(temporary); }
    }

    private static FileStream Create(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            using var identity = WindowsIdentity.GetCurrent();
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, security);
        }
        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
    }
}
