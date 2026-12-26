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
        public const string Version="1.2.2";
        internal static void RequireVersion(string version)
        {
            if(version==null || version.Length>64 || !Regex.IsMatch(version,@"\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-(?:beta|rc)\.(?:0|[1-9][0-9]*))?\z"))
                throw new InvalidDataException("Invalid update version.");
        }
        internal static int CompareVersions(string left,string right)
        {
            RequireVersion(left);
            RequireVersion(right);
            var a=left.Split('-');
            var b=right.Split('-');
            int order=CompareStable(a[0],b[0]);
            if(order!=0) return order;
            if(a.Length!=b.Length) return b.Length.CompareTo(a.Length);
            if(a.Length==1) return 0;
            var x=a[1].Split('.');
            var y=b[1].Split('.');
            order=String.CompareOrdinal(x[0],y[0]);
            return order!=0?order:CompareStable("0.0."+x[1],"0.0."+y[1]);
        }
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
            string tag;
            return DescribeStable(json,en,out tag);
        }
        private static string DescribeStable(string json,bool en,out string tag)
        {
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
            object draft,preview,tagValue,body;
            if(data==null || !data.TryGetValue("draft",out draft) || !Object.Equals(draft,false) ||
                !data.TryGetValue("prerelease",out preview) || !Object.Equals(preview,false) ||
                !data.TryGetValue("tag_name",out tagValue) || !(tagValue is string))
                throw new InvalidDataException(en?"Invalid stable release metadata.":"Некорректные данные стабильного выпуска.");
            tag=(string)tagValue;
            int order=CompareStable(tag,Version.Split('-')[0]);
            if(order<0 || (order==0 && !Version.Contains("-")))
                return en?"You have the latest version.":"Установлена актуальная версия.";
            data.TryGetValue("body",out body);
            string notes=body as string ?? "";
            return (en?"Available stable release: ":"Доступен стабильный выпуск: ")+tag+Environment.NewLine+
                notes.Substring(0,Math.Min(notes.Length,8000));
        }
        internal static string SelectRelease(string json,bool en,bool beta,out string version)
        {
            version=null;
            if(!beta) {
                string tag;
                string text=DescribeStable(json,en,out tag);
                if(tag.StartsWith("v",StringComparison.Ordinal) && Stable.IsMatch(tag) && !tag.Contains("+") &&
                    CompareVersions(tag.Substring(1),Version)>0) version=tag.Substring(1);
                return text;
            }
            string notes="";
            var releases=new JavaScriptSerializer().Deserialize<Dictionary<string,object>[]>(json);
            string error=en?"Invalid release list from GitHub.":"Некорректный список выпусков GitHub.";
            if(releases==null || releases.Length==0) throw new InvalidDataException(error);
            foreach(var item in releases) {
                object draft,preview,tagValue;
                if(item==null || !item.TryGetValue("draft",out draft) || !(draft is bool))
                    throw new InvalidDataException(error);
                if((bool)draft) continue;
                if(!item.TryGetValue("prerelease",out preview) || !(preview is bool) ||
                   !item.TryGetValue("tag_name",out tagValue) || !(tagValue is string))
                    throw new InvalidDataException(error);
                string tag=(string)tagValue;
                if(String.IsNullOrEmpty(tag) || tag[0]!='v') continue;
                string candidate=tag.Substring(1);
                try { RequireVersion(candidate); } catch(InvalidDataException) { continue; }
                if(!Object.Equals(preview,candidate.Contains("-")) ||
                    CompareVersions(candidate,version??Version)<=0) continue;
                version=candidate;
                object body;
                item.TryGetValue("body",out body);
                notes=body as string??"";
            }
            return version==null?(en?"No newer release found.":"Новых версий не найдено."):
                "Winluma "+version+Environment.NewLine+notes.Substring(0,Math.Min(8000,notes.Length));
        }
        internal static string AccessError(bool en,string remaining,string reset,DateTimeOffset now)
        {
            long seconds;
            if(remaining=="0" && Int64.TryParse(reset,out seconds) &&
               seconds>now.ToUnixTimeSeconds() && seconds<=now.ToUnixTimeSeconds()+86400) {
                var local=DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime();
                string time=local.ToString("g",System.Globalization.CultureInfo.GetCultureInfo(en?"en-US":"ru-RU"));
                return (en?"GitHub API request limit reached. Try again after ":
                    "Исчерпан лимит запросов GitHub API. Повторите проверку после ")+time+
                    (en?" (local time).":" по местному времени.");
            }
            return en?"GitHub declined the request. Try again later.":"GitHub отклонил запрос. Повторите проверку позже.";
        }
        public static string Check(bool en)
        {
            string version;
            try { return Check(en,false,out version); }
            catch(IOException error) { return error.Message; }
        }
        internal static string Check(bool en,bool beta,out string version)
        {
            version=null;
            var q=(HttpWebRequest)WebRequest.Create("https://api.github.com/repositories/1509151846/releases"+(beta?"?per_page=20":"/latest"));
            q.UserAgent="Winluma/"+Version;
            q.AllowAutoRedirect=false; q.Timeout=15000; q.ReadWriteTimeout=15000;
            try {
                using(var response=(HttpWebResponse)q.GetResponse()){
                    if(response.StatusCode!=HttpStatusCode.OK) throw new IOException("Unexpected release response.");
                    using(var r=new StreamReader(response.GetResponseStream())){
                        char[] buf=new char[beta?2097152:262145]; int length=r.ReadBlock(buf,0,buf.Length);
                        if(length==buf.Length) throw new InvalidDataException("Release response too large.");
                        string json=new string(buf,0,length);
                        return SelectRelease(json,en,beta,out version);
                    }
                }
            } catch(WebException e){
                using(var r=e.Response as HttpWebResponse) {
                    if(r!=null && r.StatusCode==HttpStatusCode.NotFound)
                        throw new IOException(en?"No public release is available.":"Публичный выпуск недоступен.");
                    if(r!=null && (r.StatusCode==HttpStatusCode.Forbidden || (int)r.StatusCode==429))
                        throw new IOException(AccessError(en,r.Headers["X-RateLimit-Remaining"],
                            r.Headers["X-RateLimit-Reset"],DateTimeOffset.UtcNow));
                }
                if(e.Status==WebExceptionStatus.NameResolutionFailure || e.Status==WebExceptionStatus.ConnectFailure ||
                   e.Status==WebExceptionStatus.Timeout || e.Status==WebExceptionStatus.ProxyNameResolutionFailure)
                    throw new IOException(en?"Could not reach GitHub. Check the connection and retry.":"Не удалось связаться с GitHub. Проверьте подключение и повторите попытку.");
                throw;
            }
        }
    }
}
