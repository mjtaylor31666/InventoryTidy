using System.Collections.Generic;
using System.Linq;

namespace InventoryTidy;

public enum SortTarget { Player, Retainer, Armoury }

public sealed class SortOptions
{
    public bool ReverseCategories { get; set; }
    public bool HigherItemLevelFirst { get; set; }
    public bool HighQualityFirst { get; set; } = true;
    public bool LargerStacksFirst { get; set; } = true;
}

public sealed class ArmouryOptions
{
    public bool CategoryFirst { get; set; } = true;
    public bool ReverseCategories { get; set; }
    public bool HigherItemLevelFirst { get; set; } = true;
    public bool HighQualityFirst { get; set; } = true;
}

public static class SortPlan
{
    // The native sorter takes conditions from least to most significant.
    // No tab condition: items can be grouped across all pages of the chosen storage.
    public static IReadOnlyList<string> Build(SortOptions options, SortTarget target = SortTarget.Player)
    {
        var scope = target switch { SortTarget.Player => "inventory", SortTarget.Retainer => "retainer", _ => throw new System.ArgumentOutOfRangeException(nameof(target)) };
        var commands = new List<string> { $"/itemsort clear {scope}" };
        if (options.LargerStacksFirst) commands.Add($"/itemsort condition {scope} stack des");
        if (options.HighQualityFirst) commands.Add($"/itemsort condition {scope} hq des");
        commands.Add($"/itemsort condition {scope} id asc");
        if (options.HigherItemLevelFirst) commands.Add($"/itemsort condition {scope} ilv des");
        commands.Add($"/itemsort condition {scope} category " + (options.ReverseCategories ? "des" : "asc"));
        commands.Add($"/itemsort execute {scope}");
        return commands;
    }

    // The armoury scope applies the same native criteria to every equipment section.
    // FFXIV has a category condition, but no distinct class/job condition.
    public static IReadOnlyList<string> BuildArmoury(ArmouryOptions options)
    {
        var commands = new List<string> { "/itemsort clear armoury" };
        if (options.HighQualityFirst) commands.Add("/itemsort condition armoury hq des");
        commands.Add("/itemsort condition armoury id asc");
        var category = "/itemsort condition armoury category " + (options.ReverseCategories ? "des" : "asc");
        var level = "/itemsort condition armoury ilv " + (options.HigherItemLevelFirst ? "des" : "asc");
        if (options.CategoryFirst) { commands.Add(level); commands.Add(category); }
        else { commands.Add(category); commands.Add(level); }
        commands.Add("/itemsort execute armoury");
        return commands;
    }
}

public sealed record ArmouryGear(uint ItemId, uint JobCategoryId, string JobCategory, uint ItemLevel, string Name, string Slot);

public static class ArmouryGearOrder
{
    public static IReadOnlyList<ArmouryGear> Sort(IEnumerable<ArmouryGear> items, bool highestFirst)
    {
        var grouped = items.OrderBy(item => item.JobCategory, System.StringComparer.OrdinalIgnoreCase).ThenBy(item => item.JobCategoryId);
        var levels = highestFirst ? grouped.ThenByDescending(item => item.ItemLevel) : grouped.ThenBy(item => item.ItemLevel);
        return levels.ThenBy(item => item.Name, System.StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Slot).ThenBy(item => item.ItemId).ToArray();
    }
}

public sealed record SortRequest(SortTarget Target, ulong RetainerId, IReadOnlyList<string> Commands)
{
    public bool MatchesRetainer(ulong activeId) => Target != SortTarget.Retainer || (RetainerId != 0 && RetainerId == activeId);
}
