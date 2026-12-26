using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private DateTime homeScanStamp;
        private Task<HomeAssessment> homeAssessmentTask;
        private CancellationTokenSource homeAssessmentCancellation;
        private void CancelHomeAssessment(){if(homeAssessmentCancellation!=null)homeAssessmentCancellation.Cancel();}
        private void ResetHomeAssessment(){CancelHomeAssessment();homeAssessmentTask=null;}
        private int homeStage;
        private Button HomeRetry(){
            return Btn(T("Повторить проверку","Scan again"),delegate{
                cache.Remove(CacheKey());dates.Remove(CacheKey());ResetHomeAssessment();Render();
            },true);
        }
        private string CountText(int? count){return count.HasValue?count.Value.ToString():T("Недоступно","Unavailable");}
        private string SecurityText(int? status){
            switch(status){case 0:return T("Исправно","Good");case 1:return T("Не отслеживается","Not monitored");case 2:return T("Требуется внимание","Attention required");case 3:return T("Отложено","Snoozed");default:return T("Недоступно","Unavailable");}
        }
        private async void RenderHomeAssessment(){
            var panel=new StackPanel();body.Children.Add(panel);
            var stamp=dates[CacheKey()];
            if(homeAssessmentTask==null||stamp!=homeScanStamp){
                CancelHomeAssessment();homeScanStamp=stamp;homeStage=0;
                var cancel=new CancellationTokenSource();homeAssessmentCancellation=cancel;
                homeAssessmentTask=Task.Run(()=>SystemEngine.AssessHome(cancel.Token,
                    i=>{if(!cancel.IsCancellationRequested)Interlocked.Exchange(ref homeStage,i);}));
            }
            int token=revision;
            var stage=Txt("",15,Fg,true);
            string[] steps=en?new[]{"Windows","Device status","Startup","Storage","Windows security","System events","Windows apps","Windows Update cache"}:
                new[]{"Windows","Состояние устройств","Автозагрузка","Накопители","Защита Windows","Системные события","Приложения Windows","Кэш Windows Update"};
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(200)};
            timer.Tick+=delegate{
                if(token!=revision||closed){timer.Stop();return;}
                stage.Text=T("Локальная проверка · ","Local scan · ")+steps[Volatile.Read(ref homeStage)];
            };
            if(!homeAssessmentTask.IsCompleted){
                panel.Children.Add(BrandDesign.Scanner(Accent,Line,Tint));
                panel.Children.Add(stage);timer.Start();
                Button cancelButton=null;
                cancelButton=Btn(T("Отменить проверку","Cancel assessment"),delegate{
                    CancelHomeAssessment();timer.Stop();cancelButton.IsEnabled=false;
                    stage.Text=T("Отмена запрошена. Ожидаем ответа Windows.","Cancellation requested. Waiting for Windows.");
                },false);
                cancelButton.HorizontalAlignment=HorizontalAlignment.Left;panel.Children.Add(cancelButton);
                UpdateStatus();
            }
            try{
                var state=await homeAssessmentTask;
                if(closed||token!=revision||current!="home")return;
                panel.Children.Clear();ShowHomeState(panel,state);
            }catch(OperationCanceledException){
                if(token==revision&&!closed){panel.Children.Clear();panel.Children.Add(Txt(T("Проверка отменена.","Scan cancelled."),14,Muted,false));panel.Children.Add(HomeRetry());}
            }catch(Exception e){
                if(token==revision&&!closed){panel.Children.Clear();panel.Children.Add(Txt(e.GetBaseException().Message,14,Muted,false));panel.Children.Add(HomeRetry());}
            }finally{timer.Stop();if(!closed&&token==revision)UpdateStatus();}
        }
        private void ShowHomeState(Panel panel,HomeAssessment state){
            var heading=new DockPanel();
            var retry=HomeRetry();retry.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(retry,Dock.Right);heading.Children.Add(retry);
            var description=new StackPanel();
            description.Children.Add(Txt(T("Результаты локальной проверки","Local scan results"),13,Accent,true));
            if(!String.IsNullOrWhiteSpace(state.Windows))description.Children.Add(Txt(state.Windows,13,Muted,false));
            string status=state.Incomplete?T("Проверка завершена частично","Some checks are unavailable"):
                T("Локальная проверка завершена","Local scan complete");
            description.Children.Add(Txt(status,19,Fg,true));
            string attention=state.AttentionCount>0?T("Разделов с проблемами — ","Areas needing attention — ")+state.AttentionCount:
                state.Incomplete?T("Недостаточно данных для полной оценки.","Insufficient data for a complete assessment."):
                T("Срочных проблем по этим показателям нет.","No urgent issues in these checks.");
            description.Children.Add(Txt(attention,14,Fg,false));
            heading.Children.Add(description);panel.Children.Add(Surface(heading));

            var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,0,-10,0)};
            grid.SizeChanged+=delegate{int columns=grid.ActualWidth>=930?3:grid.ActualWidth>=590?2:1;if(grid.Columns!=columns)grid.Columns=columns;};
            panel.Children.Add(grid);
            string devices=T("Проблемных устройств — ","Devices with problems — ")+CountText(state.DevicesWithProblems)+
                T(" · без драйвера — "," · missing drivers — ")+CountText(state.MissingDrivers);
            string driverStatus=driverSearchRunning?T("Идёт поиск…","Searching…"):
                driverSearchResult==null?T("Нет результатов онлайн-поиска","No online search results"):
                T("Подтверждено локально — ","Confirmed locally — ")+ConfirmedDriverUpdates().Length+
                (driverSearchResult.Errors.Length>0?T(" · неполный поиск"," · partial search"):"");
            HomeTile(grid,"drivers",devices+"\n"+driverStatus,T("Открыть драйверы","Review drivers"),state.DevicesWithProblems>0);
            HomeTile(grid,"optimization",T("Профиль для сравнения · ","Compare profile · ")+PresetLabel(welcomeScenario),T("Выбрать профиль","Choose profile"),false);
            HomeTile(grid,"tweaks",T("Проводник, интерфейс и конфиденциальность","Explorer, interface and privacy"),T("Настроить","Customize"),false);
            HomeTile(grid,"startup",T("Записи автозагрузки — ","Startup entries — ")+CountText(state.StartupEntries),T("Управлять","Manage"),false);
            HomeTile(grid,"storage",(state.FreeGiB.HasValue?state.FreeGiB.Value.ToString("N1")+T(" ГиБ свободно"," GiB free"):CountText(null))+
                T("\nТомов со свободным местом менее 10% — ","\nVolumes below 10% free — ")+CountText(state.LowSpaceVolumes),T("Проверить диски","Check storage"),state.LowSpaceVolumes>0);
            HomeTile(grid,"apps",T("Можно удалить для текущей учётной записи — ","Removable for this account — ")+CountText(state.OptionalApps),T("Открыть список","Review apps"),false);
            var more=new WrapPanel();
            more.Children.Add(Btn(T("Установить программы","Install software"),()=>Go("software"),false));
            more.Children.Add(Btn(T("История и восстановление","History and recovery"),()=>Go("recovery"),false));
            var online=Btn(T("Поиск драйверов в интернете","Check drivers online"),delegate{Go("drivers");SearchDrivers();},false);
            online.IsEnabled=!driverSearchRunning&&!loadingCandidates&&!vendorBusy&&batchSelection.Count==0&&externalBatchSelection.Count==0;
            more.Children.Add(online);
            panel.Children.Add(more);
            var review=new StackPanel();
            review.Children.Add(Txt(T("Рекомендуемые действия","Recommended actions"),17,Fg,true));
            if(state.AntivirusHealth>0||state.FirewallHealth>0)HomeLink(review,"security",T("Проверить защиту","Check protection"),SecuritySummary(state));
            if(state.DevicesWithProblems>0)HomeLink(review,"drivers",T("Проверить устройства","Review devices"),devices);
            if(state.LowSpaceVolumes>0)HomeLink(review,"storage",T("Оценить очистку","Preview cleanup"),T("Свободно менее 10% на томах — ","Volumes below 10% free — ")+state.LowSpaceVolumes);
            if(state.RecentErrors>0)HomeLink(review,"diagnostics",T("Посмотреть события","Review events"),T("Ошибки и критические события за сутки — ","Errors and critical events in 24h — ")+state.RecentErrors+(state.RecentErrors==100?"+":""));
            if(state.CachedUpdates>0)HomeLink(review,"repair",T("Проверить обновления","Review updates"),T("Предложений в кэше — ","Offers in local cache — ")+state.CachedUpdates);
            if((!state.AntivirusHealth.HasValue||!state.FirewallHealth.HasValue)&&!(state.AntivirusHealth>0||state.FirewallHealth>0))
                HomeLink(review,"security",T("Уточнить состояние защиты","Check protection status"),T("Не все данные о защите доступны.","Some protection data is unavailable."));
            if(review.Children.Count==1)review.Children.Add(Txt(T("Нет подтверждённых рекомендаций.","No confirmed recommendations."),13,Muted,false));
            review.Children.Add(Txt(SecuritySummary(state),13,Muted,false));
            review.Children.Add(Txt(T("Обновления в локальном кэше — ","Updates in local cache — ")+CountText(state.CachedUpdates)+
                T(" · события за сутки — "," · events in 24h — ")+CountText(state.RecentErrors)+(state.RecentErrors==100?"+":""),13,Muted,false));
            panel.Children.Add(Surface(review));
        }
        private string SecuritySummary(HomeAssessment state){
            return T("Антивирус · ","Antivirus · ")+SecurityText(state.AntivirusHealth)+T("   Брандмауэр · ","   Firewall · ")+SecurityText(state.FirewallHealth);
        }
        private Button HomeAction(string page,string action){
            var button=Btn(action,()=>Go(page),false);
            System.Windows.Automation.AutomationProperties.SetName(button,Label(pages.First(p=>p.Id==page))+" — "+action);
            return button;
        }
        private void HomeTile(Panel grid,string page,string detail,string action,bool alert){
            var section=pages.First(p=>p.Id==page);
            var contents=new DockPanel();
            var title=new StackPanel{Orientation=Orientation.Horizontal};
            var glyph=Txt(section.Glyph,16,Accent,false);glyph.FontFamily=new System.Windows.Media.FontFamily("Segoe MDL2 Assets");
            glyph.Margin=new Thickness(0,0,9,0);title.Children.Add(glyph);
            title.Children.Add(Txt(Label(section),16,Fg,true));DockPanel.SetDock(title,Dock.Top);contents.Children.Add(title);
            var open=HomeAction(page,action);open.HorizontalAlignment=HorizontalAlignment.Left;open.Margin=new Thickness(0,8,0,0);
            DockPanel.SetDock(open,Dock.Bottom);contents.Children.Add(open);
            var info=Txt(detail,13,alert?Fg:Muted,false);info.Margin=new Thickness(0,6,0,0);contents.Children.Add(info);
            var card=Surface(contents);card.Margin=new Thickness(0,0,10,10);if(alert)card.BorderBrush=C("#E4AC67","#975219");
            grid.Children.Add(card);
        }
        private void HomeLink(Panel parent,string page,string action,string detail){
            var row=new DockPanel{Margin=new Thickness(0,8,0,0)};
            var open=HomeAction(page,action);DockPanel.SetDock(open,Dock.Right);row.Children.Add(open);
            row.Children.Add(Txt(detail,13,Fg,false));parent.Children.Add(row);
        }
    }
}
