using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Wsm
{
    // Input is the immutable identity of an offer, never a file path, URL or command.
    internal static class DriverStage
    {
        internal static bool ValidOffer(string key)
        {
            Guid id; int rev;
            var a=key.Split('.');
            return a.Length==2 && Guid.TryParseExact(a[0],"D",out id) && Int32.TryParse(a[1],NumberStyles.None,CultureInfo.InvariantCulture,out rev)
                && key==id.ToString("D")+"."+rev.ToString(CultureInfo.InvariantCulture);
        }

        private static bool Present(string hardwareId,string deviceClass)
        {
            using(var query=new ManagementObjectSearcher(@"root\cimv2","SELECT DeviceID,HardwareID,CompatibleID,PNPClass FROM Win32_PnPEntity WHERE Present=True"))
            using(var devices=query.Get())
                foreach(ManagementObject device in devices) using(device) {
                    if(!String.Equals(device["PNPClass"] as string,deviceClass,StringComparison.OrdinalIgnoreCase)) continue;
                    if(String.Equals(deviceClass,"System",StringComparison.OrdinalIgnoreCase) &&
                       !DriverTicket.IsChipset(device["DeviceID"] as string??"",device["CompatibleID"] as string[]??new string[0])) continue;
                    foreach(var property in new[]{"HardwareID","CompatibleID"})
                        if(((device[property] as string[])??new string[0]).Contains(hardwareId,StringComparer.OrdinalIgnoreCase)) return true;
                }
            return false;
        }

        internal static void Run(string key)
        {
            if(!ValidOffer(key)) throw new ArgumentException("Invalid update identity.");
            var parts=key.Split('.');
            dynamic session=Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session",true));
            session.ClientApplicationID="Windows Setup Manager Driver Center";
            dynamic search=session.CreateUpdateSearcher();
            string criteria="IsInstalled=0 and IsHidden=0 and Type='Driver' and UpdateID='"+parts[0]+"' and RevisionNumber="+parts[1];
            dynamic result=search.Search(criteria);
            if((int)result.ResultCode!=2 || (int)result.Updates.Count!=1) throw new InvalidOperationException("Windows Update: предложение изменилось / offer changed.");
            dynamic offer=result.Updates.Item(0);
            string cls=(string)offer.DriverClass, hw=(string)offer.DriverHardwareID;
            if((int)offer.Type!=2 || !String.Equals((string)offer.Identity.UpdateID,parts[0],StringComparison.OrdinalIgnoreCase) ||
                (int)offer.Identity.RevisionNumber!=Int32.Parse(parts[1],CultureInfo.InvariantCulture) || !DriverTicket.CanStageClass(cls) ||
                String.IsNullOrWhiteSpace(hw) || !Present(hw,cls) || (int)offer.BundledUpdates.Count!=0)
                throw new InvalidOperationException("Неподдерживаемый пакет / unsupported driver package.");
            DriverHost.Confirm(DriverHost.T("Скачать это предложение Windows Update и добавить пакет в Driver Store?",
                "Download this Windows Update offer and stage its package in Driver Store?")+"\n\n"+(string)offer.Title+"\n"+hw+"\n"+key+"\n\n"+
                DriverHost.T("Устройство выбирается отдельно после подготовки пакета.","Select the device separately after staging."));
            if(!(bool)offer.EulaAccepted) {
                string terms=(string)offer.EulaText;
                if(String.IsNullOrWhiteSpace(terms) || !AcceptTerms(terms)) throw new OperationCanceledException();
                offer.AcceptEula();
            }
            if(!(bool)offer.IsDownloaded) {
                dynamic collection=Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl",true));
                collection.Add(offer);
                dynamic downloader=session.CreateUpdateDownloader(); downloader.Updates=collection;
                dynamic downloaded=downloader.Download();
                if((int)downloaded.ResultCode!=2 || (int)downloaded.GetUpdateResult(0).ResultCode!=2 || !(bool)offer.IsDownloaded)
                    throw new IOException("Windows Update download failed.");
            }
            string work=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"stage-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try {
                offer.CopyFromCache(work,false);
                string[] cabs=Directory.GetFiles(work,"*.cab",SearchOption.TopDirectoryOnly);
                foreach(string cab in cabs) Cabinet.Extract(cab,Directory.CreateDirectory(Path.Combine(work,Guid.NewGuid().ToString("N"))).FullName);
                string inf=VerifyPackage(work,cls,hw);
                if(!Present(hw,cls)) throw new InvalidOperationException("Device no longer present.");
                string utility=Path.Combine(Environment.SystemDirectory,"pnputil.exe");
                using(var process=Process.Start(new ProcessStartInfo(utility,"/add-driver \""+inf+"\"")
                    {UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory,CreateNoWindow=true})) {
                    process.WaitForExit(); if(process.ExitCode!=0) throw new Win32Exception(process.ExitCode,"PnPUtil could not stage the package ("+process.ExitCode+").");
                }
            } finally {Directory.Delete(work,true);}
        }
        internal static string VerifyPackage(string work,string cls,string hardwareId)
        {
            string[] infs=Directory.GetFiles(work,"*.inf",SearchOption.AllDirectories);
            if(infs.Length!=1) throw new InvalidDataException("Требуется один INF / expected one INF in this driver package.");
            string inf=infs[0];
            var className=new StringBuilder(256);
            Guid classId; uint size;
            if(!SetupDiGetINFClassW(inf,out classId,className,(uint)className.Capacity,out size) ||
               !String.Equals(className.ToString(),cls,StringComparison.OrdinalIgnoreCase) || !AllowedClassId(classId))
                throw new InvalidDataException("INF class differs from the approved offer.");
            var signer=new Signer(); signer.Size=Marshal.SizeOf(typeof(Signer));
            if(!SetupVerifyInfFileW(inf,IntPtr.Zero,ref signer) || String.IsNullOrWhiteSpace(signer.SignerName))
                throw new InvalidDataException("Windows could not verify the INF catalog signature.");
            if(!InfModels.Supports(inf,hardwareId)) throw new InvalidDataException("Hardware ID missing in the INF model section for this Windows version.");
            return inf;
        }
        private static bool AcceptTerms(string terms)
        {
            using(var form=new System.Windows.Forms.Form {Text="Windows Update • License", Width=650,Height=460,StartPosition=System.Windows.Forms.FormStartPosition.CenterScreen}){
                var body=new System.Windows.Forms.TextBox {Multiline=true,ReadOnly=true,Text=terms, Dock=System.Windows.Forms.DockStyle.Fill,ScrollBars=System.Windows.Forms.ScrollBars.Vertical};
                var accept=new System.Windows.Forms.Button {Text=DriverHost.T("Принимаю","Accept"),Dock=System.Windows.Forms.DockStyle.Bottom,DialogResult=System.Windows.Forms.DialogResult.Yes};
                var cancel=new System.Windows.Forms.Button {Text=DriverHost.T("Отмена","Cancel"),Dock=System.Windows.Forms.DockStyle.Bottom,DialogResult=System.Windows.Forms.DialogResult.Cancel};
                form.Controls.Add(body);form.Controls.Add(accept);form.Controls.Add(cancel);form.CancelButton=cancel;
                return form.ShowDialog()==System.Windows.Forms.DialogResult.Yes;
            }
        }
        private static bool AllowedClassId(Guid g)
        {
            return DriverTicket.CanStageClass(DriverTicket.ClassName(g.ToString("D")));
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Signer {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Catalog;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string SignerName;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Version;
            public uint Score;
        }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupDiGetINFClassW(string file,out Guid id,StringBuilder name,uint capacity,out uint required);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SetupVerifyInfFileW(string file,IntPtr platform,ref Signer info);
    }
}
