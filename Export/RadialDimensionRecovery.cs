using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitNwcExportTool.Export
{
    internal sealed class RadialDimensionRecovery
    {
        private readonly bool allowRemoval;
        private readonly Action<string> log;
        private readonly HashSet<ElementId> deletionAttempts = new HashSet<ElementId>();

        internal RadialDimensionRecovery(bool allowRemoval, Action<string> log)
        {
            this.allowRemoval = allowRemoval;
            this.log = log;
        }

        internal int ResolvedCount { get; private set; }

        internal bool TryResolve(FailuresAccessor accessor, FailureMessageAccessor failure)
        {
            if (failure.GetFailureDefinitionId() != BuiltInFailures.DimensionFailures.RadialDimensionCannotProjectToArc)
                return false;

            if (!allowRemoval)
            {
                log("Для повторной выгрузки включите «Удалять повреждённые радиальные размеры в копии».");
                return false;
            }

            const FailureResolutionType resolution = FailureResolutionType.DeleteElements;
            try
            {
                if (failure.HasResolutionOfType(resolution) &&
                    !accessor.GetAttemptedResolutionTypes(failure).Contains(resolution) &&
                    accessor.IsFailureResolutionPermitted(failure, resolution))
                {
                    string ids = string.Join<ElementId>(", ", failure.GetFailingElementIds());
                    failure.SetCurrentResolutionType(resolution);
                    accessor.ResolveFailure(failure);
                    ResolvedCount++;
                    log("Revit применил удаление дефектного радиального размера во временной копии. ID: " + ids + ".");
                    return true;
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                log("Штатное разрешение ошибки радиального размера недоступно: " + ex.Message);
            }

            try
            {
                Document document = accessor.GetDocument();
                ElementId[] radialIds = failure.GetFailingElementIds().Distinct().Where(id =>
                    !deletionAttempts.Contains(id) && document.GetElement(id) is Dimension dimension &&
                    dimension.DimensionType?.StyleType == DimensionStyleType.Radial).ToArray();
                if (radialIds.Length == 0 || !accessor.IsElementsDeletionPermitted(radialIds))
                    return false;

                deletionAttempts.UnionWith(radialIds);
                accessor.DeleteElements(radialIds);
                ResolvedCount++;
                log("Во временной копии удалены дефектные радиальные размеры. ID: " +
                    string.Join<ElementId>(", ", radialIds) + ".");
                return true;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                log("Revit не смог удалить дефектный радиальный размер из временной копии: " + ex.Message);
                return false;
            }
        }
    }
}
