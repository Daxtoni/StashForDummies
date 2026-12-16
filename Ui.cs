using System;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Nodes;
using Hexa.NET.ImGui;

namespace StashForDummies;

public partial class StashForDummies
{
    private static readonly Vector4 Muted = new(0.65f, 0.65f, 0.65f, 1f);
    private static readonly Vector4 Accent = new(0.95f, 0.8f, 0.4f, 1f);
    private static readonly Vector4 Warning = new(1f, 0.45f, 0.4f, 1f);

    private const string KeepLabel = "Keep in inventory";

    /// <summary>The window opened with the filter menu key: first the filter menu (Option is null), then the stash list.</summary>
    private sealed class Popup
    {
        public ItemInfo Item;
        public Vector2 Position;
        /// <summary>Where the window was last drawn; empty until then.</summary>
        public Vector2 Min, Max;
        public FilterOption Option;
        public string Search = "";
        public bool JustOpened = true;
    }

    private Popup _popup;
    private bool _menuKeyWasDown;
    private bool _mouseWasDown;

    #region Filter menu

    private void UpdateFilterMenuKey()
    {
        var down = IsDown(Settings.FilterMenuHotkey.Value);
        // On release: the press itself may first have to bring the focus back from the overlay to the game.
        var clicked = !down && _menuKeyWasDown;
        _menuKeyWasDown = down;
        CloseOnOutsideClick();

        if (IsRunning || !GameController.IngameState.IngameUi.InventoryPanel.IsVisible)
        {
            _popup = null;
            return;
        }

        if (!clicked || !GameController.Window.IsForeground() || ImGui.GetIO().WantCaptureMouse)
            return;

        var mouse = Input.ForceMousePosition - WindowOffset;
        if (ItemAt(mouse) is { } entity && ItemInfo.From(entity, GameController) is { Options.Count: > 0 } info)
            _popup = new Popup { Item = info, Position = mouse };
    }

    private static bool IsDown(HotkeyNodeV2.HotkeyNodeValue hotkey)
    {
        var key = hotkey.Key & Keys.KeyCode;
        return key != Keys.None && Input.IsKeyDown(key) &&
               (!hotkey.Key.HasFlag(Keys.Control) || Input.IsKeyDown(Keys.ControlKey)) &&
               (!hotkey.Key.HasFlag(Keys.Shift) || Input.IsKeyDown(Keys.ShiftKey)) &&
               (!hotkey.Key.HasFlag(Keys.Alt) || Input.IsKeyDown(Keys.Menu)) &&
               (!hotkey.Win || Input.IsKeyDown(Keys.LWin) || Input.IsKeyDown(Keys.RWin));
    }

    // Clicks outside of overlay windows go to the game and ImGui never sees them, so this reads the real buttons.
    // Only mouse buttons: the menu key may be a letter that is being typed into the search box.
    private void CloseOnOutsideClick()
    {
        var down = Input.IsKeyDown(Keys.MButton) || Input.IsKeyDown(Keys.LButton) || Input.IsKeyDown(Keys.RButton);
        var pressed = down && !_mouseWasDown;
        _mouseWasDown = down;

        if (pressed && _popup is { } popup && popup.Max != Vector2.Zero && IsOutside(popup, Input.ForceMousePosition - WindowOffset))
            _popup = null;
    }

    private static bool IsOutside(Popup popup, Vector2 point)
    {
        // The border can be grabbed for resizing from slightly outside.
        const float margin = 5;
        return point.X < popup.Min.X - margin || point.Y < popup.Min.Y - margin ||
               point.X > popup.Max.X + margin || point.Y > popup.Max.Y + margin;
    }

    private Entity ItemAt(Vector2 point)
    {
        var ui = GameController.IngameState.IngameUi;
        var items = (ui.InventoryPanel[InventoryIndex.PlayerInventory]?.VisibleInventoryItems ?? []).AsEnumerable();
        if (ui.StashElement is { IsVisible: true, VisibleStash.VisibleInventoryItems: { } stashItems })
            items = items.Concat(stashItems);
        return items.FirstOrDefault(x => x != null && x.GetClientRect().Contains(point))?.Item;
    }

    private void DrawPopup()
    {
        if (_popup is not { } popup)
            return;

        var picking = popup.Option != null;
        var size = ImGui.GetFontSize() * new Vector2(26, 30);
        if (popup.JustOpened)
        {
            ImGui.SetNextWindowPos(picking ? KeepOnScreen(popup.Position, size) : popup.Position);
            ImGui.SetNextWindowFocus();
        }

        var flags = ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar;
        if (picking)
            ImGui.SetNextWindowSize(size, ImGuiCond.Appearing);
        else
            flags |= ImGuiWindowFlags.AlwaysAutoResize;

        if (ImGui.Begin(picking ? "##StashForDummiesPicker" : "##StashForDummiesMenu", flags))
        {
            if (picking)
                DrawTabPicker(popup);
            else
                DrawFilterMenu(popup);

            // The menu is as big as its content, which is only known now: place it, and show it once ImGui has also
            // resized it. Until then it would flash up with the size it had for the previous item.
            if (popup.JustOpened && !picking)
            {
                var window = ImGuiP.GetCurrentWindow();
                ImGui.SetWindowPos(KeepOnScreen(popup.Position, ImGuiP.CalcWindowNextAutoFitSize(window)));
                ImGuiP.SetWindowHiddenAndSkipItemsForCurrentFrame(window);
                window.HiddenFramesCannotSkipItems = 2;
            }
        }
        popup.Min = ImGui.GetWindowPos();
        popup.Max = popup.Min + ImGui.GetWindowSize();
        ImGui.End();

        // Choosing an option swaps the window, which then needs its own position and focus.
        popup.JustOpened = picking != (popup.Option != null);
    }

