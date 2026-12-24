using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Linq;

namespace Wsm
{
    public partial class Shell
    {
        private sealed class FolderPickerOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public FolderPickerOwner(Window owner) { Handle = new WindowInteropHelper(owner).Handle; }
        }

        private void AddLargeFileTool(Panel tools)
        {
            tools.Children.Add(Btn(T("Анализ больших файлов","Analyze large files"),OpenLargeFileAnalyzer,false));
        }

        private void OpenLargeFileAnalyzer()
        {
            string folder;
            using(var picker=new System.Windows.Forms.FolderBrowserDialog{
                Description=T("Выберите локальную папку для просмотра размеров файлов.","Choose a local folder to inspect file sizes."),
                ShowNewFolderButton=false})
            {
                if(picker.ShowDialog(new FolderPickerOwner(this))!=System.Windows.Forms.DialogResult.OK)return;
                folder=picker.SelectedPath;
            }

            var dialog=new Window{
                Owner=this,Title=T("Анализ больших файлов","Large file analysis"),Width=Math.Min(850,Width-40),Height=Math.Min(650,Height-40),
                MinWidth=500,MinHeight=350,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Bg,Foreground=Fg,FontFamily=FontFamily
            };
            var layout=new DockPanel{Margin=new Thickness(18)};dialog.Content=layout;
            var header=new StackPanel{Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
            header.Children.Add(Txt(folder,16,Fg,true));
            header.Children.Add(Txt(T("Просмотр метаданных: имена, логические размеры, время изменения и выделенный объём, если он доступен. Проверка ограничена 100 000 записями.",
                "Read-only metadata scan: names, logical sizes, modification times and allocation information where available. The scan is limited to 100,000 entries."),13,Muted,false));

            var row=new WrapPanel{Margin=new Thickness(0,8,0,0)};header.Children.Add(row);
            var threshold=new ComboBox{MinWidth=124,Margin=new Thickness(0,0,8,6),Padding=Pad(6,5),VerticalAlignment=VerticalAlignment.Center};
            foreach(long mb in new[]{10L,100L,1024L})threshold.Items.Add(new ComboBoxItem{Content=mb==1024?"1 GiB":mb+" MiB",Tag=mb*1048576L});
            threshold.SelectedIndex=1;AutomationProperties.SetName(threshold,T("Минимальный размер файла","Minimum file size"));row.Children.Add(threshold);
            var status=Txt(T("Готово к анализу","Ready to scan"),12,Muted,false);header.Children.Add(status);
            var usage=new StackPanel{Margin=new Thickness(8,6,8,10)};
            var usageSection=new Expander{Header=Txt(T("Крупнейшие папки","Largest folders"),15,Fg,true),Content=usage,
                Foreground=Fg,IsExpanded=true,Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,10)};
            DockPanel.SetDock(usageSection,Dock.Top);layout.Children.Add(usageSection);
            var output=new TextBox{IsReadOnly=true,Background=Card,Foreground=Fg,BorderBrush=Line,Padding=Pad(12,10),
                FontSize=13,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            AutomationProperties.SetName(output,T("Результаты анализа больших файлов","Large file analysis results"));layout.Children.Add(output);
            CancellationTokenSource active=null;bool isClosed=false;bool english=en;
            var cancel=Btn(T("Отменить","Cancel"),delegate{if(active!=null)active.Cancel();},false);cancel.IsEnabled=false;
            Button scan=null;
            scan=Btn(T("Анализировать","Scan"),async delegate{
                if(active!=null)return;
                long minimum=(long)((ComboBoxItem)threshold.SelectedItem).Tag;
                var operation=new CancellationTokenSource();active=operation;
                scan.IsEnabled=false;threshold.IsEnabled=false;cancel.IsEnabled=true;output.Clear();usage.Children.Clear();usageSection.Visibility=Visibility.Collapsed;
                status.Text=T("Проверяем метаданные…","Reading metadata…");
                try{
                    var result=await Task.Run(()=>LargeFileAnalyzer.Analyze(folder,minimum,operation.Token));
                    if(!isClosed){
                        output.Text=LargeFileAnalyzer.Report(result,english);status.Text=LargeFileScanStatus(result);
                        if(result.LargestGroups.Length>0){
                            RenderLargeFileUsage(usage,result);
                            usageSection.Visibility=Visibility.Visible;
                        }
                    }
                }catch(OperationCanceledException){if(!isClosed)status.Text=T("Анализ отменён","Scan cancelled");}
                catch(Exception error){if(!isClosed){status.Text=T("Не удалось завершить анализ","Scan unavailable");output.Text=error.GetBaseException().Message;}}
                finally{active=null;operation.Dispose();if(!isClosed){scan.IsEnabled=true;threshold.IsEnabled=true;cancel.IsEnabled=false;}}
            },true);
            row.Children.Add(scan);row.Children.Add(cancel);
            dialog.Closed+=delegate{isClosed=true;if(active!=null)active.Cancel();};
            dialog.ShowDialog();
        }

        private string LargeFileScanStatus(LargeFileAssessment result)
        {
            return result.IsPartial ? T("Анализ завершён частично", "Scan results are partial") : T("Анализ завершён", "Scan complete");
        }

        private string LargeFileAllocationDetail(long bytes, int observed, int files, int multiLinked)
        {
            string allocation = observed == 0 ? T("Выделенный объём недоступен", "Allocation unavailable") :
                T("Наблюдаемый выделенный объём: ", "Observed allocation: ") + CleanupSize(bytes);
            return allocation + String.Format(T(" · Данные по {0} из {1} путей · Обнаружено путей с несколькими ссылками: {2}",
                " · Observed for {0} of {1} paths · Observed multi-linked paths: {2}"), observed, files, multiLinked);
        }

        private void RenderLargeFileUsage(Panel usage, LargeFileAssessment result)
        {
            usage.Children.Add(Txt(T("Доля логического объёма просмотренных файлов", "Share of examined logical file size"),12,Muted,false));
            usage.Children.Add(Txt(LargeFileAllocationDetail(result.ExaminedAllocationBytes, result.AllocationObservedFiles,
                result.ExaminedFiles, result.MultiLinkedFiles),12,Muted,false));
            usage.Children.Add(Txt(T("Выделенный объём суммируется по наблюдаемым путям; несколько ссылок могут относиться к одному файлу.",
                "Allocation is summed by observed path; multiple links may refer to the same file."),12,Muted,false));
            foreach(var group in result.LargestGroups.Take(4)){
                string label=group.DirectFiles?T("Файлы выбранной папки","Files in selected folder"):group.Path;
                string detail=T("Логический размер: ","Logical size: ")+CleanupSize(group.SizeBytes)+"  ·  "+group.FileCount;
                var line=new DockPanel{Margin=new Thickness(0,5,0,1)};
                var amount=Txt(detail,12,Muted,false);DockPanel.SetDock(amount,Dock.Right);line.Children.Add(amount);
                var name=Txt(label,12,Fg,false);name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;name.ToolTip=label;line.Children.Add(name);usage.Children.Add(line);
                usage.Children.Add(Txt(LargeFileAllocationDetail(group.AllocationBytes, group.AllocationObservedFiles,
                    group.FileCount, group.MultiLinkedFiles),12,Muted,false));
                var bar=new ProgressBar{Minimum=0,Maximum=100,Value=result.ExaminedBytes>0?Math.Min(100,group.SizeBytes*100.0/result.ExaminedBytes):0,
                    Height=5,Foreground=Accent,Background=Line};
                AutomationProperties.SetName(bar,label+" · "+detail);usage.Children.Add(bar);
            }
        }
    }
}
