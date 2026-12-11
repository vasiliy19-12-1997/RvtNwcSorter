using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RevitNwcExportTool.Geometry;

namespace RevitNwcExportTool.Export
{
    internal sealed class ExportOptions
    {
        internal const string DefaultView = "Navisworks";
        internal const string DefaultTemplate = "ExportViewTemplate";
        internal const string DefaultTemplateSource = "RSN://revit-201/01_BIM/ExportViewTemplate.rvt";
        internal const string DefaultWorksets = "связ, вязи, всп, спомогательные, скрыт, крыть, крытые, ормы, рунт, объем";

        internal string OutputFolder { get; set; }
        internal string ViewName { get; set; }
        internal string TemplateName { get; set; }
        internal string TemplateSource { get; set; }
        internal string[] ClosedWorksetTokens { get; set; }
        internal bool SharedCoordinates { get; set; }
        internal bool ExportLinks { get; set; }
        internal bool ExportRooms { get; set; }
        internal bool Fast { get; set; }
        internal bool CheckGeometry { get; set; }
        internal bool DiagnosticFallback { get; set; }
        internal bool AllowRadialDimensionRemoval { get; set; }
        internal bool Overwrite { get; set; }

        internal static string[] ParseWorksetTokens(string text) =>
            text.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(token => token.Trim()).Where(token => token.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        internal bool CloseWorkset(string name) =>
            ClosedWorksetTokens.Any(token => name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);

        internal static T FindView<T>(IEnumerable<T> views, Func<T, string> name, string target) where T : class
        {
            T exact = views.FirstOrDefault(view => string.Equals(name(view).Trim(), target,
                StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;

            T[] matches = views.Where(view => name(view).IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToArray();
            if (matches.Length > 1)
                throw new InvalidOperationException("Уточните имя 3D-вида. Найдены: " +
                    string.Join(", ", matches.Select(name)) + ".");
            return matches.FirstOrDefault();
        }

        internal static string AvailableViewName(string requested, IEnumerable<string> names)
        {
            var used = new HashSet<string>(names.Select(name => name.Trim()), StringComparer.OrdinalIgnoreCase);
            if (!used.Contains(requested))
                return requested;

            string candidate = requested + " (NWC)";
            for (int index = 2; used.Contains(candidate); index++)
                candidate = FormattableString.Invariant($"{requested} (NWC {index})");
            return candidate;
        }
    }

    internal sealed class ExportJob
    {
        internal string Source { get; }
        internal string Destination { get; }

        private ExportJob(string source, string destination)
        {
            Source = source;
            Destination = destination;
        }

        internal static ExportJob[] Plan(IEnumerable<string> models, string folder)
        {
            string[] paths = models.Select(ModelSources.NormalizeModelPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string Stem(string path) => Path.GetFileNameWithoutExtension(ModelSources.ModelName(path));
            var reserved = new HashSet<string>(paths.Select(Stem),
                StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var jobs = new List<ExportJob>();
            foreach (string model in paths)
            {
                string stem = Stem(model);
                string name = stem;
                if (!used.Add(name))
                {
                    for (int suffix = 2; ; suffix++)
                    {
                        name = FormattableString.Invariant($"{stem} ({suffix})");
                        if (!reserved.Contains(name) && used.Add(name))
                            break;
                    }
                }

                jobs.Add(new ExportJob(model, Path.Combine(folder, name + ".nwc")));
            }
            return jobs.ToArray();
        }
    }

    internal enum ExportStatus
    {
        Exported,
        Skipped,
        Error,
        Cancelled
    }

    internal sealed class ExportRow
    {
        internal ExportJob Job { get; }
        internal ExportStatus Status { get; }
        internal string Detail { get; }
        internal bool UsedDiagnosticView { get; }
        public TimeSpan? Elapsed { get; }
        public TimeSpan? NwcElapsed { get; }

        internal ExportRow(ExportJob job, ExportStatus status, string detail, TimeSpan? elapsed = null,
            TimeSpan? nwcElapsed = null, bool usedDiagnosticView = false)
        {
            Job = job;
            Status = status;
            Detail = detail;
            Elapsed = elapsed;
            NwcElapsed = nwcElapsed;
            UsedDiagnosticView = usedDiagnosticView;
        }

        public string Model => ModelSources.ModelName(Job.Source);
        public string Source => Job.Source;
        public string StatusLabel
        {
            get
            {
                switch (Status)
                {
                    case ExportStatus.Exported: return "Выгружено";
                    case ExportStatus.Skipped: return "Пропущено";
                    case ExportStatus.Error: return "Ошибка";
                    default: return "Прервано";
                }
            }
        }
        public string Result => Detail;
        public string Duration => ExportTimingReport.FormatTime(Elapsed);
        public string NwcDuration => ExportTimingReport.FormatTime(NwcElapsed);
    }
}
