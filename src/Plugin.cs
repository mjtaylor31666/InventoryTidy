using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace InventoryTidy;

public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public SortOptions Options { get; set; } = new();
}

public sealed class Plugin : IDalamudPlugin
{
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition conditions;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly Configuration config;
    private bool open;
    private bool disposed;
    private bool showCommands;
    private IReadOnlyList<string>? pending;
    private DateTime nextSort = DateTime.MinValue;
    private string status = "Ready to organize your inventory.";
    private string? blocker = "Log in to your character.";
    private int used = -1, capacity;
    private static readonly InventoryType[] Bags = { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework,
        IClientState client, ICondition conditions, IChatGui chat, IPluginLog log)
    {
        this.pi = pi; this.commands = commands; this.framework = framework;
        this.client = client; this.conditions = conditions; this.chat = chat; this.log = log;
        config = pi.GetPluginConfig() as Configuration ?? new Configuration();
        config.Options ??= new SortOptions();
        if (!commands.AddHandler("/tidyinv", new CommandInfo(OnCommand)
        { HelpMessage = "Open Inventory Tidy. Use /tidyinv sort to organize your four inventory pages." }))
            throw new InvalidOperationException("/tidyinv is already registered by another plugin.");
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
        framework.Update += Update;
    }

    private void Open() => open = true;

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("sort", StringComparison.OrdinalIgnoreCase)) QueueSort();
        else Open();
    }

    private void QueueSort()
    {
        if (disposed || pending != null) return;
        if (blocker != null || DateTime.UtcNow < nextSort)
        {
            status = blocker ?? "Wait a moment before sorting again.";
            chat.PrintError("[Inventory Tidy] " + status);
            return;
        }
        // Snapshot the chosen options before the framework tick.
        pending = SortPlan.Build(config.Options);
        status = "Sort queued…";
    }

    private string? GetBlocker()
    {
        if (!client.IsLoggedIn) return "Log in to your character.";
        if (client.IsPvP || client.IsGPosing) return "Exit PvP or Group Pose first.";
        if (conditions[ConditionFlag.InCombat] || conditions[ConditionFlag.Casting] ||
            conditions[ConditionFlag.Unconscious]) return "Finish combat or casting first.";
        if (conditions[ConditionFlag.Crafting] || conditions[ConditionFlag.PreparingToCraft] ||
            conditions[ConditionFlag.Gathering] || conditions[ConditionFlag.Fishing] ||
            conditions[ConditionFlag.MeldingMateria]) return "Finish crafting, gathering, fishing or melding first.";
        if (conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51] ||
            conditions[ConditionFlag.LoggingOut] || conditions[ConditionFlag.WatchingCutscene] ||
            conditions[ConditionFlag.WatchingCutscene78] || conditions[ConditionFlag.OccupiedInCutSceneEvent])
            return "Wait for the transition or cutscene to finish.";
        if (conditions[ConditionFlag.Occupied] || conditions[ConditionFlag.Occupied30] ||
            conditions[ConditionFlag.Occupied33] || conditions[ConditionFlag.Occupied38] ||
            conditions[ConditionFlag.Occupied39] || conditions[ConditionFlag.OccupiedInEvent] ||
            conditions[ConditionFlag.OccupiedInQuestEvent] || conditions[ConditionFlag.TradeOpen] ||
            conditions[ConditionFlag.OccupiedSummoningBell]) return "Close the current interaction first.";
        return null;
    }

    private unsafe void Update(IFramework _)
    {
        if (disposed) return;
        blocker = GetBlocker();
        if (!open && pending == null) return;
        used = -1;
        bool inventoryLoaded = false;
        if (blocker == null)
        {
            var inventory = InventoryManager.Instance();
            if (inventory != null)
            {
                int count = 0, total = 0;
                inventoryLoaded = true;
                foreach (var bag in Bags)
                {
                    var container = inventory->GetInventoryContainer(bag);
                    if (container == null || !container->IsLoaded || container->Size <= 0 || container->Size > 100)
                    { inventoryLoaded = false; break; }
                    total += container->Size;
                    for (int slot = 0; slot < container->Size; slot++)
                    {
                        var item = container->GetInventorySlot(slot);
                        if (item == null) { inventoryLoaded = false; break; }
                        if (item->ItemId != 0) count++;
                    }
                    if (!inventoryLoaded) break;
                }
                if (inventoryLoaded) { used = count; capacity = total; }
            }
            if (!inventoryLoaded) blocker = "Inventory is not loaded yet.";
        }
        if (pending == null) return;
        var plan = pending;
        pending = null;
        if (blocker != null) { status = blocker; chat.PrintError("[Inventory Tidy] " + status); return; }
        if (used == 0) { status = "Your inventory is empty."; return; }
        if (DateTime.UtcNow < nextSort) { status = "Wait a moment before sorting again."; return; }
        try
        {
            var ui = UIModule.Instance();
            if (ui == null || ui->GetRaptureShellModule() == null || ui->GetItemOrderModule() == null ||
                ui->GetItemOrderModule()->InventorySorter == null)
            { status = "FFXIV's item sorter isn't available yet."; return; }
            // Native text commands are dispatched on the game framework, never an async worker.
            // They set only the main inventory's temporary sort rules, then execute once.
            foreach (var line in plan)
            {
                var text = new Utf8String(line);
                try { ui->ProcessChatBoxEntry(&text, 0, false); }
                finally { text.Dtor(); }
            }
            nextSort = DateTime.UtcNow.AddSeconds(3);
            status = "Sort requested. Check your inventory for the new arrangement.";
            chat.Print("[Inventory Tidy] " + status);
        }
        catch (Exception ex)
        {
            nextSort = DateTime.UtcNow.AddSeconds(3);
            status = "Could not request the sort. Check the Dalamud log.";
            log.Error(ex, "Inventory Tidy: native sort request failed.");
            chat.PrintError("[Inventory Tidy] " + status);
        }
    }

    private void Draw()
    {
        if (!open) return;
        ImGui.SetNextWindowSize(new Vector2(460, 0), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Inventory Tidy###InventoryTidy", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        { ImGui.End(); return; }
        try
        {
            ImGui.TextUnformatted("Organize your four main inventory pages");
            if (used >= 0)
            {
                ImGui.TextUnformatted($"{used} / {capacity} slots occupied · {capacity - used} free");
                ImGui.ProgressBar(capacity > 0 ? (float)used / capacity : 0, new Vector2(-1, 0), "");
            }
            else ImGui.TextUnformatted("Inventory unavailable");
            ImGui.Separator();
            ImGui.TextUnformatted("Sort rules (category is always first)");
            var reverse = config.Options.ReverseCategories;
            var level = config.Options.HigherItemLevelFirst;
            var hq = config.Options.HighQualityFirst;
            var stack = config.Options.LargerStacksFirst;
            bool changed = ImGui.Checkbox("Reverse category order", ref reverse);
            changed |= ImGui.Checkbox("Higher item level first within category", ref level);
            changed |= ImGui.Checkbox("HQ before NQ for identical items", ref hq);
            changed |= ImGui.Checkbox("Larger stacks first for identical items", ref stack);
            if (changed)
            {
                config.Options.ReverseCategories = reverse; config.Options.HigherItemLevelFirst = level;
                config.Options.HighQualityFirst = hq; config.Options.LargerStacksFirst = stack;
                pi.SavePluginConfig(config);
            }
            ImGui.TextWrapped("Similar item types are grouped together. Existing stacks stay intact; no items are sold, discarded, or sent anywhere.");
            ImGui.Separator();
            bool disabled = blocker != null || pending != null || DateTime.UtcNow < nextSort || used == 0;
            ImGui.BeginDisabled(disabled);
            if (ImGui.Button("Sort inventory now", new Vector2(220, 34))) QueueSort();
            ImGui.EndDisabled();
            if (blocker != null) ImGui.TextWrapped(blocker);
            else if (DateTime.UtcNow < nextSort) ImGui.TextUnformatted("Waiting for the sort to settle…");
            ImGui.TextWrapped(status);
            ImGui.Checkbox("Show native commands", ref showCommands);
            if (showCommands)
                foreach (var command in SortPlan.Build(config.Options)) ImGui.TextUnformatted(command);
        }
        finally { ImGui.End(); }
    }

    public void Dispose()
    {
        disposed = true;
        pending = null;
        framework.Update -= Update;
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenMainUi -= Open;
        pi.UiBuilder.OpenConfigUi -= Open;
        commands.RemoveHandler("/tidyinv");
    }
}
