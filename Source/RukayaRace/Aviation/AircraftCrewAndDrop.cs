using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RukayaRace.Flight;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RukayaAviation;

public class PendingPlayerDrop : IExposable
{
    public Thing thing;
    public IntVec3 dropCell;
    public int deployDelayTicks;
    public bool deployed;

    public void ExposeData()
    {
        Scribe_References.Look(ref thing, "thing");
        Scribe_Values.Look(ref dropCell, "dropCell");
        Scribe_Values.Look(ref deployDelayTicks, "deployDelayTicks");
        Scribe_Values.Look(ref deployed, "deployed");
    }
}

public partial class Aircraft
{
    public List<Pawn> assignedCrew = new();
    public bool airdropIncludeItems;
    public bool playerAirdropActive;
    public bool playerAirdropDeploying;
    public int playerAirdropTicks;
    public Vector3 playerAirdropStart;
    public Vector3 playerAirdropEnd;
    public List<PendingPlayerDrop> pendingPlayerDrops = new();

    public static bool IsEligiblePilot(Pawn p) => p != null && !p.Destroyed && !p.Dead && p.IsFreeColonist && !p.Downed;

    public IEnumerable<Pawn> PendingLoadColonists()
    {
        if (Cargo?.leftToLoad == null) yield break;
        for (int i = 0; i < Cargo.leftToLoad.Count; i++)
        {
            TransferableOneWay tr = Cargo.leftToLoad[i];
            if (tr == null || tr.CountToTransfer <= 0 || tr.things == null) continue;
            for (int j = 0; j < tr.things.Count; j++)
            {
                if (tr.things[j] is Pawn p && IsEligiblePilot(p))
                    yield return p;
            }
        }
    }

    public List<Pawn> GetCandidateCrewPool(IEnumerable<Pawn> extraCandidates = null)
    {
        List<Pawn> result = new();
        HashSet<Pawn> seen = new();
        void Add(Pawn p)
        {
            if (IsEligiblePilot(p) && seen.Add(p)) result.Add(p);
        }
        if (Cargo?.innerContainer != null)
        {
            for (int i = 0; i < Cargo.innerContainer.Count; i++)
                if (Cargo.innerContainer[i] is Pawn p) Add(p);
        }
        foreach (Pawn p in PendingLoadColonists()) Add(p);
        if (extraCandidates != null)
            foreach (Pawn p in extraCandidates) Add(p);
        return result;
    }

    public List<Pawn> GetEffectiveCrew(IEnumerable<Pawn> extraCandidates = null)
    {
        assignedCrew ??= new();
        List<Pawn> pool = GetCandidateCrewPool(extraCandidates);
        HashSet<Pawn> poolSet = new(pool);
        List<Pawn> result = new(CrewRequired);

        // 1. Honor explicitly assigned crew first in deterministic order.
        for (int i = 0; i < assignedCrew.Count && result.Count < CrewRequired; i++)
        {
            Pawn p = assignedCrew[i];
            if (p != null && poolSet.Contains(p) && !result.Contains(p))
                result.Add(p);
        }
        // 2. Fill remaining crew slots deterministically by boarding order.
        for (int i = 0; i < pool.Count && result.Count < CrewRequired; i++)
        {
            if (!result.Contains(pool[i]))
                result.Add(pool[i]);
        }
        return result;
    }

    public bool IsEffectiveCrew(Pawn p, IEnumerable<Pawn> extraCandidates = null)
        => p != null && GetEffectiveCrew(extraCandidates).Contains(p);

    public void ToggleAssignedCrew(Pawn pawn, IEnumerable<Pawn> extraCandidates = null)
    {
        if (!IsEligiblePilot(pawn)) return;
        assignedCrew ??= new();
        List<Pawn> pool = GetCandidateCrewPool(extraCandidates);
        HashSet<Pawn> poolSet = new(pool);
        assignedCrew.RemoveAll(p => p == null || p.Destroyed || p.Dead || !IsEligiblePilot(p) || !poolSet.Contains(p));

        if (assignedCrew.Contains(pawn))
        {
            assignedCrew.Remove(pawn);
            return;
        }
        // If user clicks a pawn while slots are full, replace the oldest assigned slot deterministically.
        while (assignedCrew.Count >= CrewRequired)
            assignedCrew.RemoveAt(0);
        assignedCrew.Add(pawn);
    }

