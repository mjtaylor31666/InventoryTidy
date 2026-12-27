using System.Collections.Generic;

namespace InventoryTidy;

public enum SortTarget { Player, Retainer }

public sealed class SortOptions
{
    public bool ReverseCategories { get; set; }
    public bool HigherItemLevelFirst { get; set; }
    public bool HighQualityFirst { get; set; } = true;
    public bool LargerStacksFirst { get; set; } = true;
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
}

public sealed record SortRequest(SortTarget Target, ulong RetainerId, IReadOnlyList<string> Commands)
{
    public bool MatchesRetainer(ulong activeId) => Target != SortTarget.Retainer || (RetainerId != 0 && RetainerId == activeId);
}
