using System;
using System.Collections.Generic;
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
        private readonly HashSet<string> batchSelection=new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<UnifiedDriverOffer> externalBatchSelection=new HashSet<UnifiedDriverOffer>();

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
            panel.Children.Add(Txt(T("Обновление выбранных драйверов","Update selected drivers"),17,Fg,true));
            bool canChange = DriverCenter.Installed;
            if (!canChange) panel.Children.Add(Txt(DriverCenter.HostRequirement(en),13,Accent,false));

            if(driverSearchResult==null&&!driverSearchRunning&&driverCandidates==null)panel.Children.Add(Txt(T("Нажмите «Поиск», чтобы получить предложения обновления и совместимые пакеты.","Press Search to find update offers and compatible packages."),13,Muted,false));
            if (candidateError != null) panel.Children.Add(Txt(candidateError,13,Muted,false));
            var candidates=driverCandidates??new DriverCandidate[0];
            var external=EligibleBatchOffers();
            if(candidates.Length>0||external.Length>0)
                AddBatchSelector(panel,canChange&&!loadingCandidates&&!driverSearchRunning&&!vendorBusy&&!busy,candidates,external);
            else if(driverCandidates!=null||driverSearchResult!=null)
                panel.Children.Add(Txt(T("Подходящих пакетов для автоматического обновления не обнаружено.",
                    "No eligible packages for automatic updating were found."),13,Muted,false));
            if(candidates.Length>0)
            {
                var packageDetails=new StackPanel();AddCandidateSelector(packageDetails,canChange);
                panel.Children.Add(new Expander{Header=Txt(T("Сведения об отдельном пакете Driver Store","Single Driver Store package details"),14,Fg,true),Content=packageDetails,Foreground=Fg,Margin=new Thickness(0,8,0,0)});
            }
            body.Children.Add(Surface(panel));
            ExternalDriverOffers(canChange);
            VendorPanel();
            DriverTools();

            if (rollbackOptions != null || rollbackError != null){
                var verify=Btn(T("Проверить активные INF","Verify active INFs"),delegate{
                    if(loadingRollbacks)return;
                    rollbackError=null;rollbackOptions=null;FindRollbacks();RefreshDriverPanel();
                },false);
                verify.IsEnabled=!loadingRollbacks&&!driverSearchRunning&&!vendorBusy&&!loadingCandidates;
                verify.HorizontalAlignment=HorizontalAlignment.Left;body.Children.Add(verify);
            }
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
                if(!String.IsNullOrEmpty(record.ActiveInf)){
                    var active=Txt(T("Активный INF ","Active INF ")+record.ActiveInf,12,Muted,false);
                    AutomationProperties.SetName(active,record.Instance+" — "+active.Text);
                    rollback.Children.Add(active);
                }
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
                        "If the original package has been removed from the Driver Store, Winluma will check the backup and attempt to restore it.");
                    if (!PreviewConfirm(title,details,T("Восстановить исходный драйвер","Restore original driver"))) return;
                    bool english = en;
                    ResetDriverPanel();
                    RunAction(title,() => DriverCenter.Run("rollback",choice.Id.ToString("N"),english));
                },false);
                AutomationProperties.SetAutomationId(button,"DriverRollback."+choice.Id.ToString("N"));
                AutomationProperties.SetName(button,button.Content+" — "+choice.Instance);
                button.IsEnabled = canChange&&!loadingRollbacks&&!driverSearchRunning&&!vendorBusy&&!loadingCandidates;
                button.HorizontalAlignment = HorizontalAlignment.Left;
                rollback.Children.Add(button);
            }
            body.Children.Add(Surface(rollback));
        }

        private static string BatchInstance(object option)
        {
            var candidate=option as DriverCandidate;
            return candidate!=null?candidate.Instance:((UnifiedDriverOffer)option).Instance;
        }

        private bool BatchChecked(object option)
        {
            var candidate=option as DriverCandidate;
            return candidate!=null?batchSelection.Contains(DriverTicket.Key(candidate)):externalBatchSelection.Contains((UnifiedDriverOffer)option);
        }

        private void SetBatchChecked(object option,bool selected)
        {
            var candidate=option as DriverCandidate;
            if(candidate!=null){
                string key=DriverTicket.Key(candidate);
                if(selected)batchSelection.Add(key);else batchSelection.Remove(key);
            }else{
                var offer=(UnifiedDriverOffer)option;
                if(selected)externalBatchSelection.Add(offer);else externalBatchSelection.Remove(offer);
            }
        }

        private object[] SuggestedBatchOffers(UnifiedDriverOffer[] external,DriverCandidate[] confirmed)
        {
            // Do not guess between multiple external packages for the same device.
            var wua=external.Where(o=>o.Status=="wua").GroupBy(o=>o.Instance,StringComparer.OrdinalIgnoreCase)
                .Where(g=>g.Count()==1).Select(g=>(object)g.Single());
            var vendor=external.Where(o=>o.Status=="vendor").GroupBy(o=>o.Instance,StringComparer.OrdinalIgnoreCase)
                .Where(g=>g.Count()==1).Select(g=>(object)g.Single());
            var recommendations=wua.Concat(confirmed.Cast<object>()).Concat(vendor);
            return recommendations.GroupBy(BatchInstance,StringComparer.OrdinalIgnoreCase).Select(g=>g.First()).ToArray();
        }

        private string BindingStatus(DriverCandidate candidate)
        {
            return DriverTicket.ValidatedBinding(candidate)
                ? T("Установка проверена в VM","VM-tested installation")
                : T("Установка не проверена • только просмотр","Unverified installation • review only");
        }

        private void AddBatchSelector(StackPanel panel,bool canChange,DriverCandidate[] candidates,UnifiedDriverOffer[] external)
        {
            panel.Children.Add(Txt(T("Можно сравнить до 20 пакетов. Установка проверена только для перехода NetKVM 285 → 302 на VirtIO Net в Windows 11 сборки 26100. Внешние пакеты можно подготовить отдельно.",
                "Compare up to 20 packages. Only NetKVM 285 → 302 on VirtIO Net, Windows 11 build 26100, has passed the VM install test. Stage external packages separately."),13,Muted,false));
            var choices=ConfirmedDriverUpdates();
            var validated=candidates.Where(c=>DriverTicket.ValidatedBinding(c)).ToArray();
            if(validated.Length>0)choices=validated;
            var suggested=SuggestedBatchOffers(external,choices);
            // Local inventory is temporarily null while a separate Driver Store refresh
            // is running. Resolve retained tickets only once that refresh completes.
            if(driverCandidates!=null)batchSelection.IntersectWith(candidates.Select(DriverTicket.Key));
            externalBatchSelection.IntersectWith(external);
            if(external.Length>0&&suggested.Length>0){
                var choose=Btn(T("Отметить предложения для сравнения","Select offers for comparison"),()=>{
                    batchSelection.Clear();externalBatchSelection.Clear();
                    foreach(var option in suggested.Take(DriverBatch.Limit))SetBatchChecked(option,true);
                    RefreshDriverPanel();
                },false);
                choose.HorizontalAlignment=HorizontalAlignment.Left;choose.Margin=new Thickness(0,8,0,4);
                choose.IsEnabled=!loadingCandidates&&!driverSearchRunning&&!vendorBusy&&!busy;
                panel.Children.Add(choose);
                panel.Children.Add(Txt(T("Для сравнения приоритет у Windows Update, затем у локальных версий и предложений производителей. Подтверждение версии не гарантирует проверку установки.",
                    "Comparison prioritizes Windows Update, local versions, then manufacturer offers. A confirmed version alone does not qualify for installation."),12,Muted,false));
                if(suggested.Length>DriverBatch.Limit)panel.Children.Add(Txt(T("Будут отмечены первые 20 устройств.","The first 20 devices will be checked."),12,Muted,false));
            }
            if(choices.Length>0){
                var choose=Btn(validated.Length>0?T("Выбрать для установки","Select for installation"):T("Отметить новые версии для сравнения","Select newer versions for comparison"),()=>{
                    batchSelection.Clear();externalBatchSelection.Clear();
                    foreach(var candidate in choices.Take(DriverBatch.Limit))batchSelection.Add(DriverTicket.Key(candidate));
                    RefreshDriverPanel();
                },false);
                choose.HorizontalAlignment=HorizontalAlignment.Left;choose.Margin=new Thickness(0,8,0,4);
                choose.IsEnabled=!loadingCandidates&&!driverSearchRunning&&!vendorBusy&&!busy;
                panel.Children.Add(choose);
                if(choices.Length>DriverBatch.Limit)panel.Children.Add(Txt(T("Будут отмечены первые 20 устройств.","The first 20 devices will be checked."),12,Muted,false));
            }
            var checkedItems=new List<CheckBox>();
            var count=Txt("",13,Fg,true);
            count.Margin=new Thickness(0,8,0,3);
            var start=Btn(T("Сохранить копии и установить драйверы","Back up and install selected drivers"),delegate {
                var selected=checkedItems.Where(c=>c.IsChecked==true).Select(c=>c.Tag).ToArray();
                if(!canChange||selected.Any(x=>!DriverTicket.ValidatedBinding(x as DriverCandidate))||selected.Length==0||selected.Length>DriverBatch.Limit||
                    selected.Select(BatchInstance).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=selected.Length)return;
                RunMixedDriverBatch(selected.OfType<DriverCandidate>().ToArray(),selected.OfType<UnifiedDriverOffer>().ToArray());
            },true);
            start.Margin=new Thickness(0,6,0,7);
            var reason=Txt("",13,Accent,false);
            Action selectionChanged=()=>{
                int selected=checkedItems.Count(c=>c.IsChecked==true);
                var selectedDevices=new HashSet<string>(checkedItems.Where(c=>c.IsChecked==true).Select(c=>BatchInstance(c.Tag)),StringComparer.OrdinalIgnoreCase);
                count.Text=T("Выбрано ","Selected ")+selected+" / "+DriverBatch.Limit;
                if(selected>DriverBatch.Limit)count.Text+=T("  •  Снимите лишние отметки","  •  Uncheck excess packages");
                foreach(var check in checkedItems)
                    check.IsEnabled=check.IsChecked==true||selected<DriverBatch.Limit||selectedDevices.Contains(BatchInstance(check.Tag));
                int blocked=checkedItems.Count(c=>c.IsChecked==true&&!DriverTicket.ValidatedBinding(c.Tag as DriverCandidate));
                reason.Text=blocked>0?T("Только для сравнения — ","Comparison only — ")+blocked+
                    T(". Снимите эти отметки. Установить можно только проверенные на стенде версии.",". Uncheck these items. Only lab-tested versions can be installed."):"";
                reason.Visibility=blocked>0?Visibility.Visible:Visibility.Collapsed;
                start.IsEnabled=canChange&&selected>0&&selected<=DriverBatch.Limit&&selectedDevices.Count==selected&&blocked==0;
                start.Opacity=start.IsEnabled?1:0.5;
            };
            panel.Children.Add(count);
            panel.Children.Add(reason);
            panel.Children.Add(Txt(T("Для установки выберите только проверенные в VM пакеты. Winluma создаст резервную копию исходных драйверов. При сбое или перезагрузке очередь остановится.",
                "Select only VM-tested packages for installation. Updates start with original drivers backed up. Failure or restart stops the queue."),12,Muted,false));
            panel.Children.Add(start);
            Action<object,string,string> addOption=(option,label,guid)=>{
                var check=new CheckBox { IsChecked=BatchChecked(option), Content=Txt(label,13,Fg,false),
                    Tag=option,Foreground=Fg,Margin=new Thickness(0,5,0,0),ToolTip=DriverTicket.Risk(guid,en)};
                AutomationProperties.SetName(check,option is DriverCandidate?label:label+" — "+BatchInstance(option));
                check.Checked+=delegate {
                    var conflicts=checkedItems.Where(c=>!Object.ReferenceEquals(c,check)&&c.IsChecked==true&&
                        String.Equals(BatchInstance(c.Tag),BatchInstance(option),StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(checkedItems.Count(c=>c.IsChecked==true)-conflicts.Length>DriverBatch.Limit){check.IsChecked=false;return;}
                    foreach(var previous in conflicts)previous.IsChecked=false;
                    SetBatchChecked(option,true);selectionChanged();
                };
                check.Unchecked+=delegate {SetBatchChecked(option,false);selectionChanged();};
                checkedItems.Add(check);panel.Children.Add(check);
            };
            if(external.Length>0){
                panel.Children.Add(Txt(T("Внешние пакеты • установка не проверена","External packages • installation unverified"),15,Fg,true));
                foreach(var offer in external){
                    string label=offer.Device+"  •  "+offer.Source+"  •  "+offer.Title;
                    addOption(offer,label,offer.ClassGuid);
                }
            }
            if(candidates.Length>0){
                panel.Children.Add(Txt(T("Подготовленные пакеты Driver Store","Staged Driver Store packages"),15,Fg,true));
                foreach(var item in candidates){
                    string label=item.Name+"  •  "+item.CurrentVersion+" → "+item.Version+"  •  "+item.Inf+"  •  "+BindingStatus(item);
                    addOption(item,label+Environment.NewLine+item.Instance,item.ClassGuid);
                }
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
            var install = Btn(T("Установить выбранный пакет","Install selected package"),delegate {
                var row = select.SelectedItem as ComboBoxItem;
                if (row == null) return;
                var item = (DriverCandidate)row.Tag;
                if (!canChange || !DriverTicket.ValidatedBinding(item)) return;
                InstallSelectedDriver(item,details.Text);
            },true);
            select.SelectionChanged += delegate {
                var row = select.SelectedItem as ComboBoxItem;
                if (row == null) return;
                var item = (DriverCandidate)row.Tag;
                selectedTicket = DriverTicket.Key(item);
                install.IsEnabled = canChange && DriverTicket.ValidatedBinding(item);
                details.Text = BindingStatus(item) + Environment.NewLine + item.Instance + Environment.NewLine + item.CurrentInf + " → " + item.Inf + Environment.NewLine +
                    T("Поставщик","Provider") + "  " + item.Provider + "   ·   " + T("Версия","Version") + "  " + item.Version +
                    Environment.NewLine + T("Подписант","Signer") + "  " + item.Signer + "   ·   " + T("Ранг Windows","Windows rank") + "  0x" + item.Rank.ToString("X8")+Environment.NewLine+DriverTicket.Risk(item.ClassGuid,en);
            };
            select.SelectedIndex = selectedIndex;
            panel.Children.Add(select);
            panel.Children.Add(details);
            install.HorizontalAlignment = HorizontalAlignment.Left;
            install.Margin = new Thickness(0,9,0,0);
            panel.Children.Add(install);
        }

        private void InstallSelectedDriver(DriverCandidate item,string details)
        {
                var title = T("Установить драйвер?","Install driver?");
                string preview = item.Name + Environment.NewLine + details + Environment.NewLine +
                    T("Перед установкой подпись и совместимость будут повторно проверены, а исходный драйвер сохранён в резервной копии. Устройство может временно отключиться. Windows может запросить перезагрузку. После перезапуска откройте Winluma для проверки активного INF.",
                      "The signature and compatibility will be rechecked and the original driver backed up before installation. The device may disconnect temporarily. Windows may request a restart. Reopen Winluma after restarting to verify the active INF.");
                if (!PreviewConfirm(title,preview,T("Сохранить копию и установить","Back up and install"))) return;
                bool english = en;
                ResetDriverPanel();
                RunAction(title,() => DriverUpdatePreparation.Run(new[]{item},new UnifiedDriverOffer[0],english));
        }
    }
}
