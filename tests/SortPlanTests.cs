using System;
using System.Linq;
using InventoryTidy;

static class SortPlanTests
{
    static void Main()
    {
        int cases = 0;
        foreach (bool reverse in new[] { false, true })
        foreach (bool level in new[] { false, true })
        foreach (bool hq in new[] { false, true })
        foreach (bool stack in new[] { false, true })
        {
            var options = new SortOptions { ReverseCategories = reverse, HigherItemLevelFirst = level, HighQualityFirst = hq, LargerStacksFirst = stack };
            var plan = SortPlan.Build(options);
            Check(plan[0] == "/itemsort clear inventory", "clear first");
            Check(plan[^1] == "/itemsort execute inventory", "execute last");
            Check(plan[^2] == "/itemsort condition inventory category " + (reverse ? "des" : "asc"), "category highest priority");
            Check(plan.Contains("/itemsort condition inventory id asc"), "same items grouped");
            Check(plan.Contains("/itemsort condition inventory ilv des") == level, "item level option");
            Check(plan.Contains("/itemsort condition inventory hq des") == hq, "HQ option");
            Check(plan.Contains("/itemsort condition inventory stack des") == stack, "stack option");
            Check(plan.All(p => p.StartsWith("/itemsort ") && p.Contains(" inventory") && !p.Contains(" tab ")), "main inventory only, no per-tab isolation");
            Check(plan.Count == plan.Distinct().Count(), "no duplicate commands");
            cases++;
        }
        Console.WriteLine($"PASS: {cases} sorting option combinations.");
    }
    static void Check(bool result, string message) { if (!result) throw new Exception(message); }
}
