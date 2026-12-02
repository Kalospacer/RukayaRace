using RimWorld;
using Verse;

namespace RukayaRace.Buildings
{
    internal static class RadiogramUtility
    {
        internal const float RadiogramRadius = 6f;

        internal static bool CanHear(Pawn pawn) =>
            pawn.health?.capacities?.CapableOf(PawnCapacityDefOf.Hearing) == true;

        internal static Room BroadcastingRoom(Thing radiogram) =>
            radiogram?.Spawned == true && radiogram.TryGetComp<CompPowerTrader>()?.PowerOn == true
                ? radiogram.GetRoom()
                : null;

        internal static bool IsInListeningArea(Thing radiogram, IntVec3 cell, Room room) =>
            room != null && room == BroadcastingRoom(radiogram)
            && cell.InHorDistOf(radiogram.Position, RadiogramRadius);
    }
}
