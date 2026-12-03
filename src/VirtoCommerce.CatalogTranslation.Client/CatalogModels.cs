using VirtoCommerce.CatalogTranslation.Core;

namespace VirtoCommerce.CatalogTranslation.Client;

/// <summary>A catalog and its languages. Catalogs have an id and a name; there is no catalog code.</summary>
public sealed record CatalogInfo(string Id, string Name, bool IsVirtual, CatalogLanguages Languages);

/// <summary>One category; <see cref="Path"/> is the names below the catalog, e.g. <c>Tools/Power tools/Drills</c>.</summary>
public sealed record CategoryNode(string Id, string? Code, string Name, string? ParentId, IReadOnlyList<string> PathNames)
{
    public const char PathSeparator = '/';

    public string Path => string.Join(PathSeparator, PathNames);

    public int Level => PathNames.Count - 1;
}

/// <summary>All categories of a catalog, with lookup by id, code or path (for <c>--category</c>).</summary>
public sealed class CategoryTree
{
    private readonly Dictionary<string, CategoryNode> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CategoryNode>> _children = new(StringComparer.OrdinalIgnoreCase);

    public CategoryTree(IEnumerable<CategoryNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        foreach (CategoryNode n in nodes)
        {
            _byId[n.Id] = n;
        }

        foreach (CategoryNode n in _byId.Values)
        {
            string parent = n.ParentId is not null && _byId.ContainsKey(n.ParentId) ? n.ParentId : string.Empty;
            if (!_children.TryGetValue(parent, out List<CategoryNode>? list))
            {
                _children[parent] = list = [];
            }

            list.Add(n);
        }

        foreach (List<CategoryNode> list in _children.Values)
        {
            list.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
    }

    public int Count => _byId.Count;

    public IReadOnlyList<CategoryNode> Roots => ChildrenOf(null);

    public bool TryGet(string id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out CategoryNode? node) => _byId.TryGetValue(id, out node);

    public IReadOnlyList<CategoryNode> ChildrenOf(string? id) => _children.TryGetValue(id ?? string.Empty, out List<CategoryNode>? c) ? c : [];

    /// <summary>All categories depth-first, children sorted by name.</summary>
    public IEnumerable<CategoryNode> DepthFirst()
    {
        Stack<CategoryNode> stack = new(Roots.Reverse());
        while (stack.Count > 0)
        {
            CategoryNode n = stack.Pop();
            yield return n;
            foreach (CategoryNode c in ChildrenOf(n.Id).Reverse())
            {
                stack.Push(c);
            }
        }
    }

    public IEnumerable<CategoryNode> Descendants(string id)
    {
        Stack<CategoryNode> stack = new(ChildrenOf(id));
        while (stack.Count > 0)
        {
            CategoryNode n = stack.Pop();
            yield return n;
            foreach (CategoryNode c in ChildrenOf(n.Id))
            {
                stack.Push(c);
            }
        }
    }

    /// <summary>
    /// Finds a category by id, then by code, then by path (<c>Tools/Power tools/Drills</c>, case-insensitive).
    /// Throws when nothing matches or a code / path matches more than one category.
    /// </summary>
    public CategoryNode Resolve(string idCodeOrPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idCodeOrPath);
        string s = idCodeOrPath.Trim();
        if (_byId.TryGetValue(s, out CategoryNode? byId))
        {
            return byId;
        }

        List<CategoryNode> byCode = _byId.Values.Where(n => string.Equals(n.Code, s, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byCode.Count == 1)
        {
            return byCode[0];
        }

        string path = string.Join(CategoryNode.PathSeparator, s.Split(CategoryNode.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        List<CategoryNode> byPath = _byId.Values.Where(n => string.Equals(n.Path, path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byPath.Count == 1)
        {
            return byPath[0];
        }

        List<CategoryNode> ambiguous = byCode.Count > 1 ? byCode : byPath;
        if (ambiguous.Count > 1)
        {
            throw new ArgumentException($"Category '{s}' is ambiguous: {string.Join(", ", ambiguous.Select(n => $"{n.Path} (id {n.Id})"))}. Use the id.", nameof(idCodeOrPath));
        }

        throw new ArgumentException($"No category '{s}' in this catalog. Run 'vc-translate categories' to list them.", nameof(idCodeOrPath));
    }
}
