using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitNwcExportTool
{
    public sealed class SortExportsAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
    }
}
