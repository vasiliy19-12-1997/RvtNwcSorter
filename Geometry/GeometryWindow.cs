using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Autodesk.Revit.UI;

namespace RevitNwcExportTool.Geometry
{
    internal static class GeometryWindow
    {
        private static CheckWindow window;

        public static bool ActivateIfBusy()
        {
            if (window == null || !window.IsBusy)
                return false;

            Activate();
            return true;
        }

        public static void Show(UIApplication application, string source, string[] modelPaths)
        {
            if (window != null)
            {
                window.PrepareSource(source, modelPaths);
                Activate();
                return;
            }

            var handler = new BatchHandler(Dispatcher.CurrentDispatcher);
            try
            {
                handler.Initialize();
                var openedWindow = new CheckWindow(handler, application.Application.VersionNumber,
                    application.Application.Username);
                new WindowInteropHelper(openedWindow).Owner = application.MainWindowHandle;
                openedWindow.PrepareSource(source, modelPaths);
                openedWindow.Closed += (_, __) =>
                {
                    window = null;
                    handler.Dispose();
                };
                openedWindow.Show();
                window = openedWindow;
            }
            catch
            {
                handler.Dispose();
                throw;
            }
        }

        private static void Activate()
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
        }
    }
}
