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
        private enum VolumeQuery { Trim, Extents, Dirty }

        private void AddVolumeTrimCheck(Panel row, StorageVolumeInfo volume)
        {
            if (!VolumeTrimDiagnostics.Eligible(volume)) return;
            var button = Btn(T("TRIM устройства", "Device TRIM status"), () => ShowVolumeStorageQuery(volume, VolumeQuery.Trim), false);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.IsEnabled = storageTrimCancellation == null;
            AutomationProperties.SetName(button, T("TRIM устройства ", "Device TRIM status ") + volume.Name);
            row.Children.Add(button);
        }

        private void AddVolumeExtentCheck(Panel row, StorageVolumeInfo volume)
        {
            if (!VolumeExtentDiagnostics.Eligible(volume)) return;
            var button = Btn(T("Расположение на дисках", "Disk layout"), () => ShowVolumeStorageQuery(volume, VolumeQuery.Extents), false);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.IsEnabled = storageTrimCancellation == null;
            AutomationProperties.SetName(button, T("Расположение на дисках ", "Disk layout ") + volume.Name);
            row.Children.Add(button);
        }

        private void AddVolumeDirtyCheck(Panel row, StorageVolumeInfo volume)
        {
            if (!VolumeDirtyDiagnostics.Eligible(volume)) return;
            var button = Btn(T("Флаг состояния файловой системы", "Filesystem dirty flag"), () => ShowVolumeStorageQuery(volume, VolumeQuery.Dirty), false);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.IsEnabled = storageTrimCancellation == null;
            AutomationProperties.SetName(button, T("Флаг состояния файловой системы ", "Filesystem dirty flag ") + volume.Name);
            row.Children.Add(button);
        }

        private void ShowVolumeStorageQuery(StorageVolumeInfo selected, VolumeQuery query)
        {
            if (closed || storageTrimCancellation != null || !VolumeTrimDiagnostics.Eligible(selected)) return;
            if (query == VolumeQuery.Dirty && !VolumeDirtyDiagnostics.Eligible(selected)) return;
            string title, description, reading, cancellationLabel, reportLabel;
            switch (query)
            {
                case VolumeQuery.Dirty:
                    title = T("Флаг состояния файловой системы", "Filesystem dirty flag");
                    description = T("Чтение текущего флага состояния NTFS.", "Read the current NTFS dirty flag.");
                    reading = T("Чтение флага…", "Reading dirty flag…");
                    cancellationLabel = T("Отменить чтение флага", "Cancel dirty flag read");
                    reportLabel = T("Отчёт состояния файловой системы", "Filesystem dirty flag report");
                    break;
                case VolumeQuery.Extents:
                    title = T("Расположение на дисках", "Disk layout");
                    description = T("Запрос расположения тома на дисках.", "Disk layout query for this volume.");
                    reading = T("Чтение расположения…", "Reading disk layout…");
                    cancellationLabel = T("Отменить чтение расположения", "Cancel disk layout read");
                    reportLabel = T("Отчёт расположения тома", "Volume disk layout report");
                    break;
                default:
                    title = T("TRIM устройства", "Device TRIM status");
                    description = T("Запрос дескриптора устройства наблюдаемого тома.", "Device descriptor query for this volume.");
                    reading = T("Чтение состояния TRIM…", "Reading TRIM status…");
                    cancellationLabel = T("Отменить чтение TRIM", "Cancel TRIM read");
                    reportLabel = T("Отчёт TRIM устройства", "Device TRIM report");
                    break;
            }
            var source = new CancellationTokenSource();
            storageTrimCancellation = source;
            var dialog = new Window { Owner = this, Title = title + " — " + selected.Name,
                Width = Math.Min(690, Width - 50), Height = Math.Min(495, Height - 50), MinWidth = 350, MinHeight = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Bg, Foreground = Fg, FontFamily = FontFamily };
            var layout = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = layout;
            var header = new StackPanel();
            header.Children.Add(Txt(selected.Name, 18, Fg, true));
            header.Children.Add(Txt(description + " " + T("Только чтение. Текущий вызов Windows может завершиться позже отмены.",
                "Read only. The current Windows call may finish after cancellation."), 13, Muted, false));
            var status = Txt(reading, 13, Accent, true);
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
            cancel = Btn(cancellationLabel, requestCancellation, false);
            tools.Children.Add(cancel);
            tools.Children.Add(Btn(T("Закрыть", "Close"), () => dialog.Close(), true));
            DockPanel.SetDock(tools, Dock.Bottom);
            layout.Children.Add(tools);
            var report = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Card, Foreground = Fg,
                BorderBrush = Line, Padding = Pad(10, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(report, reportLabel);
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
                    if (query == VolumeQuery.Dirty)
                    {
                        var result = await Task.Run(() => VolumeDirtyDiagnostics.Read(selected, source.Token));
                        detail = VolumeDirtyDiagnostics.Report(result, en);
                        reported = result.Status == VolumeDirtyStatus.Reported;
                    }
                    else if (query == VolumeQuery.Extents)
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
