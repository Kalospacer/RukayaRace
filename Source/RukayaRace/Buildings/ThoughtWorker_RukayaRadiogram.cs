using RimWorld;
using Verse;

namespace RukayaRace.Buildings
{
    public sealed class ThoughtWorker_RukayaRadiogram : ThoughtWorker
    {
        protected override ThoughtState CurrentStateInternal(Pawn pawn)
        {
            if (!pawn.Spawned || !pawn.Awake() || !RadiogramUtility.CanHear(pawn))
                return ThoughtState.Inactive;

            Room room = pawn.GetRoom();
            if (room == null) return ThoughtState.Inactive;

            foreach (Thing radiogram in pawn.Map.listerThings.ThingsOfDef(ThingDef.Named("Rukaya_Radiogram")))
            {
                if (RadiogramUtility.IsInListeningArea(radiogram, pawn.Position, room))
                    return ThoughtState.ActiveDefault;
            }

            return ThoughtState.Inactive;
        }
    }
}
