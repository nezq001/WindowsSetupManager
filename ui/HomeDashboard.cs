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
        private string CountText(int? count){return count.HasValue?count.Value.ToString():T("Недоступно","Unavailable");}
        private string SecurityText(int? status){
            switch(status){case 0:return T("Исправно","Good");case 1:return T("Не отслеживается","Not monitored");case 2:return T("Требуется внимание","Attention required");case 3:return T("Отложено","Snoozed");default:return T("Недоступно","Unavailable");}
        }
        private async void RenderHomeAssessment(){
            var panel=new StackPanel();body.Children.Add(Surface(panel));var stamp=dates.ContainsKey(CacheKey())?dates[CacheKey()]:DateTime.Now;
            if(homeAssessmentTask==null||stamp!=homeScanStamp){
                CancelHomeAssessment();homeScanStamp=stamp;
                var cancel=new CancellationTokenSource();homeAssessmentCancellation=cancel;
                homeAssessmentTask=Task.Run(()=>SystemEngine.AssessHome(cancel.Token));
            }
            int token=revision;
            panel.Children.Add(Txt(T("Сводка состояния","System assessment"),21,Fg,true));
            panel.Children.Add(Txt(T("Уточняем локальные результаты…","Checking local results…"),13,Muted,false));
            var stop=Btn(T("Отменить проверку","Cancel assessment"),CancelHomeAssessment,false);panel.Children.Add(stop);
            try{
                var state=await homeAssessmentTask;
                if(closed||token!=revision||current!="home")return;
                panel.Children.Clear();
                panel.Children.Add(Txt(state.Windows??T("Windows • версия недоступна","Windows • version unavailable"),17,Fg,true));
                panel.Children.Add(Txt(T("Результаты локальной проверки","Local scan results"),13,Muted,false));
                AddAssessmentRow(panel,T("Драйверы","Drivers"),CountText(state.DevicesWithProblems)+" · "+T("проблемных устройств","devices with problems"),"drivers");
                AddAssessmentRow(panel,T("Состояние защиты","Windows security"),T("Антивирус: ","Antivirus: ")+SecurityText(state.AntivirusHealth)+" · "+T("Брандмауэр: ","Firewall: ")+SecurityText(state.FirewallHealth),"security");
                AddAssessmentRow(panel,T("Автозагрузка","Startup"),CountText(state.StartupEntries)+" · "+T("записей WMI","WMI entries"),"startup");
                AddAssessmentRow(panel,T("Накопители","Storage"),CountText(state.LowSpaceVolumes)+" / "+CountText(state.FixedVolumes)+" · "+T("томов со свободным местом менее 10%","volumes below 10% free space"),"storage");
                AddAssessmentRow(panel,T("Обновления","Updates"),CountText(state.CachedUpdates)+" · "+T("предложений в локальном кэше","offers in local cache"),"repair");
                var recommendation=Txt(T("Рекомендуемые действия","Recommended actions"),17,Fg,true);recommendation.Margin=new Thickness(0,14,0,4);panel.Children.Add(recommendation);
                int count=0;
                if(state.AntivirusHealth==2||state.FirewallHealth==2){count++;AddRecommendation(panel,T("Проверить защиту Windows","Review Windows security"),T("Служба безопасности сообщает о проблеме антивируса или брандмауэра. Просмотрите конкретный статус.","Windows Security reports an antivirus or firewall issue. Review the reported status."),"security");}
                if(state.DevicesWithProblems>0){count++;AddRecommendation(panel,T("Проверить проблемные устройства","Review device problems"),T("Устройства с кодом PnP, включая отсутствующие драйверы: ","Devices with PnP codes, including missing drivers: ")+CountText(state.MissingDrivers),"drivers");}
                if(state.LowSpaceVolumes>0){count++;AddRecommendation(panel,T("Освободить место на дисках","Review available storage"),T("Свободно менее 10% места на одном или нескольких томах. Просмотрите объёмы.","One or more volumes have less than 10% free space. Review volumes."),"storage");}
                if(state.CachedUpdates>0){count++;AddRecommendation(panel,T("Проверить обновления Windows","Review Windows updates"),T("Локальный кэш содержит предложения. Свежая проверка доступна по запросу.","Local cache contains offers. A fresh check is available on request."),"repair");}
                if(count==0)panel.Children.Add(Txt(T("Приоритетные проблемы по доступным показателям не выявлены. Другие проверки доступны в разделах программы.","No priority issues were detected in the available checks. Additional checks are available in each section."),13,Muted,false));
            }catch(OperationCanceledException){if(token==revision&&!closed){panel.Children.Clear();panel.Children.Add(Txt(T("Проверка отменена. Нажмите «Проверить компьютер», чтобы повторить.","Assessment cancelled. Select Check computer to retry."),13,Muted,false));}}
            catch(Exception e){if(token==revision&&!closed){panel.Children.Remove(stop);panel.Children.Add(Txt(e.GetBaseException().Message,13,Muted,false));}}
        }
        private void AddAssessmentRow(Panel panel,string title,string detail,string page){
            var row=new DockPanel{Margin=new Thickness(0,8,0,0),LastChildFill=true};
            var open=Btn(T("Подробнее","Details")+"  ›",()=>Go(page),false);DockPanel.SetDock(open,Dock.Right);row.Children.Add(open);
            var text=new StackPanel();text.Children.Add(Txt(title,14,Fg,true));text.Children.Add(Txt(detail,12,Muted,false));row.Children.Add(text);
            panel.Children.Add(new Border{Child=row,BorderBrush=Line,BorderThickness=new Thickness(0,1,0,0)});
        }
        private void AddRecommendation(Panel panel,string title,string detail,string page){
            AddAssessmentRow(panel,title,detail+"  •  "+T("Проверка и просмотр, низкий риск.","Review only, low risk."),page);
        }
    }
}
