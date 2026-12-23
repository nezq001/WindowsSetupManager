using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Wsm
{
    public static class ReleaseEngine
    {
        public const string Version="0.1.0-alpha.2";
        private static readonly Regex Stable=new Regex(@"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
        internal static int CompareStable(string left,string right)
        {
            Match a=Stable.Match(left),b=Stable.Match(right);
            if(!a.Success||!b.Success) throw new InvalidDataException("Invalid stable version.");
            for(int i=1;i<=3;i++) {
                string x=a.Groups[i].Value,y=b.Groups[i].Value;
                int c=x.Length.CompareTo(y.Length);
                if(c==0) c=String.CompareOrdinal(x,y);
                if(c!=0) return c;
            }
            return 0;
        }
        public static string Check(bool en)
        {
            var q=(HttpWebRequest)WebRequest.Create("https://api.github.com/repos/nezq001/WindowsSetupManager/releases/latest");
            q.UserAgent="WindowsSetupManager/"+Version;
            q.AllowAutoRedirect=false; q.Timeout=15000; q.ReadWriteTimeout=15000;
            try {
                using(var response=(HttpWebResponse)q.GetResponse()){
                    if(response.StatusCode!=HttpStatusCode.OK) throw new IOException("Unexpected release response.");
                    using(var r=new StreamReader(response.GetResponseStream())){
                        char[] buf=new char[262145]; int length=r.ReadBlock(buf,0,buf.Length);
                        if(length==buf.Length) throw new InvalidDataException("Release response too large.");
                        var d=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(new string(buf,0,length));
                        if(!Object.Equals(d["draft"],false)||!Object.Equals(d["prerelease"],false)) throw new InvalidDataException("Expected a stable release.");
                        string tag=(string)d["tag_name"];
                        int order=CompareStable(tag,Version.Split('-')[0]);
                        if(order<0 || (order==0 && !Version.Contains("-"))) return en?"You have the latest version.":"Установлена актуальная версия.";
                        string notes=Convert.ToString(d["body"]);
                        return (en?"Available stable release: ":"Доступен стабильный выпуск: ")+tag+Environment.NewLine+notes.Substring(0,Math.Min(notes.Length,8000))+Environment.NewLine+
                            (en?"Automatic installation is unavailable until publisher signing is configured.":"Автоустановка недоступна до настройки подписи издателя.");
                    }
                }
            } catch(WebException e){
                using(var r=e.Response as HttpWebResponse) {
                    if(r!=null && r.StatusCode==HttpStatusCode.NotFound) return en?"No public stable release is available.":"Публичный стабильный выпуск недоступен.";
                }
                throw;
            }
        }
    }
}
