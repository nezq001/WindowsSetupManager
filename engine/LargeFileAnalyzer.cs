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
        public long? AllocationBytes { get; internal set; }
        public uint? LinkCount { get; internal set; }
    }

    public sealed class LargeFileGroup
    {
        public string Path { get; internal set; }
        public bool DirectFiles { get; internal set; }
        public int FileCount { get; internal set; }
        public long SizeBytes { get; internal set; }
        public long AllocationBytes { get; internal set; }
        public int AllocationObservedFiles { get; internal set; }
        public int MultiLinkedFiles { get; internal set; }
    }

    public sealed class LargeFileAssessment
    {
        public string Folder { get; internal set; }
        public long MinimumBytes { get; internal set; }
        public long ExaminedBytes { get; internal set; }
        public int ExaminedFiles { get; internal set; }
        public long ExaminedAllocationBytes { get; internal set; }
        public int AllocationObservedFiles { get; internal set; }
        public int MultiLinkedFiles { get; internal set; }
        public int MatchingFiles { get; internal set; }
        public int ExcludedEntries { get; internal set; }
        public int UnavailableEntries { get; internal set; }
        public bool LimitReached { get; internal set; }
        public bool IsPartial { get { return LimitReached || ExcludedEntries != 0 || UnavailableEntries != 0; } }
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

        public static LargeFileAssessment Analyze(string folder, long minimumBytes, CancellationToken cancellation)
        {
            return Analyze(folder, minimumBytes, cancellation, EntryLimit, ResultLimit);
        }

        internal static LargeFileAssessment Analyze(string folder, long minimumBytes, CancellationToken cancellation, int entryLimit, int resultLimit)
        { return Analyze(folder, minimumBytes, cancellation, entryLimit, resultLimit, null, null); }

        internal static LargeFileAssessment Analyze(string folder, long minimumBytes, CancellationToken cancellation, int entryLimit, int resultLimit,
            Action<string> beforeChild, Func<string, bool> omitAllocation)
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
            Action<LargeFileEntry, string, bool> observe = (file, groupPath, direct) =>
            {
                result.ExaminedFiles++;
                result.ExaminedBytes = AddSize(result.ExaminedBytes, file.SizeBytes);
                LargeFileGroup group;
                if (!groups.TryGetValue(groupPath, out group))
                {
                    group = new LargeFileGroup { Path = groupPath, DirectFiles = direct };
                    groups.Add(groupPath, group);
                }
                group.FileCount++;
                group.SizeBytes = AddSize(group.SizeBytes, file.SizeBytes);
                if (file.AllocationBytes.HasValue)
                {
                    result.AllocationObservedFiles++;
                    result.ExaminedAllocationBytes = AddSize(result.ExaminedAllocationBytes, file.AllocationBytes.Value);
                    group.AllocationObservedFiles++;
                    group.AllocationBytes = AddSize(group.AllocationBytes, file.AllocationBytes.Value);
                }
                if (file.LinkCount.GetValueOrDefault() > 1) { result.MultiLinkedFiles++; group.MultiLinkedFiles++; }
                if (file.SizeBytes < minimumBytes) return;
                result.MatchingFiles++;
                largest.Add(file);
                if (largest.Count > resultLimit) largest.Remove(largest.Min);
            };
            LargeFileMetadataScan.Run(root, cancellation, entryLimit, DepthLimit, result, observe, beforeChild, omitAllocation);
            cancellation.ThrowIfCancellationRequested();
            result.GroupCount=groups.Count;
            result.LargestGroups=groups.Values.OrderByDescending(g=>g.SizeBytes).ThenBy(g=>g.Path,StringComparer.OrdinalIgnoreCase).Take(GroupLimit).ToArray();
            result.LargestFiles = largest.Reverse().ToArray();
            return result;
        }

        private static string ValidateFolder(string folder)
        {
            if (String.IsNullOrWhiteSpace(folder) || folder.Length < 3 || folder[1] != ':' || folder[2] != '\\' || !Path.IsPathRooted(folder))
                throw new ArgumentException("Select an absolute local drive folder.");
            string path = Path.GetFullPath(folder);
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || path.IndexOf(':',2) >= 0) throw new ArgumentException("Select a local drive folder.");
            return path.Length == 3 ? path : path.TrimEnd('\\');
        }

        public static string Report(LargeFileAssessment result, bool english)
        {
            if(result==null)throw new ArgumentNullException("result");
            var text = new StringBuilder();
            text.AppendLine(result.Folder);
            text.AppendLine((english ? "Files examined: " : "Проверено файлов: ") + result.ExaminedFiles);
            text.AppendLine((english ? "Logical size examined: " : "Проверенный логический объём: ") + Size(result.ExaminedBytes));
            text.AppendLine((english ? "Observed allocation by file path: " : "Наблюдаемое размещение по путям файлов: ") +
                Allocation(result.ExaminedAllocationBytes, result.AllocationObservedFiles, result.ExaminedFiles, english));
            text.AppendLine((english ? "Observed paths with multiple hard links: " : "Пути с несколькими жёсткими ссылками: ") + result.MultiLinkedFiles);
            text.AppendLine((english ? "Files at or above threshold: " : "Файлов от выбранного размера: ") + result.MatchingFiles + " (" + Size(result.MinimumBytes) + ")");
            text.AppendLine((english ? "Excluded linked, offline or deeply nested entries: " : "Пропущено ссылок, автономных или глубоко вложенных записей: ") + result.ExcludedEntries);
            text.AppendLine((english ? "Unavailable entries: " : "Недоступно записей: ") + result.UnavailableEntries);
            if (result.LimitReached) text.AppendLine(english ? "Scan limit reached. Results cover the examined subset." : "Достигнут лимит проверки. Результаты относятся к просмотренной части.");
            else if (result.IsPartial) text.AppendLine(english ? "Results cover the verified available subset." : "Результаты относятся к проверенной доступной части.");
            text.AppendLine(english ? "Logical sizes may differ from allocated disk space. No file contents were read." : "Логический размер может отличаться от занимаемого места. Содержимое файлов не читалось.");
            text.AppendLine(english ? "Allocation counts each observed path, including hard links. Separate measurement is required for unique disk usage and reclaimable space." : "Размещение учитывается по каждому наблюдаемому пути, включая жёсткие ссылки. Уникальный объём диска и доступное для освобождения место требуют отдельного измерения.");
            text.AppendLine();
            text.AppendLine((english?"Largest folder groups (examined logical size): ":"Крупнейшие группы папок (просмотренный логический объём): ")+result.LargestGroups.Length+" / "+result.GroupCount);
            foreach(var group in result.LargestGroups){
                text.AppendLine(Size(group.SizeBytes)+"   •   "+group.FileCount+"   "+(english?"files":"файлов"));
                text.AppendLine((english?"Allocation: ":"Размещение: ")+Allocation(group.AllocationBytes,group.AllocationObservedFiles,group.FileCount,english));
                text.AppendLine(group.DirectFiles?(english?"Files directly in selected folder":"Файлы непосредственно в выбранной папке"):group.Path);
            }
            text.AppendLine();
            text.AppendLine((english ? "Largest matching files: " : "Самые большие файлы из найденных: ") + result.LargestFiles.Length);
            foreach (var file in result.LargestFiles)
            {
                text.AppendLine(Size(file.SizeBytes) + "   •   " + file.LastWriteUtc.ToLocalTime().ToString("g"));
                text.AppendLine((english?"Allocation: ":"Размещение: ")+(file.AllocationBytes.HasValue?Size(file.AllocationBytes.Value):(english?"Unavailable":"Недоступно"))+
                    (file.LinkCount.HasValue?(english?"   •   links: ":"   •   ссылок: ")+file.LinkCount.Value:""));
                text.AppendLine(file.Path);
            }
            return text.ToString();
        }

        private static string Size(long bytes)
        {
            return bytes >= 1073741824L ? (bytes/1073741824.0).ToString("F2") + " GiB" : (bytes/1048576.0).ToString("F2") + " MiB";
        }

        private static string Allocation(long bytes,int observed,int total,bool english)
        { return (observed>0?Size(bytes):(english?"Unavailable":"Недоступно"))+" ("+observed+" / "+total+(english?" files observed)":" файлов проверено)"); }

        private static long AddSize(long current,long length)
        {
            return length>Int64.MaxValue-current?Int64.MaxValue:current+length;
        }
    }
}
