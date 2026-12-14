using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Translapp.Core.Books;

/// <summary>
/// One inline element of a block (em, i, b, span, a, sup …).
/// The original <see cref="XElement"/> is kept, so rebuilding a translated paragraph clones
/// the very same element — attributes, namespaces and nesting cannot drift.
/// </summary>
public sealed class InlinePart
{
    public int Id { get; init; }
    public bool IsOpen { get; init; }
    public XElement Element { get; init; } = new("span");
    public bool IsEmpty => Element.IsEmpty;
}

/// <summary>
/// One translatable block of a book — a paragraph, a heading, a list item, a table cell.
/// <see cref="Template"/> is the block text with ⟦n⟧ / ⟦/n⟧ markers in place of inline
/// markup, so the model may move words across a tag boundary without breaking the XHTML.
/// </summary>
public sealed class BookBlock
{
    public int Index { get; set; }
    public string DocPath { get; init; } = "";

    /// <summary>
    /// Settable on purpose: a converter that emits one paragraph per printed line leaves words
    /// cut in half, and <see cref="BookDocument"/> glues such a pair back into one block.
    /// </summary>
    public string Template { get; set; } = "";

    public List<InlinePart> Parts { get; } = new();

    public string Translated { get; set; } = "";
    public bool Skipped { get; set; }
    public bool Failed { get; set; }
    public bool Unsure { get; set; }

    /// <summary>This block absorbed the paragraph that followed it (a word was cut in two).</summary>
    public bool Joined { get; set; }

    /// <summary>Inline markup could not be restored; the block was written as plain text.</summary>
    public bool LostFormatting { get; set; }

    public string ReadableTemplate => MarkerPattern.Replace(Template, "").Trim();
    public string ReadableTranslated => MarkerPattern.Replace(Translated, "").Trim();

    public static readonly Regex MarkerPattern = new(@"⟦/?\d+⟧", RegexOptions.Compiled);
}

