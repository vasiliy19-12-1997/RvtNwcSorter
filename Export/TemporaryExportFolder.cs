using System;
using System.IO;

namespace RevitNwcExportTool.Export
{
    internal sealed class TemporaryExportFolder
    {
        private readonly string parent;
        internal string DirectoryPath { get; }

        private TemporaryExportFolder(string parent, string path)
        {
            this.parent = parent;
            DirectoryPath = path;
        }

        internal static TemporaryExportFolder ForModel() =>
            Create(Path.GetTempPath(), "RevitNwcExport-");

        internal static TemporaryExportFolder ForOutput(string output) => Create(output, ".nwc-");

        private static TemporaryExportFolder Create(string parent, string prefix)
        {
            string directory = Path.GetFullPath(parent);
            string path = Path.GetFullPath(Path.Combine(directory, prefix + Guid.NewGuid().ToString("N")));
            string verifiedParent = Path.GetDirectoryName(path);
            char[] separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            if (!string.Equals(verifiedParent.TrimEnd(separators), directory.TrimEnd(separators),
                StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Некорректный путь временной папки экспорта.");
            }
            if (Directory.Exists(path) || File.Exists(path))
                throw new IOException("Путь для временной папки экспорта уже занят: " + path);

            Directory.CreateDirectory(path);
            return new TemporaryExportFolder(verifiedParent, path);
        }

        internal string Cleanup(string closeError = null)
        {
            if (closeError != null)
                return "Временная папка модели оставлена до её закрытия: " + DirectoryPath;

            try
            {
                var target = new DirectoryInfo(DirectoryPath);
                if (target.Parent == null || !string.Equals(target.Parent.FullName, parent, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Временная папка находится за пределами каталога экспорта.");

                Delete(target, target.FullName + Path.DirectorySeparatorChar);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return "Не удалось удалить временную папку «" + DirectoryPath + "». " + ex.Message;
            }
        }

        private static void Delete(FileSystemInfo entry, string rootPrefix)
        {
            FileAttributes attributes = entry.Attributes;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Обнаружена файловая ссылка: " + entry.FullName);

            if (entry is DirectoryInfo directory)
            {
                foreach (FileSystemInfo child in directory.EnumerateFileSystemInfos())
                {
                    if (!child.FullName.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Файл находится за пределами временной папки: " + child.FullName);
                    Delete(child, rootPrefix);
                }
            }
            else if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                entry.Attributes = attributes & ~FileAttributes.ReadOnly;
            }

            entry.Delete();
        }
    }
}
