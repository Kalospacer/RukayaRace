using RimWorld;
using Verse;
using Verse.AI;

namespace RukayaRace.Buildings
{
    public sealed class JoyGiver_RukayaListenToRadiogram : JoyGiver_InteractBuilding
    {
        protected override bool CanInteractWith(Pawn pawn, Thing radiogram, bool inBed)
        {
            if (!RadiogramUtility.CanHear(pawn) || !base.CanInteractWith(pawn, radiogram, inBed))
                return false;

            return inBed
                ? pawn.CurrentBed() != null
                    && RadiogramUtility.IsInListeningArea(radiogram, pawn.Position, pawn.GetRoom())
                : TryFindListeningSpot(pawn, radiogram, out _, out _);
        }

        protected override Job TryGivePlayJob(Pawn pawn, Thing radiogram) =>
            TryFindListeningSpot(pawn, radiogram, out IntVec3 cell, out Building chair)
                ? JobMaker.MakeJob(def.jobDef, radiogram, cell, chair)
                : null;

        private bool TryFindListeningSpot(Pawn pawn, Thing radiogram, out IntVec3 result, out Building chair)
        {
            result = IntVec3.Invalid;
            chair = null;
            Room room = RadiogramUtility.BroadcastingRoom(radiogram);
            if (room == null) return false;

            Map map = radiogram.Map;
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(radiogram.Position, RadiogramUtility.RadiogramRadius, useCenter: false))
            {
                if (!cell.InBounds(map) || !cell.Standable(map) || cell.IsForbidden(pawn) || cell.GetRoom(map) != room)
                    continue;

                Building seat = cell.GetEdifice(map);
                if (seat == null || seat.def.building?.isSittable != true || seat.IsForbidden(pawn)) seat = null;
                if (seat != null && !pawn.CanReserve(seat))
                    continue;
                if (seat == null && (result.IsValid || cell.GetFirstBuilding(map) != null))
                    continue;

                Pawn occupant = cell.GetFirstPawn(map);
                if ((occupant != null && occupant != pawn) || cell.VacuumConcernTo(pawn)
                    || !pawn.CanReserveSittableOrSpot(cell) || !map.pawnDestinationReservationManager.CanReserve(cell, pawn)
                    || !pawn.CanReach(cell, PathEndMode.OnCell, Danger.Some))
                    continue;

                if (seat != null && def.desireSit)
                {
                    result = cell;
                    chair = seat;
                    return true;
                }

                if (!result.IsValid)
                {
                    result = cell;
                    chair = seat;
                    if (!def.desireSit) return true;
                }
            }

            return result.IsValid;
        }
    }
}
