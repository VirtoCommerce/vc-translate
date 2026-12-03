namespace VirtoCommerce.CatalogTranslation.Client.Tests;

public class CategoryTreeTests
{
    private static CategoryTree Tree() => new(
    [
        new CategoryNode("tools", "tools", "Tools", null, ["Tools"]),
        new CategoryNode("power", "power-tools", "Power tools", "tools", ["Tools", "Power tools"]),
        new CategoryNode("drills", "drill", "Drills", "power", ["Tools", "Power tools", "Drills"]),
        new CategoryNode("garden", "garden", "Garden", null, ["Garden"]),
        new CategoryNode("g-drills", "drill", "Drills", "garden", ["Garden", "Drills"]),
        new CategoryNode("orphan", null, "Orphan", "missing-parent", ["Lost", "Orphan"]),
    ]);

    [Theory]
    [InlineData("power", "power")]
    [InlineData("POWER", "power")]
    [InlineData("power-tools", "power")]
    [InlineData("Tools/Power tools/Drills", "drills")]
    [InlineData(" tools / power TOOLS / drills ", "drills")]
    [InlineData("Garden/Drills", "g-drills")]
    [InlineData("Lost/Orphan", "orphan")]
    public void Resolves_id_code_or_path(string input, string id)
    {
        Assert.Equal(id, Tree().Resolve(input).Id);
    }

    [Fact]
    public void Ambiguous_code_lists_the_candidates()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => Tree().Resolve("drill"));

        Assert.Contains("Tools/Power tools/Drills (id drills)", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Garden/Drills (id g-drills)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_category()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => Tree().Resolve("Kitchen"));

        Assert.Contains("vc-translate categories", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_parent_makes_a_root()
    {
        Assert.Equal(["Garden", "Orphan", "Tools"], Tree().Roots.Select(n => n.Name));
    }

    [Fact]
    public void Descendants_and_children()
    {
        CategoryTree tree = Tree();

        Assert.Equal(["drills", "power"], tree.Descendants("tools").Select(n => n.Id).Order());
        Assert.Empty(tree.Descendants("drills"));
        Assert.Empty(tree.ChildrenOf("nope"));
    }

    [Fact]
    public void Node_path_and_level()
    {
        CategoryNode n = Tree().Resolve("drills".Insert(0, "Tools/Power tools/"));

        Assert.Equal("Tools/Power tools/Drills", n.Path);
        Assert.Equal(2, n.Level);
    }
}
