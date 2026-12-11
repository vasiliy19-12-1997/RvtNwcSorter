using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitNwcExportTool.Geometry
{
    internal static class ViewChoice
    {
        private static readonly string[] BasicNames = { "3D", "3Д" };

        public static T Find<T>(IReadOnlyList<T> views, Func<T, string> name,
            Func<T, bool> isPerspective, string requestedName, string currentUser) where T : class
        {
            if (!string.IsNullOrWhiteSpace(requestedName))
            {
                T requested = FindNamed(views, name, requestedName.Trim());
                if (requested != null && !isPerspective(requested))
                    return requested;
            }

            T[] orthographic = views.Where(view => !isPerspective(view)).ToArray();
            foreach (string basicName in BasicNames)
            {
                T match = FindNamed(orthographic, name, "{" + basicName + "}");
                if (match != null)
                    return match;
            }

            if (!string.IsNullOrWhiteSpace(currentUser))
            {
                foreach (string basicName in BasicNames)
                {
                    T match = FindNamed(orthographic, name, "{" + basicName + " - " + currentUser.Trim() + "}");
                    if (match != null)
                        return match;
                }
            }

            T[] personal = orthographic.Where(view => IsPersonalDefault(name(view))).Take(2).ToArray();
            if (personal.Length == 1)
                return personal[0];

            return orthographic.FirstOrDefault();
        }

        private static bool IsPersonalDefault(string name)
        {
            return name.EndsWith("}", StringComparison.Ordinal) &&
                BasicNames.Any(basic => name.Length > basic.Length + 5 &&
                    name.StartsWith("{" + basic + " - ", StringComparison.OrdinalIgnoreCase));
        }

        private static T FindNamed<T>(IEnumerable<T> views, Func<T, string> name, string requestedName)
        {
            return views.FirstOrDefault(view =>
                string.Equals(name(view), requestedName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