    public void EnsureAssignedPilotIfSlotOpen(Pawn pawn)
    {
        if (!IsEligiblePilot(pawn)) return;
        assignedCrew ??= new();
        List<Pawn> pool = GetCandidateCrewPool(new[] { pawn });
        HashSet<Pawn> poolSet = new(pool);
        assignedCrew.RemoveAll(p => p == null || p.Destroyed || p.Dead || !IsEligiblePilot(p) || !poolSet.Contains(p));
        if (!assignedCrew.Contains(pawn) && assignedCrew.Count < CrewRequired)
            assignedCrew.Add(pawn);
    }

    public string CrewSummaryText(IEnumerable<Pawn> extraCandidates = null)
    {
        List<Pawn> crew = GetEffectiveCrew(extraCandidates);
        if (crew.Count == 0) return $"未指定（0/{CrewRequired}）";
        return $"{string.Join("、", crew.Select(p => p.LabelShortCap))}（{crew.Count}/{CrewRequired}）";
    }

    public List<Thing> GetAirdropTargets(bool? includeItemsOverride = null)
    {
        bool includeItems = includeItemsOverride ?? airdropIncludeItems;
        List<Thing> result = new();
        if (Cargo?.innerContainer == null || Cargo.innerContainer.Count == 0) return result;
        HashSet<Pawn> crewSet = new(GetEffectiveCrew());
        for (int i = 0; i < Cargo.innerContainer.Count; i++)
        {
            Thing t = Cargo.innerContainer[i];
            if (t == null || t.Destroyed) continue;
            if (t is Pawn p)
            {
                if (crewSet.Contains(p)) continue;
                result.Add(p);
            }
            else if (includeItems)
            {
                result.Add(t);
            }
        }
        return result;
    }

    public bool HasAnyAirdropPayload(bool? includeItemsOverride = null) => GetAirdropTargets(includeItemsOverride).Count > 0;

    public bool HasAnyAirdropPawns() => GetAirdropTargets(false).Count > 0;

    public bool HasAnyAirdropItems()
    {
        if (Cargo?.innerContainer == null) return false;
        for (int i = 0; i < Cargo.innerContainer.Count; i++)
            if (Cargo.innerContainer[i] != null && !Cargo.innerContainer[i].Destroyed && Cargo.innerContainer[i] is not Pawn)
                return true;
        return false;
    }

    public string AirdropPayloadSummary(bool? includeItemsOverride = null)
    {
        List<Thing> list = GetAirdropTargets(includeItemsOverride);
        int pawns = list.Count(t => t is Pawn);
        int items = list.Count - pawns;
        if (pawns > 0 && items > 0) return $"{pawns} 乘员 + {items} 批物品";
        if (pawns > 0) return $"{pawns} 乘员";
        if (items > 0) return $"{items} 批物品";
        return "无载荷";
    }

    public void BeginPlayerAirdropCommand()
    {
        if (!IsTransport || State != FlightState.Flying) { AV.Say("需要运输机处于飞行状态。"); return; }
        bool includeItems = airdropIncludeItems;
        if (!HasAnyAirdropPayload(includeItems))
        {
            AV.Say(includeItems ? "没有可投放的乘客或货舱物品（需保留 2 名指定机组）。" : "没有可投放的乘客（需保留 2 名指定机组）。");
            return;
        }
        AV.Target(cell => OrderPlayerAirdrop(cell, includeItems));
    }

    public void OrderPlayerAirdrop(IntVec3 targetCell) => OrderPlayerAirdrop(targetCell, airdropIncludeItems);

