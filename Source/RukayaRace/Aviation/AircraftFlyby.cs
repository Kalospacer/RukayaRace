using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RukayaAviation;

internal class FlybySelectionMenu : FloatMenu
{
    private readonly Action onDismissed;
    public FlybySelectionMenu(List<FloatMenuOption> options, string title, Action onDismissed) : base(options, title)
    {
        this.onDismissed = onDismissed;
    }
    public override void PostClose()
    {
        base.PostClose();
        onDismissed?.Invoke();
    }
}

public class PendingFlybyAircraft : IExposable, IThingHolder
{
    public ThingOwner<Thing> contents;
    public PlanetTile originTile = PlanetTile.Invalid;
    public PlanetTile returnTile = PlanetTile.Invalid;
    public bool targetingStarted;
    private Map map;

    public PendingFlybyAircraft() { }
    public PendingFlybyAircraft(Map map)
    {
        this.map = map;
        contents = new ThingOwner<Thing>(this);
    }

    public Aircraft Plane => contents?.OfType<Aircraft>().FirstOrDefault();
    public IThingHolder ParentHolder => map;
    public ThingOwner GetDirectlyHeldThings() => contents;
    public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, contents);

    public void ExposeData()
    {
        Scribe_Deep.Look(ref contents, "contents", this);
        Scribe_Values.Look(ref originTile, "originTile", PlanetTile.Invalid);
        Scribe_Values.Look(ref returnTile, "returnTile", PlanetTile.Invalid);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            contents ??= new ThingOwner<Thing>(this);
            targetingStarted = false;
        }
    }
}

public partial class AirportMap
{
    private List<PendingFlybyAircraft> pendingFlybys = new();

    public void QueueFlybyArrival(Aircraft plane, PlanetTile originTile, PlanetTile returnTile)
    {
        PendingFlybyAircraft entry = new PendingFlybyAircraft(map)
        {
            originTile = originTile,
            returnTile = returnTile,
            targetingStarted = false
        };
        if (entry.contents.TryAdd(plane, false))
            pendingFlybys.Add(entry);
    }

    private void TickPendingFlybys()
    {
        if (pendingFlybys == null || pendingFlybys.Count == 0) return;
        for (int i = pendingFlybys.Count - 1; i >= 0; i--)
        {
            PendingFlybyAircraft entry = pendingFlybys[i];
            if (entry?.Plane == null)
            {
                pendingFlybys.RemoveAt(i);
                continue;
            }
            if (entry.targetingStarted) continue;
            if (Find.CurrentMap != map || Find.Targeter.IsTargeting) continue;
            entry.targetingStarted = true;
            BeginFlybySelection(entry);
            break;
        }
    }

