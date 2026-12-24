using System;
using System.IO;
using System.Threading;
using Wsm;

internal static class ExecutableTrustLab
{
    public static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" || args.Length != 1) return 2;
        string signed = Path.GetFullPath(args[0]);
        string system = Environment.SystemDirectory.TrimEnd('\\') + "\\";
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\') + "\\";
        if (!signed.StartsWith(system, StringComparison.OrdinalIgnoreCase) &&
            !signed.StartsWith(programFiles + @"PowerShell\", StringComparison.OrdinalIgnoreCase)) return 2;
        var trusted = ExecutableTrust.Read(signed, ExecutableTargetKind.TaskPath, CancellationToken.None);
        Console.WriteLine("Native signed executable observation: {0}, trust={1}, close={2}, publisher observed={3}", trusted.Status, trusted.TrustResult, trusted.CloseResult, trusted.Publisher != null);
        if (trusted.Status != ExecutableTrustStatus.TrustedCached || trusted.TrustResult != 0 || String.IsNullOrEmpty(trusted.Publisher) ||
            trusted.Publisher.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) < 0) return 1;
        string own = Path.GetFullPath(typeof(ExecutableTrustLab).Assembly.Location);
        var unsigned = ExecutableTrust.Read(own, ExecutableTargetKind.TaskPath, CancellationToken.None);
        Console.WriteLine("Native unsigned fixture observation: {0}, trust={1}, close={2}", unsigned.Status, unsigned.TrustResult, unsigned.CloseResult);
        if (unsigned.Status != ExecutableTrustStatus.NoEmbeddedSignature || unsigned.Publisher != null) return 3;
        Console.WriteLine("PASS hosted executable trust: cached Microsoft signature and selected publisher verified, unsigned fixture distinguished.");
        return 0;
    }
}
