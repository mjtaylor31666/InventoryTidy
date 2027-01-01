# Inventory Tidy

A lightweight FFXIV Dalamud plugin that arranges your player and retainer inventories and Armoury Chest in one click, with separate tabs and sorting preferences.

## Install

1. In-game, open Dalamud Settings (`/xlsettings`).
2. Open the **Experimental** tab and find **Custom Plugin Repositories**.
3. Add `https://raw.githubusercontent.com/mjtaylor31666/InventoryTidy/main/pluginmaster.json`, enable it, and save.
4. Open the Plugin Installer (`/xlplugins`), search for **Inventory Tidy**, and install it.

## Use

- `/tidyinv`: open the organizer and choose **Player Inventory**, **Retainer Inventory**, or **Armoury Chest**.
- `/tidyinv sort` or `/tidyinv player sort`: sort the four player inventory pages with the saved player options.
- `/tidyinv retainer`: open the organizer directly on the Retainer Inventory tab.
- `/tidyinv retainer sort`: sort the currently open retainer using the saved retainer options.
- `/tidyinv armoury`: open the Armoury Chest tab. `/tidyinv armoury sort` sorts all 12 equipment sections using the saved armoury options. The `armory` spelling also works.
- The Armoury Chest defaults to native category first and highest item level first within category; uncheck **Category first** to prioritize item level across categories. It also includes a searchable gear list grouped by the item's actual eligible class/job category and ordered by item level. Shared armor appears in its shared job group, not duplicated under every job.
- In the Armoury Chest tab, click **Move all gear not on a gear set** to transfer unused equipment into empty player inventory slots. The preview shows movable items, protected gear, skipped special items, and available bag space. All saved gear sets, matching duplicate item IDs (including different quality or melds), currently equipped gear, and soul crystals are protected. Save at least one gear set before using cleanup. It stops when your bags are full, if the game context changes, or if a move cannot be confirmed; you can cancel between moves. Nothing is discarded or sold.
- At a summoning bell, choose a retainer and select **Entrust or withdraw items**. With the inventory screen open, click **Sort retainer now**. Repeat for each retainer you want to organize. The tab displays the active retainer's name and occupied/free slot counts.
- The default grouping is game item category, then item ID, HQ before NQ, and larger existing stacks first for identical items. Reverse categories or prioritize higher item levels using the saved options.
- The status panel shows occupied and empty slots while the inventory is available. A three-second cooldown prevents repeated sort requests.

Inventory Tidy sends the game's built-in `/itemsort` commands for the selected storage only: the four main bags, the active retainer's seven inventory pages, or the Armoury Chest. It deliberately excludes the per-tab rule so grouping can span the chosen inventory. The Armoury Chest native scope covers main/off-hand, head, body, hands, legs, feet, earrings, necklace, bracelets, rings and soul crystals. The native sorter supports category and item level, but does not expose a separate class/job eligibility sort key; exact class/job grouping of shared equipment is available in the plugin's read-only gear view, not guaranteed in the in-game chest. The game controls exact category order and the final inventory arrangement. Sorting does not transfer items between storages. Only the explicit Armoury Chest cleanup button transfers unequipped, non-protected gear to empty main inventory slots. Neither feature merges or splits stacks, discards items, sells them, or touches equipped gear, saddlebag, retainer equipment, market listings, crystals or gil. Sort requests are blocked when the character is logged out, fighting, crafting, gathering, in a cutscene or trading. The retainer tab permits the summoning-bell interaction only when the actual inventory screen is visible, the active retainer ID matches the active native sorter, and all seven pages are loaded. If the retainer changes before dispatch, the request is cancelled.

This uses the documented [FFXIV item sorting command](https://na.finalfantasyxiv.com/lodestone/playguide/db/text_command/a3840353abb/). Third-party plugins are not officially supported by Square Enix; use at your discretion.

## Build

Targets Dalamud API 15, .NET 10, x64. With .NET 10 SDK installed:

```powershell
.\build.ps1 -UseSdk -DalamudPath "$env:APPDATA\XIVLauncher\addon\Hooks\dev"
```

Alternatively, PowerShell 7 with a bundled Roslyn compiler and an installed XIVLauncher .NET 10 runtime supports the offline build and tests:

```powershell
.\build.ps1 -DalamudPath "$env:APPDATA\XIVLauncher\addon\Hooks\dev"
```

Both builds generate `packages/InventoryTidy-<AssemblyVersion>.zip` and `pluginmaster.json`. The ZIP contains only the plugin assembly, manifest, and dependency manifest (not any Dalamud or game binaries). Publish the version-specific package and updated repository manifest together. Never overwrite a published package or the legacy `latest.zip`: cached manifests may still refer to those exact bytes. The build verifies the DLL version, internal manifest and repository manifest match. To install a local development build, extract the ZIP and add the absolute `InventoryTidy.dll` path to Dalamud's Dev Plugin Locations, then enable the dev plugin.

If you encounter a plugin installer version mismatch immediately after an update, restart the game and refresh the custom repository. GitHub's raw CDN may briefly cache the previous repository manifest. The version-specific package URLs introduced in 1.2.1.0 prevent this from happening on subsequent releases.

## Verification

Version 1.3.0.0 compiled against Dalamud 15.0.5.0. The offline test harness covers 32 player/retainer option combinations, 16 armoury combinations, six target-identity cases, two exact class/job and item-level gear ordering cases, and 15 cleanup safety cases. Existing player and retainer preferences persist. New armoury preferences start with defaults. Live in-game behavior must still be confirmed; sorting reports command submission, and cleanup checks the source and destination after each transfer; actual in-game behavior has not been tested.
