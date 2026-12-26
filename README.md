# Inventory Tidy

A lightweight FFXIV Dalamud plugin that arranges your main inventory by item type in one click.

## Install

1. In-game, open Dalamud Settings (`/xlsettings`).
2. Open the **Experimental** tab and find **Custom Plugin Repositories**.
3. Add `https://raw.githubusercontent.com/mjtaylor31666/InventoryTidy/main/pluginmaster.json`, enable it, and save.
4. Open the Plugin Installer (`/xlplugins`), search for **Inventory Tidy**, and install it.

## Use

- `/tidyinv`: open the organizer. Click **Sort inventory now**.
- `/tidyinv sort`: request a sort directly using your saved options.
- The default grouping is game item category, then item ID, HQ before NQ, and larger existing stacks first for identical items. Reverse categories or prioritize higher item levels using the saved options.
- The status panel shows occupied and empty slots while the inventory is available. A three-second cooldown prevents repeated sort requests.

Inventory Tidy sends the game's built-in `/itemsort` commands for the four main bags. It deliberately excludes the per-tab rule so grouping can span the bags. The game controls exact category order and the final inventory arrangement. It does not merge or split stacks, discard items, sell them, or touch your armoury chest, retainer, saddlebag, or other storage. Sort requests are blocked when the character is logged out, fighting, crafting, gathering, in a cutscene, trading, or otherwise occupied.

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

Both builds generate `latest.zip` and `pluginmaster.json`. The ZIP contains only the plugin assembly, manifest, and dependency manifest (not any Dalamud or game binaries). To install a local development build, extract the ZIP and add the absolute `InventoryTidy.dll` path to Dalamud's Dev Plugin Locations, then enable the dev plugin.

## Verification

Version 1.0.0.0 compiled against Dalamud 15.0.5.0. The offline test harness covers all 16 combinations of sort options and verifies that category has highest priority, the main inventory is the only target, and a sort request contains exactly one clear and execute. Live in-game behavior must still be confirmed; the plugin reports submission, not guaranteed server-side completion.
