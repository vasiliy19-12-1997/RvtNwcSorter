using System;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace RevitNwcExportTool.Export
{
    internal static class ExportTheme
    {
        private const string RegistryKey = @"HKEY_CURRENT_USER\Software\RevitNwcExportTool";
        private const string PreferenceName = "DarkExportTheme";
        private static bool? preference;

        internal static bool DarkPreference
        {
            get
            {
                if (!preference.HasValue)
                {
                    try
                    {
                        preference = Equals(Registry.GetValue(RegistryKey, PreferenceName, 0), 1);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
                    {
                        preference = false;
                    }
                }
                return preference.Value;
            }
        }

        internal static void Save(bool dark)
        {
            preference = dark;
            try
            {
                Registry.SetValue(RegistryKey, PreferenceName, dark ? 1 : 0, RegistryValueKind.DWord);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                // Keep the theme active for this session if the user registry is unavailable.
            }
        }

        internal static void Apply(Window window, bool dark)
        {
            ResourceDictionary resources = window.Resources;
            if (!resources.Contains("Export.Window"))
            {
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/RevitNwcExportTool;component/Export/ExportTheme.xaml", UriKind.Relative)
                });
            }

            void Set(string name, string color)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
                brush.Freeze();
                resources["Export." + name] = brush;
            }

            Set("Window", dark ? "#171C24" : "#F2F5F9");
            Set("Surface", dark ? "#212936" : "#FFFFFF");
            Set("Button", dark ? "#2B3545" : "#F9FBFF");
            Set("Hover", dark ? "#3A4960" : "#E4ECF8");
            Set("Pressed", dark ? "#344158" : "#CEDDF2");
            Set("Border", dark ? "#566782" : "#8799B1");
            Set("GridLine", dark ? "#364257" : "#D5DEE9");
            Set("Text", dark ? "#EDF3FC" : "#172334");
            Set("Error", dark ? "#FFAAA8" : "#902923");
            Set("Accent", dark ? "#7EB2F5" : "#245FAA");
            Set("Primary", "#245FAA");
            Set("Selected", dark ? "#2B4C75" : "#D8E9FC");
            Set("PrimaryText", "#FFFFFF");

            resources[SystemColors.ControlTextBrushKey] = resources["Export.Text"];
            resources[SystemColors.WindowTextBrushKey] = resources["Export.Text"];
            resources[SystemColors.HighlightBrushKey] = resources["Export.Selected"];
            resources[SystemColors.HighlightTextBrushKey] = resources["Export.Text"];
            resources[SystemColors.InactiveSelectionHighlightBrushKey] = resources["Export.Selected"];
            resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = resources["Export.Text"];
            window.SetResourceReference(Control.BackgroundProperty, "Export.Window");
            window.SetResourceReference(Control.ForegroundProperty, "Export.Text");
        }
    }
}