    private void BeginFlybySelection(PendingFlybyAircraft entry)
    {
        Aircraft plane = entry.Plane;
        if (plane == null) { pendingFlybys.Remove(entry); return; }

        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        List<(string label, Action action)> options = new();

        foreach (AttackKind kind in new[] { AttackKind.Bomb, AttackKind.IncendiaryBomb, AttackKind.ClusterBomb, AttackKind.Rocket, AttackKind.Cannon })
        {
            AttackKind k = kind;
            if (plane.HasWeapon(k) && plane.Ammo(k) > 0)
                options.Add(($"{Ordnance.RouteLabel(k)}（备弹 {plane.Ammo(k)}）", () => StartFlybyRouteTargeting(entry, k, isAirdrop: false)));
        }
        if (plane.HasWeapon(AttackKind.GroundMissile) && plane.Ammo(AttackKind.GroundMissile) > 0)
            options.Add(($"空对地导弹掠过（备弹 {plane.Ammo(AttackKind.GroundMissile)}）", () => StartFlybyMissileTargeting(entry, AttackKind.GroundMissile)));
        if (plane.IsInterceptor && plane.HasWeapon(AttackKind.ActiveMatterMissile) && plane.Ammo(AttackKind.ActiveMatterMissile) > 0)
            options.Add(($"活性物质导弹掠过（备弹 {plane.Ammo(AttackKind.ActiveMatterMissile)}）", () => StartFlybyMissileTargeting(entry, AttackKind.ActiveMatterMissile)));
        if (plane.IsTransport)
        {
            bool includeItems = plane.airdropIncludeItems;
            if (plane.HasAnyAirdropPayload(includeItems))
            {
                string modeName = includeItems ? (plane.HasAnyAirdropPawns() ? "乘员与物品" : "货舱物品") : "乘员";
                options.Add(($"低空掠过投下{modeName}（{plane.AirdropPayloadSummary(includeItems)}）", () => StartFlybyRouteTargeting(entry, AttackKind.None, isAirdrop: true, airdropItems: includeItems)));
            }
            else if (!includeItems && plane.HasAnyAirdropItems())
            {
                options.Add(($"低空掠过投下货舱物品（{plane.AirdropPayloadSummary(true)}）", () => StartFlybyRouteTargeting(entry, AttackKind.None, isAirdrop: true, airdropItems: true)));
            }
        }

        if (options.Count == 0)
        {
            SpawnFlybyFallbackLoiter(entry, "飞机无可用武器或空投载荷，已从边缘切入空域盘旋。");
            return;
        }
        if (options.Count == 1)
        {
            options[0].action();
            return;
        }

        bool chosen = false;
        List<FloatMenuOption> menu = options.Select(o => new FloatMenuOption(o.label, () =>
        {
            chosen = true;
            pending = o.action;
        })).ToList();
        menu.Add(new FloatMenuOption("取消掠过，改为边缘进入盘旋", () => { chosen = true; SpawnFlybyFallbackLoiter(entry, "已取消掠过攻击，飞机从边缘切入空域盘旋。"); }));
        Find.WindowStack.Add(new FlybySelectionMenu(menu, $"{plane.LabelCap} — 选择掠过任务", () =>
        {
            if (!chosen && pendingFlybys.Contains(entry))
                SpawnFlybyFallbackLoiter(entry, "已取消掠过任务选择，飞机从边缘切入空域盘旋。");
        }));
    }

    private void StartFlybyRouteTargeting(PendingFlybyAircraft entry, AttackKind kind, bool isAirdrop, bool airdropItems = false)
    {
        Aircraft plane = entry.Plane;
        if (plane == null) { pendingFlybys.Remove(entry); return; }
        bool firstPicked = false;
        Messages.Message(isAirdrop ? "请依次选择低空投放起点与终点（右键取消并边缘盘旋）。" : $"请依次选择{Ordnance.RouteLabel(kind)}起点与终点（右键取消并边缘盘旋）。", MessageTypeDefOf.NeutralEvent, false);
        Find.Targeter.BeginTargeting(AV.LocationTargets,
            firstTarget =>
            {
                firstPicked = true;
                IntVec3 a = firstTarget.Cell;
                bool secondPicked = false;
                pending = () => Find.Targeter.BeginTargeting(AV.LocationTargets,
                    secondTarget =>
                    {
                        secondPicked = true;
                        if (AV.Distance(AV.Flat(a), AV.Flat(secondTarget.Cell)) < 1f)
                        {
                            SpawnFlybyFallbackLoiter(entry, "起终点重合，飞机已从边缘切入空域盘旋。");
                            return;
                        }
                        LaunchFlybyFromEntry(entry, a, secondTarget.Cell, kind, isAirdrop, null, airdropItems);
                    },
                    t =>
                    {
                        if (!t.Cell.InBounds(map)) return;
                        Aircraft.DrawFlybyPreview(map, AV.Flat(a), AV.Flat(t.Cell), kind, isAirdrop, plane);
                    },
                    t => t.Cell.InBounds(map),
                    actionWhenFinished: () =>
                    {
                        if (!secondPicked && pendingFlybys.Contains(entry))
                            SpawnFlybyFallbackLoiter(entry, "已取消掠过航线，飞机从边缘切入空域盘旋。");
                    });
            },
            null,
            t => t.Cell.InBounds(map),
            actionWhenFinished: () =>
            {
                if (!firstPicked && pendingFlybys.Contains(entry))
                    SpawnFlybyFallbackLoiter(entry, "已取消掠过攻击，飞机从边缘切入空域盘旋。");
            });
    }

