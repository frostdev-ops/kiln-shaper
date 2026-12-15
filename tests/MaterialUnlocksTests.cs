using Kiln;
using KilnShaper.Server;
using Xunit;

namespace KilnShaper.Tests;

public class MaterialUnlocksTests
{
    [Fact]
    public void Config_ids_are_mapped_by_material_number_and_reflected_enum_names()
    {
        Dictionary<byte, bool?> found = [];
        List<KnowledgeQuery> seen = [];
        MaterialUnlocks.AddRows(found, [128, 199, 201], true,
            [71, 1, 0, 73], [688801496, 41, 0, 2097986610], [12, 12, 23, 23], [7, 7, 3, 7],
            [1, 1, 0, 0], [true, false, false, false],
            [("SimpleFlag", 12), ("Extern", 23)], [("Equals", 7), ("GreaterThan", 3)],
            q => { seen.Add(q); return q.Type == KnowledgeQueryType.Extern; });
        Assert.True(found[128]);
        Assert.False(found[199]);
        Assert.True(found[201]);
        Assert.False(found.ContainsKey(129));
        Assert.Equal(new KnowledgeQuery(688801496, KnowledgeQueryType.SimpleFlag, KnowledgeCompare.Equals, 1, true), seen[0]);
        Assert.Equal(new KnowledgeQuery(2097986610, KnowledgeQueryType.Extern, KnowledgeCompare.Equals, 0), seen[1]);
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void Missing_duplicate_unknown_unreadable_and_truncated_requirements_fail_closed()
    {
        Dictionary<byte, bool?> found = [];
        MaterialUnlocks.AddRows(found, [1, 2, 3, 4, 5], false,
            [1, 2, 2, 3, 4], [0, 0, 0, 42, 43], [0, 0, 0, 99, 3], [0, 0, 0, 2, 2],
            [0, 0, 0, 1, 1], [false, false, false, false, false],
            [("SimpleFlag", 3)], [("Equals", 2)], _ => null);
        Assert.True(found[1]);
        Assert.Null(found[2]);
        Assert.Null(found[3]);
        Assert.Null(found[4]);
        Assert.False(found.ContainsKey(5));
        MaterialUnlocks.AddRows(found, [6], false, [6], [], [0], [0], [0], [false], [], [], _ => true);
        Assert.False(found.ContainsKey(6));
    }
}
