using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RevitNwcExportTool.Export
{
    internal static class ExportTimingReport
    {
        internal const string Header = "Пакетный экспорт NWC";

        internal static string FormatTime(TimeSpan? time)
        {
            if (!time.HasValue)
                return "—";

            TimeSpan duration = time.Value;
            return FormattableString.Invariant(
                $"{(long)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}.{duration.Milliseconds:000}");
        }

        internal static string Summary(ExportRow[] rows, TimeSpan elapsed) =>
            $"Выгружено {Count(rows, ExportStatus.Exported)} из {rows.Length}   " +
            $"Пропущено {Count(rows, ExportStatus.Skipped)}   Ошибок {Count(rows, ExportStatus.Error)}   " +
            $"Прервано {Count(rows, ExportStatus.Cancelled)}   Время пакета {FormatTime(elapsed)}";

        internal static string Save(string logPath, ExportRow[] rows, TimeSpan elapsed, string stopReason,
            Action<string> log = null)
        {
            string path = Path.ChangeExtension(logPath, null) + "_report.txt";
            TemporaryExportFolder staging = TemporaryExportFolder.ForOutput(Path.GetDirectoryName(path));
            try
            {
                string candidate = Path.Combine(staging.DirectoryPath, Path.GetFileName(path));
                File.WriteAllText(candidate, Create(rows, elapsed, stopReason), new UTF8Encoding(true));
                File.Move(candidate, path);
                return path;
            }
            finally
            {
                string cleanupError = staging.Cleanup();
                if (cleanupError != null)
                    log?.Invoke(cleanupError);
            }
        }

        internal static string Create(ExportRow[] rows, TimeSpan elapsed, string stopReason)
        {
            var report = new StringBuilder()
                .AppendLine(Header)
                .AppendLine(Summary(rows, elapsed));
            if (!string.IsNullOrEmpty(stopReason))
                report.AppendLine(SingleLine(stopReason));

            // List the output file for duplicate RVT names so both rows can be identified without long paths.
            var duplicates = new HashSet<string>(rows.GroupBy(row => row.Model, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.OrdinalIgnoreCase);
            string Label(ExportRow row) => duplicates.Contains(row.Model)
                ? row.Model + " → " + Path.GetFileName(row.Job.Destination) : row.Model;

            ExportRow[] slowest = rows.Where(row => row.Status == ExportStatus.Exported && row.NwcElapsed.HasValue)
                .OrderByDescending(row => row.NwcElapsed)
                .ThenBy(row => row.Model, StringComparer.OrdinalIgnoreCase)
                .Take(5).ToArray();
            if (slowest.Length > 0)
            {
                report.AppendLine().AppendLine("Самые долгие выгрузки NWC");
                foreach (ExportRow row in slowest)
                    report.AppendLine(row.NwcDuration + "  " + Label(row));
            }

            report.AppendLine().AppendLine("  Экспорт NWC | Всего на RVT | Статус     | Модель");
            foreach (ExportRow row in rows)
            {
                string note = row.UsedDiagnosticView ? " [резервный 3D без шаблона]" : "";
                report.AppendLine($"{row.NwcDuration,13} | {row.Duration,12} | {row.StatusLabel,-10} | {Label(row)}{note}");
            }

            return report.ToString();
        }

        private static int Count(ExportRow[] rows, ExportStatus status) => rows.Count(row => row.Status == status);

        private static string SingleLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');
    }
}