    private void StartFlybyMissileTargeting(PendingFlybyAircraft entry, AttackKind kind)
    {
        Aircraft plane = entry.Plane;
        if (plane == null) { pendingFlybys.Remove(entry); return; }
        bool point = kind == AttackKind.ActiveMatterMissile;
        bool targetPicked = false;
        TargetingParameters parameters = point ? AV.LocationTargets : new TargetingParameters
        {
            canTargetLocations = false, canTargetPawns = true, canTargetBuildings = true,
            mapObjectTargetsMustBeAutoAttackable = false, neverTargetIncapacitated = true,
            validator = t => t.Thing != null && t.Thing is not Aircraft && t.Thing.Spawned && !t.Thing.Position.Fogged(map)
                && (t.Thing is Pawn p ? !p.Dead && !p.Downed : t.Thing is Building && t.Thing.def.useHitPoints)
        };
        Messages.Message(point ? "请选择活性物质导弹目标点，随后选择掠过方向（右键取消并边缘盘旋）。" : "请选择空对地导弹目标，随后选择掠过方向（右键取消并边缘盘旋）。", MessageTypeDefOf.NeutralEvent, false);
        Find.Targeter.BeginTargeting(parameters,
            target =>
            {
                targetPicked = true;
                IntVec3 impactCell = point ? target.Cell : target.Thing.Position;
                Thing locked = point ? null : target.Thing;
                bool dirPicked = false;
                pending = () => Find.Targeter.BeginTargeting(AV.LocationTargets,
                    dirTarget =>
                    {
                        dirPicked = true;
                        IntVec3 endCell = dirTarget.Cell == impactCell ? impactCell + IntVec3.North * 8 : dirTarget.Cell;
                        LaunchFlybyFromEntry(entry, impactCell, endCell, kind, false, locked);
                    },
                    t =>
                    {
                        if (!t.Cell.InBounds(map)) return;
                        Vector3 a = AV.Flat(impactCell);
                        Vector3 b = AV.Distance(a, AV.Flat(t.Cell)) < 1f ? a + Vector3.forward * 10f : AV.Flat(t.Cell);
                        Aircraft.DrawFlybyPreview(map, a, b, kind, false, plane);
                    },
                    t => t.Cell.InBounds(map),
                    actionWhenFinished: () =>
                    {
                        if (!dirPicked && pendingFlybys.Contains(entry))
                            SpawnFlybyFallbackLoiter(entry, "已取消掠过航线，飞机从边缘切入空域盘旋。");
                    });
            },
            null,
            t => t.Cell.InBounds(map),
            actionWhenFinished: () =>
            {
                if (!targetPicked && pendingFlybys.Contains(entry))
                    SpawnFlybyFallbackLoiter(entry, "已取消掠过攻击，飞机从边缘切入空域盘旋。");
            });
    }

