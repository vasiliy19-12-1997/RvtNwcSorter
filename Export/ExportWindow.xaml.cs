using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using RevitNwcExportTool.Geometry;

namespace RevitNwcExportTool.Export
{
    internal partial class ExportWindow : Window
    {
        private readonly ObservableCollection<string> models = new ObservableCollection<string>();
        private readonly bool exporterAvailable;
        private readonly Func<string> readClipboard;
        private readonly FolderHistory folders;
        private bool analyzing;
        private bool closed;

        internal ExportWindow(bool exporterAvailable = true, Func<string> readClipboard = null, FolderHistory folders = null)
        {
            InitializeComponent();
            this.exporterAvailable = exporterAvailable;
            this.readClipboard = readClipboard ?? (() => Clipboard.GetText(TextDataFormat.UnicodeText));
            this.folders = folders ?? new FolderHistory();
            SorterHost.PropertyMap.Remove(nameof(SorterHost.Background));
            SorterHost.PropertyMap.Remove(nameof(SorterHost.Foreground));
            var sorter = new SorterPanel(RequestGeometry, () => new WindowInteropHelper(this).Handle, this.folders);
            SorterHost.Child = sorter;
            Closed += (_, __) =>
            {
                closed = true;
                sorter.RememberDirectory();
                this.folders.Remember(FolderHistory.ExportDestination, Destination.Text);
                SorterHost.Dispose();
            };
            Models.ItemsSource = models;
            Destination.Text = this.folders.Get(FolderHistory.ExportDestination);
            ViewName.Text = ExportOptions.DefaultView;
            TemplateName.Text = ExportOptions.DefaultTemplate;
            TemplateSource.Text = ExportOptions.DefaultTemplateSource;
            WorksetTokens.Text = ExportOptions.DefaultWorksets;
            ThemeToggle.IsChecked = ExportTheme.DarkPreference;
            ExportTheme.Apply(this, DarkTheme);
            ThemeToggle.Checked += ChangeTheme;
            ThemeToggle.Unchecked += ChangeTheme;
            UpdateCount();
        }

        internal ExportOptions Options { get; private set; }
        internal ExportJob[] Jobs { get; private set; }
        internal bool DarkTheme => ThemeToggle.IsChecked == true;
        internal bool IsClosed => closed;
        internal (string Source, string[] Models)? GeometryRequest { get; private set; }
        private string LocalSourceFolder => models.Where(path => !ModelSources.IsServerPath(path))
            .Select(Path.GetDirectoryName).FirstOrDefault();
        private string SourceDialogFolder
        {
            get
            {
                string remembered = folders.Get(FolderHistory.ExportSource);
                return remembered.Length > 0 ? remembered : LocalSourceFolder ?? Destination.Text;
            }
        }

        internal bool ShowUntilExport()
        {
            Options = null;
            Jobs = null;
            ShowDialog();
            return !closed && Jobs != null;
        }

        private void RequestGeometry(string source, string[] paths)
        {
            GeometryRequest = (source, paths);
            Close();
        }

        private void ChangeTheme(object sender, RoutedEventArgs args)
        {
            ExportTheme.Apply(this, DarkTheme);
            ExportTheme.Save(DarkTheme);
        }

        private void AddFiles(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Модели Revit (*.rvt)|*.rvt", Multiselect = true, InitialDirectory = SourceDialogFolder
            };
            if (dialog.ShowDialog(this) == true)
            {
                folders.Remember(FolderHistory.ExportSource, Path.GetDirectoryName(dialog.FileName));
                Add(dialog.FileNames);
            }
        }

        private void AddFolder(object sender, RoutedEventArgs args) => TryAction(() =>
        {
            string path = PickFolder(SourceDialogFolder);
            if (path == null)
                return;
            folders.Remember(FolderHistory.ExportSource, path);
            string[] found = ModelSources.ReadLocalFolder(path);
            if (found.Length == 0)
                throw new InvalidOperationException("В выбранной папке нет RVT.");
            Add(found);
        });

        private void PasteRvtPaths(object sender, RoutedEventArgs args) => TryAction(() =>
        {
            string[] paths = ModelReport.ReadExportPaths(readClipboard(), out int invalidLines);
            if (paths.Length == 0)
                throw new InvalidOperationException("В буфере обмена нет полных путей к RVT.");

            int before = models.Count;
            Add(paths);
            string local = paths.FirstOrDefault(path => !ModelSources.IsServerPath(path));
            if (local != null)
                folders.Remember(FolderHistory.ExportSource, Path.GetDirectoryName(local));
            int added = models.Count - before;
            string summary = $"Добавлено RVT: {added}. Уже в списке: {paths.Length - added}.";
            if (invalidLines > 0)
                summary += $" Строк без полного пути к RVT: {invalidLines}.";
            ShowFeedback(summary);
        });

        private async void AnalyzeMissing(object sender, RoutedEventArgs args)
        {
            string folder = null;
            TryAction(() => folder = PickFolder(SourceDialogFolder));
            if (folder != null)
                await AnalyzeMissingAsync(folder);
        }