    public void OrderPlayerAirdrop(IntVec3 targetCell, bool includeItems)
    {
        if (!IsTransport || State != FlightState.Flying) { AV.Say("需要运输机处于飞行状态。"); return; }
        if (!HasAnyAirdropPayload(includeItems))
        {
            AV.Say(includeItems ? "货舱内没有可投放的乘客或物品（需保留 2 名机组）。" : "没有可投放的乘客（需保留 2 名指定机组）。");
            return;
        }
        if (!targetCell.InBounds(Map) || !AV.SafeAir(targetCell, Map, 14))
        {
            AV.Say("请选择距地图边缘至少 14 格的投放目标点。");
            return;
        }
        Vector3 dest = AV.Flat(targetCell);
        Vector3 toDest = dest - realPos;
        Vector3 dir = toDest.sqrMagnitude > 4f ? toDest.normalized : AV.Dir(yaw);
        Vector3 dropStart = dest - dir * 8f;
        Vector3 dropEnd = dest + dir * 10f;
        List<Vector3> approach = AttackApproach.PlanEntry(realPos, yaw, dropStart, dir.AngleFlat(), Map, safeMargin: 8);
        if (approach == null)
        {
            AV.Say("无法在地图内规划低空投放进近航线，请调整目标点位置。");
            return;
        }
        CancelAttack(); ReleaseReservations(); landingRequested = false; pendingLanding = false; loitering = false;
        flybyActive = false; flybyExiting = false;
        SetupPlayerAirdropState(dropStart, dropEnd, approach, includeItems);
    }

    public void StartFlybyAirdrop(Vector3 a, Vector3 b, bool includeItems)
    {
        airdropIncludeItems = includeItems;
        Vector3 dir = (b - a).normalized;
        Vector3 dropStart = a;
        Vector3 dropEnd = AV.Distance(a, b) < 12f ? a + dir * 12f : b;
        CancelAttack(); ReleaseReservations(); landingRequested = false; pendingLanding = false; loitering = false;
        flybyActive = true; flybyExiting = false; flybyExitPath.Clear(); flybyExitIndex = 0;
        SetupPlayerAirdropState(dropStart, dropEnd, new List<Vector3> { dropStart }, includeItems);
    }

    private void SetupPlayerAirdropState(Vector3 dropStart, Vector3 dropEnd, List<Vector3> approach, bool includeItems)
    {
        playerAirdropActive = true;
        playerAirdropDeploying = false;
        playerAirdropTicks = 0;
        playerAirdropStart = dropStart;
        playerAirdropEnd = dropEnd;
        pendingPlayerDrops = new();

        List<Thing> targets = GetAirdropTargets(includeItems);
        Vector3 dir = (dropEnd - dropStart).normalized;
        Vector3 lateral = new(-dir.z, 0f, dir.x);
        float dropSpan = Math.Max(8f, AV.Distance(dropStart, dropEnd));
        int total = targets.Count;
        int interval = total > 16 ? 2 : 4;

        for (int i = 0; i < total; i++)
        {
            Thing t = targets[i];
            float frac = total <= 1 ? 0.5f : (float)i / (total - 1);
            Vector3 spot = Vector3.Lerp(dropStart, dropEnd, frac) + lateral * Rand.Range(-2.5f, 2.5f);
            IntVec3 preferred = spot.ToIntVec3().ClampInsideMap(Map);
            if (!RukayaAirborneUtility.TryFindLandingCell(Map, preferred, out IntVec3 cell, radius: 6))
                RukayaAirborneUtility.TryFindLandingCell(Map, dropEnd.ToIntVec3().ClampInsideMap(Map), out cell, radius: 12);

            pendingPlayerDrops.Add(new PendingPlayerDrop
            {
                thing = t,
                dropCell = cell,
                deployDelayTicks = i * interval,
                deployed = false
            });
        }
        SetRoute(approach);
        exactMoveRoute = true;
    }

    public void CancelPlayerAirdrop()
    {
        playerAirdropActive = false;
        playerAirdropDeploying = false;
        playerAirdropTicks = 0;
        pendingPlayerDrops?.Clear();
    }

