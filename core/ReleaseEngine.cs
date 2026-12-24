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
        public const string Version="1.0.0-rc.1";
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
        internal static string DescribeRelease(string json,bool en)
        {
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
            object draft,preview,tagValue,body;
            if(data==null || !data.TryGetValue("draft",out draft) || !Object.Equals(draft,false) ||
                !data.TryGetValue("prerelease",out preview) || !Object.Equals(preview,false) ||
                !data.TryGetValue("tag_name",out tagValue) || !(tagValue is string))
                throw new InvalidDataException(en?"Invalid stable release metadata.":"Некорректные данные стабильного выпуска.");
            string tag=(string)tagValue;
            int order=CompareStable(tag,Version.Split('-')[0]);
            if(order<0 || (order==0 && !Version.Contains("-")))
                return en?"You have the latest version.":"Установлена актуальная версия.";
            data.TryGetValue("body",out body);
            string notes=body as string ?? "";
            return (en?"Available stable release: ":"Доступен стабильный выпуск: ")+tag+Environment.NewLine+
                notes.Substring(0,Math.Min(notes.Length,8000))+Environment.NewLine+
                (en?"Automatic installation is unavailable until publisher signing is configured.":"Автоустановка недоступна до настройки подписи издателя.");
        }
        public static string Check(bool en)
        {
            var q=(HttpWebRequest)WebRequest.Create("https://api.github.com/repos/nezq001/WindowsSetupManager/releases/latest");
            q.UserAgent="Winquora/"+Version;
            q.AllowAutoRedirect=false; q.Timeout=15000; q.ReadWriteTimeout=15000;
            try {
                using(var response=(HttpWebResponse)q.GetResponse()){
                    if(response.StatusCode!=HttpStatusCode.OK) throw new IOException("Unexpected release response.");
                    using(var r=new StreamReader(response.GetResponseStream())){
                        char[] buf=new char[262145]; int length=r.ReadBlock(buf,0,buf.Length);
                        if(length==buf.Length) throw new InvalidDataException("Release response too large.");
                        return DescribeRelease(new string(buf,0,length),en);
                    }
                }
            } catch(WebException e){
                using(var r=e.Response as HttpWebResponse) {
                    if(r!=null && r.StatusCode==HttpStatusCode.NotFound) return en?"No public stable release is available.":"Публичный стабильный выпуск недоступен.";
                    if(r!=null && (r.StatusCode==HttpStatusCode.Forbidden || (int)r.StatusCode==429))
                        return en?"GitHub declined the request. Try again later.":"GitHub отклонил запрос. Повторите проверку позже.";
                }
                if(e.Status==WebExceptionStatus.NameResolutionFailure || e.Status==WebExceptionStatus.ConnectFailure ||
                   e.Status==WebExceptionStatus.Timeout || e.Status==WebExceptionStatus.ProxyNameResolutionFailure)
                    return en?"Could not reach GitHub. Check the connection and retry.":"Не удалось связаться с GitHub. Проверьте подключение и повторите попытку.";
                throw;
            }
        }
    }
}
