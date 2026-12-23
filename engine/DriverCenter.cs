using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Wsm
{
    // The UI passes only a selection identity. The protected helper discovers its own inputs.
    internal static class DriverCenter
    {
        internal static string BackupRoot {
            get { return DriverBatch.BackupRoot; }
        }
        private static string HostPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Windows Setup Manager", "Wsm.DriverHost.exe");
            }
        }

        internal static bool Installed
        {
            get
            {
                string path = HostPath;
                try
                {
                    return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                        (File.GetAttributes(Path.GetDirectoryName(path)) & FileAttributes.ReparsePoint) == 0 &&
                        String.Equals(FileVersionInfo.GetVersionInfo(path).ProductVersion,ReleaseEngine.Version,StringComparison.Ordinal);
                }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        internal static string HostRequirement(bool en)
        {
            return en
                ? "Install this version of Windows Setup Manager for all users to enable driver changes. The portable app can inspect the Driver Store and verify the active INF."
                : "Для изменения драйверов установите эту версию Windows Setup Manager для всех пользователей. В переносимой версии доступны поиск пакетов и проверка активного INF.";
        }

        internal static bool ValidCommand(string command, string identity)
        {
            if(command=="batch" || command=="batch-backup") return DriverBatch.Valid(identity);
            if (String.IsNullOrEmpty(identity) || identity.Length > 64) return false;
            if (command == "install" || command == "stage-vendor") return Regex.IsMatch(identity, @"\A[0-9a-f]{64}\z");
            Guid id;
            if (command == "rollback") return Guid.TryParseExact(identity, "N", out id) && id != Guid.Empty && identity == id.ToString("N");
            if (command != "stage") return false;
            string[] parts = identity.Split('.');
            int revision;
            return parts.Length == 2 && Guid.TryParseExact(parts[0], "D", out id) && id != Guid.Empty &&
                String.Equals(parts[0], id.ToString("D"), StringComparison.Ordinal) &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out revision) &&
                parts[1] == revision.ToString(CultureInfo.InvariantCulture);
        }

        internal static string Run(string command, string identity, bool en)
        {
            if (!ValidCommand(command, identity)) throw new ArgumentException("Invalid driver operation identity.");
            if (!Installed) throw new InvalidOperationException(HostRequirement(en));
            var start = new ProcessStartInfo(HostPath, command + " " + identity) {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
            };
            int code;
            try
            {
                using (var process = Process.Start(start))
                {
                    process.WaitForExit();
                    code = process.ExitCode;
                }
            }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode != 1223) throw;
                code = 1223;
            }
            if (code == 1223) return en ? "The operation was canceled." : "Операция отменена.";
            if (code != 0 && code != 3010)
                throw new InvalidOperationException((en ? "Driver operation failed. Exit code " : "Ошибка операции с драйвером. Код ") +
                    code.ToString(CultureInfo.InvariantCulture) + ". " + (en
                    ? "Refresh the Drivers page to inspect the journal and the active INF."
                    : "Обновите раздел «Драйверы», чтобы проверить журнал и активный INF."));
            if (command == "stage" || command == "stage-vendor") return en
                ? "The package is staged. Search the local Driver Store, then select the device and INF you want to install."
                : "Пакет добавлен в хранилище. Выполните поиск в локальном Driver Store и выберите устройство и INF для установки.";
            if(command=="batch" || command=="batch-backup") return code==3010
                ? (en?"Original packages are backed up. Queue paused for Windows restart. Review the journal and rescan after reboot.":"Исходные пакеты сохранены. Очередь остановлена для перезагрузки. После неё проверьте журнал и повторите поиск.")
                : (en?"Original packages backed up and all selected operations verified. Per-device rollback is available in the journal.":"Исходные пакеты сохранены, все выбранные операции проверены. Откат каждого устройства доступен в журнале.");
            string result = code == 3010
                ? (en ? "Windows requests a restart. Restart when ready, then reopen WSM." : "Windows запрашивает перезагрузку. Перезагрузите компьютер в удобное время и снова откройте WSM.")
                : (en ? "Windows completed the driver operation." : "Windows завершила операцию с драйвером.");
            return result + Environment.NewLine + (en
                ? "Check the driver transaction report for the observed INF on this device."
                : "Фактический INF для этого устройства указан в отчёте об операциях с драйверами.");
        }
    }
}

namespace Wsm
{
    public static partial class SystemEngine
    {
        private static System.Collections.Generic.Dictionary<string,string> StageableOffers =
            new System.Collections.Generic.Dictionary<string,string>(StringComparer.Ordinal);

        private static void AddDriverJournal(Report report)
        {
            report.Group(T(report.En,"Проверка активного INF по журналу WSM","Active INF verification against WSM history"),
                () => new[] { DriverJournal.Report(report.En) });
        }

        private static void AddStagingActions(System.Collections.Generic.List<SystemAction> actions,bool en)
        {
            if (!DriverCenter.Installed) return;
            lock (OfferLock)
            {
                foreach (var entry in StageableOffers)
                {
                    if (IsSkipped(entry.Key)) continue;
                    actions.Add(new SystemAction("stage." + entry.Key,
                        T(en,"Добавить в Driver Store","Stage in Driver Store") + " · " + LastOffers[entry.Key],
                        entry.Value + Environment.NewLine + T(en,
                            "Будет загружена эта редакция пакета Windows Update. После проверки подписи пакет можно будет выбрать в локальном хранилище. Привязка к устройству требует отдельного подтверждения.",
                            "This Windows Update revision will be downloaded. After signature verification you can select the package in the local store. Binding it to a device requires a separate confirmation."),
                        true));
                }
            }
        }

        private static string StageOffer(string key,bool en)
        {
            lock (OfferLock)
            {
                if (!StageableOffers.ContainsKey(key) || IsSkipped(key))
                    throw new InvalidOperationException(T(en,"Повторите поиск предложений Windows Update.","Search Windows Update again."));
            }
            return DriverCenter.Run("stage",key,en);
        }
    }
}
