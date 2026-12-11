using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using RevitNwcExportTool.Geometry;

namespace RevitNwcExportTool.Export
{
    internal sealed class ModelPreparation
    {
        private readonly Application application;
        private readonly ExportOptions settings;
        private readonly Action<string> log;
        private Document templateDocument;
        private TemporaryExportFolder templateFolder;
        private bool ownsTemplateDocument;
        private View3D externalTemplate;
        private string templateError;

        internal ModelPreparation(Application application, ExportOptions settings, Action<string> log)
        {
            this.application = application;
            this.settings = settings;
            this.log = log;
        }

        internal Document[] OpenDocuments() => application.Documents.Cast<Document>()
            .Where(document => document.IsValidObject).ToArray();

        internal static bool MatchesPath(Document document, string path)
        {
            if (SamePath(document.PathName, path))
                return true;
            if (!document.IsWorkshared || document.IsDetached)
                return false;

            using (ModelPath central = document.GetWorksharingCentralModelPath())
                return central != null && SamePath(ModelPathUtils.ConvertModelPathToUserVisiblePath(central), path);
        }

        internal string CopyForExport(string source, TemporaryExportFolder folder, out bool workshared)
        {
            bool server = ModelSources.IsServerPath(source);
            string localPath = Path.Combine(folder.DirectoryPath, ModelSources.ModelName(source));
            log("Временная копия: " + localPath);
            if (server)
            {
                using (ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(source))
                    application.CopyModel(modelPath, localPath, false);
            }
            else
            {
                File.Copy(source, localPath);
            }

            FileAttributes attributes = File.GetAttributes(localPath);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(localPath, attributes & ~FileAttributes.ReadOnly);

            string referenceHost;
            using (BasicFileInfo info = BasicFileInfo.Extract(localPath))
            {
                if (info.IsSavedInLaterVersion)
                    throw new InvalidOperationException("RVT сохранён в более новой версии Revit.");
                workshared = info.IsWorkshared;
                referenceHost = server ? null : workshared && info.IsLocal ? info.CentralPath : source;
                log("Версия RVT: " + info.Format + (workshared ? ". Копия открывается с отсоединением." : "."));
            }
            RebaseRelativeLinks(localPath, HasAbsoluteFilePath(referenceHost) ? referenceHost : null);
            return localPath;
        }

        private void RebaseRelativeLinks(string copy, string referenceHost)
        {
            using (ModelPath copyPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(copy))
            using (TransmissionData data = TransmissionData.ReadTransmissionData(copyPath))
            {
                if (data == null)
                    return;

                int changed = 0;
                foreach (ElementId id in data.GetAllExternalFileReferenceIds())
                {
                    using (ExternalFileReference reference = (data.IsTransmitted ? data.GetDesiredReferenceData(id) : null)
                        ?? data.GetLastSavedReferenceData(id))
                    {
                        if (reference == null || reference.PathType != PathType.Relative ||
                            (reference.ExternalFileReferenceType != ExternalFileReferenceType.RevitLink &&
                             reference.ExternalFileReferenceType != ExternalFileReferenceType.CADLink))
                        {
                            continue;
                        }

                        if (TryRebaseLink(data, id, reference, referenceHost))
                            changed++;
                    }
                }

                if (changed > 0)
                {
                    data.IsTransmitted = true;
                    TransmissionData.WriteTransmissionData(copyPath, data);
                    log("Абсолютные пути RVT/CAD-связей настроены во временной копии: " + changed + ".");
                }
            }
        }

        private bool TryRebaseLink(TransmissionData data, ElementId id, ExternalFileReference reference, string host)
        {
            LinkedFileStatus status = reference.GetLinkedFileStatus();
            bool load = status != LinkedFileStatus.Unloaded && status != LinkedFileStatus.LocallyUnloaded;

            bool TrySetPath(Func<ModelPath> resolve, out string error)
            {
                try
                {
                    using (ModelPath path = resolve())
                    {
                        if (!(path is ServerPath) && (!(path is FilePath) || ResolveRelativeLink(null,
                            ModelPathUtils.ConvertModelPathToUserVisiblePath(path)) == null))
                        {
                            error = "нет пригодного абсолютного пути";
                            return false;
                        }

                        data.SetDesiredReferenceData(id, path, path is ServerPath ? PathType.Server : PathType.Absolute, load);
                    }
                    error = null;
                    return true;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException ||
                    ex is PathTooLongException || ex is Autodesk.Revit.Exceptions.ApplicationException)
                {
                    error = ex.Message;
                    return false;
                }
            }

            ModelPath ResolveFromHost()
            {
                using (ModelPath storedPath = reference.GetPath())
                {
                    if (storedPath == null)
                        return null;
                    string resolved = ResolveRelativeLink(host, ModelPathUtils.ConvertModelPathToUserVisiblePath(storedPath));
                    return resolved == null ? null : ModelPathUtils.ConvertUserVisiblePathToModelPath(resolved);
                }
            }

            string relativeError = null;
            if (host != null && TrySetPath(ResolveFromHost, out relativeError))
                return true;

            if (TrySetPath(reference.GetAbsolutePath, out string absoluteError))
            {
                if (relativeError != null)
                    log("Связь " + id + ": использован сохранённый абсолютный путь (" + relativeError + ").");
                return true;
            }

            log("Связь " + id + " (" + reference.ExternalFileReferenceType +
                "): не удалось восстановить путь во временной копии. Revit обработает сохранённую ссылку. " +
                string.Join("; ", new[] { relativeError, absoluteError }.Where(error => error != null)));
            return false;
        }