        internal async Task AnalyzeMissingAsync(string folder)
        {
            analyzing = true;
            QueueActions.IsEnabled = false;
            Models.IsEnabled = false;
            SortingTab.IsEnabled = false;
            UpdateCount();
            ShowFeedback("Анализ папки выгрузки…");
            try
            {
                var result = await Task.Run(() =>
                {
                    NwcIssue[] issues = Sorter.FindMissingNwc(folder, FolderSettings.Load(), out int count,
                        includeStandardExportFolders: true);
                    return (Issues: issues, Total: count);
                });
                if (closed)
                    return;

                folders.Remember(FolderHistory.ExportSource, folder);
                models.Clear();
                if (string.IsNullOrWhiteSpace(Destination.Text))
                    Destination.Text = folder;
                Add(result.Issues.Where(issue => !issue.EmptyNwc).Select(issue => issue.ModelPath));

                int empty = result.Issues.Length - models.Count;
                string summary = result.Total == 0 ? "В папке не найдено RVT."
                    : $"Проверено RVT: {result.Total}. Добавлено без NWC: {models.Count}.";
                if (empty != 0)
                    summary += $" Пустых NWC: {empty}.";
                ShowFeedback(summary);
            }
            catch (Exception ex)
            {
                if (!closed)
                    ShowFeedback(ex.Message, isError: true);
            }
            finally
            {
                analyzing = false;
                if (!closed)
                {
                    QueueActions.IsEnabled = true;
                    Models.IsEnabled = true;
                    SortingTab.IsEnabled = true;
                    UpdateCount();
                }
            }
        }

        private void Add(IEnumerable<string> paths)
        {
            var known = new HashSet<string>(models, StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths.Where(known.Add))
                models.Add(path);
            if (models.Count != 0 && string.IsNullOrWhiteSpace(Destination.Text))
                Destination.Text = LocalSourceFolder ?? "";
            Feedback.Text = "";
            UpdateCount();
        }

        private void RemoveFiles(object sender, RoutedEventArgs args)
        {
            foreach (string path in Models.SelectedItems.Cast<string>().ToArray())
                models.Remove(path);
            Feedback.Text = "";
            UpdateCount();
        }

        private void UpdateCount()
        {
            ModelCount.Text = "Моделей: " + models.Count;
            Start.IsEnabled = !analyzing && models.Count != 0;
        }

        private void PickDestination(object sender, RoutedEventArgs args) => TryAction(() =>
        {
            string selected = PickFolder(Destination.Text);
            if (selected != null)
            {
                Destination.Text = selected;
                folders.Remember(FolderHistory.ExportDestination, selected);
            }
        });

        private string PickFolder(string initialPath) =>
            WindowsFolderPicker.Pick(new WindowInteropHelper(this).Handle, initialPath);

        private void PickTemplate(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog { Filter = "Модель с шаблоном вида (*.rvt)|*.rvt" };
            if (dialog.ShowDialog(this) == true)
                TemplateSource.Text = dialog.FileName;
        }

        private void StartExport(object sender, RoutedEventArgs args) => TryAction(() =>
        {
            if (!exporterAvailable)
                throw new InvalidOperationException("Для экспорта установите Autodesk Navisworks NWC Export Utility для этой версии Revit.");
            string output = Destination.Text.Trim().Trim('"');
            if (!ModelSources.IsAbsoluteFilePath(output) || !Directory.Exists(output))
                throw new InvalidOperationException("Укажите существующую папку для NWC.");
            if (string.IsNullOrWhiteSpace(ViewName.Text))
                throw new InvalidOperationException("Укажите имя 3D-вида.");

            string templateName = UseTemplate.IsChecked == true ? TemplateName.Text.Trim() : null;
            string templateSource = "";
            if (templateName != null)
            {
                if (templateName.Length == 0)
                    throw new InvalidOperationException("Укажите имя шаблона 3D-вида.");
                templateSource = TemplateSource.Text.Trim().Trim('"');
                if (templateSource.Length != 0)
                {
                    if (ModelSources.IsServerPath(templateSource))
                        templateSource = ModelSources.NormalizeServerPath(templateSource);
                    else if (ModelSources.IsAbsoluteFilePath(templateSource))
                        templateSource = Path.GetFullPath(templateSource);
                    else
                        throw new InvalidOperationException("Для шаблона укажите полный путь к RVT.");
                    if (!ModelSources.IsModel(templateSource))
                        throw new InvalidOperationException("Источник шаблона должен быть файлом RVT.");
                }
            }

            var options = new ExportOptions
            {
                OutputFolder = Path.GetFullPath(output),
                ViewName = ViewName.Text.Trim(),
                TemplateName = templateName,
                TemplateSource = templateSource,
                ClosedWorksetTokens = ExportOptions.ParseWorksetTokens(WorksetTokens.Text),
                SharedCoordinates = SharedCoordinates.IsChecked == true,
                ExportRooms = ExportRooms.IsChecked == true,
                ExportLinks = ExportLinks.IsChecked == true,
                Fast = FastProfile.IsChecked == true,
                CheckGeometry = CheckGeometry.IsChecked == true,
                DiagnosticFallback = DiagnosticFallback.IsChecked == true,
                AllowRadialDimensionRemoval = AllowRadialDimensionRemoval.IsChecked == true,
                Overwrite = Overwrite.IsChecked == true
            };
            Jobs = ExportJob.Plan(models, options.OutputFolder);
            Options = options;
            folders.Remember(FolderHistory.ExportDestination, options.OutputFolder);
            Hide();
        });

        private void TryAction(Action action)
        {
            try
            {
                ShowFeedback("");
                action();
            }
            catch (Exception ex)
            {
                ShowFeedback(ex.Message, isError: true);
            }
        }

        private void ShowFeedback(string message, bool isError = false)
        {
            Feedback.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                isError ? "Export.Error" : "Export.Text");
            Feedback.Text = message;
        }
    }
}
