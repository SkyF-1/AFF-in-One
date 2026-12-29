using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;

namespace AFFinOne.AoBridge
{
    /// <summary>在 A+ 进程中展示的提示、光标状态和命令名称。</summary>
    internal static class PluginText
    {
        private const string Prefix = "Ao.Plugin.";
        private static readonly Dictionary<string, JObject> Catalogs = typeof(PluginText).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, System.StringComparison.Ordinal) && name.EndsWith(".json", System.StringComparison.Ordinal))
            .ToDictionary(name => name.Substring(Prefix.Length, name.Length - Prefix.Length - 5), Load);
        private static readonly JObject Chinese = Catalogs["zh-Hans"];
        private static JObject current = Chinese;

        internal static void Configure(string language)
        {
            current = language != null && Catalogs.TryGetValue(language, out var catalog) ? catalog : Chinese;
        }

        internal static string Get(string key) => (string)current[key] ?? (string)Chinese[key] ?? key;

        internal static string Format(string key, params object[] args)
            => string.Format(CultureInfo.CurrentCulture, Get(key), args);

        private static JObject Load(string resourceName)
        {
            using var stream = typeof(PluginText).Assembly.GetManifestResourceStream(resourceName);
            using var reader = new StreamReader(stream);
            return JObject.Parse(reader.ReadToEnd());
        }
    }
}
