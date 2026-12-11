using Autodesk.Revit.DB;

namespace RevitNwcExportTool.Geometry
{
    internal static class ModelMeshRules
    {
        public static bool IsPhysicalCategory(long categoryId, bool isModelCategory)
        {
            if (!isModelCategory)
                return false;

            switch (categoryId)
            {
                case (long)BuiltInCategory.OST_VolumeOfInterest:
                case (long)BuiltInCategory.OST_Grids:
                case (long)BuiltInCategory.OST_Levels:
                case (long)BuiltInCategory.OST_CLines:
                case (long)BuiltInCategory.OST_SectionBox:
                case (long)BuiltInCategory.OST_Cameras:
                case (long)BuiltInCategory.OST_ReferencePoints:
                case (long)BuiltInCategory.OST_ProjectBasePoint:
                case (long)BuiltInCategory.OST_SharedBasePoint:
                case (long)BuiltInCategory.OST_RvtLinks:
                    return false;
                default:
                    return true;
            }
        }
    }
}
