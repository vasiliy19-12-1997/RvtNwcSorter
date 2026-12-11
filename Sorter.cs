using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace RevitNwcExportTool
{
    public sealed class SortEntry
    {
        public string Source { get; private set; }
        public string Folder { get; private set; }
        public string Status { get; private set; }
        public bool Ready { get; private set; }

        internal SortEntry(string source, string folder, string status, bool ready)
        {
            Source = source;
            Folder = folder;
            Status = status;
            Ready = ready;
        }
    }

    internal sealed class NwcIssue
    {
        internal NwcIssue(string modelPath, string relativePath, bool emptyNwc)
        {
            ModelPath = modelPath;
            EmptyNwc = emptyNwc;
            ReportLine = relativePath + (emptyNwc ? "  —  NWC пустой" : "  —  NWC отсутствует");
        }

        internal string ModelPath { get; }
        internal bool EmptyNwc { get; }
        internal string ReportLine { get; }
    }

    public static class Sorter
    {
        private static readonly Regex Code = new Regex(@"[\p{L}\p{Nd}]+");
        private static readonly Regex Backup = new Regex(@"\.\d{4}$");

        internal static string CreateFolder(string directory, string name)
        {
            string path = Path.Combine(directory, name);
            if ((Directory.CreateDirectory(path).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Папка является ссылкой.");
            return path;
        }

        internal static IEnumerable<string> CreateFolders(string directory, FolderSettings settings)
        {
            foreach (FolderRule rule in settings.Rules)
            {
                string name = rule.Name;
                string error = null;
                try
                {
                    CreateFolder(directory, name);
                }
                catch (IOException ex)
                {
                    error = ex.Message;
                }
                catch (UnauthorizedAccessException ex)
                {
                    error = ex.Message;
                }

                if (error != null)
                    yield return name + " — " + error;
            }
        }

        public static IEnumerable<SortEntry> Preview(string directory)
        {
            return Preview(directory, new FolderSettings());
        }

        internal static NwcIssue[] FindMissingNwc(string directory, FolderSettings settings, out int modelCount,
            bool includeStandardExportFolders = false)
        {
            var folderNames = new HashSet<string>(settings.Rules.Select(rule => rule.Name),
                StringComparer.OrdinalIgnoreCase);
            bool IncludeFolder(string path)
            {
                string name = Path.GetFileName(path);
                return folderNames.Contains(name) || includeStandardExportFolders &&
                    (string.Equals(name, "RVT", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(name, "NWC", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("RVT-", StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("NWC-", StringComparison.OrdinalIgnoreCase));
            }

            var files = Directory.EnumerateFiles(directory)
                .Concat(Directory.EnumerateDirectories(directory)
                    .Where(path => IncludeFolder(path) &&
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    .SelectMany(path => Directory.EnumerateFiles(path)))
                .ToArray();

            var exported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var empty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in files.Where(path => HasExtension(path, ".nwc")))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (new FileInfo(path).Length > 0)
                    exported.Add(name);
                else
                    empty.Add(name);
            }

            var models = files.Where(path => HasExtension(path, ".rvt") &&
                !Backup.IsMatch(Path.GetFileNameWithoutExtension(path))).ToArray();
            modelCount = models.Length;
            string prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return models.Where(path => !exported.Contains(Path.GetFileNameWithoutExtension(path)))
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => new NwcIssue(path, path.Substring(prefix.Length),
                    empty.Contains(Path.GetFileNameWithoutExtension(path))))
                .ToArray();
        }

        private static bool HasExtension(string path, string extension)
        {
            return string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase);
        }

        internal static IEnumerable<SortEntry> Preview(string directory, FolderSettings settings)
        {
            var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (FolderRule rule in settings.Rules)
                foreach (string code in rule.Codes)
                    destinations.Add(rule.Extension + "-" + code, rule.Name);

            return Directory.EnumerateFiles(directory)
                .Where(path =>
                {
                    string extension = Path.GetExtension(path).ToUpperInvariant();
                    return extension == ".RVT" || extension == ".NWC";
                })
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => Classify(path, destinations));
        }

        private static SortEntry Classify(string source, Dictionary<string, string> destinations)
        {
            string name = Path.GetFileNameWithoutExtension(source);
            string extension = Path.GetExtension(source).Substring(1).ToUpperInvariant();
            if (extension == "RVT" && Backup.IsMatch(name))
                return new SortEntry(source, "", "Резервная копия", false);

            var folders = new HashSet<string>();
            foreach (Match match in Code.Matches(name))
            {
                string folderName;
                if (destinations.TryGetValue(extension + "-" + match.Value, out folderName))
                    folders.Add(folderName);
            }

            if (folders.Count == 0)
                return new SortEntry(source, "", "Нет правила сортировки", false);
            if (folders.Count > 1)
                return new SortEntry(source, "", "Несколько разделов в имени", false);

            string folder = folders.Single();
            string issue = CheckPaths(source, folder);
            return new SortEntry(source, folder, issue ?? "Готов к переносу", issue == null);
        }

        private static string CheckPaths(string source, string folder)
        {
            try
            {
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                    return "Исходный файл — ссылка";

                string destination = Path.Combine(Path.GetDirectoryName(source), folder);
                if (File.Exists(destination))
                    return "Имя папки занято файлом";

                if (Directory.Exists(destination))
                {
                    if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
                        return "Папка назначения — ссылка";

                    string target = Path.Combine(destination, Path.GetFileName(source));
                    if (File.Exists(target) || Directory.Exists(target))
                        return "Имя уже занято в папке назначения";
                }

                return null;
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                return ex.Message;
            }
        }

        public static string Move(SortEntry entry)
        {
            if (!entry.Ready)
                return entry.Status;

            string issue = CheckPaths(entry.Source, entry.Folder);
            if (issue != null)
                return issue;

            try
            {
                string directory = Path.Combine(Path.GetDirectoryName(entry.Source), entry.Folder);
                Directory.CreateDirectory(directory);
                File.Move(entry.Source, Path.Combine(directory, Path.GetFileName(entry.Source)));
                return null;
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                return ex.Message;
            }
        }
    }

    internal sealed class SorterForm : Form
    {
        internal SorterForm()
        {
            Text = "RevitNwcExportTool — Сортировка RVT и NWC";
            ClientSize = new Size(980, 610);
            MinimumSize = new Size(760, 430);
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            var sorter = new SorterPanel();
            Controls.Add(sorter);
            FormClosing += (_, __) => sorter.RememberDirectory();
        }
    }

    internal sealed class SorterPanel : UserControl
    {
        private static readonly Color Surface = Color.FromArgb(24, 29, 40);
        private static readonly Color Panel = Color.FromArgb(34, 42, 57);
        private static readonly Color Border = Color.FromArgb(55, 66, 85);
        private static readonly Color Ink = Color.FromArgb(238, 242, 248);
        private static readonly Color Muted = Color.FromArgb(169, 182, 202);
        private static readonly Color Accent = Color.FromArgb(44, 88, 197);
        private static readonly Color Mint = Color.FromArgb(139, 222, 185);
        private static readonly Color Amber = Color.FromArgb(251, 199, 125);

        private readonly TextBox directory = new TextBox
        {
            Dock = DockStyle.Fill,
            BackColor = Panel,
            ForeColor = Ink,
            BorderStyle = BorderStyle.FixedSingle
        };
        private readonly DataGridView grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            BackgroundColor = Panel,
            GridColor = Border,
            EnableHeadersVisualStyles = false,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect
        };
        private readonly Label summary = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Muted,
            Text = "Укажите корневую папку выгрузки."
        };
        private readonly Button move = MakeButton("Переместить отмеченные", true);
        private readonly Action<string, string[]> requestGeometry;
        private readonly Func<IntPtr> ownerHandle;
        private readonly FolderHistory folders;
        private FolderSettings settings = new FolderSettings();

        internal SorterPanel(Action<string, string[]> requestGeometry = null, Func<IntPtr> ownerHandle = null,
            FolderHistory folders = null)
        {
            this.requestGeometry = requestGeometry;
            this.ownerHandle = ownerHandle;
            this.folders = folders ?? new FolderHistory();
            Dock = DockStyle.Fill;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10F);
            BackColor = Surface;
            ForeColor = Ink;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(20, 16, 20, 14),
                ColumnCount = 2,
                RowCount = 6
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var pathLabel = new Label
            {
                Text = "Корневая папка выгрузки",
                AutoSize = true,
                ForeColor = Muted,
                Margin = new Padding(0, 4, 0, 0)
            };
            var browse = MakeButton("Обзор…");
            var open = MakeButton("Открыть папку");
            var create = MakeButton("Создать подпапки");
            var dated = MakeButton("Создать папку с датой");
            var preview = MakeButton("Предпросмотр");
            var analyze = MakeButton("Анализ невыгруженных NWC");
            var configure = MakeButton("Настройки…");
            var actions = new FlowLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 12)
            };
            actions.Controls.AddRange(new Control[] { open, dated, create, preview, analyze, configure });
            if (requestGeometry != null)
            {
                var geometry = MakeButton("Проверка 3D…");
                geometry.Click += delegate { OpenGeometry(directory.Text.Trim().Trim('"'), null); };
                actions.Controls.Add(geometry);
            }

            if (ownerHandle == null)
            {
                var title = new Label
                {
                    Text = "Сортировка выгрузок",
                    AutoSize = true,
                    Font = new Font("Segoe UI", 20F, FontStyle.Bold),
                    Margin = new Padding(0, 0, 0, 8)
                };
                layout.Controls.Add(title, 0, 0);
                layout.SetColumnSpan(title, 2);
            }
            layout.Controls.Add(pathLabel, 0, 1);
            layout.SetColumnSpan(pathLabel, 2);
            layout.Controls.Add(directory, 0, 2);
            directory.Dock = DockStyle.None;
            directory.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            directory.Margin = new Padding(0, 0, 8, 0);
            directory.AccessibleName = pathLabel.Text;
            layout.Controls.Add(browse, 1, 2);
            browse.Anchor = AnchorStyles.Right;
            layout.Controls.Add(actions, 0, 3);
            layout.SetColumnSpan(actions, 2);
            layout.Controls.Add(grid, 0, 4);
            grid.Margin = new Padding(0, 0, 0, 10);
            layout.SetColumnSpan(grid, 2);
            layout.Controls.Add(summary, 0, 5);
            layout.Controls.Add(move, 1, 5);
            move.Anchor = AnchorStyles.Right;
            move.Enabled = false;

            grid.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Surface,
                ForeColor = Ink,
                SelectionBackColor = Color.FromArgb(46, 65, 96),
                SelectionForeColor = Ink,
                Padding = new Padding(5, 0, 4, 0)
            };
            grid.AlternatingRowsDefaultCellStyle.BackColor = Panel;
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Border,
                ForeColor = Ink,
                SelectionBackColor = Border,
                SelectionForeColor = Ink,
                Padding = new Padding(5, 3, 4, 3)
            };
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.RowTemplate.Height = 30;
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Перенос", Width = 90, FlatStyle = FlatStyle.Standard });
            AddTextColumn("Файл", 48);
            AddTextColumn("Папка", 18);
            AddTextColumn("Статус", 34);

            browse.Click += delegate { Browse(); };
            open.Click += delegate { OpenFolder(); };
            create.Click += delegate { CreateFolders(); };
            dated.Click += delegate { CreateDatedFolder(); };
            preview.Click += delegate { Preview(); };
            analyze.Click += delegate { AnalyzeNwc(); };
            configure.Click += delegate { EditSettings(); };
            move.Click += delegate { MoveSelected(); };
            directory.TextChanged += delegate
            {
                grid.Rows.Clear();
                move.Enabled = false;
                summary.Text = "Нажмите «Предпросмотр», чтобы проверить список.";
            };
            grid.CurrentCellDirtyStateChanged += delegate
            {
                if (grid.IsCurrentCellDirty)
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };

            try
            {
                settings = FolderSettings.Load();
            }
            catch (Exception ex)
            {
                summary.Text = "Настройки недоступны. Используются стандартные имена.";
                summary.AccessibleDescription = ex.Message;
            }

            directory.Text = this.folders.Get(FolderHistory.SorterRoot);
            if (directory.TextLength > 0)
                Load += LoadRememberedDirectory;
        }

        private void LoadRememberedDirectory(object sender, EventArgs args)
        {
            Load -= LoadRememberedDirectory;
            Preview();
        }

        internal void RememberDirectory() => folders.Remember(FolderHistory.SorterRoot, directory.Text);

        private static Button MakeButton(string caption, bool primary = false)
        {
            var button = new Button
            {
                Text = caption,
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Panel,
                ForeColor = Ink,
                UseVisualStyleBackColor = false,
                Margin = new Padding(0, 2, 8, 2),
                Padding = new Padding(9, 4, 9, 4)
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Border;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(55, 103, 214) : Border;
            return button;
        }

        private void AddTextColumn(string title, float weight)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = title,
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = weight
            });
        }

        private void Browse()
        {
            try
            {
                string path = WindowsFolderPicker.Pick(DialogOwner.Handle, directory.Text.Trim().Trim('"'));
                if (path == null)
                    return;
                directory.Text = path;
                Preview();
            }
            catch (COMException ex)
            {
                summary.Text = "Не удалось открыть окно выбора папки. " + ex.Message;
            }
        }

        private string SelectedDirectory()
        {
            string path = directory.Text.Trim().Trim('"');
            if (Directory.Exists(path))
            {
                string fullPath = Path.GetFullPath(path);
                folders.Remember(FolderHistory.SorterRoot, fullPath);
                return fullPath;
            }

            summary.Text = "Укажите существующую папку.";
            return null;
        }

        private void OpenFolder()
        {
            string path = SelectedDirectory();
            if (path == null)
                return;

            try
            {
                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }))
                {
                }
            }
            catch (Win32Exception ex)
            {
                summary.Text = "Не удалось открыть папку. " + ex.Message;
            }
        }

        private void CreateFolders()
        {
            string path = SelectedDirectory();
            if (path == null)
                return;

            int count = settings.Rules.Length;
            if (count == 0)
            {
                summary.Text = "Добавьте подпапки в настройках.";
                return;
            }
            var errors = Sorter.CreateFolders(path, settings).ToList();
            summary.Text = string.Format("Готово папок: {0} из {1}.", count - errors.Count, count);
            if (errors.Count > 0)
                MessageBox.Show(DialogOwner, string.Join(Environment.NewLine, errors), "Создание папок",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void CreateDatedFolder()
        {
            string root = SelectedDirectory();
            if (root == null)
                return;

            try
            {
                string name = settings.DateFolderName(DateTime.Today);
                if (string.Equals(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), name,
                    StringComparison.OrdinalIgnoreCase))
                {
                    summary.Text = "Папка на эту дату уже выбрана.";
                    return;
                }

                directory.Text = Sorter.CreateFolder(root, name);
                Preview();
            }
            catch (IOException ex)
            {
                MessageBox.Show(DialogOwner, ex.Message, "Не удалось создать папку");
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(DialogOwner, ex.Message, "Не удалось создать папку");
            }
        }

        private void EditSettings()
        {
            using (var dialog = new SettingsDialog(settings))
            {
                if (dialog.ShowDialog(DialogOwner) != DialogResult.OK)
                    return;

                settings = dialog.Settings;
                Preview();
            }
        }

        private void AnalyzeNwc()
        {
            try
            {
                string root = SelectedDirectory();
                if (root == null)
                    return;

                int modelCount;
                NwcIssue[] missing = Sorter.FindMissingNwc(root, settings, out modelCount);
                string result = modelCount == 0 ? "В папке и настроенных подпапках нет RVT для проверки." :
                    string.Format("Проверено RVT: {0}    ·    Без непустого NWC: {1}", modelCount, missing.Length);
                using (var dialog = new Form
                {
                    Text = "Анализ невыгруженных NWC",
                    StartPosition = FormStartPosition.CenterParent,
                    AutoScaleMode = AutoScaleMode.Dpi,
                    BackColor = Surface,
                    ForeColor = Ink,
                    Font = Font,
                    ClientSize = new Size(740, 410),
                    MinimumSize = new Size(510, 280),
                    ShowInTaskbar = false
                })
                {
                    var layout = new TableLayoutPanel
                    {
                        Dock = DockStyle.Fill,
                        Padding = new Padding(16),
                        ColumnCount = 1,
                        RowCount = 4
                    };
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    dialog.Controls.Add(layout);
                    layout.Controls.Add(new Label { Text = result, AutoSize = true }, 0, 0);
                    layout.Controls.Add(new Label
                    {
                        Text = "Сравнение по имени файла без расширения.",
                        ForeColor = Muted,
                        AutoSize = true
                    }, 0, 1);
                    layout.Controls.Add(new TextBox
                    {
                        Multiline = true,
                        ReadOnly = true,
                        Dock = DockStyle.Fill,
                        BackColor = Panel,
                        ForeColor = Ink,
                        ScrollBars = ScrollBars.Both,
                        WordWrap = false,
                        Lines = missing.Select(issue => issue.ReportLine).ToArray()
                    }, 0, 2);
                    var close = MakeButton("Закрыть");
                    close.Anchor = AnchorStyles.Right;
                    close.DialogResult = DialogResult.Cancel;
                    var reportActions = new FlowLayoutPanel
                    {
                        AutoSize = true,
                        Anchor = AnchorStyles.Right,
                        WrapContents = false
                    };
                    if (requestGeometry != null && missing.Length > 0)
                    {
                        var geometry = MakeButton("Передать в проверку 3D", true);
                        geometry.DialogResult = DialogResult.OK;
                        reportActions.Controls.Add(geometry);
                    }
                    reportActions.Controls.Add(close);
                    layout.Controls.Add(reportActions, 0, 3);
                    dialog.CancelButton = close;
                    if (dialog.ShowDialog(DialogOwner) == DialogResult.OK)
                        OpenGeometry(root, missing.Select(issue => issue.ModelPath).ToArray());
                }
            }
            catch (IOException ex)
            {
                MessageBox.Show(DialogOwner, ex.Message, "Не удалось завершить анализ");
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(DialogOwner, ex.Message, "Не удалось завершить анализ");
            }
        }

        private IWin32Window DialogOwner => ownerHandle == null
            ? (IWin32Window)FindForm() ?? this : new HostWindow(ownerHandle());

        private void OpenGeometry(string source, string[] modelPaths)
        {
            RememberDirectory();
            requestGeometry(source, modelPaths);
        }

        private sealed class HostWindow : IWin32Window
        {
            internal HostWindow(IntPtr handle) { Handle = handle; }
            public IntPtr Handle { get; }
        }

        private void Preview()
        {
            grid.Rows.Clear();
            move.Enabled = false;
            try
            {
                string path = SelectedDirectory();
                if (path == null)
                    return;

                var entries = Sorter.Preview(path, settings).ToList();
                foreach (SortEntry entry in entries)
                {
                    int index = grid.Rows.Add(entry.Ready, Path.GetFileName(entry.Source), entry.Folder, entry.Status);
                    grid.Rows[index].Tag = entry;
                    grid.Rows[index].Cells[0].ReadOnly = !entry.Ready;
                    grid.Rows[index].Cells[3].Style.ForeColor = entry.Ready ? Mint : Amber;
                    grid.Rows[index].Cells[3].Style.SelectionForeColor = entry.Ready ? Mint : Amber;
                }

                int ready = entries.Count(entry => entry.Ready);
                move.Enabled = ready > 0;
                summary.Text = string.Format("Найдено {0} · готово к переносу {1} · пропущено {2}",
                    entries.Count, ready, entries.Count - ready);
            }
            catch (IOException ex)
            {
                summary.Text = "Ошибка чтения папки. " + ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                summary.Text = "Ошибка чтения папки. " + ex.Message;
            }
        }

        private void MoveSelected()
        {
            grid.EndEdit();
            int moved = 0;
            int failed = 0;
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (!Equals(row.Cells[0].Value, true))
                    continue;

                var entry = (SortEntry)row.Tag;
                string issue = Sorter.Move(entry);
                row.Cells[3].Value = issue ?? "Перемещён";
                row.Cells[3].Style.ForeColor = issue == null ? Mint : Amber;
                row.Cells[3].Style.SelectionForeColor = issue == null ? Mint : Amber;
                row.Cells[0].Value = false;
                row.Cells[0].ReadOnly = true;
                if (issue == null)
                    moved++;
                else
                    failed++;
            }

            move.Enabled = grid.Rows.Cast<DataGridViewRow>().Any(row => !row.Cells[0].ReadOnly);
            summary.Text = string.Format("Перемещено {0} · не удалось переместить {1}", moved, failed);
        }

        private sealed class SettingsDialog : Form
        {
            internal FolderSettings Settings { get; private set; }

            internal SettingsDialog(FolderSettings settings)
            {
                Text = "Настройки папок";
                StartPosition = FormStartPosition.CenterParent;
                AutoScaleMode = AutoScaleMode.Dpi;
                BackColor = Surface;
                ForeColor = Ink;
                Font = new Font("Segoe UI", 10F);
                FormBorderStyle = FormBorderStyle.Sizable;
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                ClientSize = new Size(690, 490);
                MinimumSize = new Size(620, 410);

                var layout = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    Padding = new Padding(18),
                    ColumnCount = 2
                };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                Controls.Add(layout);

                var folders = new DataGridView
                {
                    Dock = DockStyle.Fill,
                    BackgroundColor = Panel,
                    GridColor = Border,
                    EnableHeadersVisualStyles = false,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false,
                    RowHeadersVisible = false,
                    MultiSelect = false,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
                };
                folders.ColumnHeadersDefaultCellStyle.BackColor = Border;
                folders.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
                folders.DefaultCellStyle.BackColor = Panel;
                folders.DefaultCellStyle.ForeColor = Ink;
                folders.RowTemplate.Height = 29;
                folders.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Имя папки", FillWeight = 38 });
                folders.Columns.Add(new DataGridViewComboBoxColumn
                {
                    HeaderText = "Тип",
                    FillWeight = 16,
                    FlatStyle = FlatStyle.Flat,
                    Items = { "", "NWC", "RVT" }
                });
                folders.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Коды в имени файла", FillWeight = 46 });
                foreach (FolderRule rule in settings.Rules)
                    folders.Rows.Add(rule.Name, rule.Extension, string.Join(", ", rule.Codes));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.Controls.Add(folders, 0, layout.RowCount++);
                layout.SetColumnSpan(folders, 2);

                var add = MakeButton("Добавить папку");
                var remove = MakeButton("Удалить строку");
                var edit = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
                edit.Controls.AddRange(new Control[] { add, remove });
                layout.Controls.Add(edit, 0, layout.RowCount++);
                layout.SetColumnSpan(edit, 2);
                add.Click += delegate
                {
                    int row = folders.Rows.Add("", "", "");
                    folders.CurrentCell = folders.Rows[row].Cells[0];
                    folders.BeginEdit(true);
                };
                remove.Click += delegate
                {
                    if (folders.CurrentRow == null)
                        return;
                    folders.CancelEdit();
                    folders.Rows.Remove(folders.CurrentRow);
                };
                var ruleHint = new Label
                {
                    Text = "Коды через запятую. Пустые тип и коды — папка без автосортировки.",
                    AutoSize = true,
                    ForeColor = Muted
                };
                layout.Controls.Add(ruleHint, 0, layout.RowCount++);
                layout.SetColumnSpan(ruleHint, 2);
                TextBox template = AddField(layout, "Папка выгрузки", settings.DateTemplate);
                var hint = new Label
                {
                    Text = "Дата в имени: {yy} или {yyyy} — год, {MM} — месяц, {dd} — день.",
                    ForeColor = Muted,
                    AutoSize = true,
                    Margin = new Padding(3, 8, 3, 12)
                };
                layout.Controls.Add(hint, 0, layout.RowCount++);
                layout.SetColumnSpan(hint, 2);

                var save = MakeButton("Сохранить", true);
                var cancel = MakeButton("Отмена");
                cancel.DialogResult = DialogResult.Cancel;
                var buttons = new FlowLayoutPanel
                {
                    AutoSize = true,
                    Dock = DockStyle.Fill,
                    FlowDirection = FlowDirection.RightToLeft
                };
                buttons.Controls.AddRange(new Control[] { save, cancel });
                layout.Controls.Add(buttons, 0, layout.RowCount++);
                layout.SetColumnSpan(buttons, 2);
                AcceptButton = save;
                CancelButton = cancel;
                save.Click += delegate
                {
                    try
                    {
                        if (!folders.EndEdit())
                            return;
                        var rules = folders.Rows.Cast<DataGridViewRow>().Select(row => new FolderRule(
                            Convert.ToString(row.Cells[0].Value), Convert.ToString(row.Cells[1].Value),
                            Convert.ToString(row.Cells[2].Value)));
                        var updated = new FolderSettings(rules, template.Text);
                        updated.Save();
                        Settings = updated;
                        DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, ex.Message, "Настройки папок",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };
            }

            private static TextBox AddField(TableLayoutPanel layout, string label, string value)
            {
                int row = layout.RowCount++;
                layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
                var input = new TextBox
                {
                    Text = value,
                    AccessibleName = label,
                    Dock = DockStyle.Fill,
                    BackColor = Panel,
                    ForeColor = Ink,
                    BorderStyle = BorderStyle.FixedSingle,
                    Margin = new Padding(10, 3, 3, 5)
                };
                layout.Controls.Add(input, 1, row);
                return input;
            }
        }
    }

#if !REVIT
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.Run(new SorterForm());
        }
    }
#endif
}
