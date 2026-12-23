using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Wsm.Tests
{
    public static class UiSmoke
    {
        private static Shell window;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static T Field<T>(string name)
        {
            return (T)typeof(Shell).GetField(name, Private).GetValue(window);
        }

        private static void Call(string method, params object[] args)
        {
            typeof(Shell).GetMethod(method, Private).Invoke(window, args);
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                window = new Shell {
                    ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.VirtualScreenLeft - 1400, Top = SystemParameters.VirtualScreenTop
                };
                window.Show();
                var clock = Stopwatch.StartNew();
                var inventory = Field<Dictionary<string,string>>("cache");
                while (!inventory.Keys.Any(k => k.StartsWith("home/")) && clock.Elapsed.TotalSeconds < 180)
                {
                    Pump();
                    Thread.Sleep(45);
                }
                Assert(inventory.Any(kv => kv.Key.StartsWith("home/") && kv.Value.Contains("Windows")), "Dashboard inventory did not finish.");
                string[] pages = {"profiles","optimization","tweaks","software","recovery","drivers","diagnostics","storage","network","security","apps","startup","services","privacy","repair","settings","home"};
                foreach (var page in pages)
                {
                    Call("Go", page);
                    Pump();
                    window.UpdateLayout();
                    Assert(Field<StackPanel>("body").Children.Count >= 2, "Missing content: " + page);
                    var active = Field<Dictionary<string,CancellationTokenSource>>("cancellation");
                    foreach (var item in active.Where(kv => kv.Key.StartsWith(page + "/")).ToArray()) item.Value.Cancel();
                }
                foreach (bool english in new[] {false, true})
                {
                    typeof(Shell).GetField("en", Private).SetValue(window, english);
                    typeof(Shell).GetField("light", Private).SetValue(window, english);
                    Call("Build");
                    Call("Go", "profiles");
                    var search = Field<TextBox>("search");
                    search.Text = english ? "file extensions" : "расширения";
                    Pump();
                    Assert(Field<StackPanel>("body").Children.OfType<Button>().Any(), "Global settings search returned no results.");
                    search.Clear();
                    Call("Go", "software");
                    Assert(Field<StackPanel>("body").Children.Count >= 4, "Missing software catalog.");
                }
                window.Close();
                application.Shutdown();
                Console.WriteLine("PASS: live Windows dashboard, 17 pages, RU/EN search, light and dark layouts, package catalog.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.GetBaseException());
                return 1;
            }
        }
    }
}
