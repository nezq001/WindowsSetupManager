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
        private CancellationTokenSource storageTrimCancellation;

        private void AddVolumeTrimCheck(Panel row, StorageVolumeInfo volume)
        {
            if (!VolumeTrimDiagnostics.Eligible(volume)) return;
            var button = Btn(T("TRIM устройства", "Device TRIM status"), () => ShowVolumeStorageQuery(volume, false), false);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.IsEnabled = storageTrimCancellation == null;
            AutomationProperties.SetName(button, T("TRIM устройства ", "Device TRIM status ") + volume.Name);
            row.Children.Add(button);
        }

        private void AddVolumeExtentCheck(Panel row, StorageVolumeInfo volume)
        {
            if (!VolumeExtentDiagnostics.Eligible(volume)) return;
            var button = Btn(T("Расположение на дисках", "Disk layout"), () => ShowVolumeStorageQuery(volume, true), false);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.IsEnabled = storageTrimCancellation == null;
            AutomationProperties.SetName(button, T("Расположение на дисках ", "Disk layout ") + volume.Name);
            row.Children.Add(button);
        }

        private void ShowVolumeStorageQuery(StorageVolumeInfo selected, bool extent)
        {
            if (closed || storageTrimCancellation != null || !VolumeTrimDiagnostics.Eligible(selected)) return;
            var source = new CancellationTokenSource();
            storageTrimCancellation = source;
            var dialog = new Window { Owner = this, Title = (extent ? T("Расположение на дисках", "Disk layout") : T("TRIM устройства", "Device TRIM status")) + " — " + selected.Name,
                Width = Math.Min(690, Width - 50), Height = Math.Min(495, Height - 50), MinWidth = 350, MinHeight = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Bg, Foreground = Fg, FontFamily = FontFamily };
            var layout = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = layout;
            var header = new StackPanel();
            header.Children.Add(Txt(selected.Name, 18, Fg, true));
            header.Children.Add(Txt(extent ? T("Запрос расположения тома на дисках. Только чтение. Текущий вызов Windows может завершиться позже отмены.", "Read-only disk layout query for this volume. The current Windows call may finish after cancellation.") : T("Запрос дескриптора устройства наблюдаемого тома. Только чтение. Текущий вызов Windows может завершиться позже отмены.",
                "Read-only device descriptor query for this volume. The current Windows call may finish after cancellation."), 13, Muted, false));
            var status = Txt(extent ? T("Чтение расположения…", "Reading disk layout…") : T("Чтение состояния TRIM…", "Reading TRIM status…"), 13, Accent, true);
            status.Margin = new Thickness(0, 10, 0, 8);
            header.Children.Add(status);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);
            var tools = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            bool finished = false, dismissed = false;
            Button cancel = null;
            Action requestCancellation = delegate
            {
                if (finished || source.IsCancellationRequested) return;
                source.Cancel();
                status.Text = T("Отмена запрошена. Окно можно закрыть.", "Cancellation requested. You can close this window.");
                cancel.IsEnabled = false;
            };
            cancel = Btn(extent ? T("Отменить чтение расположения", "Cancel disk layout read") : T("Отменить чтение TRIM", "Cancel TRIM read"), requestCancellation, false);
            tools.Children.Add(cancel);
            tools.Children.Add(Btn(T("Закрыть", "Close"), () => dialog.Close(), true));
            DockPanel.SetDock(tools, Dock.Bottom);
            layout.Children.Add(tools);
            var report = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Card, Foreground = Fg,
                BorderBrush = Line, Padding = Pad(10, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(report, extent ? T("Отчёт расположения тома", "Volume disk layout report") : T("Отчёт TRIM устройства", "Device TRIM report"));
            layout.Children.Add(report);
            dialog.Closing += delegate
            {
                dismissed = true;
                if (!finished) requestCancellation();
            };
            bool started = false;
            dialog.Loaded += async delegate
            {
                if (started) return;
                started = true;
                try
                {
                    string detail;
                    bool reported;
                    if (extent)
                    {
                        var result = await Task.Run(() => VolumeExtentDiagnostics.Read(selected, source.Token));
                        detail = VolumeExtentDiagnostics.Report(result, en);
                        reported = result.Status == VolumeExtentStatus.Reported;
                    }
                    else
                    {
                        var result = await Task.Run(() => VolumeTrimDiagnostics.Read(selected, source.Token));
                        detail = VolumeTrimDiagnostics.Report(result, en);
                        reported = result.Status == VolumeTrimStatus.Reported;
                    }
                    if (closed || dismissed) return;
                    if (source.IsCancellationRequested)
                    {
                        status.Text = T("Чтение отменено.", "Read cancelled.");
                        return;
                    }
                    report.Text = detail;
                    status.Text = reported ? T("Состояние получено.", "Status received.") :
                        T("Наблюдение ограничено.", "Observation limited.");
                }
                catch (Exception) { if (!closed && !dismissed) status.Text = T("Показатель недоступен.", "Device indicator unavailable."); }
                finally
                {
                    finished = true;
                    cancel.IsEnabled = false;
                    if (storageTrimCancellation == source)
                    {
                        storageTrimCancellation = null;
                        source.Dispose();
                        if (!closed && !busy && dismissed && current == "storage" && String.IsNullOrWhiteSpace(search.Text)) Render();
                        else if (!closed) UpdateStatus();
                    }
                }
            };
            UpdateStatus();
            try { dialog.ShowDialog(); }
            finally
            {
                if (!started && storageTrimCancellation == source)
                { storageTrimCancellation = null; source.Dispose(); }
                if (!closed && !busy && storageTrimCancellation == source && current == "storage" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }
    }
}
