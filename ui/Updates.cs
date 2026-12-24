using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Wsm {
public partial class Shell {
    private bool checkingRelease;
    private string releaseStatus;
    private static readonly string InstallRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Windows Setup Manager");
    private static readonly string UpdateProgram=Path.Combine(InstallRoot,"Wsm.Update-"+ReleaseEngine.Version+".exe");
    private static bool HasUpdater {
        get {
            return String.Equals(typeof(Shell).Assembly.Location,Path.Combine(InstallRoot,"WindowsSetupManager.exe"),StringComparison.OrdinalIgnoreCase)
                && File.Exists(UpdateProgram);
        }
    }
    private static long UpdateSetting(string name) {
        long n;
        try {
            using(var key=Registry.CurrentUser.OpenSubKey(PrefKey))
                if(key!=null && Int64.TryParse(Convert.ToString(key.GetValue(name)),out n)) return n;
        } catch(Exception) {}
        return 0;
    }
    private int releaseChannelRevision;
    private void SetUpdateSetting(string name,long value) {
        try {
            using(var key=Registry.CurrentUser.CreateSubKey(PrefKey)) key.SetValue(name,value,RegistryValueKind.QWord);
            if(name=="Beta" || (name=="CheckDays" && value==0 && checkingRelease)) {
                releaseChannelRevision++;
                releaseStatus=null;
            }
        }
        catch(Exception e) { releaseStatus=e.Message; }
        if(current=="settings") Render();
    }
    internal void CheckAtStartup(object sender,EventArgs args) {
        ContentRendered-=CheckAtStartup;
        var now=DateTime.UtcNow;
        var next=ReleaseSchedule.Next(UpdateSetting("CheckDays"),
            UpdateSetting(ReleaseSchedule.Key(UpdateSetting("Beta")==1)),now);
        if(next.HasValue && next.Value<=now) CheckRelease(true);
    }
    private void UpdatePreferences() {
        var panel=new StackPanel();
        panel.Children.Add(Txt(T("Проверка GitHub Releases при запуске","Check GitHub Releases on startup"),16,Fg,true));
        var row=new WrapPanel();
        long days=UpdateSetting("CheckDays");
        bool beta=UpdateSetting("Beta")==1;
        row.Children.Add(Btn(T("Выкл.","Off"),()=>SetUpdateSetting("CheckDays",0),days==0));
        row.Children.Add(Btn(T("Раз в день","Daily"),()=>SetUpdateSetting("CheckDays",1),days==1));
        row.Children.Add(Btn(T("Раз в неделю","Weekly"),()=>SetUpdateSetting("CheckDays",7),days==7));
        panel.Children.Add(row);
        row=new WrapPanel();
        row.Children.Add(Btn(T("Стабильные","Stable"),()=>SetUpdateSetting("Beta",0),!beta));
        row.Children.Add(Btn(T("Включая beta и RC","Include beta and RC"),()=>SetUpdateSetting("Beta",1),beta));
        panel.Children.Add(row);
        row=new WrapPanel();
        panel.Children.Add(Txt(ReleaseSchedule.Describe(en,days,UpdateSetting(ReleaseSchedule.Key(beta)),DateTime.UtcNow),13,Muted,false));
        var check=Btn(T("Проверить обновления Winluma","Check for Winluma updates"),()=>CheckRelease(false),true);
        check.IsEnabled=!checkingRelease;
        row.Children.Add(check);
        if(HasUpdater && File.Exists(Path.Combine(InstallRoot,"Updates","transaction.txt")))
            row.Children.Add(Btn(T("Вернуть предыдущую версию","Restore previous version"),()=>StartUpdater(null),false));
        panel.Children.Add(row);
        if(!HasUpdater) panel.Children.Add(Txt(T("Для установки обновлений нужен подписанный Setup. Здесь доступна проверка версий.",
            "Installing updates requires signed Setup. Version checks are available here."),13,Muted,false));
        if(releaseStatus!=null) panel.Children.Add(Txt(releaseStatus,13,Muted,false));
        body.Children.Add(Surface(panel));
    }
    private bool IsCurrentReleaseCheck(int revision,bool beta,bool automatic) {
        return !closed && revision==releaseChannelRevision && beta==(UpdateSetting("Beta")==1)
            && (!automatic || UpdateSetting("CheckDays")!=0);
    }
    private async void CheckRelease(bool automatic) {
        if(checkingRelease) return;
        checkingRelease=true;
        int revision=releaseChannelRevision;
        bool english=en,beta=UpdateSetting("Beta")==1;
        releaseStatus=T("Проверка GitHub Releases…","Checking GitHub Releases…");
        if(current=="settings") Render();
        try {
            string target=null;
            string result=await Task.Run(()=>ReleaseEngine.Check(english,beta,out target));
            if(!IsCurrentReleaseCheck(revision,beta,automatic)) {
                releaseStatus=null;
                return;
            }
            releaseStatus=target==null?result:"Winluma "+target;
            SetUpdateSetting(ReleaseSchedule.Key(beta),DateTime.UtcNow.Ticks);
            if(target!=null || !automatic) {
                ReportDialog(T("Обновления Winluma","Winluma updates"),result);
                if(target!=null && HasUpdater && !closed) StartUpdater(target);
            }
        } catch(Exception e) {
            if(!IsCurrentReleaseCheck(revision,beta,automatic)) {
                releaseStatus=null;
                return;
            }
            releaseStatus=e.GetBaseException().Message;
            if(!closed && !automatic) MessageBox.Show(this,releaseStatus,Title,MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally { checkingRelease=false; if(!closed && current=="settings") Render(); }
    }
    private void StartUpdater(string target) {
        try {
            if(!HasUpdater) return;
            if(busy || maintenanceVerificationCancellation!=null || vendorBusy || driverSearchRunning || cleanupScan!=null) {
                MessageBox.Show(this,T("Дождитесь завершения операций.","Wait for operations to finish."),Title);
                return;
            }
            if(target!=null) ReleaseEngine.RequireVersion(target);
            string prompt=target==null?T("Восстановить предыдущую версию из проверенной копии?","Restore the previous version from the verified backup?"):
                T("Скачать, проверить и установить Winluma ","Download, verify and install Winluma ")+target+"?";
            if(!Confirm("Winluma",prompt+T("\nПрограмма закроется. Потребуются права администратора.","\nThe app will close. Administrator privileges are required."))) return;
            string command=(target==null?"restore -":"update "+target)+" "+Process.GetCurrentProcess().Id;
            using(var child=Process.Start(new ProcessStartInfo(UpdateProgram,command){UseShellExecute=true,Verb="runas",WorkingDirectory=InstallRoot})) {
                if(child!=null) Close();
            }
        } catch(Exception e) { MessageBox.Show(this,e.Message,Title); }
    }
}
}
