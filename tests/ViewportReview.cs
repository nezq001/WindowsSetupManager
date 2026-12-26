using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wsm;

internal static class ViewportReview {
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static Shell shell;
    static FrameworkElement viewport;
    static void Pump(int ms){
        var clock=Stopwatch.StartNew();
        do {
            var frame=new DispatcherFrame();
            shell.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }while(clock.ElapsedMilliseconds<ms);
        shell.UpdateLayout();
    }
    static T Field<T>(string name){return (T)typeof(Shell).GetField(name,Private).GetValue(shell);}
    static void Save(string name,double scale){
        var view=viewport;
        var image=new RenderTargetBitmap((int)Math.Round(view.ActualWidth*scale),(int)Math.Round(view.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        image.Render(view);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using(var output=File.Create(Path.Combine("review",name+".png")))png.Save(output);
    }
    static int Check(DependencyObject parent,FrameworkElement body,string key){
        int warnings=0;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
            var el=VisualTreeHelper.GetChild(parent,i) as FrameworkElement;
            if(el==null||!el.IsVisible)continue;
            if(el is Button||el is CheckBox||el is TextBox){
                var point=el.TranslatePoint(new Point(0,0),body);
                if(point.X<-2||point.X+el.ActualWidth>body.ActualWidth+2){
                    Console.WriteLine("CHECK {0} {1} left={2:F0} width={3:F0} body={4:F0}",key,el.GetType().Name,point.X,el.ActualWidth,body.ActualWidth);
                    warnings++;
                }
            }
            warnings+=Check(el,body,key);
        }
        return warnings;
    }
    [STAThread]
    public static int Main(){
        if(Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")return 9;
        Directory.CreateDirectory("review");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        shell=new Shell{ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
            Left=SystemParameters.VirtualScreenLeft-3000,Top=0};
        shell.Show();
        int total=0,warnings=0;
        string[] pages={"home","drivers","diagnostics","storage","network","security","apps","software","startup","services","privacy","repair","settings","optimization","profiles","tweaks","recovery"};
        foreach(bool english in new[]{false,true}){
            foreach(bool light in new[]{false,true}){
                typeof(Shell).GetField("welcomed",Private).SetValue(shell,true);
                typeof(Shell).GetField("en",Private).SetValue(shell,english);
                typeof(Shell).GetField("light",Private).SetValue(shell,light);
                typeof(Shell).GetMethod("Build",Private).Invoke(shell,null);
                // The hosted desktop may be smaller than the target. Keep the live
                // visual tree connected, but measure its root independently of HWND limits.
                viewport=(FrameworkElement)shell.Content;
                shell.Content=null;
                var canvas=new Canvas();
                canvas.Children.Add(viewport);
                shell.Content=canvas;
                foreach(string page in pages){
                    typeof(Shell).GetMethod("Go",Private).Invoke(shell,new object[]{page});
                    Pump(350);
                    var timer=Stopwatch.StartNew();
                    while(timer.Elapsed.TotalSeconds<50 && (Field<ProgressBar>("progress").Visibility==Visibility.Visible ||
                        (page=="home" && (Field<System.Threading.Tasks.Task<HomeAssessment>>("homeAssessmentTask")==null||
                        !Field<System.Threading.Tasks.Task<HomeAssessment>>("homeAssessmentTask").IsCompleted)))) Pump(100);
                    if(page=="apps"){
                        var results=Field<StackPanel>("body").Children.OfType<StackPanel>().FirstOrDefault(p=>
                            p.Children.OfType<TextBlock>().Any(t=>t.Text.StartsWith(english?"Reading Windows packages":"Чтение пакетов Windows")));
                        if(results!=null){
                            while(timer.Elapsed.TotalSeconds<50 && results.Children.Count<2)Pump(100);
                            if(results.Children.Count<2)throw new Exception("App inventory did not render");
                        }
                    }
                    foreach(int width in new[]{1366,1920,2560})foreach(int dpi in new[]{100,125,150}){
                        double scale=dpi/100d;
                        int height=width==1366?768:width==1920?1080:1440;
                        shell.Width=width/scale;shell.Height=height/scale;
                        viewport.Width=width/scale;viewport.Height=height/scale;
                        Pump(60);
                        if(Math.Abs(viewport.ActualWidth*scale-width)>1||Math.Abs(viewport.ActualHeight*scale-height)>1)
                            throw new Exception("Constrained viewport for "+page);
                        var body=Field<StackPanel>("body");
                        if(body.Children.Count<2)throw new Exception("Empty "+page);
                        string key=(english?"en":"ru")+(light?"-light-":"-dark-")+page+"-"+width+"-"+dpi;
                        warnings+=Check(body,body,key);
                        if((width==1366&&dpi==100)||((page=="home"||page=="tweaks"||page=="drivers")&&
                            (width==1366&&dpi==150||width==1920&&dpi==125||width==2560&&dpi==150)))Save(key,scale);
                        total++;
                    }
                }
            }
        }
        Console.WriteLine("LAYOUT {0} logical viewports, {1} potential horizontal overflows. Native monitor DPI not exercised.",total,warnings);
        shell.Close();app.Shutdown();
        return warnings==0?0:1;
    }
}
