using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Bannerlord.Watchdog.Cli.Diagnostics;

public static class MiniDumpWriter
{
    [DllImport("dbghelp.dll", EntryPoint = "MiniDumpWriteDump", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MiniDumpWriteDump(
        IntPtr hProcess,
        uint processId,
        SafeHandle hFile,
        uint dumpType,
        IntPtr expParam,
        IntPtr userStreamParam,
        IntPtr callbackParam);

    [Flags]
    public enum MiniDumpType : uint
    {
        MiniDumpNormal = 0x00000000,
        MiniDumpWithDataSegs = 0x00000001,
        MiniDumpWithFullMemory = 0x00000002,
        MiniDumpWithHandleData = 0x00000004,
        MiniDumpFilterMemory = 0x00000008,
        MiniDumpScanMemory = 0x00000010,
        MiniDumpWithUnloadedModules = 0x00000020,
        MiniDumpWithIndirectlyReferencedMemory = 0x00000040,
        MiniDumpFilterModulePaths = 0x00000080,
        MiniDumpWithProcessThreadData = 0x00000100,
        MiniDumpWithPrivateReadWriteMemory = 0x00000200,
        MiniDumpWithoutOptionalData = 0x00000400,
        MiniDumpWithFullMemoryInfo = 0x00000800,
        MiniDumpWithThreadInfo = 0x00001000,
        MiniDumpWithCodeSegs = 0x00002000
    }

    public static string? WriteDump(Process process, string outputDir)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("[MiniDumpWriter] Live Win32 MiniDump is only supported on Windows (or inside Proton).");
            return null;
        }

        try
        {
            Directory.CreateDirectory(outputDir);
            var dumpPath = Path.Combine(outputDir, $"bannerlord_crash_{process.Id}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.dmp");

            using var fs = new FileStream(dumpPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Write);
            var success = MiniDumpWriteDump(
                process.Handle,
                (uint)process.Id,
                fs.SafeFileHandle,
                (uint)(MiniDumpType.MiniDumpNormal | MiniDumpType.MiniDumpWithThreadInfo | MiniDumpType.MiniDumpWithHandleData),
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);

            return success ? dumpPath : null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MiniDumpWriter] Failed to write dump: {ex.Message}");
            return null;
        }
    }
}
