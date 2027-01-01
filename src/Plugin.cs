using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;

namespace InventoryTidy;

public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 3;
    // Preserve the original property name for existing installations.
    public SortOptions Options { get; set; } = new();
    public SortOptions RetainerOptions { get; set; } = new();
    public ArmouryOptions ArmouryOptions { get; set; } = new();
}

public sealed partial class Plugin : IDalamudPlugin
{
    private sealed record Snapshot(string Label, ulong RetainerId, int Used, int Capacity, string? Blocker, IReadOnlyList<ArmouryGear>? Gear = null)
    {
        public static Snapshot Unavailable(string label, string reason) => new(label, 0, -1, 0, reason);
    }
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState playerState;
    private readonly ICondition conditions;
    private readonly IGameGui gameGui;
    private readonly IDataManager data;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly Configuration config;
    private bool open, disposed, playerShowCommands, retainerShowCommands, armouryShowCommands;
    private string gearFilter = "";
    private SortTarget? requestedTab;
    private SortRequest? pending;
    private DateTime nextSort = DateTime.MinValue, nextRefresh = DateTime.MinValue;
    private string playerStatus = "Ready to organize your inventory.";
    private string retainerStatus = "Open a retainer's inventory to organize it.";
    private string armouryStatus = "Ready to organize your Armoury Chest.";
    private Snapshot player = Snapshot.Unavailable("Player inventory", "Log in to your character.");
    private Snapshot retainer = Snapshot.Unavailable("Retainer inventory", "Open a retainer's inventory at the summoning bell.");
    private Snapshot armoury = Snapshot.Unavailable("Armoury Chest", "Log in to your character.");
    private static readonly InventoryType[] PlayerBags = { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };
    private static readonly InventoryType[] RetainerBags = { InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4, InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7 };
    private static readonly InventoryType[] ArmouryBags = { InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar, InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings, InventoryType.ArmorySoulCrystal };
    private static readonly string[] ArmouryLabels = { "Main hand", "Off hand", "Head", "Body", "Hands", "Legs", "Feet", "Earrings", "Necklace", "Bracelets", "Rings", "Soul crystal" };

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework,
        IClientState client, IPlayerState playerState, ICondition conditions, IGameGui gameGui, IDataManager data, IChatGui chat, IPluginLog log)
    {
        this.pi = pi; this.commands = commands; this.framework = framework;
        this.client = client; this.playerState = playerState; this.conditions = conditions; this.gameGui = gameGui; this.data = data; this.chat = chat; this.log = log;
        config = pi.GetPluginConfig() as Configuration ?? new Configuration();
        config.Options ??= new SortOptions();
        config.RetainerOptions ??= new SortOptions();
        config.ArmouryOptions ??= new ArmouryOptions();
        if (config.Version < 3) { config.Version = 3; pi.SavePluginConfig(config); }
        if (!commands.AddHandler("/tidyinv", new CommandInfo(OnCommand)
        { HelpMessage = "Open Inventory Tidy. /tidyinv sort sorts bags; /tidyinv retainer sort sorts the open retainer; /tidyinv armoury sort sorts the Armoury Chest." }))
            throw new InvalidOperationException("/tidyinv is already registered by another plugin.");
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
        framework.Update += Update;
    }

    private void Open() => open = true;
    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) { Open(); return; }
        if (parts[0].Equals("sort", StringComparison.OrdinalIgnoreCase) && parts.Length == 1) { QueueSort(SortTarget.Player); return; }
        bool isRetainer = parts[0].Equals("retainer", StringComparison.OrdinalIgnoreCase);
        bool isPlayer = parts[0].Equals("player", StringComparison.OrdinalIgnoreCase);
        bool isArmoury = parts[0].Equals("armoury", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("armory", StringComparison.OrdinalIgnoreCase);
        if (isRetainer || isPlayer || isArmoury)
        {
            var target = isRetainer ? SortTarget.Retainer : isArmoury ? SortTarget.Armoury : SortTarget.Player;
            if (parts.Length == 2 && parts[1].Equals("sort", StringComparison.OrdinalIgnoreCase)) { QueueSort(target); return; }
            if (parts.Length == 1) { requestedTab = target; Open(); return; }
        }
        chat.PrintError("[Inventory Tidy] Usage: /tidyinv, /tidyinv sort, /tidyinv retainer [sort], /tidyinv armoury [sort]");
    }

    private SortOptions Options(SortTarget target) => target == SortTarget.Player ? config.Options : config.RetainerOptions;
    private Snapshot State(SortTarget target) => target switch { SortTarget.Player => player, SortTarget.Retainer => retainer, _ => armoury };
    private IReadOnlyList<string> BuildPlan(SortTarget target) => target == SortTarget.Armoury ? SortPlan.BuildArmoury(config.ArmouryOptions) : SortPlan.Build(Options(target), target);
    private void SetStatus(SortTarget target, string message, bool error = false, bool print = false)
    {
        if (target == SortTarget.Player) playerStatus = message; else if (target == SortTarget.Retainer) retainerStatus = message; else armouryStatus = message;
        if (error) chat.PrintError("[Inventory Tidy] " + message);
        else if (print) chat.Print("[Inventory Tidy] " + message);
    }

    private void QueueSort(SortTarget target)
    {
        if (disposed || pending != null || CleanupBusy) return;
        var state = State(target);
        if (DateTime.UtcNow < nextSort) { SetStatus(target, "Wait a moment before sorting again.", true); return; }
        if (target == SortTarget.Retainer && (state.Blocker != null || state.RetainerId == 0))
        { SetStatus(target, state.Blocker ?? "Open a retainer's inventory first.", true); return; }
        var request = new SortRequest(target, state.RetainerId, BuildPlan(target));
        if (Interlocked.CompareExchange(ref pending, request, null) == null)
            SetStatus(target, "Sort queued.");
    }

    private string? GetCommonBlocker()
    {
        if (!client.IsLoggedIn) return "Log in to your character.";
        if (client.IsPvP || client.IsGPosing) return "Exit PvP or Group Pose first.";
        if (conditions[ConditionFlag.InCombat] || conditions[ConditionFlag.Casting] || conditions[ConditionFlag.Unconscious])
            return "Finish combat or casting first.";
        if (conditions[ConditionFlag.Crafting] || conditions[ConditionFlag.PreparingToCraft] || conditions[ConditionFlag.Gathering] ||
            conditions[ConditionFlag.Fishing] || conditions[ConditionFlag.MeldingMateria])
            return "Finish crafting, gathering, fishing or melding first.";
        if (conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51] || conditions[ConditionFlag.LoggingOut] ||
            conditions[ConditionFlag.WatchingCutscene] || conditions[ConditionFlag.WatchingCutscene78] || conditions[ConditionFlag.OccupiedInCutSceneEvent])
            return "Wait for the transition or cutscene to finish.";
        if (conditions[ConditionFlag.TradeOpen]) return "Close the trade window first.";
        return null;
    }

    private string? GetPlayerBlocker()
    {
        var common = GetCommonBlocker();
        if (common != null) return common;
        if (conditions[ConditionFlag.Occupied] || conditions[ConditionFlag.Occupied30] || conditions[ConditionFlag.Occupied33] ||
            conditions[ConditionFlag.Occupied38] || conditions[ConditionFlag.Occupied39] || conditions[ConditionFlag.OccupiedInEvent] ||
            conditions[ConditionFlag.OccupiedInQuestEvent] || conditions[ConditionFlag.OccupiedSummoningBell])
            return "Close the current interaction first.";
        return null;
    }

    private bool Visible(string name)
    {
        var addon = gameGui.GetAddonByName(name, 1);
        return !addon.IsNull && addon.IsVisible && addon.IsReady;
    }

    private unsafe Snapshot ReadTarget(SortTarget target)
    {
        bool isRetainer = target == SortTarget.Retainer;
        bool isArmoury = target == SortTarget.Armoury;
        var label = isRetainer ? "Retainer inventory" : isArmoury ? "Armoury Chest" : "Player inventory";
        var blocked = isRetainer ? GetCommonBlocker() : GetPlayerBlocker();
        if (blocked != null) return Snapshot.Unavailable(label, blocked);
        ulong id = 0;
        if (isRetainer)
        {
            // Retainer interactions normally set occupied/summoning-bell flags. Permit that
            // interaction ONLY with the actual entrust/withdraw addon and a matching active sorter.
            if (!Visible("InventoryRetainer") && !Visible("InventoryRetainerLarge"))
                return Snapshot.Unavailable(label, "At the summoning bell, select a retainer and open Entrust or withdraw items.");
            if (Visible("RetainerSell") || Visible("RetainerSellList") || Visible("SelectYesno") || Visible("InputNumeric") || Visible("ContextMenu"))
                return Snapshot.Unavailable(label, "Close the current item or selling dialog first.");
            var manager = RetainerManager.Instance();
            var active = manager == null ? null : manager->GetActiveRetainer();
            var ui = UIModule.Instance();
            var order = ui == null ? null : ui->GetItemOrderModule();
            if (active == null || active->RetainerId == 0 || order == null || order->ActiveRetainerId != active->RetainerId || order->GetActiveRetainerSorter() == null)
                return Snapshot.Unavailable(label, "Waiting for the active retainer and inventory sorter to load.");
            id = active->RetainerId;
            label = string.IsNullOrWhiteSpace(active->NameString) ? "Active retainer" : active->NameString;
        }
        var inventory = InventoryManager.Instance();
        if (inventory == null) return Snapshot.Unavailable(label, "Inventory is not loaded yet.");
        int used = 0, total = 0;
        var bags = isRetainer ? RetainerBags : isArmoury ? ArmouryBags : PlayerBags;
        // Resolve gear details only while the plugin window is open. Sorting itself uses the native engine.
        var gear = isArmoury && open ? new List<ArmouryGear>() : null;
        var itemSheet = gear != null ? data.GetExcelSheet<Item>() : null;
        var jobSheet = gear != null ? data.GetExcelSheet<ClassJobCategory>() : null;
        for (int bagIndex = 0; bagIndex < bags.Length; bagIndex++)
        {
            var bag = bags[bagIndex];
            var container = inventory->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded || container->Size <= 0 || container->Size > 100)
                return Snapshot.Unavailable(label, "Waiting for all inventory pages to load.");
            total += container->Size;
            for (int slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item == null) return Snapshot.Unavailable(label, "Waiting for inventory slots to load.");
                if (item->ItemId == 0) continue;
                used++;
                if (gear != null && itemSheet != null && jobSheet != null)
                {
                    uint itemId = item->GetBaseItemId();
                    if (itemSheet.TryGetRow(itemId, out var row))
                    {
                        uint categoryId = row.ClassJobCategory.RowId;
                        string category = jobSheet.TryGetRow(categoryId, out var job) ? job.Name.ExtractText() : "Unknown class/job";
                        if (string.IsNullOrWhiteSpace(category)) category = "Unspecified class/job";
                        gear.Add(new ArmouryGear(itemId, categoryId, category, row.LevelItem.RowId, row.Name.ExtractText(), ArmouryLabels[bagIndex]));
                    }
                    else gear.Add(new ArmouryGear(itemId, 0, "Unknown class/job", 0, $"Item #{itemId}", ArmouryLabels[bagIndex]));
                }
            }
        }
        return new Snapshot(label, id, used, total, null, gear);
    }

    private Snapshot RefreshTarget(SortTarget target, DateTime now)
    {
        try { return ReadTarget(target); }
        catch (Exception ex)
        {
            log.Error(ex, $"Inventory Tidy: {target} inventory read failed.");
            nextRefresh = now.AddSeconds(3);
            return Snapshot.Unavailable(target.ToString(), "Inventory could not be read.");
        }
    }

    private unsafe bool SorterAvailable(SortRequest request, FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModule* order)
    {
        if (request.Target == SortTarget.Player) return order->InventorySorter != null;
        if (request.Target == SortTarget.Retainer) return order->ActiveRetainerId == request.RetainerId && order->GetActiveRetainerSorter() != null;
        return order->ArmouryMainHandSorter != null && order->ArmouryOffHandSorter != null && order->ArmouryHeadSorter != null &&
            order->ArmouryBodySorter != null && order->ArmouryHandsSorter != null && order->ArmouryLegsSorter != null && order->ArmouryFeetSorter != null &&
            order->ArmouryEarsSorter != null && order->ArmouryNeckSorter != null && order->ArmouryWristsSorter != null &&
            order->ArmouryRingsSorter != null && order->ArmourySoulCrystalSorter != null;
    }

    private unsafe void Update(IFramework _)
    {
        if (disposed) return;
        var now = DateTime.UtcNow;
        if (UpdateArmouryCleanup(now)) return;
        var request = Interlocked.Exchange(ref pending, null);
        // Refresh even while the plugin window is closed, so the retainer slash command works.
        // Native reads are throttled; requests always re-read their target immediately before sorting.
        if (now >= nextRefresh || request != null)
        {
            nextRefresh = now.AddMilliseconds(250);
            player = RefreshTarget(SortTarget.Player, now);
            retainer = RefreshTarget(SortTarget.Retainer, now);
            if (open || request?.Target == SortTarget.Armoury) armoury = RefreshTarget(SortTarget.Armoury, now);
        }
        if (request == null) return;
        var target = request.Target;
        var state = State(target);
        if (state.Blocker != null) { SetStatus(target, state.Blocker, true); return; }
        if (!request.MatchesRetainer(state.RetainerId)) { SetStatus(target, "Retainer changed. Sort cancelled; please try again.", true); return; }
        if (state.Used == 0) { SetStatus(target, "This inventory is empty."); return; }
        if (now < nextSort) { SetStatus(target, "Wait a moment before sorting again.", true); return; }
        try
        {
            var ui = UIModule.Instance();
            var order = ui == null ? null : ui->GetItemOrderModule();
            if (ui == null || ui->GetRaptureShellModule() == null || order == null || !SorterAvailable(request, order))
            { SetStatus(target, "FFXIV's selected item sorter isn't available yet.", true); return; }
            // Dispatch only native sort commands on the framework thread. Never transfer or delete items.
            foreach (var line in request.Commands)
            {
                var text = new Utf8String(line);
                try { ui->ProcessChatBoxEntry(&text, 0, false); }
                finally { text.Dtor(); }
            }
            nextSort = DateTime.UtcNow.AddSeconds(3);
            SetStatus(target, $"Sort requested for {state.Label}. Check the new arrangement.", print: true);
        }
        catch (Exception ex)
        {
            nextSort = DateTime.UtcNow.AddSeconds(3);
            log.Error(ex, "Inventory Tidy: native sort request failed.");
            SetStatus(target, "Could not request the sort. Check the Dalamud log.", true);
        }
    }

    private void Draw()
    {
        if (!open) return;
        ImGui.SetNextWindowSize(new Vector2(485, 0), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Inventory Tidy###InventoryTidy", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        { ImGui.End(); return; }
        try
        {
            if (ImGui.BeginTabBar("InventoryTidyTabs"))
            {
                var wanted = requestedTab;
                if (ImGui.BeginTabItem("Player Inventory", wanted == SortTarget.Player ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                { try { DrawTarget(SortTarget.Player, ref playerShowCommands); } finally { ImGui.EndTabItem(); } }
                if (ImGui.BeginTabItem("Retainer Inventory", wanted == SortTarget.Retainer ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                { try { DrawTarget(SortTarget.Retainer, ref retainerShowCommands); } finally { ImGui.EndTabItem(); } }
                if (ImGui.BeginTabItem("Armoury Chest", wanted == SortTarget.Armoury ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                { try { DrawArmoury(); } finally { ImGui.EndTabItem(); } }
                requestedTab = null;
                ImGui.EndTabBar();
            }
        }
        finally { ImGui.End(); }
    }

    private void DrawArmoury()
    {
        var state = armoury;
        var options = config.ArmouryOptions;
        ImGui.TextUnformatted("Organize all 12 Armoury Chest equipment sections");
        if (state.Used >= 0)
        {
            ImGui.TextUnformatted($"{state.Used} / {state.Capacity} slots occupied - {state.Capacity - state.Used} free");
            ImGui.ProgressBar(state.Capacity > 0 ? (float)state.Used / state.Capacity : 0, new Vector2(-1, 0), "");
        }
        ImGui.Separator();
        ImGui.TextUnformatted("Native chest sorting");
        var categoryFirst = options.CategoryFirst;
        var reverse = options.ReverseCategories;
        var level = options.HigherItemLevelFirst;
        var hq = options.HighQualityFirst;
        bool changed = ImGui.Checkbox("Category first (weapon/job type where supported)", ref categoryFirst);
        changed |= ImGui.Checkbox("Reverse category order", ref reverse);
        changed |= ImGui.Checkbox("Highest item level first", ref level);
        changed |= ImGui.Checkbox("HQ first for identical gear", ref hq);
        if (changed)
        {
            options.CategoryFirst = categoryFirst; options.ReverseCategories = reverse;
            options.HigherItemLevelFirst = level; options.HighQualityFirst = hq;
            pi.SavePluginConfig(config);
        }
        ImGui.TextWrapped("Uses FFXIV's category and item-level sort rules. Exact job grouping for shared armor is displayed below; the native sorter has no separate job rule.");
        ImGui.BeginDisabled(state.Blocker != null || pending != null || CleanupBusy || DateTime.UtcNow < nextSort || state.Used == 0);
        if (ImGui.Button("Sort entire Armoury Chest", new Vector2(270, 34))) QueueSort(SortTarget.Armoury);
        ImGui.EndDisabled();
        if (state.Blocker != null) ImGui.TextWrapped(state.Blocker);
        else if (DateTime.UtcNow < nextSort) ImGui.TextUnformatted("Waiting for the sort to settle.");
        ImGui.TextWrapped(armouryStatus);
        ImGui.Checkbox("Show native commands", ref armouryShowCommands);
        if (armouryShowCommands) foreach (var command in BuildPlan(SortTarget.Armoury)) ImGui.TextUnformatted(command);
        DrawArmouryCleanup();
        ImGui.Separator();
        ImGui.TextUnformatted("Gear by eligible class/job and item level");
        ImGui.InputText("Filter gear or job", ref gearFilter, 128);
        if (state.Gear == null) { ImGui.TextUnformatted("Gear list unavailable."); return; }
        var filtered = ArmouryGearOrder.Sort(state.Gear, options.HigherItemLevelFirst)
            .Where(x => string.IsNullOrWhiteSpace(gearFilter) || x.Name.Contains(gearFilter.Trim(), StringComparison.OrdinalIgnoreCase) ||
                x.JobCategory.Contains(gearFilter.Trim(), StringComparison.OrdinalIgnoreCase) || x.Slot.Contains(gearFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => (x.JobCategoryId, x.JobCategory)).ToArray();
        if (ImGui.BeginChild("ArmouryGearList", new Vector2(440, 250), true))
        {
            if (filtered.Length == 0) ImGui.TextUnformatted("No matching gear.");
            foreach (var group in filtered)
            {
                if (!ImGui.CollapsingHeader($"{group.Key.JobCategory} ({group.Count()})###job{group.Key.JobCategoryId}")) continue;
                foreach (var item in group)
                    ImGui.TextWrapped($"iLv {item.ItemLevel} | {item.Slot} | {item.Name}");
            }
        }
        ImGui.EndChild();
    }

    private void DrawTarget(SortTarget target, ref bool showCommands)
    {
        var state = State(target);
        bool isRetainer = target == SortTarget.Retainer;
        ImGui.TextUnformatted(isRetainer ? "Organize the currently opened retainer's seven pages" : "Organize your four main inventory pages");
        if (isRetainer && state.RetainerId != 0) ImGui.TextUnformatted("Active retainer: " + state.Label);
        if (state.Used >= 0)
        {
            ImGui.TextUnformatted($"{state.Used} / {state.Capacity} slots occupied - {state.Capacity - state.Used} free");
            ImGui.ProgressBar(state.Capacity > 0 ? (float)state.Used / state.Capacity : 0, new Vector2(-1, 0), "");
        }
        else ImGui.TextUnformatted("Inventory unavailable");
        ImGui.Separator();
        ImGui.TextUnformatted("Sort rules (category is always first)");
        var options = Options(target);
        var reverse = options.ReverseCategories;
        var level = options.HigherItemLevelFirst;
        var hq = options.HighQualityFirst;
        var stack = options.LargerStacksFirst;
        bool changed = ImGui.Checkbox("Reverse category order", ref reverse);
        changed |= ImGui.Checkbox("Higher item level first within category", ref level);
        changed |= ImGui.Checkbox("HQ before NQ for identical items", ref hq);
        changed |= ImGui.Checkbox("Larger stacks first for identical items", ref stack);
        if (changed)
        {
            options.ReverseCategories = reverse; options.HigherItemLevelFirst = level;
            options.HighQualityFirst = hq; options.LargerStacksFirst = stack;
            pi.SavePluginConfig(config);
        }
        ImGui.TextWrapped("Similar item types are grouped together. Existing stacks stay intact; no items are sold, discarded, or transferred.");
        ImGui.Separator();
        bool disabled = state.Blocker != null || pending != null || CleanupBusy || DateTime.UtcNow < nextSort || state.Used == 0;
        ImGui.BeginDisabled(disabled);
        if (ImGui.Button(isRetainer ? "Sort retainer now" : "Sort inventory now", new Vector2(220, 34))) QueueSort(target);
        ImGui.EndDisabled();
        if (state.Blocker != null) ImGui.TextWrapped(state.Blocker);
        else if (DateTime.UtcNow < nextSort) ImGui.TextUnformatted("Waiting for the sort to settle.");
        ImGui.TextWrapped(isRetainer ? retainerStatus : playerStatus);
        ImGui.Checkbox("Show native commands", ref showCommands);
        if (showCommands) foreach (var command in SortPlan.Build(options, target)) ImGui.TextUnformatted(command);
    }

    public void Dispose()
    {
        disposed = true;
        Interlocked.Exchange(ref pending, null);
        framework.Update -= Update;
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenMainUi -= Open;
        pi.UiBuilder.OpenConfigUi -= Open;
        commands.RemoveHandler("/tidyinv");
    }
}
