using HarmonyLib;
using RimWorld;
using Verse;

namespace RukayaRace.Genetics
{
    public class ThoughtWorker_RukayaWeatherSensitive : ThoughtWorker
    {
        protected override ThoughtState CurrentStateInternal(Pawn pawn)
        {
            if (pawn?.Map == null || !pawn.Spawned || pawn.Position.Roofed(pawn.Map))
                return ThoughtState.Inactive;

            WeatherDef weather = pawn.Map.weatherManager.curWeather;
            if (weather == null || !weather.isBad)
                return ThoughtState.Inactive;

            int stage = weather.favorability switch
            {
                Favorability.VeryBad => 2,
                Favorability.Bad => 1,
                _ => 0
            };
            return ThoughtState.ActiveAtStage(stage);
        }
    }

    [HarmonyPatch(typeof(StatWorker), nameof(StatWorker.GetValue), new[] { typeof(StatRequest), typeof(bool) })]
    internal static class Patch_RukayaHangingRestRate
    {
        private static readonly AccessTools.FieldRef<StatWorker, StatDef> StatField =
            AccessTools.FieldRefAccess<StatWorker, StatDef>("stat");

        private static void Postfix(StatWorker __instance, StatRequest req, ref float __result)
        {
            if (StatField(__instance) != StatDefOf.RestRateMultiplier
                || req.Thing is not Pawn pawn
                || !RukayaGenetics.IsRukaya(pawn)
                || !pawn.InBed()
                || !RukayaRace.Buildings.RukayaHangingSleep.IsHangingBed(pawn.CurrentBed()?.def))
                return;

            // The race base is 0.8. Scaling the finalized stat preserves other
            // factors while making the unmodified hanging-rest value exactly 1.0.
            __result *= 1.25f;
        }
    }
}