/// <summary>
/// An opened EPUB. The archive stays open until the book is saved: every entry that was
/// not translated is copied byte for byte, which keeps images, fonts, styles and the
/// navigation document exactly as they were.
/// </summary>
public sealed class EpubBook : IDisposable
{
    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "li", "blockquote",
        "td", "th", "dd", "dt", "figcaption", "caption", "address",
        "section", "article", "header", "footer", "aside", "nav", "main", "body"
    };

    private static readonly HashSet<string> SkipTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "pre", "code", "script", "style", "svg", "math", "rt", "rp", "title"
    };

    private readonly FileStream _stream;
    private readonly ZipArchive _zip;

    public string FilePath { get; }
    public List<BookDocument> Documents { get; } = new();
    public List<BookBlock> Blocks { get; } = new();
    public string Title { get; private set; } = "";
    public string Language { get; private set; } = "";
    public string OpfPath { get; private set; } = "";
    public XDocument? Opf { get; private set; }

    private EpubBook(string path, FileStream stream, ZipArchive zip)
    {
        FilePath = path;
        _stream = stream;
        _zip = zip;
    }

    public static EpubBook Open(string path)
    {
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var book = new EpubBook(path, stream, zip);
            book.LoadStructure();
            return book;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private ZipArchiveEntry? FindEntry(string name) =>
        _zip.GetEntry(name) ?? _zip.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));

    private void LoadStructure()
    {
        var container = FindEntry("META-INF/container.xml");
        if (container is not null)
        {
            using var s = container.Open();
            var doc = SafeParse(s);
            if (doc is not null)
            {
                OpfPath = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "rootfile")?
                    .Attribute("full-path")?.Value ?? "";
            }
        }

        if (OpfPath.Length == 0)
            OpfPath = _zip.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase))?.FullName ?? "";

        if (OpfPath.Length == 0)
            throw new InvalidDataException("Nie znaleziono pliku OPF — to nie jest poprawny EPUB.");

        var opfEntry = FindEntry(OpfPath) ?? throw new InvalidDataException($"Brak {OpfPath} w archiwum.");
        XDocument opf;
        using (var s = opfEntry.Open())
            opf = SafeParse(s) ?? throw new InvalidDataException("Nie można odczytać OPF (uszkodzony XML).");

        Opf = opf;
        Title = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim() ?? "";
        Language = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "language")?.Value.Trim() ?? "";

        var baseDir = Path.GetDirectoryName(OpfPath)?.Replace('\\', '/') ?? "";
        var manifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in opf.Descendants().Where(e => e.Name.LocalName == "item"))
        {
            var id = item.Attribute("id")?.Value;
            var href = item.Attribute("href")?.Value;
            var media = item.Attribute("media-type")?.Value ?? "";
            if (id is null || href is null) continue;
            if (!media.Contains("xhtml", StringComparison.OrdinalIgnoreCase) &&
                !media.Contains("html", StringComparison.OrdinalIgnoreCase)) continue;
            manifest[id] = Combine(baseDir, href);
        }

        var spine = opf.Descendants().Where(e => e.Name.LocalName == "itemref")
            .Select(e => e.Attribute("idref")?.Value)
            .Where(v => v is not null).Select(v => v!)
            .ToList();

        if (spine.Count == 0) spine.AddRange(manifest.Keys);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        BeginLoading(this);
        try
        {
        foreach (var id in spine)
        {
            if (!manifest.TryGetValue(id, out var href)) continue;
            if (!seen.Add(href)) continue;

            var entry = FindEntry(href);
            if (entry is null) continue;

            BookDocument doc;
            try
            {
                doc = BookDocument.Load(this, href, entry);
            }
            catch (Exception ex)
            {
                Logger.Warn(global::Translapp.T.Format("{0}: pominięty ({1}).", href, ex.Message));
                continue;
            }

            if (doc.Blocks.Count == 0) continue;

            Documents.Add(doc);
            Blocks.AddRange(doc.Blocks);
        }

        }
        finally
        {
            EndLoading();
        }

        for (var i = 0; i < Blocks.Count; i++) Blocks[i].Index = i;

        if (PrivateUseRepaired > 0)
        {
            Logger.Warn(global::Translapp.T.Format("Naprawiono {0} znaków z private-use area (konwersja PDF→EPUB) w {1} plikach. Tekst jest teraz czytelny.", PrivateUseRepaired, PrivateUseFiles.Count));
        }

        Logger.Info($"EPUB „{Path.GetFileName(FilePath)}”: {Documents.Count} dokumentów, " +
                    $"{Blocks.Count} akapitów{(Title.Length > 0 ? $", tytuł: {Title}" : "")}");
    }

    internal static string Combine(string baseDir, string href)
    {
        href = Uri.UnescapeDataString(href.Split('#')[0]);
        var combined = baseDir.Length == 0 ? href : baseDir.TrimEnd('/') + "/" + href;
        var parts = new List<string>();
        foreach (var seg in combined.Replace('\\', '/').Split('/'))
        {
            if (seg == "." || seg.Length == 0) continue;
            if (seg == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(seg);
        }
        return string.Join("/", parts);
    }

    /// <summary>
    /// XML parsing with the two safety nets an EPUB needs: HTML named entities
    /// (&amp;nbsp; is not defined in XML) are decoded first, and a document that still
    /// refuses to parse returns <c>null</c> so the caller can switch to tag-level mode.
    /// </summary>
    internal static XDocument? SafeParse(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return SafeParse(reader.ReadToEnd());
    }

    private static readonly Regex NamedEntity = new(@"&[a-zA-Z][a-zA-Z0-9]{1,8};", RegexOptions.Compiled);

    /// <summary>The five entities XML defines itself; everything else must be decoded.</summary>
    private static readonly HashSet<string> XmlEntities = new(StringComparer.OrdinalIgnoreCase)
    {
        "&amp;", "&lt;", "&gt;", "&quot;", "&apos;"
    };

    internal static XDocument? SafeParse(string xml)
    {
        // HTML named entities (&nbsp;, &hellip;, …) are undefined in XML and abort parsing.
        // The five XML entities must stay as they are: decoding &amp; into & would corrupt
        // the document and every "&" in the text.
        var cleaned = NamedEntity.Replace(xml, m =>
        {
            if (XmlEntities.Contains(m.Value)) return m.Value;
            var decoded = System.Net.WebUtility.HtmlDecode(m.Value);
            return decoded == m.Value ? m.Value : decoded;
        });

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                CheckCharacters = false,
                IgnoreWhitespace = false
            };
            using var sr = new StringReader(cleaned);
            using var xr = XmlReader.Create(sr, settings);
            return XDocument.Load(xr, LoadOptions.PreserveWhitespace);
        }
        catch (Exception ex)
        {
            Logger.Warn(global::Translapp.T.Format("XHTML nie parsuje się jako XML ({0}) — użyję trybu tekstowego.", ex.Message));
            return null;
        }
    }

    /// <summary>
    /// Total private-use characters repaired for this book, and the files they came from.
    /// Reported once at load so the user learns the source file was a PDF conversion.
    /// </summary>
    public int PrivateUseRepaired { get; private set; }
    public List<string> PrivateUseFiles { get; } = new();

    private void CountPrivateUse(string docPath, int count)
    {
        PrivateUseRepaired += count;
        if (!PrivateUseFiles.Contains(docPath)) PrivateUseFiles.Add(docPath);
    }

    /// <summary>Static relay so BookDocument can report without knowing the book instance.</summary>
    private static EpubBook? _loading;

    internal static void NotePrivateUse(string docPath, int count) => _loading?.CountPrivateUse(docPath, count);

    internal static void BeginLoading(EpubBook book) => _loading = book;
    internal static void EndLoading() => _loading = null;

    internal string ReadEntryText(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Writes the new EPUB. The mimetype entry is first and stored uncompressed, as the
    /// specification requires; translated documents are written back under the same names,
    /// so the spine, the table of contents and every internal link keep pointing correctly.
    /// </summary>
    public void SaveAs(string outputPath, string? newLanguage, bool markTitle, string suffix = "tłumaczenie")
    {
        var tmp = outputPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);

        var rewritten = Documents.ToDictionary(d => d.Path, d => d, StringComparer.OrdinalIgnoreCase);

        using (var outStream = File.Create(tmp))
        using (var outZip = new ZipArchive(outStream, ZipArchiveMode.Create))
        {
            var mime = outZip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (var w = new StreamWriter(mime.Open(), new UTF8Encoding(false)))
                w.Write("application/epub+zip");

            foreach (var entry in _zip.Entries)
            {
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                if (entry.FullName.Equals("mimetype", StringComparison.OrdinalIgnoreCase)) continue;

                if (rewritten.TryGetValue(entry.FullName, out var doc) && doc.Changed)
                {
                    WriteText(outZip, entry.FullName, doc.Serialize());
                    continue;
                }

                if (Opf is not null && entry.FullName.Equals(OpfPath, StringComparison.OrdinalIgnoreCase))
                {
                    WriteText(outZip, entry.FullName, BuildOpf(newLanguage, markTitle, suffix));
                    continue;
                }

                var copy = outZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var src = entry.Open();
                using var dst = copy.Open();
                src.CopyTo(dst);
            }
        }

        if (File.Exists(outputPath)) File.Delete(outputPath);
        File.Move(tmp, outputPath);
        Logger.Success(global::Translapp.T.Format("Zapisano EPUB: {0}", outputPath));
    }

    private static void WriteText(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    private string BuildOpf(string? newLanguage, bool markTitle, string suffix)
    {
        var doc = new XDocument(Opf!);

        if (!string.IsNullOrWhiteSpace(newLanguage))
        {
            var langEl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "language");
            if (langEl is not null) langEl.Value = newLanguage!;
        }

        if (markTitle)
        {
            var titleEl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "title");
            if (titleEl is not null && titleEl.Value.Trim().Length > 0)
            {
                var t = titleEl.Value.Trim();

                // Idempotent: re-running a translation must not produce "(Übersetzung) (Übersetzung)".
                if (!t.Contains($"({suffix}", StringComparison.OrdinalIgnoreCase))
                    titleEl.Value = $"{t} ({suffix})";
            }
        }

        var body = doc.ToString(SaveOptions.DisableFormatting);
        body = body.Replace("<?xml version=\"1.0\" encoding=\"utf-16\"?>", "", StringComparison.OrdinalIgnoreCase);
        body = body.Replace("<?xml version=\"1.0\" encoding=\"utf-8\"?>", "", StringComparison.OrdinalIgnoreCase);

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + Environment.NewLine + body.TrimStart();
    }

    public static bool IsBlockTag(string localName) => BlockTags.Contains(localName);
    public static bool IsSkipTag(string localName) => SkipTags.Contains(localName);

    public void Dispose()
    {
        _zip.Dispose();
        _stream.Dispose();
    }
}

