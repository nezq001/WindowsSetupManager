using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private CancellationTokenSource maintenanceVerificationCancellation;
        private string maintenanceVerificationTitle;
        private string maintenanceVerificationError;
        private ComponentHealthResult componentHealthResult;
        private FileSystemCheckResult systemFileVerificationResult;
        private ComponentHealthProgress componentHealthProgress;
        private TextBlock maintenanceVerificationStatus;
        private ProgressBar maintenanceVerificationProgress;

        private bool MaintenanceVerificationPage
        { get { return current == "diagnostics" || current == "repair"; } }

        private static bool MaintenanceVerificationAction(string id)
        { return id == "scan-health" || id == "verify-files" || id == "restore-health" || id == "repair-files"; }

        private void RenderMaintenanceVerification()
        {
            var card = new StackPanel();
            card.Children.Add(Txt(T("Целостность Windows", "Windows integrity"), 18, Fg, true));
            card.Children.Add(Txt(T("Проверьте сохранённые флаги DISM, выполните полное сканирование компонентов или проверку защищённых файлов SFC. Windows может записывать диагностические данные и журналы.",
                "Review recorded DISM flags, scan the component store, or verify protected files with SFC. Windows may record diagnostic data and logs."), 13, Muted, false));
            bool administrator = FileSystemCheck.Administrator;
            bool idle = maintenanceVerificationCancellation == null;
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 3) };
            var flags = Btn(T("Проверить флаги DISM", "Check DISM flags"), () => StartMaintenanceVerification(ComponentHealthMode.FlagsOnly), false);
            var scan = Btn(T("Полная диагностика DISM", "Full DISM scan"), () => StartMaintenanceVerification(ComponentHealthMode.FullScan), false);
            var sfc = Btn("SFC /verifyonly", () => StartMaintenanceVerification(null), false);
            flags.IsEnabled = scan.IsEnabled = sfc.IsEnabled = administrator && idle && SystemFileVerification.CanStart;
            buttons.Children.Add(flags); buttons.Children.Add(scan); buttons.Children.Add(sfc);
            card.Children.Add(buttons);
            if (!administrator)
                card.Children.Add(Txt(T("Для подробной диагностики запустите Winquora с правами администратора. Команды Windows выше доступны с отдельным запросом UAC.",
                    "Run Winquora as administrator for detailed diagnostics. The Windows commands above remain available through their own UAC prompt."), 13, Accent, true));
            if (idle && !SystemFileVerification.CanStart)
                card.Children.Add(Txt(T("Завершение предыдущего процесса SFC не подтверждено. Проверьте его состояние в Windows и перезапустите Winquora после завершения.",
                    "The previous SFC process did not confirm exit. Review its state in Windows and restart Winquora after it finishes."), 13, Accent, true));
            if (!idle)
            {
                maintenanceVerificationStatus = Txt("", 13, Accent, true);
                card.Children.Add(maintenanceVerificationStatus);
                maintenanceVerificationProgress = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, Foreground = Accent,
                    Margin = new Thickness(0, 6, 0, 5) };
                AutomationProperties.SetName(maintenanceVerificationProgress, T("Ход диагностики Windows", "Windows integrity progress"));
                card.Children.Add(maintenanceVerificationProgress);
                UpdateMaintenanceVerificationProgress();
                var source = maintenanceVerificationCancellation;
                Button cancel = null;
                cancel = Btn(T("Отменить диагностику", "Cancel integrity check"), () =>
                {
                    if (maintenanceVerificationCancellation != source || source.IsCancellationRequested) return;
                    source.Cancel(); cancel.IsEnabled = false;
                    UpdateMaintenanceVerificationProgress();
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested;
                card.Children.Add(cancel);
            }
            else
            {
                maintenanceVerificationStatus = null;
                maintenanceVerificationProgress = null;
            }
            if (!String.IsNullOrEmpty(maintenanceVerificationError)) card.Children.Add(Txt(maintenanceVerificationError, 13, Accent, false));
            if (componentHealthResult != null)
            {
                var result = componentHealthResult;
                string title = result.Mode == ComponentHealthMode.FlagsOnly ? T("Флаги DISM", "DISM flags") : T("Полная диагностика DISM", "Full DISM scan");
                string observed = ComponentHealthObservation(result);
                card.Children.Add(Txt(title + " · " + result.ObservedUtc.ToLocalTime().ToString("g") + " · " + observed, 13, Fg, true));
                var report = Btn(T("Показать отчёт DISM", "View DISM report"), () => ReportDialog(title, ComponentHealthDiagnostics.Report(result, en)), false);
                report.HorizontalAlignment = HorizontalAlignment.Left;
                card.Children.Add(report);
            }
            if (systemFileVerificationResult != null)
            {
                var result = systemFileVerificationResult;
                string observed = result.Outcome == FileSystemCheckOutcome.Completed ? T("Процесс завершён", "Process completed") :
                    result.Outcome == FileSystemCheckOutcome.Cancelled ? T("Ожидание отменено", "Wait cancelled") : T("Результат требует проверки", "Review the result");
                card.Children.Add(Txt("SFC /verifyonly · " + observed, 13, Fg, true));
                var report = Btn(T("Показать отчёт SFC", "View SFC report"), () => ReportDialog("SFC /verifyonly", SystemFileVerification.Report(result, en)), false);
                report.HorizontalAlignment = HorizontalAlignment.Left;
                card.Children.Add(report);
            }
            body.Children.Add(Surface(card));
        }

        private string ComponentHealthObservation(ComponentHealthResult result)
        {
            if (result.Status != ComponentHealthStatus.Completed)
                return result.Status == ComponentHealthStatus.Cancelled ? T("Проверка отменена", "Check cancelled") : T("Результат требует проверки", "Review the result");
            if (result.Health == ComponentHealthState.Healthy) return result.Mode == ComponentHealthMode.FlagsOnly ?
                T("Признак повреждения не зарегистрирован", "No recorded corruption flag") : T("Windows сообщает исправное хранилище", "Windows reports a healthy store");
            if (result.Health == ComponentHealthState.Repairable) return T("Обнаружено устранимое повреждение", "Repairable corruption reported");
            if (result.Health == ComponentHealthState.NonRepairable) return T("Обнаружено неустранимое повреждение", "Non-repairable corruption reported");
            return T("Состояние недоступно", "Health state unavailable");
        }

        private void UpdateMaintenanceVerificationProgress()
        {
            if (closed || !MaintenanceVerificationPage || maintenanceVerificationCancellation == null || maintenanceVerificationStatus == null) return;
            bool cancelling = maintenanceVerificationCancellation.IsCancellationRequested;
            var observed = componentHealthProgress;
            string state = cancelling ? T("Отмена запрошена. Дождитесь завершения вызова Windows.", "Cancellation requested. Wait for Windows to finish the call.") :
                observed == null ? T("Выполняется диагностика Windows…", "Windows integrity check in progress…") :
                String.Format(T("Прогресс Windows {0}/{1}", "Windows progress {0}/{1}"), observed.Current, observed.Total);
            maintenanceVerificationStatus.Text = maintenanceVerificationTitle + " · " + state;
            if (maintenanceVerificationProgress != null)
            {
                maintenanceVerificationProgress.IsIndeterminate = observed == null && BrandDesign.Motion;
                maintenanceVerificationProgress.Value = observed == null ? 0 : observed.Percent;
            }
        }

        private async void StartMaintenanceVerification(ComponentHealthMode? mode)
        {
            if (maintenanceVerificationCancellation != null || busy || !FileSystemCheck.Administrator || !SystemFileVerification.CanStart) return;
            string title = !mode.HasValue ? "SFC /verifyonly" : mode.Value == ComponentHealthMode.FlagsOnly ?
                T("Проверить флаги DISM", "Check DISM flags") : T("Полная диагностика DISM", "Full DISM scan");
            string explanation = !mode.HasValue ? T("Запустить штатную команду SFC /verifyonly для проверки защищённых файлов. Windows может сохранить записи проверки в системный журнал.",
                "Run the Windows SFC /verifyonly command to check protected files. Windows may record verification details in its system log.") :
                mode.Value == ComponentHealthMode.FlagsOnly ? T("Получить записанные Windows флаги повреждения хранилища компонентов. Полное сканирование запускается отдельно. Windows может записать диагностические журналы.",
                    "Read Windows' recorded component-store corruption flags. Windows may record diagnostic logs. A full scan is a separate action.") :
                    T("Просканировать хранилище компонентов текущей Windows. DISM может обновить флаги обнаруженных повреждений и записать журналы; восстановление выполняется отдельно.",
                        "Scan the current Windows component store. DISM may update corruption flags and write logs; repair is a separate action.");
            if (!Confirm(title, explanation)) return;
            var source = new CancellationTokenSource();
            maintenanceVerificationCancellation = source;
            maintenanceVerificationTitle = title;
            maintenanceVerificationError = null;
            componentHealthProgress = null;
            if (mode.HasValue) componentHealthResult = null; else systemFileVerificationResult = null;
            Render();
            try
            {
                if (mode.HasValue)
                {
                    var observer = new Progress<ComponentHealthProgress>(value =>
                    {
                        if (maintenanceVerificationCancellation != source || closed) return;
                        componentHealthProgress = value;
                        UpdateMaintenanceVerificationProgress();
                    });
                    componentHealthResult = await Task.Run(() => ComponentHealthDiagnostics.Read(mode.Value, source.Token,
                        value => ((IProgress<ComponentHealthProgress>)observer).Report(value)));
                }
                else systemFileVerificationResult = await Task.Run(() => SystemFileVerification.Run(source.Token));
            }
            catch (Exception error) { maintenanceVerificationError = error.GetBaseException().Message; }
            finally
            {
                maintenanceVerificationCancellation = null;
                source.Dispose();
                if (!closed && !busy && MaintenanceVerificationPage && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }
    }
}
