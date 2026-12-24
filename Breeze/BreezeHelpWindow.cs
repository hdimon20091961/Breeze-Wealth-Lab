using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using System.Text;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace BreezeVL;

internal sealed class BreezeHelpWindow : Window
{
    public const string ExternalHelpFileName = "BreezeHelp.html";

    public BreezeHelpWindow(string fallbackReason)
    {
        Title = "Market Breeze — резервная справка";
        Width = 980;
        Height = 760;
        MinWidth = 700;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var browser = new WebBrowser();
        Content = browser;

        Assembly assembly = typeof(BreezeHelpWindow).Assembly;
        string? resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("BreezeHelp.html", StringComparison.OrdinalIgnoreCase));
        if (resourceName is null)
        {
            browser.NavigateToString("<html><body><h1>Market Breeze</h1><p>Embedded help is unavailable.</p></body></html>");
            return;
        }

        using Stream stream = assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        string html = reader.ReadToEnd().Replace(
            "<!-- RESEARCH-MODEL-HELP -->",
            BreezeResearchHelp.BuildHtml(),
            StringComparison.Ordinal);
        string notice =
            "<div class=\"note\" style=\"border-left-color:#b42318;background:#fff1f0\">" +
            "<b>Открыта резервная копия из Breeze.dll.</b> " +
            WebUtility.HtmlEncode(fallbackReason) +
            "</div>";
        html = html.Replace("<body><main>", "<body><main>" + notice, StringComparison.Ordinal);
        browser.NavigateToString(WithLiveParameters(html));
    }

    private static string WithLiveParameters(string html)
    {
        var section = new StringBuilder("<section id=\"active-json-parameters\"><h2>Рабочие параметры из JSON-каталогов</h2>" +
            "<p>Здесь показана конфигурация, загруженная текущим экземпляром Breeze. Исследовательские разделы справки сохраняют параметры исторических проверок.</p>");
        foreach (var model in Catalog.Calculations.EnumerateObject())
        {
            section.Append("<details><summary>").Append(WebUtility.HtmlEncode(model.Name)).Append("</summary><table><thead><tr><th>Параметр</th><th>Значение</th></tr></thead><tbody>");
            foreach (var parameter in model.Value.EnumerateObject())
                section.Append("<tr><td>").Append(WebUtility.HtmlEncode(parameter.Name)).Append("</td><td>")
                    .Append(WebUtility.HtmlEncode(parameter.Value.GetRawText())).Append("</td></tr>");
            section.Append("</tbody></table></details>");
        }
        foreach (string model in new[] { "Rules1", "Rules2" })
            section.Append("<h3>").Append(model).Append(" · скоринг</h3><pre>")
                .Append(WebUtility.HtmlEncode(Catalog.Scoring(model).GetRawText())).Append("</pre>");
        section.Append("</section>");
        return html.Replace("<main>", "<main>" + section, StringComparison.Ordinal);
    }

    public static bool TryOpenExternal(out string fallbackReason)
    {
        string assemblyDirectory = Path.GetDirectoryName(typeof(BreezeHelpWindow).Assembly.Location)
            ?? AppContext.BaseDirectory;
        string helpPath = Path.Combine(assemblyDirectory, ExternalHelpFileName);
        if (!File.Exists(helpPath))
        {
            fallbackReason = $"Внешний файл {ExternalHelpFileName} не найден рядом с Breeze.dll.";
            return false;
        }

        try
        {
            string html = File.ReadAllText(helpPath);
            string baseUri = new Uri(Path.GetFullPath(helpPath)).AbsoluteUri;
            html = html.Replace("<head>", "<head><base href=\"" + WebUtility.HtmlEncode(baseUri) + "\">", StringComparison.OrdinalIgnoreCase);
            string renderedPath = Path.Combine(Path.GetTempPath(), $"BreezeHelp-{Environment.ProcessId}.html");
            File.WriteAllText(renderedPath, WithLiveParameters(html), Encoding.UTF8);
            Process.Start(new ProcessStartInfo
            {
                FileName = renderedPath,
                UseShellExecute = true
            });
            fallbackReason = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            fallbackReason = $"Не удалось открыть внешний файл {ExternalHelpFileName}: {ex.Message}";
            return false;
        }
    }
}
