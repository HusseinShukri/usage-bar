using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UsageBar;

/// A short-lived, pre-contained CLI. The job is assigned atomically by CreateProcess,
/// not by following a PID after launch (the root may already have exited by then).
/// Only the three child stdio handles are inherited; neither the job nor parent pipe
/// ends are inheritable. Thus host termination also closes the last job handle.
internal sealed partial class OwnedCliProcess : IDisposable
{
    private SafeFileHandle? _job, _process;
    private ProcessWaitHandle? _rootWait;
    private RegisteredWaitHandle? _rootExit;
    private NamedPipeServerStream? _input, _output, _error;
    private int _stopped;
    private bool _cleaned;

    private OwnedCliProcess() { }
    internal Stream Input => _input!;
    internal Stream Output => _output!;
    internal Stream Error => _error!;

    internal static unsafe OwnedCliProcess Start(string executable, string workingDirectory, CancellationToken ct)
    {
        var owned = new OwnedCliProcess();
        nint attributes = 0;
        var attributesInitialized = false;
        SafeFileHandle? childInput = null, childOutput = null, childError = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            owned._job = Win32.CreateJobObjectW(0, null);
            Require(!owned._job.IsInvalid);
            Require(Win32.SetHandleInformation(owned._job, 1, 0) != 0);
            var limits = new JobExtendedLimits();
            limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE; no breakaway
            Require(Win32.SetInformationJobObject(owned._job, 9, &limits, (uint)sizeof(JobExtendedLimits)) != 0);

            (owned._input, childInput) = Pipe(PipeDirection.Out, ct);
            (owned._output, childOutput) = Pipe(PipeDirection.In, ct);
            (owned._error, childError) = Pipe(PipeDirection.In, ct);

            nuint bytes = 0;
            _ = Win32.InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
            Require(bytes is > 0 and < 65536);
            attributes = (nint)NativeMemory.Alloc(bytes);
            Require(attributes != 0);
            Require(Win32.InitializeProcThreadAttributeList(attributes, 2, 0, ref bytes) != 0);
            attributesInitialized = true;
            nint jobHandle = owned._job.DangerousGetHandle();
            Require(Win32.UpdateProcThreadAttribute(attributes, 0, 0x0002000D, &jobHandle, (nuint)sizeof(nint), 0, 0) != 0);
            nint* handles = stackalloc nint[3] { childInput.DangerousGetHandle(), childOutput.DangerousGetHandle(), childError.DangerousGetHandle() };
            Require(Win32.UpdateProcThreadAttribute(attributes, 0, 0x00020002, handles, (nuint)(3 * sizeof(nint)), 0, 0) != 0);

            var startup = new StartupInfoEx();
            startup.Info.Size = (uint)sizeof(StartupInfoEx);
            startup.Info.Flags = 0x101; // STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW (SW_HIDE)
            startup.Info.Input = handles[0]; startup.Info.Output = handles[1]; startup.Info.Error = handles[2];
            startup.Attributes = attributes;
            // The executable was validated by CodexUsage. No shell, PATH lookup, user
            // arguments, project lookup, command execution, or visible console.
            var command = ('"' + executable + "\" app-server --listen stdio://\0").ToCharArray();
            ct.ThrowIfCancellationRequested();
            ProcessInfo info;
            fixed (char* commandLine = command)
                Require(Win32.CreateProcessW(executable, commandLine, 0, 0, 1,
                    0x08080000, 0, workingDirectory, ref startup, out info) != 0); // NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT
            owned._process = new SafeFileHandle(info.Process, ownsHandle: true);
            using var thread = new SafeFileHandle(info.Thread, ownsHandle: true);
            // A root may exit while its descendants still hold stdout/stderr.
            // Watch its retained kernel handle, never rediscover it by PID. Kill
            // the job on exit without cancelling buffered, complete responses.
            Require(Win32.DuplicateHandle(-1, owned._process, -1, out var waitHandle, 0, 0, 2) != 0);
            owned._rootWait = new ProcessWaitHandle(waitHandle);
            owned._rootExit = ThreadPool.RegisterWaitForSingleObject(owned._rootWait,
                static (state, _) => ((OwnedCliProcess)state!).Abort(), owned, Timeout.Infinite, executeOnlyOnce: true);
            // Keep all attribute-referenced safe handles alive through CreateProcess.
            GC.KeepAlive(owned._job); GC.KeepAlive(childInput); GC.KeepAlive(childOutput); GC.KeepAlive(childError);
            ct.ThrowIfCancellationRequested();
            return owned;
        }
        catch
        {
            // If anything fails after creation, the already-assigned job is terminated
            // and reaped. Never fall back to an uncontained or shell-based launch.
            owned.Stop();
            throw new IOException("Could not start usage source.");
        }
        finally
        {
            childInput?.Dispose(); childOutput?.Dispose(); childError?.Dispose();
            if (attributesInitialized) Win32.DeleteProcThreadAttributeList(attributes);
            if (attributes != 0) NativeMemory.Free((void*)attributes);
        }
    }

    private static unsafe (NamedPipeServerStream Parent, SafeFileHandle Child) Pipe(PipeDirection direction, CancellationToken ct)
    {
        // Overlapped parent ends make even a prefix followed by a stalled read
        // cancellable. Anonymous synchronous pipes can strand a thread on ReadFile.
        var name = "usagebar-codex-" + Guid.NewGuid().ToString("N");
        var parent = new NamedPipeServerStream(name, direction, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance, 4096, 4096);
        SafeFileHandle? child = null;
        try
        {
            Require(Win32.SetHandleInformation(parent.SafePipeHandle, 1, 0) != 0);
            var security = new SecurityAttributes { Size = (uint)sizeof(SecurityAttributes), Inherit = 1 };
            child = Win32.CreateFileW(@"\\.\pipe\" + name, direction == PipeDirection.Out ? 0x80000000u : 0x40000000u,
                0, ref security, 3, 0x80, 0);
            Require(!child.IsInvalid);
            parent.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
            return (parent, child);
        }
        catch { child?.Dispose(); parent.Dispose(); throw; }
    }

    // Cancellation callbacks never wait or throw. SafeHandle interop protects a
    // concurrent close; it is the job, not a root PID, that owns the descendants.
    internal void Abort()
    {
        try { if (_job is { IsInvalid: false, IsClosed: false }) _ = Win32.TerminateJobObject(_job, 1); }
        catch { }
    }

    /// Terminate and confirm the whole job is empty, including after an early root
    /// exit. Cleanup has its own two-second ceiling and never emits peer/OS data.
    internal unsafe bool Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return _cleaned;
        try
        {
            Abort();
            if (_job is { IsInvalid: false, IsClosed: false })
            {
                var timer = Stopwatch.StartNew();
                do
                {
                    JobAccounting accounting;
                    if (Win32.QueryInformationJobObject(_job, 1, &accounting, (uint)sizeof(JobAccounting), 0) == 0) break;
                    if (accounting.ActiveProcesses == 0)
                    {
                        // Job accounting can reach zero before the root process
                        // object becomes signaled. Do not mistake that exit race
                        // for either a completed reap or a failed successful read.
                        _cleaned = _process is null || Win32.WaitForSingleObject(_process, 0) == 0;
                        if (_cleaned) break;
                    }
                    Thread.Sleep(10);
                } while (timer.ElapsedMilliseconds < 2000);
            }
            else _cleaned = _process is null;
        }
        catch { _cleaned = false; }
        finally
        {
            // Closing a kill-on-close job is also the fail-closed fallback if a
            // termination/query fails. No descendant can keep this handle alive.
            _rootExit?.Unregister(null);
            _rootWait?.Dispose();
            _job?.Dispose(); _process?.Dispose();
            _input?.Dispose(); _output?.Dispose(); _error?.Dispose();
        }
        return _cleaned;
    }

    public void Dispose() => Stop();
    private static void Require(bool value) { if (!value) throw new IOException("Could not contain usage source."); }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        internal ProcessWaitHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { internal uint Size; internal nint Descriptor; internal int Inherit; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { internal nint Process, Thread; internal uint ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo
    {
        internal uint Size; internal nint Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal ushort Show, ReservedBytes; internal nint ReservedPointer, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { internal StartupInfo Info; internal nint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct JobBasicLimits
    {
        internal long ProcessTime, JobTime; internal uint LimitFlags;
        internal nuint MinimumWorkingSet, MaximumWorkingSet; internal uint ActiveLimit;
        internal nuint Affinity; internal uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct JobExtendedLimits
    {
        internal JobBasicLimits Basic; internal IoCounters Io;
        internal nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential)] private struct JobAccounting
    {
        internal long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
        internal uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    private static partial class Win32
    {
        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] internal static partial SafeFileHandle CreateJobObjectW(nint security, string? name);
        [LibraryImport("kernel32.dll")] internal static partial int SetHandleInformation(SafeHandle handle, uint mask, uint flags);
        [LibraryImport("kernel32.dll")] internal static unsafe partial int SetInformationJobObject(SafeFileHandle job, int kind, void* data, uint bytes);
        [LibraryImport("kernel32.dll")] internal static unsafe partial int QueryInformationJobObject(SafeFileHandle job, int kind, void* data, uint bytes, nint returned);
        [LibraryImport("kernel32.dll")] internal static partial int TerminateJobObject(SafeFileHandle job, uint code);
        [LibraryImport("kernel32.dll")] internal static partial uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
        [LibraryImport("kernel32.dll")] internal static partial int DuplicateHandle(nint sourceProcess, SafeFileHandle source, nint targetProcess, out SafeWaitHandle target, uint access, int inherit, uint options);
        [LibraryImport("kernel32.dll")] internal static partial int InitializeProcThreadAttributeList(nint list, uint count, uint flags, ref nuint bytes);
        [LibraryImport("kernel32.dll")] internal static unsafe partial int UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, void* value, nuint size, nint previous, nint returned);
        [LibraryImport("kernel32.dll")] internal static partial void DeleteProcThreadAttributeList(nint list);
        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] internal static unsafe partial int CreateProcessW(string application, char* commandLine, nint processSecurity, nint threadSecurity, int inheritHandles, uint flags, nint environment, string directory, ref StartupInfoEx startup, out ProcessInfo process);
        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] internal static partial SafeFileHandle CreateFileW(string name, uint access, uint share, ref SecurityAttributes security, uint disposition, uint flags, nint template);
    }
}
