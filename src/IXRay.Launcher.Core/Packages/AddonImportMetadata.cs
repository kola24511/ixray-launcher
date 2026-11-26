using System.Text.RegularExpressions;

namespace IXRay.Launcher.Core.Packages;

// Smart import only needs the scalar and list forms of these top-level fields.
internal sealed record AddonImportMetadata(string? Name, IReadOnlyList<string> Platforms, IReadOnlyList<string> Dependencies)
{
    private static readonly Regex Field = new(@"^(name|platform|depends)\s*:\s*(.*)$");
    private static readonly Regex ListItem = new(@"^\s*-\s+(.+)$");
    private static readonly Regex Comment = new(@"\s+#.*$");

    public bool SupportsGame(string gameId)
        => Platforms.Count == 0 || Platforms.Contains(gameId, StringComparer.Ordinal);

    public static AddonImportMetadata Read(TextReader reader)
    {
        var buffer = new char[16 * 1024 + 1];
        var length = reader.ReadBlock(buffer, 0, buffer.Length);
        if (length == buffer.Length) return new(null, [], []);

        var fields = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? current = null;
        using var lines = new StringReader(new string(buffer, 0, length));
        while (lines.ReadLine() is { } raw)
        {
            var line = Comment.Replace(raw, "").TrimEnd();
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;

            var field = Field.Match(line);
            if (field.Success)
            {
                var key = field.Groups[1].Value;
                var value = field.Groups[2].Value;
                var values = key != "name" && value.StartsWith('[') && value.EndsWith(']')
                    ? value[1..^1].Split(',') : new[] { value };
                var parsed = values.Select(Unquote).Where(item => item.Length > 0).ToList();
                fields[key] = parsed;
                current = value.Length == 0 && key != "name" ? parsed : null;
            }
            else if (current is not null && ListItem.Match(line) is { Success: true } item)
            {
                var value = Unquote(item.Groups[1].Value);
                if (value.Length > 0) current.Add(value);
            }
            else current = null;
        }

        return new(fields.GetValueOrDefault("name")?.FirstOrDefault(),
            fields.GetValueOrDefault("platform") ?? [], fields.GetValueOrDefault("depends") ?? []);
    }

    private static string Unquote(string value) => value.Trim().Trim('\'', '"');
}
