using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private DriverCandidate[] driverCandidates;
        private DriverJournalRecord[] rollbackOptions;
        private bool loadingCandidates, loadingRollbacks;
        private string candidateError, rollbackError, selectedTicket;
        private int driverRevision;

        private void ResetDriverPanel()
        {
            driverRevision++;
            driverCandidates = null;
            rollbackOptions = null;
            candidateError = rollbackError = selectedTicket = null;
            loadingCandidates = loadingRollbacks = false;
        }

        private void RefreshDriverPanel()
        {
            if (!closed && !busy && current == "drivers" && String.IsNullOrWhiteSpace(search.Text)) Render();
        }

        private async void ScanDriverStore()
        {
            if (loadingCandidates) return;
            int token = driverRevision;
            loadingCandidates = true;
            candidateError = null;
            driverCandidates = null;
            RefreshDriverPanel();
            try
            {
                var candidates = await Task.Run(() => DriverNative.List()
                    .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(x => x.Instance, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Rank).ToArray());
                if (token == driverRevision) driverCandidates = candidates;
            }
            catch (Exception error) { if (token == driverRevision) candidateError = error.GetBaseException().Message; }
            finally
            {
                if (token == driverRevision) { loadingCandidates = false; RefreshDriverPanel(); }
            }
        }

        private async void FindRollbacks()
        {
            int token = driverRevision;
            loadingRollbacks = true;
            // Finish rendering before a fast empty-journal response can request a redraw.
            await Task.Yield();
            try
            {
                var options = await Task.Run(() => DriverJournal.Records().Where(x => x.RollbackAvailable).ToArray());
                if (token == driverRevision) rollbackOptions = options;
            }
            catch (Exception error) { if (token == driverRevision) rollbackError = error.GetBaseException().Message; }
            finally
            {
                if (token == driverRevision) { loadingRollbacks = false; RefreshDriverPanel(); }
            }
        }

        private void DriverPanel()
        {
            var panel = new StackPanel();
            panel.Children.Add(Txt(T("Установка из Driver Store","Install from Driver Store"),16,Fg,true));
            panel.Children.Add(Txt(T("Выберите совместимый подписанный INF для конкретного устройства. Поиск проверяет пакеты, уже сохранённые Windows.",
                "Choose a compatible signed INF for one device. The search examines packages already staged by Windows."),13,Muted,false));
            bool canChange = DriverCenter.Installed;
            if (!canChange) panel.Children.Add(Txt(DriverCenter.HostRequirement(en),13,Accent,false));

            var scan = Btn(loadingCandidates ? T("Идёт поиск…","Searching…") : T("Найти локальные пакеты","Find local packages"),ScanDriverStore,false);
            scan.Margin = new Thickness(0,9,0,7);
            scan.HorizontalAlignment = HorizontalAlignment.Left;
            scan.IsEnabled = !loadingCandidates;
            panel.Children.Add(scan);
            if (candidateError != null) panel.Children.Add(Txt(candidateError,13,Muted,false));
            if (driverCandidates != null)
            {
                if (driverCandidates.Length == 0) panel.Children.Add(Txt(T(
                    "Подходящих альтернатив текущим драйверам не обнаружено.",
                    "No eligible alternative to a currently active driver was found."),13,Muted,false));
                else AddCandidateSelector(panel,canChange);
            }
            body.Children.Add(Surface(panel));

            if (rollbackOptions == null && !loadingRollbacks && rollbackError == null) FindRollbacks();
            if (rollbackError != null) body.Children.Add(Surface(Txt(T("Откат недоступен: ","Rollback unavailable: ") + rollbackError,13,Muted,false)));
            if (rollbackOptions == null || rollbackOptions.Length == 0) return;
            var rollback = new StackPanel();
            rollback.Children.Add(Txt(T("Вернуть прежний драйвер","Restore the previous driver"),16,Fg,true));
            foreach (var record in rollbackOptions)
            {
                var choice = record;
                string transition = record.TargetInf + " → " + record.BeforeInf;
                rollback.Children.Add(Txt(record.Instance + Environment.NewLine + transition,13,Muted,false));
                var button = Btn(T("Откатить драйвер","Roll back driver"),delegate {
                    var title = T("Откат драйвера","Driver rollback");
                    var details = choice.Instance + Environment.NewLine + transition + Environment.NewLine +
                        T("Windows повторно проверит устройство и исходный пакет. Может потребоваться перезагрузка.",
                          "Windows will check the device and original package again. A restart may be required.");
                    if (!Confirm(title,details)) return;
                    bool english = en;
                    ResetDriverPanel();
                    RunAction(title,() => DriverCenter.Run("rollback",choice.Id.ToString("N"),english));
                },false);
                button.IsEnabled = canChange;
                button.HorizontalAlignment = HorizontalAlignment.Left;
                rollback.Children.Add(button);
            }
            body.Children.Add(Surface(rollback));
        }

        private void AddCandidateSelector(StackPanel panel,bool canChange)
        {
            var select = new ComboBox { Margin = new Thickness(0,5,0,8), MinHeight = 32 };
            AutomationProperties.SetName(select,T("Пакет и устройство","Package and device"));
            var details = Txt("",13,Muted,false);
            int selectedIndex = 0;
            foreach (var item in driverCandidates)
            {
                if (DriverTicket.Key(item) == selectedTicket) selectedIndex = select.Items.Count;
                select.Items.Add(new ComboBoxItem { Content = item.Name + " · " + item.Inf + " · " + item.Version, Tag = item });
            }
            select.SelectionChanged += delegate {
                var row = select.SelectedItem as ComboBoxItem;
                if (row == null) return;
                var item = (DriverCandidate)row.Tag;
                selectedTicket = DriverTicket.Key(item);
                details.Text = item.Instance + Environment.NewLine + item.CurrentInf + " → " + item.Inf + Environment.NewLine +
                    T("Поставщик","Provider") + "  " + item.Provider + "   ·   " + T("Версия","Version") + "  " + item.Version +
                    Environment.NewLine + T("Подписант","Signer") + "  " + item.Signer + "   ·   " + T("Ранг Windows","Windows rank") + "  0x" + item.Rank.ToString("X8");
            };
            select.SelectedIndex = selectedIndex;
            panel.Children.Add(select);
            panel.Children.Add(details);
            var install = Btn(T("Установить выбранный пакет","Install selected package"),delegate {
                var row = select.SelectedItem as ComboBoxItem;
                if (row == null) return;
                var item = (DriverCandidate)row.Tag;
                var title = T("Установить драйвер?","Install driver?");
                string preview = item.Name + Environment.NewLine + details.Text + Environment.NewLine +
                    T("Устройство может временно отключиться. Windows может запросить перезагрузку. После перезапуска откройте WSM для проверки активного INF.",
                      "The device may disconnect temporarily. Windows may request a restart. Reopen WSM after restarting to verify the active INF.");
                if (!Confirm(title,preview)) return;
                bool english = en;
                string ticket = DriverTicket.Key(item);
                ResetDriverPanel();
                RunAction(title,() => DriverCenter.Run("install",ticket,english));
            },true);
            install.IsEnabled = canChange;
            install.HorizontalAlignment = HorizontalAlignment.Left;
            install.Margin = new Thickness(0,9,0,0);
            panel.Children.Add(install);
        }
    }
}
