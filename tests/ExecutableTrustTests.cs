using System;
using System.Threading;
using Wsm;

internal static class ExecutableTrustTests
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS executable trust: " + label);
    }
    private static string PathOf(string text, ExecutableTargetKind kind)
    {
        return ExecutableTrust.ResolveCore(text, kind, @"C:\Windows", name =>
            String.Equals(name, "ProgramFiles", StringComparison.OrdinalIgnoreCase) ? @"C:\Program Files" : null);
    }

    internal static void Run()
    {
        Check(PathOf("\"C:\\Program Files\\Example\\app.exe\" --demo", ExecutableTargetKind.CurrentUserCommand) == @"C:\Program Files\Example\app.exe",
            "quoted direct executable separated from arguments");
        Check(PathOf(@"%SystemRoot%\System32\svchost.exe -k example", ExecutableTargetKind.ServiceCommand) == @"C:\Windows\System32\svchost.exe" &&
            PathOf(@"\SystemRoot\System32\drivers\example.sys", ExecutableTargetKind.ServiceCommand) == @"C:\Windows\System32\drivers\example.sys",
            "approved Windows roots resolve without generic environment expansion");
        Check(PathOf("\"%ProgramFiles%\\Example\\app.exe\" --test", ExecutableTargetKind.CurrentUserCommand) == @"C:\Program Files\Example\app.exe" &&
            PathOf(@"%ProgramFiles%\Example\app.exe -test", ExecutableTargetKind.CurrentUserCommand) == null,
            "expanded path containing spaces requires an explicit quoted command token");
        Check(PathOf(@"C:\Program Files\Example\app.exe", ExecutableTargetKind.TaskPath) == @"C:\Program Files\Example\app.exe" &&
            PathOf(@"C:\Program Files\Example\app.exe", ExecutableTargetKind.ServiceCommand) == null,
            "task executable field is direct while unquoted service path with spaces is ambiguous");
        foreach (string invalid in new[] { @"foo.exe", @"C:foo.exe", @"\\server\share\tool.exe", @"C:\Windows\..\foo.exe", @"C:\x.exe:stream.exe",
            @"C:\first.exe ambiguous\\next.exe", @"C:\file.cmd", @"%UNREVIEWED%\run.exe", "\"C:\\tool.exe\"unexpected", @"\\?\C:\tool.exe" })
            Check(PathOf(invalid, ExecutableTargetKind.ServiceCommand) == null, "nonlocal, ambiguous or unsupported path rejected");
        Check(PathOf(@"%SystemRoot%\System32\wusa.exe", (ExecutableTargetKind)42) == null, "unknown target scope rejected");
        var cancelled = ExecutableTrust.Read(@"C:\never-opened.exe", ExecutableTargetKind.ServiceCommand, new CancellationToken(true));
        Check(cancelled.Status == ExecutableTrustStatus.Cancelled && !cancelled.TrustResult.HasValue && cancelled.Publisher == null,
            "pre-cancel does not read any executable");
        var absent = ExecutableTrust.Read("ambiguous.exe", ExecutableTargetKind.ServiceCommand, CancellationToken.None);
        Check(absent.Status == ExecutableTrustStatus.Unavailable && absent.Path == null && !absent.TrustResult.HasValue,
            "unresolved command returns unavailable without filesystem or trust evaluation");
        var fixture = new ExecutableTrustObservation { Status = ExecutableTrustStatus.TrustedCached, Path = @"C:\Fixture\signed.exe",
            Publisher = "Synthetic publisher", TrustResult = 0, CloseResult = 0, ObservedUtc = DateTime.UtcNow };
        Check(ExecutableTrust.Report(fixture, true).Contains("Synthetic publisher") &&
            ExecutableTrust.Report(fixture, false).Contains("Издатель") && ExecutableTrust.Report(fixture, true).Contains("Fresh revocation"),
            "bilingual report preserves published signer and local trust-policy limits");
    }
}
