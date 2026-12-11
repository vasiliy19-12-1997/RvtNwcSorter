using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RevitNwcExportTool.Geometry
{
    internal static class ModelSources
    {
        internal const string ServerPrefix = "rsn://";
        private static readonly char[] InvalidModelNameCharacters = Path.GetInvalidFileNameChars();
        private static readonly Regex NumberedBackup = new Regex(
            @"\.\d{4}\.rvt$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false
        })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };

        public static bool IsServerPath(string value) =>
            value.StartsWith(ServerPrefix, StringComparison.OrdinalIgnoreCase);

        public static bool IsModel(string value) =>
            value.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase);

        internal static bool IsAbsoluteFilePath(string value) => !string.IsNullOrEmpty(value) &&
            (value.StartsWith(@"\\", StringComparison.Ordinal) || value.Length >= 3 &&
                char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/'));

        public static string ModelName(string path) => IsServerPath(path)
            ? path.Substring(path.LastIndexOf('/') + 1)
            : Path.GetFileName(path);

        internal static string NormalizeModelPath(string value)
        {
            if (string.IsNullOrEmpty(value) || !IsModel(value))
                throw new FormatException("Укажите полный путь к файлу RVT.");

            if (IsServerPath(value))
            {
                string path = NormalizeServerPath(value);
                string name = ModelName(path);
                if (path.IndexOf('/', ServerPrefix.Length) < 0 ||
                    name.Length <= ".rvt".Length || name.IndexOfAny(InvalidModelNameCharacters) >= 0)
                    throw new FormatException("Укажите путь к модели Revit Server в формате rsn://сервер/модель.rvt.");
                return path;
            }

            if (!IsAbsoluteFilePath(value))
                throw new FormatException("Укажите полный путь к файлу RVT.");

            string local = Path.GetFullPath(value);
            string fileName = Path.GetFileName(local);
            if (fileName.Length <= ".rvt".Length || !IsModel(fileName) ||
                fileName.IndexOfAny(InvalidModelNameCharacters) >= 0)
                throw new FormatException("Недопустимое имя файла RVT.");
            return local;
        }

        public static string[] ReadLocalFolder(string folder)
        {
            return Directory.EnumerateFiles(folder, "*.rvt")
                .Where(path => IsModel(path) && !NumberedBackup.IsMatch(path))
                .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        public static string NormalizeServerPath(string rawPath)
        {
            string path = rawPath.Trim().Replace('\\', '/');
            string[] parts = path.Substring(ServerPrefix.Length).Split('/');
            string host = parts[0];
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown ||
                parts.Skip(1).Any(part => part == "." || part == ".." || part.Contains("|")))
            {
                throw new FormatException("Укажите путь Revit Server в формате rsn://сервер/папка.");
            }

            return ServerPrefix + string.Join("/", parts.Where(part => part.Length > 0));
        }

        public static async Task<string[]> ReadServerFolderAsync(string serverPath, string year, string user)
        {
            Uri address = ServerContentsAddress(serverPath, year);
            using (var request = new HttpRequestMessage(HttpMethod.Get, address))
            {
                request.Headers.TryAddWithoutValidation("User-Name", user);
                request.Headers.TryAddWithoutValidation("User-Machine-Name", Environment.MachineName);
                request.Headers.TryAddWithoutValidation("Operation-GUID", Guid.NewGuid().ToString());
                using (HttpResponseMessage response = await Client.SendAsync(request).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using (Stream body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        return ReadServerModels(body, serverPath);
                }
            }
        }

        internal static Uri ServerContentsAddress(string serverPath, string year)
        {
            string[] parts = serverPath.Substring(ServerPrefix.Length).Split('/');
            string folder = parts.Length == 1
                ? "|"
                : string.Join("|", parts.Skip(1).Select(Uri.EscapeDataString));
            return new Uri("http://" + parts[0] + "/RevitServerAdminRESTService" + year +
                "/AdminRESTService.svc/" + folder + "/contents");
        }

        internal static string[] ReadServerModels(Stream body, string serverPath)
        {
            var serializer = new DataContractJsonSerializer(typeof(FolderContents));
            var contents = (FolderContents)serializer.ReadObject(body);
            if (contents?.Models == null)
                throw new SerializationException("Revit Server вернул список без раздела Models.");

            return contents.Models.Where(model => model?.Name != null && IsModel(model.Name) &&
                    model.Name.IndexOfAny(new[] { '/', '\\', '|' }) < 0)
                .Select(model => serverPath + "/" + model.Name)
                .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        [DataContract]
        private sealed class FolderContents
        {
            [DataMember]
            public ServerModel[] Models { get; set; }
        }

        [DataContract]
        private sealed class ServerModel
        {
            [DataMember]
            public string Name { get; set; }
        }
    }
}
