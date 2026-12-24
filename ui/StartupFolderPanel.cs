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
        private Task<StartupFolderSnapshot> startupFolderRead;
        private CancellationTokenSource startupFolderCancellation;
        private StartupFolderSnapshot startupFolderSnapshot;
        private StartupFolderEntry startupFolderResult;
        private string startupFolderNote;
        private string startupFolderActionError;
        private bool startupFolderChanging;

        private void RenderStartupFolderPanel()
        {
            var card = new StackPanel();
            card.Children.Add(Txt(T("Папка автозагрузки текущего пользователя", "Current-user Startup folder"), 18, Fg, true));
            card.Children.Add(Txt(T("Ярлыки .lnk и .url из папки автозагрузки можно отдельно отключить и восстановить. Изменения влияют на следующий вход в Windows.",
                "Individual .lnk and .url entries in the Startup folder can be disabled and restored. Changes affect the next Windows sign-in."), 13, Muted, false));
            var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            card.Children.Add(tools);
            var refresh = Btn(T("Прочитать папку автозагрузки", "Read Startup folder"), StartStartupFolderRead, false);
            refresh.IsEnabled = startupFolderRead == null && !startupFolderChanging;
            tools.Children.Add(refresh);
            if (startupFolderRead != null)
            {
                var source = startupFolderCancellation;
                var read = startupFolderRead;
                var status = Txt(source.IsCancellationRequested ? T("Отмена чтения папки…", "Cancelling Startup folder read…") :
                    T("Чтение папки автозагрузки…", "Reading Startup folder…"), 13, Accent, true);
                card.Children.Add(status);
                Button cancel = null;
                cancel = Btn(T("Отменить чтение папки", "Cancel Startup folder read"), delegate
                {
                    if (startupFolderRead != read) return;
                    source.Cancel();
                    status.Text = T("Отмена чтения папки…", "Cancelling Startup folder read…");
                    cancel.IsEnabled = false;
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested;
                tools.Children.Add(cancel);
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
            }
            else if (startupFolderChanging)
            {
                card.Children.Add(Txt(T("Обрабатывается подтверждённая запись…", "Processing the approved entry…"), 13, Accent, true));
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
            }
            else if (!String.IsNullOrEmpty(startupFolderNote)) card.Children.Add(Txt(startupFolderNote, 13, Muted, false));
            else if (startupFolderSnapshot == null && startupFolderResult == null)
                card.Children.Add(Txt(T("Прочитайте папку для просмотра записей и журнала восстановления.", "Read the folder to view entries and the recovery journal."), 13, Muted, false));
            if (!StartupFolderManager.CanMutate)
                card.Children.Add(Txt(T("Для изменения записей перезапустите Winquora с обычными пользовательскими правами.",
                    "To change entries, restart Winquora with standard user privileges."), 13, Accent, true));

            if (startupFolderResult != null)
            {
                card.Children.Add(Txt(T("Результат последнего действия", "Last operation result"), 15, Fg, true));
                card.Children.Add(Txt(FormatStartupFolderEntry(startupFolderResult), 13, Muted, false));
            }
            if (!String.IsNullOrEmpty(startupFolderActionError))
                card.Children.Add(Txt(startupFolderActionError, 13, Accent, false));
            if (startupFolderSnapshot != null) RenderStartupFolderInventory(card, startupFolderSnapshot);
            body.Children.Add(Surface(card));
        }

        private string StartupFolderStateText(StartupFolderState state)
        {
            switch (state)
            {
                case StartupFolderState.Registered: return T("Зарегистрирован", "Registered");
                case StartupFolderState.Unsupported: return T("Неподдерживаемая запись", "Unsupported entry");
                case StartupFolderState.Prepared: return T("Резервная запись подготовлена", "Backup prepared");
                case StartupFolderState.Disabled: return T("Отключён", "Disabled");
                case StartupFolderState.RestorePending: return T("Восстановление ожидает проверки", "Restore pending");
                case StartupFolderState.Restored: return T("Восстановлен", "Restored");
                case StartupFolderState.StagedRecord: return T("Незавершённая запись журнала", "Unpublished staging record");
                case StartupFolderState.Conflict: return T("Конфликт", "Conflict");
                default: return T("Недоступен", "Unavailable");
            }
        }

        private string FormatStartupFolderEntry(StartupFolderEntry entry)
        {
            string value = StartupFolderStateText(entry.State) + Environment.NewLine + entry.Path;
            if (!String.IsNullOrEmpty(entry.BackupPath)) value += Environment.NewLine + T("Резервная копия: ", "Backup: ") + entry.BackupPath;
            if (!String.IsNullOrEmpty(entry.Message)) value += Environment.NewLine + entry.Message;
            return value;
        }

        private void RenderStartupFolderInventory(StackPanel card, StartupFolderSnapshot snapshot)
        {
            card.Children.Add(Txt(T("Папка: ", "Folder: ") + snapshot.Root, 12, Muted, false));
            card.Children.Add(Txt(T("Хранилище отключённых записей: ", "Disabled entries storage: ") + snapshot.BackupDirectory, 12, Muted, false));
            if (!snapshot.IsAvailable) card.Children.Add(Txt(T("Список недоступен.", "Inventory unavailable."), 13, Accent, true));
            if (snapshot.IsLimited) card.Children.Add(Txt(T("Достигнут предел проверки. Список неполный.", "The read limit was reached. Inventory is partial."), 13, Accent, true));
            if (!String.IsNullOrEmpty(snapshot.Message)) card.Children.Add(Txt(snapshot.Message, 13, Muted, false));
            if (snapshot.Entries.Length == 0 && snapshot.IsAvailable && !snapshot.IsLimited)
                card.Children.Add(Txt(T("Записей не найдено.", "No entries found."), 13, Muted, false));
            var rows = new StackPanel();
            foreach (var entry in snapshot.Entries)
            {
                var item = entry;
                var row = new StackPanel { Margin = new Thickness(0, 7, 0, 7) };
                row.Children.Add(Txt(String.IsNullOrEmpty(item.Name) ? T("Запись автозагрузки", "Startup entry") : item.Name, 15, Fg, true));
                row.Children.Add(Txt(FormatStartupFolderEntry(item), 13, Muted, false));
                if (item.LastWriteUtc != DateTime.MinValue)
                    row.Children.Add(Txt(CleanupSize(item.SizeBytes) + " · " + T("Изменён: ", "Modified: ") +
                        item.LastWriteUtc.ToLocalTime().ToString("g"), 12, Muted, false));
                if (item.State != StartupFolderState.Conflict && item.State != StartupFolderState.Unavailable)
                {
                    if (item.CanDisable)
                    {
                        var disable = Btn(T("Отключить ярлык…", "Disable shortcut…"), () => ConfirmStartupFolderAction(snapshot, item, false), false);
                        disable.IsEnabled = CanChangeStartupFolder(snapshot);
                        AutomationProperties.SetName(disable, T("Отключить ярлык ", "Disable shortcut ") + item.Path);
                        disable.HorizontalAlignment = HorizontalAlignment.Left;
                        row.Children.Add(disable);
                    }
                    if (item.CanRestore)
                    {
                        var restore = Btn(T("Восстановить ярлык…", "Restore shortcut…"), () => ConfirmStartupFolderAction(snapshot, item, true), false);
                        restore.IsEnabled = CanChangeStartupFolder(snapshot);
                        AutomationProperties.SetName(restore, T("Восстановить ярлык ", "Restore shortcut ") + item.Path);
                        restore.HorizontalAlignment = HorizontalAlignment.Left;
                        row.Children.Add(restore);
                    }
                }
                rows.Children.Add(new Border { Child = row, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) });
            }
            if (rows.Children.Count > 0)
                card.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }

        private bool CanChangeStartupFolder(StartupFolderSnapshot snapshot)
        {
            return snapshot == startupFolderSnapshot && snapshot.IsAvailable && !snapshot.IsLimited &&
                startupFolderRead == null && !startupFolderChanging && StartupFolderManager.CanMutate;
        }

        private void StartStartupFolderRead()
        {
            if (startupFolderRead != null || startupFolderChanging) return;
            startupFolderSnapshot = null;
            startupFolderNote = null;
            var source = new CancellationTokenSource();
            startupFolderCancellation = source;
            var read = Task.Run(() => StartupFolderManager.List(source.Token));
            startupFolderRead = read;
            Render();
            CompleteStartupFolderRead(read, source);
        }

        private async void CompleteStartupFolderRead(Task<StartupFolderSnapshot> read, CancellationTokenSource source)
        {
            try
            {
                var snapshot = await read;
                source.Token.ThrowIfCancellationRequested();
                startupFolderSnapshot = snapshot;
            }
            catch (OperationCanceledException) { startupFolderNote = T("Чтение папки отменено.", "Startup folder read cancelled."); }
            catch (Exception error) { startupFolderNote = T("Не удалось прочитать папку. ", "Unable to read Startup folder. ") + error.GetBaseException().Message; }
            finally
            {
                if (startupFolderRead == read) { startupFolderRead = null; startupFolderCancellation = null; }
                source.Dispose();
                if (!closed && !busy && current == "startup" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }

        private async void ConfirmStartupFolderAction(StartupFolderSnapshot snapshot, StartupFolderEntry item, bool restore)
        {
            if (!CanChangeStartupFolder(snapshot) || item.State == StartupFolderState.Conflict || item.State == StartupFolderState.Unavailable ||
                (restore ? !item.CanRestore : !item.CanDisable)) return;
            string title = restore ? T("Восстановить ярлык?", "Restore shortcut?") : T("Отключить ярлык?", "Disable shortcut?");
            string detail = T("Исходный путь: ", "Original path: ") + item.Path + Environment.NewLine +
                (String.IsNullOrEmpty(item.BackupPath) ? T("Хранилище: ", "Backup storage: ") + snapshot.BackupDirectory :
                    T("Путь копии: ", "Backup path: ") + item.BackupPath) + Environment.NewLine + Environment.NewLine +
                (restore ? T("Запись будет возвращена в исходное место, если проверка пройдёт. Существующий файл не перезаписывается.",
                    "The entry will be returned to its original location after verification. An existing file is never overwritten.") :
                    T("Запись будет перемещена в защищённое хранилище Winquora с возможностью восстановления.",
                        "The entry will be moved to Winquora's protected storage for later restoration.")) +
                Environment.NewLine + T("Изменение влияет на следующий вход в Windows.", "This change affects the next Windows sign-in.");
            if (!restore && String.IsNullOrEmpty(item.BackupPath))
                detail += Environment.NewLine + T("Имя файла в хранилище будет сгенерировано для этой операции.",
                    "A unique quarantine filename will be generated for this operation.");
            if (!PreviewConfirm(title, detail, restore ? T("Восстановить ярлык", "Restore shortcut") : T("Отключить ярлык", "Disable shortcut"))) return;
            startupFolderChanging = true;
            startupFolderSnapshot = null;
            startupFolderResult = null;
            startupFolderActionError = null;
            startupFolderNote = null;
            busy = true;
            Render();
            try { startupFolderResult = await Task.Run(() => restore ? StartupFolderManager.Restore(item) : StartupFolderManager.Disable(item)); }
            catch (Exception error) { startupFolderActionError = error.GetBaseException().Message; }
            finally
            {
                startupFolderChanging = false;
                busy = false;
                if (!closed) StartStartupFolderRead();
            }
        }
    }
}
