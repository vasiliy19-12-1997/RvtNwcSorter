using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RevitNwcExportTool
{
    internal sealed class FolderRule
    {
        internal readonly string Name;
        internal readonly string Extension;
        internal readonly string[] Codes;

        internal FolderRule(string name, string extension, string codes)
        {
            Name = name.Trim();
            Extension = extension.Trim().ToUpperInvariant();
            Codes = codes.Split(',').Select(code => code.Trim()).Where(code => code.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if ((Extension != "" && Extension != "RVT" && Extension != "NWC") ||
                (Extension == "") != (Codes.Length == 0) || Codes.Any(code => !FolderSettings.Code.IsMatch(code)))
                throw new ArgumentException("Для «" + Name + "» укажите тип RVT или NWC и коды через запятую либо оставьте оба поля пустыми.");
        }
    }

    internal sealed class FolderSettings
    {
        private const string RegistryPath = @"Software\RvtNwcSorter";
        private const string RegistryValue = "FolderTemplates";
        private const string DefaultTemplate = "{yy}.{MM}.{dd}_АР, КР, ВИС";
        private const string RulesValue = "FolderRules";
        private static readonly string[] DefaultNames = { "NWC-AR", "NWC-KR", "NWC-VIS", "RVT-AR", "RVT-KR", "RVT-VIS" };
        private static readonly string[] DefaultCodes = { "AR, АР", "KR, КР", "VIS, ВИС, OV, ОВ, VK, ВК, EOM, ЭОМ, SS, СС" };
        internal static readonly Regex Code = new Regex(@"^[\p{L}\p{Nd}]+$");
        private static readonly Regex DateToken = new Regex(@"\{(yyyy|yy|MM|dd)\}");
        private static readonly Regex ReservedName = new Regex(
            @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal readonly FolderRule[] Rules;

        internal string DateTemplate { get; private set; }

        internal FolderSettings() : this(LegacyRules(DefaultNames), DefaultTemplate)
        {
        }

        internal FolderSettings(IEnumerable<FolderRule> rules, string dateTemplate)
        {
            Rules = rules.ToArray();
            DateTemplate = dateTemplate.Trim();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FolderRule rule in Rules)
            {
                ValidateName(rule.Name);
                if (!names.Add(rule.Name))
                    throw new ArgumentException("Имя папки повторяется: " + rule.Name);
                foreach (string code in rule.Codes)
                {
                    if (!routes.Add(rule.Extension + "-" + code))
                        throw new ArgumentException("Код «" + code + "» повторяется для типа " + rule.Extension + ".");
                }
            }
            DateFolderName(DateTime.Today);
        }

        private static IEnumerable<FolderRule> LegacyRules(string[] names)
        {
            return names.Select((name, index) =>
                new FolderRule(name, DefaultNames[index].Substring(0, 3), DefaultCodes[index % DefaultCodes.Length]));
        }

        internal string DateFolderName(DateTime date)
        {
            string name = DateToken.Replace(DateTemplate, token =>
                date.ToString(token.Groups[1].Value, CultureInfo.InvariantCulture));
            if (name.IndexOfAny(new[] { '{', '}' }) >= 0)
                throw new ArgumentException("В шаблоне даты доступны {yy}, {yyyy}, {MM} и {dd}.");
            ValidateName(name);
            return name;
        }

        private static void ValidateName(string name)
        {
            if (name.Length == 0 || name.Length > 255 || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || ReservedName.IsMatch(name))
                throw new ArgumentException("Недопустимое имя папки «" + name + "».");
        }

        internal static FolderSettings Load()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
            {
                var rules = key == null ? null : key.GetValue(RulesValue) as string[];
                if (rules != null && rules.Length > 0)
                    return new FolderSettings(rules.Skip(1).Select(ParseRule), rules[0]);

                var values = key == null ? null : key.GetValue(RegistryValue) as string[];
                return values == null || values.Length != DefaultNames.Length + 1
                    ? new FolderSettings()
                    : new FolderSettings(LegacyRules(values.Take(DefaultNames.Length).ToArray()), values[DefaultNames.Length]);
            }
        }

        private static FolderRule ParseRule(string value)
        {
            string[] parts = value.Split('\t');
            if (parts.Length != 3)
                throw new ArgumentException("Некорректная запись в списке папок.");
            return new FolderRule(parts[0], parts[1], parts[2]);
        }

        internal void Save()
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
                key.SetValue(RulesValue, new[] { DateTemplate }.Concat(Rules.Select(rule =>
                    string.Join("\t", rule.Name, rule.Extension, string.Join(",", rule.Codes)))).ToArray(),
                    RegistryValueKind.MultiString);
        }
    }
}