    private void LaunchFlybyFromEntry(PendingFlybyAircraft entry, IntVec3 startCell, IntVec3 endCell, AttackKind kind, bool isAirdrop, Thing lockedMissileTarget, bool airdropItems = false)
    {
        Aircraft plane = entry.Plane;
        if (plane == null) { pendingFlybys.Remove(entry); return; }
        entry.contents.Remove(plane);
        pendingFlybys.Remove(entry);

        Vector3 a = AV.Flat(startCell), b = AV.Flat(endCell);
        Vector3 dir = (b - a).normalized;
        float heading = dir.AngleFlat();
        Vector3 entryPos = Aircraft.ComputeEdgeIntersection(map, a, -dir, 6f);
        IntVec3 spawnCell = Aircraft.ClampSpawnCell(map, plane, entryPos);

        plane.State = FlightState.Parked;
        plane.worldDeparture = false;
        plane.worldDestination = PlanetTile.Invalid;
        plane.route.Clear();
        plane.CancelAttack();
        GenSpawn.Spawn(plane, spawnCell, map, Rot4.FromAngleFlat(heading));
        plane.realPos = entryPos;
        plane.yaw = heading;
        plane.State = FlightState.Flying;
        plane.ResetFlightVisuals();
        plane.Refuelable.SyncGroundAccess();
        plane.BoostEngines();

        if (isAirdrop)
            plane.StartFlybyAirdrop(a, b, airdropItems);
        else if (kind is AttackKind.GroundMissile or AttackKind.ActiveMatterMissile)
            plane.StartFlybyMissilePass(kind, a, b, lockedMissileTarget);
        else
            plane.StartFlybyStrike(kind, a, b);

        CameraJumper.TryJumpAndSelect(plane);
        Messages.Message($"{plane.LabelCap}已从边缘切入执行掠过任务，完成后将自动飞离地图。", plane, MessageTypeDefOf.PositiveEvent, false);
    }

    private void SpawnFlybyFallbackLoiter(PendingFlybyAircraft entry, string message)
    {
        Aircraft plane = entry.Plane;
        if (plane == null) { pendingFlybys.Remove(entry); return; }
        entry.contents.Remove(plane);
        pendingFlybys.Remove(entry);

        WorldFlight.FindEdgeAirEntry(map, entry.originTile, map.Tile, out IntVec3 cell, out float yaw);
        plane.State = FlightState.Parked;
        plane.worldDeparture = false;
        plane.worldDestination = PlanetTile.Invalid;
        plane.route.Clear();
        plane.CancelAttack();
        GenSpawn.Spawn(plane, cell, map, Rot4.FromAngleFlat(yaw));
        plane.realPos = AV.Flat(cell);
        plane.yaw = yaw;
        plane.State = FlightState.Flying;
        plane.Loiter();
        plane.BoostEngines();
        plane.ResetFlightVisuals();
        plane.Refuelable.SyncGroundAccess();
        CameraJumper.TryJumpAndSelect(plane);
        if (!string.IsNullOrEmpty(message))
            Messages.Message(message, plane, MessageTypeDefOf.NeutralEvent, false);
    }

    private void CleanupPendingFlybysOnMapRemoved()
    {
        if (pendingFlybys == null) return;
        foreach (PendingFlybyAircraft entry in pendingFlybys)
        {
            if (entry == null) continue;
            foreach (Aircraft plane in entry.contents.OfType<Aircraft>().ToList())
            {
                entry.contents.Remove(plane);
                // Return safely to world map if the map vanishes before targeting finishes.
                PlanetTile fallbackTile = entry.returnTile.Valid ? entry.returnTile : (plane.returnBaseTile.Valid ? plane.returnBaseTile : map.Tile);
                WorldFlight.ReturnToWorldDock(plane, fallbackTile);
            }
        }
        pendingFlybys.Clear();
    }

    private void ExposePendingFlybys()
    {
        Scribe_Collections.Look(ref pendingFlybys, "ravPendingFlybys", LookMode.Deep, map);
        if (Scribe.mode == LoadSaveMode.PostLoadInit) pendingFlybys ??= new();
    }
}

public partial class Aircraft
{
    public bool flybyActive;
    public bool flybyExiting;
    public bool worldExiting;
    public bool worldExitForceLand;
    public List<Vector3> flybyExitPath = new();
    public int flybyExitIndex;

