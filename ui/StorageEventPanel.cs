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
        private CancellationTokenSource storageEventCancellation;

        private void ShowStorageEvents()
        {
            if (closed || storageEventCancellation != null) return;
            var cancellation = new CancellationTokenSource();
            storageEventCancellation = cancellation;
            var dialog = new Window { Owner = this, Title = T("События накопителей", "Storage events"),
                Width = Math.Min(820, Width - 50), Height = Math.Min(660, Height - 50), MinWidth = 360, MinHeight = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Bg, Foreground = Fg, FontFamily = FontFamily };
            var layout = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = layout;
            var header = new StackPanel();
            header.Children.Add(Txt(T("Журнал накопителей за 30 дней", "Storage events from the last 30 days"), 18, Fg, true));
            header.Children.Add(Txt(T("Критические события, ошибки и предупреждения выбранных поставщиков журнала System. До 200 записей и 15 секунд чтения; текущий вызов Windows может завершиться позднее.",
                "Critical events, errors and warnings from selected System log providers. Up to 200 records and a 15-second reading budget; the current Windows call may finish later."), 13, Muted, false));
            var status = Txt(T("Чтение журнала…", "Reading event log…"), 13, Accent, true);
            status.Margin = new Thickness(0, 10, 0, 8);
            header.Children.Add(status);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);
            var controls = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            bool finished = false;
            Button cancel = null;
            Action requestCancellation = delegate
            {
                if (finished || cancellation.IsCancellationRequested) return;
                cancellation.Cancel();
                status.Text = T("Запрошена отмена. Ожидается завершение вызова Windows.", "Cancellation requested. Waiting for the Windows call.");
                cancel.IsEnabled = false;
            };
            cancel = Btn(T("Отменить чтение", "Cancel scan"), requestCancellation, false);
            controls.Children.Add(cancel);
            var close = Btn(T("Закрыть", "Close"), () => dialog.Close(), true);
            close.IsEnabled = false;
            controls.Children.Add(close);
            DockPanel.SetDock(controls, Dock.Bottom);
            layout.Children.Add(controls);
            var report = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Card, Foreground = Fg,
                BorderBrush = Line, Padding = Pad(10, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(report, T("Отчёт о событиях накопителей", "Storage event report"));
            layout.Children.Add(report);
            dialog.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                if (!finished) { args.Cancel = true; requestCancellation(); }
            };
            dialog.Loaded += async delegate
            {
                try
                {
                    var result = await Task.Run(() => StorageEventDiagnostics.Read(cancellation.Token));
                    if (!closed)
                    {
                        report.Text = StorageEventDiagnostics.Report(result, en);
                        status.Text = result.IsPartial ? T("Чтение завершено с ограничениями.", "Reading finished with limitations.") : T("Чтение завершено.", "Reading finished.");
                    }
                }
                catch (Exception) { status.Text = T("Чтение журнала недоступно.", "Event log reading unavailable."); }
                finally
                {
                    finished = true;
                    cancel.IsEnabled = false;
                    close.IsEnabled = true;
                }
            };
            UpdateStatus();
            try { dialog.ShowDialog(); }
            finally
            {
                cancellation.Cancel();
                storageEventCancellation = null;
                cancellation.Dispose();
                if (!closed) UpdateStatus();
            }
        }
    }
}
