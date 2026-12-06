using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace RukayaRace.AirDefense
{
    internal static class RukayaSAMSalvoUtility
    {
        public const float AntiAirReductionPercent = 0.40f;
        public const float AntiAirMaxPointsPerMissile = 1600f;
        public const float AntiSurfaceReductionPercent = 0.20f;
        public const float AntiSurfaceMaxPointsPerMissile = 800f;
        public const float MinRemainingPointsFloor = 200f;

        public static bool TryGetInterceptMode(PawnsArrivalModeDef arrivalMode, out RukayaSAMMode mode)
        {
            if (IsDropArrival(arrivalMode))
            {
                mode = RukayaSAMMode.AntiAir;
                return true;
            }
            if (IsSurfaceArrival(arrivalMode))
            {
                mode = RukayaSAMMode.AntiSurface;
                return true;
            }
            mode = RukayaSAMMode.AntiAir;
            return false;
        }

        public static bool IsDropArrival(PawnsArrivalModeDef mode)
        {
            return mode == PawnsArrivalModeDefOf.CenterDrop
                || mode == PawnsArrivalModeDefOf.EdgeDrop
                || mode == PawnsArrivalModeDefOf.RandomDrop
                || mode == PawnsArrivalModeDefOf.SpecificDropDebug
                || mode?.defName == "EdgeDropGroups"
                || mode?.defName == "Rukaya_Airborne";
        }

        public static bool IsSurfaceArrival(PawnsArrivalModeDef mode)
        {
            if (mode == null)
                return false;
            return mode == PawnsArrivalModeDefOf.EdgeWalkIn
                || mode == PawnsArrivalModeDefOf.EdgeWalkInGroups
                || mode == PawnsArrivalModeDefOf.EdgeWalkInDistributed
                || mode.defName == "EdgeWalkInDistributedGroups"
                || mode.defName == "EdgeWalkInHateChanters";
        }

        public static float SimulateSalvo(float initialPoints, RukayaSAMMode mode, int availableMissiles, out int missilesUsed)
        {
            missilesUsed = 0;
            if (availableMissiles <= 0 || initialPoints <= MinRemainingPointsFloor)
                return initialPoints;

            float rate = mode == RukayaSAMMode.AntiAir ? AntiAirReductionPercent : AntiSurfaceReductionPercent;
            float cap = mode == RukayaSAMMode.AntiAir ? AntiAirMaxPointsPerMissile : AntiSurfaceMaxPointsPerMissile;

            float remaining = initialPoints;
            for (int i = 0; i < availableMissiles; i++)
            {
                if (remaining <= MinRemainingPointsFloor)
                    break;
                float reduction = Mathf.Min(remaining * rate, cap);
                float next = Mathf.Max(MinRemainingPointsFloor, remaining - reduction);
                if (next >= remaining - 0.01f)
                    break;
                remaining = next;
                missilesUsed++;
            }
            return remaining;
        }

        public static float ApplySalvoReduction(float initialPoints, RukayaSAMMode mode, int missileCount)
        {
            return SimulateSalvo(initialPoints, mode, missileCount, out _);
        }

        public static void NotifyIntercept(RukayaSAMMode mode, LookTargets lookTargets)
        {
            string key = mode == RukayaSAMMode.AntiAir
                ? "Rukaya_SAMIntercept_AntiAir_Msg"
                : "Rukaya_SAMIntercept_AntiSurface_Msg";
            Messages.Message(key.Translate(), lookTargets, MessageTypeDefOf.PositiveEvent);
        }
    }

    [HarmonyPatch(typeof(IncidentWorker_Raid), nameof(IncidentWorker_Raid.TryGenerateRaidInfo))]
    public static class Patch_IncidentWorker_Raid_TryGenerateRaidInfo_RukayaSAM
    {
        [HarmonyPrefix]
        public static void Prefix(IncidentWorker_Raid __instance, IncidentParms parms, bool debugTest, out int __state)
        {
            __state = Patch_IncidentWorker_Raid_AdjustedRaidPoints_RukayaSAM.Begin(__instance, parms, debugTest);
        }

        [HarmonyPostfix]
        public static void Postfix(IncidentParms parms, bool __result, int __state)
        {
            Patch_IncidentWorker_Raid_AdjustedRaidPoints_RukayaSAM.Complete(parms, __result, __state);
        }

        [HarmonyFinalizer]
        public static Exception Finalizer(Exception __exception, IncidentParms parms, int __state)
        {
            if (__exception != null && __state > 0
                && Patch_IncidentWorker_Raid_AdjustedRaidPoints_RukayaSAM.HasActiveDepth(__state))
                Patch_IncidentWorker_Raid_AdjustedRaidPoints_RukayaSAM.Complete(parms, false, __state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(IncidentWorker_Raid), nameof(IncidentWorker_Raid.AdjustedRaidPoints))]
    public static class Patch_IncidentWorker_Raid_AdjustedRaidPoints_RukayaSAM
    {
        [HarmonyPostfix]
        public static void Postfix(PawnsArrivalModeDef raidArrivalMode, Faction faction,
            IIncidentTarget target, ref float __result)
        {
            if (activeRaids == null || activeRaids.Count == 0)
                return;
            RaidState state = activeRaids.Peek();
            if (state.Applied || state.Parms.target != target
                || faction == null || !faction.HostileTo(Faction.OfPlayer))
                return;

            if (state.Prepaid)
            {
                if (state.PrepaidMissileCount <= 0)
                    return;
                state.OriginalAdjustedPoints = __result;
                state.Applied = true;
                activeRaids.Pop();
                activeRaids.Push(state);
                __result = RukayaSAMSalvoUtility.ApplySalvoReduction(__result, state.Mode, state.PrepaidMissileCount);
                return;
            }

            if (!RukayaSAMSalvoUtility.TryGetInterceptMode(raidArrivalMode, out RukayaSAMMode mode))
                return;

            List<CompRukayaSAMLauncher> readyLaunchers = CompRukayaSAMLauncher.FindAllReady(state.Map, mode);
            if (readyLaunchers.Count == 0)
                return;

            float reduced = RukayaSAMSalvoUtility.SimulateSalvo(__result, mode, readyLaunchers.Count, out int missilesUsed);
            if (missilesUsed <= 0)
                return;

            state.Mode = mode;
            state.Launchers = readyLaunchers.GetRange(0, missilesUsed);
            state.OriginalAdjustedPoints = __result;
            state.Applied = true;
            activeRaids.Pop();
            activeRaids.Push(state);
            __result = reduced;
        }

        public static int Begin(IncidentWorker_Raid worker, IncidentParms parms, bool debugTest)
        {
            if (debugTest || !(worker is IncidentWorker_RaidEnemy) || !(parms?.target is Map map))
                return 0;

            if (MapComponent_RukayaSAMRaids.TryGetReplaying(parms, out PendingSAMRaid pending))
            {
                if (activeRaids == null)
                    activeRaids = new Stack<RaidState>();
                activeRaids.Push(new RaidState
                {
                    Parms = parms,
                    Map = map,
                    Prepaid = true,
                    Mode = pending.interceptMode,
                    PrepaidMissileCount = pending.missileCount
                });
                return activeRaids.Count;
            }

            if (CompRukayaSAMLauncher.FindReady(map, RukayaSAMMode.AntiAir) == null
                && CompRukayaSAMLauncher.FindReady(map, RukayaSAMMode.AntiSurface) == null)
                return 0;

            if (activeRaids == null)
                activeRaids = new Stack<RaidState>();
            activeRaids.Push(new RaidState { Parms = parms, Map = map, Prepaid = false });
            return activeRaids.Count;
        }

        public static bool HasActiveDepth(int depth)
        {
            return activeRaids != null && activeRaids.Count >= depth;
        }

        public static void Complete(IncidentParms parms, bool generated, int depth)
        {
            if (depth == 0)
                return;
            if (activeRaids == null || activeRaids.Count != depth || activeRaids.Peek().Parms != parms)
            {
                Log.Error("[Rukaya] SAM raid patch state did not match the completed raid.");
                return;
            }
            RaidState state = activeRaids.Pop();
            if (!state.Applied)
                return;
            if (!generated)
            {
                parms.points = state.OriginalAdjustedPoints;
                return;
            }
            if (state.Prepaid || state.Launchers == null || state.Launchers.Count == 0)
                return;

            int launched = 0;
            TargetInfo firstTarget = TargetInfo.Invalid;
            try
            {
                for (int i = 0; i < state.Launchers.Count; i++)
                {
                    CompRukayaSAMLauncher launcher = state.Launchers[i];
                    if (launcher.TryLaunch())
                    {
                        if (!firstTarget.IsValid)
                            firstTarget = new TargetInfo(launcher.parent.Position, launcher.parent.Map);
                        launched++;
                    }
                    else
                    {
                        Log.Error($"[Rukaya] SAM launcher became unavailable after reducing raid points on {launcher.parent.def.defName}.");
                    }
                }
                if (launched > 0)
                    RukayaSAMSalvoUtility.NotifyIntercept(state.Mode, firstTarget);
            }
            catch
            {
                parms.points = state.OriginalAdjustedPoints;
                throw;
            }
        }

        internal static bool IsDropArrival(PawnsArrivalModeDef mode)
        {
            return RukayaSAMSalvoUtility.IsDropArrival(mode);
        }

        private struct RaidState
        {
            public IncidentParms Parms;
            public Map Map;
            public RukayaSAMMode Mode;
            public List<CompRukayaSAMLauncher> Launchers;
            public bool Applied;
            public bool Prepaid;
            public int PrepaidMissileCount;
            public float OriginalAdjustedPoints;
        }

        [ThreadStatic]
        private static Stack<RaidState> activeRaids;
    }
}
