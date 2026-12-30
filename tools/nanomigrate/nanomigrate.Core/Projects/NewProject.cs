// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace nanoFramework.Tools.NanoMigrate.Projects;

/// <summary>
/// The SDK-style project that is being put together.
/// </summary>
public sealed class NewProject
{
    private readonly List<(int Source, XElement Group)> _propertyGroups = [];
    private readonly List<XElement> _addedProperties = [];
    private readonly List<(string? Condition, XElement Item)> _items = [];

    public string SdkVersion { get; set; } = "";

    public List<XElement> PackageReferences { get; } = [];

    public List<XElement> ProjectReferences { get; } = [];

    /// <summary>Items that go in the package.</summary>
    public List<XElement> PackItems { get; } = [];

    /// <summary>Imports, targets and other elements that are copied.</summary>
    public List<XElement> Copied { get; } = [];

    /// <summary>Imports of shared projects. They go last.</summary>
    public List<XElement> SharedImports { get; } = [];

    /// <summary>Copies a property of the old project, in its group.</summary>
    public void CopyProperty(
        int group,
        string? groupCondition,
        XElement property)
    {
        if (_propertyGroups.Count == 0 || (string?)_propertyGroups[^1].Group.Attribute("Condition") != groupCondition)
        {
            var element = new XElement("PropertyGroup");

            if (groupCondition is not null)
            {
                element.SetAttributeValue("Condition", groupCondition);
            }

            _propertyGroups.Add((group, element));
        }

        _propertyGroups[^1].Group.Add(property);
    }

    /// <summary>Adds a property that the tool writes.</summary>
    public void SetProperty(
        string name,
        string value,
        string? condition = null)
    {
        _addedProperties.RemoveAll(p => p.Name.LocalName == name && (string?)p.Attribute("Condition") == condition);

        var property = new XElement(name, value);

        if (condition is not null)
        {
            property.SetAttributeValue("Condition", condition);
        }

        _addedProperties.Add(property);
    }

    public string? GetProperty(string name) =>
        _addedProperties.Concat(_propertyGroups.SelectMany(g => g.Group.Elements()))
            .LastOrDefault(p => string.Equals(p.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;

    public void AddItem(
        XElement item,
        string? condition = null) => _items.Add((condition, item));

    public static XElement Item(
        string type,
        string attribute,
        string value,
        IEnumerable<KeyValuePair<string, string>>? metadata = null)
    {
        var item = new XElement(type, new XAttribute(attribute, value));

        foreach ((string name, string content) in metadata ?? [])
        {
            item.Add(new XElement(name, content));
        }

        return item;
    }

    /// <summary>A copy of an element without the MSBuild 2003 namespace.</summary>
    public static XElement Strip(XElement element) =>
        new(
            element.Name.LocalName,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new XAttribute(a.Name.LocalName, a.Value)),
            element.Nodes().Select(n => n is XElement child ? Strip(child) : n));

    public string Write(string newLine)
    {
        var blocks = new List<XElement>();
        List<XElement> groups = [.. _propertyGroups.Select(g => new XElement(g.Group))];

        if (_addedProperties.Count > 0)
        {
            XElement? target = groups.FirstOrDefault(g => g.Attribute("Condition") is null);

            if (target is null)
            {
                target = new XElement("PropertyGroup");
                groups.Insert(0, target);
            }

            target.Add(_addedProperties);
        }

        blocks.AddRange(groups);
        AddGroup(blocks, PackageReferences);
        AddGroup(blocks, ProjectReferences);

        // consecutive items with the same condition share a group
        foreach ((string? condition, XElement item) in _items)
        {
            XElement? last = blocks.LastOrDefault();

            if (last is null || last.Annotation<ItemsMarker>() is null || (string?)last.Attribute("Condition") != condition)
            {
                last = new XElement("ItemGroup");
                last.AddAnnotation(new ItemsMarker());

                if (condition is not null)
                {
                    last.SetAttributeValue("Condition", condition);
                }

                blocks.Add(last);
            }

            last.Add(item);
        }

        AddGroup(blocks, PackItems);
        blocks.AddRange(Copied);
        blocks.AddRange(SharedImports);

        var builder = new StringBuilder();
        builder.Append($"<Project Sdk=\"nanoFramework.NET.Sdk/{SdkVersion}\">").Append(newLine);

        foreach (XElement block in blocks)
        {
            builder.Append(newLine).Append(Serialize(block, newLine)).Append(newLine);
        }

        builder.Append(newLine).Append("</Project>").Append(newLine);

        return builder.ToString();
    }

    private static void AddGroup(
        List<XElement> blocks,
        List<XElement> items)
    {
        if (items.Count > 0)
        {
            blocks.Add(new XElement("ItemGroup", items));
        }
    }

    private static string Serialize(
        XElement element,
        string newLine)
    {
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = newLine,
            NewLineHandling = NewLineHandling.Replace,
            ConformanceLevel = ConformanceLevel.Fragment,
        };

        var text = new StringBuilder();

        using (var writer = XmlWriter.Create(text, settings))
        {
            element.WriteTo(writer);
        }

        return "  " + text.ToString().Replace(newLine, newLine + "  ");
    }

    private sealed class ItemsMarker;
}
