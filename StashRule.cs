using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using ItemFilterLibrary;
using Newtonsoft.Json;
using Map = ExileCore2.PoEMemory.Components.Map;

namespace StashForDummies;

/// <summary>What a filter looks at. Saved as a number: only add new kinds at the end.</summary>
public enum FilterKind
{
    Name,
    WaystoneTier,
    CategoryAndRarity,
    Type,
    Category,
    Rarity,
    Query,
}

public class StashRule
{
    public FilterKind Kind { get; set; }
    /// <summary>The value to match; for an Item Query its text.</summary>
    public string Key { get; set; } = "";

    /// <summary>For display; for an Item Query the name given by the user.</summary>
    public string Label { get; set; } = "";

    /// <summary>True = never stash items that match; Target is then null.</summary>
    public bool Keep { get; set; }
    public TabRef Target { get; set; }

    [JsonIgnore] public bool IsComplete => Keep || Target != null;
}

public record FilterOption(FilterKind Kind, string Key)
{
    /// <summary>Own queries first, then from the most to the least specific.</summary>
    public static readonly FilterKind[] Priority =
    [
        FilterKind.Query, FilterKind.Name, FilterKind.WaystoneTier, FilterKind.CategoryAndRarity,
        FilterKind.Type, FilterKind.Category, FilterKind.Rarity,
    ];

    public string KindLabel => LabelOf(Kind);
    public string Label => ValueLabel(Kind, Key);

    public static string ValueLabel(FilterKind kind, string key) => kind switch
    {
        FilterKind.WaystoneTier => $"Tier {key} and higher",
        FilterKind.CategoryAndRarity when key.Split('|') is [var category, var rarity] => $"{rarity} {ItemInfo.CategoryLabel(category)}",
        FilterKind.Category => ItemInfo.CategoryLabel(key),
        FilterKind.Rarity => $"All {key} items",
        _ => key,
    };

    public static string LabelOf(FilterKind kind) => kind switch
    {
        FilterKind.Name => "by Name",
        FilterKind.WaystoneTier => "by Waystone Tier",
        FilterKind.CategoryAndRarity => "by Category + Rarity",
        FilterKind.Type => "by Type",
        FilterKind.Category => "by Category",
        FilterKind.Rarity => "by Rarity",
        FilterKind.Query => "Item Query",
        _ => kind.ToString(),
    };
}

/// <summary>An item reduced to what filters can match on. Options only holds filters that make sense for it.</summary>
public class ItemInfo
{
    private static readonly Dictionary<string, string> CategoryLabels = new()
    {
        ["StackableCurrency"] = "Currency",
        ["SoulCore"] = "Socketables",
        ["Map"] = "Waystones",
        ["TowerAugmentation"] = "Tablets",
        ["MapFragment"] = "Map Fragments",
        ["AssassinCoin"] = "Assassin Coins",
        ["QuestItem"] = "Quest Items",
        ["LifeFlask"] = "Life Flasks",
        ["ManaFlask"] = "Mana Flasks",
        ["Active Skill Gem"] = "Skill Gems",
        ["Support Skill Gem"] = "Support Gems",
    };

    /// <summary>Everything TypeOf can return.</summary>
    public static readonly string[] Types =
    [
        "Essences", "Distilled Emotions", "Verisium and Alloys", "Abyssal Currency", "Conquerors Currency", "Catalysts",
        "Splinters", "Expedition Currency", "Runes", "Talismans", "Idols", "Soul Cores",
    ];

    public static readonly string[] Rarities = ["Normal", "Magic", "Rare", "Unique"];

    public static string CategoryLabel(string category) => CategoryLabels.GetValueOrDefault(category, category);

    private Lazy<ItemData> _queryData;

    public string Path { get; private init; }
    public string DisplayName { get; private init; }
    public int Tier { get; private init; }
    public IReadOnlyList<FilterOption> Options { get; private init; }