    private void TickPlayerAirdrop()
    {
        if (!playerAirdropDeploying)
        {
            bool arrived = FollowExactPath();
            SetPositionSafely();
            if (arrived || AV.Distance(realPos, playerAirdropStart) <= 1.2f)
            {
                playerAirdropDeploying = true;
                playerAirdropTicks = 0;
                yaw = (playerAirdropEnd - playerAirdropStart).AngleFlat();
                route.Clear(); routeIndex = 0; exactMoveRoute = false;
            }
            return;
        }

        playerAirdropTicks++;
        float step = (Speed * 0.85f) / 60f;
        Vector3 dir = (playerAirdropEnd - playerAirdropStart).normalized;
        yaw = dir.AngleFlat();
        realPos += dir * step;
        SetPositionSafely();

        bool anyLeft = false;
        if (pendingPlayerDrops != null)
        {
            for (int i = 0; i < pendingPlayerDrops.Count; i++)
            {
                PendingPlayerDrop entry = pendingPlayerDrops[i];
                if (entry == null || entry.deployed) continue;
                if (playerAirdropTicks >= entry.deployDelayTicks)
                {
                    DeployPlayerAirdropThing(entry);
                    entry.deployed = true;
                }
                else anyLeft = true;
            }
        }

        bool pastEnd = Vector3.Dot(realPos - playerAirdropEnd, dir) >= 0f;
        bool nearEdge = !flybyActive && !AV.SafeAir(realPos.ToIntVec3(), Map, 10);
        if (!anyLeft && pastEnd || nearEdge)
        {
            if (pendingPlayerDrops != null)
            {
                for (int i = 0; i < pendingPlayerDrops.Count; i++)
                {
                    PendingPlayerDrop entry = pendingPlayerDrops[i];
                    if (entry != null && !entry.deployed)
                    {
                        DeployPlayerAirdropThing(entry);
                        entry.deployed = true;
                    }
                }
            }
            bool wasFlyby = flybyActive;
            CancelPlayerAirdrop();
            Messages.Message($"{LabelCap}已完成低空投放。", this, MessageTypeDefOf.PositiveEvent, false);
            if (wasFlyby) BeginFlybyExit();
            else Loiter();
        }
    }

    private void DeployPlayerAirdropThing(PendingPlayerDrop entry)
    {
        Thing thing = entry?.thing;
        if (thing == null || thing.Destroyed || Cargo?.innerContainer == null || !Cargo.innerContainer.Contains(thing)) return;

        // Extra safety check: never drop an effective pilot even if crew changed mid-flight.
        if (thing is Pawn candidate && GetEffectiveCrew().Contains(candidate)) return;

        Cargo.innerContainer.Remove(thing);
        Vector3 rampGround = AirborneRampGroundPos();
        Vector3 rampOrigin = AirborneRampOrigin();
        Vector3 forward = AV.Dir(yaw);

        IntVec3 cell = entry.dropCell;
        if (!cell.IsValid || !cell.InBounds(Map) || !RukayaAirborneUtility.IsGoodLandingCell(cell, Map) || AV.Distance(rampGround, AV.Flat(cell)) > 20f)
        {
            IntVec3 preferred = (rampGround + forward * Rand.Range(3f, 9f)).ToIntVec3().ClampInsideMap(Map);
            if (!RukayaAirborneUtility.TryFindLandingCell(Map, preferred, out cell, radius: 8))
                cell = Position.ClampInsideMap(Map);
        }

        if (thing is Pawn pawn)
        {
            CompRukayaFlightControl flightComp = pawn.GetComp<CompRukayaFlightControl>();
            bool canWingGlide = flightComp != null && flightComp.BothWings;
            Vector3 glide = AV.Flat(cell) - rampGround;
            if (glide.sqrMagnitude < 0.25f)
                glide = forward + new Vector3(-forward.z, 0f, forward.x) * Rand.Range(-0.25f, 0.25f);
            Rot4 facing = Mathf.Abs(glide.x) >= Mathf.Abs(glide.z)
                ? (glide.x >= 0f ? Rot4.East : Rot4.West)
                : (glide.z >= 0f ? Rot4.North : Rot4.South);

            ThingDef flyerDef = DefDatabase<ThingDef>.GetNamed("Rukaya_AirborneRaidFlyer");
            Skyfaller_RukayaAirborneDrop flyer = (Skyfaller_RukayaAirborneDrop)SkyfallerMaker.MakeSkyfaller(flyerDef, pawn);
            // Ultra-low-altitude player transport drop: safe for all races without any external wing whitelist.
            flyer.InitializeLaunch(rampOrigin, rampGround, nonWingedHardLanding: false, facing);
            GenSpawn.Spawn(flyer, cell, Map, facing);

            if (canWingGlide)
            {
                AnimationDef flapAnim = Pawn_FlightTracker.GetBestFlyAnimation(pawn, facing);
                if (flapAnim != null && pawn.Drawer?.renderer != null)
                {
                    pawn.Drawer.renderer.SetAnimation(flapAnim);
                    if (pawn.Drawer.renderer.renderTree != null && flapAnim.durationTicks > 0)
                        pawn.Drawer.renderer.renderTree.animationStartTick -= Rand.Range(0, flapAnim.durationTicks);
                }
            }
        }
        else
        {
            ThingDef cargoDropDef = DefDatabase<ThingDef>.GetNamedSilentFail("Rukaya_AirborneCargoDrop");
            if (cargoDropDef != null)
            {
                Skyfaller_RukayaCargoDrop drop = (Skyfaller_RukayaCargoDrop)SkyfallerMaker.MakeSkyfaller(cargoDropDef, thing);
                drop.InitializeLaunch(rampOrigin, rampGround);
                GenSpawn.Spawn(drop, cell, Map, Rot4.North);
            }
            else
            {
                GenPlace.TryPlaceThing(thing, cell, Map, ThingPlaceMode.Near);
            }
        }
    }

