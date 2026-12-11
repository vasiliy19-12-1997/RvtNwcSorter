using System;
using Autodesk.Revit.DB;

namespace RevitNwcExportTool.Geometry
{
    internal sealed class ProbeFailures : IFailuresPreprocessor
    {
        public int WarningCount { get; private set; }
        public string Error { get; private set; }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor) => PreprocessFailures(accessor, null);

        internal FailureProcessingResult PreprocessFailures(FailuresAccessor accessor,
            Func<FailuresAccessor, FailureMessageAccessor, bool> tryResolveError)
        {
            bool hasError = false;
            bool resolved = false;
            foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
            {
                FailureSeverity severity = failure.GetSeverity();
                if (severity == FailureSeverity.Warning)
                {
                    accessor.DeleteWarning(failure);
                    WarningCount++;
                }
                else if (severity == FailureSeverity.Error || severity == FailureSeverity.DocumentCorruption)
                {
                    if (severity == FailureSeverity.Error && tryResolveError?.Invoke(accessor, failure) == true)
                    {
                        resolved = true;
                        continue;
                    }
                    hasError = true;
                    if (Error == null)
                    {
                        string description = failure.GetDescriptionText();
                        Error = string.IsNullOrWhiteSpace(description) ? "Revit сообщил об ошибке." : description;
                    }
                }
            }

            if (!hasError)
                return resolved ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue;

            using (FailureHandlingOptions options = accessor.GetFailureHandlingOptions())
                accessor.SetFailureHandlingOptions(options.SetClearAfterRollback(true));
            return FailureProcessingResult.ProceedWithRollBack;
        }
    }
}
