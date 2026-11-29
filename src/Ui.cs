using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace DesktopShortcutRemap
{
    internal static class Ui
    {
        internal const string SystemLanguage = "auto";
        internal const string Chinese = "zh-CN";
        internal const string English = "en";

        private static readonly Lazy<Dictionary<string, string>> chinese =
            new Lazy<Dictionary<string, string>>(() => Load(Chinese));
        private static readonly Lazy<Dictionary<string, string>> english =
            new Lazy<Dictionary<string, string>>(() => Load(English));
        private static volatile Dictionary<string, string> current = Catalog(SystemLanguage);

        internal static string Preference(string value)
        {
            return value == Chinese || value == English ? value : SystemLanguage;
        }

        internal static string Resolve(string preference, CultureInfo systemCulture)
        {
            if (Preference(preference) != SystemLanguage) return preference;
            return systemCulture.TwoLetterISOLanguageName == "zh" ? Chinese : English;
        }

        private static Dictionary<string, string> Catalog(string preference)
        {
            return Resolve(preference, CultureInfo.CurrentUICulture) == Chinese ? chinese.Value : english.Value;
        }

        internal static void Apply(string preference) { current = Catalog(preference); }
        internal static string Get(string key) { return current[key]; }
        internal static string Format(string key, params object[] args) { return String.Format(Get(key), args); }

        private static Dictionary<string, string> Load(string language)
        {
            using (var stream = typeof(Ui).Assembly.GetManifestResourceStream("DesktopShortcutRemap.lang." + language))
            using (var reader = new StreamReader(stream))
                return new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
        }
    }
}
