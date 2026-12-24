using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private CancellationTokenSource executableTrustCancellation;

        private void AddExecutableTrustButton(Panel panel, string command, ExecutableTargetKind kind)
        {
            string path = ExecutableTrust.Resolve(command, kind);
            if (path == null) return;
            var button = Btn(T("Проверить подпись файла…", "Inspect file signature…"), () => ShowExecutableTrust(path), false);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(button, T("Проверить подпись файла ", "Inspect file signature ") + path);
            panel.Children.Add(button);
        }

        private void ShowExecutableTrust(string path)
        {
            if (closed || executableTrustCancellation != null) return;
            var source = new CancellationTokenSource();
            var dialog = new Window
            {
                Owner = this, Title = T("Подпись исполняемого файла", "Executable file signature"),
                Width = Math.Min(690, Width - 50), Height = Math.Min(450, Height - 50), MinWidth = 350, MinHeight = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Bg, Foreground = Fg, FontFamily = FontFamily
            };
            var layout = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = layout;
            var header = new StackPanel();
            header.Children.Add(Txt(path, 16, Fg, true));
            header.Children.Add(Txt(T("Проверка встроенной подписи использует локальные данные Windows. Файл не запускается.",
                "Embedded signature verification uses local Windows trust data. The file is never run."), 13, Muted, false));
            var status = Txt(T("Проверка подписи…", "Verifying signature…"), 13, Accent, true);
            status.Margin = new Thickness(0, 10, 0, 8);
            header.Children.Add(status);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);

            var tools = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            bool started = false, finished = false, dismissed = false;
            var cancel = Btn(T("Отменить проверку", "Cancel verification"), () =>
            {
                source.Cancel();
                status.Text = T("Отмена запрошена. Окно можно закрыть.", "Cancellation requested. You can close this window.");
            }, false);
            cancel.Click += delegate { cancel.IsEnabled = false; };
            tools.Children.Add(cancel);
            tools.Children.Add(Btn(T("Закрыть", "Close"), () => dialog.Close(), true));
            DockPanel.SetDock(tools, Dock.Bottom);
            layout.Children.Add(tools);
            var report = new TextBox
            {
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Card, Foreground = Fg,
                BorderBrush = Line, Padding = Pad(10, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            AutomationProperties.SetName(report, dialog.Title);
            layout.Children.Add(report);
            dialog.Closing += delegate { dismissed = true; if (!finished) source.Cancel(); };
            bool english = en;
            dialog.Loaded += async delegate
            {
                if (started) return;
                started = true;
                try
                {
                    var result = await Task.Run(() => ExecutableTrust.Read(path, ExecutableTargetKind.TaskPath, source.Token));
                    if (closed || dismissed) return;
                    if (source.IsCancellationRequested)
                    {
                        status.Text = T("Проверка отменена.", "Verification cancelled.");
                        return;
                    }
                    status.Text = T("Проверка завершена.", "Verification finished.");
                    report.Text = ExecutableTrust.Report(result, english);
                }
                catch (Exception)
                {
                    if (!closed && !dismissed) status.Text = T("Проверка недоступна.", "Verification unavailable.");
                }
                finally
                {
                    finished = true;
                    cancel.IsEnabled = false;
                    FinishExecutableTrust(source);
                }
            };
            executableTrustCancellation = source;
            UpdateStatus();
            try { dialog.ShowDialog(); }
            finally { if (!started) FinishExecutableTrust(source); }
        }

        private void FinishExecutableTrust(CancellationTokenSource source)
        {
            executableTrustCancellation = null;
            source.Dispose();
            if (!closed) UpdateStatus();
        }
    }
}
