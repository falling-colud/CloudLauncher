using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LinuxPort;

/// <summary>x:Name on a column, a row or a transform. WPF gives those a field too; Avalonia only gives controls one. The name
/// moves off the element, the control holding it gets one when it has none, and the code-behind gets a property that reads the
/// part from its control.</summary>
internal static class NamedParts
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Takes the names off in the document and says how the code reaches each part.</summary>
    public static List<(string Type, string Name, string Value)> Take(XDocument page)
    {
        var parts = new List<(string, string, string)>();
        var made = 0;
        foreach (var e in page.Root!.Descendants().Where(e => IsPart(e.Name.LocalName)).ToList())
        {
            if ((e.Attribute(X + "Name") ?? e.Attribute("Name")) is not { } name) continue;
            if (e.Ancestors().Any(a => a.Name.LocalName is "DataTemplate" or "ControlTemplate" or "ItemsPanelTemplate" or "Style")) continue;
            var (host, path) = Place(e);
            var hostName = host == page.Root ? "this" : (host.Attribute(X + "Name") ?? host.Attribute("Name"))?.Value;
            if (hostName is null) host.Add(new XAttribute(X + "Name", hostName = $"Part{++made}"));
            var type = (e.Name.LocalName is "ColumnDefinition" or "RowDefinition" ? "Avalonia.Controls." : "Avalonia.Media.") + e.Name.LocalName;
            parts.Add((type, name.Value, $"({type}){path.Replace("@", hostName)}"));
            name.Remove();
        }
        return parts;
    }

    /// <summary>The control holding a part, and the way from it ("@.ColumnDefinitions[1]").</summary>
    private static (XElement Host, string Path) Place(XElement e)
    {
        var parent = e.Parent!;
        var index = parent.Elements().Where(s => !s.Name.LocalName.Contains('.')).ToList().IndexOf(e);
        if (parent.Name.LocalName == "TransformGroup")
        {
            var (host, group) = Place(parent);
            return (host, $"((Avalonia.Media.TransformGroup){group}).Children[{index}]");
        }
        var property = parent.Name.LocalName[(parent.Name.LocalName.IndexOf('.') + 1)..];
        return (parent.Parent!, property switch
        {
            "ColumnDefinitions" or "RowDefinitions" => $"@.{property}[{index}]",
            "LayoutTransform" => "El.GetLayoutTransform(@)!",
            _ => $"@.{property}!"
        });
    }

    private static bool IsPart(string type) => type is "ColumnDefinition" or "RowDefinition" || type.EndsWith("Transform", StringComparison.Ordinal)
        || type.EndsWith("Brush", StringComparison.Ordinal) || type.EndsWith("Effect", StringComparison.Ordinal);

    /// <summary>The properties for the code-behind of the page <paramref name="xaml"/>; empty when it names no such part.</summary>
    public static string Members(string xaml)
    {
        var page = XDocument.Load(xaml);
        var parts = Take(page);
        if (parts.Count == 0) return "";
        var sb = new StringBuilder($"\npartial class {Regex.Replace(page.Root!.Attribute(X + "Class")!.Value, @".*\.", "")}\n{{\n");
        foreach (var (type, name, value) in parts) sb.Append($"    private {type} {name} => {value};\n");
        return sb.Append("}\n").ToString();
    }
}
