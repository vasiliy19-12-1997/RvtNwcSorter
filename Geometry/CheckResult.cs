namespace RevitNwcExportTool.Geometry
{
    public enum CheckStatus
    {
        Pending,
        Running,
        HostGeometry,
        LinkedGeometry,
        Empty,
        ViewUnavailable,
        Error
    }

    internal sealed class CheckResult
    {
        public CheckResult(CheckStatus status, string viewName, string detail, bool stopBatch = false)
        {
            Status = status;
            ViewName = viewName;
            Detail = detail;
            StopBatch = stopBatch;
        }

        public CheckStatus Status { get; }
        public string ViewName { get; }
        public string Detail { get; }
        public bool StopBatch { get; }
    }
}
