using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Wsm;

internal static class LargeFileAnalyzerTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputLength,
        IntPtr output, uint outputLength, out uint returned, IntPtr overlapped);

    private static bool Control(SafeFileHandle handle, uint code, byte[] input)
    {
        uint returned;
        return DeviceIoControl(handle, code, input, input == null ? 0U : (uint)input.Length, IntPtr.Zero, 0, out returned, IntPtr.Zero);
    }

    private static int MakeJunction(string path, string destination)
    {
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + destination), print = Encoding.Unicode.GetBytes(destination);
        byte[] data = new byte[16 + substitute.Length + 2 + print.Length + 2];
        Array.Copy(BitConverter.GetBytes(0xA0000003U), 0, data, 0, 4);
        Array.Copy(BitConverter.GetBytes((ushort)(data.Length - 8)), 0, data, 4, 2);
        Array.Copy(BitConverter.GetBytes((ushort)substitute.Length), 0, data, 10, 2);
        Array.Copy(BitConverter.GetBytes((ushort)(substitute.Length + 2)), 0, data, 12, 2);
        Array.Copy(BitConverter.GetBytes((ushort)print.Length), 0, data, 14, 2);
        Array.Copy(substitute, 0, data, 16, substitute.Length);
        Array.Copy(print, 0, data, 16 + substitute.Length + 2, print.Length);
        using (var handle = CreateFile(path, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
        {
            if (handle.IsInvalid) return Marshal.GetLastWin32Error();
            return Control(handle, 0x000900A4, data) ? 0 : Marshal.GetLastWin32Error();
        }
    }

    private static void ClearJunction(string path)
    {
        byte[] data = new byte[8];
        Array.Copy(BitConverter.GetBytes(0xA0000003U), 0, data, 0, 4);
        using (var handle = CreateFile(path, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            if (handle.IsInvalid || !Control(handle, 0x000900AC, data)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
        Console.WriteLine("PASS large file analyzer: " + name);
    }

    private static void Reject<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch(T) { Check(true,name); return; }
        throw new InvalidOperationException("Accepted: " + name);
    }

    internal static void Run()
    {
        string fixture = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "winquora-large-file-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        try
        {
            string nested = Directory.CreateDirectory(Path.Combine(fixture,"nested")).FullName;
            File.WriteAllBytes(Path.Combine(fixture,"small.bin"),new byte[5]);
            File.WriteAllBytes(Path.Combine(fixture,"medium.bin"),new byte[64]);
            File.WriteAllBytes(Path.Combine(nested,"largest.bin"),new byte[128]);
            var result = LargeFileAnalyzer.Analyze(fixture,32,CancellationToken.None);
            Check(result.ExaminedFiles==3 && result.ExaminedBytes==197 && result.MatchingFiles==2,"nested metadata counts and exact logical bytes");
            Check(result.LargestFiles.Select(f=>f.SizeBytes).SequenceEqual(new long[]{128,64}),"threshold and descending order");
            Check(result.GroupCount==2&&result.LargestGroups.Length==2&&result.LargestGroups[0].Path==nested&&
                result.LargestGroups[0].SizeBytes==128&&result.LargestGroups[0].FileCount==1&&
                result.LargestGroups[1].DirectFiles&&result.LargestGroups[1].SizeBytes==69&&result.LargestGroups[1].FileCount==2,
                "folder groups include all examined files independently of threshold");
            Check(result.LargestGroups.Sum(g=>g.SizeBytes)==result.ExaminedBytes,"group totals match examined logical bytes");
            Check(result.ExcludedEntries==0 && result.UnavailableEntries==0 && !result.LimitReached,"complete fixture assessment");
            Check(!result.IsPartial && result.AllocationObservedFiles==3 && result.LargestFiles.All(f=>f.AllocationBytes.HasValue&&f.LinkCount==1) &&
                result.LargestGroups.Sum(g=>g.AllocationObservedFiles)==result.AllocationObservedFiles && result.LargestGroups.Sum(g=>g.AllocationBytes)==result.ExaminedAllocationBytes,
                "observed native allocation and group coverage reconcile independently of logical threshold");
            Check(LargeFileAnalyzer.Analyze(fixture,32,CancellationToken.None,100,1).LargestFiles.Single().SizeBytes==128,"result bound preserves largest file");
            var limited = LargeFileAnalyzer.Analyze(fixture,1,CancellationToken.None,1,100);
            Check(limited.LimitReached && limited.ExaminedFiles<=1,"entry bound marks partial results");
            Check(limited.LargestGroups.Sum(g=>g.FileCount)==limited.ExaminedFiles,"partial folder groups contain only examined entries");
            Check(LargeFileAnalyzer.Report(result,true).Contains("Logical size") && LargeFileAnalyzer.Report(result,false).Contains("Проверено файлов"),"localized report");
            Reject<ArgumentException>(()=>LargeFileAnalyzer.Analyze(@"\\server\share",32,CancellationToken.None),"network root rejected before enumeration");
            Reject<ArgumentException>(()=>LargeFileAnalyzer.Analyze("relative",32,CancellationToken.None),"relative root rejected");
            Reject<ArgumentException>(()=>LargeFileAnalyzer.Analyze("C:relative",32,CancellationToken.None),"drive-relative root rejected");
            Reject<ArgumentOutOfRangeException>(()=>LargeFileAnalyzer.Analyze(fixture,0,CancellationToken.None),"invalid threshold rejected");
            Reject<OperationCanceledException>(()=>LargeFileAnalyzer.Analyze(fixture,1,new CancellationToken(true)),"cancelled scan stops");
            Check(File.ReadAllBytes(Path.Combine(nested,"largest.bin")).Length==128,"analysis leaves files intact");
            using (var cancel = new CancellationTokenSource())
            {
                int callbacks = 0;
                Reject<OperationCanceledException>(()=>LargeFileAnalyzer.Analyze(fixture,1,cancel.Token,100,100,path=>{callbacks++;cancel.Cancel();},null),
                    "mid-enumeration cancellation stops before opening further child metadata");
                Check(callbacks == 1 && new FileInfo(Path.Combine(nested,"largest.bin")).Length == 128, "cancelled native scan leaves fixture intact");
            }
            TestAllocation(fixture);
            TestChangedPaths(fixture);
        }
        finally { Directory.Delete(fixture,true); }
    }

    private static void TestAllocation(string parent)
    {
        string fixture = Directory.CreateDirectory(Path.Combine(parent, "allocation")).FullName;
        string original = Path.Combine(fixture, "large.bin"), link = Path.Combine(fixture, "large-link.bin"),
            sparse = Path.Combine(fixture, "sparse.bin"), compressed = Path.Combine(fixture, "compressed.bin");
        File.WriteAllBytes(original, new byte[8192]);
        Check(CreateHardLink(link, original, IntPtr.Zero), "hardlink fixture created");
        bool sparseSupported, compressionSupported;
        using (var file = new FileStream(sparse, FileMode.CreateNew, FileAccess.ReadWrite))
        {
            sparseSupported = Control(file.SafeFileHandle, 0x000900C4, null); // FSCTL_SET_SPARSE
            file.SetLength(4L * 1024 * 1024);
            file.Position = 0;
            file.WriteByte(1);
        }
        using (var file = new FileStream(compressed, FileMode.CreateNew, FileAccess.ReadWrite))
        {
            compressionSupported = Control(file.SafeFileHandle, 0x0009C040, BitConverter.GetBytes((ushort)1)); // FSCTL_SET_COMPRESSION
            file.Write(new byte[1024 * 1024], 0, 1024 * 1024);
        }
        var result = LargeFileAnalyzer.Analyze(fixture, 1, CancellationToken.None);
        var linked = result.LargestFiles.Where(f => f.Path == original || f.Path == link).ToArray();
        Check(result.ExaminedFiles == 4 && result.AllocationObservedFiles == 4 && result.MultiLinkedFiles == 2 && linked.Length == 2 &&
            linked.All(f => f.LinkCount == 2 && f.AllocationBytes.HasValue) && linked[0].AllocationBytes == linked[1].AllocationBytes &&
            result.ExaminedAllocationBytes == result.LargestFiles.Sum(f => f.AllocationBytes.Value),
            "hardlinked allocation is explicitly counted per observed path, including both observations");
        var sparseEntry = result.LargestFiles.Single(f => f.Path == sparse);
        var compressedEntry = result.LargestFiles.Single(f => f.Path == compressed);
        if (sparseSupported)
            Check(sparseEntry.SizeBytes == 4L * 1024 * 1024 && sparseEntry.AllocationBytes.HasValue && sparseEntry.AllocationBytes.Value < sparseEntry.SizeBytes,
                "sparse allocation is distinct from logical size");
        else Console.WriteLine("SKIP large file analyzer: filesystem sparse fixture unsupported");
        if (compressionSupported)
            Check(compressedEntry.SizeBytes == 1024 * 1024 && compressedEntry.AllocationBytes.HasValue && compressedEntry.AllocationBytes.Value >= 0 &&
                (File.GetAttributes(compressed) & FileAttributes.Compressed) != 0,
                "compressed fixture reports the provider's observed allocation without assuming physical savings");
        else Console.WriteLine("SKIP large file analyzer: filesystem compression fixture unsupported");
        var missing = LargeFileAnalyzer.Analyze(fixture, 1, CancellationToken.None, 100, 100, null, p => p == link);
        Check(missing.ExaminedBytes == result.ExaminedBytes && missing.ExaminedFiles == result.ExaminedFiles && missing.AllocationObservedFiles == 3 &&
            missing.LargestFiles.Single(f => f.Path == link).AllocationBytes == null && missing.MultiLinkedFiles == 2 &&
            missing.ExaminedAllocationBytes == missing.LargestFiles.Where(f => f.AllocationBytes.HasValue).Sum(f => f.AllocationBytes.Value),
            "unavailable native allocation retains logical file data and truthful allocation coverage");
        Check(LargeFileAnalyzer.Report(missing, true).Contains("3 / 4 files observed") && LargeFileAnalyzer.Report(missing, true).Contains("unique disk usage"),
            "report distinguishes measured allocation from unique disk usage");
    }

    private static void TestChangedPaths(string parent)
    {
        string scope = Directory.CreateDirectory(Path.Combine(parent, "race")).FullName;
        string selected = Directory.CreateDirectory(Path.Combine(scope, "selected")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(selected, "nested")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(scope, "outside")).FullName;
        string nestedFile = Path.Combine(nested, "bait.bin"), outsideFile = Path.Combine(outside, "bait.bin"), unchanged = Path.Combine(selected, "ordinary.bin"),
            replaced = Path.Combine(selected, "replaced.bin");
        File.WriteAllBytes(nestedFile, new byte[17]);
        File.WriteAllBytes(outsideFile, new byte[32768]);
        File.WriteAllBytes(unchanged, new byte[73]);
        File.WriteAllBytes(replaced, new byte[89]);
        bool junction = false, changed = false;
        int junctionError = -1;
        try
        {
            var result = LargeFileAnalyzer.Analyze(selected, 1, CancellationToken.None, 100, 100, path =>
            {
                if (path == replaced && !changed)
                {
                    changed = true;
                    File.Delete(replaced);
                    File.WriteAllBytes(replaced, new byte[91]);
                }
                if (path == nestedFile && junctionError == -1)
                {
                    File.Delete(nestedFile);
                    junctionError = MakeJunction(nested, outside);
                    junction = junctionError == 0;
                }
            }, null);
            Check(changed && junctionError != -1 && result.IsPartial && result.UnavailableEntries >= 2 && result.ExaminedFiles == 1 &&
                result.LargestFiles.Single().Path == unchanged && new FileInfo(outsideFile).Length == 32768,
                "file replacement and directory redirection cannot contribute outside or substituted metadata");
            if (junction) Console.WriteLine("PASS large file analyzer: real in-place junction introduced after pinned directory enumeration is refused");
            else Console.WriteLine("SKIP large file analyzer: Windows blocked in-place junction fixture (" + junctionError + ")");
            if (junction) { ClearJunction(nested); junction = false; }
            int staticJunction = MakeJunction(nested, outside);
            junction = staticJunction == 0;
            if (junction)
            {
                var ignored = LargeFileAnalyzer.Analyze(selected, 1, CancellationToken.None);
                Check(ignored.IsPartial && ignored.ExcludedEntries >= 1 && !ignored.LargestFiles.Any(f => f.Path.StartsWith(nested + "\\", StringComparison.OrdinalIgnoreCase)),
                    "existing directory junction is excluded without visiting its target");
                try { LargeFileAnalyzer.Analyze(nested, 1, CancellationToken.None); throw new InvalidOperationException("Linked root accepted."); }
                catch (IOException) { Check(true, "selected junction root is rejected before enumeration"); }
                ClearJunction(nested); junction = false;
            }
        }
        finally
        {
            if (junction) Directory.Delete(nested, false); // remove the link itself before outer fixture cleanup
        }
    }
}
