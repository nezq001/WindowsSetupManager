using System;
using System.IO;
using System.Linq;
using Wsm;

internal static class ProfileLibraryTests
{
    private static void Check(bool ok,string title){if(!ok)throw new InvalidOperationException(title);Console.WriteLine("PASS profile library: "+title);}
    private static void Reject<T>(Action action,string title) where T:Exception{
        try{action();}catch(T){Check(true,title);return;}
        throw new InvalidOperationException("Accepted: "+title);
    }
    internal static void Run(){
        string old=ProfileLibrary.Data;
        string root=Path.Combine(Path.GetTempPath(),"WSM-profile-library-"+Guid.NewGuid().ToString("N"));
        ProfileLibrary.Data=root;
        try{
            Check(ProfileLibrary.List().Length==0&&!Directory.Exists(root),"empty library read leaves disk untouched");
            var first=ProfileLibrary.Save("Мой профиль",new[]{"extensions","hidden"});
            Check(ProfileLibrary.List().Single().Id==first.Id&&ProfileLibrary.List().Single().Settings.SequenceEqual(new[]{"extensions","hidden"}),"named profile roundtrip");
            Reject<InvalidOperationException>(()=>ProfileLibrary.Save("мой профиль",new[]{"extensions"}),"duplicate name case-insensitive");
            var revised=ProfileLibrary.Save("Разработка",new[]{"extensions","full-path"},first.Id);
            Check(revised.Id==first.Id&&ProfileLibrary.List().Single().Name=="Разработка"&&ProfileLibrary.List().Single().Settings.Contains("full-path"),"edit existing profile identity");
            Reject<InvalidDataException>(()=>ProfileLibrary.Save("bad\nname",new[]{"hidden"}),"control characters in profile name refused");
            Reject<InvalidDataException>(()=>ProfileLibrary.Save("bad",new[]{"unknown"}),"unknown setting refused");
            Reject<InvalidDataException>(()=>ProfileLibrary.Save("duplicate",new[]{"hidden","hidden"}),"duplicate setting refused");
            Reject<InvalidDataException>(()=>ProfileLibrary.Save("empty",new string[0]),"empty profile refused");
            Reject<InvalidDataException>(()=>ProfileLibrary.Save("conflict",new[]{"power-balanced","power-saver"}),"conflicting power plan targets refused");
            var next=ProfileLibrary.Save("Работа",new[]{"this-pc"});
            ProfileLibrary.Delete(first.Id);
            Check(ProfileLibrary.List().Single().Id==next.Id,"delete selected record preserves sibling");
            Reject<InvalidOperationException>(()=>ProfileLibrary.Save("stale",new[]{"hidden"},first.Id),"stale saved identity refused");
            string file=Path.Combine(root,"profiles.json");
            File.WriteAllText(file,"{\"version\":1,\"profiles\":[{\"id\":\""+next.Id.ToString("D")+"\",\"name\":\"Bad\",\"settings\":[\"hidden\"],\"command\":\"run\"}]}");
            Reject<InvalidDataException>(()=>ProfileLibrary.List(),"unknown journal fields refused");
        }finally{
            ProfileLibrary.Data=old;
            if(Directory.Exists(root))Directory.Delete(root,true);
        }
    }
}
