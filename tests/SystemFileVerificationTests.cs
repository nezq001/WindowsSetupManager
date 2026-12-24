using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Wsm;

internal static class SystemFileVerificationTests
{
    private const string Exe = @"C:\Windows\System32\sfc.exe";
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS SFC verification: " + label);
    }

    internal static void Run()
    {
        var start = SystemFileVerification.StartInfo(Exe);
        Check(start.FileName == Exe && start.Arguments == "/verifyonly" && !start.UseShellExecute && start.CreateNoWindow &&
            start.WorkingDirectory == @"C:\Windows\System32" && start.EnvironmentVariables["PATH"] == start.WorkingDirectory &&
            start.RedirectStandardInput && start.RedirectStandardOutput && start.RedirectStandardError && start.StandardOutputEncoding.CodePage == Encoding.Unicode.CodePage,
            "fixed official verification-only command and private redirected process pipes");
        foreach (string invalid in new[] { "sfc.exe", @"C:\Temp\sfc.exe", @"C:\Windows\System32\other.exe", @"C:\Windows\System32\..\System32\sfc.exe" })
        {
            bool rejected = false;
            try { SystemFileVerification.StartInfo(invalid); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "relative, substituted or noncanonical executable rejected");
        }
        int launches = 0;
        Func<ProcessStartInfo,CancellationToken,TimeSpan,FileSystemCheckResult> capture = (specification,token,timeout) =>
        {
            launches++;
            return new FileSystemCheckResult { Outcome = FileSystemCheckOutcome.Completed, ProcessStarted = true, ProcessExited = true,
                OutputComplete = true, ExitCode = 0, StandardOutput = "SYNTHETIC Windows integrity message" };
        };
        bool refused = false;
        try { SystemFileVerification.RunCore(() => false, () => Exe, capture, CancellationToken.None, SystemFileVerification.Timeout); }
        catch (UnauthorizedAccessException) { refused = true; }
        Check(refused && launches == 0, "standard user gate avoids executable launch");
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            var cancelled = SystemFileVerification.RunCore(() => { throw new InvalidOperationException("unexpected privilege probe"); },
                () => Exe, capture, cancellation.Token, SystemFileVerification.Timeout);
            Check(cancelled.Outcome == FileSystemCheckOutcome.Cancelled && !cancelled.ProcessStarted && launches == 0,
                "pre-cancel avoids privilege and process operations");
        }
        var result = SystemFileVerification.RunCore(() => true, () => Exe, (specification,token,timeout) =>
        {
            Check(timeout == TimeSpan.FromMinutes(15) && specification.Arguments == "/verifyonly", "fixed wait timeout and read-only option delivered to capture");
            bool busy = false;
            try { SystemFileVerification.RunCore(() => true, () => Exe, capture, token, timeout); }
            catch (InvalidOperationException) { busy = true; }
            Check(busy && launches == 0, "concurrent in-process verification rejected");
            return capture(specification, token, timeout);
        }, CancellationToken.None, SystemFileVerification.Timeout);
        Check(result.Outcome == FileSystemCheckOutcome.Completed && result.OutputComplete && result.ExitCode == 0 && launches == 1,
            "native process observation preserved without declaring a health verdict");
        string english = SystemFileVerification.Report(result, true), russian = SystemFileVerification.Report(result, false);
        Check(english.Contains("0x00000000") && english.Contains("SYNTHETIC Windows integrity message") && russian.Contains("Код завершения Windows") &&
            russian.Contains("SYNTHETIC Windows integrity message"), "bilingual reports preserve exact raw output and exit code");
        var partial = new FileSystemCheckResult { Outcome = FileSystemCheckOutcome.Cancelled, ProcessStarted = true,
            ProcessExited = false, StandardOutputTruncated = true, StandardOutput = "synthetic partial" };
        Check(SystemFileVerification.Report(partial, true).Contains("partial process output") &&
            SystemFileVerification.Report(partial, true).Contains("Exit of the launched process was not confirmed") &&
            SystemFileVerification.Report(partial, true).Contains("Windows may continue internal diagnostics"),
            "cancelled incomplete observation explicitly reports uncertainty");
        result = SystemFileVerification.RunCore(() => true, () => Exe, capture, CancellationToken.None, SystemFileVerification.Timeout);
        Check(launches == 2 && result.ProcessExited, "verification interlock released after completion");
        SystemFileVerification.RunCore(() => true, () => Exe, (specification,token,timeout) => partial, CancellationToken.None, SystemFileVerification.Timeout);
        refused=false;
        try { SystemFileVerification.RunCore(() => true, () => Exe, capture, CancellationToken.None, SystemFileVerification.Timeout); }
        catch(InvalidOperationException){refused=true;}
        Check(refused&&!SystemFileVerification.CanStart&&launches==2,"unconfirmed owned process exit blocks repeated verification for this application session");
    }
}
