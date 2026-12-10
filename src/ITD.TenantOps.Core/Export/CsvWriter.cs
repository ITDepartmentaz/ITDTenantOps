using System.Globalization;
using System.Text;

namespace ITD.TenantOps.Core.Export;

/// <summary>CSV that opens correctly in Excel: UTF-8 with BOM and the list separator of the Windows region.</summary>
public static class CsvWriter
{
    public static string Separator => CultureInfo.CurrentCulture.TextInfo.ListSeparator is { Length: > 0 } s ? s : ",";

    public static void Write(string path, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows, string? separator = null)
    {
        var sep = separator ?? Separator;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(sep, headers.Select(h => Quote(h, sep))));
        foreach (var r in rows) sb.AppendLine(string.Join(sep, r.Select(v => Quote(v, sep))));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string Quote(string? value, string sep)
    {
        value ??= "";
        // neutralise spreadsheet formulas in exported data
        if (value.Length > 0 && "=+-@".Contains(value[0]) && !double.TryParse(value, out _)) value = "'" + value;
        return value.Contains(sep) || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    public static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return s.Length == 0 ? "_" : s;
    }
}
