using Ganss.Xss;

namespace VirtoCommerce.CatalogTranslation.Core;

/// <summary>Outcome of <see cref="HtmlAllowList.Validate"/>.</summary>
public sealed class HtmlValidationResult
{
    internal HtmlValidationResult(IReadOnlyList<string> problems)
    {
        Problems = problems;
    }

    public bool IsValid => Problems.Count == 0;

    /// <summary>What the allow-list rejected, e.g. <c>&lt;script&gt;</c> or <c>onclick attribute on &lt;p&gt;</c>.</summary>
    public IReadOnlyList<string> Problems { get; }

    public override string ToString() => IsValid ? "Valid HTML" : "HTML not allowed: " + string.Join(", ", Problems);
}

/// <summary>
/// BR-6: description HTML must pass a fixed allow-list. The text is never rewritten: it is either accepted as typed
/// or rejected with the list of problems. Comments are ignored.
/// </summary>
public sealed class HtmlAllowList
{
    public static readonly IReadOnlyCollection<string> DefaultTags =
    [
        "a", "abbr", "b", "blockquote", "br", "caption", "cite", "code", "col", "colgroup", "dd", "del", "div", "dl", "dt",
        "em", "figcaption", "figure", "h1", "h2", "h3", "h4", "h5", "h6", "hr", "i", "img", "ins", "li", "ol", "p", "pre",
        "s", "small", "span", "strike", "strong", "sub", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "u", "ul",
    ];

    public static readonly IReadOnlyCollection<string> DefaultAttributes =
    [
        "align", "alt", "class", "colspan", "dir", "height", "href", "lang", "rel", "rowspan", "src", "style", "target", "title", "width",
    ];

    public static readonly IReadOnlyCollection<string> DefaultSchemes = ["http", "https", "mailto"];

    private readonly HtmlSanitizer _sanitizer;
    private readonly object _sync = new();
    private List<string>? _problems;

    public HtmlAllowList()
        : this(DefaultTags, DefaultAttributes, DefaultSchemes)
    {
    }

    public HtmlAllowList(IEnumerable<string> tags, IEnumerable<string> attributes, IEnumerable<string> schemes)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(schemes);

        _sanitizer = new HtmlSanitizer();
        Replace(_sanitizer.AllowedTags, tags);
        Replace(_sanitizer.AllowedAttributes, attributes);
        Replace(_sanitizer.AllowedSchemes, schemes);
        _sanitizer.AllowDataAttributes = false;

        // LocalName is the lower-case tag name (NodeName is upper-case for HTML elements)
        _sanitizer.RemovingTag += (_, e) => _problems?.Add($"<{e.Tag.LocalName}>");
        _sanitizer.RemovingAttribute += (_, e) => _problems?.Add($"{e.Attribute.Name} attribute on <{e.Tag.LocalName}>");
        _sanitizer.RemovingStyle += (_, e) => _problems?.Add($"style '{e.Style.Name}' on <{e.Tag.LocalName}>");
        _sanitizer.RemovingAtRule += (_, e) => _problems?.Add($"CSS at-rule on <{e.Tag.LocalName}>");
        _sanitizer.RemovingCssClass += (_, e) => _problems?.Add($"class '{e.CssClass}' on <{e.Tag.LocalName}>");
    }

    public static HtmlAllowList Default { get; } = new();

    public HtmlValidationResult Validate(string? html)
    {
        if (string.IsNullOrEmpty(html) || html.IndexOfAny(['<', '&']) < 0)
        {
            return new HtmlValidationResult([]);
        }

        lock (_sync)
        {
            _problems = [];
            try
            {
                _ = _sanitizer.Sanitize(html);
                return new HtmlValidationResult(_problems.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            }
            finally
            {
                _problems = null;
            }
        }
    }

    private static void Replace(ISet<string> target, IEnumerable<string> values)
    {
        target.Clear();
        foreach (string v in values)
        {
            target.Add(v);
        }
    }
}
