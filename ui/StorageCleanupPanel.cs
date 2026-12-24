using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private StorageCleanupPreview cleanupPreview;
        private StorageCleanupDestination cleanupDestination;
        private bool cleanupDestinationUnavailable;
        private Task<StorageCleanupDestination[]> cleanupDestinationRead;
        private CancellationTokenSource cleanupDestinationCancellation;
        private string cleanupDestinationNote;
        private readonly HashSet<StorageCleanupCandidate> cleanupSelected = new HashSet<StorageCleanupCandidate>();
        private static readonly string[] CleanupScanCategoryOrder = { "Temp", "Shader", "Thumbnail", "CrashDump" };
        private readonly HashSet<string> cleanupScanCategories = new HashSet<string>(new[] { "Temp", "Shader", "Thumbnail" }, StringComparer.Ordinal);
        private string cleanupScanCategoryFocus;
        private static readonly int[] CleanupMinimumAgeChoices = { StorageCleanup.DefaultMinimumAgeDays, 30, 90 };
        private int cleanupMinimumAgeDays = StorageCleanup.DefaultMinimumAgeDays;
        private bool cleanupScanAgeFocus;
        private CancellationTokenSource cleanupScan;
        private StorageCleanupScanProgress cleanupLatestProgress;
        private TextBlock cleanupScanProgressText;
        private Task<StorageCleanupHistoryItem[]> cleanupHistoryRead;
        private CancellationTokenSource cleanupHistoryCancellation;
        private string cleanupReleaseReviewPath;
        private Task<StorageCleanupHistoryItem> cleanupReleaseReviewRead;
        private CancellationTokenSource cleanupReleaseReviewCancellation;
        private string cleanupReleaseReviewNote;
        private bool cleanupArchiveVerificationOnly;
        private StorageCleanupHistoryItem cleanupBackupVerificationSelection;
        private StorageCleanupHistoryItem cleanupBackupVerificationResult;
        private string cleanupBackupVerificationFailure;
        private string cleanupScanNote;
        private DateTime cleanupScannedAt;
        private string cleanupCandidateQuery = "";
        private string cleanupCandidateSort = "Size";
        private bool cleanupCandidateSelectedOnly;
        private StorageCleanupExclusionSnapshot cleanupExclusions;
        private Task<StorageCleanupExclusionSnapshot> cleanupExclusionsRead;
        private CancellationTokenSource cleanupExclusionsCancellation;
        private string cleanupExclusionsNote;
        private Task<StorageCleanupBatchVerificationResult> cleanupBatchRead;
        private CancellationTokenSource cleanupBatchCancellation;
        private StorageCleanupBatchVerificationProgress cleanupBatchProgress;
        private StorageCleanupBatchVerificationResult cleanupBatchResult;
        private TextBlock cleanupBatchStatusText;
        private string cleanupHistorySelectedSession;
        private string cleanupBatchNote;

        private bool CleanupArchiveWorkRunning()
        {
            return cleanupReleaseReviewPath != null || cleanupBatchRead != null;
        }

        private static StorageCleanupHistoryItem[] CleanupBatchCandidates(StorageCleanupHistoryItem[] items)
        {
            Guid id;
            var candidates = items.Where(item => item.State != "Released" && item.State != "Skipped" &&
                Guid.TryParseExact(item.SessionId, "N", out id) && Guid.TryParseExact(item.ItemId, "N", out id)).ToArray();
            if (candidates.Length == 0 || candidates.Select(item => item.SessionId).Distinct().Count() != 1 ||
                candidates.Select(item => item.ItemId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != candidates.Length)
                return new StorageCleanupHistoryItem[0];
            return candidates;
        }

        private void RenderCleanupBatchStatus(StackPanel card)
        {
            if (cleanupBatchRead != null)
            {
                var read = cleanupBatchRead;
                var source = cleanupBatchCancellation;
                cleanupBatchStatusText = Txt(source.IsCancellationRequested ?
                    T("Отмена проверки копий сеанса…", "Cancelling session backup verification…") : CleanupBatchProgressText(), 13, Accent, true);
                card.Children.Add(cleanupBatchStatusText);
                Button stop = null;
                stop = Btn(T("Отменить проверку сеанса", "Cancel session verification"), delegate
                {
                    if (cleanupBatchRead != read) return;
                    source.Cancel();
                    cleanupBatchStatusText.Text = T("Отмена проверки копий сеанса…", "Cancelling session backup verification…");
                    stop.IsEnabled = false;
                }, false);
                stop.IsEnabled = !source.IsCancellationRequested;
                stop.HorizontalAlignment = HorizontalAlignment.Left;
                card.Children.Add(stop);
            }
            else if (!String.IsNullOrEmpty(cleanupBatchNote)) card.Children.Add(Txt(cleanupBatchNote, 13, Accent, false));
            if (cleanupBatchResult != null)
            {
                card.Children.Add(Txt(T("Проверка копий сеанса", "Session backup verification"), 16, Fg, true));
                card.Children.Add(new ScrollViewer { Content = Txt(FormatCleanupBatchResult(cleanupBatchResult), 13, Muted, false),
                    MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            }
        }

        private string CleanupBatchProgressText()
        {
            return cleanupBatchProgress == null ? T("Проверка копий сеанса…", "Verifying session backups…") :
                String.Format(T("Проверено {0} из {1}", "Checked {0} of {1}"), cleanupBatchProgress.CompletedCount, cleanupBatchProgress.SelectedCount);
        }

        private void StartCleanupBatchVerification(StorageCleanupHistoryItem[] items)
        {
            var selected = CleanupBatchCandidates(items);
            if (selected.Length == 0 || cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null) return;
            cleanupBatchResult = null;
            cleanupBatchNote = null;
            cleanupBatchProgress = null;
            cleanupHistorySelectedSession = selected[0].SessionId;
            var source = new CancellationTokenSource();
            cleanupBatchCancellation = source;
            var observer = new Progress<StorageCleanupBatchVerificationProgress>(state =>
            {
                if (closed || cleanupBatchCancellation != source || source.IsCancellationRequested) return;
                cleanupBatchProgress = state;
                if (current == "storage" && cleanupBatchStatusText != null) cleanupBatchStatusText.Text = CleanupBatchProgressText();
            });
            var read = Task.Run(() => StorageCleanup.VerifyBackupBatch(selected, source.Token, observer));
            cleanupBatchRead = read;
            Render();
            CompleteCleanupBatchVerification(read, source);
        }

        private async void CompleteCleanupBatchVerification(Task<StorageCleanupBatchVerificationResult> read, CancellationTokenSource source)
        {
            try { cleanupBatchResult = await read; }
            catch (Exception error) { cleanupBatchNote = error.GetBaseException().Message; }
            finally
            {
                if (cleanupBatchRead == read)
                {
                    cleanupBatchRead = null;
                    cleanupBatchCancellation = null;
                    cleanupBatchProgress = null;
                    cleanupBatchStatusText = null;
                }
                source.Dispose();
                if (!closed && !busy && current == "storage" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }

        private string CleanupBatchState(StorageCleanupBatchVerificationState state)
        {
            switch (state)
            {
                case StorageCleanupBatchVerificationState.RawAndPayloadVerified: return T("Архив и содержимое проверены", "Archive and payload verified");
                case StorageCleanupBatchVerificationState.PayloadOnlyVerified: return T("Проверено содержимое", "Payload verified");
                case StorageCleanupBatchVerificationState.Unavailable: return T("Недоступно", "Unavailable");
                case StorageCleanupBatchVerificationState.Failed: return T("Проверка не пройдена", "Failed");
                default: return T("Отменено", "Cancelled");
            }
        }

        private string FormatCleanupBatchResult(StorageCleanupBatchVerificationResult result)
        {
            var report = new StringBuilder();
            report.AppendLine(T("Сеанс: ", "Session: ") + result.SessionId);
            report.AppendLine(String.Format(T("Проверено {0} из {1}", "Checked {0} of {1}"), result.CompletedCount, result.SelectedCount));
            foreach (StorageCleanupBatchVerificationState state in Enum.GetValues(typeof(StorageCleanupBatchVerificationState)))
                report.AppendLine(CleanupBatchState(state) + ": " + result.Items.Count(item => item.State == state));
            if (result.IsCancelled) report.AppendLine(T("Проверка сеанса отменена.", "Session verification cancelled."));
            if (result.ProgressUnavailable) report.AppendLine(T("Данные о ходе проверки недоступны.", "Progress reporting was unavailable."));
            foreach (var item in result.Items)
            {
                report.AppendLine();
                report.AppendLine(CleanupBatchState(item.State) + " · " + item.Path);
                if (item.VerifiedUtc.HasValue) report.AppendLine(T("Проверено (UTC): ", "Verified at (UTC): ") + item.VerifiedUtc.Value.ToUniversalTime().ToString("u"));
                if (item.HistoryItem != null && !String.IsNullOrEmpty(item.HistoryItem.BackupPath)) report.AppendLine(item.HistoryItem.BackupPath);
                if (!String.IsNullOrEmpty(item.Message)) report.AppendLine(item.Message);
            }
            return report.ToString().TrimEnd();
        }

        private string CleanupSize(long bytes)
        {
            if (bytes < 0) return T("Нет данных", "Unavailable");
            string[] units = en ? new[] { "B", "KiB", "MiB", "GiB", "TiB" } : new[] { "Б", "КиБ", "МиБ", "ГиБ", "ТиБ" };
            double amount = bytes;
            int unit = 0;
            while (amount >= 1024 && unit < units.Length - 1) { amount /= 1024; unit++; }
            return amount.ToString(unit == 0 ? "N0" : "N2") + " " + units[unit];
        }

        private string CleanupCategory(string category)
        {
            if (category == "Temp") return T("Временные файлы пользователя", "User temporary files");
            if (category == "Shader") return T("Кэш шейдеров DirectX", "DirectX shader cache");
            if (category == "Thumbnail") return T("Кэш эскизов Проводника", "Explorer thumbnail cache");
            if (category == "CrashDump") return T("Дампы сбоев приложений", "Application crash dumps");
            return category;
        }

        private string CleanupState(string state)
        {
            switch (state)
            {
                case "Removed": return T("Удалён, сохранена копия", "Removed, backup retained");
                case "BackupReady": return T("Резервная копия готова", "Backup ready");
                case "RestorePending": return T("Восстановление требует завершения", "Restore completion pending");
                case "MarkerUnavailable": return T("Маркер операции недоступен", "Operation marker unavailable");
                case "ParentUnavailable": return T("Исходная папка отсутствует", "Original folder missing");
                case "SourceVolumeUnavailable": return T("Исходный том недоступен", "Original volume unavailable");
                case "StagedRecord": return T("Незавершённая запись журнала", "Unpublished staging record");
                case "Restored": return T("Восстановлен", "Restored");
                case "RestoredOriginalMissing": return T("Восстановление записано, файл отсутствует", "Restore recorded, original missing");
                case "Released": return T("Восстановлен, архив удалён", "Restored, archive released");
                case "ReleasePending": return T("Удаление архива требует проверки", "Archive release needs review");
                case "BackupUnavailable": return T("Резервная копия недоступна", "Backup unavailable");
                case "Conflict": return T("Конфликт", "Conflict");
                case "Uncertain": return T("Требуется проверка", "Needs review");
                case "Skipped": return T("Пропущен", "Skipped");
                default: return state;
            }
        }

        private string CleanupHistoryMessage(StorageCleanupHistoryItem item)
        {
            switch (item.State)
            {
                case "RestorePending": return T("Исходный файл уже совпадает с записью копии. Проверьте оба файла и явно завершите восстановление.",
                    "The original matches the recorded backup. Verify both files and explicitly finalize restoration.");
                case "ParentUnavailable": return T("Исходная папка отсутствует. Резервную копию можно проверить. Воссоздайте исходную обычную папку с прежними наследуемыми разрешениями и обновите журнал.",
                    "The original parent directory is absent. Verify the retained backup. Recreate the original ordinary directory with its inherited permissions and refresh the history.");
                case "SourceVolumeUnavailable": return T("Исходный том недоступен или его идентификатор изменился. Резервная копия сохранена и доступна для проверки.",
                    "The original volume is unavailable or its identity changed. The retained archive can still be verified.");
                case "MarkerUnavailable": return T("Маркер операции недоступен или противоречит текущему состоянию. Сохраните исходный файл и архив для проверки.",
                    "The operation marker is unavailable or inconsistent with the current state. Retain the source and archive for review.");
                case "StagedRecord": return T("Незавершённая защищённая запись сохранена для ручной проверки.", "Unpublished private record retained for review.");
                case "RestoredOriginalMissing": return T("Восстановление записано, но файл сейчас отсутствует. Архив сохранён для проверки.",
                    "Restoration was recorded, but the original is now absent. The archive is retained for review.");
                default: return item.Message;
            }
        }

        private void RenderStorageCleanupPanel()
        {
            Heading(T("Накопители и очистка", "Storage and cleanup"),
                T("Проверьте временные файлы, выберите нужные и просмотрите изменения перед очисткой.",
                    "Scan temporary files, choose individual items and review the changes before cleanup."));
            RenderStorageVolumeOverview();
            RenderStorageHealthPanel();

            var card = new StackPanel();
            card.Children.Add(Txt(T("Очистка с резервной копией", "Cleanup with backup"), 18, Fg, true));
            card.Children.Add(Txt(T(
                "Выберите категории и минимальный возраст файлов текущего пользователя. Программы могут создать эти файлы снова. Предел проверки: 2 000 файлов, 20 000 элементов, 1 ГиБ; файлы крупнее 128 МиБ пропускаются.",
                "Choose categories and a minimum age for the current user's files. Applications may recreate these files. Scan limits are 2,000 candidates, 20,000 entries and 1 GiB overall; files larger than 128 MiB are skipped."), 13, Muted, false));
            card.Children.Add(Txt(T(@"Для эскизов проверяются только файлы thumbcache_*.db непосредственно в %LOCALAPPDATA%\Microsoft\Windows\Explorer. Заблокированные файлы пропускаются, Проводник продолжает работу.",
                @"Thumbnail cleanup checks only thumbcache_*.db files directly in %LOCALAPPDATA%\Microsoft\Windows\Explorer. Locked files are skipped and Explorer keeps running."), 13, Muted, false));
            var backup = Txt(T("Папка резервных копий: ", "Backup folder: ") +
                (cleanupDestination == null ? StorageCleanup.BackupDirectory : cleanupDestination.BackupDirectory), 12, Muted, false);
            backup.Margin = new Thickness(0, 8, 0, 4);
            card.Children.Add(backup);
            RenderCleanupDestinationControls(card);
            if (!StorageCleanup.CanMutate) card.Children.Add(Txt(T("Для очистки и восстановления перезапустите Winquora с обычными пользовательскими правами.", "To clean or restore files, restart Winquora with standard user privileges."), 13, Accent, true));
            card.Children.Add(Txt(T("Копии занимают место на диске. Объём удалённых файлов не равен гарантированному приросту свободного места.",
                "Backups occupy disk space. Removed file size does not guarantee an increase in available disk space."), 13, Muted, false));
            if (cleanupDestination == null) card.Children.Add(Txt(T("Файл останется на месте, если сжатая копия с журналом не позволит сэкономить место.",
                "A file is retained if the compressed copy and journal would not save space."), 13, Muted, false));
            else card.Children.Add(Txt(T("Освобождаемое место на исходном томе и место, занятое копиями на другом томе, учитываются отдельно.",
                "Space released on the source volume and space occupied by backups on the other volume are accounted for separately."), 13, Muted, false));
            card.Children.Add(Txt(T("Перед созданием каждой копии проверяется свободное место на томе резервных копий. При недостатке места или невозможности его проверить файл пропускается.",
                "Available space on the backup volume is checked before creating each backup. Files are skipped when space is insufficient or cannot be verified."), 13, Muted, false));
            RenderCleanupScanCategories(card);
            RenderCleanupMinimumAge(card);
            RenderCleanupExclusions(card);
            var tools = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            card.Children.Add(tools);
            var scan = Btn(T("Сканировать файлы", "Scan files"), StartCleanupScan, true);
            scan.IsEnabled = cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null &&
                !cleanupDestinationUnavailable && CleanupExclusionsAvailable() && cleanupScanCategories.Count > 0 && CleanupMinimumAgeChoices.Contains(cleanupMinimumAgeDays);
            tools.Children.Add(scan);
            if (cleanupScan != null)
            {
                var stop = Btn(T("Отменить сканирование", "Cancel scan"), delegate
                {
                    if (cleanupScan != null) cleanupScan.Cancel();
                }, false);
                stop.IsEnabled = !cleanupScan.IsCancellationRequested;
                tools.Children.Add(stop);
                card.Children.Add(Txt(T("Чтение файлов…", "Scanning files…"), 13, Accent, true));
                cleanupScanProgressText = Txt(CleanupProgressText(cleanupLatestProgress), 13, Muted, false);
                card.Children.Add(cleanupScanProgressText);
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
            }
            else
            {
                cleanupScanProgressText = null;
                if (!String.IsNullOrEmpty(cleanupScanNote)) card.Children.Add(Txt(cleanupScanNote, 13, Muted, false));
            }
            if (cleanupReleaseReviewPath != null)
            {
                var source = cleanupReleaseReviewCancellation;
                var read = cleanupReleaseReviewRead;
                var status = Txt(source.IsCancellationRequested ?
                    T("Отмена проверки архива…", "Cancelling backup verification…") :
                    cleanupArchiveVerificationOnly ? T("Проверка сохранённой копии…", "Verifying retained backup…") :
                    T("Проверка архива восстановления…", "Reviewing restored backup…"), 13, Accent, true);
                card.Children.Add(status);
                card.Children.Add(Txt(cleanupReleaseReviewPath, 12, Muted, false));
                card.Children.Add(Txt(T("Переход из этого раздела отменяет просмотр результата проверки.",
                    "Leaving this page dismisses the review result."), 12, Muted, false));
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
                Button cancel = null;
                cancel = Btn(T("Отменить проверку архива", "Cancel backup verification"), delegate
                {
                    if (cleanupReleaseReviewRead != read) return;
                    source.Cancel();
                    status.Text = T("Отмена проверки архива…", "Cancelling backup verification…");
                    cancel.IsEnabled = false;
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested;
                cancel.HorizontalAlignment = HorizontalAlignment.Left;
                cancel.Margin = new Thickness(0, 8, 0, 4);
                card.Children.Add(cancel);
            }
            else if (!String.IsNullOrEmpty(cleanupReleaseReviewNote)) card.Children.Add(Txt(cleanupReleaseReviewNote, 13, Muted, false));
            if (cleanupBackupVerificationSelection != null)
            {
                var heading = Txt(T("Результат проверки копии", "Backup verification result"), 16, Fg, true);
                heading.Margin = new Thickness(0, 10, 0, 4);
                card.Children.Add(heading);
                card.Children.Add(Txt(FormatCleanupBackupVerification(cleanupBackupVerificationSelection,
                    cleanupBackupVerificationResult, cleanupBackupVerificationFailure), 13, Muted, false));
            }
            RenderCleanupBatchStatus(card);
            body.Children.Add(Surface(card));

            if (cleanupPreview != null) RenderCleanupCandidates();

            var history = new StackPanel();
            history.Children.Add(Txt(T("История очисток и восстановление", "Cleanup history and restore"), 18, Fg, true));
            body.Children.Add(Surface(history));
            LoadCleanupHistory(revision, history);

            var diagnostics = new StackPanel();
            diagnostics.Children.Add(Txt(T("Проверка накопителей", "Storage diagnostics"), 17, Fg, true));
            var diagnosticTools = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            diagnosticTools.Children.Add(Btn(T("Инвентаризация накопителей", "Storage inventory"), delegate
            {
                bool english = en;
                RunRead("storage-inventory", T("Инвентаризация накопителей", "Storage inventory"), () => SystemEngine.Read("storage", english));
            }, false));
            AddLargeFileTool(diagnosticTools);
            LoadActions(diagnosticTools, "storage", revision);
            AddSettingsLink(diagnosticTools);
            diagnostics.Children.Add(diagnosticTools);
            body.Children.Add(Surface(diagnostics));
            AddReadStatus();
        }

        private void RenderCleanupScanCategories(StackPanel card)
        {
            var heading = Txt(T("Категории сканирования", "Scan categories"), 14, Fg, true);
            heading.Margin = new Thickness(0, 10, 0, 4);
            card.Children.Add(heading);
            var options = new WrapPanel();
            card.Children.Add(options);
            bool idle = cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null;
            string restoreFocus = cleanupScanCategoryFocus;
            cleanupScanCategoryFocus = null;
            int token = revision;
            foreach (string key in CleanupScanCategoryOrder)
            {
                string category = key;
                string label = CleanupCategory(category) + (category == "CrashDump" ? T(" (дополнительно)", " (optional)") : String.Empty);
                var option = new CheckBox { Content = Txt(label, 13, Fg, false),
                    IsChecked = cleanupScanCategories.Contains(category), IsEnabled = idle,
                    VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 16, 5), Tag = category };
                AutomationProperties.SetName(option, T("Сканировать категорию: ", "Scan category: ") + label);
                option.Checked += delegate { ChangeCleanupScanCategory(category, true, option.IsKeyboardFocusWithin); };
                option.Unchecked += delegate { ChangeCleanupScanCategory(category, false, option.IsKeyboardFocusWithin); };
                if (restoreFocus == category)
                    option.Loaded += delegate { if (!closed && token == revision) option.Focus(); };
                options.Children.Add(option);
            }
            card.Children.Add(Txt(T(@"Дополнительная категория проверяет распознанные файлы минидампов .dmp непосредственно в %LOCALAPPDATA%\CrashDumps. Дампы полезны для диагностики и могут содержать память приложений; копии хранятся в защищённом хранилище.",
                @"The optional category checks recognized .dmp minidumps directly in %LOCALAPPDATA%\CrashDumps. Dumps are useful for diagnosis and may contain application memory; backups stay in private storage."), 12, Muted, false));
            if (cleanupScanCategories.Count == 0)
                card.Children.Add(Txt(T("Выберите хотя бы одну категорию.", "Select at least one category."), 13, Accent, true));
        }

        private void ChangeCleanupScanCategory(string category, bool selected, bool restoreFocus)
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null ||
                !CleanupScanCategoryOrder.Contains(category)) return;
            bool changed = selected ? cleanupScanCategories.Add(category) : cleanupScanCategories.Remove(category);
            if (!changed) return;
            cleanupPreview = null;
            cleanupSelected.Clear();
            cleanupScanNote = T("Категории изменены. Выполните новое сканирование.", "Scan categories changed. Scan files again.");
            if (restoreFocus) cleanupScanCategoryFocus = category;
            Render();
        }

        private string CleanupAgeLabel(int days)
        {
            return String.Format(T("{0} дней", "{0} days"), days);
        }

        private void RenderCleanupMinimumAge(StackPanel card)
        {
            var heading = Txt(T("Минимальный возраст файлов", "Minimum file age"), 14, Fg, true);
            heading.Margin = new Thickness(0, 8, 0, 4);
            card.Children.Add(heading);
            var selector = new ComboBox { IsEnabled = cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null,
                HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 190, MinHeight = 30 };
            AutomationProperties.SetName(selector, T("Минимальный возраст файлов", "Minimum file age"));
            foreach (int days in CleanupMinimumAgeChoices)
            {
                string label = CleanupAgeLabel(days) + (days == StorageCleanup.DefaultMinimumAgeDays ? T(" (по умолчанию)", " (default)") : String.Empty);
                var option = new ComboBoxItem { Content = label, Tag = days };
                AutomationProperties.SetName(option, label);
                selector.Items.Add(option);
                if (days == cleanupMinimumAgeDays) selector.SelectedItem = option;
            }
            selector.SelectionChanged += delegate
            {
                var option = selector.SelectedItem as ComboBoxItem;
                if (option != null) ChangeCleanupMinimumAge((int)option.Tag, selector.IsKeyboardFocusWithin);
            };
            if (cleanupScanAgeFocus)
            {
                cleanupScanAgeFocus = false;
                int token = revision;
                selector.Loaded += delegate { if (!closed && token == revision) selector.Focus(); };
            }
            card.Children.Add(selector);
            card.Children.Add(Txt(T("Возраст проверяется по дате создания и дате последнего изменения файла.",
                "Both file creation and last modification must meet the selected age threshold."), 12, Muted, false));
        }

        private bool CleanupExclusionsAvailable()
        {
            return cleanupExclusionsRead == null && cleanupExclusions != null && cleanupExclusions.IsAvailable &&
                !String.IsNullOrEmpty(cleanupExclusions.Revision);
        }

        private bool CleanupExclusionControlsIdle()
        {
            return cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null && cleanupExclusionsRead == null;
        }

        private void RenderCleanupExclusions(StackPanel card)
        {
            if (cleanupExclusions == null && cleanupExclusionsRead == null && cleanupExclusionsNote == null)
                BeginCleanupExclusionsRead();
            var title = Txt(T("Исключения путей", "Path exclusions"), 14, Fg, true);
            title.Margin = new Thickness(0, 10, 0, 4);
            card.Children.Add(title);
            card.Children.Add(Txt(T("Сохранённые точные пути защищены при последующих сканированиях, даже если файлы будут созданы заново.",
                "Saved exact paths are protected in future cleanup scans, including regenerated files."), 12, Muted, false));
            var tools = new WrapPanel { Margin = new Thickness(0, 5, 0, 3) };
            card.Children.Add(tools);
            var refresh = Btn(T("Обновить исключения", "Refresh exclusions"), delegate { BeginCleanupExclusionsRead(); Render(); }, false);
            refresh.IsEnabled = CleanupExclusionControlsIdle();
            tools.Children.Add(refresh);
            if (cleanupExclusionsRead != null)
            {
                var source = cleanupExclusionsCancellation;
                var read = cleanupExclusionsRead;
                var status = Txt(source.IsCancellationRequested ? T("Отмена чтения исключений…", "Cancelling exclusions read…") :
                    T("Чтение исключений…", "Reading exclusions…"), 13, Accent, true);
                card.Children.Add(status);
                Button cancel = null;
                cancel = Btn(T("Отменить чтение исключений", "Cancel exclusions read"), delegate
                {
                    if (cleanupExclusionsRead != read) return;
                    source.Cancel();
                    status.Text = T("Отмена чтения исключений…", "Cancelling exclusions read…");
                    cancel.IsEnabled = false;
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested;
                tools.Children.Add(cancel);
            }
            else if (!String.IsNullOrEmpty(cleanupExclusionsNote))
                card.Children.Add(Txt(cleanupExclusionsNote, 13, Accent, false));
            if (!CleanupExclusionsAvailable()) card.Children.Add(Txt(T("Сканирование и очистка доступны после проверки списка исключений.",
                "Scanning and cleanup are available once the exclusions list is verified."), 13, Accent, true));
            if (cleanupExclusions == null) return;
            var snapshot = cleanupExclusions;
            if (!String.IsNullOrEmpty(snapshot.Message)) card.Children.Add(Txt(snapshot.Message, 12, Muted, false));
            var records = new StackPanel();
            foreach (var item in snapshot.Records)
            {
                var row = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
                row.Children.Add(Txt(item.Path, 13, Fg, true));
                row.Children.Add(Txt(item.State == "Active" ? T("Активно", "Active") : T("Запись недоступна", "Record unavailable"), 12, Accent, false));
                if (item.State == "Active" && !String.IsNullOrEmpty(item.Category))
                    row.Children.Add(Txt(CleanupCategory(item.Category), 12, Muted, false));
                if (!String.IsNullOrEmpty(item.Message)) row.Children.Add(Txt(item.Message, 12, Muted, false));
                if (item.CanRemove)
                {
                    var remove = Btn(T("Удалить исключение…", "Remove exclusion…"), () => ConfirmRemoveCleanupExclusion(item), false);
                    remove.IsEnabled = CleanupExclusionControlsIdle() && StorageCleanup.CanMutate;
                    AutomationProperties.SetName(remove, T("Удалить исключение ", "Remove exclusion ") + item.Path);
                    remove.HorizontalAlignment = HorizontalAlignment.Left;
                    row.Children.Add(remove);
                }
                records.Children.Add(row);
            }
            if (snapshot.Records.Length == 0)
                card.Children.Add(Txt(T("Сохранённых исключений нет.", "No saved exclusions."), 12, Muted, false));
            else
            {
                var list = new Expander { Header = T("Управление исключениями", "Manage exclusions") + " (" + snapshot.Records.Length + ")",
                    Content = new ScrollViewer { Content = records, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    Foreground = Fg };
                AutomationProperties.SetName(list, T("Управление исключениями", "Manage exclusions"));
                card.Children.Add(list);
            }
        }

        private void BeginCleanupExclusionsRead()
        {
            if (cleanupExclusionsRead != null) return;
            cleanupExclusionsNote = null;
            var source = new CancellationTokenSource();
            cleanupExclusionsCancellation = source;
            var read = Task.Run(() => StorageCleanup.Exclusions(source.Token));
            cleanupExclusionsRead = read;
            CompleteCleanupExclusionsRead(read, source);
        }

        private async void CompleteCleanupExclusionsRead(Task<StorageCleanupExclusionSnapshot> read, CancellationTokenSource source)
        {
            try
            {
                await Task.Yield();
                var snapshot = await read;
                source.Token.ThrowIfCancellationRequested();
                cleanupExclusions = snapshot;
                if (cleanupPreview != null && (!snapshot.IsAvailable || cleanupPreview.ExclusionRevision != snapshot.Revision))
                    InvalidateCleanupExclusionPreview();
            }
            catch (OperationCanceledException)
            {
                cleanupExclusions = null;
                cleanupExclusionsNote = T("Чтение исключений отменено.", "Exclusions read cancelled.");
                InvalidateCleanupExclusionPreview();
            }
            catch (Exception error)
            {
                cleanupExclusions = null;
                cleanupExclusionsNote = T("Не удалось прочитать исключения. ", "Unable to read exclusions. ") + error.GetBaseException().Message;
                InvalidateCleanupExclusionPreview();
            }
            finally
            {
                if (cleanupExclusionsRead == read)
                {
                    cleanupExclusionsRead = null;
                    cleanupExclusionsCancellation = null;
                }
                source.Dispose();
                if (!closed && !busy && current == "storage" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }

        private void InvalidateCleanupExclusionPreview()
        {
            cleanupPreview = null;
            cleanupSelected.Clear();
            cleanupScanNote = T("Проверьте список исключений и выполните новое сканирование.", "Verify exclusions and scan files again.");
        }

        private void ConfirmExcludeCleanupPath()
        {
            var preview = cleanupPreview;
            if (preview == null || !CleanupPreviewSelectionAllowed(preview) || !StorageCleanup.CanMutate || cleanupSelected.Count != 1) return;
            var item = preview.Candidates.SingleOrDefault(cleanupSelected.Contains);
            if (item == null) return;
            string title = T("Исключить точный путь?", "Exclude exact path?");
            string detail = item.Path + Environment.NewLine + Environment.NewLine +
                T("Этот точный путь будет сохранён в исключениях очистки даже при повторном создании файла. Исключение можно удалить отдельно.",
                    "This exact path will be saved in cleanup exclusions even if the file is regenerated. You can remove the exclusion individually.");
            if (!PreviewConfirm(title, detail, T("Сохранить исключение", "Save exclusion"))) return;
            InvalidateCleanupExclusionPreview();
            cleanupExclusions = null;
            cleanupExclusionsNote = null;
            RunCleanupJob(title, token =>
            {
                token.ThrowIfCancellationRequested();
                var saved = StorageCleanup.Exclude(preview, item);
                return T("Исключение сохранено: ", "Exclusion saved: ") + saved.Path;
            }, true);
        }

        private void ConfirmRemoveCleanupExclusion(StorageCleanupExclusion item)
        {
            if (!CleanupExclusionControlsIdle() || !StorageCleanup.CanMutate || cleanupExclusions == null ||
                !item.CanRemove || !cleanupExclusions.Records.Contains(item)) return;
            string title = T("Удалить исключение?", "Remove exclusion?");
            string detail = item.Path + Environment.NewLine + item.RecordPath + Environment.NewLine + Environment.NewLine +
                (item.State == "Active" ?
                    T("После удаления исключения этот путь снова может попасть в будущие результаты сканирования.",
                        "After removing the exclusion, this path may appear in future cleanup scans.") :
                    T("Содержимое этой записи недоступно для проверки. Удаление записи может отменить неизвестную защиту пути.",
                        "The contents of this record cannot be verified. Removing it may remove an unknown path protection."));
            if (!PreviewConfirm(title, detail, T("Удалить исключение", "Remove exclusion"))) return;
            InvalidateCleanupExclusionPreview();
            cleanupExclusions = null;
            cleanupExclusionsNote = null;
            RunCleanupJob(title, token =>
            {
                token.ThrowIfCancellationRequested();
                StorageCleanup.RemoveExclusion(item);
                return T("Исключение удалено: ", "Exclusion removed: ") + item.Path;
            }, true);
        }

        private void ChangeCleanupMinimumAge(int days, bool restoreFocus)
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null ||
                !CleanupMinimumAgeChoices.Contains(days) || cleanupMinimumAgeDays == days) return;
            cleanupMinimumAgeDays = days;
            cleanupPreview = null;
            cleanupSelected.Clear();
            cleanupScanNote = T("Минимальный возраст изменён. Выполните новое сканирование.",
                "Minimum file age changed. Scan files again.");
            cleanupScanAgeFocus = restoreFocus;
            Render();
        }

        private async void StartCleanupScan()
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null || cleanupDestinationUnavailable ||
                !CleanupExclusionsAvailable() || cleanupScanCategories.Count == 0 || !CleanupMinimumAgeChoices.Contains(cleanupMinimumAgeDays)) return;
            string[] categories = CleanupScanCategoryOrder.Where(cleanupScanCategories.Contains).ToArray();
            int minimumAgeDays = cleanupMinimumAgeDays;
            var source = new CancellationTokenSource();
            cleanupScan = source;
            EventHandler cancelOnClose = delegate { source.Cancel(); };
            Closed += cancelOnClose;
            cleanupPreview = null;
            cleanupSelected.Clear();
            cleanupScanNote = null;
            cleanupCandidateQuery = "";
            cleanupCandidateSelectedOnly = false;
            cleanupLatestProgress = null;
            Render();
            try
            {
                var observer = new Progress<StorageCleanupScanProgress>(state =>
                {
                    if (closed || cleanupScan != source) return;
                    cleanupLatestProgress = state;
                    if (current == "storage" && String.IsNullOrWhiteSpace(search.Text) && cleanupScanProgressText != null)
                        cleanupScanProgressText.Text = CleanupProgressText(state);
                });
                var destination = cleanupDestination;
                var preview = await Task.Run(() => StorageCleanup.Preview(source.Token, observer, destination, categories, minimumAgeDays));
                source.Token.ThrowIfCancellationRequested();
                if (cleanupExclusions == null || preview.ExclusionRevision != cleanupExclusions.Revision)
                {
                    cleanupExclusions = null;
                    cleanupExclusionsNote = null;
                    cleanupScanNote = T("Исключения изменились. Выполните новое сканирование.", "Exclusions changed. Scan files again.");
                }
                else
                {
                    cleanupPreview = preview;
                    cleanupScannedAt = DateTime.Now;
                }
            }
            catch (OperationCanceledException)
            {
                cleanupScanNote = T("Сканирование отменено.", "Scan cancelled.");
            }
            catch (Exception error)
            {
                if (cleanupDestination != null && IsCleanupDestinationUnavailable(error)) cleanupDestinationUnavailable = true;
                cleanupExclusions = null;
                cleanupExclusionsNote = null;
                cleanupScanNote = T("Не удалось выполнить сканирование. ", "Scan failed. ") + error.GetBaseException().Message;
            }
            finally
            {
                Closed -= cancelOnClose;
                cleanupScan = null;
                cleanupLatestProgress = null;
                cleanupScanProgressText = null;
                source.Dispose();
                if (!closed && !busy && current == "storage" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }

        private void RenderCleanupDestinationControls(StackPanel card)
        {
            var tools = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
            card.Children.Add(Txt(cleanupDestination == null ?
                T("Текущий выбор: локальное хранилище по умолчанию", "Current selection: default local archive") :
                T("Текущий выбор: отдельный том ", "Current selection: separate volume ") + cleanupDestination.Root, 13, Fg, true));
            if (cleanupDestination != null)
            {
                card.Children.Add(Txt(cleanupDestinationUnavailable ?
                    T("Выбранный том недоступен или изменился. Выберите том заново или вернитесь к локальному хранилищу.",
                        "The selected volume is unavailable or has changed. Choose a volume again or return to the default local archive.") :
                    T("Доступно на томе при выборе: ", "Available on volume when selected: ") + CleanupSize(cleanupDestination.FreeBytes),
                    13, cleanupDestinationUnavailable ? Accent : Muted, cleanupDestinationUnavailable));
            }
            var choose = Btn(T("Выбрать другой том для копий…", "Choose backup volume…"), ChooseCleanupDestination, false);
            choose.IsEnabled = cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null;
            tools.Children.Add(choose);
            if (cleanupDestination != null)
            {
                var local = Btn(T("Локальное хранилище по умолчанию", "Use default local archive"), () => SetCleanupDestination(null), false);
                local.IsEnabled = choose.IsEnabled;
                tools.Children.Add(local);
            }
            card.Children.Add(tools);
            if (cleanupDestinationRead != null)
            {
                var source = cleanupDestinationCancellation;
                var read = cleanupDestinationRead;
                var status = Txt(source.IsCancellationRequested ?
                    T("Отмена поиска томов…", "Cancelling volume discovery…") :
                    T("Проверка доступных томов NTFS…", "Checking available NTFS volumes…"), 13, Accent, true);
                card.Children.Add(status);
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
                Button cancel = null;
                cancel = Btn(T("Отменить поиск томов", "Cancel volume discovery"), delegate
                {
                    if (cleanupDestinationRead != read) return;
                    source.Cancel();
                    status.Text = T("Отмена поиска томов…", "Cancelling volume discovery…");
                    cancel.IsEnabled = false;
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested;
                cancel.HorizontalAlignment = HorizontalAlignment.Left;
                cancel.Margin = new Thickness(0, 8, 0, 4);
                card.Children.Add(cancel);
            }
            else if (!String.IsNullOrEmpty(cleanupDestinationNote))
                card.Children.Add(Txt(cleanupDestinationNote, 13, Muted, false));
        }

        private static bool SameCleanupDestination(StorageCleanupDestination first, StorageCleanupDestination second)
        {
            return first != null && second != null && first.VolumeId == second.VolumeId && first.SerialNumber == second.SerialNumber &&
                String.Equals(first.Root, second.Root, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(first.BackupDirectory, second.BackupDirectory, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsCleanupDestinationUnavailable(Exception error)
        {
            return error.GetBaseException().Message.StartsWith("Backup destination is unavailable or has changed.", StringComparison.Ordinal);
        }

        private void SetCleanupDestination(StorageCleanupDestination destination)
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null) return;
            cleanupDestination = destination;
            cleanupDestinationUnavailable = false;
            cleanupDestinationNote = null;
            cleanupPreview = null;
            cleanupSelected.Clear();
            cleanupScanNote = T("Хранилище копий выбрано. Выполните новое сканирование.",
                "Backup destination selected. Scan files again.");
            Render();
        }

        private void ChooseCleanupDestination()
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null) return;
            cleanupDestinationNote = null;
            var source = new CancellationTokenSource();
            cleanupDestinationCancellation = source;
            var read = Task.Run(() => StorageCleanup.BackupDestinations(source.Token));
            cleanupDestinationRead = read;
            Render();
            CompleteCleanupDestinationRead(read, source, revision);
        }

        private async void CompleteCleanupDestinationRead(Task<StorageCleanupDestination[]> read, CancellationTokenSource source, int token)
        {
            var cancel = source.Token;
            StorageCleanupDestination[] options = null;
            bool cancelled = false;
            try
            {
                options = await read;
                cancel.ThrowIfCancellationRequested();
                if (cleanupDestination != null && !options.Any(option => SameCleanupDestination(option, cleanupDestination)))
                {
                    cleanupDestinationUnavailable = true;
                    cleanupPreview = null;
                    cleanupSelected.Clear();
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                cleanupDestinationNote = T("Поиск томов отменён.", "Volume discovery cancelled.");
            }
            catch (Exception error)
            {
                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                    cleanupDestinationNote = T("Поиск томов отменён.", "Volume discovery cancelled.");
                }
                else
                {
                    cleanupDestinationNote = T("Не удалось проверить тома. ", "Unable to check volumes. ") + error.GetBaseException().Message;
                    if (cleanupDestination != null)
                    {
                        cleanupDestinationUnavailable = true;
                        cleanupPreview = null;
                        cleanupSelected.Clear();
                    }
                }
            }
            finally
            {
                if (cleanupDestinationRead == read)
                {
                    cleanupDestinationRead = null;
                    cleanupDestinationCancellation = null;
                }
                source.Dispose();
            }
            bool onStorage = !closed && !busy && current == "storage" && String.IsNullOrWhiteSpace(search.Text);
            bool active = onStorage && revision == token;
            if (onStorage) Render();
            else if (!closed) UpdateStatus();
            if (active && !cancelled && options != null) ShowCleanupDestinationPicker(options);
        }

        private void ShowCleanupDestinationPicker(StorageCleanupDestination[] options)
        {
            var dialog = new Window { Owner = this, Title = T("Хранилище резервных копий", "Backup destination"),
                Width = Math.Min(700, Width - 60), Height = 460, MinWidth = 440, MinHeight = 320,
                Background = Bg, Foreground = Fg, FontFamily = FontFamily, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var layout = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = layout;
            var heading = Txt(T("Выберите локальное хранилище или отдельный доступный фиксированный том NTFS. Папка для копий определяется Winquora и будет создана только при подтверждённой очистке.",
                "Choose the local archive or a separate available fixed NTFS volume. Winquora defines the backup folder and creates it only during confirmed cleanup."), 13, Muted, false);
            if (options.Length == 0) heading.Text += Environment.NewLine +
                T("Других доступных фиксированных томов NTFS не обнаружено.", "No other available fixed NTFS volumes were found.");
            DockPanel.SetDock(heading, Dock.Top);
            layout.Children.Add(heading);
            var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(actions, Dock.Bottom);
            layout.Children.Add(actions);
            var cancel = Btn(T("Отмена", "Cancel"), () => { dialog.DialogResult = false; }, false);
            cancel.IsCancel = true;
            actions.Children.Add(cancel);
            var list = new ListBox { Background = Bg, Foreground = Fg, BorderBrush = Line, Margin = new Thickness(0, 10, 0, 0) };
            AutomationProperties.SetName(list, T("Доступные хранилища копий", "Available backup destinations"));
            var apply = Btn(T("Выбрать хранилище", "Use selected destination"), () => { dialog.DialogResult = true; }, true);
            apply.IsEnabled = false;
            actions.Children.Add(apply);
            list.SelectionChanged += delegate { apply.IsEnabled = list.SelectedItem != null; };
            list.Items.Add(CleanupDestinationRow(T("Локальное хранилище по умолчанию", "Default local archive"),
                StorageCleanup.BackupDirectory, null));
            foreach (var option in options)
                list.Items.Add(CleanupDestinationRow(option.Root + "  ·  NTFS  ·  " + T("Доступно ", "Available ") + CleanupSize(option.FreeBytes),
                    option.BackupDirectory, option));
            layout.Children.Add(list);
            if (dialog.ShowDialog() == true && list.SelectedItem != null)
                SetCleanupDestination((StorageCleanupDestination)((ListBoxItem)list.SelectedItem).Tag);
        }

        private ListBoxItem CleanupDestinationRow(string title, string path, StorageCleanupDestination destination)
        {
            var content = new StackPanel { Margin = new Thickness(5, 4, 5, 4) };
            content.Children.Add(Txt(title, 14, Fg, true));
            content.Children.Add(Txt(path, 12, Muted, false));
            var row = new ListBoxItem { Content = content, Tag = destination };
            AutomationProperties.SetName(row, title + " " + path);
            return row;
        }

        private string CleanupProgressText(StorageCleanupScanProgress state)
        {
            if (state == null) return T("Подготовка проверки…", "Preparing scan…");
            string category = state.IsComplete ? T("Проверка завершена", "Scan complete") :
                String.IsNullOrEmpty(state.Category) ? T("Проверка файлов", "Scanning files") : CleanupCategory(state.Category);
            string totals = String.Format(T("Проверено: {0} · Пропущено: {1} · Найдено: {2} ({3})",
                "Examined: {0} · Skipped: {1} · Found: {2} ({3})"),
                state.ExaminedCount, state.SkippedCount, state.CandidateCount, CleanupSize(state.TotalBytes));
            return category + Environment.NewLine + totals + (state.IsLimited ? Environment.NewLine +
                T("Достигнут предел проверки.", "Scan limit reached.") : String.Empty);
        }

        private void RenderCleanupCandidates()
        {
            var preview = cleanupPreview;
            var candidates = preview.Candidates;
            bool separateVolume = preview.Destination != null;
            long backupFree = separateVolume ? preview.BackupFreeBytes : preview.FreeBytes;
            var summary = new StackPanel();
            summary.Children.Add(Txt(String.Format(T("Найдено {0} файлов · {1}", "{0} files found · {1}"),
                candidates.Length, CleanupSize(preview.TotalBytes)), 17, Fg, true));
            summary.Children.Add(Txt(String.Format(T("Пропущено при проверке: {0}", "Skipped during scan: {0}"), preview.SkippedCount), 13, Muted, false));
            summary.Children.Add(Txt(String.Format(T("Совпадений сохранённых исключений: {0}", "Saved exclusion path matches: {0}"), preview.ExcludedCount), 13, Muted, false));
            summary.Children.Add(Txt(String.Format(T("Проверено элементов: {0}", "Entries examined: {0}"), preview.ExaminedCount), 13, Muted, false));
            summary.Children.Add(Txt(T("Время проверки: ", "Scanned at: ") + cleanupScannedAt.ToString("g"), 12, Muted, false));
            summary.Children.Add(Txt(T("Категории проверки: ", "Scan scope categories: ") +
                String.Join(", ", preview.Categories.Select(CleanupCategory)), 12, Muted, false));
            summary.Children.Add(Txt(T("Минимальный возраст в этом сканировании: ", "Minimum age in this scan: ") +
                CleanupAgeLabel(preview.MinimumAgeDays), 12, Muted, false));
            if (preview.MinimumAgeDays != cleanupMinimumAgeDays)
                summary.Children.Add(Txt(T("Выбран другой минимальный возраст. Выполните новое сканирование.",
                    "A different minimum age is selected. Scan files again."), 13, Accent, true));
            summary.Children.Add(Txt(T("Папка резервных копий: ", "Backup folder: ") + preview.BackupDirectory, 12, Muted, false));
            if (separateVolume) summary.Children.Add(Txt(T("Доступно на исходном томе при сканировании: ", "Available on source volume at scan: ") +
                CleanupSize(preview.FreeBytes), 13, Muted, false));
            summary.Children.Add(Txt(T("Доступно на томе резервных копий при сканировании: ", "Available on backup volume at scan: ") +
                CleanupSize(backupFree), 13, Muted, false));
            if (preview.IsLimited) summary.Children.Add(Txt(T("Достигнут предел сканирования. Список неполный.", "The scan reached a limit. Results are partial."), 13, Accent, true));
            RenderCleanupCategorySummaries(summary, preview.CategorySummaries);
            summary.Children.Add(Txt(T("Выберите файлы вручную. Перед очисткой их состояние будет проверено повторно.",
                "Select files manually. Their state will be checked again before cleanup."), 13, Muted, false));

            var selectedText = Txt("", 15, Accent, true);
            selectedText.Margin = new Thickness(0, 10, 0, 7);
            summary.Children.Add(selectedText);
            var filterSummary = Txt("", 13, Muted, false);
            summary.Children.Add(filterSummary);
            var workspaceText = Txt("", 13, Muted, false);
            summary.Children.Add(workspaceText);
            var sourceWorkspaceText = Txt("", 13, Muted, false);
            if (separateVolume) summary.Children.Add(sourceWorkspaceText);
            var spaceWarning = Txt("", 13, Accent, true);
            summary.Children.Add(spaceWarning);
            var review = Btn(T("Просмотр и очистка…", "Review and clean…"), ConfirmCleanup, true);
            review.HorizontalAlignment = HorizontalAlignment.Left;
            summary.Children.Add(review);
            var save = Btn(T("Сохранить выбранный план…", "Save selected plan…"), SaveCleanupPlan, false);
            save.HorizontalAlignment = HorizontalAlignment.Left;
            summary.Children.Add(save);
            var exclude = Btn(T("Исключить выбранный путь…", "Exclude selected path…"), ConfirmExcludeCleanupPath, false);
            exclude.HorizontalAlignment = HorizontalAlignment.Left;
            summary.Children.Add(exclude);
            Action update = delegate
            {
                selectedText.Text = String.Format(T("Выбрано: {0} · {1}", "Selected: {0} · {1}"), cleanupSelected.Count,
                    CleanupSize(cleanupSelected.Sum(item => item.SizeBytes)));
                var visible = CleanupVisibleCandidates(candidates);
                filterSummary.Text = String.Format(T("По фильтру: {0} из {1} · Выбрано вне фильтра: {2}",
                    "Matching: {0} of {1} · Selected outside filter: {2}"),
                    visible.Length, candidates.Length, cleanupSelected.Count - visible.Count(cleanupSelected.Contains));
                long required = StorageCleanup.EstimateWorkspaceBytes(cleanupSelected);
                workspaceText.Text = T("Оценка необходимого места для наибольшей временной копии и резерва: ",
                    "Estimated space required for largest temporary backup and reserve: ") + CleanupSize(required);
                var warning = required > 0 ? CleanupWorkspaceWarning(backupFree, required) : String.Empty;
                if (separateVolume)
                {
                    long sourceRequired = required > 0 ? StorageCleanup.ExternalJournalWorkspaceBytes : 0;
                    sourceWorkspaceText.Text = T("Необходимый резерв исходного тома для журнала: ", "Required source-volume journal reserve: ") + CleanupSize(sourceRequired);
                    string sourceWarning = sourceRequired > 0 ? CleanupSourceWorkspaceWarning(preview.FreeBytes, sourceRequired) : String.Empty;
                    if (!String.IsNullOrEmpty(sourceWarning)) warning += (warning.Length == 0 ? String.Empty : Environment.NewLine) + sourceWarning;
                }
                spaceWarning.Text = warning;
                spaceWarning.Visibility = spaceWarning.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                review.IsEnabled = cleanupSelected.Count > 0 && CleanupPreviewSelectionAllowed(preview) && StorageCleanup.CanMutate;
                save.IsEnabled = cleanupSelected.Count > 0 && CleanupPreviewSelectionAllowed(preview);
                exclude.IsEnabled = cleanupSelected.Count == 1 && CleanupPreviewSelectionAllowed(preview) && StorageCleanup.CanMutate;
            };
            var redrawCategories = new System.Collections.Generic.List<Action>();
            RenderCleanupCandidateFilters(summary, delegate
            {
                foreach (var redraw in redrawCategories) redraw();
                update();
            });
            body.Children.Add(Surface(summary));

            foreach (var group in candidates.GroupBy(item => item.Category).OrderBy(g => g.Key))
            {
                redrawCategories.Add(RenderCleanupCategory(group.Key, group.ToArray(), update));
            }
            update();
        }

        private bool CleanupCandidateFilterActive()
        {
            return !String.IsNullOrEmpty(cleanupCandidateQuery) || cleanupCandidateSelectedOnly;
        }

        private StorageCleanupCandidate[] CleanupVisibleCandidates(IEnumerable<StorageCleanupCandidate> rows)
        {
            var matches = rows.Where(item => (!cleanupCandidateSelectedOnly || cleanupSelected.Contains(item)) &&
                (String.IsNullOrEmpty(cleanupCandidateQuery) || item.Path.IndexOf(cleanupCandidateQuery, StringComparison.OrdinalIgnoreCase) >= 0));
            if (cleanupCandidateSort == "Date") return matches.OrderByDescending(item => item.LastWriteUtc).ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (cleanupCandidateSort == "Path") return matches.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            return matches.OrderByDescending(item => item.SizeBytes).ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private void RenderCleanupCandidateFilters(StackPanel panel, Action changed)
        {
            panel.Children.Add(Txt(T("Фильтр списка файлов", "File list filter"), 14, Fg, true));
            var query = new TextBox { Text = cleanupCandidateQuery, Margin = new Thickness(0, 4, 0, 6), Padding = Pad(8, 5),
                Background = Card, Foreground = Fg, BorderBrush = Line };
            AutomationProperties.SetName(query, T("Поиск по имени или пути", "Search file name or path"));
            panel.Children.Add(Txt(T("Поиск по имени или пути", "Search file name or path"), 12, Muted, false));
            panel.Children.Add(query);
            var tools = new WrapPanel();
            panel.Children.Add(tools);
            var sort = new ComboBox { MinWidth = 160, Margin = new Thickness(0, 0, 10, 4) };
            AutomationProperties.SetName(sort, T("Сортировка файлов", "Sort files"));
            foreach (var key in new[] { "Size", "Date", "Path" })
            {
                string label = key == "Size" ? T("Сначала крупные", "Largest first") :
                    key == "Date" ? T("Сначала недавно изменённые", "Newest modified first") : T("По пути", "By path");
                var item = new ComboBoxItem { Content = label, Tag = key };
                sort.Items.Add(item);
                if (key == cleanupCandidateSort) sort.SelectedItem = item;
            }
            tools.Children.Add(sort);
            var selected = new CheckBox { Content = Txt(T("Только выбранные", "Selected only"), 13, Fg, false),
                IsChecked = cleanupCandidateSelectedOnly, Margin = new Thickness(0, 5, 8, 4) };
            AutomationProperties.SetName(selected, T("Только выбранные файлы", "Selected files only"));
            tools.Children.Add(selected);
            query.TextChanged += delegate { cleanupCandidateQuery = query.Text; changed(); };
            sort.SelectionChanged += delegate
            {
                var item = sort.SelectedItem as ComboBoxItem;
                if (item != null) { cleanupCandidateSort = (string)item.Tag; changed(); }
            };
            selected.Checked += delegate { cleanupCandidateSelectedOnly = true; changed(); };
            selected.Unchecked += delegate { cleanupCandidateSelectedOnly = false; changed(); };
        }

        private bool CleanupPreviewSelectionAllowed(StorageCleanupPreview preview)
        {
            return preview == cleanupPreview && preview.MinimumAgeDays == cleanupMinimumAgeDays &&
                cleanupScanCategories.SetEquals(preview.Categories) &&
                cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null &&
                CleanupExclusionsAvailable() && preview.ExclusionRevision == cleanupExclusions.Revision && !cleanupDestinationUnavailable;
        }

        private void RenderCleanupCategorySummaries(StackPanel panel, StorageCleanupCategorySummary[] summaries)
        {
            if (summaries.Length == 0) return;
            var heading = Txt(T("Результаты проверки по категориям", "Observed results by category"), 16, Fg, true);
            heading.Margin = new Thickness(0, 12, 0, 5);
            panel.Children.Add(heading);
            panel.Children.Add(Txt(T("Показаны результаты фактически проверенных элементов и папок. Размер кандидатов — логический размер файлов; список может быть неполным.",
                "Counts reflect the entries and folders actually examined. Candidate size is logical file size; coverage may be incomplete."), 12, Muted, false));
            foreach (var category in summaries)
            {
                var row = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
                row.Children.Add(Txt(CleanupCategory(category.Category), 14, Fg, true));
                if (!category.WasScanned)
                {
                    row.Children.Add(Txt(T("Категория не проверена: достигнут общий предел сканирования.",
                        "Category not reached: the overall scan limit was reached."), 13, Accent, false));
                }
                else
                {
                    if (category.RootMissing) row.Children.Add(Txt(T("Папка категории отсутствовала при проверке.",
                        "Category folder was absent when checked."), 13, Muted, false));
                    row.Children.Add(Txt(String.Format(T("Проверено элементов: {0} · Кандидатов: {1} · Логический размер: {2}",
                        "Examined entries: {0} · Candidate files: {1} · Logical size: {2}"),
                        category.ExaminedCount, category.CandidateCount, CleanupSize(category.CandidateBytes)), 13, Fg, false));
                    row.Children.Add(Txt(String.Format(T("Совпадения точных исключений: {0} · Слишком новые: {1} · Неподдерживаемые или небезопасные: {2}",
                        "Exact path exclusions: {0} · Too new: {1} · Unsupported or unsafe: {2}"),
                        category.ExcludedCount, category.TooNewCount, category.UnsupportedCount), 12, Muted, false));
                    row.Children.Add(Txt(String.Format(T("Неподходящий размер: {0} · Недоступно или ошибки проверки: {1}",
                        "Ineligible size: {0} · Unavailable or verification failures: {1}"),
                        category.IneligibleSizeCount, category.VerificationFailureCount), 12, Muted, false));
                    row.Children.Add(Txt(String.Format(T("Папок в очереди обхода: {0} · Ошибки обхода: {1} · Пропущено (с учётом ошибок обхода): {2}",
                        "Directories queued: {0} · Traversal failures: {1} · Skipped (including traversal failures): {2}"),
                        category.TraversedDirectoryCount, category.TraversalFailureCount, category.SkippedCount), 12, Muted, false));
                    if (category.IsLimited)
                        row.Children.Add(Txt(T("Проверка категории прервана общим пределом.", "Category scan stopped at the overall limit."), 13, Accent, true));
                }
                panel.Children.Add(new Border { Child = row, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) });
            }
        }

        private Action RenderCleanupCategory(string category, StorageCleanupCandidate[] rows, Action updateSummary)
        {
            const int pageSize = 12;
            int page = 0;
            var preview = cleanupPreview;
            var panel = new StackPanel();
            panel.Children.Add(Txt(CleanupCategory(category), 17, Fg, true));
            panel.Children.Add(Txt(String.Format(T("{0} файлов · {1}", "{0} files · {1}"), rows.Length, CleanupSize(rows.Sum(item => item.SizeBytes))), 13, Muted, false));
            if (category == "Thumbnail") panel.Children.Add(Txt(T("Windows может создать эскизы снова. Заблокированные файлы будут пропущены.",
                "Windows may regenerate thumbnails. Locked files will be skipped."), 13, Muted, false));
            var selectedText = Txt("", 13, Accent, false);
            panel.Children.Add(selectedText);
            var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(tools);
            var results = new StackPanel();
            Action redraw = null;
            var select = Btn(T("Выбрать категорию", "Select category"), delegate
            {
                if (!CleanupPreviewSelectionAllowed(preview)) return;
                cleanupSelected.UnionWith(CleanupVisibleCandidates(rows));
                redraw();
            }, false);
            tools.Children.Add(select);
            var clear = Btn(T("Снять выбор", "Clear category"), delegate
            {
                if (!CleanupPreviewSelectionAllowed(preview)) return;
                cleanupSelected.ExceptWith(CleanupVisibleCandidates(rows));
                redraw();
            }, false);
            tools.Children.Add(clear);
            var previous = Btn("‹", delegate { page--; redraw(); }, false);
            var next = Btn("›", delegate { page++; redraw(); }, false);
            AutomationProperties.SetName(previous, T("Предыдущие файлы", "Previous files"));
            AutomationProperties.SetName(next, T("Следующие файлы", "Next files"));
            var pager = Txt("", 12, Muted, false);
            tools.Children.Add(previous);
            tools.Children.Add(next);
            tools.Children.Add(pager);
            panel.Children.Add(results);

            Action update = delegate
            {
                selectedText.Text = String.Format(T("Выбрано в категории: {0}", "Selected in category: {0}"), rows.Count(cleanupSelected.Contains));
                updateSummary();
            };
            redraw = delegate
            {
                var visible = CleanupVisibleCandidates(rows);
                page = Math.Min(page, Math.Max(0, (visible.Length - 1) / pageSize));
                results.Children.Clear();
                bool allowed = CleanupPreviewSelectionAllowed(preview);
                select.Content = CleanupCandidateFilterActive() ? T("Выбрать все по фильтру", "Select all matching files") : T("Выбрать категорию", "Select category");
                clear.Content = CleanupCandidateFilterActive() ? T("Снять выбор по фильтру", "Clear matching files") : T("Снять выбор", "Clear category");
                AutomationProperties.SetName(select, (string)select.Content);
                AutomationProperties.SetName(clear, (string)clear.Content);
                select.IsEnabled = allowed && visible.Any(item => !cleanupSelected.Contains(item));
                clear.IsEnabled = allowed && visible.Any(cleanupSelected.Contains);
                foreach (var candidate in visible.Skip(page * pageSize).Take(pageSize))
                {
                    var item = candidate;
                    var label = new StackPanel();
                    label.Children.Add(Txt(item.Path, 13, Fg, false));
                    label.Children.Add(Txt(CleanupSize(item.SizeBytes) + "  ·  " +
                        String.Format(T("Изменён: {0:g} ({1} дн. назад)", "Modified: {0:g} ({1} days ago)"),
                            item.LastWriteUtc.ToLocalTime(), (int)(DateTime.UtcNow - item.LastWriteUtc).TotalDays), 12, Muted, false));
                    var box = new CheckBox { Content = label, IsChecked = cleanupSelected.Contains(item), IsEnabled = allowed, Foreground = Fg,
                        Margin = new Thickness(0, 3, 0, 5), VerticalContentAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetName(box, item.Path);
                    box.Checked += delegate { if (CleanupPreviewSelectionAllowed(preview)) { cleanupSelected.Add(item); update(); select.IsEnabled = visible.Any(x => !cleanupSelected.Contains(x)); clear.IsEnabled = true; } };
                    box.Unchecked += delegate
                    {
                        if (!CleanupPreviewSelectionAllowed(preview)) return;
                        cleanupSelected.Remove(item);
                        if (cleanupCandidateSelectedOnly) redraw();
                        else { update(); select.IsEnabled = true; clear.IsEnabled = visible.Any(cleanupSelected.Contains); }
                    };
                    results.Children.Add(box);
                }
                if (visible.Length == 0) results.Children.Add(Txt(T("Нет файлов по текущему фильтру.", "No files match the current filter."), 13, Muted, false));
                pager.Text = (visible.Length == 0 ? "0" : (page * pageSize + 1) + "–" + Math.Min((page + 1) * pageSize, visible.Length)) + " / " + visible.Length;
                previous.IsEnabled = page > 0;
                next.IsEnabled = (page + 1) * pageSize < visible.Length;
                update();
            };
            redraw();
            body.Children.Add(Surface(panel));
            return delegate { page = 0; redraw(); };
        }

        private string CleanupWorkspaceWarning(long available, long required)
        {
            if (available < 0) return T("Свободное место не удалось измерить при сканировании. Во время очистки будет выполнена повторная проверка.",
                "Available space could not be measured at scan time. Cleanup checks it again.");
            if (available < required) return T("При сканировании доступного места было меньше оценки. Файлы с недостаточным местом для копии будут пропущены.",
                "Available space at scan time was below the estimate. Files without sufficient backup space will be skipped.");
            return String.Empty;
        }

        private string CleanupSourceWorkspaceWarning(long available, long required)
        {
            if (available < 0) return T("Доступное место на исходном томе не удалось измерить. Оно проверяется перед записью журнала.",
                "Available space on the source volume could not be measured. It is checked before writing the journal.");
            if (available < required) return T("Доступное место на исходном томе меньше требуемого резерва для журнала. Файлы будут пропущены, если резерв недоступен.",
                "Available space on the source volume is below the required journal reserve. Files will be skipped if the reserve is unavailable.");
            return String.Empty;
        }

        private void ConfirmCleanup()
        {
            var preview = cleanupPreview;
            if (preview == null || !CleanupPreviewSelectionAllowed(preview) || cleanupSelected.Count == 0 || !StorageCleanup.CanMutate) return;
            var selected = CleanupReviewSelection(preview);
            string title = T("Подтвердить очистку файлов", "Confirm file cleanup");
            if (!PreviewConfirm(title, CleanupReviewDetail(preview, selected), T("Сохранить копии и очистить", "Back up and clean"))) return;
            cleanupPreview = null;
            cleanupSelected.Clear();
            cleanupScanNote = T("Выполните новое сканирование для следующей очистки.", "Scan again for another cleanup.");
            cleanupExclusions = null;
            cleanupExclusionsNote = null;
            RunCleanupJob(title, token => FormatCleanupResult(StorageCleanup.Apply(preview, selected, token)));
        }

        private string CleanupReviewDetail(StorageCleanupPreview preview, StorageCleanupCandidate[] selected)
        {
            var detail = new StringBuilder();
            detail.AppendLine(String.Format(T("Файлов: {0} · Объём: {1}", "Files: {0} · Size: {1}"), selected.Length,
                CleanupSize(selected.Sum(item => item.SizeBytes))));
            if (cleanupScannedAt != DateTime.MinValue)
                detail.AppendLine(T("Время предпросмотра (UTC) ", "Preview observed (UTC) ") + cleanupScannedAt.ToUniversalTime().ToString("u"));
            if (preview.IsLimited) detail.AppendLine(T("Список кандидатов неполный: достигнут предел проверки.", "Candidate coverage is partial: the scan reached its limit."));
            detail.AppendLine(T("Минимальный возраст в этом сканировании: ", "Minimum age in this scan: ") + CleanupAgeLabel(preview.MinimumAgeDays));
            detail.AppendLine(T("Возраст по дате создания и последнего изменения будет проверен повторно.",
                "The creation and last-modification age will be checked again."));
            detail.AppendLine(T("Список исключений будет проверен повторно перед очисткой.", "The exclusions list will be checked again before cleanup."));
            detail.AppendLine();
            detail.AppendLine(T("Перед удалением каждого файла будет сохранена резервная копия. Файлы с изменившимся состоянием или недоступной резервной копией будут пропущены.",
                "Each file is backed up before removal. Changed files and files that cannot be backed up will be skipped."));
            detail.AppendLine(T("Резервные копии хранятся в этой папке и занимают место на накопителе. Фактическое изменение свободного места может отличаться от объёма удалённых файлов.",
                "Backups are retained in this folder and occupy storage space. Actual free-space change can differ from the removed file size."));
            detail.AppendLine(preview.BackupDirectory);
            long required = StorageCleanup.EstimateWorkspaceBytes(selected);
            bool separateVolume = preview.Destination != null;
            long backupFree = separateVolume ? preview.BackupFreeBytes : preview.FreeBytes;
            if (separateVolume)
            {
                detail.AppendLine(T("Исходный том и отдельный том копий учитываются независимо. Архивы занимают место на выбранном томе.",
                    "The source volume and separate backup volume are accounted for independently. Backups occupy space on the selected volume."));
                detail.AppendLine(T("Выбранный том копий: ", "Selected backup volume: ") + preview.Destination.Root + " · " +
                    preview.Destination.VolumeId.ToString("D"));
                detail.AppendLine(T("Доступно на исходном томе при сканировании: ", "Available on source volume at scan: ") + CleanupSize(preview.FreeBytes));
                detail.AppendLine(T("Требуемый резерв для журнала на исходном томе: ", "Required source-volume journal reserve: ") +
                    CleanupSize(StorageCleanup.ExternalJournalWorkspaceBytes));
                string sourceWarning = CleanupSourceWorkspaceWarning(preview.FreeBytes, StorageCleanup.ExternalJournalWorkspaceBytes);
                if (!String.IsNullOrEmpty(sourceWarning)) detail.AppendLine(sourceWarning);
            }
            detail.AppendLine(T("Доступно на томе копий при сканировании: ", "Available on backup volume at scan: ") + CleanupSize(backupFree));
            detail.AppendLine(T("Оценка необходимого временного свободного места (наибольший файл и резерв): ",
                "Estimated temporary free space required (largest file and reserve): ") + CleanupSize(required));
            detail.AppendLine(T("Место проверяется до создания каждой резервной копии. При недостаточном или недоступном для проверки объёме файл будет пропущен.",
                "Space is checked before each backup is created. Files are skipped when sufficient available space cannot be verified."));
            string warning = CleanupWorkspaceWarning(backupFree, required);
            if (!String.IsNullOrEmpty(warning)) detail.AppendLine(warning);
            detail.AppendLine();
            foreach (var item in selected) detail.AppendLine(CleanupSize(item.SizeBytes) + " (" + item.SizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " " + T("байт", "bytes") + ")  ·  " + CleanupCategory(item.Category) + "  ·  " + item.Path);
            return detail.ToString();
        }

        private void SaveCleanupPlan()
        {
            var preview = cleanupPreview;
            if (preview == null || !CleanupPreviewSelectionAllowed(preview)) return;
            var selected = CleanupReviewSelection(preview);
            if (selected.Length == 0) return;
            string report = T("План очистки Winquora — выбранные локальные пути", "Winquora cleanup plan — selected local paths") + Environment.NewLine +
                Environment.NewLine + CleanupReviewDetail(preview, selected);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "winquora-cleanup-plan-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                Filter = T("Текстовый отчёт (*.txt)|*.txt", "Text report (*.txt)|*.txt"), DefaultExt = ".txt", AddExtension = true,
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                using (var file = new FileStream(dialog.FileName, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(report);
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                MessageBox.Show(this, T("План сохранён.", "Plan saved."), Title);
            }
            catch (Exception)
            {
                MessageBox.Show(this, T("Не удалось полностью сохранить план. Выберите новое имя файла и проверьте доступность места.",
                    "Could not save the complete plan. Choose a new filename and check available space."), Title);
            }
        }

        private StorageCleanupCandidate[] CleanupReviewSelection(StorageCleanupPreview preview)
        {
            return preview.Candidates.Where(cleanupSelected.Contains).ToArray();
        }

        private void RunCleanupJob(string title,Func<CancellationToken,string> operation, bool exclusionChange = false)
        {
            RunCleanupJob(title, (token, progress) => operation(token), exclusionChange);
        }

        private void RunCleanupJob(string title,Func<CancellationToken,IProgress<string>,string> operation, bool exclusionChange = false)
        {
            using(var cancellationSource=new CancellationTokenSource())
            {
                string result=String.Empty;bool finished=false;
                var dialog=new Window{Owner=this,Title=title,Width=520,Height=220,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                    ResizeMode=ResizeMode.NoResize,Background=Bg,Foreground=Fg,FontFamily=FontFamily};
                var content=new StackPanel{Margin=new Thickness(18)};dialog.Content=content;
                var note=Txt(exclusionChange ? T("Обновляется запись исключения…","Updating exclusion record…") :
                    T("Обрабатываются подтверждённые файлы…","Processing approved files…"),16,Fg,true);content.Children.Add(note);
                if(BrandDesign.Motion)content.Children.Add(new ProgressBar{IsIndeterminate=true,Height=4,Foreground=Accent,Margin=new Thickness(0,12,0,12)});
                content.Children.Add(Txt(exclusionChange ?
                    T("Отмена применяется до начала изменения записи.", "Cancellation applies before the record update begins.") :
                    T("Операция может занять некоторое время. Отмена остановит очередь на безопасной границе.",
                    "This may take some time. Cancellation stops the queue at a safe boundary."),13,Muted,false));
                Button cancel=null;
                Action requestCancel=delegate{
                    cancellationSource.Cancel();cancel.IsEnabled=false;
                    note.Text=T("Останавливаем операцию…","Stopping operation…");
                };
                cancel=Btn(T("Отменить","Cancel"),requestCancel,false);
                // The shared button action is suppressed during busy jobs; the modal cancel action remains available.
                cancel.Click+=delegate{if(busy)requestCancel();};
                cancel.HorizontalAlignment=HorizontalAlignment.Left;content.Children.Add(cancel);
                dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(!finished){e.Cancel=true;requestCancel();}};
                var updates=new Progress<string>(message=>
                {
                    if(!finished&&!cancellationSource.IsCancellationRequested)note.Text=message;
                });
                dialog.Loaded+=async delegate{
                    try{result=await Task.Run(()=>operation(cancellationSource.Token,updates));}
                    catch(OperationCanceledException){result=exclusionChange ? T("Изменение исключения отменено.","Exclusion update cancelled.") :
                        T("Операция отменена. Проверьте журнал восстановления.","Operation cancelled. Review the recovery journal.");}
                    catch(Exception error){
                        if(cleanupDestination!=null && IsCleanupDestinationUnavailable(error)) cleanupDestinationUnavailable=true;
                        result=error.GetBaseException().Message;
                    }
                    finally{
                        if(cancellationSource.IsCancellationRequested)result=(exclusionChange ?
                            T("Запрошена отмена. Проверьте обновлённый список исключений.","Cancellation requested. Check the refreshed exclusions list.") :
                            T("Запрошена отмена. Завершённые действия отражены в журнале.","Cancellation requested. Completed actions are recorded in the journal."))+"\n\n"+result;
                        finished=true;dialog.Close();
                    }
                };
                busy=true;progress.Visibility=Visibility.Visible;UpdateStatus();
                try{dialog.ShowDialog();}
                finally{busy=false;progress.Visibility=Visibility.Hidden;}
                cache.Clear();ResetHomeAssessment();Render();ReportDialog(title,result);
            }
        }

        private string FormatCleanupResult(StorageCleanupResult result)
        {
            var report = new StringBuilder();
            report.AppendLine(T("Сеанс: ", "Session: ") + result.SessionId);
            report.AppendLine(String.Format(T("Обработано файлов: {0} из {1}","Files processed: {0} of {1}"),result.Items.Length,result.SelectedCount));
            if(result.IsCancelled)report.AppendLine(T("Очередь остановлена по запросу.","Queue stopped on request."));
            if(result.StoppedForExclusionChange)report.AppendLine(T(
                "Исключения изменились или стали недоступны во время подготовки. Исходный файл текущей операции сохранён, дальнейшее удаление остановлено. Обновите список исключений и проверьте журнал.",
                "Exclusions changed or became unavailable during preparation. The current source file was retained and further removal stopped. Refresh exclusions and review the journal."));
            report.AppendLine(T("Удалено из исходных папок: ", "Removed from source folders: ") + CleanupSize(result.RemovedBytes));
            report.AppendLine(T("Размер сохранённых копий: ", "Retained backup size: ") + CleanupSize(result.BackupBytes));
            if (result.UsesSeparateVolume)
            {
                report.AppendLine(T("Том резервных копий: ", "Backup volume: ") + result.DestinationRoot);
                AppendCleanupSpaceReport(report, T("Свободное место на исходном томе", "Available space on source volume"),
                    result.FreeBytesBefore, result.FreeBytesAfter);
                AppendCleanupSpaceReport(report, T("Свободное место на томе копий", "Available space on backup volume"),
                    result.BackupFreeBytesBefore, result.BackupFreeBytesAfter);
            }
            else AppendCleanupSpaceReport(report, T("Свободное место", "Free space"), result.FreeBytesBefore, result.FreeBytesAfter);
            report.AppendLine(T("Результат по каждому файлу:", "Per-file results:"));
            foreach (var item in result.Items) AppendCleanupHistoryItem(report, item);
            return report.ToString();
        }

        private void AppendCleanupSpaceReport(StringBuilder report, string label, long before, long after)
        {
            report.AppendLine(label + T(" до: ", " before: ") + CleanupSize(before));
            report.AppendLine(label + T(" после: ", " after: ") + CleanupSize(after));
            if (before >= 0 && after >= 0)
            {
                long change = after - before;
                report.AppendLine(label + T(" — изменение: ", " change: ") + (change >= 0 ? "+" : "−") + CleanupSize(Math.Abs(change)));
            }
        }

        private string CleanupArchiveVolumeText(StorageCleanupHistoryItem item)
        {
            if (!item.ArchiveVolumeId.HasValue) return String.Empty;
            return (item.ArchiveVolumeUnavailable ?
                T("Том архива недоступен: ", "Archive volume unavailable: ") :
                T("Том архива: ", "Archive volume: ")) + item.ArchiveVolumeId.Value.ToString("D") +
                (item.ArchiveVolumeSerial.HasValue ? " · " + item.ArchiveVolumeSerial.Value.ToString("X8") : String.Empty);
        }

        private void AppendCleanupHistoryItem(StringBuilder report, StorageCleanupHistoryItem item)
        {
            report.AppendLine();
            report.AppendLine(CleanupState(item.State) + " · " + CleanupSize(item.SizeBytes) + " · " + item.Path);
            string archiveVolume = CleanupArchiveVolumeText(item);
            if (!String.IsNullOrEmpty(archiveVolume)) report.AppendLine(archiveVolume);
            if (!String.IsNullOrEmpty(item.BackupPath)) report.AppendLine(CleanupBackupLabel(item) + item.BackupPath);
            if (!String.IsNullOrEmpty(item.Message)) report.AppendLine(item.Message);
        }

        private async void LoadCleanupHistory(int token, StackPanel history)
        {
            if (cleanupHistoryRead == null)
            {
                cleanupHistoryCancellation = new CancellationTokenSource();
                var cancellationToken = cleanupHistoryCancellation.Token;
                cleanupHistoryRead = Task.Run(() => StorageCleanup.History(cancellationToken));
            }

            var read = cleanupHistoryRead;
            var source = cleanupHistoryCancellation;
            var cancelToken = source.Token;
            if (history.Children.Count > 1) history.Children.RemoveRange(1, history.Children.Count - 1);
            var status = Txt(cancelToken.IsCancellationRequested ?
                T("Отмена чтения журнала…", "Cancelling history read…") :
                T("Чтение журнала…", "Reading journal…"), 13, Muted, false);
            history.Children.Add(status);
            if (BrandDesign.Motion) history.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
            Button stop = null;
            stop = Btn(T("Отменить чтение журнала", "Cancel history read"), delegate
            {
                if (cleanupHistoryRead != read || read.IsCompleted) return;
                source.Cancel();
                status.Text = T("Отмена чтения журнала…", "Cancelling history read…");
                stop.IsEnabled = false;
            }, false);
            stop.IsEnabled = !cancelToken.IsCancellationRequested && !read.IsCompleted;
            stop.HorizontalAlignment = HorizontalAlignment.Left;
            stop.Margin = new Thickness(0, 8, 7, 7);
            history.Children.Add(stop);
            UpdateStatus();

            Action showRefresh = delegate
            {
                if (history.Children.Count > 1) history.Children.RemoveRange(1, history.Children.Count - 1);
                var refresh = Btn(T("Обновить журнал", "Refresh history"), delegate
                {
                    if (!closed && token == revision) LoadCleanupHistory(token, history);
                }, false);
                refresh.HorizontalAlignment = HorizontalAlignment.Left;
                refresh.Margin = new Thickness(0, 8, 7, 7);
                history.Children.Add(refresh);
            };
            try
            {
                var items = await read;
                cancelToken.ThrowIfCancellationRequested();
                if (closed || revision != token) return;
                showRefresh();
                if (items.Length == 0)
                {
                    history.Children.Add(Txt(T("Очисток ещё не было.", "No cleanups recorded."), 13, Muted, false));
                    return;
                }
                var sessions = items.GroupBy(item => item.SessionId).OrderByDescending(g => g.Max(item => item.CreatedUtc)).ToArray();
                history.Children.Add(Txt(T("Восстановление возвращает файл по исходному пути, если это безопасно. Существующий файл не перезаписывается.",
                    "Restore returns the file to its original path when safe. An existing file is never overwritten."), 13, Muted, false));
                history.Children.Add(Txt(T("После завершённого восстановления выберите архив для проверки оригинала и копии. Удаление потребует отдельного подтверждения.",
                    "After a finalized restore, select an archive to review the original and backup. Release requires separate confirmation."), 13, Muted, false));
                history.Children.Add(Txt(T("Для доступной сохранённой копии можно отдельно проверить содержимое архива.",
                    "You can separately verify the contents of an available retained backup."), 13, Muted, false));
                var picker = new ComboBox { Margin = new Thickness(0, 10, 0, 8), MinHeight = 32 };
                AutomationProperties.SetName(picker, T("Сеанс очистки", "Cleanup session"));
                foreach (var session in sessions)
                    picker.Items.Add(new ComboBoxItem { Content = session.Max(item => item.CreatedUtc).ToLocalTime().ToString("g") +
                        "  ·  " + session.Count() + "  ·  " + (session.Key??T("Непроверенные записи","Unverified records")), Tag = session.ToArray() });
                history.Children.Add(picker);
                var entries = new StackPanel();
                history.Children.Add(entries);
                picker.SelectionChanged += delegate
                {
                    entries.Children.Clear();
                    if (picker.SelectedItem != null)
                    {
                        var sessionItems = (StorageCleanupHistoryItem[])((ComboBoxItem)picker.SelectedItem).Tag;
                        cleanupHistorySelectedSession = sessionItems[0].SessionId;
                        RenderCleanupHistorySession(entries, sessionItems);
                    }
                };
                var previousSession = String.IsNullOrEmpty(cleanupHistorySelectedSession) ? null :
                    picker.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                        ((StorageCleanupHistoryItem[])i.Tag)[0].SessionId == cleanupHistorySelectedSession);
                if (previousSession != null) picker.SelectedItem = previousSession;
                else picker.SelectedIndex = 0;
            }
            catch (OperationCanceledException)
            {
                if (closed || revision != token) return;
                showRefresh();
                history.Children.Add(Txt(T("Чтение журнала отменено.", "History read cancelled."), 13, Muted, false));
            }
            catch (Exception error)
            {
                if (closed || revision != token) return;
                showRefresh();
                history.Children.Add(Txt(T("Журнал недоступен. ", "Journal unavailable. ") + error.GetBaseException().Message, 13, Muted, false));
            }
            finally
            {
                if (cleanupHistoryRead == read)
                {
                    cleanupHistoryRead = null;
                    cleanupHistoryCancellation = null;
                    source.Dispose();
                }
                if (!closed) UpdateStatus();
            }
        }

        private void RenderCleanupHistorySession(StackPanel panel, StorageCleanupHistoryItem[] items)
        {
            const int pageSize = 8;
            int page = 0;
            var restorable = items.Where(item => item.CanRestore && item.State != "BackupUnavailable" && !item.ArchiveVolumeUnavailable).ToArray();
            panel.Children.Add(Txt(String.Format(T("Доступно для восстановления: {0} из {1}", "Available to restore: {0} of {1}"), restorable.Length, items.Length), 13, Accent, true));
            var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(tools);
            var all = Btn(T("Восстановить файлы сеанса…", "Restore session files…"), () => ConfirmCleanupRestore(restorable), true);
            all.IsEnabled = restorable.Length > 0 && cleanupScan == null && !CleanupArchiveWorkRunning() &&
                cleanupDestinationRead == null && StorageCleanup.CanMutate;
            tools.Children.Add(all);
            var batch = CleanupBatchCandidates(items);
            var verifySession = Btn(T("Проверить копии сеанса…", "Verify session backups…"), () => StartCleanupBatchVerification(batch), false);
            verifySession.IsEnabled = batch.Length > 0 && cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null;
            tools.Children.Add(verifySession);
            Action redraw = null;
            var previous = Btn("‹", delegate { page--; redraw(); }, false);
            var next = Btn("›", delegate { page++; redraw(); }, false);
            AutomationProperties.SetName(previous, T("Предыдущие записи", "Previous history entries"));
            AutomationProperties.SetName(next, T("Следующие записи", "Next history entries"));
            var pager = Txt("", 12, Muted, false);
            tools.Children.Add(previous);
            tools.Children.Add(next);
            tools.Children.Add(pager);
            var entries = new StackPanel();
            panel.Children.Add(entries);
            redraw = delegate
            {
                entries.Children.Clear();
                foreach (var entry in items.Skip(page * pageSize).Take(pageSize))
                {
                    var item = entry;
                    var row = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
                    row.Children.Add(Txt(CleanupState(item.State) + "  ·  " + CleanupSize(item.SizeBytes), 13, Accent, true));
                    row.Children.Add(Txt(item.Path, 13, Fg, false));
                    string archiveVolume = CleanupArchiveVolumeText(item);
                    if (!String.IsNullOrEmpty(archiveVolume)) row.Children.Add(Txt(archiveVolume, 12,
                        item.ArchiveVolumeUnavailable ? Accent : Muted, false));
                    if (!String.IsNullOrEmpty(item.BackupPath))
                    {
                        row.Children.Add(Txt(CleanupBackupLabel(item) + item.BackupPath, 12, Muted, false));
                        if (item.BackupBytes > 0) row.Children.Add(Txt(
                            T("Размер архива по журналу: ", "Recorded archive size: ")
                            + CleanupSize(item.BackupBytes), 12, Muted, false));
                    }
                    string historyMessage = CleanupHistoryMessage(item);
                    if (!String.IsNullOrEmpty(historyMessage)) row.Children.Add(Txt(historyMessage, 12, Muted, false));
                    if (CanVerifyCleanupBackup(item))
                    {
                        var verify = Btn(T("Проверить копию…", "Verify backup…"), () => VerifyCleanupBackup(item), false);
                        verify.IsEnabled = cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null;
                        AutomationProperties.SetName(verify, T("Проверить копию ", "Verify backup ") + item.Path);
                        verify.HorizontalAlignment = HorizontalAlignment.Left;
                        verify.Margin = new Thickness(0, 4, 0, 0);
                        row.Children.Add(verify);
                    }
                    if (item.CanRestore && item.State != "BackupUnavailable" && !item.ArchiveVolumeUnavailable)
                    {
                        var restore = Btn(item.State == "RestorePending" ? T("Завершить восстановление…", "Finalize restore…") : T("Восстановить…", "Restore…"),
                            () => ConfirmCleanupRestore(new[] { item }), false);
                        restore.IsEnabled = cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null && StorageCleanup.CanMutate;
                        restore.HorizontalAlignment = HorizontalAlignment.Left;
                        restore.Margin = new Thickness(0, 4, 0, 0);
                        row.Children.Add(restore);
                    }
                    if (item.CanReviewRelease && !item.ArchiveVolumeUnavailable && (item.State == "Restored" || item.State == "ReleasePending"))
                    {
                        var release = Btn(T("Удалить архив восстановления…", "Release restored backup…"), () => ReviewCleanupBackupRelease(item), false);
                        release.IsEnabled = cleanupScan == null && !CleanupArchiveWorkRunning() && cleanupDestinationRead == null && StorageCleanup.CanMutate;
                        release.HorizontalAlignment = HorizontalAlignment.Left;
                        release.Margin = new Thickness(0, 4, 0, 0);
                        row.Children.Add(release);
                    }
                    entries.Children.Add(row);
                }
                pager.Text = (page * pageSize + 1) + "–" + Math.Min((page + 1) * pageSize, items.Length) + " / " + items.Length;
                previous.IsEnabled = page > 0;
                next.IsEnabled = (page + 1) * pageSize < items.Length;
            };
            redraw();
        }

        private void ConfirmCleanupRestore(StorageCleanupHistoryItem[] items)
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null || !StorageCleanup.CanMutate || items.Length == 0 ||
                items.Any(item => !item.CanRestore || item.State == "BackupUnavailable" || item.ArchiveVolumeUnavailable)) return;
            var detail = new StringBuilder();
            detail.AppendLine(T("Восстановление вернёт файлы по исходным путям, если пути и резервные копии пройдут проверку. Для уже совпадающего оригинала незавершённая операция может быть подтверждена без изменения файла. Существующие файлы не будут перезаписаны.",
                "Restore returns files to their original paths after validating the paths and backups. A pending restore can be finalized without changing an already matching original. Existing files will never be overwritten."));
            foreach (var item in items)
            {
                detail.AppendLine();
                detail.AppendLine((item.State == "RestorePending" ? T("Проверить и завершить: ", "Verify and finalize: ") : T("Восстановить: ", "Restore: ")) + item.Path);
                detail.AppendLine(T("Из копии: ", "From backup: ") + item.BackupPath);
                string archiveVolume = CleanupArchiveVolumeText(item);
                if (!String.IsNullOrEmpty(archiveVolume)) detail.AppendLine(archiveVolume);
            }
            bool finalizeOnly = items.All(item => item.State == "RestorePending");
            string title = finalizeOnly ? T("Подтвердить завершение восстановления", "Confirm restore finalization") : T("Подтвердить восстановление", "Confirm restore");
            if (!PreviewConfirm(title, detail.ToString(), finalizeOnly ? T("Завершить", "Finalize") : T("Восстановить", "Restore"))) return;
            cleanupPreview = null;
            cleanupSelected.Clear();
            cleanupScanNote = T("Выполните новое сканирование после восстановления.", "Scan again after restoring files.");
            RunCleanupJob(title, delegate(CancellationToken token, IProgress<string> progress)
            {
                var report = new StringBuilder();
                int processed = 0;
                foreach (var item in items)
                {
                    if(token.IsCancellationRequested)break;
                    try
                    {
                        int number = processed + 1;
                        AppendCleanupHistoryItem(report, StorageCleanup.Restore(item, token,
                            phase => progress.Report(CleanupRestoreProgressText(phase, number, items.Length))));
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception error)
                    {
                        report.AppendLine(item.Path);
                        report.AppendLine(error.GetBaseException().Message);
                    }
                    processed++;
                }
                return String.Format(T("Обработано записей: {0} из {1}", "Records processed: {0} of {1}"), processed, items.Length) +
                    Environment.NewLine + Environment.NewLine + report;
            });
        }

        private string CleanupRestoreProgressText(StorageCleanupRestorePhase phase, int number, int count)
        {
            string description;
            switch (phase)
            {
                case StorageCleanupRestorePhase.VerifyBackup: description = T("Проверяем резервную копию…", "Verifying backup…"); break;
                case StorageCleanupRestorePhase.StageFile: description = T("Подготавливаем файл…", "Staging file…"); break;
                case StorageCleanupRestorePhase.PublishFile: description = T("Проверяем исходный путь…", "Checking original path…"); break;
                default: description = T("Подтверждаем восстановление…", "Recording restoration…"); break;
            }
            return String.Format(T("Файл {0} из {1}. {2}", "File {0} of {1}. {2}"), number, count, description);
        }

        private string CleanupBackupLabel(StorageCleanupHistoryItem item)
        {
            return item.State == "Released" ? T("Удалённый архив: ", "Released archive: ") : T("Копия: ", "Backup: ");
        }

        private static bool CanVerifyCleanupBackup(StorageCleanupHistoryItem item)
        {
            return item.CanVerifyBackup && !String.IsNullOrEmpty(item.BackupPath) && !item.ArchiveVolumeUnavailable &&
                item.State != "BackupUnavailable" && item.State != "Released";
        }

        private void VerifyCleanupBackup(StorageCleanupHistoryItem item)
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null || !CanVerifyCleanupBackup(item)) return;
            StartCleanupArchiveRead(item, true);
        }

        private void ReviewCleanupBackupRelease(StorageCleanupHistoryItem item)
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null || !StorageCleanup.CanMutate || !item.CanReviewRelease || item.ArchiveVolumeUnavailable ||
                (item.State != "Restored" && item.State != "ReleasePending")) return;
            StartCleanupArchiveRead(item, false);
        }

        private void StartCleanupArchiveRead(StorageCleanupHistoryItem item, bool verifyOnly)
        {
            cleanupReleaseReviewPath = item.BackupPath ?? item.Path ?? String.Empty;
            cleanupReleaseReviewNote = null;
            cleanupArchiveVerificationOnly = verifyOnly;
            cleanupBackupVerificationSelection = null;
            cleanupBackupVerificationResult = null;
            cleanupBackupVerificationFailure = null;
            var source = new CancellationTokenSource();
            cleanupReleaseReviewCancellation = source;
            var read = Task.Run(() => verifyOnly ? StorageCleanup.VerifyBackup(item, source.Token) :
                StorageCleanup.ReviewRestoredBackup(item, source.Token));
            cleanupReleaseReviewRead = read;
            Render();
            scroll.ScrollToTop();
            if (verifyOnly) CompleteCleanupBackupVerification(read, source, revision, item);
            else CompleteCleanupBackupReview(read, source, revision);
        }

        private void CompleteCleanupBackupReview(Task<StorageCleanupHistoryItem> read, CancellationTokenSource source, int token)
        {
            CompleteCleanupArchiveRead(read, source, token, null, false);
        }

        private void CompleteCleanupBackupVerification(Task<StorageCleanupHistoryItem> read, CancellationTokenSource source, int token,
            StorageCleanupHistoryItem selected)
        {
            CompleteCleanupArchiveRead(read, source, token, selected, true);
        }

        private async void CompleteCleanupArchiveRead(Task<StorageCleanupHistoryItem> read, CancellationTokenSource source, int token,
            StorageCleanupHistoryItem selected, bool verifyOnly)
        {
            var cancel = source.Token;
            StorageCleanupHistoryItem verified = null;
            string failure = null;
            bool cancelled = false;
            bool ownsRead = false;
            try
            {
                verified = await read;
                cancel.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                cleanupReleaseReviewNote = T("Проверка архива отменена.", "Backup verification cancelled.");
            }
            catch (Exception error)
            {
                if (cancel.IsCancellationRequested)
                {
                    cancelled = true;
                    cleanupReleaseReviewNote = T("Проверка архива отменена.", "Backup verification cancelled.");
                }
                else failure = error.GetBaseException().Message;
            }
            finally
            {
                ownsRead = cleanupReleaseReviewRead == read;
                if (ownsRead)
                {
                    cleanupReleaseReviewPath = null;
                    cleanupReleaseReviewRead = null;
                    cleanupReleaseReviewCancellation = null;
                    cleanupArchiveVerificationOnly = false;
                }
                source.Dispose();
            }

            bool onStoragePage = !closed && !busy && current == "storage" && String.IsNullOrWhiteSpace(search.Text);
            bool active = ownsRead && onStoragePage && revision == token;
            if (active && !cancelled && verifyOnly)
            {
                cleanupBackupVerificationSelection = selected;
                cleanupBackupVerificationResult = verified;
                cleanupBackupVerificationFailure = failure;
            }
            if (onStoragePage) Render();
            else if (!closed) UpdateStatus();
            if (!active || cancelled || verifyOnly) return;

            if (verified != null && verified.CanReleaseBackup)
            {
                ConfirmCleanupBackupRelease(verified);
                return;
            }

            var report = new StringBuilder();
            report.AppendLine(T("Архив не прошёл проверку для удаления.", "Archive release verification failed."));
            if (verified != null) AppendCleanupHistoryItem(report, verified);
            if (!String.IsNullOrEmpty(failure)) report.AppendLine(failure);
            ReportDialog(T("Проверка архива восстановления", "Restored backup verification"), report.ToString());
        }

        private string FormatCleanupBackupVerification(StorageCleanupHistoryItem selected, StorageCleanupHistoryItem result, string failure)
        {
            var report = new StringBuilder();
            bool verified = result != null && result.ArchiveVerified && result.VerifiedUtc.HasValue &&
                !result.ArchiveVolumeUnavailable && result.State != "BackupUnavailable" && result.State != "Released";
            report.AppendLine(verified ?
                T("Содержимое архива соответствует контрольной сумме исходного файла в журнале.",
                    "Archive contents match the original file hash recorded in the journal.") :
                T("Целостность копии не подтверждена.", "Backup integrity was not verified."));
            if (verified)
            {
                report.AppendLine(T("Проверено (UTC): ", "Verified at (UTC): ") +
                    result.VerifiedUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
                report.AppendLine(result.RawArchiveHashVerified ?
                    T("SHA-256 сжатого архива соответствует журналу.", "Compressed archive SHA-256 matches the journal.") :
                    T("В журнале отсутствует SHA-256 сжатого архива. Проверено его распакованное содержимое.",
                        "Compressed archive SHA-256 is absent from the journal. The decompressed contents were verified."));
            }
            report.AppendLine(T("Выбранный файл: ", "Selected file: ") + selected.Path);
            var item = result ?? selected;
            report.AppendLine((result == null ? T("Состояние выбранной записи: ", "Selected journal state: ") :
                T("Состояние по результату проверки: ", "Journal state after verification: ")) + CleanupState(item.State));
            string archiveVolume = CleanupArchiveVolumeText(item);
            if (!String.IsNullOrEmpty(archiveVolume)) report.AppendLine(archiveVolume);
            else report.AppendLine(T("Хранилище: локальный архив по умолчанию.", "Storage: default local archive."));
            if (!String.IsNullOrEmpty(item.BackupPath)) report.AppendLine(T("Копия: ", "Backup: ") + item.BackupPath);
            else report.AppendLine(T("Путь архива недоступен.", "Archive path unavailable."));
            if (result != null && !String.IsNullOrEmpty(result.Message)) report.AppendLine(result.Message);
            if (!String.IsNullOrEmpty(failure)) report.AppendLine(failure);
            return report.ToString().TrimEnd();
        }

        private void ConfirmCleanupBackupRelease(StorageCleanupHistoryItem item)
        {
            if (cleanupScan != null || CleanupArchiveWorkRunning() || cleanupDestinationRead != null || !StorageCleanup.CanMutate || !item.CanReleaseBackup || item.ArchiveVolumeUnavailable) return;
            var detail = new StringBuilder();
            detail.AppendLine(T("Оригинал и резервная копия прошли проверку.", "The original and backup passed verification."));
            detail.AppendLine();
            detail.AppendLine(T("Резервный архив будет удалён безвозвратно только после того, как Winquora повторно проверит завершённое восстановление и целостность оригинала. Исходный файл будет сохранён. В дальнейшем восстановление из этого архива будет невозможно.",
                "This backup archive will be permanently deleted only after Winquora rechecks the finalized restore and verifies the original file is intact. The original file is retained. Future recovery from this archive will be unavailable."));
            detail.AppendLine();
            detail.AppendLine(T("Исходный файл: ", "Original file: ") + item.Path);
            detail.AppendLine();
            detail.AppendLine(T("Архив для удаления: ", "Archive to release: ") + item.BackupPath);
            string archiveVolume = CleanupArchiveVolumeText(item);
            if (!String.IsNullOrEmpty(archiveVolume)) detail.AppendLine(archiveVolume);
            detail.AppendLine(T("Размер архива по журналу: ", "Recorded archive size: ") + CleanupSize(item.BackupBytes));
            string title = T("Подтвердить удаление архива восстановления", "Confirm restored backup release");
            if (!PreviewConfirm(title, detail.ToString(), T("Удалить архив", "Release archive"))) return;
            RunCleanupJob(title, token =>
            {
                token.ThrowIfCancellationRequested();
                var result = StorageCleanup.ReleaseRestoredBackup(item);
                var report = new StringBuilder();
                report.AppendLine(T("Объём удалённого архива: ", "Archive bytes released: ") + CleanupSize(result.ArchiveReleasedBytes) +
                    " (" + result.ArchiveReleasedBytes.ToString("N0") + T(" байт)", " bytes)"));
                if (result.ArchiveVolumeId.HasValue)
                {
                    AppendCleanupSpaceReport(report, T("Свободное место на исходном томе", "Available space on source volume"),
                        result.FreeBytesBefore, result.FreeBytesAfter);
                    AppendCleanupSpaceReport(report, T("Свободное место на томе копий", "Available space on backup volume"),
                        result.BackupFreeBytesBefore, result.BackupFreeBytesAfter);
                }
                else AppendCleanupSpaceReport(report, T("Свободное место", "Free space"), result.FreeBytesBefore, result.FreeBytesAfter);
                report.AppendLine(T("На измеренное свободное место также может влиять активность других программ.",
                    "Activity from other applications may also affect measured available space."));
                AppendCleanupHistoryItem(report, result);
                return report.ToString();
            });
        }
    }
}
