using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using StudioFlow.Application.Features;

namespace StudioFlow.Infrastructure.Azure;

public static class CaseReceipt
{
    public static bool Matches(JsonElement row, string project, int id, CaseDraft draft)
    {
        var fields = row.Part("fields");
        if (row.Number("id") != id || fields.Text("System.WorkItemType") != "Test Case"
            || fields.Text("System.TeamProject") != project || fields.Text("System.Title") != draft.Title
            || fields.Text("System.State") is null or "Removed" || draft.StoryId is not > 0
            || row.Part("relations").ValueKind != JsonValueKind.Array
            || !row.Rows("relations").Any(r => r.Text("rel") == "Microsoft.VSTS.Common.TestedBy-Reverse"
                && r.Text("url")?.EndsWith($"/workItems/{draft.StoryId}", StringComparison.OrdinalIgnoreCase) == true))
        {
            return false;
        }

        var xml = fields.Text("Microsoft.VSTS.TCM.Steps");
        if (string.IsNullOrWhiteSpace(xml))
        {
            return false;
        }

        try
        {
            var root = Parse(xml);
            var steps = root.Elements().ToArray();
            if (root.Name != "steps" || steps.Length != 1 || steps[0].Name != "step")
            {
                return false;
            }

            var values = steps[0].Elements("parameterizedString").ToArray();
            if (values.Length != 2)
            {
                return false;
            }

            return Same(values[0].Value, draft.Steps) && Same(values[1].Value, draft.Expected);
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool Same(string actual, string expected)
    {
        if (actual == expected)
        {
            return true;
        }

        var fragment = Parse($"<root>{actual}</root>");
        return fragment.Descendants().All(e => e.Name.LocalName.ToLowerInvariant() is "div" or "p" or "span")
            && fragment.Value == expected;
    }

    private static XElement Parse(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 200000 });
        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
