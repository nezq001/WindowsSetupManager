using System;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class LargeFileAnalyzerTests
{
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
        string fixture = Path.Combine(Path.GetTempPath(), "winquora-large-file-test-" + Guid.NewGuid().ToString("N"));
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
            Check(LargeFileAnalyzer.Analyze(fixture,32,CancellationToken.None,100,1).LargestFiles.Single().SizeBytes==128,"result bound preserves largest file");
            var limited = LargeFileAnalyzer.Analyze(fixture,1,CancellationToken.None,1,100);
            Check(limited.LimitReached && limited.ExaminedFiles<=1,"entry bound marks partial results");
            Check(limited.LargestGroups.Sum(g=>g.FileCount)==limited.ExaminedFiles,"partial folder groups contain only examined entries");
            Check(LargeFileAnalyzer.Report(result,true).Contains("Logical size") && LargeFileAnalyzer.Report(result,false).Contains("Проверено файлов"),"localized report");
            Reject<ArgumentException>(()=>LargeFileAnalyzer.Analyze(@"\\server\share",32,CancellationToken.None),"network root rejected before enumeration");
            Reject<ArgumentException>(()=>LargeFileAnalyzer.Analyze("relative",32,CancellationToken.None),"relative root rejected");
            Reject<ArgumentOutOfRangeException>(()=>LargeFileAnalyzer.Analyze(fixture,0,CancellationToken.None),"invalid threshold rejected");
            Reject<OperationCanceledException>(()=>LargeFileAnalyzer.Analyze(fixture,1,new CancellationToken(true)),"cancelled scan stops");
            Check(File.ReadAllBytes(Path.Combine(nested,"largest.bin")).Length==128,"analysis leaves files intact");
        }
        finally { Directory.Delete(fixture,true); }
    }
}
