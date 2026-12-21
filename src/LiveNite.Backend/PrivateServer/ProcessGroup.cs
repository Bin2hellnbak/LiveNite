using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LiveNite.Backend.PrivateServer;

// Owns every process in a session. Windows ends them all when the job handle closes, even if LiveNite crashes.
[SupportedOSPlatform("windows")]
internal sealed class ProcessGroup : IDisposable
{
    private readonly SafeFileHandle job;

    public ProcessGroup()
    {
        job = new SafeFileHandle(CreateJobObjectW(0, null), ownsHandle: true);
        if (job.IsInvalid)
        {
            throw new Win32Exception();
        }
        var limits = new ExtendedLimits { Basic = { LimitFlags = KillOnJobClose } };
        if (!SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()))
        {
            var error = new Win32Exception();
            job.Dispose();
            throw error;
        }
    }

    // A suspended process never runs any of its own code.
    public GroupProcess Start(string executable, IEnumerable<string> arguments, Action<string>? output = null,
        IReadOnlyDictionary<string, string>? environment = null, bool suspended = false, bool hidden = false, ServerDesktop? serverDesktop = null)
    {
        var commandLine = new StringBuilder($"\"{executable}\"");
        foreach (var argument in arguments)
        {
            if (argument.AsSpan().ContainsAny(" \t\""))
            {
                throw new ArgumentException("Launch arguments cannot contain spaces or quotes.", nameof(arguments));
            }
            commandLine.Append(' ').Append(argument);
        }

        using var pipe = output is null ? null : new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        if (pipe is not null)
        {
            startup.Flags = UseStandardHandles;
            startup.Output = startup.Error = pipe.ClientSafePipeHandle.DangerousGetHandle();
        }

        if (hidden)
        {
            // Show stays zero, which asks the program to open its first window hidden.
            startup.Flags |= UseShowWindow | UsePosition | UseSize;
            startup.X = startup.Y = -32000;
            startup.Width = 320;
            startup.Height = 180;
        }

        var block = Marshal.StringToHGlobalUni(EnvironmentBlock(environment));
        ProcessInformation created;
        try
        {
            if (hidden && serverDesktop != null)
                startup.Desktop = Marshal.StringToHGlobalUni(serverDesktop.Name);
            if (!CreateProcessW(executable, commandLine, 0, 0, pipe is not null,
                CreateSuspended | UnicodeEnvironment | NoConsoleWindow, block,
                Path.GetDirectoryName(executable), ref startup, out created))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            Marshal.FreeHGlobal(startup.Desktop);
            Marshal.FreeHGlobal(block);
        }

        var handle = new SafeProcessHandle(created.Process, ownsHandle: true);
        try
        {
            if (!AssignProcessToJobObject(job, handle))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            var process = new GroupProcess(handle, created.ProcessId);
            if (pipe is not null)
            {
                pipe.DisposeLocalCopyOfClientHandle();
                var reader = new StreamReader(new FileStream(
                    new SafeFileHandle(Duplicate(pipe.SafePipeHandle), ownsHandle: true), FileAccess.Read), Encoding.UTF8);
                process.ReadOutput(reader, output!);
            }
            if (!suspended && ResumeThread(created.Thread) == uint.MaxValue)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            return process;
        }
        catch
        {
            TerminateProcess(handle, 1);
            handle.Dispose();
            throw;
        }
        finally
        {
            CloseHandle(created.Thread);
        }
    }

    public void Dispose() => job.Dispose();

    private static nint Duplicate(SafePipeHandle handle)
    {
        var self = GetCurrentProcess();
        return DuplicateHandle(self, handle.DangerousGetHandle(), self, out var copy, 0, false, DuplicateSameAccess)
            ? copy : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    private static string EnvironmentBlock(IReadOnlyDictionary<string, string>? overrides)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            values[(string)entry.Key] = (string?)entry.Value ?? "";
        }
        foreach (var (key, value) in overrides ?? new Dictionary<string, string>())
        {
            values[key] = value;
        }
        return string.Concat(values.Select(item => $"{item.Key}={item.Value}\0")) + "\0";
    }

    private const uint KillOnJobClose = 0x2000;
    private const int ExtendedLimitInformation = 9;
    private const int UseStandardHandles = 0x100;
    private const int UseShowWindow = 0x1, UseSize = 0x2, UsePosition = 0x4;
    private const uint CreateSuspended = 0x4;
    private const uint UnicodeEnvironment = 0x400;
    private const uint NoConsoleWindow = 0x08000000;
    private const uint DuplicateSameAccess = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, CharactersX, CharactersY, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimits limits, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder commandLine, nint processAttributes,
        nint threadAttributes, bool inheritHandles, uint flags, nint environment, string? directory,
        ref StartupInfo startup, out ProcessInformation created);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(nint thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(nint sourceProcess, nint source, nint targetProcess, out nint target,
        uint access, bool inherit, uint options);
}