    public static ItemInfo From(Entity item, GameController gc)
    {
        if (item is not { Address: not 0 } || string.IsNullOrEmpty(item.Path))
            return null;

        var baseType = gc.Files.BaseItemTypes.Translate(item.Path);
        var baseName = FirstNonEmpty(baseType?.BaseName, item.GetComponent<Base>()?.Name);
        var category = baseType?.ClassName ?? "";
        var mods = item.GetComponent<Mods>();
        var tier = category == "Map" ? item.GetComponent<Map>()?.Tier ?? 0 : 0;

        // Stacks and quest items have no meaningful rarity.
        ItemRarity? rarity = mods is { Address: not 0, ItemRarity: >= ItemRarity.Normal and <= ItemRarity.Unique } &&
                             item.GetComponent<Stack>() is not { Address: not 0 } && category != "QuestItem"
            ? mods.ItemRarity
            : null;

        // An unidentified unique has no unique name yet, and its base name would be misleading.
        var name = rarity == ItemRarity.Unique ? mods.UniqueName : baseName;

        var options = new List<FilterOption>();
        if (!string.IsNullOrWhiteSpace(name))
            options.Add(new FilterOption(FilterKind.Name, name));
        if (TypeOf(category, baseName, item.Path, baseType?.Tags) is { } type)
            options.Add(new FilterOption(FilterKind.Type, type));
        if (category != "")
        {
            options.Add(new FilterOption(FilterKind.Category, category));
            if (rarity != null)
                options.Add(new FilterOption(FilterKind.CategoryAndRarity, $"{category}|{rarity}"));
        }
        if (tier > 0)
            options.Add(new FilterOption(FilterKind.WaystoneTier, tier.ToString()));
        if (rarity != null)
            options.Add(new FilterOption(FilterKind.Rarity, rarity.ToString()));

        return new ItemInfo
        {
            Path = item.Path,
            DisplayName = FirstNonEmpty(name, baseName, item.Path),
            Tier = tier,
            Options = options,
            // Reading everything a query can ask for is slow, so only do it when there is a query.
            _queryData = new Lazy<ItemData>(() => new ItemData(item, gc)),
        };
    }

    public StashRule FindRule(IReadOnlyCollection<StashRule> rules)
    {
        rules = rules.Where(x => x.IsComplete).ToList();
        foreach (var kind in FilterOption.Priority)
        {
            if (kind == FilterKind.Query)
            {
                // Filters that don't compile have no Filter here: they are skipped.
                if (rules.FirstOrDefault(x => x.Kind == kind && ItemQueries.Get(x.Key).Filter?.Matches(_queryData.Value) == true) is { } query)
                    return query;
                continue;
            }

            if (Options.FirstOrDefault(x => x.Kind == kind) is not { } option)
                continue;

            // "Tier 13 and higher" also matches a tier 15 waystone, unless there is a closer tier filter.
            var rule = kind == FilterKind.WaystoneTier
                ? rules.Where(x => x.Kind == kind && int.TryParse(x.Key, out var min) && min <= Tier).MaxBy(x => int.Parse(x.Key))
                : rules.FirstOrDefault(x => x.Kind == kind && x.Key == option.Key);
            if (rule != null)
                return rule;
        }

        return null;
    }

    // The game puts very different things into the classes "StackableCurrency" and "SoulCore"; split them up
    // the way the special stash tabs do.
    private static string TypeOf(string category, string name, string path, string[] tags)
    {
        bool PathHas(string text) => path.Contains(text, StringComparison.Ordinal);
        bool NameHas(string text) => name?.Contains(text, StringComparison.Ordinal) == true;

        return category switch
        {
            "StackableCurrency" when PathHas("Essence") => "Essences",
            "StackableCurrency" when PathHas("/Distilled") || PathHas("/EndgameDistilled") => "Distilled Emotions",
            "StackableCurrency" when PathHas("/CurrencyVerisium") => "Verisium and Alloys",
            "StackableCurrency" when PathHas("/Abyssal") => "Abyssal Currency",
            "StackableCurrency" when PathHas("/Conquerors") => "Conquerors Currency",
            "StackableCurrency" when NameHas(" Catalyst") => "Catalysts",
            "StackableCurrency" when NameHas("Splinter") => "Splinters",
            "StackableCurrency" when NameHas("Artifact") || NameHas("Coinage") => "Expedition Currency",
            "SoulCore" when tags?.Contains("rune") == true => "Runes",
            "SoulCore" when NameHas("Talisman") => "Talismans",
            "SoulCore" when NameHas("Idol") || PathHas("/Carved") => "Idols",
            "SoulCore" when NameHas("Soul Core") => "Soul Cores",
            _ => null,
        };
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
}
