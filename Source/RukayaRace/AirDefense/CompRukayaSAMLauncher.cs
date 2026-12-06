using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RukayaRace.AirDefense
{
    public enum RukayaSAMMode
    {
        AntiAir = 0,
        AntiSurface = 1
    }

    [StaticConstructorOnStartup]
    internal static class RukayaSAMModeIcons
    {
        public static readonly Texture2D AntiAir = ContentFinder<Texture2D>.Get("Rukaya/UI/Rukaya_SAM_AntiAir");
        public static readonly Texture2D AntiSurface = ContentFinder<Texture2D>.Get("Rukaya/UI/Rukaya_SAM_AntiSurface");
    }

    public class CompRukayaSAMLauncher : ThingComp
    {
        private const int ModeGizmoGroupKey = 847291503;

        private CompRefuelable cachedRefuelable;
        private RukayaSAMMode mode = RukayaSAMMode.AntiAir;

        private CompRefuelable Refuelable => cachedRefuelable ??= parent.GetComp<CompRefuelable>();

        public CompProperties_RukayaSAMLauncher Props => (CompProperties_RukayaSAMLauncher)props;

        public RukayaSAMMode Mode
        {
            get => mode;
            set => mode = value;
        }

        public override void PostSpawnSetup(bool respawningAfterLoad)
        {
            base.PostSpawnSetup(respawningAfterLoad);
            cachedRefuelable = parent.GetComp<CompRefuelable>();
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref mode, "rukayaSAMMode", RukayaSAMMode.AntiAir);
        }

        public bool Ready
        {
            get
            {
                if (!parent.Spawned || parent.Faction != Faction.OfPlayer || parent.Position.Roofed(parent.Map)
                    || Props.missileDef?.thingClass != typeof(Thing_RukayaSAMMissile))
                    return false;
                CompRefuelable fuel = Refuelable;
                return fuel != null && fuel.Fuel >= Props.fuelPerMissile;
            }
        }

        public bool IsReadyFor(RukayaSAMMode requiredMode)
        {
            return mode == requiredMode && Ready;
        }

        public static CompRukayaSAMLauncher FindReady(Map map)
        {
            return FindReady(map, RukayaSAMMode.AntiAir);
        }

        public static CompRukayaSAMLauncher FindReady(Map map, RukayaSAMMode requiredMode)
        {
            if (map == null)
                return null;
            List<ThingDef> defs = RukayaAirDefenseDefCache.SAMLauncherDefs;
            for (int d = 0; d < defs.Count; d++)
            {
                List<Thing> things = map.listerThings.ThingsOfDef(defs[d]);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i] is ThingWithComps building)
                    {
                        CompRukayaSAMLauncher launcher = building.GetComp<CompRukayaSAMLauncher>();
                        if (launcher?.IsReadyFor(requiredMode) == true)
                            return launcher;
                    }
                }
            }
            return null;
        }

        public static List<CompRukayaSAMLauncher> FindAllReady(Map map, RukayaSAMMode requiredMode)
        {
            List<CompRukayaSAMLauncher> results = new List<CompRukayaSAMLauncher>();
            if (map == null)
                return results;
            List<ThingDef> defs = RukayaAirDefenseDefCache.SAMLauncherDefs;
            for (int d = 0; d < defs.Count; d++)
            {
                List<Thing> things = map.listerThings.ThingsOfDef(defs[d]);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i] is ThingWithComps building)
                    {
                        CompRukayaSAMLauncher launcher = building.GetComp<CompRukayaSAMLauncher>();
                        if (launcher?.IsReadyFor(requiredMode) == true)
                            results.Add(launcher);
                    }
                }
            }
            return results;
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo gizmo in base.CompGetGizmosExtra())
                yield return gizmo;

            if (parent.Faction != Faction.OfPlayer)
                yield break;

            bool isAntiAir = mode == RukayaSAMMode.AntiAir;
            yield return new Command_Action
            {
                defaultLabel = (isAntiAir ? "Rukaya_SAMMode_AntiAir_Label" : "Rukaya_SAMMode_AntiSurface_Label").Translate(),
                defaultDesc = (isAntiAir ? "Rukaya_SAMMode_AntiAir_Desc" : "Rukaya_SAMMode_AntiSurface_Desc").Translate(),
                icon = isAntiAir ? RukayaSAMModeIcons.AntiAir : RukayaSAMModeIcons.AntiSurface,
                groupKey = ModeGizmoGroupKey,
                action = () =>
                {
                    mode = isAntiAir ? RukayaSAMMode.AntiSurface : RukayaSAMMode.AntiAir;
                }
            };
        }

        public override string CompInspectStringExtra()
        {
            string modeLabel = (mode == RukayaSAMMode.AntiAir
                ? "Rukaya_SAMMode_AntiAir_Short"
                : "Rukaya_SAMMode_AntiSurface_Short").Translate();
            return "Rukaya_SAMMode_Inspect".Translate(modeLabel);
        }

        public bool TryLaunch()
        {
            return TryLaunch(out _);
        }

        public bool TryLaunch(out Thing_RukayaSAMMissile launchedMissile)
        {
            launchedMissile = null;
            if (!Ready)
                return false;
            Thing spawned = GenSpawn.Spawn(Props.missileDef, parent.Position, parent.Map);
            if (!(spawned is Thing_RukayaSAMMissile missile))
            {
                Log.Error($"[Rukaya] {parent.def.defName}: {Props.missileDef.defName} did not spawn as Thing_RukayaSAMMissile.");
                spawned?.Destroy(DestroyMode.Vanish);
                return false;
            }
            missile.Initialize(MissileOrigin(), LaunchDirection(), FlightAngle());
            launchedMissile = missile;
            CompRefuelable fuel = Refuelable;
            fuel.ConsumeFuel(Props.fuelPerMissile);
            Props.launchSound?.PlayOneShot(new TargetInfo(parent.Position, parent.Map));
            FleckMaker.ThrowLightningGlow(parent.DrawPos, parent.Map, 2f);
            return true;
        }

        public override void PostDraw()
        {
            CompRefuelable fuel = Refuelable;
            if (fuel == null || fuel.Fuel < Props.fuelPerMissile)
                return;
            Props.missileDef.graphicData.Graphic.DrawWorker(MissileOrigin(), Rot4.North,
                Props.missileDef, parent, MountedMissileAngle());
        }

        private Vector3 MissileOrigin()
        {
            return parent.DrawPos + parent.def.graphicData.DrawOffsetForRot(parent.Rotation)
                + MountedMissileOffset() + Altitudes.AltIncVect;
        }

        private Vector3 MountedMissileOffset()
        {
            if (parent.Rotation == Rot4.North || parent.Rotation == Rot4.South)
                return Props.missileOffsetNorth;
            if (parent.Rotation == Rot4.West)
                return Props.missileOffsetWest;
            return Props.missileOffsetEast;
        }

        private float MountedMissileAngle()
        {
            if (parent.Rotation == Rot4.West)
                return Props.missileAngleWest;
            if (parent.Rotation == Rot4.East)
                return Props.missileAngleEast;
            return 0f;
        }

        private float FlightAngle()
        {
            Vector3 direction = LaunchDirection();
            return Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        }

        private Vector3 LaunchDirection()
        {
            if (parent.Rotation == Rot4.West)
                return new Vector3(-0.91f, 0f, 0.42f);
            if (parent.Rotation == Rot4.East)
                return new Vector3(0.91f, 0f, 0.42f);
            return Vector3.forward;
        }
    }
}
