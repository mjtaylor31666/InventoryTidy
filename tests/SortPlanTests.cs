using System;
using System.Linq;
using InventoryTidy;

static class SortPlanTests
{
    static void Main()
    {
        int cases = 0;
        foreach (var target in new[] { SortTarget.Player, SortTarget.Retainer })
        foreach (bool reverse in new[] { false, true })
        foreach (bool level in new[] { false, true })
        foreach (bool hq in new[] { false, true })
        foreach (bool stack in new[] { false, true })
        {
            var options = new SortOptions { ReverseCategories = reverse, HigherItemLevelFirst = level, HighQualityFirst = hq, LargerStacksFirst = stack };
            var plan = SortPlan.Build(options, target);
            var scope = target == SortTarget.Player ? "inventory" : "retainer";
            Check(plan[0] == $"/itemsort clear {scope}", "clear first");
            Check(plan[^1] == $"/itemsort execute {scope}", "execute last");
            Check(plan[^2] == $"/itemsort condition {scope} category " + (reverse ? "des" : "asc"), "category highest priority");
            Check(plan.Contains($"/itemsort condition {scope} id asc"), "same items grouped");
            Check(plan.Contains($"/itemsort condition {scope} ilv des") == level, "item level option");
            Check(plan.Contains($"/itemsort condition {scope} hq des") == hq, "HQ option");
            Check(plan.Contains($"/itemsort condition {scope} stack des") == stack, "stack option");
            Check(plan.All(p => p.StartsWith("/itemsort ") && p.Split(' ')[2] == scope && !p.Contains(" tab ")), "selected storage only, no per-tab isolation");
            Check(plan.Count == plan.Distinct().Count(), "no duplicate commands");
            cases++;
        }
        int armouryCases = 0;
        foreach (bool categoryFirst in new[] { false, true })
        foreach (bool reverse in new[] { false, true })
        foreach (bool highLevel in new[] { false, true })
        foreach (bool hq in new[] { false, true })
        {
            var plan = SortPlan.BuildArmoury(new ArmouryOptions { CategoryFirst = categoryFirst, ReverseCategories = reverse, HigherItemLevelFirst = highLevel, HighQualityFirst = hq });
            string category = "/itemsort condition armoury category " + (reverse ? "des" : "asc");
            string level = "/itemsort condition armoury ilv " + (highLevel ? "des" : "asc");
            Check(plan[0] == "/itemsort clear armoury", "armoury clear first");
            Check(plan[^1] == "/itemsort execute armoury", "armoury execute all sections last");
            Check(plan[^2] == (categoryFirst ? category : level) && plan[^3] == (categoryFirst ? level : category), "armoury sort precedence");
            Check(plan.Contains("/itemsort condition armoury hq des") == hq, "armoury quality option");
            Check(plan.All(p => p.Split(' ')[2] == "armoury"), "armoury target isolated");
            armouryCases++;
        }
        var gear = new[] {
            new ArmouryGear(1, 2, "RPR", 700, "Low scythe", "Main hand"),
            new ArmouryGear(2, 1, "PLD", 790, "Sword", "Main hand"),
            new ArmouryGear(3, 2, "RPR", 780, "High scythe", "Main hand"),
            new ArmouryGear(4, 3, "RPR DRG", 780, "Shared armor", "Body")
        };
        Check(ArmouryGearOrder.Sort(gear, true).Select(x => x.ItemId).SequenceEqual(new uint[] {2,3,1,4}), "group exact eligible jobs then highest item level");
        Check(ArmouryGearOrder.Sort(gear, false).Select(x => x.ItemId).SequenceEqual(new uint[] {2,1,3,4}), "group exact eligible jobs then lowest item level");
        var request = new SortRequest(SortTarget.Retainer, 42, SortPlan.Build(new SortOptions(), SortTarget.Retainer));
        Check(request.MatchesRetainer(42), "same retainer allowed");
        Check(!request.MatchesRetainer(43), "different retainer refused");
        Check(!request.MatchesRetainer(0), "closed retainer refused");
        Check(!new SortRequest(SortTarget.Retainer, 0, request.Commands).MatchesRetainer(0), "missing retainer refused");
        Check(new SortRequest(SortTarget.Player, 0, SortPlan.Build(new SortOptions())).MatchesRetainer(0), "player target independent of retainer");
        Check(new SortRequest(SortTarget.Armoury, 0, SortPlan.BuildArmoury(new ArmouryOptions())).MatchesRetainer(0), "armoury independent of retainer");
        Console.WriteLine($"PASS: {cases} player/retainer option combinations, {armouryCases} armoury option combinations, 6 target-identity checks, 2 class/job gear ordering checks.");
    }
    static void Check(bool result, string message) { if (!result) throw new Exception(message); }
}