    public static IntVec3 ClampSpawnCell(Map map, Aircraft plane, Vector3 pos)
    {
        int halfSize = Mathf.Max(plane.def.size.x, plane.def.size.z) / 2 + 1;
        IntVec3 cell = pos.ToIntVec3();
        cell.x = Mathf.Clamp(cell.x, halfSize, Math.Max(halfSize, map.Size.x - 1 - halfSize));
        cell.z = Mathf.Clamp(cell.z, halfSize, Math.Max(halfSize, map.Size.z - 1 - halfSize));
        return cell;
    }

    public static Vector3 ComputeEdgeIntersection(Map map, Vector3 origin, Vector3 dir, float outsidePadding = 6f)
    {
        float minX = -outsidePadding, maxX = map.Size.x + outsidePadding;
        float minZ = -outsidePadding, maxZ = map.Size.z + outsidePadding;
        float dist = 100000f;
        if (dir.x > 0.0001f) dist = Math.Min(dist, (maxX - origin.x) / dir.x);
        if (dir.x < -0.0001f) dist = Math.Min(dist, (minX - origin.x) / dir.x);
        if (dir.z > 0.0001f) dist = Math.Min(dist, (maxZ - origin.z) / dir.z);
        if (dir.z < -0.0001f) dist = Math.Min(dist, (minZ - origin.z) / dir.z);
        if (dist > 50000f || dist < 0f) dist = 0f;
        return origin + dir * dist;
    }

    public static List<Vector3> ComputeFlybyExitPath(Map map, Vector3 exitStart, float heading)
    {
        Vector3 dir = AV.Dir(heading);
        Vector3 straightEnd = ComputeEdgeIntersection(map, exitStart, dir, 6f);
        float straightLen = AV.Distance(exitStart, straightEnd);

        // Compare straight egress against smooth shortest turn toward the nearest map edge.
        List<Vector3> bestPath = new() { straightEnd };
        float bestLen = straightLen;

        var edgeCandidates = new (Vector3 innerPoint, float outwardYaw, Vector3 outDir)[]
        {
            (new Vector3(Mathf.Clamp(exitStart.x, 10f, map.Size.x - 11f), 0f, map.Size.z - 8f), 0f, Vector3.forward),
            (new Vector3(map.Size.x - 8f, 0f, Mathf.Clamp(exitStart.z, 10f, map.Size.z - 11f)), 90f, Vector3.right),
            (new Vector3(Mathf.Clamp(exitStart.x, 10f, map.Size.x - 11f), 0f, 8f), 180f, Vector3.back),
            (new Vector3(8f, 0f, Mathf.Clamp(exitStart.z, 10f, map.Size.z - 11f)), 270f, Vector3.left)
        };

        if (AV.SafeAir(exitStart.ToIntVec3(), map, 6))
        {
            foreach (var cand in edgeCandidates)
            {
                if (Mathf.Abs(Mathf.DeltaAngle(heading, cand.outwardYaw)) < 25f) continue;
                List<Vector3> turnPath = AttackApproach.Plan(exitStart, heading, cand.innerPoint, cand.outwardYaw, map, radius: 10f, safeMargin: 4);
                if (turnPath == null || turnPath.Count == 0) continue;
                Vector3 finalOut = ComputeEdgeIntersection(map, cand.innerPoint, cand.outDir, 6f);
                turnPath.Add(finalOut);
                float len = AttackApproach.Length(exitStart, turnPath);
                if (len < straightLen * 0.72f && len < bestLen)
                {
                    bestLen = len;
                    bestPath = turnPath;
                }
            }
        }
        return bestPath;
    }

