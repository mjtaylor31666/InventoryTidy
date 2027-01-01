using System.Collections.Generic;

namespace InventoryTidy;

public static class CleanupRules
{
    // Gearset IDs may include HQ or collectable encodings. Protect the base ID,
    // including other copies of the same gear, even if an instance differs in melds.
    public static uint BaseFromSavedId(uint savedId) => savedId % 500_000u;

    public static bool CanMove(uint baseId, int quantity, bool symbolic, bool soulCrystal, bool nativeRegistered, IReadOnlySet<uint> protectedIds)
        => baseId != 0 && quantity == 1 && !symbolic && !soulCrystal && !nativeRegistered && !protectedIds.Contains(baseId);

    public static bool IsEmptyDestination(uint itemId, bool symbolic) => itemId == 0 && !symbolic;

    public static bool IsSameCharacter(ulong original, ulong current) => original != 0 && original == current;

    public static bool TransferConfirmed(uint expectedId, uint sourceId, uint destinationId, int destinationQuantity)
        => expectedId != 0 && sourceId == 0 && destinationId == expectedId && destinationQuantity == 1;
}
