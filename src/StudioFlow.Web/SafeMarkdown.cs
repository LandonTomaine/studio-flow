using Markdig;
using Markdig.Renderers;
using Microsoft.AspNetCore.Html;

namespace StudioFlow.Web;

public static class SafeMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().Build();

    public static string PlainText(string text) => Markdown.ToPlainText(text, Pipeline).Trim();

    public static IHtmlContent Render(string text)
    {
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer)
        {
            LinkRewriter = url => Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Scheme == "https" && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : "#"
        };
        Pipeline.Setup(renderer);
        var document = Markdown.Parse(text, Pipeline);
        renderer.Render(document);
        writer.Flush();
        return new HtmlString(writer.ToString());
    }
}
