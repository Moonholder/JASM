using GIMI_ModManager.Core.Services.GameBanana.ApiModels;

namespace GIMI_ModManager.Core.Services.GameBanana;

public sealed record GbCategoryNode(
    string Name,
    string CategoryId,
    string? IconUrl,
    int ItemCount,
    bool IsSection,
    IReadOnlyList<GbCategoryNode> Children);

public static class GbCategoryTreeBuilder
{
    private static readonly HashSet<string> KnownContainerNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Characters",
        "Operators",
        "Weapons",
        "Agents",
        "Resonators",
        "Skins"
    };

    /// <summary>
    /// Builds a two-tier category list (top-level sections followed by character-level nodes
    /// with optional child categories) without dropping sibling leaf categories when a node
    /// contains sub-categories.
    /// </summary>
    public static async Task<List<GbCategoryNode>> BuildAsync(
        IReadOnlyList<ApiCategoryItem> topLevelCategories,
        Func<string, CancellationToken, Task<List<ApiCategoryItem>>> fetchChildrenAsync,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(topLevelCategories);
        ArgumentNullException.ThrowIfNull(fetchChildrenAsync);

        var result = new List<GbCategoryNode>();

        foreach (var top in topLevelCategories.OrderByDescending(c => c.ItemCount))
        {
            result.Add(new GbCategoryNode(
                top.Name,
                top.CategoryId.ToString(),
                top.IconUrl,
                top.ItemCount,
                IsSection: true,
                Children: []));
        }

        var primaryCategory = topLevelCategories
            .OrderByDescending(c => c.ItemCount)
            .FirstOrDefault();

        if (primaryCategory == null)
        {
            return result;
        }

        var subCategories = await fetchChildrenAsync(primaryCategory.CategoryId.ToString(), ct)
            .ConfigureAwait(false);

        var characterItems = new List<ApiCategoryItem>();

        if (IsContainerLayer(subCategories))
        {
            foreach (var sub in subCategories)
            {
                ct.ThrowIfCancellationRequested();

                if (sub.CategoryCount > 0)
                {
                    try
                    {
                        var children = await fetchChildrenAsync(sub.CategoryId.ToString(), ct)
                            .ConfigureAwait(false);

                        if (children.Count > 0)
                        {
                            characterItems.AddRange(children);
                        }
                        else
                        {
                            characterItems.Add(sub);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        characterItems.Add(sub);
                    }
                }
                else
                {
                    characterItems.Add(sub);
                }
            }
        }
        else
        {
            characterItems.AddRange(subCategories);
        }

        var uniqueCharacterItems = DeduplicateAndSort(characterItems);

        foreach (var cat in uniqueCharacterItems)
        {
            ct.ThrowIfCancellationRequested();

            IReadOnlyList<GbCategoryNode> childNodes = [];
            if (cat.CategoryCount > 0)
            {
                try
                {
                    var subChars = await fetchChildrenAsync(cat.CategoryId.ToString(), ct)
                        .ConfigureAwait(false);
                    childNodes = DeduplicateAndSort(subChars)
                        .Select(child => new GbCategoryNode(
                            child.Name,
                            child.CategoryId.ToString(),
                            child.IconUrl,
                            child.ItemCount,
                            IsSection: false,
                            Children: []))
                        .ToList();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    childNodes = [];
                }
            }

            result.Add(new GbCategoryNode(
                cat.Name,
                cat.CategoryId.ToString(),
                cat.IconUrl,
                cat.ItemCount,
                IsSection: false,
                Children: childNodes));
        }

        return result;
    }

    private static bool IsContainerLayer(IReadOnlyList<ApiCategoryItem> subCategories)
    {
        if (subCategories.Count == 0)
        {
            return false;
        }

        // Games like Genshin, Honkai, and Endfield group character/weapon categories inside
        // intermediate container folders under the primary Skins section.
        if (subCategories.Any(c => c.CategoryCount > 0 && KnownContainerNames.Contains(c.Name.Trim())))
        {
            return true;
        }

        return subCategories.Count <= 10 && subCategories.Any(c => c.CategoryCount >= 10);
    }

    private static List<ApiCategoryItem> DeduplicateAndSort(IEnumerable<ApiCategoryItem> items)
    {
        var seen = new HashSet<int>();
        var unique = new List<ApiCategoryItem>();

        foreach (var item in items)
        {
            if (seen.Add(item.CategoryId))
            {
                unique.Add(item);
            }
        }

        unique.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return unique;
    }
}
