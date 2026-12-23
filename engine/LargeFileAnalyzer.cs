using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Wsm
{
    public sealed class LargeFileEntry
    {
        public string Path { get; internal set; }
        public long SizeBytes { get; internal set; }
        public DateTime LastWriteUtc { get; internal set; }
    }

    public sealed class LargeFileGroup
    {
        public string Path { get; internal set; }
        public bool DirectFiles { get; internal set; }
        public int FileCount { get; internal set; }
        public long SizeBytes { get; internal set; }
    }

    public sealed class LargeFileAssessment
    {
        public string Folder { get; internal set; }
        public long MinimumBytes { get; internal set; }
        public long ExaminedBytes { get; internal set; }
        public int ExaminedFiles { get; internal set; }
        public int MatchingFiles { get; internal set; }
        public int ExcludedEntries { get; internal set; }
        public int UnavailableEntries { get; internal set; }
        public bool LimitReached { get; internal set; }
        public int GroupCount { get; internal set; }
        public LargeFileGroup[] LargestGroups { get; internal set; }
        public LargeFileEntry[] LargestFiles { get; internal set; }
    }

    public static class LargeFileAnalyzer
    {
        private const int EntryLimit = 100000;
        private const int ResultLimit = 200;
        private const int GroupLimit = 50;
        private const int DepthLimit = 64;
        private const FileAttributes ExcludedAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device;

        public static LargeFileAssessment Analyze(string folder, long minimumBytes, CancellationToken cancellation)
        {
            return Analyze(folder, minimumBytes, cancellation, EntryLimit, ResultLimit);
        }

        internal static LargeFileAssessment Analyze(string folder, long minimumBytes, CancellationToken cancellation, int entryLimit, int resultLimit)
        {
            cancellation.ThrowIfCancellationRequested();
            if (minimumBytes <= 0 || entryLimit <= 0 || resultLimit <= 0) throw new ArgumentOutOfRangeException();
            string root = ValidateFolder(folder);
            var result = new LargeFileAssessment { Folder = root, MinimumBytes = minimumBytes };
            var largest = new SortedSet<LargeFileEntry>(Comparer<LargeFileEntry>.Create((a,b) => {
                int comparison = a.SizeBytes.CompareTo(b.SizeBytes);
                return comparison == 0 ? StringComparer.Ordinal.Compare(a.Path, b.Path) : comparison;
            }));
            var groups = new Dictionary<string,LargeFileGroup>(StringComparer.OrdinalIgnoreCase);
            var directories = new Stack<Tuple<string,int,string>>();
            directories.Push(Tuple.Create(root,0,root));
            int visited = 0;
            while (directories.Count > 0 && !result.LimitReached)
            {
                cancellation.ThrowIfCancellationRequested();
                var directory = directories.Pop();
                try
                {
                    if ((File.GetAttributes(directory.Item1) & ExcludedAttributes) != 0) { result.ExcludedEntries++; continue; }
                    foreach (string path in Directory.EnumerateFileSystemEntries(directory.Item1))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (visited == entryLimit) { result.LimitReached = true; break; }
                        visited++;
                        try
                        {
                            FileAttributes attributes = File.GetAttributes(path);
                            if ((attributes & ExcludedAttributes) != 0) { result.ExcludedEntries++; continue; }
                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                if (directory.Item2 < DepthLimit) directories.Push(Tuple.Create(path,directory.Item2+1,directory.Item2==0?path:directory.Item3));
                                else result.ExcludedEntries++;
                                continue;
                            }
                            var file = new FileInfo(path);
                            long length = file.Length;
                            if ((file.Attributes & ExcludedAttributes) != 0) { result.ExcludedEntries++; continue; }
                            result.ExaminedFiles++;
                            result.ExaminedBytes = AddSize(result.ExaminedBytes,length);
                            LargeFileGroup group;
                            if(!groups.TryGetValue(directory.Item3,out group)){
                                group=new LargeFileGroup{Path=directory.Item3,DirectFiles=directory.Item2==0};groups.Add(directory.Item3,group);
                            }
                            group.FileCount++;group.SizeBytes=AddSize(group.SizeBytes,length);
                            if (length < minimumBytes) continue;
                            result.MatchingFiles++;
                            largest.Add(new LargeFileEntry { Path = path, SizeBytes = length, LastWriteUtc = file.LastWriteTimeUtc });
                            if (largest.Count > resultLimit) largest.Remove(largest.Min);
                        }
                        catch (IOException) { result.UnavailableEntries++; }
                        catch (UnauthorizedAccessException) { result.UnavailableEntries++; }
                    }
                }
                catch (IOException) { result.UnavailableEntries++; }
                catch (UnauthorizedAccessException) { result.UnavailableEntries++; }
            }
            cancellation.ThrowIfCancellationRequested();
            result.GroupCount=groups.Count;
            result.LargestGroups=groups.Values.OrderByDescending(g=>g.SizeBytes).ThenBy(g=>g.Path,StringComparer.OrdinalIgnoreCase).Take(GroupLimit).ToArray();
            result.LargestFiles = largest.Reverse().ToArray();
            return result;
        }

        private static string ValidateFolder(string folder)
        {
            if (String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder)) throw new ArgumentException("Select a local folder.");
            string path = Path.GetFullPath(folder);
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || path.IndexOf(':',2) >= 0) throw new ArgumentException("Select a local drive folder.");
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) throw new ArgumentException("Network or virtual paths are unavailable for this scan.");
            for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            {
                FileAttributes attributes = File.GetAttributes(directory.FullName);
                if ((attributes & FileAttributes.Directory) == 0 || (attributes & ExcludedAttributes) != 0)
                    throw new ArgumentException("Select an ordinary directory without linked or offline ancestors.");
            }
            return path;
        }

        public static string Report(LargeFileAssessment result, bool english)
        {
            if(result==null)throw new ArgumentNullException("result");
            var text = new StringBuilder();
            text.AppendLine(result.Folder);
            text.AppendLine((english ? "Files examined: " : "Проверено файлов: ") + result.ExaminedFiles);
            text.AppendLine((english ? "Logical size examined: " : "Проверенный логический объём: ") + Size(result.ExaminedBytes));
            text.AppendLine((english ? "Files at or above threshold: " : "Файлов от выбранного размера: ") + result.MatchingFiles + " (" + Size(result.MinimumBytes) + ")");
            text.AppendLine((english ? "Excluded linked, offline or deeply nested entries: " : "Пропущено ссылок, автономных или глубоко вложенных записей: ") + result.ExcludedEntries);
            text.AppendLine((english ? "Unavailable entries: " : "Недоступно записей: ") + result.UnavailableEntries);
            if (result.LimitReached) text.AppendLine(english ? "Scan limit reached. Results cover the examined subset." : "Достигнут лимит проверки. Результаты относятся к просмотренной части.");
            text.AppendLine(english ? "Logical sizes may differ from allocated disk space. No file contents were read." : "Логический размер может отличаться от занимаемого места. Содержимое файлов не читалось.");
            text.AppendLine();
            text.AppendLine((english?"Largest folder groups (examined logical size): ":"Крупнейшие группы папок (просмотренный логический объём): ")+result.LargestGroups.Length+" / "+result.GroupCount);
            foreach(var group in result.LargestGroups){
                text.AppendLine(Size(group.SizeBytes)+"   •   "+group.FileCount+"   "+(english?"files":"файлов"));
                text.AppendLine(group.DirectFiles?(english?"Files directly in selected folder":"Файлы непосредственно в выбранной папке"):group.Path);
            }
            text.AppendLine();
            text.AppendLine((english ? "Largest matching files: " : "Самые большие файлы из найденных: ") + result.LargestFiles.Length);
            foreach (var file in result.LargestFiles)
            {
                text.AppendLine(Size(file.SizeBytes) + "   •   " + file.LastWriteUtc.ToLocalTime().ToString("g"));
                text.AppendLine(file.Path);
            }
            return text.ToString();
        }

        private static string Size(long bytes)
        {
            return bytes >= 1073741824L ? (bytes/1073741824.0).ToString("F2") + " GiB" : (bytes/1048576.0).ToString("F2") + " MiB";
        }

        private static long AddSize(long current,long length)
        {
            return length>Int64.MaxValue-current?Int64.MaxValue:current+length;
        }
    }
}
