using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using RevitNwcExportTool.Geometry;

namespace RevitNwcExportTool.Export
{
    internal sealed class BatchExporter
    {
        private readonly ExportOptions settings;
        private readonly ModelPreparation preparation;
        private readonly ExportProgress progress;
        private readonly Action<string> log;

        internal BatchExporter(Application application, ExportOptions settings, ExportProgress progress, Action<string> log)
        {
            this.settings = settings;
            this.progress = progress;
            this.log = log;
            preparation = new ModelPreparation(application, settings, log);
        }

        internal ExportRow[] Run(ExportJob[] jobs, out string stopReason)
        {
            var results = new List<ExportRow>(jobs.Length);
            stopReason = null;
            try
            {
                for (int index = 0; index < jobs.Length; index++)
                {
                    if (progress.Stopping)
                    {
                        stopReason = "Остановлено пользователем.";
                        break;
                    }

                    ExportJob job = jobs[index];
                    log("RVT: " + job.Source);
                    log("NWC: " + job.Destination);
                    ExportRow result = Process(job, index, out string closeError);
                    results.Add(result);
                    log(result.StatusLabel + " (всего " + result.Duration + ", NWC " + result.NwcDuration + "): " +
                        result.Detail);
                    if (closeError != null)
                    {
                        stopReason = "Пакет остановлен после ошибки закрытия модели «" + result.Model + "».";
                        break;
                    }
                    if (result.Status == ExportStatus.Cancelled)
                    {
                        stopReason = "Остановлено пользователем.";
                        break;
                    }
                }
            }
            finally
            {
                progress.Update(results.Count, "", "Завершение пакета");
                string error = preparation.CloseTemplate();
                if (error != null)
                {
                    string detail = "Источник шаблона «" + settings.TemplateSource + "». " + error;
                    stopReason = string.Join(" ", new[] { stopReason, detail }.Where(value => value != null));
                    log(detail);
                }
            }

            foreach (ExportJob job in jobs.Skip(results.Count))
            {
                log("Не начато: " + job.Source);
                results.Add(new ExportRow(job, ExportStatus.Cancelled, stopReason));
            }
            return results.ToArray();
        }

