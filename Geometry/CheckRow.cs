using System;
using System.ComponentModel;

namespace RevitNwcExportTool.Geometry
{
    internal sealed class CheckRow : INotifyPropertyChanged
    {
        private bool isChecked = true;

        public CheckRow(string path)
        {
            Path = path;
            Name = ModelSources.ModelName(path);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public string Path { get; }
        public string Name { get; }
        public string ViewName { get; private set; }
        public string Detail { get; private set; }
        public CheckStatus Status { get; private set; }
        public TimeSpan Elapsed { get; private set; }
        public string Duration => Elapsed == TimeSpan.Zero ? "" : Elapsed.TotalSeconds.ToString("0.0") + " с";

        public bool IsChecked
        {
            get => isChecked;
            set
            {
                if (isChecked == value)
                    return;
                isChecked = value;
                Changed(nameof(IsChecked));
            }
        }

        public string StatusText
        {
            get
            {
                switch (Status)
                {
                    case CheckStatus.Running: return "Проверяется…";
                    case CheckStatus.HostGeometry: return "Есть 3D";
                    case CheckStatus.LinkedGeometry: return "3D только в связях";
                    case CheckStatus.Empty: return "Нет 3D-поверхностей";
                    case CheckStatus.ViewUnavailable: return "3D-вид недоступен";
                    case CheckStatus.Error: return "Ошибка проверки";
                    default: return "Ожидает проверки";
                }
            }
        }

        public void SetResult(CheckResult result, TimeSpan elapsed)
        {
            Status = result.Status;
            ViewName = result.ViewName;
            Detail = result.Detail;
            Elapsed = elapsed;
            Changed(nameof(Status));
            Changed(nameof(StatusText));
            Changed(nameof(ViewName));
            Changed(nameof(Detail));
            Changed(nameof(Duration));
        }

        private void Changed(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
