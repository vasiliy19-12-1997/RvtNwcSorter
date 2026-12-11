using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitNwcExportTool.Geometry;
using Binding = System.Windows.Data.Binding;

namespace RevitNwcExportTool.Export
{
    [Transaction(TransactionMode.Manual)]
    public sealed class BatchExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication ui = commandData.Application;
            if (GeometryWindow.ActivateIfBusy())
                return Result.Cancelled;

            try
            {
                var setup = new ExportWindow(OptionalFunctionalityUtils.IsNavisworksExporterAvailable());
                try
                {
                    new WindowInteropHelper(setup).Owner = ui.MainWindowHandle;
                    while (setup.ShowUntilExport())
                        RunExport(ui, setup.Options, setup.Jobs, setup.DarkTheme);
                }
                finally
                {
                    if (!setup.IsClosed)
                        setup.Close();
                }

                // The modeless geometry window raises Revit external events after the workspace closes.
                var geometry = setup.GeometryRequest;
                if (geometry.HasValue)
                    GeometryWindow.Show(ui, geometry.Value.Source, geometry.Value.Models);

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }

        private static void RunExport(UIApplication ui, ExportOptions settings, ExportJob[] jobs, bool darkTheme)
        {
            var watch = Stopwatch.StartNew();
            ExportRow[] rows;
            string stopReason;
            string reportPath = null;
            string reportError = null;
            var log = new ExportLog(settings.OutputFolder);
            using (log)
            {
                log.Write($"Revit {ui.Application.VersionNumber}. Моделей: {jobs.Length}. Вид: {settings.ViewName}.");
                log.Write($"Шаблон: {settings.TemplateName ?? "отключён"}. Источник: {settings.TemplateSource}.");
                log.Write("Фильтр рабочих наборов: " + string.Join(", ", settings.ClosedWorksetTokens));
                log.Write($"Общие координаты: {settings.SharedCoordinates}; помещения: {settings.ExportRooms}; " +
                    $"связи: {settings.ExportLinks}; быстрый профиль: {settings.Fast}; " +
                    $"проверка 3D: {settings.CheckGeometry}; резервный 3D: {settings.DiagnosticFallback}; " +
                    $"удаление дефектных радиальных размеров в копии: {settings.AllowRadialDimensionRemoval}; " +
                    $"замена: {settings.Overwrite}.");
                var progress = new ExportProgress(jobs.Length, darkTheme);
                using (progress)
                {
                    var exporter = new BatchExporter(ui.Application, settings, progress, log.Write);
                    rows = exporter.Run(jobs, out stopReason);
                }
                if (progress.UiError != null)
                    log.Write("Окно прогресса: " + progress.UiError);

                if (stopReason != null)
                    log.Write(stopReason);
                watch.Stop();
                log.Write(ExportTimingReport.Summary(rows, watch.Elapsed));
                try
                {
                    reportPath = ExportTimingReport.Save(log.Path, rows, watch.Elapsed, stopReason, log.Write);
                    log.Write("Отчёт по времени: " + reportPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    reportError = "Не удалось сохранить отчёт по времени. " + ex.Message;
                    log.Write(reportError);
                }
            }

            string cleanupNotice = reportPath != null && log.Error == null ? ExportReportRetention.RemoveOlder(reportPath) : null;
            ShowReport(ui.MainWindowHandle, rows, watch.Elapsed, stopReason, log, settings.OutputFolder,
                reportPath, reportError, cleanupNotice, darkTheme);
        }

        private static void ShowReport(IntPtr owner, ExportRow[] rows, TimeSpan elapsed, string stopReason,
            ExportLog log, string outputFolder, string reportPath, string reportError, string cleanupNotice, bool darkTheme)
        {
            var report = new Window
            {
                Title = "Итоги экспорта NWC",
                Width = 950,
                Height = 490,
                MinWidth = 625,
                MinHeight = 340,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = 13
            };
            ExportTheme.Apply(report, darkTheme);
            new WindowInteropHelper(report).Owner = owner;
            var layout = new DockPanel { Margin = new Thickness(16) };
            report.Content = layout;
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(header, Dock.Top);
            header.Children.Add(new TextBlock
            {
                Text = ExportTimingReport.Summary(rows, elapsed),
                TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold
            });
            if (stopReason != null)
                header.Children.Add(new TextBlock { Text = stopReason, TextWrapping = TextWrapping.Wrap });
            layout.Children.Add(header);

            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            DockPanel.SetDock(buttons, Dock.Right);
            footer.Children.Add(buttons);
            var fileStatus = new TextBlock
            {
                Text = reportError ?? Path.GetFileName(reportPath),
                TextWrapping = TextWrapping.Wrap, ToolTip = reportPath ?? log.Path,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
            };
            if (log.Error != null)
                fileStatus.Text += Environment.NewLine + "Не удалось полностью записать журнал. " + log.Error;
            if (cleanupNotice != null)
                fileStatus.Text += Environment.NewLine + cleanupNotice;
            footer.Children.Add(fileStatus);
            if (reportPath != null)
                buttons.Children.Add(MakeButton("Открыть отчёт", () => OpenPath(reportPath, fileStatus)));
            buttons.Children.Add(MakeButton("Открыть журнал", () => OpenPath(log.Path, fileStatus)));
            buttons.Children.Add(MakeButton("Открыть папку", () => OpenPath(outputFolder, fileStatus)));
            Button close = MakeButton("Закрыть", report.Close);
            close.IsCancel = true;
            buttons.Children.Add(close);
            layout.Children.Add(footer);

            var table = new DataGrid
            {
                ItemsSource = rows, AutoGenerateColumns = false, IsReadOnly = true,
                HeadersVisibility = DataGridHeadersVisibility.Column, SelectionUnit = DataGridSelectionUnit.FullRow
            };
            table.Columns.Add(new DataGridTextColumn { Header = "Модель", Binding = new Binding(nameof(ExportRow.Model)), Width = 190 });
            table.Columns.Add(new DataGridTextColumn { Header = "Статус", Binding = new Binding(nameof(ExportRow.StatusLabel)), Width = 100 });
            table.Columns.Add(new DataGridTextColumn
            {
                Header = "Экспорт NWC", Binding = new Binding(nameof(ExportRow.NwcDuration)), Width = 110,
                SortMemberPath = nameof(ExportRow.NwcElapsed)
            });
            table.Columns.Add(new DataGridTextColumn
            {
                Header = "Всего на RVT", Binding = new Binding(nameof(ExportRow.Duration)), Width = 110,
                SortMemberPath = nameof(ExportRow.Elapsed)
            });
            var detailStyle = new Style(typeof(TextBlock));
            detailStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            table.Columns.Add(new DataGridTextColumn
            {
                Header = "Результат", Binding = new Binding(nameof(ExportRow.Result)),
                Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = detailStyle
            });
            var rowStyle = new Style(typeof(DataGridRow));
            rowStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(ExportRow.Source))));
            table.RowStyle = rowStyle;
            layout.Children.Add(table);
            report.ShowDialog();
        }

        private static Button MakeButton(string label, Action click)
        {
            var button = new Button { Content = label, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(6, 0, 0, 0) };
            button.Click += (_, __) => click();
            return button;
        }

        private static void OpenPath(string path, TextBlock feedback)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
            }
            catch (Exception ex)
            {
                feedback.Text = ex.Message;
            }
        }
    }
}
