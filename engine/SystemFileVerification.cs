using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Wsm
{
    public static class SystemFileVerification
    {
        internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);
        private static int active;
        private static int exitUnconfirmed;
        public static bool CanStart { get { return Thread.VolatileRead(ref exitUnconfirmed) == 0 && Thread.VolatileRead(ref active) == 0; } }

        public static FileSystemCheckResult Run(CancellationToken cancellation)
        {
            return RunCore(() => FileSystemCheck.Administrator, SystemExecutable,
                (start, token, timeout) => FileSystemProcessCapture.Run(start, token, timeout,
                    FileSystemCheck.StandardOutputLimit, FileSystemCheck.StandardErrorLimit,
                    specification => new OwnedFileSystemCheckProcess(specification)), cancellation, Timeout);
        }

        internal static FileSystemCheckResult RunCore(Func<bool> administrator, Func<string> executable,
            Func<ProcessStartInfo, CancellationToken, TimeSpan, FileSystemCheckResult> capture,
            CancellationToken cancellation, TimeSpan timeout)
        {
            if (cancellation.IsCancellationRequested) return FileSystemCheck.CancelledBeforeStart();
            if (!administrator()) throw new UnauthorizedAccessException("System file verification requires an elevated administrator session.");
            if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
                throw new InvalidOperationException("A system file verification is already in progress.");
            try
            {
                if (Thread.VolatileRead(ref exitUnconfirmed) != 0)
                    throw new InvalidOperationException("A previous System File Checker process did not confirm exit. Verify its state before restarting Winquora.");
                var start = StartInfo(executable());
                if (cancellation.IsCancellationRequested) return FileSystemCheck.CancelledBeforeStart();
                var result = capture(start, cancellation, timeout);
                if (result == null) throw new IOException("System file verification returned no process result.");
                if (result.ProcessStarted && !result.ProcessExited) Interlocked.Exchange(ref exitUnconfirmed, 1);
                return result;
            }
            finally { Interlocked.Exchange(ref active, 0); }
        }

        private static string SystemExecutable()
        {
            string system = Environment.SystemDirectory;
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32");
            if (!String.Equals(system, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The Windows System32 directory could not be verified.");
            string path = Path.Combine(system, "sfc.exe");
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new FileNotFoundException("The Windows System File Checker executable is unavailable.");
            return path;
        }

        internal static ProcessStartInfo StartInfo(string executable)
        {
            if (String.IsNullOrWhiteSpace(executable) || executable.Length < 3 || executable[1] != ':' || executable[2] != '\\' || !Path.IsPathRooted(executable) ||
                !String.Equals(Path.GetFullPath(executable), executable, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileName(executable), "sfc.exe", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileName(Path.GetDirectoryName(executable)), "System32", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid Windows System File Checker executable.");
            var start = new ProcessStartInfo(executable, "/verifyonly")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable),
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Unicode, StandardErrorEncoding = Encoding.Unicode
            };
            start.EnvironmentVariables["PATH"] = start.WorkingDirectory;
            return start;
        }

        private static string T(bool en, string ru, string english) { return en ? english : ru; }

        public static string Report(FileSystemCheckResult result, bool en)
        {
            if (result == null) throw new ArgumentNullException("result");
            var report = new StringBuilder();
            report.AppendLine("SFC /verifyonly");
            string status;
            switch (result.Outcome)
            {
                case FileSystemCheckOutcome.Completed: status = T(en, "Процесс завершён", "Process completed"); break;
                case FileSystemCheckOutcome.Cancelled: status = T(en, "Ожидание отменено", "Wait cancelled"); break;
                case FileSystemCheckOutcome.TimedOut: status = T(en, "Истекло время ожидания", "Wait timed out"); break;
                case FileSystemCheckOutcome.CaptureFailed: status = T(en, "Результат процесса получен не полностью", "Process capture incomplete"); break;
                default: status = T(en, "Не удалось запустить проверку", "Verification launch failed"); break;
            }
            report.AppendLine(status);
            report.AppendLine(T(en, "Продолжительность ", "Elapsed ") + result.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
            if (result.ExitCode.HasValue)
                report.AppendLine(T(en, "Код завершения Windows ", "Windows exit code ") + "0x" + unchecked((uint)result.ExitCode.Value).ToString("X8", CultureInfo.InvariantCulture));
            if (result.ProcessStarted && !result.ProcessExited)
                report.AppendLine(T(en, "Завершение запущенного процесса не подтверждено.", "Exit of the launched process was not confirmed."));
            if (!result.OutputComplete || result.StandardOutputTruncated || result.StandardErrorTruncated)
                report.AppendLine(T(en, "Вывод получен частично.", "Only partial process output is available."));
            report.AppendLine(T(en, "Интерпретируйте сообщение Windows о целостности в выводе. Код завершения описывает процесс.",
                "Review the Windows integrity message in the output. The exit code describes the process."));
            if (result.Outcome != FileSystemCheckOutcome.Completed)
                report.AppendLine(T(en, "Windows может продолжать внутреннюю диагностику после остановки ожидания.",
                    "Windows may continue internal diagnostics after the wait stops."));
            if (!String.IsNullOrWhiteSpace(result.Error)) report.AppendLine(result.Error);
            if (!String.IsNullOrWhiteSpace(result.StandardOutput))
            {
                report.AppendLine();
                report.AppendLine(T(en, "Вывод Windows", "Windows output"));
                report.AppendLine(result.StandardOutput);
            }
            if (!String.IsNullOrWhiteSpace(result.StandardError))
            {
                report.AppendLine();
                report.AppendLine(T(en, "Диагностические сообщения", "Diagnostic messages"));
                report.AppendLine(result.StandardError);
            }
            return report.ToString();
        }
    }
}
