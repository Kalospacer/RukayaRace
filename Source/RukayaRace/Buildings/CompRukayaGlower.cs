using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.Sound;

namespace RukayaRace.Buildings
{
    public class CompProperties_RukayaGlower : CompProperties_Glower
    {
        public ColorInt normalGlowColor = new ColorInt(194, 228, 234, 0);
        public ColorInt darklightGlowColor = new ColorInt(78, 226, 229, 0);
        public bool rukayaDarklightToggle;

        public CompProperties_RukayaGlower()
        {
            compClass = typeof(CompRukayaGlower);
            darklightToggle = false;
        }
    }

    public class CompRukayaGlower : CompGlower
    {
        private CompProperties_RukayaGlower RukayaProps => (CompProperties_RukayaGlower)props;

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            if (!HasGlowColorOverride)
            {
                GlowColor = RukayaProps.darklightGlowColor;
            }
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo gizmo in base.CompGetGizmosExtra())
            {
                yield return gizmo;
            }

            if (!ModsConfig.IdeologyActive || !RukayaProps.rukayaDarklightToggle || parent.Faction != Faction.OfPlayer)
            {
                yield break;
            }

            bool darklight = DarklightUtility.IsDarklight(GlowColor.ToColor);
            yield return new Command_Action
            {
                icon = ContentFinder<UnityEngine.Texture2D>.Get(darklight ? "UI/Commands/SetNormalLight" : "UI/Commands/SetDarklight"),
                defaultLabel = (darklight ? "ToggleDarklightOff" : "ToggleDarklightOn").Translate(),
                defaultDesc = (darklight ? "ToggleDarklightOffDesc" : "ToggleDarklightOnDesc").Translate(),
                action = () => SetDarklightForSelected(!darklight)
            };
        }

        private void SetDarklightForSelected(bool useDarklight)
        {
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
            ColorInt color = useDarklight ? RukayaProps.darklightGlowColor : RukayaProps.normalGlowColor;
            GlowColor = color;

            foreach (object selected in Find.Selector.SelectedObjectsListForReading)
            {
                if (selected is ThingWithComps thingWithComps && thingWithComps != parent)
                {
                    CompRukayaGlower other = thingWithComps.GetComp<CompRukayaGlower>();
                    if (other != null && other.RukayaProps.rukayaDarklightToggle)
                    {
                        other.GlowColor = color;
                    }
                }
            }
        }
    }
}
