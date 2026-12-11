using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RevitNwcExportTool.Export
{
    internal sealed class ExportProgress : IDisposable
    {
        private readonly Thread uiThread;
        private readonly int total;
        private readonly bool darkTheme;
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private Snapshot snapshot = new Snapshot(0, "", "Подготовка");
        private volatile bool stopping;
        private volatile bool finished;
        private volatile string uiError;

        internal ExportProgress(int total, bool darkTheme)
        {
            this.total = total;
            this.darkTheme = darkTheme;
            // The thread only owns UI and a stop flag. Revit calls remain in the external command.
            uiThread = new Thread(Show) { IsBackground = true, Name = "NWC export progress" };
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
        }

        internal bool Stopping => stopping;
        internal string UiError => uiError;

        internal void CheckStop()
        {
            if (stopping)
                throw new OperationCanceledException();
        }

        internal void Update(int completed, string file, string stage) =>
            Volatile.Write(ref snapshot, new Snapshot(completed, file, stage));

        public void Dispose()
        {
            finished = true;
            uiThread.Join(500);
        }

        private void Show()
        {
            try
            {
                if (finished)
                    return;
                var heading = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold };
                var file = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 7, 0, 4) };
                var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
                var bar = new ProgressBar { Height = 7, Maximum = total, Margin = new Thickness(0, 6, 0, 10) };
                var timerText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                var stop = new Button { Content = "Остановить", Padding = new Thickness(14, 5, 14, 5) };
                stop.Click += (_, __) => stopping = true;

                var footer = new DockPanel();
                DockPanel.SetDock(stop, Dock.Right);
                footer.Children.Add(stop);
                footer.Children.Add(timerText);
                var layout = new StackPanel { Margin = new Thickness(18) };
                foreach (UIElement element in new UIElement[] { heading, file, status, bar, footer })
                    layout.Children.Add(element);

                var window = new Window
                {
                    Title = "Пакетный экспорт NWC",
                    Width = 475,
                    SizeToContent = SizeToContent.Height,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ResizeMode = ResizeMode.CanMinimize,
                    ShowActivated = false,
                    Topmost = true,
                    FontSize = 13,
                    Content = layout
                };
                ExportTheme.Apply(window, darkTheme);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                void UpdateUi()
                {
                    if (finished)
                    {
                        window.Close();
                        return;
                    }

                    Snapshot state = Volatile.Read(ref snapshot);
                    heading.Text = state.File.Length == 0 ? state.Stage : $"Модель {state.Completed + 1} из {total}";
                    file.Text = state.File;
                    status.Text = stopping ? "Остановка после текущей операции Revit. " + state.Stage :
                        state.File.Length == 0 ? "" : state.Stage;
                    bar.Value = state.Completed;
                    TimeSpan duration = elapsed.Elapsed;
                    timerText.Text = FormattableString.Invariant(
                        $"Прошло {(long)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}");
                    stop.IsEnabled = !stopping;
                }

                timer.Tick += (_, __) => UpdateUi();
                window.Closing += (_, args) =>
                {
                    if (!finished)
                    {
                        stopping = true;
                        args.Cancel = true;
                    }
                };
                window.Closed += (_, __) =>
                {
                    timer.Stop();
                    Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                };
                window.Show();
                timer.Start();
                UpdateUi();
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                uiError = ex.Message;
            }
        }

        private sealed class Snapshot
        {
            internal int Completed { get; }
            internal string File { get; }
            internal string Stage { get; }

            internal Snapshot(int completed, string file, string stage)
            {
                Completed = completed;
                File = file;
                Stage = stage;
            }
        }
    }
}
