using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ExileCore2;

namespace StashForDummies;

public partial class StashForDummies : BaseSettingsPlugin<StashForDummiesSettings>
{
    private const int TabRefreshMs = 1000;

    private List<StashTab> _tabs = [];
    private long _nextTabRefresh;
    private bool _saveRequested;

    public override bool Initialise()
    {
        Name = "Stash For Dummies";
        _tabs = Settings.KnownTabs;
        Input.RegisterKey(Keys.Escape);
        Input.RegisterKey(Settings.StashHotkey.Value);
        Settings.StashHotkey.OnValueChanged += () => Input.RegisterKey(Settings.StashHotkey.Value);
        Settings.Enable.OnValueChanged += (_, enabled) =>
        {
            if (!enabled)
                DropRun();
        };
        return true;
    }

    public override void AreaChange(AreaInstance area)
    {
        DropRun();
        _popup = null;
    }

    public override void OnClose() => DropRun();

    public override void OnPluginDestroyForHotReload() => DropRun();

    public override void Tick()
    {
        // Pumped even when the game or the panels are gone: the run then ends itself and lets go of Ctrl.
        PumpRun();
        if (_saveRequested)
        {
            _saveRequested = false;
            _SaveSettings();
        }

        if (!GameController.InGame)
            return;

        if (!IsRunning && Environment.TickCount64 >= _nextTabRefresh && GameController.IngameState.IngameUi.InventoryPanel.IsVisible)
            RefreshTabs();

        if (Settings.StashHotkey.PressedOnce())
            StartOrStop(fromOverlay: false);

        UpdateMiddleClick();
    }

    public override void Render()
    {
        if (!GameController.InGame)
            return;

        DrawStashButton();
        DrawPopup();
    }

    private void RefreshTabs()
    {
        _nextTabRefresh = Environment.TickCount64 + TabRefreshMs;
        var tabs = StashTabs.Read(GameController);
        // The server list can be empty until the stash was opened once: keep what we know.
        if (tabs.Count == 0)
            return;

        // "Unavailable" is only visible in the stash UI; remember it while the stash is closed.
        if (!GameController.IngameState.IngameUi.StashElement.IsVisible)
        {
            foreach (var tab in tabs)
                tab.CanDeposit &= _tabs.FirstOrDefault(x => x.Index == tab.Index && x.Name == tab.Name)?.CanDeposit ?? true;
        }

        _tabs = tabs;
        Settings.KnownTabs = tabs;

        // Follow tabs that were moved, so tabs with the same name stay distinguishable.
        foreach (var reference in Settings.Rules.Select(x => x.Target).Append(Settings.DumbTab))
        {
            if (StashTabs.Resolve(reference, tabs) is { } tab)
                reference.Index = tab.Index;
        }
    }

    /// <summary>Saves in the next tick, not in the middle of drawing a window.</summary>
    private void SaveSoon() => _saveRequested = true;

    private void SetRule(FilterOption option, bool keep, StashTab tab)
    {
        Settings.Rules.RemoveAll(x => x.Kind == option.Kind && x.Key == option.Key);
        Settings.Rules.Add(new StashRule
        {
            Kind = option.Kind,
            Key = option.Key,
            Label = option.Label,
            Keep = keep,
            Target = keep ? null : TabRef.To(tab),
        });
        SaveSoon();
    }

    private void RemoveRule(FilterKind kind, string key)
    {
        Settings.Rules.RemoveAll(x => x.Kind == kind && x.Key == key);
        SaveSoon();
    }
}
