using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private Task<RestorePointInventory> restorePointRead;
        private CancellationTokenSource restorePointCancellation;
        private RestorePointInventory restorePointInventory;
        private RestorePointCreationResult restorePointCreation;
        private string restorePointNote;
        private bool restorePointCreating;

        private void RenderSystemRestorePointPanel()
        {
            var card = new StackPanel();
            card.Children.Add(Txt(T("Точки восстановления Windows", "Windows restore points"), 18, Fg, true));
            card.Children.Add(Txt(T("Точка восстановления предназначена для системных изменений Windows. Журналы Winquora и резервные копии файлов остаются необходимыми.",
                "Restore points cover Windows system changes. Winquora journals and file backups remain relevant."), 13, Muted, false));
            var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            card.Children.Add(actions);
            var refresh = Btn(T("Обновить точки восстановления", "Refresh restore points"), StartRestorePointRead, false);
            refresh.IsEnabled = restorePointRead == null && !restorePointCreating;
            actions.Children.Add(refresh);
            var create = Btn(T("Создать точку восстановления…", "Create restore point…"), ConfirmRestorePointCreation, true);
            create.IsEnabled = restorePointRead == null && !restorePointCreating && restorePointInventory != null && restorePointInventory.CanPrepare;
            actions.Children.Add(create);
            if (restorePointRead != null)
            {
                var read = restorePointRead;
                var source = restorePointCancellation;
                var status = Txt(source.IsCancellationRequested ? T("Отмена чтения точек…", "Cancelling restore point read…") :
                    T("Чтение точек восстановления…", "Reading restore points…"), 13, Accent, true);
                card.Children.Add(status);
                Button cancel = null;
                cancel = Btn(T("Отменить чтение точек", "Cancel restore point read"), delegate
                {
                    if (restorePointRead != read) return;
                    source.Cancel();
                    status.Text = T("Отмена чтения точек…", "Cancelling restore point read…");
                    cancel.IsEnabled = false;
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested;
                actions.Children.Add(cancel);
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
            }
            else if (restorePointCreating)
            {
                card.Children.Add(Txt(T("Создание или проверка точки восстановления выполняется Windows. Отправленный запрос нельзя отозвать.",
                    "Windows is creating or verifying the restore point. A submitted request cannot be recalled."), 13, Accent, true));
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
            }
            else if (!String.IsNullOrEmpty(restorePointNote)) card.Children.Add(Txt(restorePointNote, 13, Muted, false));
            else if (restorePointInventory == null && restorePointCreation == null)
                card.Children.Add(Txt(T("Обновите список для проверки поддержки и доступных точек.", "Refresh to check support and available restore points."), 13, Muted, false));

            if (restorePointInventory != null) RenderRestorePointInventory(card, restorePointInventory);
            if (restorePointCreation != null)
            {
                card.Children.Add(Txt(T("Результат создания", "Creation result"), 16, Fg, true));
                card.Children.Add(Txt(FormatRestorePointCreation(restorePointCreation), 13, Muted, false));
            }
            body.Children.Add(Surface(card));
        }

        private void RenderRestorePointInventory(StackPanel card, RestorePointInventory inventory)
        {
            string status;
            switch (inventory.Status)
            {
                case RestorePointInventoryStatus.Complete: status = T("Список получен полностью.", "Complete inventory received."); break;
                case RestorePointInventoryStatus.Partial: status = T("Список неполный.", "Inventory is partial."); break;
                case RestorePointInventoryStatus.Cancelled: status = T("Чтение точек отменено.", "Restore point read cancelled."); break;
                default: status = T("Поставщик восстановления недоступен.", "System Restore provider unavailable."); break;
            }
            card.Children.Add(Txt(status, 13, inventory.Status == RestorePointInventoryStatus.Complete ? Fg : Accent, true));
            card.Children.Add(Txt(inventory.ClientWindows ? T("Клиентская Windows подтверждена.", "Windows client confirmed.") :
                T("Клиентская Windows не подтверждена.", "Windows client not confirmed."), 12, Muted, false));
            card.Children.Add(Txt(inventory.Administrator ? T("Права администратора доступны.", "Administrator access available.") :
                T("Для создания точки требуются права администратора.", "Creating a restore point requires administrator access."), 12, Muted, false));
            if (inventory.ObservedUtc != DateTime.MinValue)
                card.Children.Add(Txt(T("Получено: ", "Observed: ") + inventory.ObservedUtc.ToLocalTime().ToString("g"), 12, Muted, false));
            if (!String.IsNullOrEmpty(inventory.Detail)) card.Children.Add(Txt(inventory.Detail, 12, Muted, false));
            var rows = new StackPanel();
            foreach (var point in inventory.Points ?? new RestorePointInfo[0])
                rows.Children.Add(Txt(FormatRestorePoint(point), 13, Fg, false));
            if (rows.Children.Count == 0 && inventory.Status == RestorePointInventoryStatus.Complete)
                card.Children.Add(Txt(T("Точки восстановления отсутствуют.", "No restore points reported."), 13, Muted, false));
            if (rows.Children.Count > 0)
                card.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }

        private string FormatRestorePoint(RestorePointInfo point)
        {
            return T("Номер: ", "Sequence: ") + point.Sequence + " · " +
                (point.CreatedUtc.HasValue ? point.CreatedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.ffffff") :
                    T("Время недоступно", "Time unavailable")) + Environment.NewLine +
                (point.Description ?? T("Описание недоступно", "Description unavailable"));
        }

        private string FormatRestorePointCreation(RestorePointCreationResult result)
        {
            var report = new StringBuilder();
            switch (result.Status)
            {
                case RestorePointCreationStatus.Confirmed:
                    report.AppendLine(result.Point != null ? T("Создание точной новой точки подтверждено.", "Exact new restore point confirmed.") :
                        T("Создание точки не подтверждено.", "Restore point creation unconfirmed.")); break;
                case RestorePointCreationStatus.Unconfirmed: report.AppendLine(T("Создание точки не подтверждено.", "Restore point creation unconfirmed.")); break;
                case RestorePointCreationStatus.ProviderFailed: report.AppendLine(T("Поставщик Windows вернул ошибку.", "Windows provider returned an error.")); break;
                case RestorePointCreationStatus.Cancelled: report.AppendLine(T("Запрос отменён.", "Request cancelled.")); break;
                default: report.AppendLine(T("Запрос отклонён.", "Request rejected.")); break;
            }
            report.AppendLine(result.Description);
            if (result.ProviderCode.HasValue) report.AppendLine(T("Код поставщика: ", "Provider code: ") + result.ProviderCode.Value);
            if (result.Status == RestorePointCreationStatus.Confirmed && result.Point != null) report.AppendLine(FormatRestorePoint(result.Point));
            if (!String.IsNullOrEmpty(result.Detail)) report.AppendLine(result.Detail);
            report.AppendLine(T("Обновите список перед новым запросом.", "Refresh the inventory before another request."));
            return report.ToString().TrimEnd();
        }

        private void StartRestorePointRead()
        {
            if (restorePointRead != null || restorePointCreating) return;
            restorePointInventory = null;
            restorePointNote = null;
            var source = new CancellationTokenSource();
            restorePointCancellation = source;
            var read = Task.Run(() => SystemRestorePoints.Read(source.Token));
            restorePointRead = read;
            Render();
            CompleteRestorePointRead(read, source);
        }

        private async void CompleteRestorePointRead(Task<RestorePointInventory> read, CancellationTokenSource source)
        {
            try
            {
                var result = await read;
                if (source.IsCancellationRequested && result.Status != RestorePointInventoryStatus.Cancelled)
                    restorePointNote = T("Чтение точек отменено.", "Restore point read cancelled.");
                else restorePointInventory = result;
            }
            catch (Exception error)
            {
                restorePointNote = source.IsCancellationRequested ? T("Чтение точек отменено.", "Restore point read cancelled.") :
                    T("Не удалось прочитать точки восстановления. ", "Unable to read restore points. ") + error.GetBaseException().Message;
            }
            finally
            {
                if (restorePointRead == read) { restorePointRead = null; restorePointCancellation = null; }
                source.Dispose();
                if (!closed && !busy && current == "recovery" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }

        private async void ConfirmRestorePointCreation()
        {
            if (restorePointRead != null || restorePointCreating || restorePointInventory == null || !restorePointInventory.CanPrepare) return;
            var plan = SystemRestorePoints.Prepare(restorePointInventory);
            string title = T("Создать точку восстановления?", "Create restore point?");
            string detail = T("Описание новой точки: ", "New point description: ") + plan.Description + Environment.NewLine + Environment.NewLine +
                T("Windows управляет дисковым пространством и частотой создания точек; запрос может быть пропущен. Точка относится к системным изменениям. Журналы приложений и резервные копии файлов остаются необходимыми.",
                    "Windows controls disk space and restore point creation frequency; a request may be skipped. Restore points cover system changes. Application journals and file backups remain relevant.") +
                Environment.NewLine + Environment.NewLine + T("Отправленный запрос нельзя отозвать.", "A submitted request cannot be recalled.");
            if (!PreviewConfirm(title, detail, T("Создать точку восстановления", "Create restore point"))) return;
            restorePointCreating = true;
            restorePointInventory = null;
            restorePointCreation = null;
            restorePointNote = null;
            busy = true;
            Render();
            try { restorePointCreation = await Task.Run(() => SystemRestorePoints.CreateApproved(plan, CancellationToken.None)); }
            catch (Exception error)
            {
                restorePointNote = T("Создание точки не подтверждено. ", "Restore point creation unconfirmed. ") + error.GetBaseException().Message;
            }
            finally
            {
                restorePointCreating = false;
                busy = false;
                if (!closed) Render();
            }
        }
    }
}
