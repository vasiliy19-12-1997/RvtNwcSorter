using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace RevitNwcExportTool
{
    internal sealed class FolderHistory
    {
        internal const string SorterRoot = "LastSorterRoot";
        internal const string ExportSource = "LastExportSource";
        internal const string ExportDestination = "LastExportDestination";
        private readonly Dictionary<string, string> paths = new Dictionary<string, string>();
        private readonly string settingsFolder;

        internal FolderHistory() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RevitNwcExportTool", "FolderHistory"))
        {
        }

        internal FolderHistory(string settingsFolder)
        {
            this.settingsFolder = settingsFolder;
            if (settingsFolder == null)
                return;

            foreach (string name in new[] { SorterRoot, ExportSource, ExportDestination })
            {
                try
                {
                    string file = SettingsFile(name);
                    if (File.Exists(file))
                        paths[name] = File.ReadAllText(file);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
                {
                    // The window can still remember a folder for the current session.
                }
            }
        }

        internal string Get(string name) => paths.TryGetValue(name, out string value) ? value : "";

        internal void Remember(string name, string directory)
        {
            string path = (directory ?? "").Trim().Trim('"');
            if (string.Equals(Get(name), path, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path))
                return;

            try { path = Path.GetFullPath(path); }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is NotSupportedException)
            {
                return;
            }
            paths[name] = path;
            if (settingsFolder == null)
                return;

            string file = SettingsFile(name);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(settingsFolder);
                File.WriteAllText(temporary, path);
                try { File.Move(temporary, file); }
                catch (IOException) when (File.Exists(file)) { File.Replace(temporary, file, null); }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                // Keep the validated folder in memory if the profile folder is unavailable.
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException) { }
            }
        }

        private string SettingsFile(string name) => Path.Combine(settingsFolder, name + ".txt");
    }
}
