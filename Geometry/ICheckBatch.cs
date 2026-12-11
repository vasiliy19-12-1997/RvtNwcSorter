using System;
using System.Collections.Generic;

namespace RevitNwcExportTool.Geometry
{
    internal interface ICheckBatch
    {
        event Action<string, int> Progress;
        event Action<string> Finished;
        void Start(IEnumerable<CheckRow> rows, string requestedView);
        void RequestStop();
    }
}