    private void ExposeCrewAndDrop()
    {
        Scribe_Collections.Look(ref assignedCrew, "ravAssignedCrew", LookMode.Reference);
        Scribe_Values.Look(ref airdropIncludeItems, "ravAirdropIncludeItems");
        Scribe_Values.Look(ref playerAirdropActive, "ravPlayerAirdropActive");
        Scribe_Values.Look(ref playerAirdropDeploying, "ravPlayerAirdropDeploying");
        Scribe_Values.Look(ref playerAirdropTicks, "ravPlayerAirdropTicks");
        Scribe_Values.Look(ref playerAirdropStart, "ravPlayerAirdropStart");
        Scribe_Values.Look(ref playerAirdropEnd, "ravPlayerAirdropEnd");
        Scribe_Collections.Look(ref pendingPlayerDrops, "ravPendingPlayerDrops", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            assignedCrew ??= new();
            assignedCrew.RemoveAll(p => p == null);
            pendingPlayerDrops ??= new();
        }
    }
}

public class Skyfaller_RukayaCargoDrop : Skyfaller
{
    private Vector3 launchOrigin;
    private Vector3 launchGroundPos;
    private bool hasLaunchOrigin;
    private int initialTicks;

    public void InitializeLaunch(Vector3 origin, Vector3 groundOrigin)
    {
        launchOrigin = origin;
        launchGroundPos = new Vector3(groundOrigin.x, 0f, groundOrigin.z);
        hasLaunchOrigin = true;
        initialTicks = ticksToImpact > 1 ? ticksToImpact : 0;
    }

    public override void SpawnSetup(Map map, bool respawningAfterLoad)
    {
        base.SpawnSetup(map, respawningAfterLoad);
        if (!respawningAfterLoad || initialTicks <= 1)
            initialTicks = Mathf.Max(1, ticksToImpact);
    }

    private float Progress => Mathf.Clamp01(1f - (float)ticksToImpact / Mathf.Max(1, initialTicks));

    protected override void HitRoof() { }

    protected override void DrawAt(Vector3 drawLoc, bool flip = false)
    {
        if (innerContainer == null || innerContainer.Count == 0) return;
        base.DrawAt(drawLoc, flip);
    }

    protected override void GetDrawPositionAndRotation(ref Vector3 drawLoc, out float extraRotation)
    {
        if (!hasLaunchOrigin)
        {
            base.GetDrawPositionAndRotation(ref drawLoc, out extraRotation);
            return;
        }
        float t = Progress;
        Vector3 dest = Position.ToVector3Shifted();
        float horizT = 1f - (1f - t) * (1f - t);
        float x = Mathf.Lerp(launchOrigin.x, dest.x, horizT);
        float heightArc = Mathf.Sin(t * Mathf.PI) * (1f - t) * 0.7f;
        float z = Mathf.Lerp(launchOrigin.z, dest.z, horizT) + heightArc;
        float highAlt = Altitudes.AltitudeFor(AltitudeLayer.MetaOverlays) - 0.01f;
        float lowAlt = Altitudes.AltitudeFor(AltitudeLayer.Skyfaller);
        float y = Mathf.Lerp(highAlt, lowAlt, Mathf.SmoothStep(0f, 1f, t));
        drawLoc = new Vector3(x, y, z);
        extraRotation = 0f;
    }

