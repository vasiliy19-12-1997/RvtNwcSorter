using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevitNwcExportTool.Export;
using Forms = System.Windows.Forms;
using WindowsFormsHost = System.Windows.Forms.Integration.WindowsFormsHost;

namespace RevitNwcExportTool.Geometry.Tests
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 1 && args[0] == "--nwc-dialog-smoke")
                {
                    CheckNativeNwcDialog();
                    Console.WriteLine("Passed: the native Windows NWC geometry dialog was acknowledged.");
                    return 0;
                }

                CheckViewSelection();
                CheckPhysicalModelCategories();
                CheckModelSources();
                CheckReportParsing();
                CheckExportPathParsing();
                CheckWindow();
                CheckReportWindow(args.Length > 0 ? args[0] : null);
                CheckSorterHandoff();
                CheckExportPlan();
                CheckExportView();
                CheckExportOutput();
                CheckNwcDialogMatch();
                CheckExportTimingReport();
                CheckReportRetention();
                CheckTemporaryCopyCleanup();
                CheckExportWindow(args.Length > 1 ? args[1] : null);
                CheckMissingNwcExportQueue();
                CheckUnifiedWorkspace();
                CheckFolderHistory();
                Console.WriteLine("Passed: geometry, RVT path handoff, NWC planning, publication, report retention, cleanup, theme, missing-file analysis, unified workspace and folder history.");
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                return 1;
            }
        }

        private static void CheckUnifiedWorkspace()
        {
            string root = Path.GetTempPath();
            string path = Path.Combine(root, "Модель с 3D.rvt");
            var window = new ExportWindow(readClipboard: () => path, folders: new FolderHistory(settingsFolder: null))
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -16000,
                Top = -16000,
                ShowActivated = false
            };
            try
            {
                var tabs = (TabControl)window.FindName("ToolsTabs");
                var sorterHost = (WindowsFormsHost)window.FindName("SorterHost");
                var sorter = (SorterPanel)sorterHost.Child;
                var layout = sorter.Controls.OfType<Forms.TableLayoutPanel>().Single();
                var folder = layout.Controls.OfType<Forms.TextBox>().Single();
                var action = layout.Controls.OfType<Forms.FlowLayoutPanel>().Single().Controls
                    .OfType<Forms.Button>().Single(button => button.Text == "Проверка 3D…");
                var paste = (Button)window.FindName("PasteRvtPathsButton");
                var start = (Button)window.FindName("Start");
                var fallback = (CheckBox)window.FindName("DiagnosticFallback");
                var radialRecovery = (CheckBox)window.FindName("AllowRadialDimensionRemoval");
                Exception callbackError = null;
                ExportTheme.Apply(window, false);

                void OnShown(Action use)
                {
                    window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        try { use(); }
                        catch (Exception ex) { callbackError = ex; }
                        finally { if (window.IsVisible) window.Close(); }
                    }));
                }

                OnShown(() =>
                {
                    Require(tabs.Items.Count == 2, "Show export and sorting in one workspace.");
                    tabs.SelectedIndex = 1;
                    window.UpdateLayout();
                    Require(sorterHost.Handle != IntPtr.Zero && !sorter.IsDisposed,
                        "Mount the existing sorter in the sorting tab.");
                    Require(sorter.BackColor == System.Drawing.Color.FromArgb(24, 29, 40) &&
                        sorter.ForeColor == System.Drawing.Color.FromArgb(238, 242, 248),
                        "Keep the sortable panel readable when the export palette is light.");
                    folder.Text = root;
                    tabs.SelectedIndex = 0;
                    Require(fallback.IsChecked == false, "Require a user choice before exporting with diagnostic visibility.");
                    Require(radialRecovery.IsChecked == false, "Only allow radial dimension removal in the export copy when selected.");
                    fallback.IsChecked = true;
                    radialRecovery.IsChecked = true;
                    Click(paste);
                    Click(start);
                });
                bool exportRequested = window.ShowUntilExport();
                if (callbackError != null)
                    throw callbackError;
                Require(exportRequested && !window.IsClosed && window.Jobs.Single().Source == path &&
                    window.Options.DiagnosticFallback && window.Options.AllowRadialDimensionRemoval,
                    "Keep the queue and pass the two explicitly selected recovery options.");

                OnShown(() =>
                {
                    tabs.SelectedIndex = 1;
                    window.UpdateLayout();
                    Require(sorterHost.Child == sorter && folder.Text == root && !sorter.IsDisposed,
                        "Keep sorting state when reopening the workspace after export.");
                    action.PerformClick();
                });
                bool reopenedForExport = window.ShowUntilExport();
                if (callbackError != null)
                    throw callbackError;
                Require(!reopenedForExport && window.IsClosed && window.GeometryRequest.HasValue &&
                    window.GeometryRequest.Value.Source == root.TrimEnd().Trim('"'),
                    "Close the shared window and pass the same folder to the modeless geometry check.");
            }
            finally
            {
                if (!window.IsClosed)
                    window.Close();
            }
        }

        private static void CheckFolderHistory()
        {
            string root = Path.Combine(Path.GetTempPath(), "NwcFolderHistory-" + Guid.NewGuid().ToString("N"));
            string sorterRoot = Directory.CreateDirectory(Path.Combine(root, "sort")).FullName;
            string source = Directory.CreateDirectory(Path.Combine(root, "sources")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            string model = Path.Combine(sorterRoot, "Project_AR_Test.rvt");
            string settingsFolder = Directory.CreateDirectory(Path.Combine(root, "settings")).FullName;
            try
            {
                File.WriteAllText(model, "Test model");
                var previous = new FolderHistory(settingsFolder);
                previous.Remember(FolderHistory.SorterRoot, sorterRoot);
                previous.Remember(FolderHistory.ExportSource, source);
                previous.Remember(FolderHistory.ExportDestination, destination);
                previous.Remember(FolderHistory.SorterRoot, Path.Combine(root, "unavailable"));

                var restored = new FolderHistory(settingsFolder);
                Require(restored.Get(FolderHistory.ExportSource) == source, "Restore the last RVT source independently.");
                var window = new ExportWindow(exporterAvailable: false, folders: restored)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -16000,
                    Top = -16000,
                    ShowActivated = false
                };
                try
                {
                    var output = (TextBox)window.FindName("Destination");
                    var host = (WindowsFormsHost)window.FindName("SorterHost");
                    var controls = host.Child.Controls.OfType<Forms.TableLayoutPanel>().Single().Controls;
                    var folder = controls.OfType<Forms.TextBox>().Single();
                    var grid = controls.OfType<Forms.DataGridView>().Single();
                    Require(output.Text == destination && folder.Text == sorterRoot,
                        "Prefill the saved export destination and sorter root in a fresh window.");
                    window.Show();
                    ((TabControl)window.FindName("ToolsTabs")).SelectedIndex = 1;
                    WaitFor(() => grid.Rows.Count == 1);
                    Require((string)grid.Rows[0].Cells[1].Value == Path.GetFileName(model) && File.Exists(model),
                        "Preview the restored sorting folder when opening the tab.");
                    folder.Text = source;
                    output.Text = sorterRoot;
                }
                finally
                {
                    window.Close();
                }

                var afterClose = new FolderHistory(settingsFolder);
                Require(afterClose.Get(FolderHistory.SorterRoot) == source &&
                    afterClose.Get(FolderHistory.ExportDestination) == sorterRoot &&
                    afterClose.Get(FolderHistory.ExportSource) == source,
                    "Persist manually edited folder fields on close without changing the last RVT source.");
            }
            finally
            {
                foreach (string file in Directory.EnumerateFiles(settingsFolder))
                    File.Delete(file);
                Directory.Delete(settingsFolder);
                File.Delete(model);
                Directory.Delete(sorterRoot);
                Directory.Delete(source);
                Directory.Delete(destination);
                Directory.Delete(root);
            }
        }

        private static void CheckNwcDialogMatch()
        {
            const string russian = "Не найдена подходящая геометрия. Пожалуйста, проверьте настройки экспорта.";
            const string english = "No suitable geometry found. Please check what part you want to export.";
            Require(NwcGeometryDialog.IsTarget("Модуль экспорта Navisworks NWC", russian) &&
                NwcGeometryDialog.IsTarget("Navisworks NWC Exporter", english),
                "Recognize the Navisworks empty-geometry dialog in Russian and English.");
            Require(!NwcGeometryDialog.IsTarget("Autodesk Revit", russian) &&
                !NwcGeometryDialog.IsTarget("Navisworks NWC Exporter", "Replace the existing file?"),
                "Do not acknowledge unrelated titles or prompts.");
        }

        private static void CheckNativeNwcDialog()
        {
            using (var dialog = new NwcGeometryDialog())
            {
                int clicked = MessageBoxW(IntPtr.Zero, "Не найдена подходящая геометрия. Проверьте настройки экспорта.",
                    "Модуль экспорта Navisworks NWC", 0x40);
                Require(clicked == 1 && dialog.Dismissed, "Automatically acknowledge the simulated NWC message box.");
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);

        private static void CheckExportPlan()
        {
            string root = Path.GetTempPath();
            string[] models =
            {
                Path.Combine(root, "first", "Корпус.rvt"),
                Path.Combine(root, "second", "корпус.RVT"),
                Path.Combine(root, "third", "Корпус (2).rvt"),
                Path.Combine(root, "FIRST", "КОРПУС.RVT")
            };
            ExportJob[] jobs = ExportJob.Plan(models, root);
            Require(jobs.Select(job => Path.GetFileName(job.Destination)).SequenceEqual(
                new[] { "Корпус.nwc", "корпус (3).nwc", "Корпус (2).nwc" }),
                "Reserve RVT stems and avoid duplicate output names and inputs on Windows.");
            var options = new ExportOptions { ClosedWorksetTokens = ExportOptions.ParseWorksetTokens(" Связ , ; ОБЪЕМ\r\nСВЯЗ") };
            Require(options.ClosedWorksetTokens.Length == 2 && options.CloseWorkset("01_сВяЗи") &&
                options.CloseWorkset("Объем") && !options.CloseWorkset("АР"), "Apply distinct workset fragments without case.");
        }

        private static void CheckExportView()
        {
            string[] views = { "Navisworks - A", "navisworks", "Navisworks - Б" };
            Require(ExportOptions.FindView(views, view => view, "Navisworks") == "navisworks",
                "Prefer an exact NWC view even when other candidates contain the name.");
            Require(ExportOptions.FindView(new[] { "Navisworks - А" }, view => view, "Navisworks") == "Navisworks - А",
                "Use an unambiguous partial name.");
            Require(ExportOptions.FindView(new[] { "{3D}" }, view => view, "Navisworks") == null &&
                ExportOptions.FindView(Array.Empty<string>(), view => view, "Navisworks") == null,
                "Create a fresh export view when there is no matching 3D view.");
            Require(ExportOptions.AvailableViewName("Обмен NWC", new[] { "{3D}" }) == "Обмен NWC",
                "Create the view with the configured name if it is free.");
            Require(ExportOptions.AvailableViewName("Navisworks", new[] { "navisworks", "Navisworks (NWC)" }) ==
                "Navisworks (NWC 2)", "Avoid a conflict with an existing view or template name.");
            try
            {
                ExportOptions.FindView(new[] { views[0], views[2] }, view => view, "Navisworks");
                throw new Exception("Ambiguous views must be reported.");
            }
            catch (InvalidOperationException ex)
            {
                Require(ex.Message.Contains(views[0]) && ex.Message.Contains(views[2]),
                    "Show all candidate view names when a partial match is ambiguous.");
            }
        }

        private static void CheckExportOutput()
        {
            string folder = Path.Combine(Path.GetTempPath(), "RevitNwcExportTool.Output-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string destination = Path.Combine(folder, "Корпус.nwc.nwc");
            void SaveCandidate(string staging, string name, string content)
            {
                File.WriteAllText(Path.Combine(staging, name), content, new UTF8Encoding(false));
                string backup = Directory.CreateDirectory(Path.Combine(staging, "Model_backup")).FullName;
                File.WriteAllText(Path.Combine(backup, "history.dat"), "generated during export");
            }
            Action<string> unexpectedLog = message => throw new Exception(message);

            try
            {
                Require(OutputFile.Write(destination, false, (staging, name) => SaveCandidate(staging, name, "first"),
                    unexpectedLog), "Publish a successfully exported file.");

                try
                {
                    OutputFile.Write(destination, true, (staging, name) => SaveCandidate(staging, name, ""), unexpectedLog);
                    throw new Exception("An empty export must fail.");
                }
                catch (IOException)
                {
                    Require(File.ReadAllText(destination) == "first", "Keep a prior NWC when the new export is empty.");
                }

                Require(!OutputFile.Write(destination, false, (staging, name) => SaveCandidate(staging, name, "new"),
                    unexpectedLog) && File.ReadAllText(destination) == "first",
                    "Retain a destination created before publication when overwrite is off.");
                Require(OutputFile.Write(destination, true, (staging, name) => SaveCandidate(staging, name, "new"),
                    unexpectedLog) && File.ReadAllText(destination) == "new", "Replace only with a nonempty export.");
                Require(!Directory.EnumerateDirectories(folder).Any(), "Clean staging directories.");
            }
            finally
            {
                File.Delete(destination);
                Directory.Delete(folder);
            }
        }

        private static void CheckTemporaryCopyCleanup()
        {
            string originalDirectory = Path.Combine(Path.GetTempPath(), "RvtExportOriginal-" + Guid.NewGuid().ToString("N"));
            string originalBackup = Path.Combine(originalDirectory, "Модель_backup");
            string originalFile = Path.Combine(originalDirectory, "Модель.rvt");
            string originalHistory = Path.Combine(originalBackup, "history.dat");
            Directory.CreateDirectory(originalBackup);
            TemporaryExportFolder folder = null;
            try
            {
                File.WriteAllText(originalFile, "original RVT bytes");
                File.WriteAllText(originalHistory, "pre-existing backup");
                folder = TemporaryExportFolder.ForModel();
                string copy = Path.Combine(folder.DirectoryPath, Path.GetFileName(originalFile));
                File.Copy(originalFile, copy);
                string newBackup = Directory.CreateDirectory(Path.Combine(folder.DirectoryPath, "Модель_backup", "nested")).FullName;
                string newHistory = Path.Combine(newBackup, "history.dat");
                File.WriteAllText(newHistory, "generated backup");
                File.SetAttributes(newHistory, FileAttributes.ReadOnly);
                File.WriteAllText(copy, "private changes");

                Require(folder.Cleanup("Revit still holds the model") != null && File.Exists(copy) && File.Exists(newHistory),
                    "Keep the workspace until Revit confirms the model is closed.");
                Require(folder.Cleanup() == null && !Directory.Exists(folder.DirectoryPath),
                    "Remove the work copy and nested read-only backup artifacts after closure.");
                Require(File.ReadAllText(originalFile) == "original RVT bytes" &&
                    File.ReadAllText(originalHistory) == "pre-existing backup",
                    "Preserve the original RVT and its existing backup.");

                string relative = @"..\NWC-KR\linked model.rvt";
                string expected = Path.GetFullPath(Path.Combine(originalDirectory, relative));
                Require(ModelPreparation.ResolveRelativeLink(originalFile, relative) == expected,
                    "Keep relative RVT/CAD paths anchored to the original location after copying.");
                Require(ModelPreparation.ResolveRelativeLink(originalFile, @"..\bad|name.dwg") == null &&
                    ModelPreparation.ResolveRelativeLink(originalFile, "unknown://project/model.rvt") == null &&
                    ModelPreparation.ResolveRelativeLink(originalFile, @"D:relative.rvt") == null,
                    "Ignore malformed, unsupported and drive-relative references instead of failing the whole RVT.");
                Require(ModelPreparation.ResolveRelativeLink(originalFile, "RSN://revit-201/links/model.rvt") ==
                    "rsn://revit-201/links/model.rvt", "Keep Revit Server references out of Windows path resolution.");
                Require(ModelPreparation.ResolveRelativeLink(originalFile, @"\\?\UNC\server\share\m.dwg") ==
                    @"\\server\share\m.dwg" &&
                    ModelPreparation.ResolveRelativeLink(null, "file:///C:/Project/Model%20A.rvt") ==
                    @"C:\Project\Model A.rvt", "Accept Windows UNC and file URI paths without using the host directory.");
            }
            finally
            {
                if (folder != null && Directory.Exists(folder.DirectoryPath))
                    folder.Cleanup();
                File.Delete(originalHistory);
                File.Delete(originalFile);
                Directory.Delete(originalBackup);
                Directory.Delete(originalDirectory);
            }
        }

        private static void CheckExportTimingReport()
        {
            string folder = Path.Combine(Path.GetTempPath(), "RvtNwcTiming-" + Guid.NewGuid().ToString("N"));
            string log = Path.Combine(folder, "Batch.log");
            string[] names = { "АР", "ОВ", "КР", "ВК", "СС", "ЭОМ", "Ошибка", "Остановлено" };
            ExportJob[] jobs = ExportJob.Plan(names.Select(name => Path.Combine(folder, name + ".rvt")), folder);
            ExportRow Row(int index, int total, int export, bool fallback = false) =>
                new ExportRow(jobs[index], ExportStatus.Exported, "", TimeSpan.FromSeconds(total),
                    TimeSpan.FromSeconds(export), usedDiagnosticView: fallback);

            var rows = new[]
            {
                Row(0, 130, 9, fallback: true), Row(1, 25, 20), Row(2, 20, 15), Row(3, 18, 8), Row(4, 10, 7), Row(5, 6, 5),
                new ExportRow(jobs[6], ExportStatus.Error, "Exception text", TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(30)),
                new ExportRow(jobs[7], ExportStatus.Cancelled, null)
            };
            Directory.CreateDirectory(folder);
            string reportPath = Path.Combine(folder, "Batch_report.txt");
            try
            {
                Require(ExportTimingReport.Save(log, rows, TimeSpan.FromHours(25), "Пакет остановлен.") == reportPath,
                    "Save a separate text report next to the journal.");
                string text = File.ReadAllText(reportPath, Encoding.UTF8);
                var lines = File.ReadAllLines(reportPath, Encoding.UTF8);
                int ranking = Array.IndexOf(lines, "Самые долгие выгрузки NWC");
                Require(ranking >= 0 && lines.Skip(ranking + 1).TakeWhile(line => line.Length != 0)
                    .Select(line => line.Substring(line.LastIndexOf(' ') + 1))
                    .SequenceEqual(new[] { "ОВ.rvt", "КР.rvt", "АР.rvt", "ВК.rvt", "СС.rvt" }),
                    "Rank up to five successful exports by NWC stage, regardless of total duration.");
                Require(text.Contains("25:00:00.000") && text.Contains("00:02:10.000") &&
                    text.Contains("00:00:09.000") && text.Contains("Пакет остановлен.") &&
                    lines.SkipWhile(line => !line.Contains("| Модель")).Skip(1).Count() == jobs.Length &&
                    !text.Contains("Exception text"),
                    "Include each model, both timings and the stop reason without verbose diagnostic text.");
                Require(text.Contains("АР.rvt [резервный 3D без шаблона]") &&
                    lines.Count(line => line.Contains("[резервный 3D без шаблона]")) == 1,
                    "Flag only models exported with diagnostic visibility in the saved report.");
                Require(rows[7].NwcDuration == "—" && rows[7].Duration == "—",
                    "Display unmeasured stages without inventing a duration.");
                try
                {
                    ExportTimingReport.Save(log, Array.Empty<ExportRow>(), TimeSpan.Zero, null);
                    throw new Exception("A report with the same name must be preserved.");
                }
                catch (IOException)
                {
                    Require(File.ReadAllText(reportPath, Encoding.UTF8) == text && !Directory.EnumerateDirectories(folder).Any(),
                        "A failed publication keeps the previous report and removes its staging folder.");
                }
            }
            finally
            {
                File.Delete(reportPath);
                Directory.Delete(folder);
            }
        }

        private static void CheckReportRetention()
        {
            string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "NwcReportRetention-" + Guid.NewGuid().ToString("N"))).FullName;
            DateTime completed = new DateTime(2026, 12, 9, 16, 51, 0, DateTimeKind.Utc);

            (string Report, string Log) CreatePair(string stem, DateTime written, string header = ExportTimingReport.Header)
            {
                string report = Path.Combine(folder, stem + "_report.txt");
                string log = Path.Combine(folder, stem + ".log");
                File.WriteAllText(report, header + Environment.NewLine);
                File.SetLastWriteTimeUtc(report, written);
                File.WriteAllText(log, "Test journal");
                return (report, log);
            }

            try
            {
                var previous = CreatePair("BIM_ExportNWC_20261209_164405_d111ab5b", completed.AddMinutes(-7));
                var current = CreatePair("BIM_ExportNWC_20261209_165055_e08525e7", completed);
                var newer = CreatePair("BIM_ExportNWC_20261209_165200_01234567", completed.AddMinutes(1));
                var locked = CreatePair("BIM_ExportNWC_20261209_161140_9965abcd", completed.AddMinutes(-40));
                var unrelated = CreatePair("BIM_ExportNWC_20261209_162233_76543210", completed.AddMinutes(-30), "Notes");
                string activeLog = Path.Combine(folder, "BIM_ExportNWC_20261209_165219_89abcdef.log");
                File.WriteAllText(activeLog, "Report has not been published yet");

                using (File.Open(locked.Log, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Require(ExportReportRetention.RemoveOlder(current.Report) != null && File.Exists(locked.Report),
                        "Report a locked journal and keep its corresponding report for another cleanup.");
                    Require(!File.Exists(previous.Report) && !File.Exists(previous.Log),
                        "Delete the older completed report and its journal even if another pair is locked.");
                }

                Require(ExportReportRetention.RemoveOlder(current.Report) == null &&
                    !File.Exists(locked.Report) && !File.Exists(locked.Log), "Retry a pair once the journal is released.");
                Require(File.Exists(current.Report) && File.Exists(current.Log) &&
                    File.Exists(newer.Report) && File.Exists(newer.Log) &&
                    File.Exists(unrelated.Report) && File.Exists(unrelated.Log) && File.Exists(activeLog),
                    "Preserve the current run, more recent runs, unrelated text files and active journals.");
            }
            finally
            {
                foreach (string file in Directory.EnumerateFiles(folder))
                    File.Delete(file);
                Directory.Delete(folder);
            }
        }

        private static void CheckExportWindow(string previewPath)
        {
            var window = new ExportWindow(folders: new FolderHistory(settingsFolder: null));
            Require(((TextBox)window.FindName("ViewName")).Text == ExportOptions.DefaultView &&
                ((TextBox)window.FindName("TemplateSource")).Text == ExportOptions.DefaultTemplateSource &&
                ((CheckBox)window.FindName("SharedCoordinates")).IsChecked == true &&
                ((CheckBox)window.FindName("Overwrite")).IsChecked == false &&
                !((Button)window.FindName("Start")).IsEnabled, "Initialize the export dialog with the expected options.");
            var input = (TextBox)window.FindName("Destination");
            ExportTheme.Apply(window, false);
            Require(((SolidColorBrush)window.Background).Color == Color.FromRgb(242, 245, 249),
                "The setup window supports the light palette.");
            ExportTheme.Apply(window, true);
            Require(((SolidColorBrush)window.Background).Color == Color.FromRgb(23, 28, 36) &&
                ((SolidColorBrush)input.Background).Color == Color.FromRgb(33, 41, 54),
                "The dark palette updates the window and its input controls.");
            if (!string.IsNullOrEmpty(previewPath))
                RenderPreview((FrameworkElement)window.Content, previewPath);
            window.Close();
        }

        private static void CheckMissingNwcExportQueue()
        {
            string root = Path.Combine(Path.GetTempPath(), "RevitNwcExportTool.Queue-" + Guid.NewGuid().ToString("N"));
            string rvtFolder = Path.Combine(root, "RVT-AR");
            string nwcFolder = Path.Combine(root, "NWC-AR");
            string missing = Path.Combine(rvtFolder, "Проект без выгрузки.rvt");
            string paired = Path.Combine(root, "Проект с выгрузкой.rvt");
            string existingNwc = Path.Combine(nwcFolder, "ПРОЕКТ С ВЫГРУЗКОЙ.NWC");
            string empty = Path.Combine(rvtFolder, "Пустая выгрузка.rvt");
            string emptyNwc = Path.Combine(root, "Пустая выгрузка.nwc");
            string backup = Path.Combine(root, "Проект без выгрузки.0001.rvt");
            string newNwc = Path.ChangeExtension(missing, ".nwc");
            string[] fixture = { missing, paired, existingNwc, empty, emptyNwc, backup, newNwc };
            var window = new ExportWindow(exporterAvailable: false, folders: new FolderHistory(settingsFolder: null));
            SynchronizationContext previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());

            try
            {
                Directory.CreateDirectory(rvtFolder);
                Directory.CreateDirectory(nwcFolder);
                foreach (string file in fixture.Take(fixture.Length - 1))
                    File.WriteAllText(file, file == existingNwc ? "NWC" : "");

                var list = (ListBox)window.FindName("Models");
                var destination = (TextBox)window.FindName("Destination");
                var start = (Button)window.FindName("Start");
                var feedback = (TextBlock)window.FindName("Feedback");
                ((IList<string>)list.ItemsSource).Add(paired);
                destination.Text = nwcFolder;
                Scan(root);
                Require(list.Items.Cast<string>().SequenceEqual(new[] { missing }) && start.IsEnabled,
                    "Queue only RVTs with no NWC across the root and discipline folders.");
                Require(destination.Text == nwcFolder && feedback.Text.Contains("Проверено RVT: 3") &&
                    feedback.Text.Contains("Пустых NWC: 1"), "Preserve the output path and report empty caches separately.");

                Scan(Path.Combine(root, "Missing folder"));
                Require(list.Items.Cast<string>().SequenceEqual(new[] { missing }),
                    "Preserve the queue when a scan cannot read the folder.");

                File.WriteAllText(newNwc, "NWC");
                destination.Clear();
                Scan(root);
                Require(list.Items.Count == 0 && !start.IsEnabled && destination.Text == root,
                    "Refresh the queue after an export and default a blank output folder to the scanned root.");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                window.Close();
                foreach (string file in fixture)
                    File.Delete(file);
                foreach (string folder in new[] { rvtFolder, nwcFolder, root })
                    if (Directory.Exists(folder))
                        Directory.Delete(folder);
            }

            void Scan(string folder)
            {
                var task = window.AnalyzeMissingAsync(folder);
                WaitFor(() => task.IsCompleted);
                task.GetAwaiter().GetResult();
            }
        }

        private static void CheckViewSelection()
        {
            var basic = new SampleView("{3D}");
            var localized = new SampleView("{3Д}");
            var custom = new SampleView("Navisworks");
            var perspective = new SampleView("Perspective", perspective: true);
            var personal = new SampleView("{3D - User}");
            var anotherPersonal = new SampleView("{3Д - Другой}");

            Require(Find(new[] { custom, basic }, "") == basic, "Use the default view first.");
            Require(Find(new[] { custom, localized }, null) == localized, "Find the localized default view.");
            Require(Find(new[] { basic, custom }, " NAVISWORKS ") == custom, "Use the exact configured view.");
            Require(Find(new[] { basic, custom }, "Navis") == basic, "Fall back when the requested view is missing.");
            Require(Find(new[] { custom, perspective }, null) == custom, "Use the only orthographic view.");
            Require(Find(new[] { custom, new SampleView("Other") }, "") == custom, "Use any available orthographic view.");
            Require(Find(new[] { perspective }, "") == null, "Use the new view's default orientation if only perspectives exist.");
            Require(Find(new[] { perspective, custom }, "Perspective") == custom,
                "Fall back to an orthographic source for a perspective request.");
            Require(Find(Array.Empty<SampleView>(), "") == null, "Allow creating a temporary view without an existing view.");
            Require(Find(new[] { custom, personal }, "") == personal, "Use the only saved personal default.");
            Require(Find(new[] { basic, personal }, "", "User") == basic, "Prefer the common default.");
            Require(Find(new[] { personal, anotherPersonal }, null, "другой") == anotherPersonal,
                "Prefer the current user's default among personal views.");
            Require(Find(new[] { personal, anotherPersonal }, null) == personal,
                "Allow a fallback with multiple personal views.");
        }

        private static SampleView Find(SampleView[] views, string requested, string currentUser = null) =>
            ViewChoice.Find(views, view => view.Name, view => view.Perspective, requested, currentUser);

        private static void CheckPhysicalModelCategories()
        {
            Require(!ModelMeshRules.IsPhysicalCategory((long)Autodesk.Revit.DB.BuiltInCategory.OST_VolumeOfInterest, true),
                "Scope boxes cannot establish that a model has 3D geometry.");
            Require(!ModelMeshRules.IsPhysicalCategory((long)Autodesk.Revit.DB.BuiltInCategory.OST_Grids, true),
                "Grids cannot establish that a model has 3D geometry.");
            Require(!ModelMeshRules.IsPhysicalCategory((long)Autodesk.Revit.DB.BuiltInCategory.OST_Levels, true),
                "Levels cannot establish that a model has 3D geometry.");
            Require(!ModelMeshRules.IsPhysicalCategory((long)Autodesk.Revit.DB.BuiltInCategory.OST_RvtLinks, true),
                "A link container cannot count as host model geometry.");
            Require(!ModelMeshRules.IsPhysicalCategory((long)Autodesk.Revit.DB.BuiltInCategory.OST_TextNotes, false),
                "Annotation categories cannot establish that a model has 3D geometry.");
            Require(ModelMeshRules.IsPhysicalCategory((long)Autodesk.Revit.DB.BuiltInCategory.OST_DuctCurves, true) &&
                ModelMeshRules.IsPhysicalCategory((long)Autodesk.Revit.DB.BuiltInCategory.OST_Walls, true),
                "Ducts and walls remain eligible sources of 3D surfaces.");
        }

        private static void CheckModelSources()
        {
            string root = ModelSources.NormalizeServerPath(" RSN://revit-test/ ");
            Require(root == "rsn://revit-test", "Normalize the server and root folder.");
            string nested = ModelSources.NormalizeServerPath(@"rsn://revit-test\Проект A\РД");
            Require(nested == "rsn://revit-test/Проект A/РД", "Normalize Server path separators.");
            Uri url = ModelSources.ServerContentsAddress(nested, "2024");
            Require(Uri.UnescapeDataString(url.AbsolutePath) ==
                "/RevitServerAdminRESTService2024/AdminRESTService.svc/Проект A|РД/contents",
                "Encode nested folder names for Revit Server.");
            Require(Uri.UnescapeDataString(ModelSources.ServerContentsAddress(root, "2022").AbsolutePath)
                .EndsWith("/|/contents", StringComparison.Ordinal), "Use the Revit Server root marker.");

            const string json = "{\"Folders\":[{\"Name\":\"АР\"}],\"Models\":[" +
                "{\"Name\":\"Проект.rvt\"},{\"Name\":\"notes.txt\"},{\"Name\":\"nested/bad.rvt\"}]}";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                string path = ModelSources.ReadServerModels(stream, root).Single();
                Require(path == root + "/Проект.rvt" && ModelSources.ModelName(path) == "Проект.rvt",
                    "Only include direct RVT models from a Revit Server payload.");
            }

            string folder = Path.Combine(Path.GetTempPath(), "RevitNwcExportTool.Geometry-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string[] names = { "Model.rvt", "Model.0001.rvt", "Other.rvtx" };
            try
            {
                foreach (string name in names)
                    File.WriteAllText(Path.Combine(folder, name), "");

                Require(Path.GetFileName(ModelSources.ReadLocalFolder(folder).Single()) == "Model.rvt",
                    "Ignore numbered backup files and other extensions.");
            }
            finally
            {
                foreach (string name in names)
                    File.Delete(Path.Combine(folder, name));
                Directory.Delete(folder);
            }
        }

        private static void CheckReportParsing()
        {
            string report = "\uFEFFОтчёт NWC\r\n" +
                "Проект_ОВ_К01.rvt  —  NWC отсутствует\r\n" +
                "проект_ов_к01.RVT - NWC отсутствует\n" +
                "\"Проект КР.rvt\"\tNWC отсутствует\n" +
                @"D:\Другая папка\Модель ВИС.rvt" + " - NWC отсутствует\n" +
                "rsn://revit-test/Архив/Модель АР.rvt; NWC отсутствует\n" +
                "Модель.rvt-V2.rvt NWC отсутствует\n" +
                "backup.rvt.tmp - NWC отсутствует\n";

            string[] names = ModelReport.ReadNames(report);
            Require(names.SequenceEqual(new[]
            {
                "Проект_ОВ_К01.rvt", "Проект КР.rvt", "Модель ВИС.rvt", "Модель АР.rvt", "Модель.rvt-V2.rvt"
            }),
                "Read RVT filenames, including quoted names and paths, and deduplicate the report.");

            string[] matches = ModelReport.MatchPaths(names, new[]
            {
                "rsn://revit-test/Модели/ПРОЕКТ_ОВ_К01.RVT",
                "rsn://revit-test/Модели/ПРОЕКТ_ОВ_К01.RVT",
                "rsn://revit-test/Модели/Модель АР.rvt",
                "rsn://revit-test/Модели/Модель АР_новая.rvt",
                "rsn://revit-test/Модели/Модель ВИС.rvt",
                "rsn://revit-test/Модели/модель вис.rvt"
            }, out string[] unmatched);
            Require(matches.SequenceEqual(new[]
            {
                "rsn://revit-test/Модели/ПРОЕКТ_ОВ_К01.RVT",
                "rsn://revit-test/Модели/Модель АР.rvt"
            }), "Resolve exact unique model names in report order.");
            Require(unmatched.SequenceEqual(new[] { "Проект КР.rvt", "Модель ВИС.rvt", "Модель.rvt-V2.rvt" }),
                "Report missing and ambiguous names without checking an arbitrary file.");
        }

        private static void CheckWindow()
        {
            var handler = new TestBatch();
            string copiedReport = null;
            var window = new CheckWindow(handler, "2024", "Fixture", text => copiedReport = text);
            try
            {
                var input = (TextBox)window.FindName("SourcePath");
                var add = (Button)window.FindName("AddSourceButton");
                var search = (TextBox)window.FindName("SearchBox");
                var viewName = (TextBox)window.FindName("ViewName");
                var run = (Button)window.FindName("RunButton");
                var stop = (Button)window.FindName("StopButton");
                var copy = (Button)window.FindName("CopyGeometryReportButton");
                var copyPaths = (Button)window.FindName("CopyExportPathsButton");
                var grid = (DataGrid)window.FindName("Models");
                Require(!run.IsEnabled && grid.Items.Count == 0, "Disable checks until a model is marked.");
                Require(!copy.IsEnabled && !copyPaths.IsEnabled, "Disable report and path copying before a check.");

                AddModel(input, add, @"D:\Координация\АР_Корпус-1.rvt");
                AddModel(input, add, @"d:\координация\ар_корпус-1.RVT");
                AddModel(input, add, @"D:\Координация\КР_Корпус-1.rvt");
                AddModel(input, add, "rsn://revit-test/Корпус-2/ВИС_Корпус-2.rvt");
                AddModel(input, add, "rsn://revit-test/Корпус-2/АР_Корпус-2.rvt");
                Require(run.IsEnabled && grid.Items.Count == 4, "Add RVT paths and merge duplicates.");

                search.Text = "КР_";
                Require(grid.Items.Count == 1, "Filter the list by the model name.");
                search.Clear();
                Click((Button)window.FindName("ToggleMarks"));
                Require(!run.IsEnabled, "Clear model marks.");
                Click((Button)window.FindName("ToggleMarks"));
                Require(run.IsEnabled, "Mark all models again.");

                viewName.Text = " Навис ";
                Click(run);
                Require(!run.IsEnabled && stop.IsEnabled && stop.Visibility == Visibility.Visible &&
                    handler.ViewName == "Навис" && handler.Rows.Length == 4, "Pass the marked rows and name to the check.");
                Click(stop);
                Require(handler.StopRequested && !stop.IsEnabled, "Request a stop from the window.");
                handler.Complete("Проверка остановлена.");
                Require(run.IsEnabled && stop.Visibility == Visibility.Collapsed, "Restore the controls after the run.");
                Require(!copy.IsEnabled, "Disable report copying when no positive results were recorded.");
                viewName.Clear();

                Click(run);
                CheckRow[] rows = grid.Items.Cast<CheckRow>().ToArray();
                rows[0].SetResult(new CheckResult(CheckStatus.HostGeometry, "{3D}",
                    "На виде найдены 3D-поверхности основной модели."), TimeSpan.FromSeconds(3.2));
                rows[1].SetResult(new CheckResult(CheckStatus.Empty, "{3Д}", "Revit не передал 3D-поверхности."),
                    TimeSpan.FromSeconds(2.8));
                rows[2].SetResult(new CheckResult(CheckStatus.LinkedGeometry, "{3D}", "3D только в связях."),
                    TimeSpan.FromSeconds(5.1));
                rows[3].SetResult(new CheckResult(CheckStatus.ViewUnavailable, null, "Базовый 3D-вид не найден."),
                    TimeSpan.FromSeconds(1.6));
                handler.Complete("Проверка завершена.");
                search.Text = "КР_";
                Require(copy.IsEnabled && grid.Items.Count == 1, "Keep the report available when results are filtered.");
                Click(copy);
                Require(copiedReport == string.Join(Environment.NewLine,
                    "АР_Корпус-1.rvt — Есть 3D", "ВИС_Корпус-2.rvt — 3D только в связях", "",
                    ModelReport.ExportPathsHeader, rows[0].Path),
                    "Copy the positive results and append only full paths with host geometry.");

                var export = new ExportWindow(exporterAvailable: false, readClipboard: () => copiedReport,
                    folders: new FolderHistory(settingsFolder: null));
                try
                {
                    var paste = (Button)export.FindName("PasteRvtPathsButton");
                    var exportList = (ListBox)export.FindName("Models");
                    Click(paste);
                    Require(exportList.Items.Cast<string>().SequenceEqual(new[] { rows[0].Path }),
                        "Paste a complete 3D report from the clipboard into the export queue.");
                    Require(copyPaths.IsEnabled, "Copy paths independently of the current list filter.");
                    Click(copyPaths);
                    Require(copiedReport == rows[0].Path, "Copy exact paths alone, without linked-only results.");
                    Click(paste);
                    Require(exportList.Items.Count == 1, "Do not duplicate a pasted path already queued for export.");
                }
                finally
                {
                    export.Close();
                }
                search.Clear();
                Click(run);
                Require(!copy.IsEnabled && !copyPaths.IsEnabled,
                    "Disable the previous report and paths while another check is running.");
                rows[0].SetResult(new CheckResult(CheckStatus.Empty, "{3D}", ""), TimeSpan.Zero);
                rows[2].SetResult(new CheckResult(CheckStatus.Error, null, ""), TimeSpan.Zero);
                handler.Complete("Проверка завершена.");
                Require(!copy.IsEnabled && !copyPaths.IsEnabled, "Do not keep stale positive results after an empty check.");
                grid.SelectedItem = rows[0];
                Click((Button)window.FindName("RemoveButton"));
                Require(!run.IsEnabled && grid.Items.Count == 0, "Remove marked rows from the queue.");
            }
            finally
            {
                window.Close();
            }
        }

        private static void CheckExportPathParsing()
        {
            string output = Path.GetTempPath();
            string local = Path.Combine(output, "Папка 1", "Модель с пробелами.rvt");
            const string unc = @"\\bim-network\Данные\Папка 2\Модель с пробелами.rvt";
            const string server = "rsn://revit-test/Проект/Модель с пробелами.rvt";
            string report = string.Join("\n", "Связь.rvt — 3D только в связях", "", ModelReport.ExportPathsHeader,
                "\"" + local + "\"", unc, "RSN://revit-test/Проект/Модель с пробелами.rvt",
                local.ToUpperInvariant(), "модель.rvt", "rsn://host.rvt");
            string[] paths = ModelReport.ReadExportPaths(report, out int invalidLines);
            Require(invalidLines == 2 && paths.SequenceEqual(new[] { local, unc, server }),
                "Keep correctly quoted, UNC and RSN paths, deduplicate case variants and ignore invalid lines.");
            ExportJob[] jobs = ExportJob.Plan(paths, output);
            Require(jobs.Select(job => job.Source).SequenceEqual(paths) &&
                jobs.Select(job => Path.GetFileName(job.Destination)).SequenceEqual(new[]
                {
                    "Модель с пробелами.nwc", "Модель с пробелами (2).nwc", "Модель с пробелами (3).nwc"
                }), "Queue equal file names at different locations with distinct NWC destinations.");
        }

        private static void CheckReportWindow(string previewPath)
        {
            string folder = Path.Combine(Path.GetTempPath(), "RevitNwcExportTool.Geometry-Report-" + Guid.NewGuid().ToString("N"));
            string ventilation = Path.Combine(folder, "Проект_ОВ_К01.rvt");
            string architecture = Path.Combine(folder, "Проект_АР_К01.rvt");
            string unlisted = Path.Combine(folder, "Проект_АР_К02.rvt");
            var handler = new TestBatch();
            var window = new CheckWindow(handler, "2024", "Fixture");
            SynchronizationContext previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                Directory.CreateDirectory(folder);
                foreach (string path in new[] { ventilation, architecture, unlisted })
                    File.WriteAllText(path, "");

                var input = (TextBox)window.FindName("SourcePath");
                var add = (Button)window.FindName("AddSourceButton");
                var results = (DataGrid)window.FindName("Models");
                var reportPanel = (Expander)window.FindName("ReportPanel");
                var report = (TextBox)window.FindName("ReportText");
                var summary = (TextBox)window.FindName("ReportSummary");
                var run = (Button)window.FindName("RunReportButton");
                var viewName = (TextBox)window.FindName("ViewName");
                var footer = (TextBlock)window.FindName("Footer");

                AddModel(input, add, unlisted);
                AddModel(input, add, ventilation);
                ((CheckRow)results.Items[1]).IsChecked = false;
                reportPanel.IsExpanded = true;
                input.Text = folder;
                viewName.Text = "Navisworks";
                report.Text = "Несуществующая.rvt — NWC отсутствует";
                Click(run);
                WaitFor(() => summary.Visibility == Visibility.Visible ||
                    footer.Text.StartsWith("Не удалось", StringComparison.Ordinal));
                Require(handler.Rows == null && summary.Text.Contains("Несуществующая.rvt"),
                    "Keep an unmatched report visible without starting a batch. " + footer.Text);

                report.Text = "Проект_ОВ_К01.RVT — NWC отсутствует\nПроект_ВИС_К01.rvt — NWC отсутствует\n" +
                    "Проект_АР_К01.rvt — NWC отсутствует\nПроект_ОВ_К01.rvt — NWC отсутствует";
                Click(run);
                WaitFor(() => handler.Rows != null);
                Require(handler.Rows.Select(row => row.Path).SequenceEqual(new[] { ventilation, architecture }) &&
                    handler.ViewName == "Navisworks" && results.Items.Count == 3,
                    "Start only the matched report models, reuse an existing row and keep unrelated models out of the batch.");
                Require(summary.Text.Contains("Моделей в отчёте 3 · Найдено 2") &&
                    summary.Text.Contains("Проект_ВИС_К01.rvt"), "Keep missing names visible during the check.");

                handler.Rows[0].SetResult(new CheckResult(CheckStatus.HostGeometry, "Navisworks",
                    "На виде найдены 3D-поверхности основной модели."), TimeSpan.FromSeconds(3.2));
                handler.Rows[1].SetResult(new CheckResult(CheckStatus.Empty, "Navisworks",
                    "Revit не передал 3D-поверхности."), TimeSpan.FromSeconds(2.8));
                handler.Complete("Проверка завершена.");
                Require(run.IsEnabled && summary.Text.Contains("Проект_ВИС_К01.rvt"),
                    "Retain the report summary after completing the geometry check.");
                if (previewPath != null)
                {
                    input.Text = @"D:\Координация\Ревит";
                    RenderPreview((FrameworkElement)window.Content, previewPath);
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                window.Close();
                foreach (string path in new[] { ventilation, architecture, unlisted })
                    File.Delete(path);
                if (Directory.Exists(folder))
                    Directory.Delete(folder);
            }
        }

        private static void WaitFor(Func<bool> condition)
        {
            if (condition())
                return;

            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            timer.Tick += (_, __) => frame.Continue = !condition() && DateTime.UtcNow < deadline;
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Require(condition(), "Asynchronous report import did not finish.");
        }

        private static void CheckSorterHandoff()
        {
            string root = Path.Combine(Path.GetTempPath(), "RevitNwcExportTool-" + Guid.NewGuid().ToString("N"));
            string rvtFolder = Path.Combine(root, "RVT-AR");
            string nwcFolder = Path.Combine(root, "NWC-AR");
            string missing = Path.Combine(rvtFolder, "Проект_AR_K01.rvt");
            string emptyExport = Path.Combine(root, "Проект_OV_K02.rvt");
            string exported = Path.Combine(rvtFolder, "Проект_AR_K03.rvt");
            string backup = Path.Combine(rvtFolder, "Проект_AR_K01.0001.rvt");
            string emptyNwc = Path.ChangeExtension(emptyExport, ".nwc");
            string validNwc = Path.Combine(nwcFolder, "проект_ar_k03.nwc");
            string[] files = { missing, emptyExport, exported, backup, emptyNwc, validNwc };

            try
            {
                Directory.CreateDirectory(rvtFolder);
                Directory.CreateDirectory(nwcFolder);
                foreach (string file in files)
                    File.WriteAllText(file, file == validNwc ? "NWC" : "");

                SortEntry route = Sorter.Preview(root).Single(item => item.Source == emptyExport);
                Require(route.Ready && route.Folder == "RVT-VIS", "Keep the original RVT folder classification.");

                NwcIssue[] issues = Sorter.FindMissingNwc(root, new FolderSettings(), out int total);
                Require(total == 3 && issues.Select(issue => issue.ModelPath).SequenceEqual(new[] { missing, emptyExport }),
                    "Report only RVTs without a nonempty NWC, including models in configured subfolders.");
                Require(issues[0].ReportLine == @"RVT-AR\Проект_AR_K01.rvt  —  NWC отсутствует" &&
                    issues[1].ReportLine == "Проект_OV_K02.rvt  —  NWC пустой",
                    "Keep the relative report paths and diagnostic wording.");

                var handler = new TestBatch();
                var window = new CheckWindow(handler, "2024", "Fixture");
                try
                {
                    var grid = (DataGrid)window.FindName("Models");
                    var input = (TextBox)window.FindName("SourcePath");
                    var view = (TextBox)window.FindName("ViewName");
                    var run = (Button)window.FindName("RunButton");
                    window.PrepareSource(root, new[] { exported, missing });
                    window.PrepareSource(root, issues.Select(issue => issue.ModelPath).ToArray());

                    Require(input.Text == root && grid.Items.Count == 3 &&
                        grid.Items.Cast<CheckRow>().Where(row => row.IsChecked).Select(row => row.Path)
                            .SequenceEqual(new[] { missing, emptyExport }),
                        "Preselect the exact report paths without duplicating rows or marking an unrelated model.");
                    view.Text = "Navisworks";
                    Click(run);
                    Require(handler.ViewName == "Navisworks" &&
                        handler.Rows.Select(row => row.Path).SequenceEqual(new[] { missing, emptyExport }),
                        "Run the selected view check on report models, including a model inside a subfolder.");
                    handler.Complete("Проверка завершена.");
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                foreach (string file in files)
                    File.Delete(file);
                foreach (string folder in new[] { rvtFolder, nwcFolder, root })
                    if (Directory.Exists(folder))
                        Directory.Delete(folder);
            }
        }

        private static void AddModel(TextBox input, Button add, string path)
        {
            input.Text = path;
            Click(add);
        }

        private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        private static void RenderPreview(FrameworkElement content, string path)
        {
            const int width = 1100;
            const int height = 625;
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            content.UpdateLayout();

            var drawing = new DrawingVisual();
            using (DrawingContext context = drawing.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(27, 32, 39)), null,
                    new Rect(0, 0, width, height));
                context.DrawRectangle(new VisualBrush(content), null, new Rect(18, 18, width - 36, height - 36));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream file = File.Create(path))
                encoder.Save(file);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        private sealed class SampleView
        {
            public SampleView(string name, bool perspective = false)
            {
                Name = name;
                Perspective = perspective;
            }

            public string Name { get; }
            public bool Perspective { get; }
        }

        private sealed class TestBatch : ICheckBatch
        {
            public event Action<string, int> Progress;
            public event Action<string> Finished;
            public CheckRow[] Rows { get; private set; }
            public string ViewName { get; private set; }
            public bool StopRequested { get; private set; }

            public void Start(IEnumerable<CheckRow> rows, string requestedView)
            {
                Rows = rows.ToArray();
                ViewName = requestedView;
                Progress?.Invoke(Rows[0].Name, Rows.Length);
            }

            public void RequestStop() => StopRequested = true;

            public void Complete(string message) => Finished?.Invoke(message);
        }
    }
}
