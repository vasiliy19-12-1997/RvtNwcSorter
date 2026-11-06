using System;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtNwcSorter
{
    [Transaction(TransactionMode.Manual)]
    public sealed class SortExports : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            using (var form = new SorterForm())
                form.ShowDialog(new RevitWindow(commandData.Application.MainWindowHandle));

            return Result.Succeeded;
        }

        private sealed class RevitWindow : IWin32Window
        {
            public IntPtr Handle { get; private set; }

            internal RevitWindow(IntPtr handle)
            {
                Handle = handle;
            }
        }
    }
}
