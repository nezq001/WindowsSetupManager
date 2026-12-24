using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Wsm
{
    // User-local diagnostic records only. Never use the log to construct commands.
    internal static class PackageHistory
    {
        internal const int Limit=100;
        static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
        static readonly UTF8Encoding Encoding=new UTF8Encoding(false,true);
        static readonly string[] Operations={"install","upgrade","uninstall"};

        static string PathFor(string directory)
        {
            return Path.Combine(directory,"winget-v1.tsv");
        }

        static void CheckPath(string path)
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Unexpected link in software history.");
        }

        static string[] Read(string directory)
        {
            string path=PathFor(directory);
            if(!File.Exists(path))return new string[0];
            CheckPath(directory);
            CheckPath(path);
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            using(var reader=new StreamReader(input,Encoding,false)){
                if(input.Length>65536)throw new InvalidDataException();
                var rows=reader.ReadToEnd().Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
                if(rows.Length>Limit)throw new InvalidDataException();
                foreach(string row in rows)Validate(row);
                return rows;
            }
        }

        static void Validate(string row)
        {
            string[] fields=row.Split('\t');
            DateTime timestamp;
            uint code;
            if(fields.Length!=4 || !DateTime.TryParseExact(fields[0],"O",Invariant,DateTimeStyles.RoundtripKind,out timestamp)
                || timestamp.Kind!=DateTimeKind.Utc || !Operations.Contains(fields[1]) || !SoftwareEngine.Ids.Contains(fields[2])
                || (fields[3]!="-" && (fields[3].Length!=8 || !UInt32.TryParse(fields[3],NumberStyles.AllowHexSpecifier,Invariant,out code))))
                throw new InvalidDataException();
        }

        internal static bool Record(string directory,string operation,string id,int? exitCode)
        {
            try {
                string row=String.Join("\t",DateTime.UtcNow.ToString("O",Invariant),operation,id,
                    exitCode.HasValue?exitCode.Value.ToString("X8",Invariant):"-");
                Validate(row);
                Directory.CreateDirectory(directory);
                CheckPath(directory);
                string file=PathFor(directory);
                using(var gate=new FileStream(file+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None)){
                    var rows=new[]{row}.Concat(Read(directory)).Take(Limit).ToArray();
                    string temp=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
                    bool created=false;
                    try {
                        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                            created=true;
                            byte[] data=Encoding.GetBytes(String.Join("\n",rows)+"\n");
                            stream.Write(data,0,data.Length);
                            stream.Flush(true);
                        }
                        if(File.Exists(file))File.Replace(temp,file,null);
                        else File.Move(temp,file);
                    } finally {if(created && File.Exists(temp))File.Delete(temp);}
                }
                return true;
            } catch(Exception){return false;}
        }

        internal static string Report(string directory,bool en)
        {
            string[] rows;
            try {rows=Read(directory);}
            catch(Exception){return en?"Cannot read the local WinGet history.":"Не удалось прочитать локальную историю WinGet.";}
            if(rows.Length==0)return en?"No package operations recorded.":"Операций с программами пока нет.";
            var text=new StringBuilder(en?"Last 100 WinGet attempts in Winluma. Times are local.":"Последние 100 попыток в Winluma через WinGet. Время местное.");
            foreach(string row in rows){
                string[] f=row.Split('\t');
                var local=DateTime.ParseExact(f[0],"O",Invariant,DateTimeStyles.RoundtripKind).ToLocalTime();
                string action=f[1]=="install"?(en?"Install":"Установка"):f[1]=="upgrade"?(en?"Upgrade":"Обновление"):(en?"Uninstall":"Удаление");
                string status=f[3]=="-"?(en?"No exit code":"Нет кода завершения"):
                    (f[3]=="00000000"?(en?"Success":"Успешно"):(en?"Nonzero code":"Ненулевой код"))+" 0x"+f[3];
                text.AppendLine().Append(local.ToString("yyyy-MM-dd HH:mm:ss",Invariant)).Append("  •  ").Append(action)
                    .Append("  •  ").Append(f[2]).Append("  •  ").Append(status);
            }
            return text.ToString();
        }
    }
}
