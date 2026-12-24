using System;
using System.Globalization;
using System.Threading;
using Wsm;

internal static class SystemFileVerificationLab
{
    public static int Main()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" || !FileSystemCheck.Administrator) return 2;
        var result = SystemFileVerification.Run(CancellationToken.None);
        Console.WriteLine("Hosted SFC verifyonly outcome: {0}, process exited={1}, output complete={2}, raw exit={3}, chars={4}/{5}",
            result.Outcome, result.ProcessExited, result.OutputComplete, result.ExitCode, result.StandardOutput.Length, result.StandardError.Length);
        if (result.Outcome != FileSystemCheckOutcome.Completed || !result.ProcessStarted || !result.ProcessExited || !result.ExitCode.HasValue ||
            !result.OutputComplete || (String.IsNullOrWhiteSpace(result.StandardOutput) && String.IsNullOrWhiteSpace(result.StandardError))) return 1;
        if (result.StandardOutput.IndexOf('\0') >= 0 || result.StandardError.IndexOf('\0') >= 0) return 3;
        string combined = result.StandardOutput + result.StandardError;
        if (CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "en" &&
            combined.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) < 0 &&
            combined.IndexOf("verification", StringComparison.OrdinalIgnoreCase) < 0 &&
            combined.IndexOf("system scan", StringComparison.OrdinalIgnoreCase) < 0) return 4;
        Console.WriteLine("PASS hosted SFC: exact native /verifyonly process completed and localized output was captured.");
        return 0;
    }
}
