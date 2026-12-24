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
        private Task<ScheduledStartupInventory> startupTaskRead;
        private CancellationTokenSource startupTaskCancellation;
        private ScheduledStartupInventory startupTaskSnapshot;
        private string startupTaskNote;
        private string startupTaskQuery = "";

        private void RenderStartupTaskPanel()
        {
            var card = new StackPanel();
            card.Children.Add(Txt(T("Задачи автозагрузки Windows", "Scheduled Startup tasks"), 18, Fg, true));
            card.Children.Add(Txt(T("Проверка показывает обнаруженные задачи с триггерами загрузки или входа, включая неполностью классифицированные записи.",
                "The read lists observed boot or logon tasks, including entries that could not be fully classified."), 13, Muted, false));
            var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            card.Children.Add(tools);
            var read = Btn(T("Прочитать задачи автозагрузки", "Read Startup tasks"), StartStartupTaskRead, false);
            read.IsEnabled = startupTaskRead == null;
            tools.Children.Add(read);
            tools.Children.Add(Btn(T("Открыть Планировщик заданий", "Open Task Scheduler"), () =>
                SystemEngine.Maintain("maint.tasks",en), false));
            if (startupTaskRead != null)
            {
                var pending = startupTaskRead;
                var source = startupTaskCancellation;
                var status = Txt(source.IsCancellationRequested ? T("Отмена чтения задач…", "Cancelling task read…") :
                    T("Чтение задач автозагрузки…", "Reading Startup tasks…"), 13, Accent, true);
                card.Children.Add(status);
                Button cancel = null;
                cancel = Btn(T("Отменить чтение задач", "Cancel task read"), delegate
                {
                    if (startupTaskRead != pending) return;
                    source.Cancel();
                    status.Text = T("Отмена чтения задач…", "Cancelling task read…");
                    cancel.IsEnabled = false;
                }, false);
                cancel.IsEnabled = !source.IsCancellationRequested;
                tools.Children.Add(cancel);
                if (BrandDesign.Motion) card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent });
            }
            else if (!String.IsNullOrEmpty(startupTaskNote))
                card.Children.Add(Txt(startupTaskNote, 13, Muted, false));
            else if (startupTaskSnapshot == null)
                card.Children.Add(Txt(T("Прочитайте задачи для просмотра локального списка.", "Read the tasks to view the local inventory."), 13, Muted, false));

            if (startupTaskSnapshot != null) RenderStartupTaskInventory(card, startupTaskSnapshot);
            body.Children.Add(Surface(card));
        }

        private string StartupTaskInventoryStatus(ScheduledStartupStatus status)
        {
            switch (status)
            {
                case ScheduledStartupStatus.Complete: return T("Список получен полностью.", "Inventory completed.");
                case ScheduledStartupStatus.Partial: return T("Список неполный.", "Inventory is partial.");
                case ScheduledStartupStatus.Cancelled: return T("Чтение задач отменено.", "Task read cancelled.");
                default: return T("Планировщик заданий недоступен.", "Task Scheduler unavailable.");
            }
        }

        private void RenderStartupTaskInventory(StackPanel card, ScheduledStartupInventory snapshot)
        {
            card.Children.Add(Txt(StartupTaskInventoryStatus(snapshot.Status), 13,
                snapshot.Status == ScheduledStartupStatus.Complete ? Fg : Accent, true));
            if (snapshot.ObservedUtc != DateTime.MinValue)
                card.Children.Add(Txt(T("Получено: ", "Observed: ") + snapshot.ObservedUtc.ToLocalTime().ToString("g"), 12, Muted, false));
            var entries = snapshot.Entries ?? new ScheduledStartupEntry[0];
            card.Children.Add(Txt(String.Format(T("Проверено папок: {0} · Проверено задач: {1} · Прочие задачи: {2}",
                "Folders reviewed: {0} · Tasks reviewed: {1} · Other tasks: {2}"), snapshot.FoldersReviewed, snapshot.TasksReviewed, snapshot.OtherTasks), 13, Muted, false));
            card.Children.Add(Txt(String.Format(T("Неклассифицированные: {0} · Неполные записи: {1} · Недоступные папки: {2}",
                "Unclassified: {0} · Incomplete entries: {1} · Inaccessible folders: {2}"), snapshot.UnclassifiedTasks, snapshot.IncompleteTasks, snapshot.InaccessibleFolders), 13, Muted, false));
            if (snapshot.LimitReached)
                card.Children.Add(Txt(T("Достигнут предел чтения. Покрытие неполное.", "The read reached a limit. Coverage is incomplete."), 13, Accent, true));
            if (entries.Length == 0)
            {
                card.Children.Add(Txt(snapshot.Status == ScheduledStartupStatus.Complete ?
                    T("Записи загрузки или входа не обнаружены.", "No boot or logon entries reported.") :
                    T("Записи для отображения не получены.", "No entries were collected for display."), 13, Muted, false));
                return;
            }
            var filtering = new TextBox { Text = startupTaskQuery, Background = Card, Foreground = Fg, BorderBrush = Line,
                Padding = Pad(8, 5), Margin = new Thickness(0, 7, 0, 4) };
            AutomationProperties.SetName(filtering, T("Поиск задачи по имени или пути", "Search tasks by name or path"));
            card.Children.Add(Txt(T("Поиск задачи по имени или пути", "Search tasks by name or path"), 12, Muted, false));
            card.Children.Add(filtering);
            var tools = new WrapPanel { Margin = new Thickness(0, 4, 0, 5) };
            card.Children.Add(tools);
            var rows = new StackPanel();
            const int size = 8;
            int page = 0;
            Action redraw = null;
            var previous = Btn("‹", () => { page--; redraw(); }, false);
            var next = Btn("›", () => { page++; redraw(); }, false);
            AutomationProperties.SetName(previous, T("Предыдущие задачи", "Previous tasks"));
            AutomationProperties.SetName(next, T("Следующие задачи", "Next tasks"));
            var count = Txt("", 13, Muted, false);
            tools.Children.Add(previous); tools.Children.Add(next); tools.Children.Add(count);
            redraw = delegate
            {
                var matches = entries.Where(entry => String.IsNullOrEmpty(startupTaskQuery) ||
                    (entry.Path ?? "").IndexOf(startupTaskQuery, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (entry.Name ?? "").IndexOf(startupTaskQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
                int last = Math.Max(0, (matches.Length - 1) / size);
                page = Math.Max(0, Math.Min(page, last));
                count.Text = String.Format(T("Совпадений: {0} из {1} · Страница {2}/{3}", "Matching: {0} of {1} · Page {2}/{3}"),
                    matches.Length, entries.Length, page + 1, last + 1);
                previous.IsEnabled = page > 0;
                next.IsEnabled = page < last;
                rows.Children.Clear();
                foreach (var entry in matches.Skip(page * size).Take(size))
                {
                    var row = new StackPanel { Margin = new Thickness(0, 7, 0, 7) };
                    row.Children.Add(Txt(entry.Path ?? entry.Name, 15, Fg, true));
                    row.Children.Add(Txt(ScheduledStartupTasks.EntryReport(entry, en), 13, Muted, false));
                    foreach (string path in (entry.Actions ?? new ScheduledStartupAction[0])
                        .Where(action => action.Kind == "Exec" && action.ExecPath != null)
                        .Select(action => action.ExecPath).Distinct(StringComparer.OrdinalIgnoreCase))
                        AddExecutableTrustButton(row, path, ExecutableTargetKind.TaskPath);
                    rows.Children.Add(new Border { Child = row, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) });
                }
                if (matches.Length == 0) rows.Children.Add(Txt(T("Нет совпадений.", "No matching tasks."), 13, Muted, false));
            };
            filtering.TextChanged += delegate { startupTaskQuery = filtering.Text; page = 0; redraw(); };
            card.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 470, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            redraw();
        }

        private void StartStartupTaskRead()
        {
            if (startupTaskRead != null) return;
            startupTaskSnapshot = null;
            startupTaskNote = null;
            var source = new CancellationTokenSource();
            startupTaskCancellation = source;
            var read = Task.Run(() => ScheduledStartupTasks.Read(source.Token));
            startupTaskRead = read;
            Render();
            CompleteStartupTaskRead(read, source);
        }

        private async void CompleteStartupTaskRead(Task<ScheduledStartupInventory> read, CancellationTokenSource source)
        {
            try
            {
                var result = await read;
                if (source.IsCancellationRequested && result.Status != ScheduledStartupStatus.Cancelled)
                    startupTaskNote = T("Чтение задач отменено.", "Task read cancelled.");
                else startupTaskSnapshot = result;
            }
            catch (Exception)
            {
                startupTaskNote = source.IsCancellationRequested ? T("Чтение задач отменено.", "Task read cancelled.") :
                    T("Не удалось прочитать задачи автозагрузки.", "Unable to read Startup tasks.");
            }
            finally
            {
                if (startupTaskRead == read) { startupTaskRead = null; startupTaskCancellation = null; }
                source.Dispose();
                if (!closed && !busy && current == "startup" && String.IsNullOrWhiteSpace(search.Text)) Render();
                else if (!closed) UpdateStatus();
            }
        }
    }
}
