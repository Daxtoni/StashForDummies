using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared;
using ExileCore2.Shared.Enums;
using RectangleF = ExileCore2.Shared.RectangleF;

namespace StashForDummies;

public partial class StashForDummies
{
    private const int InventoryColumns = 12;
    private const int InventoryRows = 5;
    private const int KeyResponseTimeoutMs = 350;
    private const int MaxIgnoredKeyPresses = 3;
    private const int ServerAnswerTimeoutMs = 800;

    private sealed record InventoryItem(int X, int Y, RectangleF Rect, ItemInfo Info);

    private sealed record PlannedItem(InventoryItem Item, bool HasFilter);

    private sealed record TabGroup(StashTab Tab, List<PlannedItem> Items);

    private SyncTask<bool> _run;
    private string _abort;
    private Vector2? _cursor;
    private bool _ctrlDown;
    private bool _shiftDown;
    private string _status = "";

    private bool IsRunning => _run != null;

    private bool PanelsOpen =>
        GameController.InGame &&
        GameController.IngameState.IngameUi is { StashElement.IsVisible: true, InventoryPanel.IsVisible: true };

    private Vector2 WindowOffset => GameController.Window.GetWindowRectangleTimeCache.TopLeft;

    /// <param name="fromOverlay">Started by a click on the overlay, which has taken the focus from the game.</param>
    private void StartOrStop(bool fromOverlay)
    {
        if (IsRunning)
            Stop("stopped by you");
        else if (PanelsOpen)
            _run = Run(fromOverlay);
    }

    private void FocusGame() => WinApi.SetForegroundWindow(GameController.Window.Process.MainWindowHandle);

    /// <summary>Doesn't use Stopped(): that would end the run because the game has no focus yet.</summary>
    private async SyncTask<bool> WaitForGameFocus(bool takeFocus)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (takeFocus && !GameController.Window.IsForeground())
                FocusGame();

