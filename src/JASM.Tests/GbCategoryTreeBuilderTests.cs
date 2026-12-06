using GIMI_ModManager.Core.Services.GameBanana;
using GIMI_ModManager.Core.Services.GameBanana.ApiModels;

namespace JASM.Tests;

public class GbCategoryTreeBuilderTests
{
    private static ApiCategoryItem Cat(int id, string name, int itemCount, int categoryCount = 0) => new()
    {
        CategoryId = id,
        Name = name,
        ItemCount = itemCount,
        CategoryCount = categoryCount
    };

    [Fact]
    public async Task BuildAsync_ZzzTopology_PreservesAllCharactersAndNestsSunbringerChildren()
    {
        var topLevel = new List<ApiCategoryItem>
        {
            Cat(30702, "Bangboo Skins", 53, 22),
            Cat(30305, "Character Skins", 5529, 67),
            Cat(29874, "Other/Misc", 283, 1),
            Cat(30395, "UI", 322, 1)
        };

        var zzzCharacters = new List<ApiCategoryItem>
        {
            Cat(30310, "Anby", 120, 0),
            Cat(30311, "Ellen", 350, 0),
            Cat(52084, "Sunbringer", 57, 3),
            Cat(30312, "Zhu Yuan", 210, 0)
        };

        var sunbringerChildren = new List<ApiCategoryItem>
        {
            Cat(52087, "Dracaene Sunbringer", 6, 0),
            Cat(52085, "Eldreda Sunbringer", 31, 0),
            Cat(52086, "Lindverne Sunbringer", 7, 0)
        };

        var nodes = await GbCategoryTreeBuilder.BuildAsync(topLevel, (id, _) => Task.FromResult(id switch
        {
            "30305" => zzzCharacters,
            "52084" => sunbringerChildren,
            _ => new List<ApiCategoryItem>()
        }));

        var characterNodes = nodes.Where(n => !n.IsSection).ToList();
        Assert.Equal(["Anby", "Ellen", "Sunbringer", "Zhu Yuan"], characterNodes.Select(n => n.Name));

        var sunbringer = Assert.Single(characterNodes, n => n.Name == "Sunbringer");
        Assert.Equal("52084", sunbringer.CategoryId);
        Assert.Equal(57, sunbringer.ItemCount);
        Assert.Equal(
            ["Dracaene Sunbringer", "Eldreda Sunbringer", "Lindverne Sunbringer"],
            sunbringer.Children.Select(c => c.Name));
    }

    [Fact]
    public async Task BuildAsync_GenshinTopology_ExpandsContainersAndPreservesLeafSiblingsAndNestedCharacter()
    {
        var topLevel = new List<ApiCategoryItem>
        {
            Cat(17510, "Skins", 12734, 3),
            Cat(22474, "UI", 214, 4)
        };

        var skinsSubs = new List<ApiCategoryItem>
        {
            Cat(18140, "Characters", 11028, 127),
            Cat(18137, "Weapons", 1184, 5),
            Cat(99999, "Other/Misc (Skins)", 45, 0)
        };

        var characters = new List<ApiCategoryItem>
        {
            Cat(19467, "Albedo", 56, 0),
            Cat(19510, "Traveler", 189, 2)
        };

        var travelerForms = new List<ApiCategoryItem>
        {
            Cat(19511, "Aether", 120, 0),
            Cat(19512, "Lumine", 69, 0)
        };

        var weapons = new List<ApiCategoryItem>
        {
            Cat(26226, "Swords", 234, 0)
        };

        var nodes = await GbCategoryTreeBuilder.BuildAsync(topLevel, (id, _) => Task.FromResult(id switch
        {
            "17510" => skinsSubs,
            "18140" => characters,
            "18137" => weapons,
            "19510" => travelerForms,
            _ => new List<ApiCategoryItem>()
        }));

        var leafAndParentNames = nodes.Where(n => !n.IsSection).Select(n => n.Name).ToList();
        Assert.Equal(["Albedo", "Other/Misc (Skins)", "Swords", "Traveler"], leafAndParentNames);

        var traveler = Assert.Single(nodes, n => n.Name == "Traveler");
        Assert.Equal(["Aether", "Lumine"], traveler.Children.Select(c => c.Name));
    }