    protected override void DrawDropSpotShadow()
    {
        if (!hasLaunchOrigin) { base.DrawDropSpotShadow(); return; }
        Material shadowMat = ShadowMaterial;
        if (shadowMat == null) return;
        float t = Progress;
        float horizT = 1f - (1f - t) * (1f - t);
        Vector3 dest = Position.ToVector3Shifted();
        Vector3 ground = Vector3.Lerp(launchGroundPos, new Vector3(dest.x, 0f, dest.z), horizT);
        ground.y = Altitudes.AltitudeFor(AltitudeLayer.Shadows);
        Skyfaller.DrawDropSpotShadow(ground, Rotation, shadowMat, def.skyfaller.shadowSize, ticksToImpact);
    }

    protected override void Impact()
    {
        if (!RukayaAirborneUtility.IsGoodLandingCell(Position, Map))
        {
            if (RukayaAirborneUtility.TryFindLandingCell(Map, Position, out IntVec3 cell, radius: 10))
                Position = cell;
        }
        base.Impact();
    }

    protected override void SpawnThings()
    {
        for (int i = innerContainer.Count - 1; i >= 0; i--)
        {
            Thing t = innerContainer[i];
            innerContainer.Remove(t);
            GenPlace.TryPlaceThing(t, Position, Map, ThingPlaceMode.Near);
        }
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref launchOrigin, "ravCargoLaunchOrigin");
        Scribe_Values.Look(ref launchGroundPos, "ravCargoLaunchGroundPos");
        Scribe_Values.Look(ref hasLaunchOrigin, "ravCargoHasLaunchOrigin");
        Scribe_Values.Look(ref initialTicks, "ravCargoInitialTicks");
    }
}

/// <summary>
/// Upgraded contents inspector tab for all Rukaya aircraft: preserves vanilla transporter loading/unloading
/// and adds deterministic crew designation usable both on the ground and mid-flight.
/// </summary>
public class ITab_AircraftContents : ITab_ContentsTransporter
{
    private Aircraft Plane => SelThing as Aircraft;

    public override bool IsVisible
    {
        get
        {
            if (Plane == null || Plane.Faction != Faction.OfPlayer || Transporter == null) return false;
            return Transporter.LoadingInProgressOrReadyToLaunch || Transporter.innerContainer.Any;
        }
    }

    protected override void FillTab()
    {
        canRemoveThings = Plane?.State == FlightState.Parked;
        base.FillTab();
    }

    protected override void DoItemsLists(Rect inRect, ref float curY)
    {
        Aircraft plane = Plane;
        if (plane != null)
        {
            List<Pawn> candidates = plane.GetCandidateCrewPool();
            List<Pawn> effectiveCrew = plane.GetEffectiveCrew();
            Widgets.ListSeparator(ref curY, inRect.width, $"机组指派（{effectiveCrew.Count}/{plane.CrewRequired}，投放时将保留指定机组）");
            if (candidates.Count == 0)
            {
                Widgets.NoneLabel(ref curY, inRect.width, "暂无清醒殖民者");
            }
            else
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    Pawn pawn = candidates[i];
                    bool isCrew = effectiveCrew.Contains(pawn);
                    bool onboard = plane.Cargo.innerContainer.Contains(pawn);
                    Rect row = new Rect(0f, curY, inRect.width, 28f);
                    if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                    Widgets.ThingIcon(new Rect(4f, curY, 26f, 26f), pawn);

                    string roleTag = isCrew ? "[机组]" : "[乘客]";
                    string stateTag = onboard ? "" : " (待登机)";
                    GUI.color = isCrew ? new Color(0.55f, 0.95f, 0.72f) : Color.white;
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Widgets.Label(new Rect(34f, curY, inRect.width - 134f, 28f), $"{roleTag} {pawn.LabelShortCap}{stateTag}");
                    Text.Anchor = TextAnchor.UpperLeft;
                    GUI.color = Color.white;

                    Rect btn = new Rect(inRect.width - 96f, curY + 2f, 92f, 24f);
                    if (Widgets.ButtonText(btn, isCrew ? "取消机组" : "设为机组"))
                        plane.ToggleAssignedCrew(pawn);
                    curY += 28f;
                }
            }
            curY += 8f;
        }
        base.DoItemsLists(inRect, ref curY);
    }
}

