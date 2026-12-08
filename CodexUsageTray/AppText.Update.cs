using System.Globalization;
#if WINDOWS
using Microsoft.Windows.ApplicationModel.Resources;
#else
using System.Xml.Linq;
#endif

namespace CodexUsageTray;

internal static partial class AppText
{
#if WINDOWS
    private static readonly Lazy<ResourceManager> UiResources = new(() => new ResourceManager());
#else
    private static readonly Dictionary<string, Dictionary<string, string>> UiResources = new();
#endif

    public static string Resource(string key)
    {
        string language = Services.LanguageSettingsService.CurrentLanguage == Services.AppLanguage.ChineseSimplified ? "zh-CN" : "en-US";
#if WINDOWS
        ResourceContext context = UiResources.Value.CreateResourceContext();
        context.QualifierValues["Language"] = language;
        return UiResources.Value.MainResourceMap.GetValue("Resources/" + key, context).ValueAsString;
#else
        lock (UiResources)
        {
            if (!UiResources.TryGetValue(language, out Dictionary<string, string>? values))
            {
                using Stream stream = typeof(AppText).Assembly.GetManifestResourceStream("TrayStrings." + language + ".resw")!;
                values = XDocument.Load(stream).Root!.Elements("data").ToDictionary(item => item.Attribute("name")!.Value, item => item.Element("value")!.Value);
                UiResources[language] = values;
            }
            return values.TryGetValue(key, out string? value) ? value : key;
        }
#endif
    }

    public static string FormatResource(string key, params object?[] values) =>
        string.Format(Services.LanguageSettingsService.CurrentCulture, Resource(key), values);
}
