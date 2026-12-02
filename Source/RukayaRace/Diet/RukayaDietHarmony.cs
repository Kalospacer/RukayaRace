using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RukayaRace.Diet
{
    [HarmonyPatch(typeof(GeneUtility), nameof(GeneUtility.SatisfyChemicalGenes))]
    public static class RukayaBorrowedDietCarePatch
    {
        public static void Postfix(Pawn pawn)
        {
            // Follow vanilla world-pawn care, but only assume vegetarian meals for
            // colonists entrusted to another faction by an ongoing lending quest.
            if (!ModsConfig.BiotechActive || !RukayaDietUtility.IsRukaya(pawn)
                || pawn.Dead || pawn.Destroyed || pawn.Suspended
                || pawn.DevelopmentalStage.Baby() || pawn.Spawned
                || !pawn.IsWorldPawn() || pawn.IsCaravanMember()
                || PawnUtility.IsTravelingInTransportPodWorldObject(pawn))
                return;

            CompRukayaDiet diet = pawn.TryGetComp<CompRukayaDiet>();
            if (diet != null && pawn.IsBorrowedByAnyFaction())
                // Reset the shared clock and invalidate deprivation thoughts without
                // awarding the positive memory reserved for actual ingestion.
                diet.SetElapsedTicks(0);
        }
    }

    [HarmonyPatch(typeof(Pawn_NeedsTracker), "ShouldHaveNeed")]
    public static class RukayaVegetarianNeedFilterPatch
    {
        public static void Postfix(NeedDef nd, Pawn ___pawn, ref bool __result)
        {
            // Preserve all vanilla life-stage/health/ideology checks. Do not rely on
            // requiredComps, whose vanilla validation only runs with Anomaly enabled.
            if (nd.needClass == typeof(Need_RukayaVegetarian))
                __result &= RukayaDietUtility.IsRukaya(___pawn) && !___pawn.DevelopmentalStage.Baby();
        }
    }

    [HarmonyPatch(typeof(FoodUtility), nameof(FoodUtility.NutritionForEater))]
    public static class RukayaDietNutritionPatch
    {
        public static void Postfix(Pawn eater, Thing food, ref float __result)
        {
            // The base amount calculation also uses this method: AI and actual absorption agree.
            if (RukayaDietUtility.IsRukaya(eater) && RukayaDietUtility.IsMeat(food))
                __result *= RukayaDietUtility.MeatNutritionFactor;
        }
    }

    [HarmonyPatch(typeof(Corpse), "IngestedCalculateAmounts")]
    public static class RukayaDietCorpseNutritionPatch
    {
        // Corpse overrides the base calculation and does not call NutritionForEater.
        public static void Prefix(Pawn ingester, ref float nutritionWanted)
        {
            if (RukayaDietUtility.IsRukaya(ingester))
                nutritionWanted /= RukayaDietUtility.MeatNutritionFactor;
        }

        public static void Postfix(Pawn ingester, ref float nutritionIngested)
        {
            if (RukayaDietUtility.IsRukaya(ingester))
                nutritionIngested *= RukayaDietUtility.MeatNutritionFactor;
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.Ingested))]
    public static class RukayaDietIngestedPatch
    {
        public struct IngestState
        {
            public bool SatisfiesVegetarian;
            public bool AteFig;
            public bool AteBerries;
        }

        public static void Prefix(Thing __instance, Pawn ingester, out IngestState __state)
        {
            // Capture ingredients before Ingested destroys the last item in a stack.
            if (!__instance.Destroyed && __instance.IngestibleNow && RukayaDietUtility.IsRukaya(ingester))
            {
                __state = new IngestState
                {
                    SatisfiesVegetarian = RukayaDietUtility.SatisfiesVegetarianNeed(__instance),
                    AteFig = RukayaDietUtility.ContainsFig(__instance),
                    AteBerries = RukayaDietUtility.ContainsBerries(__instance)
                };
            }
            else
            {
                __state = default;
            }
        }

        public static void Postfix(Pawn ingester, float __result, IngestState __state)
        {
            // Runs for map ingestion, patient feeding and caravan ingestion through Thing.Ingested.
            // An interrupted or failed meal with no nutrition must not grant the memory.
            if (__result <= 0f || ingester.Dead)
                return;

            CompRukayaDiet diet = ingester.TryGetComp<CompRukayaDiet>();
            if (diet == null)
                return;

            if (__state.SatisfiesVegetarian)
                diet.Notify_VegetarianMeal();

            if (__state.AteFig || __state.AteBerries)
                diet.Notify_FruitBonus(__state.AteFig, __state.AteBerries);
        }
    }
}
