using System;
using System.Collections.Generic;
using System.Linq;
using ExileCore2;
using ExileCore2.PoEMemory.Elements;
using ExileCore2.Shared.Enums;
using Newtonsoft.Json;

namespace StashForDummies;

/// <summary>One top-level stash tab. Index is its position in the stash UI.</summary>
public class StashTab
{
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public int Index { get; set; }
    public bool CanDeposit { get; set; } = true;

    [JsonIgnore]
    public string TypeLabel => Type == 0 ? "" :
        Enum.IsDefined((InventoryTabType)Type) ? ((InventoryTabType)Type).ToString() : "Special";
}

/// <summary>
/// A saved reference to a tab. The HUD exposes no stable tab id, so it is name + type, with the
/// position to tell tabs with the same name apart.
/// </summary>
public class TabRef
{
    public string Name { get; set; } = "";
    public int Type { get; set; }
    public int Index { get; set; }

    public static TabRef To(StashTab tab) => new() { Name = tab.Name, Type = tab.Type, Index = tab.Index };
}

public static class StashTabs
{
    // Pages inside Map / Unique style tabs are listed as tabs of their own. The HUD's enum calls this bit "Public".
    private const int SubPageFlag = 32;

    public static List<StashTab> Read(GameController gc)
    {
        var tabs = gc.IngameState?.ServerData?.PlayerStashTabs;
        if (tabs == null)
            return [];

        var stash = gc.IngameState.IngameUi.StashElement;
        var uiNames = stash is { IsVisible: true } ? UiNames(stash) : null;

        return tabs
            .Where(x => x != null && ((int)x.Flags & SubPageFlag) == 0 && !x.IsHidden && x.TabType != InventoryTabType.Folder)
            .Select(x => new StashTab
            {
                Name = x.Name ?? "",
                Type = (int)x.TabType,
                Index = x.VisibleIndex,
                CanDeposit = !x.RemoveOnly && !IsMarkedUnavailable(uiNames, x.VisibleIndex, x.Name),
            })
            .OrderBy(x => x.Index)
            .ToList();
    }

    /// <summary>Tab names as the stash UI shows them, by position.</summary>
    public static List<string> UiNames(StashElement stash) => stash.Inventories.Select(x => x?.TabName).ToList();

    // The game appends a marker to tabs it can't open, e.g. "24 (Unavailable)". Any suffix in brackets counts,
    // so this doesn't depend on the client's language.
    private static bool IsMarkedUnavailable(IList<string> uiNames, int index, string name) =>
        uiNames != null && index < uiNames.Count && uiNames[index] is { } uiName &&
        uiName.StartsWith((name ?? "") + " (", StringComparison.Ordinal);

    /// <summary>Null when the tab is gone or renamed: better to leave an item than to guess a tab.</summary>
    public static StashTab Resolve(TabRef reference, IEnumerable<StashTab> tabs)
    {
        if (reference == null)
            return null;

        return tabs
            .Where(x => x.CanDeposit && x.Type == reference.Type && x.Name == reference.Name)
            .MinBy(x => Math.Abs(x.Index - reference.Index));
    }
}
