#!/usr/bin/env -S dotnet --

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

if (args.Length != 4)
{
    Console.Error.WriteLine("Usage: merge-coverage.cs <output> <directory> <file-pattern> <path-prefix>");
    return 1;
}

var (output, directory, pattern, pathPrefix) = (args[0], args[1], args[2], args[3]);

var reports = Directory.GetFiles(directory, pattern, SearchOption.AllDirectories);
if (reports.Length == 0)
{
    Console.Error.WriteLine($"No {pattern} found under {directory}");
    return 1;
}

var files = new Dictionary<string, SourceFile>(StringComparer.Ordinal);
foreach (var report in reports)
{
    foreach (var package in XDocument.Load(report).Descendants("package"))
    {
        foreach (var @class in package.Descendants("class"))
        {
            var path = (string)@class.Attribute("filename")!;
            if (!path.StartsWith(pathPrefix, StringComparison.Ordinal) || path.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            if (!files.TryGetValue(path, out var file))
            {
                files[path] = file = new SourceFile();
            }

            file.Add((string)package.Attribute("name")!, @class.Element("lines")?.Elements("line") ?? []);
        }
    }
}

var packages = files
    .GroupBy(f => f.Value.Package)
    .OrderBy(p => p.Key, StringComparer.Ordinal)
    .Select(p => WithRates(new XElement("package", new XAttribute("name", p.Key)),
        p.SelectMany(f => f.Value.Lines.Values),
        new XElement("classes", p
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => WithRates(
                new XElement("class", new XAttribute("name", Path.GetFileNameWithoutExtension(f.Key)), new XAttribute("filename", f.Key)),
                f.Value.Lines.Values,
                new XElement("methods"),
                new XElement("lines", f.Value.Lines.OrderBy(l => l.Key).Select(l => l.Value.ToXml(l.Key))))))));

var allLines = files.Values.SelectMany(f => f.Lines.Values).ToList();
var coverage = WithRates(new XElement("coverage"), allLines, new XElement("sources"), new XElement("packages", packages));
coverage.Add(
    new XAttribute("lines-covered", allLines.Count(l => l.Hits > 0)),
    new XAttribute("lines-valid", allLines.Count),
    new XAttribute("branches-covered", allLines.Sum(l => l.BranchesCovered)),
    new XAttribute("branches-valid", allLines.Sum(l => l.Branches)),
    new XAttribute("version", "1.9"),
    new XAttribute("timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
{
    coverage.Save(writer);
}

Console.WriteLine($"Merged {reports.Length} reports into {files.Count} files: {output}");
return 0;

static XElement WithRates(XElement element, IEnumerable<Line> lines, params object[] content)
{
    var list = lines as IReadOnlyCollection<Line> ?? lines.ToList();
    element.Add(
        new XAttribute("line-rate", Rate(list.Count(l => l.Hits > 0), list.Count)),
        new XAttribute("branch-rate", Rate(list.Sum(l => l.BranchesCovered), list.Sum(l => l.Branches))),
        new XAttribute("complexity", 0));
    element.Add(content);
    return element;
}

static string Rate(long covered, long valid) =>
    (valid == 0 ? 1 : (double)covered / valid).ToString(CultureInfo.InvariantCulture);

sealed class SourceFile
{
    public string Package { get; private set; } = "";
    public Dictionary<int, Line> Lines { get; } = new();

    // Linked files belong to several assemblies, and reports arrive in no fixed order
    public void Add(string package, IEnumerable<XElement> lines)
    {
        if (Package == "" || string.CompareOrdinal(package, Package) < 0)
        {
            Package = package;
        }

        foreach (var element in lines)
        {
            var number = (int)element.Attribute("number")!;
            if (!Lines.TryGetValue(number, out var line))
            {
                Lines[number] = line = new Line();
            }

            line.Merge(element);
        }
    }
}

sealed partial class Line
{
    public long Hits { get; private set; }
    public int BranchesCovered { get; private set; }
    public int Branches { get; private set; }

    // Reports count the branches taken but not which ones, so take the highest counts
    public void Merge(XElement element)
    {
        Hits += (long)element.Attribute("hits")!;
        var conditions = ConditionCoverage().Match((string?)element.Attribute("condition-coverage") ?? "");
        if (conditions.Success)
        {
            BranchesCovered = Math.Max(BranchesCovered, int.Parse(conditions.Groups[1].Value, CultureInfo.InvariantCulture));
            Branches = Math.Max(Branches, int.Parse(conditions.Groups[2].Value, CultureInfo.InvariantCulture));
        }
    }

    public XElement ToXml(int number)
    {
        var element = new XElement("line",
            new XAttribute("number", number),
            new XAttribute("hits", Hits),
            new XAttribute("branch", Branches > 0 ? "true" : "false"));
        if (Branches > 0)
        {
            element.Add(new XAttribute("condition-coverage", $"{BranchesCovered * 100 / Branches}% ({BranchesCovered}/{Branches})"));
        }

        return element;
    }

    [GeneratedRegex(@"\((\d+)/(\d+)\)")]
    private static partial Regex ConditionCoverage();
}
