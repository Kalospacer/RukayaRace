using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RukayaAviation;

public class WorldFlight : WorldObject, IThingHolder
{
    public ThingOwner<Thing> contents;
    public PlanetTile origin, destination;
    public int ticksLeft, totalTicks;
    public int retryTicks;
    public bool arrivalQueued;
    public bool firstArrival;
    public bool docked;
    public bool forceLandOnArrival;
    public Settlement dockSettlement;
    public PlanetTile returnTile = PlanetTile.Invalid;

    public ArrivalMode EffectiveFlightArrivalMode => forceLandOnArrival ? ArrivalMode.Land : (Plane?.EffectiveArrivalMode ?? ArrivalMode.Land);
    private string cachedVisualTexPath;
    private Material cachedMaterial;
    private Texture2D cachedExpandingIcon;
    private Material cachedExpandingMaterial;
    private static readonly MaterialPropertyBlock FlightPropertyBlock = new();
    public Aircraft Plane
    {
        get
        {
            if (contents == null || contents.Count == 0) return null;
            if (contents[0] is Aircraft first) return first;
            for (int i = 1; i < contents.Count; i++)
                if (contents[i] is Aircraft a) return a;
            return null;
        }
    }
    public WorldFlight() { contents = new ThingOwner<Thing>(this); }
    protected override int UpdateRateTicks => 1;
    private void RefreshVisualCache(Aircraft plane)
    {
        string texPath = plane.BodyTexPath;
        if (cachedVisualTexPath == texPath) return;
        cachedVisualTexPath = texPath;
        cachedMaterial = MaterialPool.MatFrom(texPath, def.shader?.Shader ?? ShaderDatabase.WorldOverlayTransparentLit, 3550);
        cachedExpandingIcon = AV.Icon(texPath);
        cachedExpandingMaterial = def.expandingShader == null ? null : MaterialPool.MatFrom(new MaterialRequest
        {
            mainTex = cachedExpandingIcon, shader = def.expandingShader.Shader,
            color = Color.white, maskTex = def.ExpandingIconTextureMask
        });
    }
    // Resolve from this flight's cargo; the shared WorldObjectDef is also used by
    // other aircraft and must not be changed, including during save loading.
    public override Material Material { get { if (Plane is Aircraft p) { RefreshVisualCache(p); return cachedMaterial; } return base.Material; } }
    public override Texture2D ExpandingIcon { get { if (Plane is Aircraft p) { RefreshVisualCache(p); return cachedExpandingIcon; } return base.ExpandingIcon; } }
    public override Material ExpandingMaterial { get { if (Plane is Aircraft p) { RefreshVisualCache(p); return cachedExpandingMaterial; } return base.ExpandingMaterial; } }
    private float TravelProgress => totalTicks > 0 ? Mathf.Clamp01(1f - (float)ticksLeft / totalTicks) : 1f;
    private Vector3 StartPos => Find.WorldGrid.GetTileCenter(origin);
    private Vector3 EndPos => Find.WorldGrid.GetTileCenter(destination);

    public override string Label => Plane?.LabelCap + (docked ? dockSettlement != null ? "（驻留据点）" : "（驻留）" : "（飞行中）");
    public override Vector3 DrawPos => docked ? Find.WorldGrid.GetTileCenter(Tile) : Vector3.Slerp(StartPos, EndPos, TravelProgress);
    public override bool ExpandingIconFlipHorizontal => false;
    public override float ExpandingIconRotation
    {
        get
        {
            if (docked || !origin.Valid || !destination.Valid || origin == destination) return 0f;
            float pct = TravelProgress;
            Vector3 cur = Vector3.Slerp(StartPos, EndPos, pct);
            Vector3 next = pct < 0.98f ? Vector3.Slerp(StartPos, EndPos, Mathf.Min(1f, pct + 0.02f)) : EndPos;
            Vector2 a = GenWorldUI.WorldToUIPosition(cur);
            Vector2 b = GenWorldUI.WorldToUIPosition(next);
            if ((b - a).sqrMagnitude < 0.0001f)
            {
                a = GenWorldUI.WorldToUIPosition(StartPos);
                b = GenWorldUI.WorldToUIPosition(EndPos);
            }
            if ((b - a).sqrMagnitude < 0.0001f) return 0f;
            float angle = Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg;
            if (angle > 180f) angle -= 180f;
            return angle + 90f;
        }
    }

