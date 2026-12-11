using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevitNwcExportTool.Geometry
{
    internal static class ModelReport
    {
        internal const string ExportPathsHeader = "Пути RVT со статусом «Есть 3D»";
        private static readonly Regex ReportLine = new Regex(
            @"^(?:""(?<path>[^""]+\.rvt)""|(?<path>[^""]+?\.rvt)(?=\s*$|\t|\s*[–—|;,]|\s+-|-\s|\s+NWC\b))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly char[] PathSeparators = { '\\', '/' };
        private static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();

        public static string[] ReadNames(string report)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = new StringReader(report))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    Match match = ReportLine.Match(line.TrimStart().TrimStart('\uFEFF').TrimStart());
                    if (!match.Success)
                        continue;

                    string path = match.Groups["path"].Value;
                    string name = path.Substring(path.LastIndexOfAny(PathSeparators) + 1).Trim();
                    if (name.Length > ".rvt".Length && name.IndexOfAny(InvalidNameCharacters) < 0 && seen.Add(name))
                        names.Add(name);
                }
            }

            return names.ToArray();
        }

        public static string[] MatchPaths(IEnumerable<string> names, IEnumerable<string> folderPaths,
            out string[] unmatched)
        {
            var byName = folderPaths.Distinct(StringComparer.Ordinal).ToLookup(
                ModelSources.ModelName, StringComparer.OrdinalIgnoreCase);
            var paths = new List<string>();
            var missingNames = new List<string>();
            foreach (string name in names)
            {
                string[] matches = byName[name].Take(2).ToArray();
                if (matches.Length == 1)
                    paths.Add(matches[0]);
                else
                    missingNames.Add(name);
            }

            unmatched = missingNames.ToArray();
            return paths.ToArray();
        }

        internal static string[] ReadExportPaths(string text, out int invalidLines)
        {
            string[] lines = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim().TrimStart('\uFEFF').Trim())
                .Where(line => line.Length > 0).ToArray();
            int header = Array.FindIndex(lines, line => string.Equals(line, ExportPathsHeader, StringComparison.Ordinal));
            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            invalidLines = 0;
            foreach (string line in lines.Skip(header + 1))
            {
                string entry = line.Length >= 2 && line[0] == '"' && line[line.Length - 1] == '"'
                    ? line.Substring(1, line.Length - 2) : line;
                try
                {
                    string path = ModelSources.NormalizeModelPath(entry);
                    if (seen.Add(path))
                        paths.Add(path);
                }
                catch (Exception ex) when (ex is FormatException || ex is ArgumentException ||
                    ex is NotSupportedException || ex is PathTooLongException)
                {
                    invalidLines++;
                }
            }
            return paths.ToArray();
        }
    }
}
