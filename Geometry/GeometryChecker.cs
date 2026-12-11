using System;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using RevitCanceledException = Autodesk.Revit.Exceptions.OperationCanceledException;

namespace RevitNwcExportTool.Geometry
{
    internal static class GeometryChecker
    {
        public static CheckResult Check(Application application, string path, string requestedView)
        {
            Document ownedDocument = null;
            CheckResult result;
            string closeError = null;
            var failures = new ProbeFailures();
            try
            {
                using (ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path))
                {
                    Document[] openDocuments = application.Documents.Cast<Document>()
                        .Where(candidate => candidate.IsValidObject).ToArray();
                    Document document = openDocuments.FirstOrDefault(candidate =>
                        !candidate.IsLinked && PathEquals(candidate.PathName, path));
                    if (document == null)
                    {
                        document = OpenForProbe(application, modelPath, openDocuments, failures);

                        if (document != null && !document.IsLinked &&
                            !openDocuments.Any(previous => previous.Equals(document)))
                        {
                            ownedDocument = document;
                        }
                    }

                    if (failures.Error != null || document == null)
                    {
                        result = new CheckResult(CheckStatus.Error, null,
                            failures.Error ?? "Revit не вернул документ.");
                    }
                    else
                    {
                        result = ProbeDocument(document, requestedView, application.Username, failures);
                        if (ownedDocument == null)
                        {
                            result = new CheckResult(result.Status, result.ViewName,
                                result.Detail + " Проверено в уже открытом документе.", result.StopBatch);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                result = new CheckResult(CheckStatus.Error, null, failures.Error ?? ex.Message);
            }
            finally
            {
                if (ownedDocument != null)
                {
                    try
                    {
                        if (ownedDocument.IsValidObject && !ownedDocument.Close(false))
                            closeError = "Revit не закрыл модель.";
                    }
                    catch (Exception ex)
                    {
                        closeError = "Не удалось закрыть модель. " + ex.Message;
                    }
                }
            }

            string detail = result.Detail;
            if (failures.WarningCount > 0)
                detail += " Пропущено предупреждений Revit: " + failures.WarningCount + ".";
            return closeError == null
                ? new CheckResult(result.Status, result.ViewName, detail, result.StopBatch)
                : new CheckResult(CheckStatus.Error, result.ViewName,
                    closeError + " Результат проверки перед закрытием: " + detail, stopBatch: true);
        }

        private static Document OpenForProbe(Application application, ModelPath modelPath,
            Document[] openDocuments, ProbeFailures failures)
        {
            void OnOpenFailures(object sender, FailuresProcessingEventArgs args)
            {
                FailuresAccessor accessor = args.GetFailuresAccessor();
                Document affected = accessor.GetDocument();
                if (affected != null && openDocuments.Any(previous => previous.Equals(affected)))
                    return;
                FailureProcessingResult outcome = failures.PreprocessFailures(accessor);
                if (outcome != FailureProcessingResult.Continue)
                    args.SetProcessingResult(outcome);
            }

            using (var options = new OpenOptions { AllowOpeningLocalByWrongUser = true })
            {
                options.SetOpenWorksetsConfiguration(null);
                if (modelPath is FilePath)
                    options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;

                application.FailuresProcessing += OnOpenFailures;
                try
                {
                    return application.OpenDocumentFile(modelPath, options);
                }
                finally
                {
                    application.FailuresProcessing -= OnOpenFailures;
                }
            }
        }

        private static CheckResult ProbeDocument(Document document, string requestedView, string currentUser,
            ProbeFailures failures)
        {
            if (document.IsReadOnly || document.IsLinked)
                return new CheckResult(CheckStatus.Error, null, "Revit открыл модель только для чтения.");

            using (var group = new TransactionGroup(document, "Temporary RVT geometry inspection"))
            {
                if (group.Start() != TransactionStatus.Started)
                    return new CheckResult(CheckStatus.Error, null, "Не удалось начать временную проверку модели.");

                CheckResult result;
                string rollbackError = null;
                try
                {
                    result = ProbePreparedView(document, requestedView, currentUser, failures);
                }
                catch (Exception ex)
                {
                    result = new CheckResult(CheckStatus.Error, TemporaryProbeView.Label, failures.Error ?? ex.Message);
                }
                finally
                {
                    try
                    {
                        if (group.RollBack() != TransactionStatus.RolledBack)
                            rollbackError = "Revit не подтвердил откат временного вида.";
                    }
                    catch (Exception ex)
                    {
                        rollbackError = "Не удалось откатить временный вид. " + ex.Message;
                    }
                }

                return rollbackError == null ? result
                    : new CheckResult(CheckStatus.Error, TemporaryProbeView.Label, rollbackError, stopBatch: true);
            }
        }

        private static CheckResult ProbePreparedView(Document document, string requestedView, string currentUser,
            ProbeFailures failures)
        {
            View3D view;
            using (var transaction = new Transaction(document, "Prepare an unrestricted 3D view"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    return new CheckResult(CheckStatus.Error, null, "Не удалось начать настройку временного 3D-вида.");

                using (FailureHandlingOptions options = transaction.GetFailureHandlingOptions())
                    transaction.SetFailureHandlingOptions(options.SetFailuresPreprocessor(failures)
                        .SetClearAfterRollback(true).SetForcedModalHandling(true));

                view = TemporaryProbeView.Create(document, requestedView, currentUser);
                if (view == null)
                    return new CheckResult(CheckStatus.ViewUnavailable, null, "В модели нет типа для временного 3D-вида.");

                if (transaction.Commit() != TransactionStatus.Committed)
                    return new CheckResult(CheckStatus.Error, null,
                        failures.Error ?? "Revit отменил подготовку временного 3D-вида.");
            }

            CheckResult result = ProbeView(document, view);
            if (document.IsWorkshared && (result.Status == CheckStatus.LinkedGeometry || result.Status == CheckStatus.Empty))
            {
                using (var worksets = new FilteredWorksetCollector(document).OfKind(WorksetKind.UserWorkset))
                {
                    if (worksets.Any(workset => !workset.IsOpen))
                        return new CheckResult(CheckStatus.Error, result.ViewName,
                            "Часть рабочих наборов закрыта. Нельзя подтвердить отсутствие геометрии основной модели.");
                }
            }
            return result;
        }

        internal static CheckResult ProbeView(Document document, View3D view)
        {
            const string name = TemporaryProbeView.Label;
            var probe = new MeshProbe(document);
            try
            {
                using (var exporter = new CustomExporter(document, probe)
                {
                    IncludeGeometricObjects = false,
                    ShouldStopOnError = true
                })
                {
                    exporter.Export(view);
                }
            }
            catch (RevitCanceledException) when (probe.HostEvidence != null)
            {
                // The first host mesh is sufficient for a positive result.
            }
            catch (Exception ex)
            {
                return new CheckResult(CheckStatus.Error, name, ex.Message);
            }

            if (probe.HostEvidence != null)
                return new CheckResult(CheckStatus.HostGeometry, name,
                    "На виде найдены 3D-поверхности основной модели. " + probe.HostEvidence);
            if (probe.LinkedEvidence != null)
                return new CheckResult(CheckStatus.LinkedGeometry, name,
                    "3D-поверхности найдены только в загруженных RVT-связях. " + probe.LinkedEvidence);
            if (!probe.StartedView)
                return new CheckResult(CheckStatus.Error, name, "Revit не начал обход геометрии вида.");
            return new CheckResult(CheckStatus.Empty, name, "На временном 3D-виде поверхности элементов модели не найдены.");
        }

        private static bool PathEquals(string left, string right)
        {
            return !string.IsNullOrEmpty(left) &&
                string.Equals(left.Replace('\\', '/'), right.Replace('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
    }
}