    public override void Draw()
    {
        Material mat = Material;
        if (mat == null || !Tile.Valid || Tile.LayerDef.isSpace) return;
        float averageTileSize = Tile.Layer.AverageTileSize;
        float rawTransitionPct = ExpandableWorldObjectsUtility.RawTransitionPct;
        float altOffset = DrawAltitude + Rand.RangeSeeded(0f, 0.01f, ID) + def.drawAltitudeOffset;
        Vector3 pos = DrawPos;
        Vector3 normal = pos.normalized;

        Vector3 tangent;
        if (!docked && destination.Valid && origin != destination)
        {
            float pct = TravelProgress;
            Vector3 ahead = pct < 0.98f ? Vector3.Slerp(StartPos, EndPos, Mathf.Min(1f, pct + 0.02f)) : EndPos;
            tangent = Vector3.ProjectOnPlane(ahead - pos, normal);
        }
        else
        {
            tangent = Vector3.ProjectOnPlane(Vector3.up, normal);
        }
        if (tangent.sqrMagnitude < 1e-6f) tangent = Vector3.ProjectOnPlane(Vector3.forward, normal);
        Quaternion q = Quaternion.LookRotation(tangent.normalized, normal);

        float scaleFactor = Plane?.IsTransport == true ? 1.55f : 1.35f;
        float size = scaleFactor * averageTileSize;
        Matrix4x4 matrix = Matrix4x4.TRS(pos + normal * altOffset, q, new Vector3(size, 1f, size));

        if (def.expandingIcon && rawTransitionPct > 0f && !ExpandableWorldObjectsUtility.HiddenByRules(this))
        {
            Color color = mat.color;
            float alpha = 1f - rawTransitionPct;
            if (alpha <= 0.001f) return;
            FlightPropertyBlock.SetColor(ShaderPropertyIDs.Color, new Color(color.r, color.g, color.b, color.a * alpha));
            Graphics.DrawMesh(MeshPool.plane10, matrix, mat, WorldCameraManager.WorldLayer, null, 0, FlightPropertyBlock);
        }
        else
        {
            Graphics.DrawMesh(MeshPool.plane10, matrix, mat, WorldCameraManager.WorldLayer);
        }
    }

