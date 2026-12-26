using System.Collections.Generic;

namespace InventoryTidy;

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
    // No tab condition: items can be grouped across all four inventory pages.
    public static IReadOnlyList<string> Build(SortOptions options)
    {
        var commands = new List<string> { "/itemsort clear inventory" };
        if (options.LargerStacksFirst) commands.Add("/itemsort condition inventory stack des");
        if (options.HighQualityFirst) commands.Add("/itemsort condition inventory hq des");
        commands.Add("/itemsort condition inventory id asc");
        if (options.HigherItemLevelFirst) commands.Add("/itemsort condition inventory ilv des");
        commands.Add("/itemsort condition inventory category " + (options.ReverseCategories ? "des" : "asc"));
        commands.Add("/itemsort execute inventory");
        return commands;
    }
}
