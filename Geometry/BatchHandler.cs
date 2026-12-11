using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Threading;
using Autodesk.Revit.UI;

namespace RevitNwcExportTool.Geometry
{
    internal sealed class BatchHandler : IExternalEventHandler, ICheckBatch, IDisposable
    {
        private readonly Dispatcher dispatcher;
        private ExternalEvent externalEvent;
        private Queue<CheckRow> queue;
        private string viewName;
        private bool stopRequested;

        public BatchHandler(Dispatcher dispatcher)
        {
            this.dispatcher = dispatcher;
        }

        public event Action<string, int> Progress;
        public event Action<string> Finished;

        public void Initialize() => externalEvent = ExternalEvent.Create(this);

        public void Start(IEnumerable<CheckRow> rows, string requestedView)
        {
            queue = new Queue<CheckRow>(rows);
            viewName = requestedView;
            stopRequested = false;
            foreach (CheckRow row in queue)
                row.SetResult(new CheckResult(CheckStatus.Pending, null, null), TimeSpan.Zero);

            DispatchNext();
        }

        public void RequestStop() => stopRequested = true;

        public string GetName() => "Revit 3D View Geometry Check";

        public void Execute(UIApplication application)
        {
            if (queue == null)
                return;
            if (stopRequested)
            {
                dispatcher.BeginInvoke(DispatcherPriority.Background,
                    new Action(() => Finish("Проверка остановлена.")));
                return;
            }

            CheckRow row = queue.Dequeue();
            row.SetResult(new CheckResult(CheckStatus.Running, null, "Revit проверяет модель…"), TimeSpan.Zero);
            var timer = Stopwatch.StartNew();
            CheckResult result = GeometryChecker.Check(application.Application, row.Path, viewName);
            row.SetResult(result, timer.Elapsed);

            // Return to Revit before raising the event for the next model.
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (result.StopBatch)
                    Finish("Пакет остановлен из-за ошибки отката или закрытия модели.");
                else
                    DispatchNext();
            }));
        }

        public void Dispose()
        {
            queue = null;
            externalEvent?.Dispose();
            externalEvent = null;
        }

        private void DispatchNext()
        {
            if (queue == null)
                return;
            if (queue.Count == 0)
            {
                Finish("Проверка завершена.");
                return;
            }

            if (stopRequested)
            {
                Finish("Проверка остановлена.");
                return;
            }

            Progress?.Invoke(queue.Peek().Name, queue.Count);
            try
            {
                ExternalEventRequest response = externalEvent.Raise();
                if (response != ExternalEventRequest.Accepted && response != ExternalEventRequest.Pending)
                    Finish("Revit не принял запрос (" + response + "). Повторите проверку.");
            }
            catch (Exception ex)
            {
                Finish("Не удалось запустить проверку: " + ex.Message);
            }
        }

        private void Finish(string message)
        {
            queue = null;
            Finished?.Invoke(message);
        }
    }
}
