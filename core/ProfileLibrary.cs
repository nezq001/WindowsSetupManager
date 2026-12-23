using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Wsm
{
    public sealed class SavedProfile
    {
        public Guid Id {get;set;}
        public string Name {get;set;}
        public string[] Settings {get;set;}
    }

    // Saved profiles contain only catalog IDs. Applying a saved profile uses the
    // same review and rollback path as selecting individual settings.
    public static class ProfileLibrary
    {
        internal static string Data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","profiles");
        private const int Limit=64, MaxBytes=256*1024;
        private static readonly object Gate=new object();
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        private static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=MaxBytes,RecursionLimit=7};}
        private static string FilePath {get{return Path.Combine(Data,"profiles.json");}}

        private static string ValidName(string name){
            name=(name??"").Trim();
            if(name.Length<1||name.Length>64||name.Any(Char.IsControl))throw new InvalidDataException("Profile name must contain 1–64 printable characters.");
            return name;
        }
        private static void Validate(SavedProfile[] profiles){
            if(profiles==null||profiles.Length>Limit||profiles.Any(p=>p==null||p.Id==Guid.Empty||p.Name!=ValidName(p.Name))||
                profiles.Select(p=>p.Id).Distinct().Count()!=profiles.Length||profiles.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=profiles.Length)
                throw new InvalidDataException("Invalid saved profile library.");
            foreach(var profile in profiles){
                if(profile.Settings==null||profile.Settings.Length==0)throw new InvalidDataException("Empty saved profile.");
                ProfileEngine.ValidateSelection(profile.Settings);
            }
        }
        private static void EnsureRegular(string path){
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Profile library link refused.");
        }
        private static FileStream Acquire(){
            Directory.CreateDirectory(Data);
            for(string directory=Path.GetFullPath(Data);directory!=null;directory=Path.GetDirectoryName(directory)){
                EnsureRegular(directory);
                if(String.Equals(directory,Path.GetPathRoot(directory),StringComparison.OrdinalIgnoreCase))break;
            }
            string path=Path.Combine(Data,"profiles.lock");
            if(File.Exists(path))EnsureRegular(path);
            return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }
        private static SavedProfile[] Read(){
            if(!File.Exists(FilePath))return new SavedProfile[0];
            EnsureRegular(FilePath);
            Dictionary<string,object> data;
            using(var input=File.OpenRead(FilePath)){
                if(input.Length>MaxBytes)throw new InvalidDataException("Profile library size limit.");
                using(var reader=new StreamReader(input,Utf8))data=Serializer().Deserialize<Dictionary<string,object>>(reader.ReadToEnd());
            }
            if(data==null||data.Count!=2||!data.ContainsKey("version")||!Object.Equals(data["version"],1)||
                !data.ContainsKey("profiles")||!(data["profiles"] is IList))throw new InvalidDataException("Unsupported saved profile format.");
            var profiles=((IList)data["profiles"]).Cast<object>().Select(item=>{
                var row=item as Dictionary<string,object>;Guid id;
                if(row==null||row.Count!=3||!row.ContainsKey("id")||!(row["id"] is string)||!Guid.TryParseExact((string)row["id"],"D",out id)||
                    !row.ContainsKey("name")||!(row["name"] is string)||!row.ContainsKey("settings")||!(row["settings"] is IList))
                    throw new InvalidDataException("Invalid saved profile entry.");
                return new SavedProfile{Id=id,Name=(string)row["name"],Settings=((IList)row["settings"]).Cast<object>().Select(x=>x as string).ToArray()};
            }).ToArray();
            Validate(profiles);return profiles;
        }
        private static void Write(SavedProfile[] profiles){
            Validate(profiles);
            byte[] bytes=Utf8.GetBytes(Serializer().Serialize(new{version=1,profiles=profiles.Select(p=>new{id=p.Id.ToString("D"),name=p.Name,settings=p.Settings}).ToArray()}));
            if(bytes.Length>MaxBytes)throw new InvalidDataException("Profile library size limit.");
            string path=Path.Combine(Data,Guid.NewGuid().ToString("N")+".tmp");
            bool created=false;
            try{
                using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){created=true;stream.Write(bytes,0,bytes.Length);stream.Flush(true);}
                if(File.Exists(FilePath)){EnsureRegular(FilePath);File.Replace(path,FilePath,null);}else File.Move(path,FilePath);
            }finally{if(created&&File.Exists(path))File.Delete(path);}
        }
        public static SavedProfile[] List(){
            lock(Gate){
                if(!Directory.Exists(Data))return new SavedProfile[0];
                using(Acquire())return Read().OrderBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
        }
        public static SavedProfile Save(string name,string[] settings,Guid? replace=null){
            name=ValidName(name);
            if(settings==null||settings.Length==0)throw new InvalidDataException("Choose at least one profile setting.");
            ProfileEngine.ValidateSelection(settings);
            lock(Gate)using(Acquire()){
                var profiles=Read();
                var existing=replace.HasValue?profiles.SingleOrDefault(p=>p.Id==replace.Value):null;
                if(replace.HasValue&&existing==null)throw new InvalidOperationException("Saved profile changed. Refresh the list.");
                if(profiles.Any(p=>String.Equals(name,p.Name,StringComparison.OrdinalIgnoreCase)&&p!=existing))
                    throw new InvalidOperationException("A saved profile already has this name.");
                var saved=new SavedProfile{Id=existing==null?Guid.NewGuid():existing.Id,Name=name,Settings=(string[])settings.Clone()};
                Write(profiles.Where(p=>p!=existing).Concat(new[]{saved}).ToArray());return saved;
            }
        }
        public static void Delete(Guid id){
            lock(Gate)using(Acquire()){
                var profiles=Read();
                if(!profiles.Any(p=>p.Id==id))throw new InvalidOperationException("Saved profile no longer exists.");
                Write(profiles.Where(p=>p.Id!=id).ToArray());
            }
        }
    }
}
