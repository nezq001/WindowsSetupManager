using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private Task<StorageHealthSnapshot> storageHealthRead;
        private CancellationTokenSource storageHealthCancellation;
        private StorageHealthSnapshot storageHealthSnapshot;
        private string storageHealthNote;
        private bool storageHealthExpanded = true;

        private void RenderStorageHealthPanel()
        {
            var card = new StackPanel();
            var heading = new DockPanel();
            var tools = new WrapPanel();
            DockPanel.SetDock(tools, Dock.Right);
            heading.Children.Add(tools);
            heading.Children.Add(Txt(T("Состояние физических дисков", "Physical disk health"), 18, Fg, true));
            var events = Btn(T("События накопителей", "Storage events"), ShowStorageEvents, false);
            events.IsEnabled = storageEventCancellation == null;
            tools.Children.Add(events);
            card.Children.Add(heading);
            var check = Btn(storageHealthSnapshot == null ? T("Проверить физические диски", "Check physical disks") :
                T("Обновить данные дисков", "Refresh physical disks"), StartStorageHealthRead, false);
            check.IsEnabled = storageHealthRead == null;
            tools.Children.Add(check);
            var details = new StackPanel();
            var diskList = new ScrollViewer { Content = details, MaxHeight = 380,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Visibility = storageHealthExpanded ? Visibility.Visible : Visibility.Collapsed };
            if (storageHealthSnapshot != null && storageHealthSnapshot.Disks.Length > 0)
            {
                Button toggle = null;
                Func<string> toggleLabel = () => storageHealthExpanded ? T("Скрыть данные дисков", "Hide disk details") :
                    T("Показать данные дисков", "Show disk details");
                toggle = Btn(toggleLabel(), delegate
                {
                    storageHealthExpanded = !storageHealthExpanded;
                    diskList.Visibility = storageHealthExpanded ? Visibility.Visible : Visibility.Collapsed;
                    toggle.Content = toggleLabel();
                    AutomationProperties.SetName(toggle, (string)toggle.Content);
                }, false);
                tools.Children.Add(toggle);
            }
            card.Children.Add(Txt(T("Сведения поставщика Windows Storage Management. Доступность показателей зависит от оборудования и драйверов.",
                "Windows Storage Management provider data. Availability depends on the hardware and drivers."), 13, Muted, false));

            if (storageHealthRead != null)
            {
                var status = Txt(storageHealthCancellation.IsCancellationRequested ?
                    T("Отмена проверки дисков…", "Cancelling disk check…") :
                    T("Чтение состояния физических дисков…", "Reading physical disk health…"), 13, Accent, true);
                status.Margin = new Thickness(0, 7, 0, 4);
                card.Children.Add(status);
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { Height = 4, IsIndeterminate = true, Foreground = Accent });
                var source = storageHealthCancellation;
                var read = storageHealthRead;
                Button cancel = null;
                cancel = Btn(T("Отменить проверку дисков", "Cancel disk check"), delegate
                {
                    if (storageHealthRead != read || read.IsCompleted) return;
                    source.Cancel();
                    status.Text = T("Отмена проверки дисков…", "Cancelling disk check…");
                    cancel.IsEnabled = false;
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested && !read.IsCompleted;
                cancel.HorizontalAlignment = HorizontalAlignment.Left;
                cancel.Margin = new Thickness(0, 8, 0, 4);
                card.Children.Add(cancel);
            }
            else if (!String.IsNullOrEmpty(storageHealthNote))
                card.Children.Add(Txt(storageHealthNote, 13, Accent, false));
            else if (storageHealthSnapshot == null)
                card.Children.Add(Txt(T("Проверка ещё не запускалась.", "Disk check has not been started."), 13, Muted, false));

            if (storageHealthSnapshot != null)
            {
                var snapshot = storageHealthSnapshot;
                if (snapshot.CapturedUtc != DateTime.MinValue)
                    card.Children.Add(Txt(T("Получено: ", "Captured: ") + snapshot.CapturedUtc.ToLocalTime().ToString("g"), 12, Muted, false));
                if (snapshot.IsCancelled)
                    card.Children.Add(Txt(T("Проверка дисков отменена.", "Disk check cancelled."), 13, Accent, true));
                if (snapshot.IsLimited)
                    card.Children.Add(Txt(T("Достигнут предел сбора данных. Список неполный.", "The collection limit was reached. Results are partial."), 13, Accent, true));
                else if (snapshot.IsPartial)
                    card.Children.Add(Txt(T("Получена только часть данных.", "Only partial data was collected."), 13, Accent, true));
                if (!String.IsNullOrEmpty(snapshot.InventoryError))
                    card.Children.Add(Txt(StorageHealthInventoryError(snapshot.InventoryError), 13, Accent, true));
                if (snapshot.Disks.Length == 0 && snapshot.InventoryError == null && !snapshot.IsCancelled)
                    card.Children.Add(Txt(T("Windows не вернула записей о физических дисках.", "Windows returned no physical disk entries."), 13, Muted, false));
                if (snapshot.Disks.Length > 0)
                {
                    card.Children.Add(Txt(String.Format(T("Записей Windows: {0}", "Windows disk entries: {0}"), snapshot.Disks.Length), 13, Muted, false));
                    foreach (var disk in snapshot.Disks) RenderStorageHealthDisk(details, disk);
                    card.Children.Add(diskList);
                }
            }
            body.Children.Add(Surface(card));
        }

        private void StartStorageHealthRead()
        {
            if (storageHealthRead != null) return;
            var source = new CancellationTokenSource();
            storageHealthCancellation = source;
            storageHealthNote = null;
            storageHealthRead = Task.Run(() => StorageHealthInventory.Read(source.Token));
            Render();
            CompleteStorageHealthRead(storageHealthRead, source);
        }

        private async void CompleteStorageHealthRead(Task<StorageHealthSnapshot> read, CancellationTokenSource source)
        {
            try
            {
                var snapshot = await read;
                if (storageHealthRead == read) storageHealthSnapshot = snapshot;
            }
            catch (OperationCanceledException)
            {
                if (storageHealthRead == read) storageHealthNote = T("Проверка дисков отменена.", "Disk check cancelled.");
            }
            catch (Exception)
            {
                if (storageHealthRead == read) storageHealthNote = T("Не удалось получить состояние дисков от Windows.",
                    "Unable to read disk health from Windows.");
            }
            finally
            {
                if (storageHealthRead == read)
                {
                    storageHealthRead = null;
                    storageHealthCancellation = null;
                }
                source.Dispose();
                if (!closed && !busy && current == "storage" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }

        private string StorageHealthInventoryError(string error)
        {
            switch (error)
            {
                case "ProviderUnavailable": return T("Поставщик данных Windows недоступен.", "The Windows storage provider is unavailable.");
                case "ProviderFailure": return T("Поставщик данных Windows вернул ошибку.", "The Windows storage provider returned an error.");
                case "TimedOut": return T("Истекло время ожидания поставщика Windows.", "The Windows storage provider timed out.");
                default: return T("Состояние поставщика данных неизвестно.", "The storage provider status is unknown.");
            }
        }

        private string StorageHealthCode(ushort? code, string label)
        {
            if (!code.HasValue) return T("Недоступно", "Unavailable");
            if (label == null) return T("Неизвестный код ", "Unrecognized code ") + code.Value;
            return label + " (" + code.Value + ")";
        }

        // Windows MSFT_PhysicalDisk and MSFT_StorageFaultDomain provider code tables:
        // https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisk
        // https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagefaultdomain
        private string StorageHealthStatus(ushort? code)
        {
            string label = null;
            switch (code)
            {
                case 0: label = T("Исправен", "Healthy"); break;
                case 1: label = T("Предупреждение", "Warning"); break;
                case 2: label = T("Неисправен", "Unhealthy"); break;
                case 5: label = T("Неизвестно", "Unknown"); break;
            }
            return StorageHealthCode(code, label);
        }

        private string StorageHealthMedia(ushort? code)
        {
            string label = null;
            switch (code)
            {
                case 0: label = T("Не указан", "Unspecified"); break;
                case 3: label = "HDD"; break;
                case 4: label = "SSD"; break;
                case 5: label = "SCM"; break;
            }
            return StorageHealthCode(code, label);
        }

        private string StorageHealthBus(ushort? code)
        {
            string label = null;
            switch (code)
            {
                case 0: label = T("Неизвестно", "Unknown"); break;
                case 1: label = "SCSI"; break;
                case 2: label = "ATAPI"; break;
                case 3: label = "ATA"; break;
                case 4: label = "IEEE 1394"; break;
                case 5: label = "SSA"; break;
                case 6: label = "Fibre Channel"; break;
                case 7: label = "USB"; break;
                case 8: label = "RAID"; break;
                case 9: label = "iSCSI"; break;
                case 10: label = "SAS"; break;
                case 11: label = "SATA"; break;
                case 12: label = "SD"; break;
                case 13: label = "MMC"; break;
                case 14: label = T("Зарезервировано системой", "System reserved"); break;
                case 15: label = T("Виртуальный файловый диск", "File-backed virtual"); break;
                case 16: label = "Storage Spaces"; break;
                case 17: label = "NVMe"; break;
            }
            return StorageHealthCode(code, label);
        }

        private string StorageHealthOperation(ushort code)
        {
            string label = null;
            switch (code)
            {
                case 0: label = T("Неизвестно", "Unknown"); break;
                case 1: label = T("Особый статус производителя", "Vendor-specific status"); break;
                case 2: label = "OK"; break;
                case 3: label = T("Сниженная работоспособность", "Degraded"); break;
                case 4: label = T("Требует внимания", "Stressed"); break;
                case 5: label = T("Прогнозируемый отказ", "Predictive failure"); break;
                case 6: label = T("Ошибка", "Error"); break;
                case 7: label = T("Неустранимая ошибка", "Non-recoverable error"); break;
                case 8: label = T("Запуск", "Starting"); break;
                case 9: label = T("Остановка", "Stopping"); break;
                case 10: label = T("Остановлен", "Stopped"); break;
                case 11: label = T("Обслуживание", "In service"); break;
                case 12: label = T("Нет связи", "No contact"); break;
                case 13: label = T("Связь потеряна", "Lost communication"); break;
                case 14: label = T("Прервано", "Aborted"); break;
                case 15: label = T("Неактивен", "Dormant"); break;
                case 16: label = T("Ошибка зависимого устройства", "Supporting entity in error"); break;
                case 17: label = T("Операция завершена", "Completed"); break;
                case 18: label = T("Зарезервировано системой", "System reserved"); break;
                case 19: label = T("Перемещение", "Relocating"); break;
                case 0xD004: label = T("Отказ носителя", "Failed media"); break;
                case 0xD005: label = T("Разделён", "Split"); break;
                case 0xD006: label = T("Устаревшие метаданные", "Stale metadata"); break;
                case 0xD007: label = T("Ошибка ввода-вывода", "I/O error"); break;
                case 0xD008: label = T("Нераспознанные метаданные", "Unrecognized metadata"); break;
            }
            return StorageHealthCode(code, label);
        }

        private string StorageReliabilityLabel(StorageReliabilityState state)
        {
            switch (state)
            {
                case StorageReliabilityState.Available: return T("Получены", "Reported");
                case StorageReliabilityState.NotReported: return T("Устройство не предоставило данные", "Device did not report data");
                case StorageReliabilityState.Ambiguous: return T("Неоднозначная идентификация диска", "Ambiguous disk identity");
                case StorageReliabilityState.IdentityMismatch: return T("Идентификация диска изменилась", "Disk identity mismatch");
                case StorageReliabilityState.ProviderFailure: return T("Ошибка поставщика данных", "Provider error");
                case StorageReliabilityState.TimedOut: return T("Истекло время ожидания", "Timed out");
                case StorageReliabilityState.Cancelled: return T("Запрос отменён", "Request cancelled");
                default: return T("Данные не прочитаны", "Data not read");
            }
        }

        private string StorageHealthSize(ulong? value)
        {
            if (!value.HasValue) return T("Недоступно", "Unavailable");
            return value.Value <= (ulong)long.MaxValue ? CleanupSize((long)value.Value) : value.Value.ToString("N0") + T(" Б", " B");
        }

        private string StorageHealthNumber(ulong? value, string units)
        {
            return value.HasValue ? value.Value.ToString("N0") + units : T("Недоступно", "Unavailable");
        }

        private void RenderStorageHealthDisk(Panel list, StorageHealthDisk disk)
        {
            var row = new StackPanel();
            string name = String.IsNullOrWhiteSpace(disk.FriendlyName) ?
                T("Физический диск без имени", "Unnamed physical disk") : disk.FriendlyName;
            row.Children.Add(Txt(name, 15, Fg, true));
            row.Children.Add(Txt(T("Состояние по данным Windows: ", "Windows-reported health: ") + StorageHealthStatus(disk.HealthStatus),
                13, disk.HealthStatus == 1 || disk.HealthStatus == 2 ? Accent : Fg, true));
            row.Children.Add(Txt(T("Размер: ", "Size: ") + StorageHealthSize(disk.SizeBytes) +
                "  ·  " + T("Носитель: ", "Media: ") + StorageHealthMedia(disk.MediaType) +
                "  ·  " + T("Шина: ", "Bus: ") + StorageHealthBus(disk.BusType), 12, Muted, false));
            string operations = disk.OperationalStatus == null || disk.OperationalStatus.Length == 0 ? T("Недоступно", "Unavailable") :
                String.Join(", ", disk.OperationalStatus.Select(StorageHealthOperation));
            row.Children.Add(Txt(T("Рабочий статус: ", "Operational status: ") + operations, 12, Muted, false));
            row.Children.Add(Txt(T("Показатели надёжности: ", "Reliability counters: ") + StorageReliabilityLabel(disk.ReliabilityState),
                13, disk.ReliabilityState == StorageReliabilityState.Available ? Fg : Muted, false));
            if (disk.ReliabilityState == StorageReliabilityState.Available && disk.Reliability != null)
            {
                var counter = disk.Reliability;
                var values = new StackPanel { Margin = new Thickness(18, 4, 0, 3) };
                // TemperatureMax and Wear have specific provider semantics:
                // https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-storagereliabilitycounter
                values.Children.Add(Txt(T("Температура: ", "Temperature: ") + StorageHealthNumber(counter.TemperatureCelsius, " °C"), 13, Fg, false));
                values.Children.Add(Txt(T("Макс. рабочая температура: ", "Maximum operating temperature: ") +
                    StorageHealthNumber(counter.TemperatureMaxCelsius, " °C"), 13, Fg, false));
                values.Children.Add(Txt(T("Износ по данным устройства: ", "Device-reported wear: ") + StorageHealthNumber(counter.WearPercent, "%"), 13, Fg, false));
                values.Children.Add(Txt(T("Часы работы: ", "Power-on hours: ") + StorageHealthNumber(counter.PowerOnHours, T(" ч", " h")), 13, Fg, false));
                values.Children.Add(Txt(T("Ошибки чтения всего: ", "Total read errors: ") + StorageHealthNumber(counter.ReadErrorsTotal, String.Empty), 13, Fg, false));
                values.Children.Add(Txt(T("Неисправленные ошибки чтения: ", "Uncorrected read errors: ") +
                    StorageHealthNumber(counter.ReadErrorsUncorrected, String.Empty), 13, Fg, false));
                values.Children.Add(Txt(T("Ошибки записи всего: ", "Total write errors: ") + StorageHealthNumber(counter.WriteErrorsTotal, String.Empty), 13, Fg, false));
                values.Children.Add(Txt(T("Неисправленные ошибки записи: ", "Uncorrected write errors: ") +
                    StorageHealthNumber(counter.WriteErrorsUncorrected, String.Empty), 13, Fg, false));
                var expander = new Expander { Header = T("Подробнее", "Details"), Content = values, Foreground = Fg,
                    Margin = new Thickness(0, 4, 0, 0) };
                AutomationProperties.SetName(expander, T("Показатели надёжности ", "Reliability counters ") + name);
                row.Children.Add(expander);
            }
            list.Children.Add(new Border { Child = row, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 8, 0, 8) });
        }
    }
}
