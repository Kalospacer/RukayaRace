using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RukayaRace.AirDefense
{
    // Delay the whole raid worker, so neither pods, letters nor lords are created early.
    // Storyteller accounting remains on the original execution; replay calls only its worker.
    public sealed class MapComponent_RukayaSAMRaids : MapComponent
    {
        public const int PostExitDelayTicks = 180;
        private List<PendingSAMRaid> pendingRaids = new List<PendingSAMRaid>();
        [ThreadStatic] private static PendingSAMRaid replayingPending;

        public MapComponent_RukayaSAMRaids(Map map) : base(map) { }

        internal static bool IsReplaying(IncidentParms parms)
        {
            return replayingPending != null && ReferenceEquals(replayingPending.parms, parms);
        }

        internal static bool TryGetReplaying(IncidentParms parms, out PendingSAMRaid pending)
        {
            if (replayingPending != null && ReferenceEquals(replayingPending.parms, parms))
            {
                pending = replayingPending;
                return true;
            }
            pending = null;
            return false;
        }

        internal void Enqueue(IncidentWorker_Raid worker, IncidentParms parms, int maxRemainingFlightTicks,
            RukayaSAMMode interceptMode, int missileCount)
        {
            int arrivalTick = Find.TickManager.TicksGame + maxRemainingFlightTicks + PostExitDelayTicks;
            pendingRaids.Add(new PendingSAMRaid
            {
                incident = worker.def,
                parms = parms.ShallowCopy(),
                arrivalTick = arrivalTick,
                interceptMode = interceptMode,
                missileCount = missileCount
            });
            if (Prefs.DevMode)
                Log.Message($"[Rukaya SAM] Intercepted raid queued: mode={parms.raidArrivalMode.defName}, samMode={interceptMode}, missiles={missileCount}, arrivalTick={arrivalTick}, postExitDelay={PostExitDelayTicks}.");
        }

        public override void MapComponentTick()
        {
            int now = Find.TickManager.TicksGame;
            for (int i = 0; i < pendingRaids.Count;)
            {
                PendingSAMRaid pending = pendingRaids[i];
                if (now < pending.arrivalTick)
                {
                    i++;
                    continue;
                }
                // Remove before execution: partial arrivals must never be replayed twice.
                pendingRaids.RemoveAt(i);
                if (!(pending.incident?.Worker is IncidentWorker_Raid worker) || pending.parms?.target != map)
                {
                    Log.Error("[Rukaya SAM] Delayed raid lost its worker or target map.");
                    continue;
                }
                PendingSAMRaid previous = replayingPending;
                replayingPending = pending;
                try
                {
                    bool arrived = (bool)AccessTools.Method(worker.GetType(), "TryExecuteWorker")
                        .Invoke(worker, new object[] { pending.parms });
                    if (!arrived)
                        Log.Warning("[Rukaya SAM] Delayed raid could not arrive.");
                }
                catch (Exception ex)
                {
                    Log.Error("[Rukaya SAM] Delayed raid execution failed.\n" + ex);
                }
                finally { replayingPending = previous; }
            }
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref pendingRaids, "rukayaSAMRaids", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && pendingRaids == null)
                pendingRaids = new List<PendingSAMRaid>();
        }
    }

    public sealed class PendingSAMRaid : IExposable
    {
        public IncidentDef incident;
        public IncidentParms parms;
        public int arrivalTick;
        public RukayaSAMMode interceptMode = RukayaSAMMode.AntiAir;
        public int missileCount = 1;

        public void ExposeData()
        {
            Scribe_Defs.Look(ref incident, "incident");
            Scribe_Deep.Look(ref parms, "parms");
            Scribe_Values.Look(ref arrivalTick, "arrivalTick");
            Scribe_Values.Look(ref interceptMode, "interceptMode", RukayaSAMMode.AntiAir);
            Scribe_Values.Look(ref missileCount, "missileCount", 1);
        }
    }

    // Intercept the enemy override, including its raid statistics and speed signal.
    // Deferring only the base worker would execute that wrapper twice.
    [HarmonyPatch(typeof(IncidentWorker_RaidEnemy), "TryExecuteWorker")]
    public static class Patch_IncidentWorker_Raid_TryExecuteWorker_RukayaSAMDelay
    {
        [HarmonyPrefix]
        public static bool Prefix(IncidentWorker_Raid __instance, IncidentParms parms, ref bool __result)
        {
            if (!(__instance is IncidentWorker_RaidEnemy) || !(parms?.target is Map map)
                || __instance.def == null || MapComponent_RukayaSAMRaids.IsReplaying(parms))
                return true;

            if (CompRukayaSAMLauncher.FindReady(map, RukayaSAMMode.AntiAir) == null
                && CompRukayaSAMLauncher.FindReady(map, RukayaSAMMode.AntiSurface) == null)
                return true;

            // These are vanilla's idempotent planning steps; use the original parms so
            // storyteller strategy hooks keep their current execution scope.
            AccessTools.Method(__instance.GetType(), "ResolveRaidPoints").Invoke(__instance, new object[] { parms });
            if (!(bool)AccessTools.Method(__instance.GetType(), "TryResolveRaidFaction")
                .Invoke(__instance, new object[] { parms }))
                return true;
            PawnGroupKindDef groupKind = parms.pawnGroupKind ?? PawnGroupKindDefOf.Combat;
            __instance.ResolveRaidStrategy(parms, groupKind);
            if (parms.raidArrivalMode == null && !__instance.TryResolveRaidArriveMode(parms))
                return true;
            if (parms.faction == null || !parms.faction.HostileTo(Faction.OfPlayer)
                || !RukayaSAMSalvoUtility.TryGetInterceptMode(parms.raidArrivalMode, out RukayaSAMMode mode))
                return true;

            List<CompRukayaSAMLauncher> launchers = CompRukayaSAMLauncher.FindAllReady(map, mode);
            if (launchers.Count == 0)
                return true;

            float estimatedPoints = IncidentWorker_Raid.AdjustedRaidPoints(
                parms.points, parms.raidArrivalMode, parms.raidStrategy,
                parms.faction, groupKind, map, parms.raidAgeRestriction);
            RukayaSAMSalvoUtility.SimulateSalvo(estimatedPoints, mode, launchers.Count, out int missilesNeeded);
            if (missilesNeeded <= 0)
                return true;

            MapComponent_RukayaSAMRaids queue = map.GetComponent<MapComponent_RukayaSAMRaids>();
            if (queue == null)
                return true;

            int launchedCount = 0;
            int maxRemainingFlightTicks = 0;
            TargetInfo firstTarget = TargetInfo.Invalid;
            for (int i = 0; i < missilesNeeded; i++)
            {
                CompRukayaSAMLauncher launcher = launchers[i];
                if (!launcher.TryLaunch(out Thing_RukayaSAMMissile missile))
                    continue;
                launchedCount++;
                if (missile.RemainingFlightTicks > maxRemainingFlightTicks)
                    maxRemainingFlightTicks = missile.RemainingFlightTicks;
                if (!firstTarget.IsValid)
                    firstTarget = new TargetInfo(launcher.parent.Position, launcher.parent.Map);
            }

            if (launchedCount <= 0)
                return true;

            RukayaSAMSalvoUtility.NotifyIntercept(mode, firstTarget);
            queue.Enqueue(__instance, parms, maxRemainingFlightTicks, mode, launchedCount);
            __result = true;
            return false;
        }
    }
}