/// <summary>
/// One XHTML document of the spine, parsed into blocks. Two code paths exist: the normal
/// one rebuilds the DOM after translation, and a fallback that keeps the raw markup and
/// swaps only text runs — so a file with broken XML still gets translated.
/// </summary>
public sealed class BookDocument
{
    public string Path { get; }
    public List<BookBlock> Blocks { get; } = new();
    public bool Changed { get; private set; }

    /// <summary>Paragraphs that were glued together because a word was cut across them.</summary>
    public int JoinedBlocks { get; private set; }

    private XDocument? _doc;
    private readonly List<XElement> _containers = new();

    /// <summary>
    /// Elements that must be dropped from the DOM when a joined block is written. A word cut
    /// across two paragraphs means two source elements but one translated paragraph: the text
    /// goes into the first element and the second one would leave an empty line behind.
    /// </summary>
    private readonly List<List<XElement>> _drops = new();
    private string _raw = "";

    // Fallback mode: text runs of the raw markup, in document order.
    private readonly List<(string Before, string After)> _runs = new();
    private bool _fallback;

    private BookDocument(string path) => Path = path;

    public static BookDocument Load(EpubBook book, string path, ZipArchiveEntry entry)
    {
        var raw = book.ReadEntryText(entry);

        // PDF->EPUB converters leave Polish letters in the Unicode private-use area, which
        // every reader shows as boxes. Repair before parsing so the blocks, the preview, the
        // prompt and the rebuilt file all carry real characters.
        var text = ScriptRepair.Fix(raw);
        if (!ReferenceEquals(text, raw) && ScriptRepair.ContainsPrivateUse(raw))
            EpubBook.NotePrivateUse(path, ScriptRepair.CountPrivateUse(raw));

        var doc = EpubBook.SafeParse(text);

        var result = new BookDocument(path);

        if (doc?.Root is null)
        {
            result._raw = text;
            result._fallback = true;
            result.ExtractFallback();
            return result;
        }

        result._doc = doc;
        var body = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "body") ?? doc.Root!;
        result.Walk(body, depth: 0);

