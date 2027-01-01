using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace InventoryTidy;

public sealed partial class Plugin
{
    private sealed record MoveCandidate(InventoryType Source, ushort Slot, uint BaseId, uint RawId);
    private sealed record CleanupPreview(int Eligible, int Protected, int Skipped, int Free, string? Blocker)
    {
        public static CleanupPreview Unavailable(string reason) => new(0, 0, 0, 0, reason);
    }
    private sealed record CleanupPlan(ulong Character, List<MoveCandidate> Candidates, CleanupPreview Preview);
    private sealed record PendingMove(MoveCandidate Source, InventoryType Destination, ushort DestinationSlot, DateTime Deadline, int NativeResult);
    private sealed class CleanupRun(CleanupPlan plan)
    {
        public readonly CleanupPlan Plan = plan;
        public int Index, Moved;
        public DateTime NextMove = DateTime.MinValue;
        public PendingMove? InFlight;
        public bool Cancelled;
    }
    private CleanupPreview cleanupPreview = CleanupPreview.Unavailable("Waiting for inventory and saved gear sets.");
    private CleanupRun? cleanupRun;
    private int cleanupRequested, cleanupCancelRequested;
    private DateTime nextCleanupPreview = DateTime.MinValue;
    private string cleanupStatus = "Move unused gear into your four main bags.";
    private bool CleanupBusy => cleanupRun != null || Volatile.Read(ref cleanupRequested) != 0;

    private string? CleanupBlocker()
    {
        var blocker = GetPlayerBlocker();
        if (blocker != null) return blocker;
        if (!playerState.IsLoaded || playerState.ContentId == 0) return "Waiting for character data.";
        if (Visible("SelectYesno") || Visible("InputNumeric") || Visible("ContextMenu")) return "Close the current item dialog first.";
        return null;
    }

    private static unsafe InventoryContainer* LoadedContainer(InventoryManager* inventory, InventoryType type)
    {
        if (inventory == null) return null;
        var container = inventory->GetInventoryContainer(type);
        return container != null && container->IsLoaded && container->Size > 0 && container->Size <= 100 ? container : null;
    }

    // Scan all saved gearsets, not just the current job, and protect every copy of a referenced ID.
    // Also protect items currently equipped, even if the current gear was never saved.
    private unsafe bool TryReadProtected(InventoryManager* inventory, ulong characterId, out HashSet<uint> protectedIds,
        out RaptureGearsetModule* gearsets, out string reason)
    {
        protectedIds = new HashSet<uint>();
        gearsets = RaptureGearsetModule.Instance();
        reason = "Waiting for saved gear-set data.";
        if (gearsets == null || characterId == 0 || gearsets->CharacterContentId != characterId) return false;
        int existing = 0;
        var entries = gearsets->Entries;
        if (entries.Length != 100) return false;
        for (int i = 0; i < entries.Length; i++)
        {
            ref var entry = ref entries[i];
            if ((entry.Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0) continue;
            existing++;
            foreach (var item in entry.Items)
            {
                if (item.ItemId == 0) continue;
                var baseId = CleanupRules.BaseFromSavedId(item.ItemId);
                if (baseId == 0) return false; // Unexpected encoding: fail closed.
                protectedIds.Add(baseId);
            }
        }
        if (existing == 0 || protectedIds.Count == 0)
        { reason = "No readable saved gear sets. Save at least one gear set before cleaning up."; return false; }
        var equipped = LoadedContainer(inventory, InventoryType.EquippedItems);
        if (equipped == null) { reason = "Waiting for equipped gear to load."; return false; }
        for (int i = 0; i < equipped->Size; i++)
        {
            var item = equipped->GetInventorySlot(i);
            if (item == null) return false;
            if (item->ItemId == 0) continue;
            uint baseId = item->GetBaseItemId();
            if (baseId == 0) return false;
            protectedIds.Add(baseId);
        }
        reason = "";
        return true;
    }

    private unsafe bool TryFindEmptyBag(InventoryManager* inventory, out InventoryType type, out ushort slot, out int free)
    {
        type = default; slot = 0; free = 0;
        foreach (var bag in PlayerBags)
        {
            var container = LoadedContainer(inventory, bag);
            if (container == null) return false;
            for (int i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item == null) return false;
                if (!CleanupRules.IsEmptyDestination(item->ItemId, item->IsSymbolic)) continue;
                if (free == 0) { type = bag; slot = (ushort)i; }
                free++;
            }
        }
        return true;
    }