    public override void DrawExtraSelectionOverlays()
    {
        base.DrawExtraSelectionOverlays();
        if (docked || !destination.Valid || !Tile.Valid) return;
        Vector3 cur = DrawPos;
        Vector3 end = EndPos;
        if ((end - cur).sqrMagnitude < 0.0001f) return;
        const int segments = 20;
        Vector3 prev = cur + cur.normalized * 0.05f;
        for (int i = 1; i <= segments; i++)
        {
            Vector3 p = Vector3.Slerp(cur, end, (float)i / segments);
            Vector3 lifted = p + p.normalized * 0.05f;
            GenDraw.DrawWorldLineBetween(prev, lifted, 1.15f);
            prev = lifted;
        }
        WorldRendererUtility.DrawQuadTangentialToPlanet(end, 0.8f * Tile.Layer.AverageTileSize, 0.05f, WorldMaterials.CurTargetingMat);
    }
    public ThingOwner GetDirectlyHeldThings() => contents;
    public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, contents);

    public static void Choose(Aircraft plane)
    {
        if ((plane.State == FlightState.Flying ? plane.PayloadError() : plane.FlightError()) is string error) { AV.Say(error); return; }
        CameraJumper.TryJump(CameraJumper.GetWorldTarget(plane));
        Find.WorldTargeter.BeginTargeting(t =>
        {
            if (!t.Tile.Valid || t.Tile.Layer != plane.Map.Tile.Layer || t.Tile == plane.Map.Tile) { AV.Say("请选择同一星球表面的其他地块。"); return false; }
            int distance = Mathf.CeilToInt(Find.WorldGrid.ApproxDistanceInTiles(plane.Map.Tile, t.Tile));
            if (distance > plane.Range || plane.fuel < FuelCost(plane, distance) + (plane.State == FlightState.Parked ? plane.TakeoffFuelCost + 3 : 0)) { AV.Say("超出航程或燃料不足。"); return false; }
            Map existing = Current.Game.FindMap(t.Tile);
            MapParent targetParent = Find.WorldObjects.MapParentAt(t.Tile);
            if (Find.World.Impassable(t.Tile) && existing == null && targetParent == null) { AV.Say("不能在海洋或不可通行地块降落。"); return false; }
            if (!CanEnterDestination(plane, t.Tile, out string enterError)) { AV.Say(enterError); return false; }
            if (plane.EffectiveArrivalMode == ArrivalMode.Land && existing?.IsPlayerHome == true && FindArrival(existing, plane, out _, out _, out string landErr, out IntVec3 blocked) == false)
            {
                // Still allow departing toward home base; aircraft will orbit safely and wait for clearance if blocked on arrival.
                AV.SayAt($"提示：目的地机场当前受阻（{landErr}），抵达后将在空域盘旋等待。", existing, blocked, MessageTypeDefOf.CautionInput);
            }
            plane.worldDestination = t.Tile; plane.worldDeparture = true; plane.worldExitForceLand = false;
            if (plane.State == FlightState.Flying)
            {
                plane.BeginWorldExit(t.Tile, forceLand: false);
                Messages.Message($"{plane.LabelCap}正在飞离空域前往目标地块。", plane, MessageTypeDefOf.NeutralEvent, false);
                return true;
            }
            if (!plane.BeginTakeoff()) { plane.worldDeparture = false; return false; }
            return true;
        }, true, closeWorldTabWhenFinished: true, extraLabelGetter: t =>
        {
            if (!t.Tile.Valid) return "选择目的地";
            int d = Mathf.CeilToInt(Find.WorldGrid.ApproxDistanceInTiles(plane.Map.Tile, t.Tile));
            return $"距离 {d}/{plane.Range}  ·  燃料 {FuelCost(plane, d) + (plane.State == FlightState.Parked ? plane.TakeoffFuelCost : 0):F0}  ·  航时 {plane.WorldTravelTicks(d).ToStringTicksToPeriod()}";
        });
    }
    public static float FuelCost(Aircraft plane, int distance) => 5 + distance * (plane.Heavy ? 1.8f : 2.8f);
    private static bool CanEnterDestination(Aircraft plane, PlanetTile tile, out string failReason)
    {
        failReason = null;
        if (Current.Game.FindMap(tile) != null) return true;
        MapParent mp = Find.WorldObjects.MapParentAt(tile);
        if (mp == null) return true;
        if (mp is Settlement settlement)
        {
            if (settlement.Faction == Faction.OfPlayer) return true;
            if (settlement.Faction != null && !settlement.Faction.HostileTo(plane.Faction))
            {
                FloatMenuAcceptanceReport visitReport = TransportersArrivalAction_VisitSettlement.CanVisit(new IThingHolder[] { plane.Cargo }, settlement);
                if (!visitReport.Accepted)
                {
                    failReason = !string.IsNullOrEmpty(visitReport.FailMessage) ? visitReport.FailMessage : "该据点当前无法访问。";
                    return false;
                }
                return true;
            }
            FloatMenuAcceptanceReport atkReport = TransportersArrivalAction_AttackSettlement.CanAttack(new IThingHolder[] { plane.Cargo }, settlement);
            if (!atkReport.Accepted)
            {
                failReason = !string.IsNullOrEmpty(atkReport.FailMessage) ? atkReport.FailMessage : "该据点当前无法进攻。";
                return false;
            }
            return true;
        }
        if (mp is Site site)
        {
            FloatMenuAcceptanceReport report = TransportersArrivalAction_VisitSite.CanVisit(new IThingHolder[] { plane.Cargo }, site);
            if (!report.Accepted)
            {
                failReason = !string.IsNullOrEmpty(report.FailMessage) ? report.FailMessage : "任务地点当前无法进入。";
                return false;
            }
            return true;
        }
        if (mp is DestroyedSettlement) return true;
        if (mp.EnterCooldownBlocksEntering())
        {
            failReason = "MessageEnterCooldownBlocksEntering".Translate(mp.EnterCooldownTicksLeft().ToStringTicksToPeriod());
            return false;
        }
        return true;
    }

    private static bool CanGenerateMapFor(MapParent mp)
    {
        if (mp == null || mp is DestroyedSettlement) return false;
        if (mp is Site || mp is Settlement) return true;
        return mp.MapGeneratorDef != null;
    }

    public static void ReturnToWorldDock(Aircraft plane, PlanetTile tile)
    {
        if (plane == null || !tile.Valid) return;
        WorldFlight flight = (WorldFlight)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("RAV_Flight"));
        flight.origin = tile;
        flight.destination = tile;
        flight.Tile = tile;
        flight.SetFaction(plane.Faction);
        flight.returnTile = plane.returnBaseTile.Valid ? plane.returnBaseTile : tile;
        flight.docked = true;
        flight.ticksLeft = flight.totalTicks = 0;
        flight.contents.TryAdd(plane);
        Find.WorldObjects.Add(flight);
        CameraJumper.TryJumpAndSelect(flight);
    }

    public static void FindEdgeAirEntry(Map map, PlanetTile originTile, PlanetTile destTile, out IntVec3 cell, out float yaw)
    {
        int edge = 0; // 0=West, 1=East, 2=South, 3=North
        if (originTile.Valid && destTile.Valid && originTile != destTile)
        {
            Vector3 from = Find.WorldGrid.GetTileCenter(originTile);
            Vector3 to = Find.WorldGrid.GetTileCenter(destTile);
            Vector3 delta = to - from;
            if (Mathf.Abs(delta.x) >= Mathf.Abs(delta.y))
                edge = delta.x >= 0f ? 0 : 1;
            else
                edge = delta.y >= 0f ? 2 : 3;
        }
        else
        {
            edge = Rand.RangeInclusive(0, 3);
        }
        int inset = Math.Min(26, Math.Max(16, Math.Min(map.Size.x, map.Size.z) / 8));
        cell = edge switch
        {
            0 => new IntVec3(inset, 0, map.Center.z),
            1 => new IntVec3(map.Size.x - 1 - inset, 0, map.Center.z),
            2 => new IntVec3(map.Center.x, 0, inset),
            _ => new IntVec3(map.Center.x, 0, map.Size.z - 1 - inset)
        };
        yaw = edge switch { 0 => 90f, 1 => 270f, 2 => 0f, _ => 180f };
    }

    private void StayOnWorld(Settlement settlement = null)
    {
        docked = true; dockSettlement = settlement; Tile = destination; ticksLeft = 0; forceLandOnArrival = false;
        Plane.worldDeparture = false; Plane.worldDestination = PlanetTile.Invalid;
        CameraJumper.TryJumpAndSelect(this);
        Messages.Message(settlement != null ? "飞机已抵达据点。" : "飞机已抵达，在世界地图驻留。", MessageTypeDefOf.PositiveEvent, false);
    }
    public static void Depart(Aircraft plane, bool forceLand = false)
    {
        if (!plane.worldDestination.Valid) { plane.worldDeparture = false; return; }
        Map sourceMap = plane.Map; int distance = Mathf.CeilToInt(Find.WorldGrid.ApproxDistanceInTiles(sourceMap.Tile, plane.worldDestination));
        float cost = FuelCost(plane, distance);
        if (plane.fuel < cost) { plane.worldDeparture = false; AV.Say("燃料不足，取消世界地图出发。"); return; }
        WorldFlight flight = (WorldFlight)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("RAV_Flight"));
        flight.origin = sourceMap.Tile; flight.destination = plane.worldDestination; flight.Tile = flight.origin; flight.SetFaction(plane.Faction);
        flight.returnTile = sourceMap.Tile;
        flight.forceLandOnArrival = forceLand;
        flight.totalTicks = flight.ticksLeft = plane.WorldTravelTicks(distance);
        if (!plane.returnBaseTile.Valid || sourceMap.IsPlayerHome) plane.returnBaseTile = sourceMap.Tile;
        flight.firstArrival = Current.Game.FindMap(flight.destination) == null;
        plane.fuel -= cost; plane.ReleaseReservations(); plane.transferInProgress = true;
        // Vanilla CleanUpLoadingVars ejects the entire container. Finish only the loading job here.
        plane.Cargo.TryRemoveLord(sourceMap); plane.Cargo.groupID = -1; plane.Cargo.leftToLoad?.Clear();
        plane.DeSpawn(); plane.transferInProgress = false;
        flight.contents.TryAdd(plane); Find.WorldObjects.Add(flight);
        Messages.Message("飞机已进入世界地图航线。", MessageTypeDefOf.NeutralEvent, false);
    }
    protected override void TickInterval(int delta)
    {
        base.TickInterval(delta);
        if (Plane == null) return;
        Plane.Cargo.innerContainer.DoTick();
        if (docked) return;
        if (arrivalQueued) return;
        if (retryTicks > 0) { retryTicks -= delta; return; }
        ticksLeft = Math.Max(0, ticksLeft - delta);
        if (ticksLeft > 0) return;
        arrivalQueued = true;
        LongEventHandler.QueueLongEvent(() =>
        {
            try { Arrive(); }
            catch (Exception e) { Log.Error("[Rukaya Aviation] Arrival retained in world object: " + e); }
            finally { arrivalQueued = false; }
        }, "GeneratingMap", false, null);
        retryTicks = 600; // Occupied destination: keep aircraft and payload safely in holding orbit.
    }
    private static IntVec3 FindClosestCell(Map map, Predicate<IntVec3> validator)
    {
        IntVec3 center = map.Center;
        if (validator(center)) return center;
        int maxRadius = Mathf.CeilToInt(Mathf.Sqrt(map.Size.x * map.Size.x + map.Size.z * map.Size.z) * 0.5f);
        int radialLimit = Math.Min(GenRadial.MaxRadialPatternRadius > 0 ? (int)GenRadial.MaxRadialPatternRadius : 56, maxRadius);
        int count = GenRadial.NumCellsInRadius(radialLimit);
        for (int i = 1; i < count; i++)
        {
            IntVec3 c = center + GenRadial.RadialPattern[i];
            if (c.InBounds(map) && validator(c)) return c;
        }
        IntVec3 best = IntVec3.Invalid;
        int bestDistSq = int.MaxValue;
        foreach (IntVec3 c in map.AllCells)
        {
            int d = c.DistanceToSquared(center);
            if (d < bestDistSq && validator(c)) { bestDistSq = d; best = c; }
        }
        return best;
    }

    public void Arrive()
    {
        Aircraft plane = Plane; if (plane == null) return;
        if (!plane.returnBaseTile.Valid) plane.returnBaseTile = returnTile.Valid ? returnTile : origin;
        Settlement settlement = Find.WorldObjects.SettlementAt(destination);
        if (settlement != null && settlement.Faction != null && !settlement.Faction.IsPlayer
            && !settlement.Faction.HostileTo(plane.Faction) && (bool)TransportersArrivalAction_VisitSettlement.CanVisit(new IThingHolder[] { plane.Cargo }, settlement))
        {
            StayOnWorld(settlement);
            return;
        }
        Map map = Current.Game.FindMap(destination);
        MapParent mapParent = Find.WorldObjects.MapParentAt(destination);
        if (map == null)
        {
            if (mapParent == null || !CanGenerateMapFor(mapParent)) { StayOnWorld(); return; }
            if (!CanEnterDestination(plane, destination, out string enterFail))
            {
                if (!string.IsNullOrEmpty(enterFail)) AV.Say(enterFail);
                StayOnWorld();
                return;
            }
            if (mapParent is Settlement enemySettlement && enemySettlement.Faction != Faction.OfPlayer)
            {
                map = GetOrGenerateMapUtility.GetOrGenerateMap(enemySettlement.Tile, null);
                if (map != null)
                {
                    TaggedString letterLabel = "LetterLabelCaravanEnteredEnemyBase".Translate();
                    TaggedString letterText = "LetterTransportPodsLandedInEnemyBase".Translate(enemySettlement.Label).CapitalizeFirst();
                    SettlementUtility.AffectRelationsOnAttacked(enemySettlement, ref letterText);
                    Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                    PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter(map.mapPawns.AllPawns, ref letterLabel, ref letterText, "LetterRelatedPawnsInMapWherePlayerLanded".Translate(Faction.OfPlayer.def.pawnsPlural), informEvenIfSeenBefore: true);
                    Find.LetterStack.ReceiveLetter(letterLabel, letterText, LetterDefOf.NeutralEvent, new TargetInfo(map.Center, map), enemySettlement.Faction);
                }
            }
            else if (mapParent is Site site)
            {
                map = GetOrGenerateMapUtility.GetOrGenerateMap(site.Tile, site.PreferredMapSize, null);
                if (map != null)
                {
                    Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                    PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter_Send(map.mapPawns.AllPawns, "LetterRelatedPawnsInMapWherePlayerLanded".Translate(Faction.OfPlayer.def.pawnsPlural), LetterDefOf.NeutralEvent, informEvenIfSeenBefore: true);
                    if (site.Faction != null && site.Faction != Faction.OfPlayer && site.MainSitePartDef?.considerEnteringAsAttack == true)
                        Faction.OfPlayer.TryAffectGoodwillWith(site.Faction, Faction.OfPlayer.GoodwillToMakeHostile(site.Faction), canSendMessage: true, canSendHostilityLetter: true, HistoryEventDefOf.AttackedSettlement);
                }
            }
            else
            {
                map = GetOrGenerateMapUtility.GetOrGenerateMap(mapParent.Tile, null);
                if (map != null)
                {
                    Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                    PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter_Send(map.mapPawns.AllPawns, "LetterRelatedPawnsInMapWherePlayerLanded".Translate(Faction.OfPlayer.def.pawnsPlural), LetterDefOf.NeutralEvent, informEvenIfSeenBefore: true);
                }
            }
        }
        if (map == null) return;

        ArrivalMode mode = EffectiveFlightArrivalMode;
        if (mode == ArrivalMode.Flyby && !map.IsPlayerHome)
        {
            contents.Remove(plane);
            plane.worldDeparture = false; plane.worldDestination = PlanetTile.Invalid;
            plane.route.Clear(); plane.CancelAttack();
            map.GetComponent<AirportMap>().QueueFlybyArrival(plane, origin, returnTile.Valid ? returnTile : origin);
            Current.Game.CurrentMap = map;
            CameraJumper.TryHideWorld();
            CameraJumper.TryJump(new GlobalTargetInfo(map.Center, map));
            Destroy();
            return;
        }

        ParkingPad pad = null; RunwayZone runway = null; IntVec3 pos = IntVec3.Invalid;
        float entryYaw = 0f;
        bool reverseLanding = false;
        bool fallbackOrbitWait = false;
        string fallbackReason = null;
        IntVec3 fallbackBlocked = IntVec3.Invalid;

        if (mode != ArrivalMode.Land)
        {
            FindEdgeAirEntry(map, origin, destination, out pos, out entryYaw);
        }
        else if (map.IsPlayerHome)
        {
            if (FindArrival(map, plane, out pad, out runway, out reverseLanding, out fallbackReason, out fallbackBlocked))
            {
                pos = plane.Heavy ? (reverseLanding ? runway.LandingEnd : runway.LandingStart) : pad.Position;
            }
            else
            {
                // Fallback: enter home airspace along the edge and orbit while waiting for clearance.
                fallbackOrbitWait = true;
                FindEdgeAirEntry(map, origin, destination, out pos, out entryYaw);
            }
        }
        else
        {
            pos = FindClosestCell(map, c => AV.SafeAir(c, map, 24) && AV.Clear(c, map, plane.Clearance));
            if (!pos.IsValid || !AV.Clear(pos, map, plane.Clearance)) return;
        }

        contents.Remove(plane); plane.State = FlightState.Parked; plane.worldDeparture = false; plane.worldDestination = PlanetTile.Invalid;
        plane.route.Clear(); plane.CancelAttack();
        GenSpawn.Spawn(plane, pos, map, Rot4.North);
        if (mode != ArrivalMode.Land || fallbackOrbitWait)
        {
            plane.State = FlightState.Flying; plane.yaw = entryYaw; plane.Loiter(); plane.BoostEngines();
            if (fallbackOrbitWait)
            {
                plane.pendingLanding = true;
                plane.ResetFlightVisuals(); plane.Refuelable.SyncGroundAccess();
                Current.Game.CurrentMap = map; CameraJumper.TryJumpAndSelect(plane);
                AV.SayAt($"机场暂无法降落（{fallbackReason}），{plane.LabelCap}已进入空域盘旋等待，清除障碍后将自动降落。", map, fallbackBlocked, MessageTypeDefOf.CautionInput);
                Destroy();
                return;
            }
        }
        else if (pad != null)
        {
            pad.reserved = plane; plane.landingPad = pad; plane.activeRunway = runway; plane.landingReversedOverride = reverseLanding;
            if (runway != null) runway.reserved = plane;
            if (plane.Heavy) { plane.State = FlightState.Landing; plane.phaseTicks = 0; plane.yaw = (AV.Flat(plane.EffectiveLandingEnd) - AV.Flat(plane.EffectiveLandingStart)).AngleFlat(); }
            else { plane.taxi = null; plane.State = FlightState.Landing; plane.phaseTicks = 0; plane.yaw = pad.Heading; }
        }
        plane.ResetFlightVisuals(); plane.Refuelable.SyncGroundAccess();
        Current.Game.CurrentMap = map; CameraJumper.TryJumpAndSelect(plane);
        Messages.Message(mode != ArrivalMode.Land ? "飞机已从边缘进入目标空域。" : pad == null && plane.Heavy ? "飞机已着陆。再次起飞需要跑道。" : "飞机已抵达。", plane, MessageTypeDefOf.PositiveEvent);
        Destroy();
    }
    public static bool FindArrival(Map map, Aircraft plane, out ParkingPad pad, out RunwayZone runway)
        => FindArrival(map, plane, out pad, out runway, out _, out _, out _);

    public static bool FindArrival(Map map, Aircraft plane, out ParkingPad pad, out RunwayZone runway, out string failReason, out IntVec3 blockedCell)
        => FindArrival(map, plane, out pad, out runway, out _, out failReason, out blockedCell);

    public static bool FindArrival(Map map, Aircraft plane, out ParkingPad pad, out RunwayZone runway, out bool reverseLanding, out string failReason, out IntVec3 blockedCell)
    {
        pad = null; runway = null; reverseLanding = false;
        failReason = $"没有可用的{AV.PadSizeName(plane.RequiredPadSize)}或更大停机坪";
        blockedCell = IntVec3.Invalid;
        List<ParkingPad> pads = AV.Pads(map).Where(p => p.Faction == plane.Faction && p.Available(plane)).ToList();
        if (pads.Count == 0) return false;
        if (plane.Heavy && !map.zoneManager.AllZones.OfType<RunwayZone>().Any())
        {
            failReason = $"缺少至少 {plane.MinRunwayWidth}×{plane.MinRunwayLength} 格的跑道";
            return false;
        }
        foreach (ParkingPad p in pads)
        {
            IntVec3 padBlock = AV.FindFirstBlockedCell(p.Position, map, plane.Clearance, plane);
            if (padBlock.IsValid)
            {
                failReason = $"停机坪受阻：{AV.BlockDescription(map, padBlock, plane)}";
                blockedCell = padBlock;
                continue;
            }
            if (!plane.Heavy) { pad = p; failReason = null; blockedCell = IntVec3.Invalid; return true; }
            foreach (RunwayZone z in map.zoneManager.AllZones.OfType<RunwayZone>().OrderBy(z => z == p.runway ? 0 : 1))
            {
                string runwayError = z.Error(plane, out IntVec3 runwayBlock);
                if (runwayError != null) { failReason = runwayError; blockedCell = runwayBlock; continue; }
                if (AV.TaxiPath(map, z.LandingEnd, p.Position, plane) != null)
                { pad = p; runway = z; reverseLanding = false; failReason = null; blockedCell = IntVec3.Invalid; return true; }
                if (z.LandingStart != z.LandingEnd && AV.TaxiPath(map, z.LandingStart, p.Position, plane) != null)
                { pad = p; runway = z; reverseLanding = true; failReason = null; blockedCell = IntVec3.Invalid; return true; }
                blockedCell = AV.FindTaxiBlocker(map, z.LandingEnd, p.Position, plane);
                failReason = blockedCell.IsValid
                    ? $"跑道与停机坪间滑行受阻：{AV.BlockDescription(map, blockedCell, plane)}"
                    : $"缺少 {plane.TaxiClearance * 2 + 1} 格宽滑行通道";
            }
        }
        return false;
    }
    public bool LeaveDock(PlanetTile tile, bool forceLand = false)
    {
        Aircraft p = Plane;
        if (!tile.Valid || tile == Tile || tile.Layer != Tile.Layer) return false;
        Map map = Current.Game.FindMap(tile);
        MapParent mp = Find.WorldObjects.MapParentAt(tile);
        if (Find.World.Impassable(tile) && map == null && mp == null) { AV.Say("不能在海洋或不可通行地块降落。"); return false; }
        int distance = Mathf.CeilToInt(Find.WorldGrid.ApproxDistanceInTiles(Tile, tile));
        if (distance > p.Range || p.fuel < FuelCost(p, distance) + p.TakeoffFuelCost + 3) { AV.Say("超出航程或燃料不足。可从货舱化合燃料中加注。"); return false; }
        if (p.Cargo.MassUsage + p.MountWeight > p.TakeoffLimit) { AV.Say("货舱和挂载超过起飞重量，请通过贸易减载。"); return false; }
        if (p.PayloadError() is string payload) { AV.Say(payload); return false; }
        if (!CanEnterDestination(p, tile, out string enterFail)) { AV.Say(enterFail); return false; }
        p.fuel -= FuelCost(p, distance) + p.TakeoffFuelCost; origin = Tile; destination = tile; docked = false; dockSettlement = null;
        forceLandOnArrival = forceLand;
        ticksLeft = totalTicks = p.WorldTravelTicks(distance); retryTicks = 0;
        firstArrival = map == null; return true;
    }
    public override IEnumerable<Gizmo> GetGizmos()
    {
        foreach (Gizmo g in base.GetGizmos()) yield return g;
        if (Plane == null || Faction != Faction.OfPlayer) yield break;
        ArrivalMode curMode = EffectiveFlightArrivalMode;
        yield return AV.Button("抵达：" + Aircraft.ArrivalModeName(curMode),
            "切换抵达目标地图后的状态：降落 / 保持飞行 / 掠过攻击（进图画线打击后直接脱离返航）。返航时不会覆盖你的默认偏好。",
            () =>
            {
                if (forceLandOnArrival) { forceLandOnArrival = false; }
                else Plane.CycleArrivalMode();
            }, AviationArt.ArrivalMode);
        if (Plane.IsTransport)
        {
            yield return AV.Button(Plane.airdropIncludeItems ? "投放：乘员与物品" : "投放：仅乘员",
                "点击循环切换运输机低空投放模式：仅投放除 2 名指定机组外的全部乘员，或连同货舱内全部物品一并投放。",
                () => Plane.airdropIncludeItems = !Plane.airdropIncludeItems,
                "UI/Commands/DropCarriedPawn");
        }
        if (!docked) yield break;
        if (dockSettlement != null && dockSettlement.Spawned) yield return AV.Button("据点贸易", "与据点交易货舱物资。", () =>
        {
            Aircraft p = Plane;
            Pawn negotiator = p.Cargo.innerContainer.OfType<Pawn>().FirstOrDefault(x => x.IsFreeColonist && !x.Downed && x.CanTradeWith(dockSettlement.Faction, dockSettlement.TraderKind).Accepted);
            if (negotiator == null || !(bool)TransportersArrivalAction_Trade.CanTradeWith(new IThingHolder[] { p.Cargo }, dockSettlement)) { AV.Say("此据点或乘员当前无法交易。"); return; }
            Find.WindowStack.Add(new AircraftTradeDialog(negotiator, new AircraftTrader(p, dockSettlement)));
        }, AviationArt.Trade);
        yield return AV.Button("货舱加油", "将货舱中的化合燃料加入油箱。", () => Plane.RefuelFromCargo(), "Things/Item/Resource/Chemfuel");
        yield return AV.Button("返航", "返回原出发地并降落（不覆盖抵达模式偏好）。", () => LeaveDock(returnTile, forceLand: true), AviationArt.ReturnHome);
        yield return AV.Button("选择下一站", "选择同一星球表面的下一目的地。", () => Find.WorldTargeter.BeginTargeting(t => t.Tile.Valid && LeaveDock(t.Tile), true), AviationArt.Command("TakeoffWorld"));
    }
    public override string GetInspectString() => docked ? $"驻留：{dockSettlement?.LabelCap ?? "世界地图"}\n燃料 {Plane?.fuel:F0}；货舱 {Plane?.Cargo.MassUsage:F0} kg\n载荷效率 {Plane?.FlightPerformance:P0}" : $"{Plane?.LabelCap}\n预计抵达：{ticksLeft.ToStringTicksToPeriod()}\n抵达：{Aircraft.ArrivalModeName(EffectiveFlightArrivalMode)}；载荷效率 {Plane?.FlightPerformance:P0}";
    public override void ExposeData()
    {
        base.ExposeData(); Scribe_Deep.Look(ref contents, "contents", this); Scribe_Values.Look(ref origin, "origin"); Scribe_Values.Look(ref destination, "destination");
        Scribe_Values.Look(ref ticksLeft, "ticksLeft"); Scribe_Values.Look(ref totalTicks, "totalTicks"); Scribe_Values.Look(ref firstArrival, "firstArrival"); Scribe_Values.Look(ref retryTicks, "retryTicks");
        Scribe_Values.Look(ref docked, "docked"); Scribe_Values.Look(ref forceLandOnArrival, "ravForceLandOnArrival"); Scribe_References.Look(ref dockSettlement, "dockSettlement"); Scribe_Values.Look(ref returnTile, "returnTile");
        if (Scribe.mode == LoadSaveMode.PostLoadInit) { contents ??= new ThingOwner<Thing>(this); arrivalQueued = false; }
    }
}