        // PDF->EPUB converters emit one <p> per printed line, so a word broken at the right
        // margin arrives as two paragraphs ending with a hyphen: "…Forsch-" and "ung…".
        // Translating those separately produces "…Forsch-" / "ung…" in the target text —
        // a fragment nobody can read. Glue the pair back into one block before anything else.
        result.JoinHyphenatedNeighbours();
        return result;
    }

    /// <summary>Characters a line break may leave at the end of a word.</summary>
    private static bool IsHyphen(char c) => c is '-' or '\u2010' or '\u2011' or '\u00AD';

    /// <summary>
    /// Position of the last character a reader can see, skipping trailing ⟦/n⟧ markers AND
    /// whitespace — pretty-printed XHTML leaves a newline and an indent after every closed tag,
    /// so the closing marker is rarely the last thing in the string.
    /// Returns -1 when the block has no visible character at all.
    /// </summary>
    private static int LastVisibleIndex(string template)
    {
        var end = template.Length;
        while (end > 0)
        {
            var ch = template[end - 1];
            if (char.IsWhiteSpace(ch))
            {
                end--;
                continue;
            }

            if (ch != '⟧') return end - 1;

            var open = template.LastIndexOf('⟦', end - 1);
            if (open < 0) return end - 1;
            end = open;
        }
        return -1;
    }

    /// <summary>
    /// The first visible character, skipping leading ⟦n⟧ markers and whitespace, and its index.
    /// </summary>
    private static (int Index, char Ch) FirstVisible(string template)
    {
        var pos = 0;
        while (pos < template.Length)
        {
            var ch = template[pos];
            if (char.IsWhiteSpace(ch))
            {
                pos++;
                continue;
            }

            if (ch != '⟦') return (pos, ch);

            var close = template.IndexOf('⟧', pos);
            if (close < 0) return (-1, '\0');
            pos = close + 1;
        }
        return (-1, '\0');
    }

    /// <summary>
    /// Merges a block into the one before it when the earlier one ends with a hyphen and the
    /// later one continues with a lowercase letter — the typographic signature of a word cut
    /// at the margin. An uppercase continuation is deliberately NOT joined: "Nord-" / "Süd" is
    /// a real compound hyphen in German, and gluing it would produce "NordSüd".
    /// </summary>
    private bool TryAbsorb(BookBlock target, BookBlock next)
    {
        var hyphenAt = LastVisibleIndex(target.Template);
        if (hyphenAt < 1 || !IsHyphen(target.Template[hyphenAt])) return false;

        // "…word -" (space before the hyphen) is a dash, not a word break.
        if (char.IsWhiteSpace(target.Template[hyphenAt - 1])) return false;

        // The hyphen alone is not a word: nothing to glue onto.
        var hasLetter = false;
        for (var i = 0; i < hyphenAt; i++)
            if (char.IsLetter(target.Template[i])) { hasLetter = true; break; }
        if (!hasLetter) return false;

        var (firstAt, firstCh) = FirstVisible(next.Template);
        if (firstAt < 0 || !char.IsLower(firstCh)) return false;

        // Everything between the hyphen and the end must be closing markers or the whitespace
        // around them; a stray letter means the hyphen was not the last visible character and
        // the pair must not be joined.
        for (var i = hyphenAt + 1; i < target.Template.Length; i++)
        {
            var ch = target.Template[i];
            if (char.IsWhiteSpace(ch)) continue;
            if (ch is not ('⟦' or '⟧' or '/' or >= '0' and <= '9')) return false;
        }

        // Renumber the absorbed block's markers so the two paragraphs cannot share tag ids.
        var offset = target.Parts.Count == 0 ? 0 : target.Parts.Max(p => p.Id) + 1;

        var shifted = MarkerId.Replace(next.Template, m =>
        {
            var digits = m.Value.Trim('⟦', '⟧', '/');
            return m.Value.Contains('/')
                ? "⟦/" + (int.Parse(digits) + offset) + "⟧"
                : "⟦" + (int.Parse(digits) + offset) + "⟧";
        });

        // The hyphen goes and the closing markers move BEHIND the joined word. Two wrong
        // answers to avoid: leaving them where they were emphasises half a word ("<em>Forsch</em>"
        // + "ung"), and moving them to the very end of the merged paragraph italicises the
        // whole rest of the text. So they go right after the word that was being completed.
        var head = target.Template[..hyphenAt];
        var tail = target.Template[(hyphenAt + 1)..];
        target.Template = head + shifted.Insert(EndOfFirstWord(shifted), tail);

        foreach (var part in next.Parts)
        {
            target.Parts.Add(new InlinePart
            {
                Id = part.Id + offset,
                IsOpen = part.IsOpen,
                Element = part.Element
            });
        }

        target.Joined = true;
        return true;
    }

    /// <summary>
    /// Index just past the first run of letters in <paramref name="text"/>, skipping a leading
    /// ⟦n⟧ marker. This is where the inline elements that were open at the line break must
    /// close, so emphasis covers the completed word and stops there.
    /// </summary>
    private static int EndOfFirstWord(string text)
    {
        var i = 0;

        // Step over a leading opening marker: it belongs before the word, not inside it.
        if (i < text.Length && text[i] == '⟦')
        {
            var close = text.IndexOf('⟧', i);
            if (close >= 0) i = close + 1;
        }

        var start = i;
        while (i < text.Length && (char.IsLetter(text[i]) || text[i] == '\'' || text[i] == '’')) i++;

        // Nothing word-like found: fall back to the whole string rather than splitting a marker.
        return i > start ? i : text.Length;
    }

    /// <summary>
    /// Rebuilds <see cref="Blocks"/> so every word cut at the margin becomes one paragraph,
    /// keeping <see cref="_containers"/> and <see cref="_drops"/> aligned with it.
    /// </summary>
    private void JoinHyphenatedNeighbours()
    {
        if (_fallback || Blocks.Count < 2 || _containers.Count != Blocks.Count) return;

        var blocks = new List<BookBlock>(Blocks.Count);
        var containers = new List<XElement>(Blocks.Count);
        var drops = new List<List<XElement>>(Blocks.Count);
        var joined = 0;

        for (var i = 0; i < Blocks.Count; i++)
        {
            var block = Blocks[i];
            var container = _containers[i];
            var drop = new List<XElement>();
            var last = i;

            while (last + 1 < Blocks.Count && TryAbsorb(block, Blocks[last + 1]))
            {
                drop.Add(_containers[last + 1]);
                last++;
            }

            blocks.Add(block);
            containers.Add(container);
            drops.Add(drop);
            joined += drop.Count;
            i = last;
        }

        if (joined == 0) return;

        Blocks.Clear();
        Blocks.AddRange(blocks);
        _containers.Clear();
        _containers.AddRange(containers);
        _drops.Clear();
        _drops.AddRange(drops);
        JoinedBlocks = joined;
    }

    private static readonly Regex MarkerId = new(@"⟦/?\d+⟧", RegexOptions.Compiled);

    /// <summary>
    /// Walks the tree and turns every leaf block element into one block. An element that
    /// contains other blocks is descended into, so &lt;div&gt;&lt;p&gt;…&lt;/p&gt;&lt;/div&gt;
    /// yields one block per paragraph instead of one per div.
    /// </summary>
    private void Walk(XElement parent, int depth)
    {
        if (depth > 80) return;

        foreach (var child in parent.Elements())
        {
            var name = child.Name.LocalName;
            if (EpubBook.IsSkipTag(name)) continue;

            var hasBlockChild = child.Elements().Any(e => EpubBook.IsBlockTag(e.Name.LocalName));
            if (hasBlockChild)
            {
                Walk(child, depth + 1);
                continue;
            }

            var hasText = child.Nodes().Any(n => n is XText t && t.Value.Trim().Length > 0);
            if (EpubBook.IsBlockTag(name) || child.HasElements || hasText)
                AddContainer(child);
        }
    }

    private void AddContainer(XElement el)
    {
        var parts = new List<InlinePart>();
        var sb = new StringBuilder();
        var counter = 0;
        Flatten(el, sb, parts, ref counter);

        var template = sb.ToString();
        if (template.Trim().Length == 0) return;
        if (!template.Any(char.IsLetter)) return;

        var block = new BookBlock { DocPath = Path, Template = template };
        block.Parts.AddRange(parts);

        Blocks.Add(block);
        _containers.Add(el);
    }

    private static void Flatten(XElement parent, StringBuilder sb, List<InlinePart> parts, ref int counter)
    {
        foreach (var node in parent.Nodes())
        {
            switch (node)
            {
                case XText t:
                    // XCData derives from XText, so both arrive here.
                    sb.Append(t.Value);
                    break;

                case XElement e:
                {
                    if (EpubBook.IsSkipTag(e.Name.LocalName)) break;

                    var id = counter++;
                    parts.Add(new InlinePart { Id = id, IsOpen = true, Element = e });
                    sb.Append('⟦').Append(id).Append('⟧');

                    if (!e.IsEmpty)
                    {
                        Flatten(e, sb, parts, ref counter);
                        parts.Add(new InlinePart { Id = id, IsOpen = false, Element = e });
                        sb.Append("⟦/").Append(id).Append('⟧');
                    }
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Puts one translated block back into the DOM by cloning the original inline elements
    /// and re-nesting them according to the markers in the translated text. Returns
    /// <c>false</c> when the markers do not line up — the caller retries once and then
    /// falls back to plain text, which is worse typographically but never breaks the XML.
    /// </summary>
    public bool ApplyBlock(int blockIndexInDoc, string translated)
    {
        if (_fallback) return ApplyFallback(blockIndexInDoc, translated);
        if (blockIndexInDoc < 0 || blockIndexInDoc >= Blocks.Count) return false;

        var block = Blocks[blockIndexInDoc];
        var nodes = BuildNodes(block, translated, out var ok);
        if (!ok) return false;

        _containers[blockIndexInDoc].ReplaceNodes(nodes);
        DropAbsorbed(blockIndexInDoc);
        Changed = true;
        return true;
    }

    /// <summary>
    /// Removes the paragraphs that were glued into this one, so the joined text does not leave
    /// an empty block behind. Called on every successful write, including the plain-text retry.
    /// </summary>
    private void DropAbsorbed(int blockIndexInDoc)
    {
        if (blockIndexInDoc < 0 || blockIndexInDoc >= _drops.Count) return;

        foreach (var element in _drops[blockIndexInDoc])
        {
            // A converter sometimes wraps each line in its own <div>; removing the element is
            // then enough. Only when the parent is left holding nothing but whitespace does the
            // parent itself go — its siblings may still carry the rest of the book.
            var parent = element.Parent;
            element.Remove();

            if (parent is not null &&
                !parent.Nodes().Any(n => n is XElement) &&
                !parent.Nodes().Any(n => n is XText t && t.Value.Trim().Length > 0) &&
                parent.Parent is not null)
            {
                parent.Remove();
            }
        }
    }

    private static List<XNode> BuildNodes(BookBlock block, string translated, out bool ok)
    {
        ok = true;
        var opens = block.Parts.Where(p => p.IsOpen).ToDictionary(p => p.Id);
        var closes = block.Parts.Where(p => !p.IsOpen).Select(p => p.Id).ToHashSet();

        var nodes = new List<XNode>();
        var stack = new Stack<(int Id, XElement Element)>();
        XElement? current = null;
        var text = new StringBuilder();

        void FlushText()
        {
            if (text.Length == 0) return;
            var value = text.ToString();
            text.Clear();
            if (current is not null) current.Add(new XText(value));
            else nodes.Add(new XText(value));
        }

        for (var pos = 0; pos < translated.Length; pos++)
        {
            var ch = translated[pos];
            if (ch != '⟦')
            {
                text.Append(ch);
                continue;
            }

            var end = translated.IndexOf('⟧', pos);
            if (end < 0)
            {
                text.Append(ch);
                continue;
            }

            var marker = translated.Substring(pos + 1, end - pos - 1);
            var isClose = marker.StartsWith("/", StringComparison.Ordinal);
            var idText = isClose ? marker[1..] : marker;

            if (!int.TryParse(idText.Trim(), out var id))
            {
                // Not one of our markers — keep the characters verbatim.
                text.Append('⟦').Append(marker).Append('⟧');
                pos = end;
                continue;
            }

            pos = end;
            FlushText();

            if (isClose)
            {
                if (!closes.Contains(id))
                {
                    ok = false;
                    continue;
                }

                if (stack.Count == 0 || stack.Peek().Id != id)
                {
                    ok = false;
                    continue;
                }

                current = stack.Count > 1 ? stack.ElementAt(1).Element : null;
                stack.Pop();
                continue;
            }

            if (!opens.TryGetValue(id, out var part))
            {
                ok = false;
                continue;
            }

            var original = part.Element;
            var element = new XElement(original.Name,
                original.Attributes().Select(a => new XAttribute(a.Name, a.Value)));

            if (current is not null) current.Add(element);
            else nodes.Add(element);

            if (!original.IsEmpty)
            {
                stack.Push((id, element));
                current = element;
            }
        }

        FlushText();

        // Any inline element still open means the model dropped a closing marker.
        if (stack.Count != 0) ok = false;
        if (nodes.Count == 0) ok = false;

        // Namespaces: the rebuilt elements carry the document's default namespace only if
        // the source used it. When the parent declares xmlns, XElement(name) inherits it
        // through the container we replace into, so nothing else is needed here.
        return nodes;
    }

    /// <summary>
    /// Fallback for documents that do not parse as XML: every text run between tags becomes
    /// its own block, and the tags are left exactly as they were.
    /// </summary>
    private void ExtractFallback()
    {
        foreach (Match m in TagSplitter.Matches(_raw))
        {
            var value = m.Value;
            if (value.StartsWith("<", StringComparison.Ordinal)) continue;
            var trimmed = value.Trim();
            if (trimmed.Length < 2 || !trimmed.Any(char.IsLetter)) continue;

            Blocks.Add(new BookBlock { DocPath = Path, Template = trimmed });
            _runs.Add((value, value));
        }
    }

    private bool ApplyFallback(int index, string translated)
    {
        if (index < 0 || index >= _runs.Count) return false;

        var before = _runs[index].Before;
        var leading = before.Length - before.TrimStart().Length;
        var trailing = before.Length - before.TrimEnd().Length;

        _runs[index] = (before, new string(' ', leading) + translated.Trim() + new string(' ', trailing));
        Changed = true;
        return true;
    }

    private static readonly Regex TagSplitter = new(@"(?s)<[^>]+>|[^<]+", RegexOptions.Compiled);

    public string Serialize()
    {
        if (_fallback)
        {
            var sb = new StringBuilder();
            var runIndex = 0;
            foreach (Match m in TagSplitter.Matches(_raw))
            {
                var value = m.Value;
                if (value.StartsWith("<", StringComparison.Ordinal))
                {
                    sb.Append(value);
                    continue;
                }

                if (runIndex < _runs.Count && _runs[runIndex].Before == value)
                {
                    sb.Append(_runs[runIndex].After);
                    runIndex++;
                }
                else
                {
                    sb.Append(value);
                }
            }
            return sb.ToString();
        }

        return WriteXhtml(_doc!);
    }

    /// <summary>
    /// Serializes a document as UTF-8 XHTML. XmlWriter writing into a StringBuilder always
    /// declares utf-16 regardless of settings, which makes strict readers reject the file, so
    /// the document goes through a StringWriter that reports UTF-8 as its encoding.
    /// </summary>
    private static string WriteXhtml(XDocument doc)
    {
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = false,
            Indent = false,
            CheckCharacters = false
        };

        using var sw = new Utf8StringWriter();
        using (var writer = XmlWriter.Create(sw, settings))
            doc.Save(writer);

        return sw.ToString();
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public Utf8StringWriter() : base(System.Globalization.CultureInfo.InvariantCulture) { }
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