    private unsafe CleanupPlan? BuildCleanupPlan(out CleanupPreview preview)
    {
        var blocker = CleanupBlocker();
        if (blocker != null) { preview = CleanupPreview.Unavailable(blocker); return null; }
        var character = playerState.ContentId;
        var inventory = InventoryManager.Instance();
        if (!TryReadProtected(inventory, character, out var protectedIds, out var gearsets, out var reason))
        { preview = CleanupPreview.Unavailable(reason); return null; }
        if (!TryFindEmptyBag(inventory, out _, out _, out var free))
        { preview = CleanupPreview.Unavailable("Waiting for your main inventory pages to load."); return null; }
        var candidates = new List<MoveCandidate>();
        int kept = 0, skipped = 0;
        foreach (var bag in ArmouryBags)
        {
            var container = LoadedContainer(inventory, bag);
            if (container == null) { preview = CleanupPreview.Unavailable("Waiting for all Armoury Chest sections to load."); return null; }
            for (int i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item == null) { preview = CleanupPreview.Unavailable("Waiting for Armoury Chest slots to load."); return null; }
                if (item->ItemId == 0) continue;
                if (bag == InventoryType.ArmorySoulCrystal || item->IsSymbolic || item->Quantity != 1) { skipped++; continue; }
                var baseId = item->GetBaseItemId();
                if (baseId == 0) { skipped++; continue; }
                // The native predicate is the same one used for gearset item-icon marks.
                bool registered = protectedIds.Contains(baseId) || gearsets->IsItemRegisteredToGearset(item);
                if (!CleanupRules.CanMove(baseId, item->Quantity, item->IsSymbolic, false, registered, protectedIds))
                { kept++; continue; }
                candidates.Add(new MoveCandidate(bag, (ushort)i, baseId, item->GetItemId()));
            }
        }
        preview = new CleanupPreview(candidates.Count, kept, skipped, free, null);
        return new CleanupPlan(character, candidates, preview);
    }

    private void FinishCleanup(string reason, bool error = false)
    {
        var run = cleanupRun;
        cleanupRun = null;
        cleanupStatus = run == null ? reason : $"Moved {run.Moved} of {run.Plan.Candidates.Count} eligible items. {reason}";
        nextCleanupPreview = DateTime.MinValue;
        nextRefresh = DateTime.MinValue;
        nextSort = DateTime.UtcNow.AddSeconds(1);
        if (error) chat.PrintError("[Inventory Tidy] " + cleanupStatus);
        else chat.Print("[Inventory Tidy] " + cleanupStatus);
    }

    private bool UpdateArmouryCleanup(DateTime now)
    {
        try
        {
            if (Interlocked.Exchange(ref cleanupRequested, 0) != 0)
            {
                if (pending != null || now < nextSort) { cleanupStatus = "Wait for the current sort to finish."; return false; }
                var plan = BuildCleanupPlan(out var preview);
                cleanupPreview = preview;
                if (plan == null) { FinishCleanup(preview.Blocker ?? "Gear-set data unavailable.", true); return false; }
                if (plan.Candidates.Count == 0) { FinishCleanup("No unused transferable gear found."); return false; }
                if (preview.Free == 0) { FinishCleanup("Main inventory is full.", true); return false; }
                cleanupRun = new CleanupRun(plan);
                cleanupStatus = $"Moving up to {Math.Min(plan.Candidates.Count, preview.Free)} items to your main inventory...";
            }

            if (cleanupRun is { } run)
            {
                if (Interlocked.Exchange(ref cleanupCancelRequested, 0) != 0) run.Cancelled = true;
                StepCleanup(run, now);
                return true;
            }
            Interlocked.Exchange(ref cleanupCancelRequested, 0);
            if (open && now >= nextCleanupPreview)
            {
                nextCleanupPreview = now.AddSeconds(2);
                BuildCleanupPlan(out var preview);
                cleanupPreview = preview;
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "Inventory Tidy: Armoury cleanup failed.");
            if (cleanupRun != null) FinishCleanup("Cleanup stopped after an unexpected error. Check your inventory.", true);
            else { cleanupPreview = CleanupPreview.Unavailable("Gear-set or inventory scan failed."); nextCleanupPreview = now.AddSeconds(4); }
        }
        return false;
    }

    private unsafe void StepCleanup(CleanupRun run, DateTime now)
    {
        // Never continue an old request on a different character or during an unsafe state.
        var blocker = CleanupBlocker();
        if (blocker != null || !CleanupRules.IsSameCharacter(run.Plan.Character, playerState.ContentId))
        { FinishCleanup((blocker ?? "Character changed.") + (run.InFlight != null ? " A transfer was pending; check your inventory." : " Cleanup stopped."), true); return; }
        var inventory = InventoryManager.Instance();
        if (inventory == null) { FinishCleanup("Inventory is unavailable.", true); return; }
        if (run.InFlight is { } move)
        {
            var sourceContainer = LoadedContainer(inventory, move.Source.Source);
            var destinationContainer = LoadedContainer(inventory, move.Destination);
            if (sourceContainer == null || destinationContainer == null || move.Source.Slot >= sourceContainer->Size || move.DestinationSlot >= destinationContainer->Size)
            { FinishCleanup("Could not verify the pending transfer. Check your inventory.", true); return; }
            var source = sourceContainer->GetInventorySlot(move.Source.Slot);
            var destination = destinationContainer->GetInventorySlot(move.DestinationSlot);
            if (source != null && destination != null && CleanupRules.TransferConfirmed(move.Source.RawId, source->ItemId, destination->GetItemId(), destination->Quantity))
            {
                run.Moved++; run.Index++; run.InFlight = null;
                run.NextMove = now.AddMilliseconds(350);
                cleanupStatus = $"Moved {run.Moved} of {run.Plan.Candidates.Count} eligible items.";
            }
            else if (now >= move.Deadline)
            { FinishCleanup($"The game did not confirm an item move (result {move.NativeResult}); stopped without retrying. Check your inventory.", true); return; }
            else return;
        }
        if (run.Cancelled) { FinishCleanup("Cancelled; items already moved remain in your inventory."); return; }
        if (run.Index >= run.Plan.Candidates.Count) { FinishCleanup("Cleanup complete."); return; }
        if (now < run.NextMove) return;

        // Re-read saved gear sets and the current physical slots for every move.
        if (!TryReadProtected(inventory, run.Plan.Character, out var protectedIds, out var gearsets, out var reason))
        { FinishCleanup(reason, true); return; }
        if (!TryFindEmptyBag(inventory, out var bag, out var bagSlot, out int free))
        { FinishCleanup("Could not read all main inventory pages.", true); return; }
        if (free == 0) { FinishCleanup("Main inventory is full. Free up space and run again."); return; }
        var candidate = run.Plan.Candidates[run.Index];
        var chest = LoadedContainer(inventory, candidate.Source);
        var target = LoadedContainer(inventory, bag);
        if (chest == null || target == null || candidate.Slot >= chest->Size || bagSlot >= target->Size)
        { FinishCleanup("An inventory container changed. Run cleanup again.", true); return; }
        var item = chest->GetInventorySlot(candidate.Slot);
        var dest = target->GetInventorySlot(bagSlot);
        if (item == null || dest == null || item->GetBaseItemId() != candidate.BaseId || item->GetItemId() != candidate.RawId ||
            !CleanupRules.IsEmptyDestination(dest->ItemId, dest->IsSymbolic))
        { FinishCleanup("An inventory slot changed. Run cleanup again.", true); return; }
        bool registered = protectedIds.Contains(candidate.BaseId) || gearsets->IsItemRegisteredToGearset(item);
        if (!CleanupRules.CanMove(candidate.BaseId, item->Quantity, item->IsSymbolic, candidate.Source == InventoryType.ArmorySoulCrystal, registered, protectedIds))
        { FinishCleanup("Gear-set membership or equipment changed. Run cleanup again.", true); return; }

        // Native move into an empty main-bag slot only; never overwrite, swap, discard or sell.
        int result = inventory->MoveItemSlot(candidate.Source, candidate.Slot, bag, bagSlot, false);
        run.InFlight = new PendingMove(candidate, bag, bagSlot, now.AddSeconds(4), result);
    }

    private void DrawArmouryCleanup()
    {
        ImGui.Separator();
        ImGui.TextUnformatted("Gear-set cleanup");
        ImGui.TextWrapped("Moves unused gear into your main inventory, keeping all saved gear-set items, matching duplicates, equipped gear and soul crystals protected. Nothing is sold or discarded.");
        var preview = cleanupPreview;
        if (preview.Blocker == null && !CleanupBusy)
        {
            ImGui.TextUnformatted($"{preview.Eligible} movable | {preview.Protected} gear-set/equipped matches | {preview.Skipped} special items skipped");
            ImGui.TextUnformatted($"{preview.Free} empty main inventory slots");
            if (preview.Eligible > preview.Free) ImGui.TextWrapped("Only items that fit will be moved. The rest stay in the chest.");
        }
        else if (preview.Blocker != null && !CleanupBusy) ImGui.TextWrapped(preview.Blocker);
        ImGui.BeginDisabled(CleanupBusy || pending != null || DateTime.UtcNow < nextSort || preview.Blocker != null || preview.Eligible == 0 || preview.Free == 0);
        if (ImGui.Button("Move all gear not on a gear set", new Vector2(310, 34))) Interlocked.Exchange(ref cleanupRequested, 1);
        ImGui.EndDisabled();
        if (CleanupBusy)
        {
            ImGui.SameLine();
            if (ImGui.Button("Cancel", new Vector2(80, 34))) Interlocked.Exchange(ref cleanupCancelRequested, 1);
            if (cleanupRun is { } run)
                ImGui.ProgressBar(run.Plan.Candidates.Count > 0 ? (float)run.Moved / run.Plan.Candidates.Count : 0, new Vector2(-1, 0), "");
        }
        ImGui.TextWrapped(cleanupStatus);
    }
}