[SupportedOSPlatform("windows")]
internal sealed class GroupProcess : IDisposable
{
    private readonly SafeProcessHandle handle;
    private readonly Process process;

    public GroupProcess(SafeProcessHandle handle, int id)
    {
        this.handle = handle;
        Id = id;
        process = Process.GetProcessById(id);
        Exited = process.WaitForExitAsync();
    }

    public int Id { get; }
    public Task Exited { get; }
    public bool Failed => GetExitCodeProcess(handle, out uint code) && code is not 0 and not StillActive;

    public void ReadOutput(StreamReader reader, Action<string> output) => _ = Task.Factory.StartNew(() =>
    {
        using (reader)
        {
            while (reader.ReadLine() is { } line)
            {
                output(line);
            }
        }
    }, TaskCreationOptions.LongRunning);

    // Loads a library into a process this group created. Returns how many tries it took, because
    // a virus scan can hold the file for a moment.
    public async Task<int> LoadLibraryAsync(string path, CancellationToken token)
    {
        const int tries = 3;
        for (int attempt = 1; ; attempt++)
        {
            if (await TryLoadLibraryAsync(path, token).ConfigureAwait(false)) return attempt;
            if (Exited.IsCompleted) throw new IOException($"The game closed while loading {Path.GetFileName(path)}.");
            if (attempt == tries)
                throw new IOException($"The game could not load {Path.GetFileName(path)}. Check whether Windows Security or your antivirus blocked it.");
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryLoadLibraryAsync(string path, CancellationToken token)
    {
        var name = Path.GetFileName(path);
        var text = Encoding.Unicode.GetBytes(path + '\0');
        var memory = VirtualAllocEx(handle, 0, (nuint)text.Length, CommitAndReserve, ReadWrite);
        if (memory == 0)
        {
            throw new IOException($"Could not load {name}. {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
        }

        // Windows maps kernel32 at the same address in every 64-bit process of a boot session.
        var loader = NativeLibrary.GetExport(NativeLibrary.Load("kernel32.dll"), "LoadLibraryW");
        nint thread = 0;
        if (!WriteProcessMemory(handle, memory, text, (nuint)text.Length, 0)
            || (thread = CreateRemoteThread(handle, 0, 0, loader, memory, 0, 0)) == 0)
        {
            throw new IOException($"Could not load {name}. {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
        }

        using var remote = new SafeWaitHandle(thread, ownsHandle: true);
        var finished = await Task.Run(() => WaitForSingleObject(remote, 60_000) == 0, token).ConfigureAwait(false);
        if (!finished)
        {
            // The thread may still be reading the path, so its memory stays allocated.
            throw new IOException($"{name} did not finish loading.");
        }
        VirtualFreeEx(handle, memory, 0, Release);
        return GetExitCodeThread(remote, out var module) && module != 0;
    }

    public void Dispose()
    {
        process.Dispose();
        handle.Dispose();
    }

    private const uint StillActive = 259;
    private const uint CommitAndReserve = 0x3000;
    private const uint ReadWrite = 0x4;
    private const uint Release = 0x8000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAllocEx(SafeProcessHandle process, nint address, nuint size, uint type, uint protection);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(SafeProcessHandle process, nint address, nuint size, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(SafeProcessHandle process, nint address, byte[] data, nuint size, nint written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateRemoteThread(SafeProcessHandle process, nint attributes, nuint stack, nint start,
        nint parameter, uint flags, nint id);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeThread(SafeWaitHandle thread, out uint code);
}
