using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using Hexa.NET.ImGui;

namespace StashForDummies;

public partial class StashForDummies
{
    private static readonly string PriorityText = string.Join(" > ", FilterOption.Priority.Select(FilterOption.LabelOf));

    private string _comboSearch = "";
    private List<string> _categories;

    // The text box that is being typed in. It is only stored, and a query only compiled, once the box is left.
    private (StashRule Rule, string Field) _draftOwner;
    private string _draftText;

    public override void DrawSettings()
    {
        ImGui.SeparatorText("Dumb Tab");
        ImGui.TextColored(Muted, "Everything without a filter goes here.");
        ImGui.SetNextItemWidth(Em(18));
        if (DrawTabCombo("Dumb Tab", Settings.DumbTab, false, false, out var dumbTab, out _))
        {
            Settings.DumbTab = TabRef.To(dumbTab);
            SaveSoon();
        }
        DrawMissingTabWarning(Settings.DumbTab);

        ImGui.SeparatorText("General");
        base.DrawSettings();

        ImGui.SeparatorText("Filters");
        ImGui.TextWrapped("If several filters match an item, the first of these wins:");
        ImGui.TextColored(Muted, PriorityText);
        DrawSimpleRules();
        DrawQueryRules();

        ImGui.SeparatorText("Protected inventory slots");
        ImGui.TextColored(Muted, "Items whose top left corner is in a ticked slot are never stashed.");
        DrawProtectedCells();

        ImGui.SeparatorText("Settings file");
        DrawReloadButton();
    }

    private void DrawReloadButton()
    {
        ImGui.TextWrapped($"For changes made by hand in {InternalName}_settings.json. Save the file and reload it here before you " +
                          "change anything in the HUD: every change in the HUD overwrites the file.");
        ImGui.BeginDisabled(IsRunning);
        if (ImGui.Button("Reload settings from file"))
            _reloadRequested = true;
        ImGui.EndDisabled();

        if (_reloadResult.Text is { } text)
            TextWrappedColored(_reloadResult.Ok ? Muted : Warning, text);
    }

    #region Item filters

    private void DrawSimpleRules()
    {
        ImGui.SeparatorText("Item filters");
        var key = Settings.FilterMenuHotkey.Value;
        ImGui.TextColored(Muted, key.Key switch
        {
            Keys.None => "To add one, first set a key for 'Open filter menu' above.",
            Keys.MButton => "Middle-click an item in the inventory or the stash to add one.",
            _ => $"Point at an item in the inventory or the stash and press {key} to add one.",
        });

        var rules = Settings.Rules.Where(x => x.Kind != FilterKind.Query).OrderBy(x => x.Kind).ToList();
        if (rules.Count == 0 ||
            !ImGui.BeginTable("##rules", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit))
            return;

        ImGui.TableSetupColumn("Filter");
        ImGui.TableSetupColumn("Value");
        ImGui.TableSetupColumn("Goes to");
        ImGui.TableSetupColumn("##delete");
        ImGui.TableHeadersRow();

        StashRule delete = null;
        foreach (var rule in rules)
        {
            ImGui.PushID(Settings.Rules.IndexOf(rule));
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(FilterOption.LabelOf(rule.Kind));
            ImGui.TableNextColumn();
            DrawValueEditor(rule);
            if (rules.Find(x => x.Kind == rule.Kind && x.Key == rule.Key) != rule)
                ImGui.TextColored(Warning, "same as a filter above, not used");
            ImGui.TableNextColumn();
            DrawTargetEditor(rule);
            ImGui.TableNextColumn();
            if (ImGui.Button("Delete"))
                delete = rule;
            ImGui.PopID();
        }
        ImGui.EndTable();

        DeleteRule(delete);
    }

