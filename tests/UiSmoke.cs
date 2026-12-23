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

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (object item in LogicalTreeHelper.GetChildren(root))
            {
                var node = item as DependencyObject;
                if (node == null) continue;
                if (node is T) yield return (T)node;
                foreach (var child in Descendants<T>(node)) yield return child;
            }
        }

        private static void DriverSelection(bool english)
        {
            var candidates = new[] {
                new DriverCandidate { Instance="TEST-A", Name="Test device A", CurrentInf="oem1.inf", Inf="oem2.inf", Version="1.2", Provider="Fixture" },
                new DriverCandidate { Instance="TEST-B", Name="Test device B", CurrentInf="oem3.inf", Inf="oem4.inf", Version="2.0", Provider="Fixture" }
            };
            typeof(Shell).GetField("driverCandidates", Private).SetValue(window, candidates);
            Call("Go", "drivers");
            var panel = Field<StackPanel>("body");
            var list = Descendants<ComboBox>(panel).Single();
            Assert(list.Items.Count == 2, "Missing local package choices.");
            Assert(Descendants<CheckBox>(panel).Count(c=>c.Tag is DriverCandidate)==2, "Missing batch checkboxes.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Install checked drivers":"Установить выбранные драйверы")), "Missing batch action.");
            list.SelectedIndex = 1;
            Assert(Descendants<TextBlock>(panel).Any(t => t.Text.Contains("TEST-B") && t.Text.Contains("oem3.inf → oem4.inf")), "Selected device or INF is wrong.");
            Assert(Descendants<Button>(panel).Any(b => Equals(b.Content,english ? "Install selected package" : "Установить выбранный пакет")), "Missing installation preview entry point.");
        }
        private static void DriverCommandIdentities()
        {
            var validate = typeof(Shell).Assembly.GetType("Wsm.DriverCenter")
                .GetMethod("ValidCommand",BindingFlags.Static | BindingFlags.NonPublic);
            string hex = new String('a',64);
            string guid = "10b226b5-234d-4e93-a222-40cf92d3f873";
            Func<string,string,bool> valid = (op,id) => (bool)validate.Invoke(null,new object[]{op,id});
            Assert(valid("install",hex) && valid("rollback",guid.Replace("-","")) && valid("stage",guid+".2"),"Valid driver identity rejected.");
            Assert(!valid("install",hex+" ") && !valid("rollback"," "+guid.Replace("-","")) &&
                !valid("stage",guid+".02") && !valid("stage",guid+".2 /extra") &&
                !valid("install",@"C:\driver.inf") && !valid("unknown",hex),"Unexpected driver identity accepted.");
        }
        [STAThread]
        public static int Main()
        {
            try
            {
                DriverCommandIdentities();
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
                    DriverSelection(english);
                    Call("Go", "software");
                    Assert(Field<StackPanel>("body").Children.Count >= 4, "Missing software catalog.");
                }
                window.Close();
                application.Shutdown();
                Console.WriteLine("PASS: live Windows dashboard, 17 pages, RU/EN search, light and dark layouts, package catalog, driver package selection (no installation).");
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
