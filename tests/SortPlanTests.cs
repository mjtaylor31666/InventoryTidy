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
        var request = new SortRequest(SortTarget.Retainer, 42, SortPlan.Build(new SortOptions(), SortTarget.Retainer));
        Check(request.MatchesRetainer(42), "same retainer allowed");
        Check(!request.MatchesRetainer(43), "different retainer refused");
        Check(!request.MatchesRetainer(0), "closed retainer refused");
        Check(!new SortRequest(SortTarget.Retainer, 0, request.Commands).MatchesRetainer(0), "missing retainer refused");
        Check(new SortRequest(SortTarget.Player, 0, SortPlan.Build(new SortOptions())).MatchesRetainer(0), "player target independent of retainer");
        Console.WriteLine($"PASS: {cases} sorting option combinations and 5 target-identity checks.");
    }
    static void Check(bool result, string message) { if (!result) throw new Exception(message); }
}
