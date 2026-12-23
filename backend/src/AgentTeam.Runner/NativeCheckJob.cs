using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AgentTeam.Runner;

internal sealed class NativeCheckJob : IDisposable
{
    private readonly SafeFileHandle _handle = CreateJobObjectW(0, 0);

    internal NativeCheckJob()
    {
        if (_handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    // Process.Start can't start suspended on .NET 10. Gate a copy of the runner so even
    // a fast launcher cannot spawn children before it belongs to this command's job.
    internal void Start(Process launcher, CancellationToken ct)
    {
        if (!AssignProcessToJobObject(_handle, launcher.SafeHandle))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        ct.ThrowIfCancellationRequested();
        launcher.StandardInput.WriteLine("start");
    }

    internal async Task TerminateAsync()
    {
        if (!TerminateJobObject(_handle, 1)) throw new Win32Exception(Marshal.GetLastPInvokeError());

        // Termination is asynchronous. Wait for the whole job, not just the launcher.
        const int jobObjectBasicAccountingInformation = 1;
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            await Task.Delay(20);
            if (!QueryInformationJobObject(_handle, jobObjectBasicAccountingInformation, out var accounting,
                    Marshal.SizeOf<BasicAccounting>(), 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (accounting.ActiveProcesses == 0) return;
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(5))
                throw new InvalidOperationException("Native check processes did not stop within five seconds.");
        }
    }

    public void Dispose() => _handle.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long TotalUserTime, TotalKernelTime, PeriodUserTime, PeriodKernelTime;
        public uint TotalPageFaults, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, nint name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int infoClass,
        out BasicAccounting accounting, int size, nint returnedLength);
}
