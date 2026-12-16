using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StashForDummies;

public class StashForDummiesSettings : ISettings
{
    public ToggleNode Enable { get; set; } = new(true);

    [Menu("Stash items hotkey", "Starts stashing while the stash and the inventory are open. Press again (or Escape) to stop.")]
    public HotkeyNodeV2 StashHotkey { get; set; } = new(Keys.F3);

    [Menu("Open filter menu", "Point at an item in the inventory or the stash and press this to set a filter. Default: middle mouse button (MButton).")]
    public HotkeyNodeV2 FilterMenuHotkey { get; set; } = new(Keys.MButton);

    [Menu("Show 'Stash items' button", "A small button next to the inventory while the stash and the inventory are open. Drag it by its edge.")]
    public ToggleNode ShowButton { get; set; } = new(true);

    [Menu("Return to the starting tab", "Go back to the tab that was open when stashing started.")]
    public ToggleNode ReturnToStartTab { get; set; } = new(false);

    [Menu("Filtered items ignore affinities",
        "Ctrl+Shift+Click instead of Ctrl+Click for items that match a filter, so a stash affinity can't send them to a different tab. " +
        "Items for the Dumb Tab always use Ctrl+Click.")]
    public ToggleNode BypassAffinity { get; set; } = new(false);

    public DelaySettings Delays { get; set; } = new();

    // Data, edited through the custom UI.
    [IgnoreMenu] public TabRef DumbTab { get; set; }
    [IgnoreMenu] public List<StashRule> Rules { get; set; } = [];
    [IgnoreMenu] public List<int> ProtectedCells { get; set; } = [];
    [IgnoreMenu] public List<StashTab> KnownTabs { get; set; } = [];

    /// <summary>
    /// Takes over everything from settings read from the file. The nodes stay the same objects: the settings page
    /// and the event handlers hold on to them.
    /// </summary>
    public void TakeFrom(StashForDummiesSettings loaded, JsonSerializerSettings json)
    {
        // Known tabs come from the game, the file can only be older. Empty = ours are left alone.
        loaded.KnownTabs = [];

        // Without nulls: a node that is null in the file keeps its current value.
        var serializer = JsonSerializer.Create(json);
        serializer.NullValueHandling = NullValueHandling.Ignore;
        JsonConvert.PopulateObject(JObject.FromObject(loaded, serializer).ToString(), this, json);

        // Populating adds to lists instead of replacing them.
        DumbTab = loaded.DumbTab;
        Rules = loaded.Rules;
        ProtectedCells = loaded.ProtectedCells;
        Repair();
    }

    /// <summary>The file can be edited by hand: make sure that nothing the plugin relies on is missing or out of range.</summary>
    public void Repair()
    {
        Rules = (Rules ?? []).Where(x => x != null).ToList();
        ProtectedCells ??= [];
        KnownTabs = (KnownTabs ?? []).Where(x => x != null).ToList();
        foreach (var rule in Rules)
        {
            rule.Key ??= "";
            rule.Label ??= "";
        }
        Delays ??= new DelaySettings();
        Delays.Repair();
    }
}

[Submenu(CollapsedByDefault = false)]
public class DelaySettings
{
    [Menu("Smooth mouse movement", "Move along a short curve instead of jumping to the item.")]
    public ToggleNode SmoothMouse { get; set; } = new(true);

    [Menu("Mouse speed %", "Only for smooth movement. 200 = about 90 ms from one item to its neighbour.")]
    public RangeNode<int> MouseSpeed { get; set; } = new(200, 50, 600);

    [Menu("Max wait for hover (ms)", "After the mouse arrives, wait until the game reports the item as hovered, but at most this long.")]
    public RangeNode<int> HoverTimeout { get; set; } = new(120, 0, 1000);

    [Menu("Delay before click (ms)")]
    public RangeNode<int> BeforeClick { get; set; } = new(20, 0, 500);

    [Menu("Delay after click (ms)")]
    public RangeNode<int> AfterClick { get; set; } = new(40, 0, 1000);

    [Menu("Random extra delay (ms)", "Up to this much is added to every click and tab switch delay.")]
    public RangeNode<int> RandomExtra { get; set; } = new(25, 0, 500);

    [Menu("Tab switch key hold (ms)", "How long an arrow key is held when moving to another stash tab.")]
    public RangeNode<int> TabKey { get; set; } = new(20, 5, 300);

    [Menu("Delay after tab switch (ms)", "Added once the new tab has loaded.")]
    public RangeNode<int> AfterTabSwitch { get; set; } = new(80, 0, 1000);

    [Menu("Max wait for a tab to load (ms)", "A tab that isn't loaded by then is skipped; its items stay in the inventory.")]
    public RangeNode<int> TabLoadTimeout { get; set; } = new(2500, 250, 10000);

    public void Repair()
    {
        foreach (var node in new[] { MouseSpeed, HoverTimeout, BeforeClick, AfterClick, RandomExtra, TabKey, AfterTabSwitch, TabLoadTimeout })
            node.Value = Math.Clamp(node.Value, node.Min, node.Max);
    }
}
