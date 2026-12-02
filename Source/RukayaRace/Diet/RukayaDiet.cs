using System.Collections.Generic;
using RimWorld;
using Verse;

namespace RukayaRace.Diet
{
    public static class RukayaDietUtility
    {
        public const float MeatNutritionFactor = 0.6f;
        public const int GraceTicks = 3 * GenDate.TicksPerDay;
        public const int SevereTicks = 6 * GenDate.TicksPerDay;

        private static ThingDef cachedRukayaDef;
        private static bool rukayaDefResolved;
        private static ThingDef cachedFigDef;
        private static bool figDefResolved;
        private static ThingDef cachedBerriesDef;
        private static bool berriesDefResolved;

        public static bool IsRukaya(Pawn pawn)
        {
            if (pawn == null) return false;
            if (!rukayaDefResolved)
            {
                rukayaDefResolved = true;
                cachedRukayaDef = DefDatabase<ThingDef>.GetNamedSilentFail("Alien_Rukaya");
            }
            return cachedRukayaDef != null && pawn.def == cachedRukayaDef;
        }

        private static ThingDef FigDef
        {
            get
            {
                if (!figDefResolved)
                {
                    figDefResolved = true;
                    cachedFigDef = DefDatabase<ThingDef>.GetNamedSilentFail("Rukaya_Fig");
                }
                return cachedFigDef;
            }
        }

        private static ThingDef BerriesDef
        {
            get
            {
                if (!berriesDefResolved)
                {
                    berriesDefResolved = true;
                    cachedBerriesDef = DefDatabase<ThingDef>.GetNamedSilentFail("RawBerries");
                }
                return cachedBerriesDef;
            }
        }

        public static bool ContainsFoodDef(Thing food, ThingDef targetDef)
        {
            if (food == null || targetDef == null)
                return false;
            if (food.def == targetDef)
                return true;
            CompIngredients ingredients = food.TryGetComp<CompIngredients>();
            return ingredients?.ingredients != null && ingredients.ingredients.Contains(targetDef);
        }

        public static bool ContainsFig(Thing food) => ContainsFoodDef(food, FigDef);

        public static bool ContainsBerries(Thing food) => ContainsFoodDef(food, BerriesDef);

        // Any includes milk/eggs. We deliberately have only two dietary categories.
        // GetFoodKind examines CompIngredients, so any meat makes a mixed meal meat food.
        public static bool IsMeat(Thing food) => food != null && FoodUtility.GetFoodKind(food) == FoodKind.Meat;

        public static bool SatisfiesVegetarianNeed(Thing food)
        {
            return food?.def?.IsNutritionGivingIngestible == true
                && !food.def.IsDrug
                && !(ModsConfig.BiotechActive && food.def == ThingDefOf.HemogenPack)
                && !IsMeat(food);
        }

        public static int LackStage(int elapsedTicks)
        {
            if (elapsedTicks >= SevereTicks)
                return 1;
            return elapsedTicks > GraceTicks ? 0 : -1;
        }
    }

    public class CompProperties_RukayaDiet : CompProperties
    {
        public CompProperties_RukayaDiet() => compClass = typeof(CompRukayaDiet);
    }

    public class CompRukayaDiet : ThingComp
    {
        private int lastVegetarianMealTick;

        public int TicksSinceVegetarianMeal => System.Math.Max(0, Find.TickManager.TicksGame - lastVegetarianMealTick);

        public override void Initialize(CompProperties props)
        {
            base.Initialize(props);
            // Start with a grace period, but do not award a meal that was never eaten.
            lastVegetarianMealTick = Find.TickManager?.TicksGame ?? 0;
        }

        public void Notify_VegetarianMeal()
        {
            lastVegetarianMealTick = Find.TickManager.TicksGame;
            Pawn pawn = parent as Pawn;
            pawn?.needs?.mood?.thoughts.memories.TryGainMemory(RukayaDietDefOf.Rukaya_AteVegetarian);
            pawn?.needs?.mood?.thoughts.situational.Notify_SituationalThoughtsDirty();
        }

        public void Notify_FruitBonus(bool ateFig, bool ateBerries)
        {
            Pawn pawn = parent as Pawn;
            var memories = pawn?.needs?.mood?.thoughts?.memories;
            if (memories == null)
                return;

            if (ateFig && RukayaDietDefOf.Rukaya_AteFig != null)
            {
                memories.RemoveMemoriesOfDef(RukayaDietDefOf.Rukaya_AteBerries);
                memories.TryGainMemory(RukayaDietDefOf.Rukaya_AteFig);
            }
            else if (ateBerries && RukayaDietDefOf.Rukaya_AteBerries != null
                && memories.GetFirstMemoryOfDef(RukayaDietDefOf.Rukaya_AteFig) == null)
            {
                memories.TryGainMemory(RukayaDietDefOf.Rukaya_AteBerries);
            }
        }

        // Need-bar debug controls edit the same clock without fabricating an eaten meal.
        public void SetElapsedTicks(int elapsedTicks)
        {
            lastVegetarianMealTick = Find.TickManager.TicksGame - System.Math.Max(0, elapsedTicks);
            (parent as Pawn)?.needs?.mood?.thoughts.situational.Notify_SituationalThoughtsDirty();
        }

        public override IEnumerable<StatDrawEntry> SpecialDisplayStats()
        {
            yield return new StatDrawEntry(StatCategoryDefOf.BasicsPawn,
                "Rukaya_DietInfoLabel".Translate(),
                "Rukaya_DietInfoValue".Translate(),
                "Rukaya_DietInfoDescription".Translate() + "\n\n"
                    + "Rukaya_DietLastVegetarianMeal".Translate(
                        GenDate.ToStringTicksToPeriod(TicksSinceVegetarianMeal)),
                2100);
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref lastVegetarianMealTick, "lastVegetarianMealTick");
        }
    }

    public class ThoughtWorker_RukayaVegetarianLack : ThoughtWorker
    {
        protected override ThoughtState CurrentStateInternal(Pawn p)
        {
            if (!RukayaDietUtility.IsRukaya(p) || p.DevelopmentalStage.Baby())
                return ThoughtState.Inactive;
            CompRukayaDiet comp = p.TryGetComp<CompRukayaDiet>();
            int stage = comp == null ? -1 : RukayaDietUtility.LackStage(comp.TicksSinceVegetarianMeal);
            return stage < 0 ? ThoughtState.Inactive : ThoughtState.ActiveAtStage(stage);
        }
    }

    [DefOf]
    public static class RukayaDietDefOf
    {
        public static ThoughtDef Rukaya_AteVegetarian;
        public static ThoughtDef Rukaya_AteBerries;
        public static ThoughtDef Rukaya_AteFig;

        static RukayaDietDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(RukayaDietDefOf));
    }
}