    [Theory]
    [MemberData(nameof(ContainerGamesTopologyData))]
    public async Task BuildAsync_ContainerLayerGames_KeepEmptySubCategorySiblings(
        List<ApiCategoryItem> topLevel,
        Dictionary<string, List<ApiCategoryItem>> childrenMap,
        string[] expectedNames)
    {
        var nodes = await GbCategoryTreeBuilder.BuildAsync(
            topLevel,
            (id, _) => Task.FromResult(childrenMap.GetValueOrDefault(id, [])));

        var names = nodes.Where(n => !n.IsSection).Select(n => n.Name).ToArray();
        Assert.Equal(expectedNames, names);
    }

    public static IEnumerable<object[]> ContainerGamesTopologyData()
    {
        // Honkai: Skins -> Characters(cat=90), Weapons(cat=0)
        yield return
        [
            new List<ApiCategoryItem> { Cat(22633, "Skins", 2649, 2), Cat(22830, "UI", 112, 0) },
            new Dictionary<string, List<ApiCategoryItem>>
            {
                ["22633"] = [Cat(22832, "Characters", 2508, 90), Cat(22833, "Weapons", 38, 0)],
                ["22832"] = [Cat(22900, "Acheron", 150, 0), Cat(22901, "Kafka", 140, 0)]
            },
            new[] { "Acheron", "Kafka", "Weapons" }
        ];

        // Endfield: Skins -> Operators(cat=37), Weapons(cat=5), Enemies(cat=0), Factory(cat=0), Other/Misc (Skins)(cat=0)
        yield return
        [
            new List<ApiCategoryItem> { Cat(35464, "Skins", 813, 5), Cat(42706, "UI", 10, 0) },
            new Dictionary<string, List<ApiCategoryItem>>
            {
                ["35464"] =
                [
                    Cat(42771, "Enemies", 2, 0),
                    Cat(42778, "Factory", 3, 0),
                    Cat(42770, "Operators", 781, 37),
                    Cat(42779, "Other/Misc (Skins)", 9, 0),
                    Cat(42772, "Weapons", 18, 5)
                ],
                ["42770"] = [Cat(42800, "Endministrator", 100, 0)],
                ["42772"] = [Cat(42900, "Greatswords", 10, 0)]
            },
            new[] { "Endministrator", "Enemies", "Factory", "Greatswords", "Other/Misc (Skins)" }
        ];

        // WuWa: Skins -> flat 66 characters
        yield return
        [
            new List<ApiCategoryItem> { Cat(29524, "Skins", 2962, 66), Cat(29496, "UI", 86, 0) },
            new Dictionary<string, List<ApiCategoryItem>>
            {
                ["29524"] = [Cat(29600, "Camellya", 200, 0), Cat(29601, "Cartethyia", 180, 0)]
            },
            new[] { "Camellya", "Cartethyia" }
        ];
    }

    [Fact]
    public async Task BuildAsync_WhenChildFetchFailsForDeepCharacter_KeepsParentAndSiblings()
    {
        var topLevel = new List<ApiCategoryItem> { Cat(30305, "Character Skins", 5529, 2) };
        var characters = new List<ApiCategoryItem>
        {
            Cat(30310, "Anby", 120, 0),
            Cat(52084, "Sunbringer", 57, 3)
        };

        var nodes = await GbCategoryTreeBuilder.BuildAsync(topLevel, (id, _) =>
        {
            if (id == "52084")
            {
                throw new HttpRequestException("Simulated transient error");
            }

            return Task.FromResult(id == "30305" ? characters : new List<ApiCategoryItem>());
        });

        var characterNodes = nodes.Where(n => !n.IsSection).ToList();
        Assert.Equal(["Anby", "Sunbringer"], characterNodes.Select(n => n.Name));
        Assert.Empty(characterNodes.Single(n => n.Name == "Sunbringer").Children);
    }
}