        internal static string ResolveRelativeLink(string host, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            try
            {
                if (ModelSources.IsServerPath(path))
                    return ModelSources.NormalizeServerPath(path);
                if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Uri.TryCreate(path, UriKind.Absolute, out Uri uri) || !uri.IsFile)
                        return null;
                    path = uri.LocalPath;
                }

                path = path.Replace('/', '\\');
                if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                    path = @"\\" + path.Substring(8);
                else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                    path = path.Substring(4);

                bool absolute = HasAbsoluteFilePath(path);
                int start = absolute && path[1] == ':' ? 2 : 0;
                if (path.IndexOfAny(new[] { '<', '>', '"', '|', '?', '*', ':' }, start) >= 0 ||
                    (!absolute && (Path.IsPathRooted(path) || !HasAbsoluteFilePath(host))))
                {
                    return null;
                }

                return Path.GetFullPath(absolute ? path : Path.Combine(Path.GetDirectoryName(host), path));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException ||
                ex is PathTooLongException || ex is FormatException)
            {
                return null;
            }
        }

        private static bool HasAbsoluteFilePath(string path) => !string.IsNullOrEmpty(path) &&
            (path.StartsWith(@"\\", StringComparison.Ordinal) || path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' &&
                (path[2] == '/' || path[2] == '\\'));

        internal Document Open(string path, bool workshared, Document[] alreadyOpen, bool isTemplate, out string openError,
            bool openAllWorksets = false)
        {
            var recovery = new RadialDimensionRecovery(settings.AllowRadialDimensionRemoval, log);
            var failures = new ProbeFailures();
            void OnOpenFailures(object sender, FailuresProcessingEventArgs args)
            {
                FailuresAccessor accessor = args.GetFailuresAccessor();
                Document affected = accessor.GetDocument();
                if (affected == null || alreadyOpen.Any(document => document.Equals(affected)))
                    return;

                // Detached documents can report an empty path during this synchronous open.
                bool canRecover = !isTemplate && !affected.IsLinked && (SamePath(affected.PathName, path) ||
                    (workshared && affected.IsDetached && string.IsNullOrEmpty(affected.PathName)));
                FailureProcessingResult outcome = canRecover
                    ? failures.PreprocessFailures(accessor, recovery.TryResolve)
                    : failures.PreprocessFailures(accessor);
                if (outcome != FailureProcessingResult.Continue)
                    args.SetProcessingResult(outcome);
            }

            using (ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path))
            using (var options = new OpenOptions { AllowOpeningLocalByWrongUser = workshared })
            {
                if (workshared)
                    options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                using (WorksetConfiguration configuration = GetWorksets(modelPath, workshared, isTemplate, openAllWorksets))
                {
                    if (configuration != null)
                        options.SetOpenWorksetsConfiguration(configuration);

                    application.FailuresProcessing += OnOpenFailures;
                    Document document;
                    try
                    {
                        document = application.OpenDocumentFile(modelPath, options);
                    }
                    catch (Exception ex) when (failures.Error != null)
                    {
                        throw new InvalidOperationException(failures.Error, ex);
                    }
                    finally
                    {
                        application.FailuresProcessing -= OnOpenFailures;
                    }
                    openError = failures.Error;
                    if (openError == null && workshared && document != null && document.IsWorkshared && !document.IsDetached)
                        openError = "Revit не подтвердил отсоединение временной копии от центральной модели.";
                    if (failures.WarningCount != 0)
                        log("Предупреждений Revit при открытии: " + failures.WarningCount + ".");
                    if (openError == null && recovery.ResolvedCount != 0)
                        log("Временная копия открыта после обработки ошибок радиальных размеров: " +
                            recovery.ResolvedCount + ".");
                    return document;
                }
            }
        }

        private WorksetConfiguration GetWorksets(ModelPath modelPath, bool workshared, bool isTemplate, bool openAllWorksets)
        {
            if (!workshared)
                return null;
            if (isTemplate)
                return new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets);
            if (openAllWorksets || settings.ClosedWorksetTokens.Length == 0)
                return new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets);

            IList<WorksetPreview> previews;
            try
            {
                previews = WorksharingUtils.GetUserWorksetInfo(modelPath);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "Не удалось прочитать рабочие наборы. " + ex.Message, ex);
            }

            var open = new List<WorksetId>();
            var closed = new List<string>();
            foreach (WorksetPreview workset in previews)
            {
                if (settings.CloseWorkset(workset.Name))
                    closed.Add(workset.Name);
                else
                    open.Add(workset.Id);
            }

            log(closed.Count == 0 ? "Совпадений для закрытия рабочих наборов нет."
                : "Закрываемые рабочие наборы: " + string.Join(", ", closed) + ".");
            var configuration = new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets);
            try
            {
                if (open.Count != 0)
                    configuration.Open(open);
                return configuration;
            }
            catch
            {
                configuration.Dispose();
                throw;
            }
        }

        internal bool HasClosedFilteredWorksets(Document document)
        {
            if (!document.IsWorkshared || settings.ClosedWorksetTokens.Length == 0)
                return false;
            using (var worksets = new FilteredWorksetCollector(document).OfKind(WorksetKind.UserWorkset))
                return worksets.Any(workset => !workset.IsOpen && settings.CloseWorkset(workset.Name));
        }

        internal static View3D FindExportView(Document document, string name)
        {
            using (var collector = new FilteredElementCollector(document).OfClass(typeof(View3D)))
                return ExportOptions.FindView(collector.Cast<View3D>().Where(view => !view.IsTemplate),
                    view => view.Name, name);
        }

        internal View3D PrepareExportView(Document document, View3D view)
        {
            bool createView = view == null;
            bool useTemplate = !string.IsNullOrEmpty(settings.TemplateName);
            if (!createView && !useTemplate)
                return view;

            View3D local = useTemplate ? FindTemplate(document) : null;
            if (!createView && local != null && view.ViewTemplateId == local.Id)
            {
                log("На виде уже назначен шаблон «" + local.Name + "».");
                return view;
            }

            View3D source = useTemplate && local == null ? GetExternalTemplate() : null;
            var failures = new ProbeFailures();
            using (var transaction = new Transaction(document, "Prepare NWC export view"))
            {
                StartViewTransaction(transaction, failures);

                View3D template = source == null ? local : CopyTemplate(source, document);
                if (createView)
                    view = CreateExportView(document, settings.ViewName);

                if (template != null)
                {
                    if (!view.IsValidViewTemplate(template.Id))
                        throw new InvalidOperationException("Шаблон «" + template.Name +
                            "» несовместим с видом «" + view.Name + "».");
                    view.ViewTemplateId = template.Id;
                }

                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException(failures.Error ?? "Подготовка 3D-вида была отменена Revit.");
                if (createView)
                    log("Во временной копии создан изометрический 3D-вид «" + view.Name + "».");
                if (template != null)
                    log("Назначен шаблон «" + template.Name + "». Источник: " +
                        (local != null ? "текущая модель" : settings.TemplateSource) + ".");
                if (failures.WarningCount > 0)
                    log("Предупреждений Revit при подготовке вида: " + failures.WarningCount + ".");
                return view;
            }
        }

        internal View3D PrepareDiagnosticView(Document document)
        {
            var failures = new ProbeFailures();
            using (var transaction = new Transaction(document, "Prepare diagnostic 3D view for NWC"))
            {
                StartViewTransaction(transaction, failures);
                View3D view = TemporaryProbeView.Create(document, null, application.Username);
                if (view == null)
                    throw new InvalidOperationException("В модели нет типа для резервного 3D-вида.");
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException(failures.Error ?? "Revit отменил подготовку резервного 3D-вида.");
                return view;
            }
        }

        private static void StartViewTransaction(Transaction transaction, ProbeFailures failures)
        {
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Revit не начал подготовку 3D-вида.");
            using (FailureHandlingOptions options = transaction.GetFailureHandlingOptions())
            {
                options.SetFailuresPreprocessor(failures);
                options.SetClearAfterRollback(true);
                options.SetForcedModalHandling(true);
                transaction.SetFailureHandlingOptions(options);
            }
        }

        private static View3D CreateExportView(Document document, string requestedName)
        {
            ViewFamilyType type;
            using (var collector = new FilteredElementCollector(document).OfClass(typeof(ViewFamilyType)))
            {
                type = collector.Cast<ViewFamilyType>().Where(item => item.ViewFamily == ViewFamily.ThreeDimensional)
                    .OrderBy(item => item.DefaultTemplateId != ElementId.InvalidElementId).FirstOrDefault();
            }
            if (type == null)
                throw new InvalidOperationException("В модели нет типа вида для создания 3D-вида.");

            string name;
            using (var collector = new FilteredElementCollector(document).OfClass(typeof(View)))
                name = ExportOptions.AvailableViewName(requestedName, collector.Cast<View>().Select(item => item.Name));

            View3D view = View3D.CreateIsometric(document, type.Id);
            view.Name = name;
            if (view.ViewTemplateId != ElementId.InvalidElementId)
                view.ViewTemplateId = ElementId.InvalidElementId;
            view.IsSectionBoxActive = false;
            view.CropBoxActive = false;
            return view;
        }

        private View3D FindTemplate(Document document)
        {
            using (var collector = new FilteredElementCollector(document).OfClass(typeof(View3D)))
                return collector.Cast<View3D>().FirstOrDefault(view => view.IsTemplate &&
                    string.Equals(view.Name.Trim(), settings.TemplateName, StringComparison.OrdinalIgnoreCase));
        }

        private View3D GetExternalTemplate()
        {
            if (externalTemplate != null)
                return externalTemplate;
            if (templateError != null)
                throw new InvalidOperationException(templateError);
            if (string.IsNullOrEmpty(settings.TemplateSource))
                throw new InvalidOperationException("В модели нет шаблона «" + settings.TemplateName +
                    "» и не указан RVT-источник.");

            try
            {
                log("Источник шаблона: " + settings.TemplateSource);
                Document[] open = OpenDocuments();
                templateDocument = open.FirstOrDefault(document => !document.IsLinked &&
                    SamePath(document.PathName, settings.TemplateSource));
                if (templateDocument == null)
                {
                    templateFolder = TemporaryExportFolder.ForModel();
                    string copy = CopyForExport(settings.TemplateSource, templateFolder, out bool workshared);
                    templateDocument = Open(copy, workshared, open, true, out string openError);
                    ownsTemplateDocument = templateDocument != null && !templateDocument.IsLinked &&
                        !open.Any(document => document.Equals(templateDocument));
                    if (openError != null)
                        throw new InvalidOperationException(openError);
                }

                externalTemplate = (templateDocument == null ? null : FindTemplate(templateDocument)) ??
                    throw new InvalidOperationException("3D-шаблон «" + settings.TemplateName + "» не найден.");
                return externalTemplate;
            }
            catch (Exception ex)
            {
                templateError = "Источник шаблона «" + settings.TemplateSource + "»: " + ex.Message;
                throw new InvalidOperationException(templateError, ex);
            }
        }

        private static View3D CopyTemplate(View3D source, Document destination)
        {
            using (var options = new CopyPasteOptions())
            {
                options.SetDuplicateTypeNamesHandler(new UseDestinationTypes());
                return ElementTransformUtils.CopyElements(source.Document, new[] { source.Id }, destination,
                        Transform.Identity, options).Select(id => destination.GetElement(id)).OfType<View3D>()
                    .FirstOrDefault(view => view.IsTemplate) ??
                    throw new InvalidOperationException("Revit не вернул скопированный 3D-шаблон.");
            }
        }

        internal string CloseTemplate()
        {
            string closeError = ownsTemplateDocument ? CloseWithoutSaving(templateDocument) : null;
            string cleanupError = templateFolder?.Cleanup(closeError);
            return closeError == null ? cleanupError : closeError + " " + cleanupError;
        }

        internal static string CloseWithoutSaving(Document document)
        {
            try
            {
                return !document.IsValidObject || document.Close(false) ? null : "Revit отказался закрыть RVT.";
            }
            catch (Exception ex)
            {
                return "Ошибка закрытия RVT: " + ex.Message;
            }
        }

        private static bool SamePath(string first, string second) =>
            !string.IsNullOrEmpty(first) && string.Equals(first.Replace('\\', '/'), second.Replace('\\', '/'),
                StringComparison.OrdinalIgnoreCase);

        private sealed class UseDestinationTypes : IDuplicateTypeNamesHandler
        {
            public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) =>
                DuplicateTypeAction.UseDestinationTypes;
        }
    }
}