        private ExportRow Process(ExportJob job, int index, out string closeError)
        {
            var elapsed = Stopwatch.StartNew();
            var nwcElapsed = new Stopwatch();
            bool exportAttempted = false;
            bool usedDiagnosticView = false;
            Document owned = null;
            TemporaryExportFolder folder = null;
            string detail;
            string cleanupError = null;
            ExportStatus status = ExportStatus.Error;
            closeError = null;

            void Stage(string name)
            {
                progress.Update(index, ModelSources.ModelName(job.Source), name);
                log("Этап: " + name);
            }

            bool WriteView(View3D view, string stage)
            {
                progress.CheckStop();
                Stage(stage);
                return OutputFile.Write(job.Destination, settings.Overwrite,
                    (directory, name) =>
                    {
                        exportAttempted = true;
                        nwcElapsed.Start();
                        try { Export(view.Document, view, directory, name); }
                        finally { nwcElapsed.Stop(); }
                    }, log);
            }

            try
            {
                if (!settings.Overwrite && File.Exists(job.Destination))
                {
                    status = ExportStatus.Skipped;
                    detail = "NWC уже существует: " + job.Destination;
                }
                else
                {
                    if (preparation.OpenDocuments().Any(previous => ModelPreparation.MatchesPath(previous, job.Source)))
                        throw new InvalidOperationException("Модель уже открыта в Revit. Закройте её и повторите выгрузку.");

                    Stage("Копирование RVT во временную папку");
                    folder = TemporaryExportFolder.ForModel();
                    string copy = preparation.CopyForExport(job.Source, folder, out bool workshared);
                    bool retry = false;
                    while (true)
                    {
                        progress.CheckStop();
                        Stage(retry ? "Открытие копии RVT со всеми рабочими наборами" : "Открытие копии RVT");
                        Document[] open = preparation.OpenDocuments();
                        Document document = preparation.Open(copy, workshared, open, false, out string openError,
                            openAllWorksets: retry);
                        if (document == null)
                            throw new InvalidOperationException(openError ?? "Revit не открыл модель.");
                        if (document.IsLinked || open.Any(previous => previous.Equals(document)))
                            throw new InvalidOperationException("Revit вернул уже открытый документ. Закройте модель или связь и повторите выгрузку.");
                        owned = document;
                        if (openError != null)
                            throw new InvalidOperationException(openError);
                        progress.CheckStop();

                        Stage("Поиск 3D-вида");
                        View3D view = ModelPreparation.FindExportView(document, settings.ViewName);
                        if (view == null)
                            Stage("Создание 3D-вида во временной копии");
                        else if (!string.IsNullOrEmpty(settings.TemplateName))
                            Stage("Подготовка шаблона вида");
                        view = preparation.PrepareExportView(document, view);
                        log("3D-вид: " + view.Name);
                        progress.CheckStop();

                        // The preliminary host scan does not cover content added by rooms, links or the full profile.
                        bool geometryNotFound = false;
                        if (settings.CheckGeometry && settings.Fast && !settings.ExportRooms && !settings.ExportLinks)
                        {
                            Stage("Проверка 3D-геометрии");
                            geometryNotFound = InspectGeometry(document, view);
                        }

                        try
                        {
                            bool written = WriteView(view, retry ? "Повторный экспорт NWC" : "Экспорт NWC");
                            status = written ? ExportStatus.Exported : ExportStatus.Skipped;
                            detail = written ? job.Destination : "NWC появился во время экспорта: " + job.Destination;
                            if (written && retry)
                                detail += " Выгружено при повторе со всеми рабочими наборами.";
                            break;
                        }
                        catch (Exception ex) when (ex is NwcEmptyGeometryException ||
                            (geometryNotFound && ex is MissingNwcFileException))
                        {
                            progress.CheckStop();
                            string reason = "На виде «" + view.Name + "» не найдена геометрия для NWC.";
                            log(reason);
                            if (retry || !preparation.HasClosedFilteredWorksets(document))
                            {
                                status = ExportStatus.Skipped;
                                detail = retry ? "Повтор со всеми рабочими наборами. " + reason : reason;
                                if (settings.DiagnosticFallback)
                                {
                                    Stage("Подготовка резервного 3D-вида");
                                    (status, detail) = ExportDiagnosticView(document, job.Destination,
                                        candidate => WriteView(candidate, "Резервный экспорт NWC"));
                                    usedDiagnosticView = status == ExportStatus.Exported;
                                }
                                break;
                            }

                            Stage("Закрытие RVT перед повтором");
                            closeError = ModelPreparation.CloseWithoutSaving(owned);
                            owned = null;
                            if (closeError != null)
                            {
                                detail = "Повторный экспорт не начат.";
                                break;
                            }
                            log("Повтор: временная копия будет открыта со всеми рабочими наборами и теми же настройками вида.");
                            retry = true;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (progress.Stopping)
            {
                status = ExportStatus.Cancelled;
                detail = "Остановлено пользователем.";
            }
            catch (Exception ex)
            {
                log(ex.ToString());
                detail = ex.Message;
            }
            finally
            {
                if (owned != null)
                {
                    Stage("Закрытие RVT");
                    closeError = ModelPreparation.CloseWithoutSaving(owned);
                }
                if (folder != null)
                {
                    if (closeError == null)
                        Stage("Очистка временной папки");
                    cleanupError = folder.Cleanup(closeError);
                }
            }

            if (closeError != null)
            {
                detail += " " + closeError;
                if (status != ExportStatus.Exported)
                    status = ExportStatus.Error;
            }
            if (cleanupError != null)
                detail += " " + cleanupError;
            return new ExportRow(job, status, detail, elapsed.Elapsed,
                exportAttempted ? nwcElapsed.Elapsed : (TimeSpan?)null, usedDiagnosticView);
        }

        private (ExportStatus Status, string Detail) ExportDiagnosticView(Document document, string destination,
            Func<View3D, bool> write)
        {
            View3D view = preparation.PrepareDiagnosticView(document);
            progress.CheckStop();
            CheckResult check = GeometryChecker.ProbeView(document, view);
            progress.CheckStop();
            string note = "Резервный 3D без шаблона. " + check.Detail;
            log(note);
            if (check.Status == CheckStatus.Error)
                return (ExportStatus.Error, note);
            if (check.Status != CheckStatus.HostGeometry)
                return (ExportStatus.Skipped, note);

            try
            {
                return write(view)
                    ? (ExportStatus.Exported, destination + ". " + note)
                    : (ExportStatus.Skipped, "NWC появился во время экспорта: " + destination);
            }
            catch (NwcEmptyGeometryException)
            {
                return (ExportStatus.Skipped, "Штатный экспортёр не нашёл геометрию даже на резервном 3D-виде.");
            }
        }

        private bool InspectGeometry(Document document, View3D view)
        {
            try
            {
                if (!FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
                {
                    log("Вид недоступен для предварительной проверки. Решение передано штатному экспортёру.");
                }
                else if (!HasGeometry(document, view))
                {
                    log("Предварительная проверка не нашла тел или поверхностей на виде «" + view.Name +
                        "». Проверка выгрузки передана штатному экспортёру Revit.");
                    return true;
                }
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException ||
                ex is ArgumentException || ex is InvalidOperationException)
            {
                log("Предварительная проверка вида «" + view.Name + "»: " + ex.Message +
                    ". Решение передано штатному экспортёру.");
            }
            return false;
        }

        private bool HasGeometry(Document document, View3D view)
        {
            using (var options = new Options { View = view, IncludeNonVisibleObjects = false })
            using (var elements = new FilteredElementCollector(document, view.Id).WhereElementIsNotElementType())
            {
                foreach (Element element in elements)
                {
                    progress.CheckStop();
                    if (element is SpatialElement || element is RevitLinkInstance || element is DatumPlane ||
                        element.Category?.CategoryType != CategoryType.Model)
                    {
                        continue;
                    }

                    if (element.get_BoundingBox(view) != null && ContainsGeometry(element.get_Geometry(options)))
                        return true;
                }
            }
            return false;
        }

        private static bool ContainsGeometry(GeometryElement geometry)
        {
            if (geometry == null)
                return false;

            foreach (GeometryObject item in geometry)
            {
                if (item is Solid solid && solid.Faces.Size != 0 ||
                    item is Mesh mesh && mesh.NumTriangles != 0 ||
                    item is GeometryInstance instance && ContainsGeometry(instance.GetInstanceGeometry()))
                {
                    return true;
                }
            }
            return false;
        }

        private void Export(Document document, View3D view, string directory, string name)
        {
            using (var options = new NavisworksExportOptions
            {
                ExportScope = NavisworksExportScope.View,
                ViewId = view.Id,
                ExportLinks = settings.ExportLinks,
                ExportElementIds = true,
                ExportRoomGeometry = settings.ExportRooms,
                Coordinates = settings.SharedCoordinates ? NavisworksCoordinates.Shared : NavisworksCoordinates.Internal,
                DivideFileIntoLevels = true,
                ConvertElementProperties = true,
                Parameters = NavisworksParameters.All,
                ExportRoomAsAttribute = true,
                ExportUrls = !settings.Fast,
                FindMissingMaterials = !settings.Fast,
                ConvertLinkedCADFormats = !settings.Fast
            })
            using (var dialog = new NwcGeometryDialog())
            {
                try
                {
                    document.Export(directory, name, options);
                }
                catch (Exception ex) when (dialog.Dismissed || NwcGeometryDialog.IsNoGeometryMessage(ex.Message))
                {
                    throw new NwcEmptyGeometryException(ex);
                }
                finally
                {
                    if (dialog.Dismissed)
                        log("Подтверждено окно Navisworks NWC об отсутствии геометрии.");
                    if (dialog.CallbackError != null)
                        log("Не удалось проверить окно Navisworks NWC: " + dialog.CallbackError);
                }
                if (dialog.Dismissed)
                    throw new NwcEmptyGeometryException();
            }
        }
    }

    internal sealed class NwcEmptyGeometryException : Exception
    {
        internal NwcEmptyGeometryException(Exception inner = null)
            : base("Штатный экспортёр не нашёл геометрию для NWC.", inner) { }
    }

    internal sealed class MissingNwcFileException : IOException
    {
        internal MissingNwcFileException() : base("Экспортёр не создал непустой NWC.") { }
    }

    internal static class OutputFile
    {
        internal static bool IsUsable(string path)
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length > 0;
        }

        internal static bool Write(string destination, bool overwrite, Action<string, string> export, Action<string> log)
        {
            TemporaryExportFolder staging = TemporaryExportFolder.ForOutput(Path.GetDirectoryName(destination));
            try
            {
                string fileName = Path.GetFileName(destination);
                export(staging.DirectoryPath, fileName);
                string candidate = Path.Combine(staging.DirectoryPath, fileName);
                if (!IsUsable(candidate))
                    throw new MissingNwcFileException();

                if (overwrite && File.Exists(destination))
                    File.Replace(candidate, destination, null);
                else
                {
                    try
                    {
                        File.Move(candidate, destination);
                    }
                    catch (IOException) when (!overwrite && File.Exists(destination))
                    {
                        return false;
                    }
                }
                return true;
            }
            finally
            {
                string cleanupError = staging.Cleanup();
                if (cleanupError != null)
                    log(cleanupError);
            }
        }
    }

    internal sealed class ExportLog : IDisposable
    {
        private readonly StreamWriter writer;
        internal string Path { get; }
        internal string Error { get; private set; }

        internal ExportLog(string folder)
        {
            Path = System.IO.Path.Combine(folder, "BIM_ExportNWC_" +
                DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log");
            writer = new StreamWriter(new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(true)) { AutoFlush = true };
        }

        internal void Write(string line)
        {
            if (Error != null)
                return;
            try
            {
                writer.WriteLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Error = ex.Message;
            }
        }

        public void Dispose()
        {
            try
            {
                writer.Dispose();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Error = Error ?? ex.Message;
            }
        }
    }
}
