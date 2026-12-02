using System;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RukayaRace.Buildings
{
    public static class ThereminPowerPatches
    {
        private const string ThereminDefName = "Rukaya_Theremin";

        [HarmonyPatch(typeof(JoyGiver_InteractBuildingInteractionCell), "TryGivePlayJob")]
        internal static class TryGivePlayJobPatch
        {
            private static bool Prefix(Pawn pawn, Thing t, ref Job __result)
            {
                if (t?.def?.defName != ThereminDefName || IsPowered(t))
                    return true;

                __result = null;
                return false;
            }
        }

        [HarmonyPatch(typeof(JobDriver_PlayMusicalInstrument), "ModifyPlayToil")]
        internal static class ModifyPlayToilPatch
        {
            private static void Postfix(Toil toil)
            {
                toil.FailOn(() =>
                {
                    Thing instrument = toil.actor?.CurJob?.GetTarget(TargetIndex.A).Thing;
                    return instrument?.def?.defName == ThereminDefName && !IsPowered(instrument);
                });
            }
        }

        [HarmonyPatch(typeof(Building_MusicalInstrument), "Tick")]
        internal static class MusicalInstrumentTickPatch
        {
            private static void Postfix(Building_MusicalInstrument __instance)
            {
                if (__instance.def.defName == ThereminDefName && !IsPowered(__instance))
                    __instance.StopPlaying();
            }
        }

        private static bool IsPowered(Thing thing) =>
            thing?.TryGetComp<CompPowerTrader>()?.PowerOn == true;
    }
}