    public static void DrawFlybyPreview(Map map, Vector3 a, Vector3 b, AttackKind kind, bool isAirdrop, Aircraft plane)
    {
        if (AV.Distance(a, b) < 0.5f) return;
        Vector3 dir = (b - a).normalized;
        float heading = dir.AngleFlat();
        Vector3 entry = ComputeEdgeIntersection(map, a, -dir, 2f);
        AV.Line(entry, a, SimpleColor.Cyan);

        if (isAirdrop)
        {
            AV.Line(a, b, SimpleColor.Yellow);
            GenDraw.DrawRadiusRing(b.ToIntVec3(), 5f);
        }
        else if (kind is AttackKind.GroundMissile or AttackKind.ActiveMatterMissile)
        {
            DrawSingleImpactPreview(kind, a.ToIntVec3());
            AV.Line(a, b, SimpleColor.Red);
        }
        else
        {
            DrawAttackPreview(kind, a, b, plane.PlanImpacts(kind, a, b));
        }

        Vector3 exitAnchor = kind is AttackKind.GroundMissile or AttackKind.ActiveMatterMissile ? a : b;
        List<Vector3> exitPath = ComputeFlybyExitPath(map, exitAnchor, heading);
        Vector3 prev = exitAnchor;
        for (int i = 0; i < exitPath.Count; i++)
        {
            AV.Line(prev, exitPath[i], SimpleColor.Green);
            prev = exitPath[i];
        }
    }

    public void StartFlybyStrike(AttackKind kind, Vector3 a, Vector3 b)
    {
        Vector3 dir = (b - a).normalized;
        Vector3 runStart = Ordnance.IsBomb(kind) ? a : a - dir * ForwardLead;
        Vector3 runEnd = Ordnance.IsBomb(kind) ? b : b - dir * (Heavy ? 8 : 4);
        CancelAttack(); ReleaseReservations(); landingRequested = false; pendingLanding = false; loitering = false;
        flybyActive = true; flybyExiting = false; flybyExitPath.Clear(); flybyExitIndex = 0;
        attack = kind; attackStart = a; attackEnd = b; attackExit = b + dir * 10f;
        attackRunStart = runStart; attackRunEnd = runEnd; attackGeometryVersion = 1;
        attackPhase = AttackPhase.Approach;
        plannedImpacts = PlanImpacts(kind, a, b); shotsRemaining = plannedImpacts.Count; shotIndex = 0;
        SetRoute(new[] { runStart });
        exactMoveRoute = true;
    }

    public void StartFlybyMissilePass(AttackKind kind, Vector3 targetPos, Vector3 dirEnd, Thing locked)
    {
        Vector3 dir = (dirEnd - targetPos).normalized;
        float releaseLead = Mathf.Clamp(Mathf.Min(Map.Size.x, Map.Size.z) * 0.25f, 24f, 52f);
        Vector3 launchPoint = targetPos - dir * releaseLead;
        CancelAttack(); ReleaseReservations(); landingRequested = false; pendingLanding = false; loitering = false;
        flybyActive = true; flybyExiting = false; flybyExitPath.Clear(); flybyExitIndex = 0;
        attack = kind; attackStart = launchPoint; attackEnd = targetPos; lockedTarget = locked; requiresTarget = kind == AttackKind.GroundMissile;
        attacking = true; attackPhase = AttackPhase.Target;
        shotsRemaining = Math.Min(CommandShots(kind), Ammo(kind));
        plannedImpacts = Enumerable.Repeat(targetPos, shotsRemaining).ToList();
        shotIndex = 0; nextShot = Find.TickManager.TicksGame;
    }

    public void BeginWorldExit(PlanetTile destinationTile, bool forceLand = false)
    {
        if (!Spawned || Map == null || !destinationTile.Valid) return;
        CancelAttack(); CancelPlayerAirdrop(); ReleaseReservations();
        landingRequested = false; pendingLanding = false; loitering = false;
        flybyActive = false; flybyExiting = false;
        worldDestination = destinationTile;
        worldDeparture = true;
        worldExiting = true;
        worldExitForceLand = forceLand;
        route.Clear(); routeIndex = 0; exactMoveRoute = false;
        flybyExitPath = ComputeFlybyExitPath(Map, realPos, yaw);
        flybyExitIndex = 0;
        BoostEngines();
    }

