# Stash For Dummies (PoE2)

Moves the inventory into the stash with Ctrl+Click, one click per item, grouped by target tab.

1. In the plugin settings, pick the **Dumb Tab**. Everything without a filter goes there.
2. Open the stash and the inventory, then press the hotkey (default F3) or the **Stash items** button.
3. Middle-click an item in the inventory or stash to send it, or items like it, to another tab. The button can be
   changed in the settings (**Open filter menu**), also to a keyboard key.

To stop a run: move the mouse, close the stash, or press the hotkey again.

## Filters

If several filters match an item, the first of these wins:

| Filter | Example |
| --- | --- |
| Item Query | `ClassName == "Ring" && Rarity == ItemRarity.Rare && ItemLevel >= 75` |
| by Name | Greater Iron Rune; for an identified unique, its unique name |
| by Waystone Tier | Tier 13 and higher (the highest matching tier wins) |
| by Category + Rarity | Unique Ring |
| by Type | Essences, Runes, Distilled Emotions: parts of the big currency and socketable classes |
| by Category | Waystones, Tablets, Omen, Ring |
| by Rarity | All Magic items |

The menu only offers filters that make sense for the clicked item. Instead of a tab, a filter can also say
**Keep in inventory**. **Clear** removes the filter that currently decides where the item goes.

All filters can be edited and deleted in the plugin settings under **Filters**.

### Item Query

Added in the plugin settings with **Add Item Query**, written in the item filter syntax (like PickIt's .ifl rules).
Several queries are tried from top to bottom; the arrows change the order. Inside one filter, a blank line separates
alternatives: the item has to match one of them. The text is checked and saved when you click outside the text box.
A query that doesn't compile is marked with an error and skipped; its items go to the next matching filter or the
Dumb Tab.

Tabs are remembered by name and type. If you rename a tab, its filters show "tab not found" and the items stay in
the inventory until you pick the tab again.

## Editing the settings file

The settings are in `config/<profile>/StashForDummies_settings.json` (the profile is usually `global`). Save the file,
then press **Reload settings from file** at the bottom of the plugin settings, before you change anything in the HUD:
every change in the HUD overwrites the file. If the file has a mistake, the button shows the line and nothing changes.