            var until = Environment.TickCount64 + 200;
            do
            {
                if (GameController.Window.IsForeground())
                    return true;
                await TaskUtils.NextFrame();
            } while (Environment.TickCount64 < until);
        }

        return Stop("the game window isn't focused");
    }

    private void PumpRun()
    {
        if (_run != null)
            TaskUtils.RunOrRestart(ref _run, () => null);
    }

    /// <summary>For when the run can't be pumped to its end any more (plugin disabled, unloaded, area change).</summary>
    private void DropRun()
    {
        _run = null;
        ReleaseKeys();
    }

    private async SyncTask<bool> Run(bool fromOverlay)
    {
        _abort = null;
        _cursor = null;
        _status = "";
        var start = Input.ForceMousePosition;
        try
        {
            if (await WaitForGameFocus(fromOverlay))
                await StashEverything();
            ReleaseKeys();
            if (_cursor != null && !Stopped())
                await MoveTo(start, 40);
        }
        catch (Exception e)
        {
            Stop($"{e.GetType().Name}: {e.Message}");
            LogError($"{Name}: {e}");
        }
        finally
        {
            ReleaseKeys();
        }

        if (_abort != null)
            LogMessage($"{Name}: stopped, {_abort}", 5);
        return true;
    }

    private async SyncTask<bool> StashEverything()
    {
        if (CursorOccupied())
            return Stop("there is something on the cursor");

        foreach (var rule in Settings.Rules.Where(x => x.Kind == FilterKind.Query))
        {
            if (ItemQueries.Get(rule.Key).Error is { } error)
                LogError($"{Name}: filter '{rule.Label}' is skipped, {error}");
        }

        RefreshTabs();
        var startTab = GameController.IngameState.IngameUi.StashElement.IndexVisibleStash;
        var groups = PlanGroups(startTab);
        var total = groups.Sum(x => x.Items.Count);
        if (total == 0)
        {
            LogMessage($"{Name}: nothing to stash", 5);
            return true;
        }

        var clicked = new List<InventoryItem>();
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            _status = $"{group.Tab.Name} ({i + 1}/{groups.Count})";
            if (!await SwitchToTab(group.Tab))
            {
                if (Stopped())
                    return false;
                LogError($"{Name}: couldn't open tab '{group.Tab.Name}', its {group.Items.Count} item(s) stay in the inventory");
                continue;
            }

            foreach (var planned in group.Items)
            {
                if (!await CtrlClick(planned.Item, planned.HasFilter && Settings.BypassAffinity))
                    return false;
                clicked.Add(planned.Item);
            }

            ReleaseKeys();
            // Let the server take the items before the next tab opens.
            await WaitUntil(() => StillThere(clicked).Count == 0, ServerAnswerTimeoutMs);
            if (Stopped())
                return false;
        }

        var left = StillThere(clicked);
        LogMessage($"{Name}: stashed {clicked.Count - left.Count} of {total} items", 5);
        if (left.Count > 0)
            LogError($"{Name}: not accepted (tab full or wrong tab type?): {string.Join(", ", left.Select(x => x.Info.DisplayName).Distinct())}");

        if (Settings.ReturnToStartTab && _tabs.FirstOrDefault(x => x.Index == startTab) is { } origin)
            await SwitchToTab(origin);
        return true;
    }

    /// <summary>Groups the inventory by target tab, ordered so the tabs are visited in one sweep.</summary>
    private List<TabGroup> PlanGroups(int startTab)
    {
        var groups = new Dictionary<int, TabGroup>();
        var problems = new HashSet<string>();
        foreach (var item in ReadInventory())
        {
            if (Settings.ProtectedCells.Contains(item.Y * InventoryColumns + item.X))
                continue;

            var rule = item.Info.FindRule(Settings.Rules);
            if (rule?.Keep == true)
                continue;

            // A filter whose tab is gone does not fall back to the Dumb Tab: the item was meant for somewhere else.
            var wanted = rule != null ? rule.Target : Settings.DumbTab;
            if (StashTabs.Resolve(wanted, _tabs) is not { } tab)
            {
                problems.Add(wanted == null ? "no Dumb Tab selected in the settings" : $"tab '{wanted.Name}' not found, pick it again in the settings");
                continue;
            }

            if (!groups.TryGetValue(tab.Index, out var group))
                groups[tab.Index] = group = new TabGroup(tab, []);
            group.Items.Add(new PlannedItem(item, rule != null));
        }

        foreach (var problem in problems)
            LogError($"{Name}: items left in the inventory, {problem}");

        var ordered = groups.Values.OrderBy(x => x.Tab.Index).ToList();
        if (ordered.Count > 1 && Math.Abs(ordered[^1].Tab.Index - startTab) < Math.Abs(ordered[0].Tab.Index - startTab))
            ordered.Reverse();

        // Column by column keeps the mouse paths short.
        foreach (var group in ordered)
            group.Items.Sort((a, b) => (a.Item.X, a.Item.Y).CompareTo((b.Item.X, b.Item.Y)));
        return ordered;
    }

    /// <summary>
    /// A held item is read from the server's cursor inventory. Cursor.Action also knows about a currency waiting for its
    /// target, but it is garbage when its offset is outdated after a game patch, so only its real values count.
    /// </summary>
    private bool CursorOccupied() =>
        GameController.IngameState.ServerData.PlayerInventories
            .FirstOrDefault(x => x?.TypeId == InventoryNameE.Cursor1)?.Inventory?.InventorySlotItems is { Count: > 0 } ||
        GameController.IngameState.IngameUi.Cursor?.Action
            is MouseActionType.HoldItem or MouseActionType.UseItem or MouseActionType.HoldItemForSell;

    private IList<ServerInventory.InventSlotItem> InventorySlots() =>
        GameController.IngameState.ServerData.PlayerInventories.FirstOrDefault()?.Inventory?.InventorySlotItems ?? [];

    private List<InventoryItem> ReadInventory()
    {
        var elements = new Dictionary<long, NormalInventoryItem>();
        foreach (var element in GameController.IngameState.IngameUi.InventoryPanel[InventoryIndex.PlayerInventory]?.VisibleInventoryItems ?? [])
        {
            if (element?.Item is { Address: not 0 } entity)
                elements[entity.Address] = element;
        }

        var result = new List<InventoryItem>();
        foreach (var slot in InventorySlots())
        {
            if (slot?.Item is not { Address: not 0 } entity || ItemInfo.From(entity, GameController) is not { } info)
                continue;
            var rect = elements.TryGetValue(entity.Address, out var element) ? element.GetClientRect() : slot.GetClientRect();
            if (rect.Width > 0 && rect.Height > 0)
                result.Add(new InventoryItem(slot.PosX, slot.PosY, rect, info));
        }

        return result;
    }

    private List<InventoryItem> StillThere(List<InventoryItem> items)
    {
        var now = InventorySlots().Where(x => x?.Item != null).Select(x => (x.PosX, x.PosY, x.Item.Path)).ToHashSet();
        return items.Where(x => now.Contains((x.X, x.Y, x.Info.Path))).ToList();
    }

    #region Tabs

    private async SyncTask<bool> SwitchToTab(StashTab tab)
    {
        ReleaseKeys();
        var stash = GameController.IngameState.IngameUi.StashElement;
        var names = StashTabs.UiNames(stash);
        if (tab.Index >= names.Count || names[tab.Index] != tab.Name)
            return false;

        // One key press at a time, each confirmed by the game, so a lost key press can't end on a wrong tab.
        var ignored = 0;
        var presses = 0;
        while (stash.IndexVisibleStash != tab.Index)
        {
            var before = stash.IndexVisibleStash;
            if (Stopped() || ignored >= MaxIgnoredKeyPresses || ++presses > names.Count * 2)
                return false;

            var key = tab.Index < before ? Keys.Left : Keys.Right;
            Input.KeyDown(key);
            try
            {
                await Delay(Settings.Delays.TabKey);
            }
            finally
            {
                Input.KeyUp(key);
            }

            ignored = await WaitUntil(() => stash.IndexVisibleStash != before, KeyResponseTimeoutMs) ? 0 : ignored + 1;
        }

        if (presses == 0 && IsLoaded(tab.Index))
            return true;
        return await WaitUntil(() => IsLoaded(tab.Index), Settings.Delays.TabLoadTimeout) && await Delay(Settings.Delays.AfterTabSwitch);
    }

    // Not VisibleStash: that stays null on some special tabs (e.g. Unique) even when they are open and loaded.
    private bool IsLoaded(int index)
    {
        var stash = GameController.IngameState.IngameUi.StashElement;
        return stash.IndexVisibleStash == index && stash.Inventories is { } all && index < all.Count &&
               all[index]?.Inventory is { Address: not 0 };
    }

    #endregion

    #region Mouse and keyboard

    private async SyncTask<bool> CtrlClick(InventoryItem item, bool withShift)
    {
        // Aim near the middle, not always at the same pixel.
        var spread = item.Rect.Size * 0.15f;
        var point = item.Rect.Center + new Vector2(RandomBetween(-spread.X, spread.X), RandomBetween(-spread.Y, spread.Y));

        if (!await MoveTo(WindowOffset + point, MathF.Min(item.Rect.Width, item.Rect.Height)))
            return false;

        // A missing hover is no reason to skip the item: some tooltip states hide it.
        await WaitUntil(() => IsHovered(item, point), Settings.Delays.HoverTimeout);
        if (Stopped())
            return false;

        if (!_ctrlDown)
        {
            _ctrlDown = true;
            Input.KeyDown(Keys.ControlKey);
        }
        if (withShift && !_shiftDown)
        {
            _shiftDown = true;
            Input.KeyDown(Keys.ShiftKey);
        }
        else if (!withShift && _shiftDown)
        {
            _shiftDown = false;
            Input.KeyUp(Keys.ShiftKey);
        }

        if (!await Delay(Settings.Delays.BeforeClick))
            return false;
        Input.Click(MouseButtons.Left);
        return await Delay(Settings.Delays.AfterClick);
    }

    private bool IsHovered(InventoryItem item, Vector2 point) =>
        GameController.IngameState.UIHover is { Address: not 0, IsValid: true } hover &&
        hover.GetClientRect().Contains(point) &&
        hover.AsObject<NormalInventoryItem>().Item?.Path == item.Info.Path;

    /// <summary>
    /// Fast start, soft landing, on a slightly bent line; the duration grows with the distance and shrinks with
    /// the target size (Fitts's law). Positions follow the clock, so a slow frame means fewer steps, not a slower move.
    /// </summary>
    private async SyncTask<bool> MoveTo(Vector2 target, float targetSize)
    {
        if (Stopped())
            return false;

        target = Round(target);
        var start = Input.ForceMousePosition;
        var distance = Vector2.Distance(start, target);
        if (Settings.Delays.SmoothMouse && distance > 3)
        {
            var duration = (60f + 75f * MathF.Log2(distance / MathF.Max(targetSize, 4f) + 1f)) *
                           RandomBetween(0.85f, 1.15f) * 100f / Settings.Delays.MouseSpeed;
            var direction = (target - start) / distance;
            var bend = new Vector2(-direction.Y, direction.X) * distance * RandomBetween(-0.08f, 0.08f);
            var control = Vector2.Lerp(start, target, RandomBetween(0.3f, 0.6f)) + bend;

            var clock = Stopwatch.StartNew();
            for (var t = 0f; t < 1f; t = (float)clock.Elapsed.TotalMilliseconds / duration)
            {
                var eased = 1f - MathF.Pow(1f - t, 3f);
                SetCursor(Round(Vector2.Lerp(Vector2.Lerp(start, control, eased), Vector2.Lerp(control, target, eased), eased)));
                await TaskUtils.NextFrame();
                if (Stopped())
                    return false;
            }
        }

        SetCursor(target);
        return true;
    }

    private void SetCursor(Vector2 position)
    {
        Input.SetCursorPos(position);
        _cursor = position;
    }

    private void ReleaseKeys()
    {
        if (_ctrlDown)
            Input.KeyUp(Keys.ControlKey);
        if (_shiftDown)
            Input.KeyUp(Keys.ShiftKey);
        _ctrlDown = _shiftDown = false;
    }

    #endregion

    #region Flow

    private bool Stop(string why)
    {
        _abort ??= why;
        return false;
    }

    private bool Stopped()
    {
        if (_abort != null)
            return true;

        if (Input.GetKeyState(Keys.Escape))
            Stop("Escape pressed");
        else if (!GameController.Window.IsForeground())
            Stop("the game lost focus");
        else if (!PanelsOpen)
            Stop("stash or inventory closed");
        else if (_cursor is { } cursor &&
                 Vector2.Distance(Input.ForceMousePosition, cursor) > GameController.Window.GetWindowRectangleTimeCache.Height * 0.04f)
            Stop("you moved the mouse");

        return _abort != null;
    }

    /// <summary>False when the run was stopped meanwhile.</summary>
    private async SyncTask<bool> Delay(int ms)
    {
        var until = Environment.TickCount64 + ms + Random.Shared.Next(Settings.Delays.RandomExtra + 1);
        do
        {
            await TaskUtils.NextFrame();
            if (Stopped())
                return false;
        } while (Environment.TickCount64 < until);

        return true;
    }

    /// <summary>False when the condition wasn't met in time or the run was stopped.</summary>
    private async SyncTask<bool> WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (!Stopped())
        {
            if (condition())
                return true;
            if (Environment.TickCount64 >= until)
                return false;
            await TaskUtils.NextFrame();
        }

        return false;
    }

    private static float RandomBetween(float min, float max) => min + Random.Shared.NextSingle() * (max - min);

    private static Vector2 Round(Vector2 value) => new(MathF.Round(value.X), MathF.Round(value.Y));

    #endregion
}