    private void DrawValueEditor(StashRule rule)
    {
        var key = rule.Key;
        ImGui.SetNextItemWidth(Em(16));
        switch (rule.Kind)
        {
            case FilterKind.Name:
                if (EditText("##name", rule, rule.Key, out var name))
                    key = name.Trim();
                if (key == "")
                    ImGui.TextColored(Warning, "enter the exact item name");
                break;

            case FilterKind.WaystoneTier:
                var tier = int.TryParse(rule.Key, out var value) ? value : 1;
                if (ImGui.SliderInt("##tier", ref tier, 1, 16, "Tier %d and higher"))
                    key = Math.Clamp(tier, 1, 16).ToString();
                break;

            case FilterKind.Type:
                DrawCombo("##type", ItemInfo.Types, rule.Key, x => x, ref key);
                break;

            case FilterKind.Category:
                DrawCombo("##category", Categories(rule.Key), rule.Key, ItemInfo.CategoryLabel, ref key);
                break;

            case FilterKind.Rarity:
                DrawCombo("##rarity", ItemInfo.Rarities, rule.Key, x => x, ref key);
                break;

            case FilterKind.CategoryAndRarity:
                var parts = rule.Key.Split('|');
                var (category, rarity) = (parts[0], parts.Length > 1 ? parts[1] : "");
                DrawCombo("##category", Categories(category), category, ItemInfo.CategoryLabel, ref category);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(Em(7));
                DrawCombo("##rarity", ItemInfo.Rarities, rarity, x => x, ref rarity);
                key = $"{category}|{rarity}";
                break;
        }

        if (key == rule.Key)
            return;
        rule.Key = key;
        rule.Label = FilterOption.ValueLabel(rule.Kind, key);
        SaveSoon();
    }

    // The game's own item classes, plus the current value in case the game no longer has it.
    private IEnumerable<string> Categories(string current)
    {
        if (_categories is not { Count: > 0 })
        {
            _categories = GameController?.Files?.BaseItemTypes?.Contents?.Values
                .Select(x => x.ClassName)
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct()
                .OrderBy(ItemInfo.CategoryLabel)
                .ToList() ?? [];
        }

        return _categories.Contains(current) ? _categories : _categories.Prepend(current);
    }

    private void DrawCombo(string id, IEnumerable<string> keys, string current, Func<string, string> label, ref string picked)
    {
        if (!ImGui.BeginCombo(id, label(current), ImGuiComboFlags.HeightLarge))
            return;

        DrawComboSearch();
        foreach (var key in keys.Where(x => Matches(label(x), _comboSearch)))
        {
            if (ImGui.Selectable($"{label(key)}##{key}", key == current))
                picked = key;
        }
        ImGui.EndCombo();
    }

    #endregion

    #region Item Query filters

    private void DrawQueryRules()
    {
        ImGui.SeparatorText("Item Query filters");
        ImGui.TextWrapped("Written in the item filter syntax, like PickIt rules. They come before all other filters, from top to bottom. " +
                          "Example: ClassName == \"Ring\" && Rarity == ItemRarity.Rare && ItemLevel >= 75");

        StashRule delete = null;
        (StashRule A, StashRule B)? swap = null;
        var rules = Settings.Rules.Where(x => x.Kind == FilterKind.Query).ToList();
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            ImGui.PushID(Settings.Rules.IndexOf(rule));

            ImGui.BeginDisabled(i == 0);
            if (ImGui.ArrowButton("##up", ImGuiDir.Up))
                swap = (rules[i - 1], rule);
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(i == rules.Count - 1);
            if (ImGui.ArrowButton("##down", ImGuiDir.Down))
                swap = (rule, rules[i + 1]);
            ImGui.EndDisabled();

            ImGui.SameLine();
            ImGui.SetNextItemWidth(Em(14));
            if (EditText("##label", rule, rule.Label, out var label))
            {
                rule.Label = label.Trim();
                SaveSoon();
            }
            ImGui.SameLine();
            DrawTargetEditor(rule);
            ImGui.SameLine();
            if (ImGui.Button("Delete"))
                delete = rule;

            var lines = Math.Clamp(rule.Key.Count(x => x == '\n') + 2, 3, 12);
            if (EditText("##query", rule, rule.Key, out var query, new Vector2(-1, ImGui.GetTextLineHeight() * lines + ImGui.GetStyle().FramePadding.Y * 2)))
            {
                rule.Key = query;
                SaveSoon();
            }

            if (_draftOwner == (rule, "##query"))
                ImGui.TextColored(Muted, "Click outside the text box to check and save the query.");
            else if (ItemQueries.Get(rule.Key).Error is { } error)
                TextWrappedColored(Warning, $"ERROR, this filter is skipped: {error}");

            ImGui.Spacing();
            ImGui.PopID();
        }

