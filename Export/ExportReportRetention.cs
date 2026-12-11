using System;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;

namespace RevitNwcExportTool.Export
{
    internal static class ExportReportRetention
    {
        private const string ReportSuffix = "_report.txt";
        private static readonly Regex ReportName = new Regex(
            @"\ABIM_ExportNWC_[0-9]{8}_[0-9]{6}_[0-9a-f]{8}_report\.txt\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string RemoveOlder(string currentReportPath)
        {
            string error = null;
            try
            {
                var current = new FileInfo(currentReportPath);
                if (!IsToolReport(current))
                    return null;

                DateTime completed = current.LastWriteTimeUtc;
                DirectoryInfo folder = current.Directory;
                foreach (FileInfo report in folder.EnumerateFiles("BIM_ExportNWC_*_report.txt",
                    SearchOption.TopDirectoryOnly))
                {
                    if (!ReportName.IsMatch(report.Name) ||
                        string.Equals(report.Name, current.Name, StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        if ((report.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;
                        DateTime written = report.LastWriteTimeUtc;
                        if (written > completed ||
                            (written == completed && StringComparer.OrdinalIgnoreCase.Compare(report.Name, current.Name) >= 0) ||
                            !IsToolReport(report))
                            continue;

                        string stem = report.Name.Substring(0, report.Name.Length - ReportSuffix.Length);
                        var log = new FileInfo(Path.Combine(folder.FullName, stem + ".log"));
                        if (log.Exists && (log.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;

                        // The live journal does not allow deletion while it is being written.
                        // If it is locked, keep its report for a later cleanup.
                        log.Delete();
                        report.Delete();
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
                    {
                        error = error ?? ex.Message;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                error = error ?? ex.Message;
            }
            return error == null ? null : "Не удалось удалить все старые отчёты. " + error;
        }

        private static bool IsToolReport(FileInfo file)
        {
            if (!ReportName.IsMatch(file.Name) || !file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
            using (StreamReader reader = file.OpenText())
                return string.Equals(reader.ReadLine(), ExportTimingReport.Header, StringComparison.Ordinal);
        }
    }
}