/// <summary>
/// Adds a deterministic crew assignment button directly inside vanilla Dialog_LoadTransporters
/// when loading a Rukaya aircraft.
/// </summary>
[HarmonyPatch(typeof(Dialog_LoadTransporters), "DoBottomButtons")]
public static class Patch_Dialog_LoadTransporters_DoBottomButtons_AircraftCrew
{
    private static readonly AccessTools.FieldRef<Dialog_LoadTransporters, List<CompTransporter>> TransportersRef =
        AccessTools.FieldRefAccess<Dialog_LoadTransporters, List<CompTransporter>>("transporters");
    private static readonly AccessTools.FieldRef<Dialog_LoadTransporters, List<TransferableOneWay>> TransferablesRef =
        AccessTools.FieldRefAccess<Dialog_LoadTransporters, List<TransferableOneWay>>("transferables");

    [HarmonyPostfix]
    public static void Postfix(Dialog_LoadTransporters __instance, Rect rect)
    {
        List<CompTransporter> list = TransportersRef?.Invoke(__instance);
        if (list == null || list.Count != 1 || list[0]?.parent is not Aircraft plane) return;

        List<Pawn> selectedColonists = new();
        List<TransferableOneWay> transferables = TransferablesRef?.Invoke(__instance);
        if (transferables != null)
        {
            for (int i = 0; i < transferables.Count; i++)
            {
                TransferableOneWay tr = transferables[i];
                if (tr == null || tr.CountToTransfer <= 0 || tr.things == null) continue;
                int limit = Math.Min(tr.CountToTransfer, tr.things.Count);
                for (int j = 0; j < limit; j++)
                {
                    if (tr.things[j] is Pawn p && Aircraft.IsEligiblePilot(p) && !selectedColonists.Contains(p))
                        selectedColonists.Add(p);
                }
            }
        }

        List<Pawn> pool = plane.GetCandidateCrewPool(selectedColonists);
        List<Pawn> crew = plane.GetEffectiveCrew(selectedColonists);
        float buttonY = rect.height - 55f - 17f;
        Rect crewBtn = new Rect(172f, buttonY, 224f, 40f);
        string names = crew.Count == 0 ? "未指定" : string.Join("、", crew.Select(p => p.LabelShortCap));
        string label = $"指定机组 ({crew.Count}/{plane.CrewRequired}): {names}".Truncate(crewBtn.width - 12f);
        TooltipHandler.TipRegion(crewBtn, $"当前确定机组：{plane.CrewSummaryText(selectedColonists)}\n点击切换哪些清醒殖民者担任本机机组（运输机低空投放时将保留指定机组）。");

        if (Widgets.ButtonText(crewBtn, label))
        {
            if (pool.Count == 0)
            {
                AV.Say("请先在左侧勾选至少一名清醒的殖民者，再指定机组。");
                return;
            }
            List<FloatMenuOption> opts = new();
            for (int i = 0; i < pool.Count; i++)
            {
                Pawn pawn = pool[i];
                bool isCrew = crew.Contains(pawn);
                opts.Add(new FloatMenuOption((isCrew ? "✓ [机组] " : "   [乘客] ") + pawn.LabelShortCap, () => plane.ToggleAssignedCrew(pawn, selectedColonists)));
            }
            Find.WindowStack.Add(new FloatMenu(opts, $"选择机组（需 {plane.CrewRequired} 名）"));
        }
    }
}

/// <summary>
/// Replaces vanilla "MessageFinishedLoadingTransporters" ("运输仓装载完成") with an aircraft-specific message.
/// </summary>
[HarmonyPatch(typeof(CompTransporter), nameof(CompTransporter.SubtractFromToLoadList))]
public static class Patch_CompTransporter_SubtractFromToLoadList_AircraftMessage
{
    [HarmonyPrefix]
    public static void Prefix(CompTransporter __instance, ref bool sendMessageOnFinished, out bool __state)
    {
        if (__instance is AircraftTransporter && sendMessageOnFinished)
        {
            __state = true;
            sendMessageOnFinished = false;
        }
        else
        {
            __state = false;
        }
    }

    [HarmonyPostfix]
    public static void Postfix(CompTransporter __instance, int __result, bool __state)
    {
        if (!__state || __result <= 0 || __instance?.parent == null) return;
        if (!__instance.AnyInGroupHasAnythingLeftToLoad)
            Messages.Message($"{__instance.parent.LabelCap}装载完成。", __instance.parent, MessageTypeDefOf.TaskCompletion);
    }
}
