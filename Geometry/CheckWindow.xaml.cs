using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace RevitNwcExportTool.Geometry
{
    public partial class CheckWindow : Window
    {
        private readonly ObservableCollection<CheckRow> rows = new ObservableCollection<CheckRow>();
        private readonly Dictionary<string, CheckRow> knownPaths =
            new Dictionary<string, CheckRow>(StringComparer.OrdinalIgnoreCase);
        private readonly ICollectionView visibleRows;
        private readonly ICheckBatch handler;
        private readonly string revitYear;
        private readonly string revitUser;
        private readonly Action<string> copyToClipboard;
        private CheckRow[] batch = Array.Empty<CheckRow>();
        private string geometryReport = "";
        private string exportPaths = "";
        private int markedCount;
        private bool checking;
        private bool loadingSources;
        private bool closeAfterBatch;
        private bool closed;

        internal CheckWindow(ICheckBatch handler, string revitYear, string revitUser,
            Action<string> copyToClipboard = null)
        {
            this.handler = handler;
            this.revitYear = revitYear;
            this.revitUser = revitUser;
            this.copyToClipboard = copyToClipboard ?? (text => Clipboard.SetText(text, TextDataFormat.UnicodeText));
            InitializeComponent();
            visibleRows = CollectionViewSource.GetDefaultView(rows);
            visibleRows.Filter = MatchesSearch;
            Models.ItemsSource = visibleRows;
            handler.Progress += OnProgress;
            handler.Finished += OnFinished;
            ShowCounts();
        }

        internal bool IsBusy => checking || loadingSources;

        internal void PrepareSource(string source, string[] modelPaths)
        {
            if (!string.IsNullOrWhiteSpace(source))
                SourcePath.Text = source;
            if (modelPaths == null || modelPaths.Length == 0)
                return;

            foreach (CheckRow row in rows)
                row.IsChecked = false;
            CheckRow[] targets = modelPaths.Select(GetOrAddRow).Distinct().ToArray();
            foreach (CheckRow row in targets)
                row.IsChecked = true;

            SearchBox.Clear();
            ReportPanel.IsExpanded = false;
            Models.SelectedItem = targets[0];
            if (IsLoaded)
                Models.ScrollIntoView(targets[0]);
            ShowCounts("Передано из анализа NWC " + targets.Length + ".");
        }

        private void AddFilesClick(object sender, RoutedEventArgs args)
        {
            var picker = new OpenFileDialog
            {
                Filter = "Модели Revit (*.rvt)|*.rvt",
                Multiselect = true,
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) == true)
                AddPaths(picker.FileNames.Where(ModelSources.IsModel));
        }

        private async void AddFolderClick(object sender, RoutedEventArgs args)
        {
            string folder = ChooseLocalFolder();
            if (folder == null)
                return;

            SourcePath.Text = folder;
            await LoadPathsAsync(() => ReadSourceAsync(folder, folderOnly: true), AddPaths);
        }

        private string ChooseLocalFolder()
        {
            using (var picker = new Forms.FolderBrowserDialog { ShowNewFolderButton = false })
            {
                return picker.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) == Forms.DialogResult.OK
                    ? picker.SelectedPath
                    : null;
            }
        }

        private async void AddPathClick(object sender, RoutedEventArgs args) => await AddEnteredPathAsync();

        private async void SourcePathKeyDown(object sender, KeyEventArgs args)
        {
            if (args.Key != Key.Enter)
                return;

            args.Handled = true;
            await AddEnteredPathAsync();
        }

        private async Task AddEnteredPathAsync()
        {
            if (checking || loadingSources)
                return;

            string path = SourcePath.Text.Trim().Trim('"').Trim();
            if (string.IsNullOrWhiteSpace(path))
            {
                Footer.Text = "Укажите путь к папке или файлу RVT.";
                SourcePath.Focus();
                return;
            }

            await LoadPathsAsync(() => ReadSourceAsync(path, folderOnly: false), AddPaths);
        }

        private Task<string[]> ReadSourceAsync(string path, bool folderOnly)
        {
            bool server = ModelSources.IsServerPath(path);
            if (!server && !Path.IsPathRooted(path))
                throw new FormatException("Укажите полный путь к папке или файлу RVT.");

            string fullPath = server ? ModelSources.NormalizeServerPath(path) : Path.GetFullPath(path);
            bool model = ModelSources.IsModel(fullPath) &&
                !path.EndsWith("/", StringComparison.Ordinal) && !path.EndsWith("\\", StringComparison.Ordinal);
            if (model && !folderOnly)
                return Task.FromResult(new[] { fullPath });
            if (model && server)
                throw new FormatException("Для отчёта укажите папку Revit Server.");

            return server
                ? ModelSources.ReadServerFolderAsync(fullPath, revitYear, revitUser)
                : Task.Run(() => ModelSources.ReadLocalFolder(fullPath));
        }

        private void ReportExpanded(object sender, RoutedEventArgs args) => ReportText?.Focus();

        private void ChooseReportFolderClick(object sender, RoutedEventArgs args)
        {
            string folder = ChooseLocalFolder();
            if (folder != null)
                SourcePath.Text = folder;
        }

        private async void RunReportClick(object sender, RoutedEventArgs args)
        {
            if (checking || loadingSources)
                return;

            string folder = SourcePath.Text.Trim().Trim('"').Trim();
            string[] names = ModelReport.ReadNames(ReportText.Text);
            if (names.Length == 0)
            {
                SetReportSummary("Вставьте строки отчёта с именами файлов .rvt.");
                ReportText.Focus();
                return;
            }
            if (string.IsNullOrWhiteSpace(folder))
            {
                SetReportSummary("Укажите папку, в которой лежат модели из отчёта.");
                SourcePath.Focus();
                return;
            }

            ReportSummary.Visibility = Visibility.Collapsed;
            await LoadPathsAsync(() => ReadSourceAsync(folder, folderOnly: true),
                paths => CheckReportMatches(names, paths));
        }

        private void CheckReportMatches(string[] names, string[] folderPaths)
        {
            string[] paths = ModelReport.MatchPaths(names, folderPaths, out string[] unmatched);
            string summary = "Моделей в отчёте " + names.Length + " · Найдено " + paths.Length;
            if (unmatched.Length > 0)
                summary += " · Без совпадения " + unmatched.Length + "\n" + string.Join(", ", unmatched);
            SetReportSummary(summary);
            if (paths.Length == 0)
            {
                ShowCounts("В папке нет однозначных совпадений с отчётом.");
                return;
            }

            CheckRow[] targets = paths.Select(GetOrAddRow).ToArray();
            SearchBox.Clear();
            Models.SelectedItem = targets[0];
            UpdateEmptyText();
            StartBatch(targets);
        }

        private void SetReportSummary(string text)
        {
            ReportSummary.Text = text;
            ReportSummary.Visibility = Visibility.Visible;
        }

        private async Task LoadPathsAsync(Func<Task<string[]>> load, Action<string[]> accept)
        {
            loadingSources = true;
            UpdateControls();
            Footer.Text = "Чтение списка моделей…";
            try
            {
                string[] paths = await load();
                if (!closed)
                    accept(paths);
            }
            catch (Exception ex)
            {
                if (!closed)
                    Footer.Text = "Не удалось добавить модели. " + ex.Message;
            }
            finally
            {
                loadingSources = false;
                if (!closed)
                    UpdateControls();
            }
        }

        private void AddPaths(IEnumerable<string> paths)
        {
            int found = 0;
            int countBefore = rows.Count;
            foreach (string path in paths)
            {
                found++;
                GetOrAddRow(path);
            }

            if (Models.SelectedItem == null)
                Models.SelectedItem = visibleRows.Cast<CheckRow>().FirstOrDefault();
            int added = rows.Count - countBefore;
            string message = added > 0 ? "Добавлено " + added + "." :
                found == 0 ? "В папке нет моделей RVT." : "Модели уже в списке.";
            ShowCounts(message);
        }

        private CheckRow GetOrAddRow(string path)
        {
            if (knownPaths.TryGetValue(path, out CheckRow existing))
                return existing;

            var row = new CheckRow(path);
            row.PropertyChanged += OnRowChanged;
            knownPaths.Add(path, row);
            rows.Add(row);
            markedCount++;
            return row;
        }

        private void SearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs args)
        {
            if (visibleRows == null)
                return;

            visibleRows.Refresh();
            UpdateEmptyText();
        }

        private bool MatchesSearch(object item)
        {
            var row = (CheckRow)item;
            return row.Path.IndexOf(SearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private void ToggleMarksClick(object sender, RoutedEventArgs args)
        {
            bool mark = markedCount < rows.Count;
            foreach (CheckRow row in rows)
                row.IsChecked = mark;
        }

        private void RemoveMarkedClick(object sender, RoutedEventArgs args)
        {
            foreach (CheckRow row in rows.Where(item => item.IsChecked).ToArray())
            {
                row.PropertyChanged -= OnRowChanged;
                knownPaths.Remove(row.Path);
                rows.Remove(row);
            }

            markedCount = 0;
            ShowCounts();
        }

        private void OnRowChanged(object sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(CheckRow.IsChecked))
                return;

            markedCount += ((CheckRow)sender).IsChecked ? 1 : -1;
            ShowCounts();
        }

        private void RunClick(object sender, RoutedEventArgs args)
        {
            CheckRow[] targets = rows.Where(row => row.IsChecked).ToArray();
            if (targets.Length > 0)
                StartBatch(targets);
        }

        private void StartBatch(CheckRow[] targets)
        {
            if (checking)
                return;

            batch = targets;
            geometryReport = "";
            exportPaths = "";
            checking = true;
            BatchProgress.Maximum = batch.Length;
            BatchProgress.Value = 0;
            BatchProgress.Visibility = Visibility.Visible;
            StopButton.IsEnabled = true;
            UpdateControls();
            handler.Start(batch, ViewName.Text.Trim());
        }

        private void OnProgress(string model, int remaining)
        {
            BatchProgress.Value = batch.Length - remaining;
            Footer.Text = "Модель " + (batch.Length - remaining + 1) + " из " + batch.Length + " · " + model;
        }

        private void OnFinished(string message)
        {
            checking = false;
            if (closeAfterBatch)
            {
                Close();
                return;
            }

            int host = batch.Count(row => row.Status == CheckStatus.HostGeometry);
            int linked = batch.Count(row => row.Status == CheckStatus.LinkedGeometry);
            int empty = batch.Count(row => row.Status == CheckStatus.Empty);
            int skipped = batch.Count(row => row.Status == CheckStatus.ViewUnavailable || row.Status == CheckStatus.Error);
            int pending = batch.Length - host - linked - empty - skipped;
            BatchProgress.Value = batch.Length - pending;
            Footer.Text = message + "  Есть 3D " + host + " · Только в связях " + linked +
                " · Пусто " + empty + " · Не проверено " + (skipped + pending);
            geometryReport = string.Join(Environment.NewLine, batch
                .Where(row => row.Status == CheckStatus.HostGeometry || row.Status == CheckStatus.LinkedGeometry)
                .Select(row => row.Name + " — " + row.StatusText));
            exportPaths = string.Join(Environment.NewLine, batch
                .Where(row => row.Status == CheckStatus.HostGeometry).Select(row => row.Path));
            if (exportPaths.Length > 0)
                geometryReport += Environment.NewLine + Environment.NewLine + ModelReport.ExportPathsHeader +
                    Environment.NewLine + exportPaths;
            UpdateControls();
        }

        private void CopyGeometryReportClick(object sender, RoutedEventArgs args) =>
            CopyGeometryText(geometryReport, "Отчёт 3D скопирован.");

        private void CopyExportPathsClick(object sender, RoutedEventArgs args) =>
            CopyGeometryText(exportPaths, "Пути скопированы. В окне экспорта нажмите «Вставить пути RVT».");

        private void CopyGeometryText(string text, string confirmation)
        {
            if (IsBusy || text.Length == 0)
                return;

            try
            {
                copyToClipboard(text);
                Footer.Text = confirmation;
            }
            catch (ExternalException)
            {
                Footer.Text = "Буфер обмена недоступен. Повторите копирование.";
            }
        }

        private void StopClick(object sender, RoutedEventArgs args) => RequestStop();

        private void CloseClick(object sender, RoutedEventArgs args) => Close();

        private void RequestStop()
        {
            handler.RequestStop();
            StopButton.IsEnabled = false;
            Footer.Text = "Остановка после текущей модели…";
        }

        protected override void OnClosing(CancelEventArgs args)
        {
            base.OnClosing(args);
            if (checking)
            {
                args.Cancel = true;
                closeAfterBatch = true;
                RequestStop();
            }
        }

        protected override void OnClosed(EventArgs args)
        {
            closed = true;
            handler.Progress -= OnProgress;
            handler.Finished -= OnFinished;
            base.OnClosed(args);
        }

        private void ShowCounts(string message = null)
        {
            Footer.Text = (message == null ? "" : message + "  ") +
                "В списке " + rows.Count + " · Отмечено " + markedCount;
            UpdateControls();
            UpdateEmptyText();
        }

        private void UpdateControls()
        {
            bool idle = !checking && !loadingSources;
            SourcePanel.IsEnabled = idle;
            ListActions.IsEnabled = idle;
            RunButton.IsEnabled = idle && markedCount > 0;
            CopyGeometryReportButton.IsEnabled = idle && geometryReport.Length > 0;
            CopyExportPathsButton.IsEnabled = idle && exportPaths.Length > 0;
            RemoveButton.IsEnabled = markedCount > 0;
            ToggleMarks.IsEnabled = rows.Count > 0;
            ToggleMarks.Content = markedCount == rows.Count ? "Снять отметки" : "Отметить все";
            StopButton.Visibility = checking ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateEmptyText()
        {
            EmptyText.Visibility = visibleRows.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = rows.Count == 0 ? "Добавьте модели RVT." : "По запросу ничего не найдено.";
        }

        private sealed class DialogOwner : Forms.IWin32Window
        {
            public DialogOwner(IntPtr handle)
            {
                Handle = handle;
            }

            public IntPtr Handle { get; }
        }
    }
}
