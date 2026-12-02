using RimWorld;
using Verse;
using Verse.AI;

namespace RukayaRace.Buildings
{
    public sealed class JobDriver_RukayaListenToRadiogram : JobDriver_WatchBuilding
    {
        protected override void WatchTickAction(int delta)
        {
            if (!RadiogramUtility.CanHear(pawn)
                || !RadiogramUtility.IsInListeningArea(TargetA.Thing, pawn.Position, pawn.GetRoom()))
            {
                EndJobWith(JobCondition.Incompletable);
                return;
            }

            base.WatchTickAction(delta);
        }
    }
}
