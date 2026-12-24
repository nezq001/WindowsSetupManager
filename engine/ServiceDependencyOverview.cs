using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Wsm
{
    public enum ServiceDependencyDirection { Prerequisites, Dependents }
    public enum ServiceDependencyReferenceKind { Service, LoadOrderGroup, Missing, Ambiguous, Invalid, NodeLimit }

    public sealed class ServiceDependencyNode
    {
        public string Name {get;internal set;}
        public string DisplayName {get;internal set;}
        public string State {get;internal set;}
        public ServiceStartupMode? StartupMode {get;internal set;}
        public bool Delayed {get;internal set;}
        public string LoadOrderGroup {get;internal set;}
    }

    public sealed class ServiceDependencyLink
    {
        public int Depth {get;internal set;}
        public string SourceName {get;internal set;}
        public string Reference {get;internal set;}
        public string TargetName {get;internal set;}
        public ServiceDependencyReferenceKind Kind {get;internal set;}
        public ServiceDependencyNode Target {get;internal set;}
        public int DuplicateIdentities {get;internal set;}
        public bool SharedLink {get;internal set;}
        public bool InObservedCycle {get;internal set;}
        public bool FurtherLinksUnavailable {get;internal set;}
        public bool DepthLimited {get;internal set;}
    }

    public sealed class ServiceDependencyDirectionResult
    {
        public ServiceDependencyDirection Direction {get;internal set;}
        public bool DirectLinksAvailable {get;internal set;}
        public int InspectedNodes {get;internal set;}
        public int ExaminedReferences {get;internal set;}
        public int DuplicateReferences {get;internal set;}
        public bool DepthLimitReached {get;internal set;}
        public bool NodeLimitReached {get;internal set;}
        public bool EdgeLimitReached {get;internal set;}
        public ServiceDependencyLink[] Links {get;internal set;}
        public bool Limited {get{return DepthLimitReached||NodeLimitReached||EdgeLimitReached;}}
    }

    public sealed class ServiceDependencyOverviewResult
    {
        public string SelectedName {get;internal set;}
        public DateTime InventoryCompletedUtc {get;internal set;}
        public ServiceDependencyReferenceKind RootKind {get;internal set;}
        public int RootDuplicateIdentities {get;internal set;}
        public ServiceDependencyNode Root {get;internal set;}
        public int InventoryRows {get;internal set;}
        public int InvalidInventoryRows {get;internal set;}
        public int MaxDepth {get;internal set;}
        public int MaxNodes {get;internal set;}
        public int MaxEdges {get;internal set;}
        public ServiceDependencyDirectionResult Prerequisites {get;internal set;}
        public ServiceDependencyDirectionResult Dependents {get;internal set;}
    }

    internal sealed class ServiceDependencyLimits
    {
        internal int MaxDepth=6,MaxNodes=100,MaxEdges=250;
    }

    public static class ServiceDependencyOverview
    {
        private sealed class PendingNode
        {
            internal ServiceEntry Entry;
            internal int Depth;
        }

        public static ServiceDependencyOverviewResult Build(string selectedName,ServiceEntry[] inventory,DateTime completedUtc)
        {
            return BuildCore(selectedName,inventory,completedUtc,new ServiceDependencyLimits());
        }

        internal static ServiceDependencyOverviewResult BuildCore(string selectedName,ServiceEntry[] inventory,DateTime completedUtc,
            ServiceDependencyLimits limits)
        {
            if(!ValidName(selectedName))throw new ArgumentException("A valid selected service name is required.");
            if(inventory==null)throw new ArgumentNullException("inventory");
            if(limits==null||limits.MaxDepth<1||limits.MaxNodes<1||limits.MaxEdges<1)
                throw new ArgumentException("Invalid service dependency limits.");
            var result=new ServiceDependencyOverviewResult{
                SelectedName=selectedName,InventoryCompletedUtc=completedUtc.ToUniversalTime(),InventoryRows=inventory.Length,
                MaxDepth=limits.MaxDepth,MaxNodes=limits.MaxNodes,MaxEdges=limits.MaxEdges,
                Prerequisites=Empty(ServiceDependencyDirection.Prerequisites),
                Dependents=Empty(ServiceDependencyDirection.Dependents)
            };
            // The already captured full inventory is the only identity source.
            // Do not resolve a duplicate canonical name using a display name.
            var index=new Dictionary<string,List<ServiceEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in inventory){
                if(entry==null||!ValidName(entry.Name)){result.InvalidInventoryRows++;continue;}
                List<ServiceEntry> rows;
                if(!index.TryGetValue(entry.Name,out rows)){
                    rows=new List<ServiceEntry>();index.Add(entry.Name,rows);
                }
                rows.Add(entry);
            }
            List<ServiceEntry> candidates;
            if(!index.TryGetValue(selectedName,out candidates)){
                result.RootKind=ServiceDependencyReferenceKind.Missing;return result;
            }
            if(candidates.Count!=1){
                result.RootKind=ServiceDependencyReferenceKind.Ambiguous;
                result.RootDuplicateIdentities=candidates.Count;return result;
            }
            var selected=candidates[0];
            if(selected.State=="Missing"){
                result.RootKind=ServiceDependencyReferenceKind.Missing;return result;
            }
            result.RootKind=ServiceDependencyReferenceKind.Service;
            result.SelectedName=selected.Name;
            result.Root=Metadata(selected);
            result.Prerequisites=Walk(selected,index,ServiceDependencyDirection.Prerequisites,limits);
            result.Dependents=Walk(selected,index,ServiceDependencyDirection.Dependents,limits);
            return result;
        }

        private static bool ValidName(string name)
        {
            return !String.IsNullOrWhiteSpace(name)&&name.Length<=256&&name.IndexOf('\\')<0&&name.IndexOf('/')<0&&
                !name.Any(Char.IsControl);
        }
        private static bool ConfigurationAvailable(ServiceEntry entry)
        {
            return entry.Configuration!=null&&String.Equals(entry.Name,entry.Configuration.Name,StringComparison.OrdinalIgnoreCase);
        }
        private static string[] References(ServiceEntry entry,ServiceDependencyDirection direction)
        {
            if(direction==ServiceDependencyDirection.Dependents)return entry.Dependents;
            return ConfigurationAvailable(entry)?entry.Configuration.Dependencies:null;
        }
        private static ServiceDependencyNode Metadata(ServiceEntry entry)
        {
            var configuration=ConfigurationAvailable(entry)?entry.Configuration:null;
            return new ServiceDependencyNode{
                Name=entry.Name,DisplayName=entry.DisplayName,State=entry.State,
                StartupMode=configuration==null?(ServiceStartupMode?)null:configuration.Mode,
                Delayed=configuration!=null&&configuration.Delayed,
                LoadOrderGroup=configuration==null?null:configuration.LoadGroup
            };
        }
        private static ServiceDependencyDirectionResult Empty(ServiceDependencyDirection direction)
        {
            return new ServiceDependencyDirectionResult{Direction=direction,Links=new ServiceDependencyLink[0]};
        }

        private static ServiceDependencyDirectionResult Walk(ServiceEntry root,Dictionary<string,List<ServiceEntry>> index,
            ServiceDependencyDirection direction,ServiceDependencyLimits limits)
        {
            var result=Empty(direction);
            result.DirectLinksAvailable=References(root,direction)!=null;
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase){root.Name};
            var pending=new Queue<PendingNode>();
            pending.Enqueue(new PendingNode{Entry=root,Depth=0});
            var links=new List<ServiceDependencyLink>();
            // Breadth first: every direct link precedes deeper links, and the
            // first visit to a shared service uses its shortest observed depth.
            while(pending.Count>0&&!result.EdgeLimitReached){
                var source=pending.Dequeue();
                var references=References(source.Entry,direction);
                if(references==null)continue;
                var distinct=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(string reference in references){
                    if(result.ExaminedReferences>=limits.MaxEdges){result.EdgeLimitReached=true;break;}
                    result.ExaminedReferences++;
                    if(!distinct.Add(reference)){result.DuplicateReferences++;continue;}
                    var link=new ServiceDependencyLink{
                        Depth=source.Depth+1,SourceName=source.Entry.Name,Reference=reference,TargetName=reference
                    };
                    Resolve(link,index,direction,visited,pending,result,limits);
                    links.Add(link);
                }
            }
            result.InspectedNodes=visited.Count;
            MarkCycles(links);
            result.Links=links.ToArray();
            return result;
        }

        private static void Resolve(ServiceDependencyLink link,Dictionary<string,List<ServiceEntry>> index,
            ServiceDependencyDirection direction,HashSet<string> visited,Queue<PendingNode> pending,
            ServiceDependencyDirectionResult result,ServiceDependencyLimits limits)
        {
            string reference=link.Reference;
            if(reference!=null&&reference.StartsWith("+",StringComparison.Ordinal)){
                link.Kind=ValidName(reference.Substring(1))?ServiceDependencyReferenceKind.LoadOrderGroup:ServiceDependencyReferenceKind.Invalid;
                return;
            }
            if(!ValidName(reference)){link.Kind=ServiceDependencyReferenceKind.Invalid;return;}
            List<ServiceEntry> candidates;
            if(!index.TryGetValue(reference,out candidates)){link.Kind=ServiceDependencyReferenceKind.Missing;return;}
            if(candidates.Count!=1){
                link.Kind=ServiceDependencyReferenceKind.Ambiguous;
                link.DuplicateIdentities=candidates.Count;return;
            }
            var target=candidates[0];
            link.TargetName=target.Name;
            if(target.State=="Missing"){link.Kind=ServiceDependencyReferenceKind.Missing;return;}
            link.SharedLink=visited.Contains(target.Name);
            if(!link.SharedLink&&visited.Count>=limits.MaxNodes){
                link.Kind=ServiceDependencyReferenceKind.NodeLimit;result.NodeLimitReached=true;return;
            }
            link.Kind=ServiceDependencyReferenceKind.Service;
            link.Target=Metadata(target);
            var references=References(target,direction);
            link.FurtherLinksUnavailable=references==null;
            if(link.SharedLink)return;
            visited.Add(target.Name);
            if(references==null||references.Length==0)return;
            if(link.Depth>=limits.MaxDepth){
                link.DepthLimited=true;result.DepthLimitReached=true;return;
            }
            pending.Enqueue(new PendingNode{Entry=target,Depth=link.Depth});
        }

        private static void MarkCycles(List<ServiceDependencyLink> links)
        {
            // A repeated node can appear in an ordinary diamond. Mark a cycle
            // only if the collected, bounded resolved links contain a path
            // from the target back to the source.
            var graph=links.Where(link=>link.Kind==ServiceDependencyReferenceKind.Service)
                .GroupBy(link=>link.SourceName,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group=>group.Key,group=>group.Select(link=>link.TargetName).ToArray(),StringComparer.OrdinalIgnoreCase);
            foreach(var link in links.Where(item=>item.Kind==ServiceDependencyReferenceKind.Service))
                link.InObservedCycle=Reachable(link.TargetName,link.SourceName,graph);
        }
        private static bool Reachable(string start,string goal,Dictionary<string,string[]> graph)
        {
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending=new Stack<string>();pending.Push(start);
            while(pending.Count>0){
                string current=pending.Pop();
                if(String.Equals(current,goal,StringComparison.OrdinalIgnoreCase))return true;
                if(!visited.Add(current))continue;
                string[] targets;
                if(graph.TryGetValue(current,out targets))
                    foreach(string target in targets)pending.Push(target);
            }
            return false;
        }

        private static string T(bool en,string ru,string english){return en?english:ru;}
        private static string Visible(string value,string fallback)
        {
            if(String.IsNullOrWhiteSpace(value))return fallback;
            string visible=new string(value.Take(256).Select(c=>Char.IsControl(c)?'\ufffd':c).ToArray());
            return visible.Length==0?fallback:visible;
        }
        private static string StateLabel(string state,bool en)
        {
            switch(state){
                case "Running":return T(en,"Выполняется","Running");
                case "Stopped":return T(en,"Остановлена","Stopped");
                case "Paused":return T(en,"Приостановлена","Paused");
                case "StartPending":return T(en,"Запускается","Starting");
                case "StopPending":return T(en,"Останавливается","Stopping");
                case "PausePending":return T(en,"Приостанавливается","Pausing");
                case "ContinuePending":return T(en,"Возобновляется","Resuming");
                default:return T(en,"Недоступно","Unavailable");
            }
        }
        private static string ModeLabel(ServiceDependencyNode node,bool en)
        {
            switch(node.StartupMode){
                case ServiceStartupMode.Automatic:return node.Delayed?T(en,"Автоматически (отложенный)","Automatic (delayed)"):T(en,"Автоматически","Automatic");
                case ServiceStartupMode.Manual:return T(en,"Вручную","Manual");
                case ServiceStartupMode.Disabled:return T(en,"Отключена","Disabled");
                case ServiceStartupMode.Boot:return T(en,"Загрузочная","Boot");
                case ServiceStartupMode.System:return T(en,"Системная","System");
                default:return T(en,"Недоступно","Unavailable");
            }
        }
        private static string NodeDetails(ServiceDependencyNode node,bool en)
        {
            string details=T(en,"Состояние: ","State: ")+StateLabel(node.State,en)+" · "+
                T(en,"Тип запуска: ","Startup mode: ")+ModeLabel(node,en);
            if(!String.IsNullOrEmpty(node.LoadOrderGroup))
                details+=" · "+T(en,"Группа загрузки: ","Load-order group: ")+Visible(node.LoadOrderGroup,T(en,"Недоступно","Unavailable"));
            return details;
        }

        public static string Report(ServiceDependencyOverviewResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var report=new StringBuilder();
            report.AppendLine(T(en,"Сведения о зависимостях","Dependency details")+" — "+result.SelectedName);
            report.AppendLine(T(en,"Инвентаризация завершена (UTC): ","Inventory completed (UTC): ")+
                result.InventoryCompletedUtc.ToString("u",CultureInfo.InvariantCulture));
            report.AppendLine(T(en,"Инвентаризация содержит последовательные наблюдения Windows. Перед изменением службы требуется отдельная текущая проверка.",
                "The inventory contains sequential Windows observations. Service changes require their own current preflight."));
            report.AppendLine(T(en,"Пределы для каждого направления: ","Limits per direction: ")+result.MaxDepth+" "+
                T(en,"уровней","levels")+", "+result.MaxNodes+" "+T(en,"строк служб","service rows")+", "+result.MaxEdges+" "+
                T(en,"просмотренных ссылок","examined references")+".");
            if(result.InvalidInventoryRows>0)
                report.AppendLine(T(en,"Недействительных строк инвентаризации: ","Invalid inventory rows: ")+result.InvalidInventoryRows);
            if(result.RootKind!=ServiceDependencyReferenceKind.Service){
                report.AppendLine(result.RootKind==ServiceDependencyReferenceKind.Ambiguous?
                    T(en,"Имя выбранной службы неоднозначно в инвентаризации. Совпадающих строк: ","The selected canonical name is ambiguous in inventory. Matching rows: ")+result.RootDuplicateIdentities:
                    T(en,"Выбранная служба отсутствует в инвентаризации.","The selected service is missing from inventory."));
            }else{
                report.AppendLine(result.Root.Name+" ("+Visible(result.Root.DisplayName,result.Root.Name)+")");
                report.AppendLine(NodeDetails(result.Root,en));
            }
            AppendDirection(report,result.Prerequisites,en);
            AppendDirection(report,result.Dependents,en);
            return report.ToString();
        }

        private static void AppendDirection(StringBuilder report,ServiceDependencyDirectionResult direction,bool en)
        {
            report.AppendLine();
            report.AppendLine(direction.Direction==ServiceDependencyDirection.Prerequisites?
                T(en,"=== Службы, от которых зависит выбранная ===","=== Prerequisites of the selected service ==="):
                T(en,"=== Службы, зависящие от выбранной ===","=== Dependents of the selected service ==="));
            if(!direction.DirectLinksAvailable){
                report.AppendLine(T(en,"Прямые связи недоступны в сохранённой инвентаризации.","Direct links are unavailable in the captured inventory."));
                return;
            }
            report.AppendLine(T(en,"Прямых: ","Direct: ")+direction.Links.Count(link=>link.Depth==1)+" · "+
                T(en,"Транзитивных: ","Transitive: ")+direction.Links.Count(link=>link.Depth>1)+" · "+
                T(en,"Просмотрено служб: ","Service rows inspected: ")+direction.InspectedNodes);
            if(direction.DuplicateReferences>0)
                report.AppendLine(T(en,"Повторяющихся ссылок в отдельных списках: ","Duplicate references within individual lists: ")+direction.DuplicateReferences);
            if(direction.DepthLimitReached)report.AppendLine(T(en,"Достигнут предел глубины.","Depth limit reached."));
            if(direction.NodeLimitReached)report.AppendLine(T(en,"Достигнут предел числа служб.","Service row limit reached."));
            if(direction.EdgeLimitReached)report.AppendLine(T(en,"Достигнут предел числа ссылок.","Reference limit reached."));
            if(direction.Links.Length==0){
                report.AppendLine(T(en,"Прямые связи в этом поле инвентаризации отсутствуют.","No direct links were recorded in this inventory field."));
                return;
            }
            foreach(var link in direction.Links){
                report.AppendLine();
                string target=Visible(link.TargetName,T(en,"Недействительная ссылка","Invalid reference"));
                string statement=link.Kind==ServiceDependencyReferenceKind.LoadOrderGroup&&direction.Direction==ServiceDependencyDirection.Dependents?
                    link.SourceName+T(en," · ссылка на группу в списке зависимых служб "," · group reference in the dependent list ")+target:
                    direction.Direction==ServiceDependencyDirection.Prerequisites?
                    link.SourceName+T(en," зависит от "," depends on ")+target:
                    target+T(en," зависит от "," depends on ")+link.SourceName;
                report.AppendLine((link.Depth==1?T(en,"Прямая связь","Direct link"):T(en,"Уровень ","Depth ")+link.Depth)+" · "+statement);
                if(link.Kind==ServiceDependencyReferenceKind.Service){
                    if(!String.IsNullOrWhiteSpace(link.Target.DisplayName)&&link.Target.DisplayName!=link.Target.Name)
                        report.AppendLine(T(en,"Отображаемое имя: ","Display name: ")+Visible(link.Target.DisplayName,link.Target.Name));
                    report.AppendLine(NodeDetails(link.Target,en));
                    if(link.SharedLink)report.AppendLine(T(en,"Повторная ссылка на уже рассмотренную службу.","Shared link to an already inspected service."));
                    if(link.InObservedCycle)report.AppendLine(T(en,"Связь входит в наблюдаемый цикл.","Link participates in an observed cycle."));
                    if(link.FurtherLinksUnavailable)report.AppendLine(T(en,"Дальнейшие связи недоступны в инвентаризации.","Further links are unavailable in the inventory."));
                    if(link.DepthLimited)report.AppendLine(T(en,"Дальнейшие связи лежат за пределом глубины.","Further links exceed the depth limit."));
                }else{
                    switch(link.Kind){
                        case ServiceDependencyReferenceKind.LoadOrderGroup:
                            report.AppendLine(T(en,"Ссылка на группу загрузки. Конкретная служба не определена.","Load-order group reference. Individual service is unresolved."));break;
                        case ServiceDependencyReferenceKind.Missing:
                            report.AppendLine(T(en,"Служба по этой ссылке отсутствует в инвентаризации.","Referenced service is missing from inventory."));break;
                        case ServiceDependencyReferenceKind.Ambiguous:
                            report.AppendLine(T(en,"Неоднозначное имя. Совпадающих строк: ","Ambiguous canonical name. Matching rows: ")+link.DuplicateIdentities);break;
                        case ServiceDependencyReferenceKind.NodeLimit:
                            report.AppendLine(T(en,"Строка службы находится за пределом обзора.","Service row exceeds the inspection limit."));break;
                        default:
                            report.AppendLine(T(en,"Недействительная ссылка в сохранённом списке.","Invalid reference in captured list."));break;
                    }
                }
            }
        }
    }
}