    public void CancelWorldExit()
    {
        worldExiting = false;
        worldExitForceLand = false;
        worldDeparture = false;
        worldDestination = PlanetTile.Invalid;
    }

    public void BeginFlybyExit()
    {
        CancelAttack(); ReleaseReservations();
        flybyActive = true; flybyExiting = true; worldExiting = false;
        loitering = false; route.Clear(); routeIndex = 0;
        flybyExitPath = ComputeFlybyExitPath(Map, realPos, yaw);
        flybyExitIndex = 0;
        BoostEngines();
    }

    private void TickFlybyExit()
    {
        if (flybyExitPath == null || flybyExitIndex >= flybyExitPath.Count)
        {
            CompleteFlybyDeparture();
            return;
        }
        float remaining = (Speed * 1.15f) / 60f;
        while (flybyExitIndex < flybyExitPath.Count && remaining > 0.0001f)
        {
            Vector3 target = flybyExitPath[flybyExitIndex];
            float dist = AV.Distance(realPos, target);
            if (dist > 0.001f) yaw = (target - realPos).AngleFlat();
            float move = Math.Min(dist, remaining);
            realPos = Vector3.MoveTowards(realPos, target, move);
            remaining -= move;
            if (dist <= move + 0.001f) flybyExitIndex++;
            else break;
        }
        SetPositionSafely();
        if (flybyExitIndex >= flybyExitPath.Count || realPos.x <= -3f || realPos.z <= -3f || realPos.x >= Map.Size.x + 3f || realPos.z >= Map.Size.z + 3f)
            CompleteFlybyDeparture();
    }

    private void CompleteFlybyDeparture()
    {
        bool wasWorldExit = worldExiting;
        bool forceLand = worldExitForceLand;
        flybyActive = false; flybyExiting = false; worldExiting = false; worldExitForceLand = false;
        flybyExitPath.Clear(); flybyExitIndex = 0;
        if (!Spawned) return;

        if (wasWorldExit && worldDestination.Valid)
        {
            WorldFlight.Depart(this, forceLand: forceLand);
            if (!Spawned) return;
        }
        else
        {
            Map source = returnBaseTile.Valid ? Current.Game.FindMap(returnBaseTile) : homePad?.Map;
            if (source != null && source != Map)
            {
                int distance = Mathf.CeilToInt(Find.WorldGrid.ApproxDistanceInTiles(Map.Tile, source.Tile));
                if (distance <= Range && fuel >= WorldFlight.FuelCost(this, distance) + 2)
                {
                    worldDestination = source.Tile; worldDeparture = true;
                    WorldFlight.Depart(this, forceLand: true);
                    if (!Spawned) return;
                }
            }
        }
        // Fallback: safely park as a docked world flight on current tile so the aircraft is never lost.
        PlanetTile tile = Map.Tile;
        ReleaseReservations(); transferInProgress = true;
        Cargo.TryRemoveLord(Map); Cargo.groupID = -1; Cargo.leftToLoad?.Clear();
        DeSpawn(); transferInProgress = false;
        WorldFlight.ReturnToWorldDock(this, tile);
        Messages.Message($"{LabelCap}已飞离空域并进入世界地图驻留（燃料不足以直飞目的地或目的地不可用）。", MessageTypeDefOf.CautionInput, false);
    }

    private void ExposeFlyby()
    {
        Scribe_Values.Look(ref flybyActive, "ravFlybyActive");
        Scribe_Values.Look(ref flybyExiting, "ravFlybyExiting");
        Scribe_Values.Look(ref worldExiting, "ravWorldExiting");
        Scribe_Values.Look(ref worldExitForceLand, "ravWorldExitForceLand");
        Scribe_Collections.Look(ref flybyExitPath, "ravFlybyExitPath", LookMode.Value);
        Scribe_Values.Look(ref flybyExitIndex, "ravFlybyExitIndex");
        if (Scribe.mode == LoadSaveMode.PostLoadInit) flybyExitPath ??= new();
    }
}