        if (ImGui.Button("Add Item Query"))
        {
            Settings.Rules.Add(new StashRule { Kind = FilterKind.Query, Label = $"Query {rules.Count + 1}" });
            SaveSoon();
        }

        if (swap is { } pair)
        {
            var (a, b) = (Settings.Rules.IndexOf(pair.A), Settings.Rules.IndexOf(pair.B));
            (Settings.Rules[a], Settings.Rules[b]) = (pair.B, pair.A);
            SaveSoon();
        }
        DeleteRule(delete);
    }

    #endregion

    #region Shared

    private static float Em(float count) => ImGui.GetFontSize() * count;

    private void DrawTargetEditor(StashRule rule)
    {
        ImGui.SetNextItemWidth(Em(14));
        if (DrawTabCombo("##target", rule.Target, true, rule.Keep, out var tab, out var keep))
        {
            rule.Keep = keep;
            rule.Target = keep ? null : TabRef.To(tab);
            SaveSoon();
        }

        if (!rule.IsComplete)
        {
            ImGui.SameLine();
            ImGui.TextColored(Warning, "select a tab");
        }
        DrawMissingTabWarning(rule.Target);
    }

    private bool DrawTabCombo(string id, TabRef current, bool allowKeep, bool isKeep, out StashTab picked, out bool keep)
    {
        picked = null;
        keep = false;
        if (!ImGui.BeginCombo(id, isKeep ? KeepLabel : current?.Name ?? "(none)", ImGuiComboFlags.HeightLarge))
            return false;

        DrawComboSearch();
        if (allowKeep && Matches(KeepLabel, _comboSearch) && ImGui.Selectable(KeepLabel, isKeep))
            keep = true;
        picked = DrawTabList(_comboSearch, StashTabs.Resolve(current, _tabs)?.Index);
        if (picked != null)
            ImGui.CloseCurrentPopup();
        ImGui.EndCombo();
        return keep || picked != null;
    }

    private void DrawComboSearch()
    {
        if (ImGui.IsWindowAppearing())
        {
            _comboSearch = "";
            ImGui.SetKeyboardFocusHere();
        }
        ImGui.InputTextWithHint("##search", "Filter...", ref _comboSearch, 64);
    }

    /// <summary>A text box that reports its text once, when the user leaves it. With a size it has several lines.</summary>
    private bool EditText(string id, StashRule rule, string current, out string result, Vector2? multiline = null)
    {
        var owner = (rule, id);
        var text = (_draftOwner == owner ? _draftText : current) ?? "";
        var changed = multiline is { } size
            ? ImGui.InputTextMultiline(id, ref text, 8000, size)
            : ImGui.InputText(id, ref text, 200);
        if (changed)
        {
            _draftOwner = owner;
            _draftText = text;
        }

        result = text;
        if (_draftOwner != owner || ImGui.IsItemActive())
            return false;
        _draftOwner = default;
        _draftText = null;
        return true;
    }

    private static void TextWrappedColored(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    private void DeleteRule(StashRule rule)
    {
        if (rule != null && Settings.Rules.Remove(rule))
            SaveSoon();
    }

    private void DrawMissingTabWarning(TabRef reference)
    {
        if (reference == null || _tabs.Count == 0 || StashTabs.Resolve(reference, _tabs) != null)
            return;
        ImGui.SameLine();
        ImGui.TextColored(Warning, "tab not found");
    }

    private void DrawProtectedCells()
    {
        for (var y = 0; y < InventoryRows; y++)
        for (var x = 0; x < InventoryColumns; x++)
        {
            var cell = y * InventoryColumns + x;
            var isProtected = Settings.ProtectedCells.Contains(cell);
            if (x > 0)
                ImGui.SameLine();
            if (!ImGui.Checkbox($"##cell{cell}", ref isProtected))
                continue;
            if (isProtected)
                Settings.ProtectedCells.Add(cell);
            else
                Settings.ProtectedCells.Remove(cell);
            SaveSoon();
        }
    }

    #endregion
}
