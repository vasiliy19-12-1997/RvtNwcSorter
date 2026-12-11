using System;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitNwcExportTool.Geometry
{
    internal static class TemporaryProbeView
    {
        public const string Label = "Временный 3D";

        public static View3D Create(Document document, string requestedView, string currentUser)
        {
            View3D source;
            using (var collector = new FilteredElementCollector(document))
            {
                var views = collector.OfClass(typeof(View3D)).Cast<View3D>()
                    .Where(view => !view.IsTemplate).ToArray();
                source = ViewChoice.Find(views, view => view.Name, view => view.IsPerspective,
                    requestedView, currentUser);
            }

            ElementId preferredType = source?.GetTypeId() ?? ElementId.InvalidElementId;
            ViewFamilyType type;
            using (var collector = new FilteredElementCollector(document))
            {
                type = collector.OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .Where(item => item.ViewFamily == ViewFamily.ThreeDimensional)
                    .OrderBy(item => item.DefaultTemplateId != ElementId.InvalidElementId)
                    .ThenBy(item => item.Id != preferredType)
                    .FirstOrDefault();
            }
            if (type == null)
                return null;

            View3D view3D = View3D.CreateIsometric(document, type.Id);
            view3D.ViewTemplateId = ElementId.InvalidElementId;
            if (source != null && string.Equals(source.Name, requestedView?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                using (ViewOrientation3D orientation = source.GetOrientation())
                    view3D.SetOrientation(orientation);
            }
            RemoveVisibilityLimits(document, view3D);
            return view3D;
        }

        private static void RemoveVisibilityLimits(Document document, View3D view)
        {
            view.IsSectionBoxActive = false;
            view.CropBoxActive = false;
            view.CropBoxVisible = false;
            TurnOff(view, BuiltInParameter.VIEWER_BOUND_ACTIVE_FAR);
            TurnOff(view, BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
            TurnOff(view, BuiltInParameter.VIEW_BACK_CLIPPING);

            view.Discipline = ViewDiscipline.Coordination;
            view.DetailLevel = ViewDetailLevel.Fine;
            view.DisplayStyle = DisplayStyle.FlatColors;
            view.PartsVisibility = PartsVisibility.ShowPartsAndOriginal;
            view.AreModelCategoriesHidden = false;
            view.AreAnnotationCategoriesHidden = false;
            view.AreAnalyticalModelCategoriesHidden = false;
            view.AreImportCategoriesHidden = false;
            view.ArePointCloudsHidden = false;

            foreach (ElementId filter in view.GetFilters())
                view.RemoveFilter(filter);
            foreach (Category category in document.Settings.Categories)
                ShowCategory(view, category);

            if (!document.IsWorkshared)
                return;
            using (var worksets = new FilteredWorksetCollector(document).OfKind(WorksetKind.UserWorkset))
            {
                foreach (Workset workset in worksets)
                {
                    if (view.GetWorksetVisibility(workset.Id) != WorksetVisibility.Visible)
                        view.SetWorksetVisibility(workset.Id, WorksetVisibility.Visible);
                }
            }
        }

        private static void TurnOff(View3D view, BuiltInParameter parameterId)
        {
            Parameter parameter = view.get_Parameter(parameterId);
            if (parameter != null && !parameter.IsReadOnly && parameter.StorageType == StorageType.Integer &&
                parameter.AsInteger() != 0)
            {
                parameter.Set(0);
            }
        }

        private static void ShowCategory(View3D view, Category category)
        {
            if (view.CanCategoryBeHidden(category.Id) && view.GetCategoryHidden(category.Id))
                view.SetCategoryHidden(category.Id, false);

            CategoryNameMap children = category.SubCategories;
            if (children != null)
                foreach (Category child in children)
                    ShowCategory(view, child);
        }
    }
}