    private static Vector2 KeepOnScreen(Vector2 position, Vector2 size) =>
        Vector2.Max(Vector2.Zero, Vector2.Min(position, ImGui.GetIO().DisplaySize - size));

    /// <summary>After a click in the popup: that click took the focus, so the hotkey would not work right after.</summary>
    private void ClosePopup()
    {
        _popup = null;
        FocusGame();
    }

    private void DrawFilterMenu(Popup popup)
    {
        ImGui.TextColored(Accent, popup.Item.DisplayName);
        ImGui.TextColored(Muted, $"Goes to: {DescribeTarget(popup.Item)}");
        ImGui.SeparatorText("Filtering");

        foreach (var option in popup.Item.Options)
        {
            var existing = Settings.Rules.FirstOrDefault(x => x.Kind == option.Kind && x.Key == option.Key);
            var target = existing == null ? "" : $"  -> {TargetName(existing)}";
            if (ImGui.Selectable($"{option.KindLabel}: {option.Label}{target}###{option.Kind}"))
                popup.Option = option;
        }

        if (popup.Item.FindRule(Settings.Rules) is not { } current)
            return;

        ImGui.Separator();
        if (current.Kind == FilterKind.Query)
        {
            // Written by hand, so not deleted with a single click.
            ImGui.TextColored(Muted, "Assigned by an Item Query: change it in the plugin settings.");
        }
        else if (ImGui.Selectable($"Clear ({FilterOption.LabelOf(current.Kind)}: {current.Label})###clear"))
        {
            Settings.Rules.Remove(current);
            SaveSoon();
            ClosePopup();
        }
    }

    private void DrawTabPicker(Popup popup)
    {
        var option = popup.Option;
        var existing = Settings.Rules.FirstOrDefault(x => x.Kind == option.Kind && x.Key == option.Key);
        ImGui.TextColored(Accent, $"{option.KindLabel}: {option.Label}");
        ImGui.TextColored(Muted, "Click the tab that matching items should go to:");

        if (popup.JustOpened)
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##search", "Filter stash tabs...", ref popup.Search, 64);

        var footer = existing == null ? 0 : ImGui.GetFrameHeightWithSpacing();
        if (ImGui.BeginChild("##tabs", new Vector2(0, -footer), ImGuiChildFlags.Borders))
        {
            if (Matches(KeepLabel, popup.Search) &&
                ImGui.Selectable(KeepLabel, existing?.Keep == true))
            {
                SetRule(option, true, null);
                ClosePopup();
            }

            if (DrawTabList(popup.Search, StashTabs.Resolve(existing?.Target, _tabs)?.Index) is { } picked)
            {
                SetRule(option, false, picked);
                ClosePopup();
            }
        }
        ImGui.EndChild();

        if (existing != null && ImGui.Button("Remove filter"))
        {
            RemoveRule(option.Kind, option.Key);
            ClosePopup();
        }
    }

    #endregion

    #region Shared

    /// <summary>Returns the tab that was clicked in this frame.</summary>
    private StashTab DrawTabList(string search, int? selectedIndex)
    {
        StashTab picked = null;
        var any = false;
        foreach (var tab in _tabs.Where(x => x.CanDeposit && Matches($"{x.Name} {x.TypeLabel}", search)))
        {
            any = true;
            ImGui.PushID(tab.Index);
            if (ImGui.Selectable("##tab", tab.Index == selectedIndex))
                picked = tab;
            ImGui.SameLine(0, 0);
            ImGui.TextUnformatted(string.IsNullOrWhiteSpace(tab.Name) ? "(no name)" : tab.Name);
            ImGui.SameLine();
            ImGui.TextColored(Muted, $"#{tab.Index + 1} {tab.TypeLabel}");
            ImGui.PopID();
        }

        if (!any)
            ImGui.TextColored(Muted, _tabs.Count == 0 ? "No tabs known yet: open your stash once." : "No tab matches.");
        return picked;
    }

    private static bool Matches(string text, string search) =>
        (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(x => text.Contains(x, StringComparison.OrdinalIgnoreCase));

    private string DescribeTarget(ItemInfo item) => item.FindRule(Settings.Rules) is { } rule
        ? $"{TargetName(rule)} ({FilterOption.LabelOf(rule.Kind)}: {rule.Label})"
        : Settings.DumbTab == null ? "nowhere, no Dumb Tab selected" : $"{Settings.DumbTab.Name} (Dumb Tab)";

    private static string TargetName(StashRule rule) => rule.Keep ? KeepLabel : rule.Target?.Name ?? "?";

    #endregion

    #region Button

    private void DrawStashButton()
    {
        if (!Settings.ShowButton || !PanelsOpen)
            return;

        var inventory = GameController.IngameState.IngameUi.InventoryPanel.GetClientRectCache;
        ImGui.SetNextWindowPos(new Vector2(inventory.X - ImGui.GetFontSize() * 12, inventory.Center.Y), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("##StashForDummiesButton", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize |
                                                   ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoFocusOnAppearing))
        {
            if (ImGui.Button(IsRunning ? "Stop###toggle" : "Stash items###toggle"))
                StartOrStop(fromOverlay: true);
            if (IsRunning)
                ImGui.TextUnformatted(_status);
            else if (Settings.DumbTab == null)
                ImGui.TextColored(Warning, "No Dumb Tab selected");
        }
        ImGui.End();
    }

    #endregion
}
