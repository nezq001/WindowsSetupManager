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
        private readonly System.Collections.Generic.HashSet<string> batchSelection=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);

        private void ResetDriverPanel()
        {
            driverRevision++;
            ResetDriverSearch();
            driverCandidates = null;
            rollbackOptions = null;
            candidateError = rollbackError = selectedTicket = null;
            batchSelection.Clear();
            loadingCandidates = loadingRollbacks = false;
        }

        private void RefreshDriverPanel()
        {
            if (!closed && !busy && current == "drivers" && String.IsNullOrWhiteSpace(search.Text)) Render();
        }

        private async void ScanDriverStore()
        {
            if (loadingCandidates||driverSearchRunning) return;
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
                if (token == driverRevision) { driverCandidates = candidates; batchSelection.IntersectWith(candidates.Select(DriverTicket.Key)); }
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
                var options = await Task.Run(() => DriverJournal.Records().Where(x => x.RollbackAvailable ||
                    (x.BackupId.HasValue && x.Status!="Superseded")).ToArray());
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
            DriverSearchHeader();
            var panel = new StackPanel();
            panel.Children.Add(Txt(T("Совместимые пакеты в Driver Store","Compatible packages in Driver Store"),17,Fg,true));
            panel.Children.Add(Txt(T("Выберите совместимый подписанный INF для конкретного устройства. Поиск проверяет пакеты, уже сохранённые Windows.",
                "Choose a compatible signed INF for one device. The search examines packages already staged by Windows."),13,Muted,false));
            bool canChange = DriverCenter.Installed;
            if (!canChange) panel.Children.Add(Txt(DriverCenter.HostRequirement(en),13,Accent,false));

            if(driverSearchResult==null&&!driverSearchRunning)panel.Children.Add(Txt(T("Нажмите «Поиск», чтобы получить список совместимых пакетов.","Press Search to list eligible packages."),13,Muted,false));
            if (candidateError != null) panel.Children.Add(Txt(candidateError,13,Muted,false));
            if (driverCandidates != null)
            {
                if (driverCandidates.Length == 0) panel.Children.Add(Txt(T(
                    "Подходящих альтернатив текущим драйверам не обнаружено.",
                    "No eligible alternative to a currently active driver was found."),13,Muted,false));
                else {
                    AddBatchSelector(panel,canChange);
                    var packageDetails=new StackPanel();AddCandidateSelector(packageDetails,canChange);
                    panel.Children.Add(new Expander{Header=Txt(T("Сведения об отдельном пакете","Single-package details"),14,Fg,true),Content=packageDetails,Foreground=Fg,Margin=new Thickness(0,8,0,0)});
                }
            }
            body.Children.Add(Surface(panel));
            ExternalDriverOffers(canChange);
            VendorPanel();
            DriverTools();

            if (rollbackOptions == null && !loadingRollbacks && rollbackError == null) FindRollbacks();
            if (rollbackError != null) body.Children.Add(Surface(Txt(T("Откат недоступен: ","Rollback unavailable: ") + rollbackError,13,Muted,false)));
            if (rollbackOptions == null || rollbackOptions.Length == 0) return;
            var rollback = new StackPanel();
            rollback.Children.Add(Txt(T("История обновлений и откат","Update history and rollback"),16,Fg,true));
            foreach (var record in rollbackOptions)
            {
                var choice = record;
                string restoredInf=String.IsNullOrEmpty(record.RestoredInf)?record.BeforeInf:record.RestoredInf;
                string transition = record.TargetInf + " → " + restoredInf;
                rollback.Children.Add(Txt(record.Selection.Name + Environment.NewLine + record.Instance + Environment.NewLine + transition,13,Fg,true));
                rollback.Children.Add(Txt(DriverJournal.Describe(record.Status,en),13,Muted,false));
                if(!String.IsNullOrEmpty(record.ActiveInf))rollback.Children.Add(Txt(T("Активный INF ","Active INF ")+record.ActiveInf,12,Muted,false));
                if(record.BackupId.HasValue)
                    rollback.Children.Add(Txt(T("Резервная копия","Backup") + Environment.NewLine +
                        System.IO.Path.Combine(DriverCenter.BackupRoot,record.BackupId.Value.ToString("N")),12,Muted,false));
                if(!String.IsNullOrEmpty(record.Error))rollback.Children.Add(Txt(record.Error,12,Muted,false));
                if(!String.IsNullOrEmpty(record.ObservationError))rollback.Children.Add(Txt(record.ObservationError,12,Muted,false));
                if(!record.RollbackAvailable)continue;
                var button = Btn(T("Откатить драйвер","Roll back driver"),delegate {
                    var title = T("Откат драйвера","Driver rollback");
                    var details = choice.Instance + Environment.NewLine + transition + Environment.NewLine +
                        T("Windows повторно проверит устройство и исходный пакет. Может потребоваться перезагрузка.",
                          "Windows will check the device and original package again. A restart may be required.");
                    if(choice.BackupId.HasValue)details+=Environment.NewLine+T("Если исходный пакет удалён из Driver Store, программа проверит резервную копию и попробует восстановить его.",
                        "If the original package has been removed from the Driver Store, WSM will check the backup and attempt to restore it.");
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

        private void AddBatchSelector(StackPanel panel,bool canChange)
        {
            panel.Children.Add(Txt(T("Пакетное обновление с резервной копией","Batch update with backup"),16,Fg,true));
            panel.Children.Add(Txt(T("Отметьте по одному совместимому пакету для каждого устройства (до 20). Предложения внешних источников сначала подготовьте в Driver Store.",
                "Check one compatible package per device (up to 20). Prepare external offers in the Driver Store first."),13,Muted,false));
            var choices=ConfirmedDriverUpdates();
            if(choices.Length>0){
                var choose=Btn(T("Выбрать проверенные обновления","Select confirmed updates"),()=>{
                    batchSelection.Clear();
                    foreach(var candidate in choices.Take(DriverBatch.Limit))batchSelection.Add(DriverTicket.Key(candidate));
                    RefreshDriverPanel();
                },false);
                choose.HorizontalAlignment=HorizontalAlignment.Left;choose.Margin=new Thickness(0,8,0,4);
                panel.Children.Add(choose);
                if(choices.Length>DriverBatch.Limit)panel.Children.Add(Txt(T("Будут отмечены первые 20 устройств.","The first 20 devices will be checked."),12,Muted,false));
            }
            var checkedItems=new System.Collections.Generic.List<CheckBox>();
            var count=Txt("",13,Fg,true);
            count.Margin=new Thickness(0,8,0,3);
            var start=Btn(T("Проверить, сохранить и обновить выбранные","Verify, back up and update selected"),delegate {
                var selected=checkedItems.Where(c=>c.IsChecked==true).Select(c=>(DriverCandidate)c.Tag).ToArray();
                if(!canChange||selected.Length==0||selected.Length>DriverBatch.Limit||
                    selected.Select(c=>c.Instance).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=selected.Length)return;
                var title=T("План обновления выбранных драйверов","Selected driver update plan");
                string summary=T("Будут повторно проверены подписи, совместимость, ранг и исходные INF всех выбранных устройств. До первого обновления будет создана и проверена резервная копия исходных пакетов.",
                    "Signatures, compatibility, rank and original INFs will be rechecked for all selected devices. A backup of the original packages will be created and verified before the first update.")+
                    Environment.NewLine+Environment.NewLine+T("Папка резервных копий (для крупных драйверов может потребоваться несколько ГБ)","Backup folder (large drivers may require several GB)")+Environment.NewLine+DriverCenter.BackupRoot+
                    Environment.NewLine+Environment.NewLine+T("Устройств выбрано ","Devices selected ")+selected.Length+
                    Environment.NewLine+Environment.NewLine+String.Join(Environment.NewLine+Environment.NewLine,selected.Select(c=>c.Name+" • "+c.Instance+Environment.NewLine+
                        c.CurrentInf+" ("+c.CurrentVersion+") → "+c.Inf+" ("+c.Version+")"+Environment.NewLine+
                        c.Provider+" • "+c.Signer+Environment.NewLine+DriverTicket.Risk(c.ClassGuid,en)))+
                    Environment.NewLine+Environment.NewLine+T("Windows запросит права администратора. При сбое, отмене, неподтверждённом результате или необходимости перезагрузки очередь остановится. Проверьте журнал; для успешно обновлённых устройств доступен откат.",
                        "Windows will request administrator approval. Processing stops on failure, cancellation, an unverified result or a required restart. Review the journal for rollback of completed device updates.");
                if(!PreviewConfirm(title,summary,T("Начать проверку и обновление","Start verification and update")))return;
                string tickets=String.Join(",",selected.Select(DriverTicket.Key));bool english=en;
                ResetDriverPanel();RunAction(title,()=>DriverCenter.Run("batch-backup",tickets,english));
            },true);
            start.Margin=new Thickness(0,6,0,7);
            Action selectionChanged=()=>{
                int selected=checkedItems.Count(c=>c.IsChecked==true);
                count.Text=T("Выбрано ","Selected ")+selected+" / "+DriverBatch.Limit;
                if(selected>DriverBatch.Limit)count.Text+=T("  •  Снимите лишние отметки","  •  Uncheck excess packages");
                start.IsEnabled=canChange&&selected>0&&selected<=DriverBatch.Limit;
                start.Opacity=start.IsEnabled?1:0.5;
            };
            panel.Children.Add(count);
            panel.Children.Add(Txt(T("До обновления проверим все выбранные пакеты и сохраним резервную копию исходных драйверов. При ошибке или перезагрузке очередь остановится.",
                "All selected packages will be checked and the original drivers backed up before updating. The queue stops on failure or restart."),12,Muted,false));
            panel.Children.Add(start);
            foreach(var item in driverCandidates) {
                string key=DriverTicket.Key(item);
                var label=item.Name+"  •  Driver Store  •  "+DriverStatus(UnifiedDriverScan.Newer(item)?"update":"alternate")+Environment.NewLine+
                    (String.IsNullOrWhiteSpace(item.CurrentVersion)?"":item.CurrentVersion+"  ") + item.CurrentInf+" → "+item.Inf+"  "+item.Version;
                var check=new CheckBox { IsChecked=batchSelection.Contains(key), Content=Txt(label,13,Fg,false),
                    Tag=item,Foreground=Fg,Margin=new Thickness(0,5,0,0),ToolTip=DriverTicket.Risk(item.ClassGuid,en)};
                check.Checked+=delegate {
                    foreach(var previous in checkedItems.Where(c=>!Object.ReferenceEquals(c,check)&&c.IsChecked==true&&
                        String.Equals(((DriverCandidate)c.Tag).Instance,item.Instance,StringComparison.OrdinalIgnoreCase)).ToArray())previous.IsChecked=false;
                    batchSelection.Add(key);selectionChanged();
                };
                check.Unchecked+=delegate {batchSelection.Remove(key);selectionChanged();};
                checkedItems.Add(check);panel.Children.Add(check);
            }
            selectionChanged();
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
                    Environment.NewLine + T("Подписант","Signer") + "  " + item.Signer + "   ·   " + T("Ранг Windows","Windows rank") + "  0x" + item.Rank.ToString("X8")+Environment.NewLine+DriverTicket.Risk(item.ClassGuid,en);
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
                    T("Перед установкой подпись и совместимость будут повторно проверены, а исходный драйвер сохранён в резервной копии. Устройство может временно отключиться. Windows может запросить перезагрузку. После перезапуска откройте WSM для проверки активного INF.",
                      "The signature and compatibility will be rechecked and the original driver backed up before installation. The device may disconnect temporarily. Windows may request a restart. Reopen WSM after restarting to verify the active INF.");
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
