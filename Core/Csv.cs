using System.Text;

namespace Translapp.Core;

/// <summary>
/// Minimal RFC 4180 CSV reader/writer.
///
/// Written by hand on purpose: glossary terms, repair patterns and prompts all contain
/// commas, quotes and line breaks, and a naive Split(',') corrupts them silently. This
/// parser handles quoted fields, doubled quotes ("") and multi-line values, and the writer
/// always quotes a field that needs it — so an export can be imported back unchanged.
/// </summary>
public static class Csv
{
    /// <summary>
    /// Parses the whole document. Returns rows of fields. Blank trailing lines are dropped;
    /// a single empty field on its own line is kept as a one-element row so the caller can
    /// decide whether to skip it.
    /// </summary>
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();

        var inQuotes = false;
        var fieldStarted = false;
        var i = 0;

        // A BOM sneaks in when the file came from Excel.
        if (text.Length > 0 && text[0] == '\uFEFF') i = 1;

        for (; i < text.Length; i++)
        {
            var c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    // "" inside a quoted field is one literal quote.
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
                continue;
            }

            switch (c)
            {
                case '"' when field.Length == 0:
                    inQuotes = true;
                    fieldStarted = true;
                    break;

                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    fieldStarted = true;
                    break;

                case '\r':
                    // handled together with the following \n
                    break;

                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    if (fieldStarted || row.Count > 1 || row[0].Length > 0) rows.Add(row);
                    row = new List<string>();
                    fieldStarted = false;
                    break;

                default:
                    field.Append(c);
                    fieldStarted = true;
                    break;
            }
        }

        // Last line without a terminating newline.
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    public static List<List<string>> ParseFile(string path) =>
        Parse(File.ReadAllText(path, Encoding.UTF8));

    /// <summary>
    /// Writes rows as CSV. Fields containing a separator, a quote or a line break are
    /// quoted; quotes inside are doubled. Uses CRLF so Excel opens the file correctly.
    /// </summary>
    public static string Write(IEnumerable<IEnumerable<string>> rows, bool bom = true)
    {
        var sb = new StringBuilder();
        if (bom) sb.Append('\uFEFF');

        foreach (var row in rows)
        {
            var first = true;
            foreach (var field in row)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Escape(field));
            }
            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    public static string Escape(string? value)
    {
        var v = value ?? "";
        var needsQuotes = v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r');
        if (!needsQuotes) return v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    public static void WriteFile(string path, IEnumerable<IEnumerable<string>> rows)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        AppInfo.WriteAtomic(path, Write(rows));
    }

    /// <summary>
    /// Header row comparison that ignores case, spaces and a leading BOM.
    ///
    /// Compares only the columns the row actually has: a file written by an older version has
    /// FEWER columns than the current header constant, and requiring an exact count turned the
    /// header line into a data row — which is how a prompt called "nazwa" appeared in the editor.
    /// </summary>
    public static bool IsHeader(List<string> row, params string[] expected)
    {
        if (row.Count == 0) return false;

        // The first column identifies the file; the rest is checked as far as the row goes.
        var first = row[0].Trim().TrimStart('\uFEFF').Replace(" ", "");
        var firstExpected = expected[0].Replace(" ", "");
        if (!first.Equals(firstExpected, StringComparison.OrdinalIgnoreCase)) return false;

        var common = Math.Min(row.Count, expected.Length);
        for (var i = 1; i < common; i++)
        {
            var a = row[i].Trim().TrimStart('\uFEFF').Replace(" ", "");
            var b = expected[i].Replace(" ", "");
            if (!a.Equals(b, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}
