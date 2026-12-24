using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Wsm
{
    internal static class UpdateHost
    {
        internal const string Setup="Winluma-Setup-x64.exe";
        internal const string Manifest="release-manifest.p7m";
        internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Windows Setup Manager");
        internal static readonly string Cache=Path.Combine(Root,"Updates");
        private static readonly string App=Path.Combine(Root,"WindowsSetupManager.exe");
        private static readonly string State=Path.Combine(Cache,"transaction.txt");

        private static string Digest(byte[] bytes)
        {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }

        internal static string ManifestHash(byte[] encoded,string version,out long size)
        {
            ReleaseEngine.RequireVersion(version);
            if(encoded.Length>131072) throw new InvalidDataException("Manifest too large.");
            var cms=new SignedCms();
            cms.Decode(encoded);
            if(cms.Detached || cms.SignerInfos.Count!=1) throw new InvalidDataException("Expected one CMS signer.");
            var signer=cms.SignerInfos[0];
            if(signer.Certificate==null || Digest(signer.Certificate.RawData)!=UpdatePins.Manifest ||
               signer.DigestAlgorithm.Value!="2.16.840.1.101.3.4.2.1")
                throw new InvalidDataException("Unexpected release signer or digest.");
            try { cms.CheckSignature(true); }
            catch(CryptographicException) { throw new InvalidDataException("Invalid manifest signature."); }
            string json=new UTF8Encoding(false,true).GetString(cms.ContentInfo.Content);
            string prefix="{\"schema\":1,\"version\":\""+version+"\",\"architecture\":\"x64\",\"assets\":[{\"name\":\""+Setup+"\",\"size\":";
            var match=Regex.Match(json,@"\A"+Regex.Escape(prefix)+
                @"([1-9][0-9]{0,8}),""sha256"":""([a-f0-9]{64})""\},\{""name"":""Winluma-Portable-x64\.zip"",""size"":[1-9][0-9]{0,8},""sha256"":""[a-f0-9]{64}""\}\]\}\z");
            if(!match.Success) throw new InvalidDataException("Unexpected release version, architecture or manifest format.");
            size=Int64.Parse(match.Groups[1].Value);
            if(size>268435456) throw new InvalidDataException("Installer too large.");
            return match.Groups[2].Value;
        }

        private static void Publisher(string path,string version)
        {
            using(var certificate=VendorSignature.VerifiedCertificate(path))
                if(Digest(certificate.RawData)!=UpdatePins.Publisher ||
                   (FileVersionInfo.GetVersionInfo(path).ProductVersion??"").Trim()!=version)
                    throw new InvalidDataException("Unexpected publisher or product version: "+Path.GetFileName(path));
        }

        private static void Installed(string version)
        {
            Publisher(App,version);
            Publisher(Path.Combine(Root,"Wsm.DriverHost.exe"),version);
            Publisher(Path.Combine(Root,"Wsm.Update-"+version+".exe"),version);
        }

        private static byte[] Download(string version,string name,long limit)
        {
            var uri=new Uri("https://github.com/nezq001/WindowsSetupManager/releases/download/v"+version+"/"+name);
            string suffix="/releases/download/v"+version+"/"+name;
            for(int hop=0;hop<4;hop++) {
                // A renamed repository may redirect once before the asset CDN.
                if(uri.Host=="github.com" &&
                    uri.AbsolutePath!="/nezq001/WindowsSetupManager"+suffix &&
                    uri.AbsolutePath!="/nezq001/Winluma"+suffix)
                    throw new InvalidDataException("Unexpected release repository.");
                if(uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo!="" ||
                    (uri.Host!="github.com" && uri.Host!="release-assets.githubusercontent.com" && uri.Host!="objects.githubusercontent.com"))
                    throw new InvalidDataException("Unexpected download host.");
                var request=(HttpWebRequest)WebRequest.Create(uri);
                request.UserAgent="Winluma/"+ReleaseEngine.Version;
                request.AllowAutoRedirect=false;
                request.Timeout=30000;
                request.ReadWriteTimeout=30000;
                using(var response=(HttpWebResponse)request.GetResponse()) {
                    if((int)response.StatusCode==301 || (int)response.StatusCode==302 || (int)response.StatusCode==307 || (int)response.StatusCode==308) {
                        uri=new Uri(uri,response.Headers["Location"]);
                        continue;
                    }
                    if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>limit)
                        throw new InvalidDataException("Unexpected asset response.");
                    using(var input=response.GetResponseStream())
                    using(var output=new MemoryStream()) {
                        var buffer=new byte[65536];
                        int read;
                        while((read=input.Read(buffer,0,buffer.Length))>0) {
                            if(output.Length+read>limit) throw new InvalidDataException("Download limit exceeded.");
                            output.Write(buffer,0,read);
                        }
                        return output.ToArray();
                    }
                }
            }
            throw new InvalidDataException("Too many redirects.");
        }

        private static void Regular(string path)
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Unexpected redirected update path.");
        }

        private static string Verify(string directory,string version)
        {
            Regular(directory);
            string manifest=Path.Combine(directory,Manifest),setup=Path.Combine(directory,Setup);
            Regular(manifest);
            Regular(setup);
            long size;
            if(new FileInfo(manifest).Length>131072) throw new InvalidDataException("Manifest too large.");
            string hash=ManifestHash(File.ReadAllBytes(manifest),version,out size);
            if(new FileInfo(setup).Length!=size || Digest(File.ReadAllBytes(setup))!=hash)
                throw new InvalidDataException("Installer integrity verification failed.");
            Publisher(setup,version);
            return setup;
        }

        internal static string Prepare(string version,Func<string,string,long,byte[]> fetch)
        {
            ReleaseEngine.RequireVersion(version);
            Regular(Root);
            Directory.CreateDirectory(Cache);
            Regular(Cache);
            string directory=Path.Combine(Cache,version);
            if(Directory.Exists(directory)) return Verify(directory,version);
            string staging=Path.Combine(Cache,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try {
                byte[] manifest=fetch(version,Manifest,131072);
                long size;
                string hash=ManifestHash(manifest,version,out size);
                byte[] setup=fetch(version,Setup,size);
                if(setup.Length!=size || Digest(setup)!=hash) throw new InvalidDataException("Invalid installer bytes.");
                File.WriteAllBytes(Path.Combine(staging,Manifest),manifest);
                File.WriteAllBytes(Path.Combine(staging,Setup),setup);
                Verify(staging,version);
                Directory.Move(staging,directory);
            } finally {
                if(Directory.Exists(staging)) {
                    File.Delete(Path.Combine(staging,Setup));
                    File.Delete(Path.Combine(staging,Manifest));
                    Directory.Delete(staging);
                }
            }
            return Verify(directory,version);
        }

        private static void Record(string phase,string before,string after)
        {
            string temp=State+"."+Guid.NewGuid().ToString("N");
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                var data=Encoding.ASCII.GetBytes(phase+"\n"+before+"\n"+after);
                output.Write(data,0,data.Length);
                output.Flush(true);
            }
            if(File.Exists(State)) File.Replace(temp,State,null);
            else File.Move(temp,State);
        }

        private static void Install(string version)
        {
            string setup=Verify(Path.Combine(Cache,version),version);
            using(var file=File.Open(setup,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var process=Process.Start(new ProcessStartInfo(setup,
                "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /SP-")
                {UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory})) {
                process.WaitForExit();
                if(process.ExitCode!=0) throw new IOException("Setup exit code "+process.ExitCode);
            }
            Installed(version);
        }

        // Do not replace the recovery record if Setup cannot replace a running executable.
        private static void CheckWritable()
        {
            foreach(string file in new[]{App,Path.Combine(Root,"Wsm.DriverHost.exe")}) {
                if(!File.Exists(file)) continue;
                Regular(file);
                try {
                    using(File.Open(file,FileMode.Open,FileAccess.Write,FileShare.None)) {}
                } catch(IOException) {
                    throw new IOException("Close all Winluma windows and driver operations before retrying.");
                }
            }
        }

        internal static void Apply(string before,string after,Func<string,string,long,byte[]> fetch)
        {
            if(ReleaseEngine.CompareVersions(after,before)<=0) throw new InvalidDataException("Expected a newer version.");
            Installed(before);
            Prepare(before,fetch);
            Prepare(after,fetch);
            Installed(before);
            CheckWritable();
            Record("pending",before,after);
            try {
                Install(after);
                Record("complete",before,after);
            } catch(Exception error) {
                try { Restore(); }
                catch(Exception recovery) {
                    throw new IOException("Installation failed. Recovery required: "+recovery.Message);
                }
                throw new IOException("Previous version restored. "+error.Message);
            }
        }

        internal static void Restore()
        {
            Regular(Cache);
            Regular(State);
            string[] record=File.ReadAllLines(State);
            if(record.Length!=3 || (record[0]!="pending" && record[0]!="complete") ||
               ReleaseEngine.CompareVersions(record[2],record[1])<=0)
                throw new InvalidDataException("No valid rollback transaction.");
            if(record[0]=="complete") Installed(record[2]);
            Verify(Path.Combine(Cache,record[1]),record[1]);
            CheckWritable();
            Record("pending",record[1],record[2]);
            Install(record[1]);
            File.Delete(State);
        }

        private static void WithProgress(bool restore,Action work)
        {
            using(var window=new Form {
                Text="Winluma",Width=510,Height=132,StartPosition=FormStartPosition.CenterScreen,
                ControlBox=false,FormBorderStyle=FormBorderStyle.FixedDialog
            }) {
                window.Controls.Add(new Label {
                    Dock=DockStyle.Fill,TextAlign=System.Drawing.ContentAlignment.MiddleCenter,
                    Text=restore?"Восстановление предыдущей версии…\nRestoring previous version…":
                        "Загрузка, проверка и установка обновления…\nDownloading, verifying and installing the update…"
                });
                window.Controls.Add(new ProgressBar {Dock=DockStyle.Bottom,Style=ProgressBarStyle.Marquee});
                Exception failure=null;
                bool finished=false;
                window.FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                    if(!finished && e.CloseReason==CloseReason.UserClosing) e.Cancel=true;
                };
                window.Shown+=async delegate {
                    try { await Task.Run(work); }
                    catch(Exception error) { failure=error; }
                    finally { finished=true; window.Close(); }
                };
                Application.Run(window);
                if(failure!=null) throw new IOException(failure.Message,failure);
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try {
                string version=ReleaseEngine.Version;
                if(args.Length==1 && args[0]=="restore") {
                    if(MessageBox.Show("Вернуть предыдущую версию? / Restore previous version?","Winluma",
                        MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 0;
                    args=new[]{"restore","-","0"};
                }
                if(!String.Equals(Application.ExecutablePath,Path.Combine(Root,"Wsm.Update-"+version+".exe"),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Installed updater required.");
                int parent;
                if(args.Length!=3 || !Int32.TryParse(args[2],out parent) || parent<0 ||
                   (args[0]!="restore" && args[0]!="update")) return 87;
                bool restore=args[0]=="restore";
                if(!restore) ReleaseEngine.RequireVersion(args[1]);
                try {
                    if(parent!=0) using(var process=Process.GetProcessById(parent))
                        if(!process.WaitForExit(30000)) throw new IOException("Close Winluma and try again.");
                } catch(ArgumentException) { /* Parent already exited. */ }
                ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                Regular(Root);
                Directory.CreateDirectory(Cache);
                Regular(Cache);
                using(var guard=File.Open(Path.Combine(Cache,"lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
                    if(!restore && File.Exists(State) && File.ReadAllLines(State)[0]=="pending")
                        throw new IOException("Restore the interrupted update first.");
                    WithProgress(restore,delegate {
                        if(restore) Restore();
                        else Apply(version,args[1],Download);
                    });
                }
                MessageBox.Show("Winluma "+FileVersionInfo.GetVersionInfo(App).ProductVersion+
                    "\nГотово. Откройте программу снова. / Complete. Reopen the application.","Winluma");
                return 0;
            } catch(Exception error) {
                MessageBox.Show(error.Message,"Winluma",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
