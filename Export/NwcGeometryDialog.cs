using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RevitNwcExportTool.Export
{
    internal sealed class NwcGeometryDialog : IDisposable
    {
        private const uint WmGetText = 0x000D;
        private const uint WmCommand = 0x0111;
        private const uint BmClick = 0x00F5;
        private const uint AbortIfHung = 0x0002;
        private readonly uint processId = GetCurrentProcessId();
        private readonly object gate = new object();
        private readonly Timer timer;
        private readonly WindowProc visitWindow;
        private volatile bool active = true;
        private bool dismissed;
        private volatile string callbackError;
        private int scanning;

        internal string CallbackError => callbackError;
        internal bool Dismissed
        {
            get { lock (gate) return dismissed; }
        }

        internal NwcGeometryDialog()
        {
            visitWindow = InspectWindow;
            // The Revit API stays on its command thread. Only the Windows dialog is observed here.
            timer = new Timer(Scan, null, 0, 100);
        }

        public void Dispose()
        {
            lock (gate)
                active = false;
            timer.Dispose();
        }

        internal static bool IsNoGeometryMessage(string text) => !string.IsNullOrEmpty(text) &&
            (text.IndexOf("не найдена подходящая геометрия", StringComparison.OrdinalIgnoreCase) >= 0 ||
             text.IndexOf("no suitable geometry found", StringComparison.OrdinalIgnoreCase) >= 0);

        internal static bool IsTarget(string caption, string text) => IsNwcCaption(caption) && IsNoGeometryMessage(text);

        private static bool IsNwcCaption(string caption) => caption != null &&
            caption.IndexOf("Navisworks NWC", StringComparison.OrdinalIgnoreCase) >= 0;

        private void Scan(object state)
        {
            if (!active || Interlocked.Exchange(ref scanning, 1) != 0)
                return;
            try { EnumWindows(visitWindow, IntPtr.Zero); }
            catch (Exception ex) { callbackError = ex.Message; }
            finally { Volatile.Write(ref scanning, 0); }
        }

        private bool InspectWindow(IntPtr window, IntPtr data)
        {
            if (!active)
                return false;
            try
            {
                GetWindowThreadProcessId(window, out uint windowProcess);
                if (windowProcess == processId && IsWindowVisible(window))
                    Dismiss(window);
            }
            catch (Exception ex)
            {
                callbackError = ex.Message;
            }
            return true;
        }

        private void Dismiss(IntPtr window)
        {
            var className = new StringBuilder(32);
            if (GetClassNameW(window, className, className.Capacity) == 0 || className.ToString() != "#32770")
                return;
            string caption = ReadText(window);
            if (!IsNwcCaption(caption))
                return;

            bool matchingText = false;
            IntPtr accept = IntPtr.Zero;
            EnumChildWindows(window, (child, data) =>
            {
                try
                {
                    className.Clear();
                    GetClassNameW(child, className, className.Capacity);
                    string childClass = className.ToString();
                    if (childClass == "Static")
                        matchingText |= IsNoGeometryMessage(ReadText(child));
                    else if (childClass == "Button")
                    {
                        string label = ReadText(child).Replace("&", "").Trim();
                        if (string.Equals(label, "OK", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(label, "ОК", StringComparison.OrdinalIgnoreCase))
                        {
                            accept = child;
                        }
                    }
                }
                catch (Exception ex) { callbackError = ex.Message; }
                return active && (!matchingText || accept == IntPtr.Zero);
            }, IntPtr.Zero);

            if (!matchingText || accept == IntPtr.Zero)
                return;

            int command = GetDlgCtrlID(accept);
            lock (gate)
            {
                if (!active)
                    return;
                dismissed |= command == 0
                    ? PostMessageW(accept, BmClick, IntPtr.Zero, IntPtr.Zero)
                    : PostMessageW(window, WmCommand, (IntPtr)(command & 0xFFFF), accept);
            }
        }

        private static string ReadText(IntPtr window)
        {
            var text = new StringBuilder(1024);
            return SendMessageTimeoutW(window, WmGetText, (UIntPtr)text.Capacity, text, AbortIfHung, 100, out _) !=
                IntPtr.Zero ? text.ToString() : "";
        }

        private delegate bool WindowProc(IntPtr window, IntPtr data);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(WindowProc callback, IntPtr data);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr window, WindowProc callback, IntPtr data);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetClassNameW(IntPtr window, StringBuilder name, int capacity);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, UIntPtr wParam,
            StringBuilder buffer, uint flags, uint timeout, out UIntPtr result);

        [DllImport("user32.dll")]
        private static extern int GetDlgCtrlID(IntPtr window);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessageW(IntPtr window, uint message, IntPtr parameter, IntPtr data);
    }
}
