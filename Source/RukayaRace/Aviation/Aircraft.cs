using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RukayaAviation;

public enum FlightState { Parked, TaxiOut, TakingOff, Flying, Landing, TaxiIn, Crashing }
public enum AttackKind { None, Bomb, Rocket, Cannon, IncendiaryBomb, ClusterBomb, GroundMissile, ActiveMatterMissile }
public enum StoreKind { Empty, Bomb, Rocket, Cannon, Tank, CargoPod, PassengerPod, IncendiaryBomb, ClusterBomb, GroundMissile, ActiveMatterMissile }
public enum AttackPhase { None, Approach, Run, Exit, Hover, Target }

public class Hardpoint : IExposable
{
    public StoreKind kind;
    public int rounds;
    public float Weight => kind switch { StoreKind.Bomb or StoreKind.IncendiaryBomb => rounds * 70f, StoreKind.ClusterBomb => rounds * 90f, StoreKind.GroundMissile => 25 + rounds * 65f, StoreKind.ActiveMatterMissile => 100 + rounds * 450f, StoreKind.Rocket => 30 + rounds * 4f, StoreKind.Cannon => 90 + rounds * 0.15f, StoreKind.Tank => 120f, StoreKind.CargoPod => 80f, StoreKind.PassengerPod => 120f, _ => 0 };
    public static int Capacity(StoreKind k) => k switch { StoreKind.Bomb or StoreKind.IncendiaryBomb or StoreKind.ClusterBomb => 4, StoreKind.GroundMissile => 1, StoreKind.ActiveMatterMissile => 1, StoreKind.Rocket => 20, StoreKind.Cannon => 160, _ => 0 };
    public static string Name(StoreKind k) => k switch { StoreKind.Bomb => "高爆炸弹架", StoreKind.IncendiaryBomb => "燃烧弹架", StoreKind.ClusterBomb => "集束炸弹架", StoreKind.GroundMissile => "空对地导弹", StoreKind.ActiveMatterMissile => "活性物质导弹", StoreKind.Rocket => "火箭巢", StoreKind.Cannon => "机炮吊舱", StoreKind.Tank => "副油箱", StoreKind.CargoPod => "货物吊舱（+600 kg）", StoreKind.PassengerPod => "人员吊舱（+1席）", _ => "空载" };
    public static string Texture(StoreKind k) => k switch
    {
        StoreKind.Bomb => "Rukaya/Aviation/Stores/Bomb", StoreKind.IncendiaryBomb => "Rukaya/Aviation/Stores/IncendiaryBomb",
        StoreKind.ClusterBomb => "Rukaya/Aviation/Stores/ClusterBomb", StoreKind.Rocket => "Rukaya/Aviation/Stores/RocketPod",
        StoreKind.Cannon => "Rukaya/Aviation/Stores/CannonPod", StoreKind.GroundMissile => "Rukaya/Aviation/Stores/GroundMissile",
        StoreKind.ActiveMatterMissile => "Rukaya/Aviation/Stores/ActiveMatterMissile", StoreKind.Tank => "Rukaya/Aviation/Stores/DropTank",
        StoreKind.CargoPod => "Rukaya/Aviation/Stores/CargoPod", StoreKind.PassengerPod => "Rukaya/Aviation/Stores/PassengerPod",
        _ => "Things/Projectile/ShellHighExplosive"
    };
    public void ExposeData() { Scribe_Values.Look(ref kind, "kind"); Scribe_Values.Look(ref rounds, "rounds"); }
}

public partial class Aircraft : Building, IAttackTarget, IRenameable
{
    protected override int MinTickIntervalRate => 1;
    public FlightState State;
    public Vector3 realPos;
    public float yaw;
    private AircraftFuel cachedRefuelable;
    private CompTransporter cachedCargo;
    public AircraftFuel Refuelable => cachedRefuelable ??= GetComp<AircraftFuel>();
    public float fuel
    {
        get => Refuelable.Fuel;
        set { float change = Mathf.Clamp(value, 0, MaxFuel) - fuel; if (change > 0) Refuelable.Refuel(change); else if (change < 0) Refuelable.ConsumeFuel(-change); }
    }
    private string customName;
    private int aircraftNumber;
    private float pendingFuelUnload;
    public float visualLift = -1;
    private Material bodyMaterial, shadowMaterial;
    private string cachedBodyTexPath;
    private readonly Dictionary<StoreKind, Material> storeMaterials = new();
    private static readonly List<IntVec3> SingleCellDrawList = new(1);
    public string BaseLabel => def.label + " " + aircraftNumber;
    public string RenamableLabel { get => customName ?? BaseLabel; set => customName = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }
    public string InspectLabel => RenamableLabel;
    public override string Label => RenamableLabel;
    public override string LabelNoCount => RenamableLabel;
    public List<Hardpoint> mounts = new List<Hardpoint>();
    public ParkingPad homePad;
    public ParkingPad landingPad;
    public RunwayZone activeRunway;
    public List<IntVec3> taxi;
    public int taxiIndex;
    public List<Vector3> route = new List<Vector3>();
    public int routeIndex;
    private bool exactMoveRoute;
    public AttackKind attack;
    public Vector3 attackStart, attackEnd;
    public bool attacking;
    public AttackPhase attackPhase;
    public int shotsRemaining, shotIndex;
    public int rocketSalvo = 6;
    public List<Vector3> plannedImpacts = new();
    public Vector3 attackExit;
    public Vector3 attackRunStart, attackRunEnd;
    public int attackGeometryVersion = 1;
    public bool loitering;
    public Vector3 loiterCenter;
    public float loiterAngle;
    public int loiterDirection = 1;
    public const float LoiterRadius = 14f;
    public bool raidEntering, raidExiting;
    public int raidDuration = 3600;
    public bool landingRequested;
    public bool pendingLanding;
    public bool landingReversedOverride;
    public bool transferInProgress;
    public bool raid;
    public int ageTicks;
    public int passes;
    public int phaseTicks;
    public PlanetTile worldDestination = PlanetTile.Invalid;
    public bool worldDeparture;
    private int nextShot;
    private int nextTaxiRetry;
    private int nextPendingLandingRetry;
    private int nextTaxiBlockWarnTick;
    private IntVec3 lastBlockedTaxiCell = IntVec3.Invalid;
    private bool crewLimitWarned;

    public IntVec3 EffectiveLandingStart => activeRunway == null ? IntVec3.Invalid : (landingReversedOverride ? activeRunway.LandingEnd : activeRunway.LandingStart);
    public IntVec3 EffectiveLandingEnd => activeRunway == null ? IntVec3.Invalid : (landingReversedOverride ? activeRunway.LandingStart : activeRunway.LandingEnd);

    public bool IsInterceptor => def.defName == "RAV_Mig31Aircraft";
    public bool IsTransport => def.defName == "RAV_An72Aircraft";
    internal string BodyTexPath => Faction?.def?.defName == RukayaAirborneUtility.BrokenStarFactionDefName
        ? def.defName switch
        {
            "RAV_An72Aircraft" => "Rukaya/Aviation/An72_Alt",
            "RAV_Mig31Aircraft" => "Rukaya/Aviation/Mig31_Alt",
            "RAV_Yak141Aircraft" => "Rukaya/Aviation/Yak141_Alt",
            _ => def.graphicData.texPath
        }
        : def.graphicData.texPath;
    // Fixed-wing heavy airframes (interceptor & transport) share runway takeoff/landing, orbit loiter, and non-VTOL flight dynamics.
    public bool Heavy => IsInterceptor || IsTransport;
    // A swept envelope includes nose/tail as the aircraft turns, not just its wingspan.
    public int Clearance => IsTransport ? 7 : IsInterceptor ? 5 : 4;
    // Taxiway clearance aligns with each aircraft's minimum runway width (7 / 9 / 13).
    public int TaxiClearance => IsTransport ? 6 : IsInterceptor ? 4 : 3;
    public PadSize RequiredPadSize => IsTransport ? PadSize.Large : IsInterceptor ? PadSize.Medium : PadSize.Small;
    public int MinRunwayWidth => IsTransport ? 13 : IsInterceptor ? 9 : 7;
    public int MinRunwayLength => IsTransport ? 54 : IsInterceptor ? 46 : 34;
    public float Speed => (IsTransport ? 14f : IsInterceptor ? 21f : 10f) * FlightPerformance;
    public float BaseFuel => IsTransport ? 900f : IsInterceptor ? 650f : 180f;
    public float DropTankCapacity => IsTransport ? 200f : IsInterceptor ? 120f : 60f;
    public float MaxFuel
    {
        get
        {
            int tanks = 0;
            for (int i = 0; i < mounts.Count; i++) if (mounts[i].kind == StoreKind.Tank) tanks++;
            return BaseFuel + tanks * DropTankCapacity;
        }
    }
    public int Range
    {
        get
        {
            int tanks = 0;
            for (int i = 0; i < mounts.Count; i++) if (mounts[i].kind == StoreKind.Tank) tanks++;
            return (IsTransport ? 240 : IsInterceptor ? 180 : 45) + tanks * (IsTransport ? 45 : IsInterceptor ? 35 : 15);
        }
    }
    public float MountWeight
    {
        get
        {
            float weight = !Heavy ? FixedCannon.Weight : 0f;
            for (int i = 0; i < mounts.Count; i++) weight += mounts[i].Weight;
            return weight;
        }
    }
    public float TakeoffLimit => IsTransport ? 8500 : IsInterceptor ? 4200 : runwayTakeoff ? 1800 : 1100;
    public bool runwayTakeoff;
    public bool UsesRunwayTakeoff => Heavy || runwayTakeoff;
    public float TakeoffFuelCost => UsesRunwayTakeoff ? (IsTransport ? 8 : 5) : 18;
    public int HardpointCount => IsTransport ? 2 : IsInterceptor ? 7 : 5;
    public int CenterHardpoint => IsTransport ? -1 : IsInterceptor ? 3 : 2;
    public Hardpoint fixedCannon = new() { kind = StoreKind.Cannon, rounds = 160 };
    public Hardpoint FixedCannon => fixedCannon ??= new Hardpoint { kind = StoreKind.Cannon, rounds = 160 };
    public int StoreCapacity(int index, StoreKind kind) => Hardpoint.Capacity(kind) * (IsInterceptor && index == CenterHardpoint && kind is StoreKind.Bomb or StoreKind.IncendiaryBomb or StoreKind.ClusterBomb or StoreKind.GroundMissile ? 2 : 1);
    public int CrewRequired => Heavy ? 2 : 1;
    public int BaseSeats => IsTransport ? 16 : CrewRequired;
    public int Seats
    {
        get
        {
            int pods = 0;
            for (int i = 0; i < mounts.Count; i++) if (mounts[i].kind == StoreKind.PassengerPod) pods++;
            return BaseSeats + pods;
        }
    }
    public float CargoCapacity
    {
        get
        {
            float cap = IsTransport ? 6000 : IsInterceptor ? 1200 : 300;
            for (int i = 0; i < mounts.Count; i++)
            {
                StoreKind k = mounts[i].kind;
                if (k == StoreKind.CargoPod) cap += 600;
                else if (k == StoreKind.PassengerPod) cap += 100;
            }
            return cap;
        }
    }
    public bool IsMiddleMount(int i) => IsTransport || Mathf.Abs(i - CenterHardpoint) <= 1;
    public bool CanMount(int i, StoreKind kind) => i >= 0 && i < HardpointCount
        && (IsTransport
            ? kind != StoreKind.ActiveMatterMissile
            : (Heavy || i != CenterHardpoint || kind is StoreKind.Empty or StoreKind.Tank or StoreKind.CargoPod or StoreKind.PassengerPod)
                && (kind != StoreKind.ActiveMatterMissile || IsInterceptor && i == CenterHardpoint)
                && (kind is not (StoreKind.Tank or StoreKind.CargoPod or StoreKind.PassengerPod) || IsMiddleMount(i)));
    public void RefreshCapacity() { if (Cargo != null) Cargo.massCapacityOverride = CargoCapacity; Refuelable?.RefreshCapacity(); }
    public void RemoveDropTankFuel()
    {
        // External tanks share their fill equally and feed the engine before the
        // internal tank. Never manufacture fuel when removing an empty tank.
        int tanks = mounts.Count(m => m.kind == StoreKind.Tank);
        float removed = tanks == 0 ? 0 : Mathf.Min(DropTankCapacity, Mathf.Max(0, fuel - BaseFuel) / tanks);
        fuel -= removed; pendingFuelUnload += removed; DropPendingFuel();
    }
    private void DropPendingFuel()
    {
        if (!Spawned || pendingFuelUnload < 1) return;
        while (pendingFuelUnload >= 1)
        {
            Thing stack = ThingMaker.MakeThing(ThingDefOf.Chemfuel);
            int amount = Math.Min(ThingDefOf.Chemfuel.stackLimit, Mathf.FloorToInt(pendingFuelUnload)); stack.stackCount = amount;
            if (!GenPlace.TryPlaceThing(stack, Position, Map, ThingPlaceMode.Near)) { stack.Destroy(); return; }
            pendingFuelUnload -= amount;
        }
    }
    public string PayloadError()
    {
        if (Cargo.innerContainer.OfType<Pawn>().Count(p => p.IsFreeColonist && !p.Downed) < CrewRequired) return $"需要{CrewRequired}名清醒的殖民者担任机组。";
        if (Cargo.innerContainer.OfType<Pawn>().Count() > Seats) return $"乘员超过{Seats}席；请在中间挂点安装人员吊舱。";
        if (Cargo.MassUsage > CargoCapacity) return "超出货舱容量；请减载或安装货物吊舱。";
        if (Cargo.MassUsage + MountWeight > TakeoffLimit) return "超过起飞重量上限。";
        return null;
    }
    public CompTransporter Cargo => cachedCargo ??= GetComp<CompTransporter>();
    public bool Airborne => State is FlightState.Flying or FlightState.Landing or FlightState.Crashing || State == FlightState.TakingOff && phaseTicks > 70;
    public Thing Thing => this;
    public LocalTargetInfo TargetCurrentlyAimingAt => LocalTargetInfo.Invalid;
    public float TargetPriorityFactor => Airborne ? (attackPhase == AttackPhase.Hover ? 0.55f : 0.25f) : 0.8f;
    public bool ThreatDisabled(IAttackTargetSearcher searcher) => State == FlightState.Parked;
    // Both layers are above the lighting overlay: changing fog occlusion must
    // never change lighting. Apply the same sky tint explicitly on both layers.
    public override Vector3 DrawPos => new Vector3(realPos.x, Altitudes.AltitudeFor(Airborne || Faction == Faction.OfPlayer && Spawned && Position.Fogged(Map) ? AltitudeLayer.MetaOverlays : AltitudeLayer.VisEffects) + 0.02f, realPos.z + Mathf.Max(0, visualLift) * 1.5f);
    public float TargetVisualLift
    {
        get
        {
            if (State == FlightState.TakingOff)
            {
                if (activeRunway == null) return Mathf.SmoothStep(0, 1, phaseTicks / 100f);
                float length = AV.Distance(AV.Flat(activeRunway.Start), AV.Flat(activeRunway.End));
                float progress = 1 - AV.Distance(realPos, AV.Flat(activeRunway.End)) / Mathf.Max(1, length);
                return Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.3f, 0.97f, progress));
            }
            if (State == FlightState.Landing)
            {
                if (!Heavy) return 1 - Mathf.SmoothStep(0, 1, phaseTicks / 90f);
                if (activeRunway == null) return 1;
                float length = AV.Distance(AV.Flat(EffectiveLandingStart), AV.Flat(EffectiveLandingEnd));
                return Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.15f, 1, AV.Distance(realPos, AV.Flat(EffectiveLandingEnd)) / Mathf.Max(1, length)));
            }
            if (State == FlightState.Flying && playerAirdropActive && playerAirdropDeploying)
                return 0.38f;
            return State is FlightState.Flying or FlightState.Crashing ? 1 : 0;
        }
    }
    public void ResetFlightVisuals() => visualLift = TargetVisualLift;
    public override CellRect? CustomRectForSelector => CellRect.CenteredOn(DrawPos.ToIntVec3(), def.size);
    public Vector3 MountPosition(int i)
    {
        if (IsTransport)
        {
            // Two wing hardpoints just outboard of the twin top-mounted engines (An-72 1024px canvas).
            float u = i == 0 ? 310f / 1024f : 714f / 1024f;
            float v = 455f / 1024f;
            return AirframePoint(u, v);
        }
        // Follow each texture's swept wing: outer stations sit farther aft.
        // Coordinates are relative to the square aircraft canvas, not its transparent margins.
        float side = i - CenterHardpoint;
        float widthScale = def.graphicData.drawSize.x / (Heavy ? 9f : 7f);
        float lengthScale = def.graphicData.drawSize.y / (Heavy ? 9f : 7f);
        Vector3 local = new Vector3(side * (Heavy ? 0.72f : 0.8f) * widthScale, 0,
            ((Heavy ? -0.8f : -0.85f) - Mathf.Abs(side) * (Heavy ? 0.35f : 0.05f)) * lengthScale);
        return realPos + Quaternion.AngleAxis(yaw, Vector3.up) * local;
    }
    public override void SpawnSetup(Map map, bool respawningAfterLoad)
    {
        base.SpawnSetup(map, respawningAfterLoad);
        ClearFlightTrails();
        if (!respawningAfterLoad) { realPos = Position.ToVector3Shifted(); yaw = Rotation.AsAngle; }
        NormalizeHardpoints();
        aircraftNumber = Current.Game.GetComponent<AircraftNames>().Register(this, aircraftNumber);
        if (visualLift < 0) ResetFlightVisuals();
        RefreshCapacity();
        if (!respawningAfterLoad && State == FlightState.Parked && Faction == Faction.OfPlayer)
        {
            ParkingPad pad = AV.Pads(map).FirstOrDefault(p => p.Position == Position && p.Faction == Faction && p.Supports(this) && (p.bound == null || p.bound.Destroyed) && (p.reserved == null || p.reserved == this));
            if (pad != null) { pad.Bind(this); yaw = pad.Heading; }
        }
    }
    protected override void DrawAt(Vector3 drawLoc, bool flip = false)
    {
        DrawWingTrails();
        float lift = Mathf.Max(0, visualLift);
        if (lift > 0.001f)
        {
            Vector3 shadow = realPos; shadow.y = Altitudes.AltitudeFor(AltitudeLayer.Shadows);
            shadowMaterial ??= new Material(MaterialPool.MatFrom("Things/Skyfaller/SkyfallerShadowCircle", ShaderDatabase.Transparent));
            shadowMaterial.color = new Color(1, 1, 1, Mathf.SmoothStep(0, 1, lift));
            float size = Mathf.Lerp(0.7f, 1, lift);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(shadow, Quaternion.AngleAxis(yaw, Vector3.up), new Vector3(def.graphicData.drawSize.x * size, 1, def.graphicData.drawSize.y * size)), shadowMaterial, 0);
        }
        Color tint = DebugViewSettings.drawLightingOverlay ? (Map?.skyManager.CurSky.colors.sky ?? Color.white) : Color.white;
        tint.a = 1;
        // Draw pylons below the aircraft, and use exactly the same positions for weapon origins.
        for (int i = 0; i < mounts.Count; i++)
        {
            Hardpoint m = mounts[i];
            if (!AviationArt.HasVisibleStore(m)) continue;
            Vector3 p = MountPosition(i); p.y = drawLoc.y - 0.005f; p.z += lift * 1.5f;
            if (!storeMaterials.TryGetValue(m.kind, out Material mat)) storeMaterials[m.kind] = mat = new Material(MaterialPool.MatFrom(Hardpoint.Texture(m.kind), ShaderDatabase.Cutout));
            mat.color = tint;
            Vector2 size = AviationArt.StoreSize(m.kind);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p, Quaternion.AngleAxis(yaw, Vector3.up), new Vector3(size.x, 1, size.y)), mat, 0);
        }
        string bodyTexPath = BodyTexPath;
        if (bodyMaterial == null || cachedBodyTexPath != bodyTexPath)
        {
            if (bodyMaterial != null) UnityEngine.Object.Destroy(bodyMaterial);
            bodyMaterial = new Material(MaterialPool.MatFrom(bodyTexPath, ShaderDatabase.Cutout));
            cachedBodyTexPath = bodyTexPath;
        }
        bodyMaterial.color = tint;
        Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(drawLoc, Quaternion.AngleAxis(yaw, Vector3.up),
            new Vector3(def.graphicData.drawSize.x, 1, def.graphicData.drawSize.y)), bodyMaterial, 0);
    }
    public override void DrawExtraSelectionOverlays()
    {
        base.DrawExtraSelectionOverlays();
        if (taxi != null && State is FlightState.TaxiOut or FlightState.TaxiIn) AV.DrawPath(taxi, taxiIndex, DrawPos, SimpleColor.Cyan);
        if (lastBlockedTaxiCell.IsValid && lastBlockedTaxiCell.InBounds(Map) && (State is FlightState.TaxiOut or FlightState.TaxiIn || pendingLanding))
        {
            SingleCellDrawList.Clear();
            SingleCellDrawList.Add(lastBlockedTaxiCell);
            GenDraw.DrawFieldEdges(SingleCellDrawList, Color.red);
        }
        if (State == FlightState.Parked && homePad?.Spawned == true) homePad.DrawConnection();
        if (route != null && route.Count > routeIndex)
        {
            Vector3 previous = DrawPos;
            for (int i = routeIndex; i < route.Count; i++) { GenDraw.DrawLineBetween(previous, route[i]); previous = route[i]; }
        }
        if (attack != AttackKind.None) DrawAttackPreview(attack, attackStart, attackEnd, plannedImpacts, shotIndex);
        if (playerAirdropActive)
        {
            AV.Line(playerAirdropStart, playerAirdropEnd, SimpleColor.Yellow);
            GenDraw.DrawRadiusRing(playerAirdropEnd.ToIntVec3(), 5f);
        }
        if ((flybyExiting || worldExiting) && flybyExitPath != null && flybyExitIndex < flybyExitPath.Count)
        {
            Vector3 prev = DrawPos;
            for (int i = flybyExitIndex; i < flybyExitPath.Count; i++) { AV.Line(prev, flybyExitPath[i], SimpleColor.Green); prev = flybyExitPath[i]; }
        }
        if (loitering)
        {
            Vector3 previous = realPos;
            for (int i = 1; i <= 64; i++) { Vector3 next = loiterCenter + AV.Dir(loiterAngle + loiterDirection * i * 360f / 64) * LoiterRadius; AV.Line(previous, next, SimpleColor.White); previous = next; }
        }
    }
    public string FlightError(bool requireRunway = true)
    {
        if (!Spawned || State != FlightState.Parked) return "飞机必须停放后才能起飞";
        if (fuel < TakeoffFuelCost + 3) return $"至少需要{TakeoffFuelCost + 3:0}单位化合燃料";
        if (Cargo.AnythingLeftToLoad) return "货物尚未装载完成";
        if (PayloadError() is string payload) return payload;
        if (!Heavy && !AV.Clear(Position, Map, Clearance, this)) return "起飞净空不足";
        return null;
    }
    public bool BeginTakeoff()
    {
        string error = FlightError();
        if (error != null) { AV.Say(error); return false; }
        CancelAttack(); landingRequested = false; BoostEngines();
        loitering = false;
        if (!UsesRunwayTakeoff)
        {
            // VTOL owns only its pad and local clearance, never the runway queue.
            ReleaseReservations(); taxi = null; route.Clear(); routeIndex = 0;
            fuel -= TakeoffFuelCost; phaseTicks = 0; State = FlightState.TakingOff; Refuelable.SyncGroundAccess(); return true;
        }
        if (UsesRunwayTakeoff)
        {
            List<RunwayZone> zones = Map.zoneManager.AllZones.OfType<RunwayZone>()
                .OrderBy(z => z == homePad?.runway ? 0 : 1).ThenBy(z => z.Start.DistanceToSquared(Position)).ToList();
            if (zones.Count == 0)
            {
                AV.Say($"地图上没有划定跑道（需要至少 {MinRunwayWidth}×{MinRunwayLength} 格的跑道区）。");
                return false;
            }
            string lastError = null;
            IntVec3 lastBlocked = IntVec3.Invalid;
            foreach (RunwayZone z in zones)
            {
                string runwayError = z.Error(this, out IntVec3 runwayBlocked);
                if (runwayError != null) { lastError = runwayError; lastBlocked = runwayBlocked; continue; }
                List<IntVec3> path = AV.TaxiPath(Map, Position, z.Start, this);
                if (path == null)
                {
                    lastBlocked = AV.FindTaxiBlocker(Map, Position, z.Start, this);
                    lastError = lastBlocked.IsValid
                        ? $"通往跑道起飞端的 {TaxiClearance * 2 + 1} 格滑行通道受阻：{AV.BlockDescription(Map, lastBlocked, this)}"
                        : $"通往跑道起飞端的 {TaxiClearance * 2 + 1} 格滑行通道不可达";
                    continue;
                }
                activeRunway = z; z.reserved = this; taxi = path; taxiIndex = 0; lastBlockedTaxiCell = IntVec3.Invalid; State = FlightState.TaxiOut; Refuelable.SyncGroundAccess();
                return true;
            }
            lastBlockedTaxiCell = lastBlocked;
            AV.SayAt(lastError ?? $"没有可用的 {MinRunwayWidth}×{MinRunwayLength} 格跑道。", Map, lastBlocked);
            return false;
        }
        return false;
    }
    public void SetRoute(IEnumerable<Vector3> points)
    {
        exactMoveRoute = false; loitering = false; route = points.ToList(); routeIndex = 0; BoostEngines();
    }
    public void Loiter()
    {
        CancelAttack();
        loitering = false; route.Clear(); routeIndex = 0;
        if (!Heavy) return;
        foreach (int direction in new[] { 1, -1 })
        {
            Vector3 center = realPos + AV.Dir(yaw + direction * 90f) * LoiterRadius;
            if (center.x - LoiterRadius < 12 || center.z - LoiterRadius < 12 || center.x + LoiterRadius >= Map.Size.x - 12 || center.z + LoiterRadius >= Map.Size.z - 12) continue;
            loiterCenter = center; loiterAngle = (realPos - center).AngleFlat(); loiterDirection = direction; loitering = true; return;
        }
        // No tangent circle fits here: recover toward the interior before orbiting.
        SetRoute(new[] { AV.Flat(Map.Center) });
    }
    private void TickLoiter()
    {
        float angle = Speed / (60f * LoiterRadius) * Mathf.Rad2Deg;
        loiterAngle = Mathf.Repeat(loiterAngle + loiterDirection * angle, 360f);
        realPos = loiterCenter + AV.Dir(loiterAngle) * LoiterRadius;
        yaw = Mathf.Repeat(loiterAngle + loiterDirection * 90f, 360f);
        SetPositionSafely();
    }
    public void OrderMove(IntVec3 cell)
    {
        if (State != FlightState.Flying || !AV.SafeAir(cell, Map)) { AV.Say("请先起飞，目标需距地图边缘至少24格。"); return; }
        List<Vector3> path = Heavy ? AttackApproach.PlanMove(realPos, yaw, AV.Flat(cell), Map) : new() { AV.Flat(cell) };
        if (path == null) { AV.Say("无法在地图内完成转弯，请调整目标位置。"); return; }
        CancelAttack(); CancelPlayerAirdrop(); CancelWorldExit(); flybyActive = false; flybyExiting = false; ReleaseReservations(); landingRequested = false; pendingLanding = false; lastBlockedTaxiCell = IntVec3.Invalid; SetRoute(path); exactMoveRoute = Heavy;
    }
    public bool OrderAttack(AttackKind kind, IntVec3 start, IntVec3 end)
    {
        if (!Ordnance.IsBomb(kind) && kind is not (AttackKind.Rocket or AttackKind.Cannon)) return false;
        if (State != FlightState.Flying) { AV.Say("飞机需要处于飞行状态。"); return false; }
        if (Ammo(kind) <= 0) { AV.Say("没有此类挂载或弹药已用尽。"); return false; }
        Vector3 a = AV.Flat(start), b = AV.Flat(end), direction = (b - a).normalized;
        Vector3 exit = b + direction * 18;
        if (AV.Distance(a, b) < 1 || !new[] { a, b, exit }.All(p => AV.SafeAir(p.ToIntVec3(), Map, 25)))
        { AV.Say("请选择不同的起终点，并留出进场和脱离空间。"); return false; }
        // The marked line is the ground target strip. Forward weapons begin firing
        // before it, instead of shifting every impact beyond its first twelve cells.
        Vector3 runStart = Ordnance.IsBomb(kind) ? a : a - direction * ForwardLead;
        Vector3 runEnd = Ordnance.IsBomb(kind) ? b : b - direction * (Heavy ? 8 : 4);
        List<Vector3> approach = AttackApproach.CaptureForward(realPos, yaw, a, b, Map,
            Ordnance.IsBomb(kind) ? 8 : ForwardLead, Ordnance.IsBomb(kind) ? 0 : Heavy ? 1.5f : 3f,
            out Vector3 capture, out Vector3 offset);
        if (approach != null)
        {
            runStart = capture;
            runEnd = b + offset - direction * (Ordnance.IsBomb(kind) ? 0 : 2.5f);
            exit += offset;
        }
        else approach = Heavy ? AttackApproach.PlanEntry(realPos, yaw, runStart, direction.AngleFlat(), Map) : new List<Vector3> { runStart };
        if (approach == null || approach.Any(p => !AV.SafeAir(p.ToIntVec3(), Map, 12))) { AV.Say("无法在地图内完成转弯进场，请调整攻击起点或方向。"); return false; }
        ReleaseReservations(); CancelAttack(); CancelPlayerAirdrop(); CancelWorldExit(); flybyActive = false; flybyExiting = false; landingRequested = false; pendingLanding = false; lastBlockedTaxiCell = IntVec3.Invalid;
        attack = kind; attackStart = a; attackEnd = b; attackExit = exit; attackPhase = AttackPhase.Approach;
        attackRunStart = runStart; attackRunEnd = runEnd; attackGeometryVersion = 1;
        plannedImpacts = PlanImpacts(kind, a, b); shotsRemaining = plannedImpacts.Count; shotIndex = 0;
        SetRoute(approach); return true;
    }
    public void HoverAttack(AttackKind kind, Thing target)
        => OrderTargetAttack(kind, target, target?.Position ?? IntVec3.Invalid, true);
    public bool TryPlanRunwayApproach(RunwayZone z, ParkingPad pad, out List<Vector3> path, out bool reverseLanding, out string failReason, out IntVec3 blockedCell)
    {
        path = null; reverseLanding = false; failReason = null; blockedCell = IntVec3.Invalid;
        bool[] directions = z.LandingStart == z.LandingEnd ? new[] { false } : new[] { false, true };
        foreach (bool rev in directions)
        {
            IntVec3 landStart = rev ? z.LandingEnd : z.LandingStart;
            IntVec3 landEnd = rev ? z.LandingStart : z.LandingEnd;
            if (AV.TaxiPath(Map, landEnd, pad.Position, this) == null)
            {
                if (!rev)
                {
                    blockedCell = AV.FindTaxiBlocker(Map, landEnd, pad.Position, this);
                    failReason = blockedCell.IsValid
                        ? $"跑道降落端至停机坪的 {TaxiClearance * 2 + 1} 格滑行通道受阻：{AV.BlockDescription(Map, blockedCell, this)}"
                        : $"跑道降落端至停机坪的 {TaxiClearance * 2 + 1} 格滑行通道不可达";
                }
                continue;
            }
            Vector3 threshold = AV.Flat(landStart);
            Vector3 dir = (AV.Flat(landEnd) - threshold).normalized;
            float heading = dir.AngleFlat();
            foreach (float finalDist in new[] { 14f, 10f, 6f, 0f })
            {
                Vector3 approach = threshold - dir * finalDist;
                if (!AV.SafeAir(approach.ToIntVec3(), Map, 8)) continue;
                List<Vector3> candidate = AttackApproach.PlanEntry(realPos, yaw, approach, heading, Map, safeMargin: 8);
                if (candidate == null) continue;
                if (finalDist > 0.1f) candidate.Add(threshold);
                path = candidate;
                reverseLanding = rev;
                failReason = null;
                blockedCell = IntVec3.Invalid;
                return true;
            }
            failReason ??= "跑道进近端距地图边缘过近，无法建立降落航线";
        }
        return false;
    }

    public void RequestLanding() => RequestLanding(false);

    public bool RequestLanding(bool silent)
    {
        if (State != FlightState.Flying) return false;
        CancelAttack(); CancelPlayerAirdrop(); CancelWorldExit(); flybyActive = false; flybyExiting = false; ReleaseReservations();
        List<ParkingPad> allPads = AV.Pads(Map).Where(p => p.Faction == Faction).ToList();
        List<ParkingPad> pads = allPads.Where(p => p.Available(this))
            .OrderBy(p => p == homePad ? 0 : p.bound == this ? 1 : 2)
            .ThenBy(p => p.Position.DistanceToSquared(Position)).ToList();
        string failReason = allPads.Count == 0
            ? $"地图上没有己方的{AV.PadSizeName(RequiredPadSize)}或更大停机坪"
            : $"没有空闲的{AV.PadSizeName(RequiredPadSize)}或更大停机坪（已满载、被预留或尺寸不足）";
        IntVec3 blockedCell = IntVec3.Invalid;
        bool hasRunway = !Heavy || Map.zoneManager.AllZones.OfType<RunwayZone>().Any();
        if (pads.Count > 0 && Heavy && !hasRunway)
            failReason = $"地图上没有划定跑道（需要至少 {MinRunwayWidth}×{MinRunwayLength} 格）";

        foreach (ParkingPad pad in pads)
        {
            IntVec3 padBlock = AV.FindFirstBlockedCell(pad.Position, Map, Clearance, this);
            if (padBlock.IsValid)
            {
                failReason = $"停机坪净空受阻：{AV.BlockDescription(Map, padBlock, this)}";
                blockedCell = padBlock;
                continue;
            }
            if (!Heavy)
            {
                landingPad = pad; pad.reserved = this; attack = AttackKind.None; landingRequested = true; pendingLanding = false; landingReversedOverride = false; lastBlockedTaxiCell = IntVec3.Invalid;
                SetRoute(new[] { AV.Flat(pad.Position) });
                return true;
            }
            var zones = Map.zoneManager.AllZones.OfType<RunwayZone>().OrderBy(z => z == pad.runway ? 0 : 1);
            foreach (RunwayZone z in zones)
            {
                string runwayError = z.Error(this, out IntVec3 runwayBlock);
                if (runwayError != null)
                {
                    failReason = runwayError;
                    blockedCell = runwayBlock;
                    continue;
                }
                if (!TryPlanRunwayApproach(z, pad, out List<Vector3> path, out bool reverseLanding, out string approachFail, out IntVec3 taxiBlock))
                {
                    failReason = approachFail ?? failReason;
                    if (taxiBlock.IsValid) blockedCell = taxiBlock;
                    continue;
                }
                activeRunway = z; z.reserved = this; landingPad = pad; pad.reserved = this; landingReversedOverride = reverseLanding;
                landingRequested = true; pendingLanding = false; lastBlockedTaxiCell = IntVec3.Invalid; attack = AttackKind.None; SetRoute(path);
                return true;
            }
        }
        pendingLanding = true;
        nextPendingLandingRetry = Find.TickManager.TicksGame + 180;
        lastBlockedTaxiCell = blockedCell;
        if (Heavy && !loitering && routeIndex >= route.Count) Loiter();
        if (!silent)
            AV.SayAt($"暂无法降落：{failReason}；飞机将在空中盘旋等待，条件恢复后自动降落。", Map, blockedCell);
        return false;
    }
    protected override void Tick()
    {
        base.Tick();
        try { TickAircraft(); }
        finally
        {
            if (Spawned)
            {
                visualLift = Mathf.MoveTowards(Mathf.Max(0, visualLift), TargetVisualLift, 1f / 70);
                Refuelable.SyncGroundAccess();
                EmitEngineExhaust(); EmitWingTrails();
            }
        }
    }
    private void TickAircraft()
    {
        EnforceCrewLimit();
        if (!Spawned) return;
        if (boostTicks > 0) boostTicks--;
        if (State == FlightState.Parked)
        {
            if (homePad?.Spawned == true && Position == homePad.Position) yaw = Mathf.MoveTowardsAngle(yaw, homePad.Heading, 3);
            RecoverRetiredMounts(); DropPendingFuel(); return;
        }
        ageTicks++;
        if (State == FlightState.Crashing)
        {
            if (++phaseTicks >= 100) Crash();
            else { realPos += AV.Dir(yaw) * 0.12f; SetPositionSafely(); if (phaseTicks % 6 == 0) FleckMaker.ThrowSmoke(DrawPos, Map, 2f); }
            return;
        }
        if (Airborne && State != FlightState.TakingOff && ++phaseTicks % 60 == 0)
        {
            fuel = Mathf.Max(0, fuel - (Heavy ? 0.22f : 0.35f));
            if (fuel <= 0) { State = FlightState.Crashing; phaseTicks = 0; return; }
            if (HitPoints < MaxHitPoints * 0.3f && !landingRequested && !raid) RequestLanding();
        }
        if (TickFlightSafety()) return;
        if (State == FlightState.TaxiOut || State == FlightState.TaxiIn) { TickTaxi(); return; }
        if (State == FlightState.TakingOff)
        {
            phaseTicks++;
            if (activeRunway != null || Heavy || runwayTakeoff)
            {
                if (activeRunway == null || activeRunway.Error(this) != null) { AbortGround("已中止起飞：" + (activeRunway?.Error(this) ?? "跑道已移除")); return; }
                Vector3 end = AV.Flat(activeRunway.End); yaw = (end - realPos).AngleFlat();
                realPos = Vector3.MoveTowards(realPos, end, Mathf.Lerp(0.04f, Speed / 60, Mathf.Min(1, phaseTicks / 100f))); SetPositionSafely();
                if (AV.Distance(realPos, end) > 0.6f) return;
            }
            else if (phaseTicks < 100) return;
            State = FlightState.Flying; phaseTicks = 0; ReleaseRunway();
            if (homePad?.reserved == this) homePad.reserved = null;
            if (worldDeparture && worldDestination.Valid)
                BeginWorldExit(worldDestination, worldExitForceLand);
            else
                Loiter();
            return;
        }
        if (State == FlightState.Landing)
        {
            if (Heavy)
            {
                IntVec3 runwayBlock = IntVec3.Invalid;
                string runwayErr = activeRunway?.Error(this, out runwayBlock);
                if (activeRunway == null || runwayErr != null)
                {
                    GoAround(activeRunway == null ? "跑道已移除" : runwayErr, runwayBlock, retry: true);
                    return;
                }
                realPos = Vector3.MoveTowards(realPos, AV.Flat(EffectiveLandingEnd), 0.18f); SetPositionSafely();
                if (AV.Distance(realPos, AV.Flat(EffectiveLandingEnd)) > 0.05f) return;
            }
            else
            {
                if (landingPad?.Spawned == true) yaw = Mathf.MoveTowardsAngle(yaw, landingPad.Heading, 3);
                if (phaseTicks < 90) return;
                if (landingPad == null || !landingPad.Spawned || !landingPad.Available(this) || !AV.Clear(landingPad.Position, Map, Clearance, this))
                {
                    IntVec3 padBlock = landingPad != null ? AV.FindFirstBlockedCell(landingPad.Position, Map, Clearance, this) : IntVec3.Invalid;
                    GoAround(padBlock.IsValid ? $"停机坪净空受阻：{AV.BlockDescription(Map, padBlock, this)}" : "停机坪已不可用", padBlock, retry: true);
                    return;
                }
                realPos = AV.Flat(landingPad.Position); SetPositionSafely(); landingPad.Bind(this);
                State = FlightState.Parked; landingRequested = false; pendingLanding = false; lastBlockedTaxiCell = IntVec3.Invalid; ReleaseReservations(); return;
            }
            if (landingPad == null || !landingPad.Spawned) { GoAround("目标停机坪已移除", IntVec3.Invalid, retry: true); return; }
            taxi = AV.TaxiPath(Map, Position, landingPad.Position, this); taxiIndex = 0;
            if (taxi == null)
            {
                IntVec3 block = AV.FindTaxiBlocker(Map, Position, landingPad.Position, this);
                GoAround(block.IsValid ? $"跑道与停机坪间滑行受阻：{AV.BlockDescription(Map, block, this)}" : "跑道与停机坪间滑行通道受阻", block, retry: true);
                return;
            }
            State = FlightState.TaxiIn;
            return;
        }
        if (State != FlightState.Flying) return;
        if (airborneRaid) { TickAirborneRaid(); return; }
        if (flybyExiting || worldExiting) { TickFlybyExit(); return; }
        if (playerAirdropActive) { TickPlayerAirdrop(); return; }
        if (raid && !raidExiting && (ageTicks >= raidDuration || HitPoints < MaxHitPoints * 0.35f || !HasAnyMountedRounds() && (Heavy || FixedCannon.rounds <= 0))) BeginRaidExit();
        if (raid && (raidEntering || raidExiting)) { TickRaidTransit(); return; }
        if (attackPhase != AttackPhase.None) { TickAttack(); SetPositionSafely(); return; }
        if (landingRequested && Heavy)
        {
            bool runFinalCheck = activeRunway == null || activeRunway.Map != Map || landingPad == null || !landingPad.Spawned || !landingPad.Available(this);
            bool pathDone = !runFinalCheck && FollowExactPath();
            if (runFinalCheck || ((pathDone || this.IsHashIntervalTick(15)) && (activeRunway.Error(this) != null || !AV.Clear(landingPad.Position, Map, Clearance, this))))
            {
                IntVec3 block = IntVec3.Invalid;
                string reason = "降落条件变化";
                if (activeRunway != null && activeRunway.Error(this, out IntVec3 rb) is string rErr) { reason = rErr; block = rb; }
                else if (landingPad != null && AV.FindFirstBlockedCell(landingPad.Position, Map, Clearance, this) is IntVec3 pb && pb.IsValid) { reason = $"停机坪受阻：{AV.BlockDescription(Map, pb, this)}"; block = pb; }
                GoAround(reason, block, retry: true);
                return;
            }
            if (pathDone)
            {
                realPos = AV.Flat(EffectiveLandingStart); yaw = (AV.Flat(EffectiveLandingEnd) - realPos).AngleFlat();
                State = FlightState.Landing; phaseTicks = 0;
            }
            SetPositionSafely(); return;
        }
        if (pendingLanding && !landingRequested && !raid && Faction == Faction.OfPlayer && Find.TickManager.TicksGame >= nextPendingLandingRetry)
        {
            nextPendingLandingRetry = Find.TickManager.TicksGame + 180;
            if (RequestLanding(silent: true))
            {
                Messages.Message($"{LabelCap}：降落条件已恢复，开始进近降落。", this, MessageTypeDefOf.PositiveEvent, false);
                return;
            }
        }
        if (loitering) { TickLoiter(); return; }
        if (Heavy && !exactMoveRoute && !landingRequested && routeIndex < route.Count)
        {
            // Upgrade saved point-chasing orders as well as post-takeoff moves.
            // This runs after attack, landing and raid transit have taken priority.
            List<Vector3> path = AttackApproach.PlanMove(realPos, yaw, route[^1], Map);
            if (path == null) { Loiter(); SetPositionSafely(); return; }
            SetRoute(path); exactMoveRoute = true;
        }
        if (exactMoveRoute)
        {
            if (FollowExactPath()) { exactMoveRoute = false; Loiter(); }
            SetPositionSafely(); return;
        }
        if (route.Count == 0 || routeIndex >= route.Count)
        {
            if (landingRequested)
            {
                if (landingPad == null || !landingPad.Available(this) || Heavy && activeRunway?.Error(this) != null) { GoAround(); return; }
                if (!Heavy)
                {
                    if (!landingPad.Spawned || !AV.Clear(landingPad.Position, Map, Clearance, this)) { GoAround(); return; }
                    realPos = Vector3.MoveTowards(realPos, AV.Flat(landingPad.Position), Speed / 60f); SetPositionSafely();
                    yaw = Mathf.MoveTowardsAngle(yaw, landingPad.Heading, 3);
                    if (AV.Distance(realPos, AV.Flat(landingPad.Position)) > 0.001f || Mathf.Abs(Mathf.DeltaAngle(yaw, landingPad.Heading)) > 0.05f) return;
                }
                State = FlightState.Landing; phaseTicks = 0;
                if (Heavy) yaw = (AV.Flat(EffectiveLandingEnd) - AV.Flat(EffectiveLandingStart)).AngleFlat();
                return;
            }
            if (raid) { AirRaids.RaidPass(this); }
            else if (Heavy) { Loiter(); return; }
        }
        if (routeIndex < route.Count)
        {
            Vector3 target = route[routeIndex]; float desired = (target - realPos).AngleFlat();
            yaw = Mathf.MoveTowardsAngle(yaw, desired, Heavy ? 2.4f : 5f);
            float step = Speed / 60f;
            if (!Heavy) realPos = Vector3.MoveTowards(realPos, target, step);
            else realPos += AV.Dir(yaw) * step;
            if (AV.Distance(realPos, target) < (Heavy ? 4f : landingRequested ? 0.001f : 0.4f)) routeIndex++;
        }
        // Air routes always stay inside a soft envelope. No normal task may despawn an aircraft.
        if (!flybyActive && !worldExiting && !AV.SafeAir(realPos.ToIntVec3(), Map, 12))
        {
            CancelAttack(); landingRequested = false; SetRoute(new[] { AV.Flat(Map.Center) });
            yaw = Mathf.MoveTowardsAngle(yaw, (AV.Flat(Map.Center) - realPos).AngleFlat(), 12f);
            realPos.x = Mathf.Clamp(realPos.x, 8, Map.Size.x - 9); realPos.z = Mathf.Clamp(realPos.z, 8, Map.Size.z - 9);
        }
        SetPositionSafely();
    }
    private bool HasAnyMountedRounds()
    {
        for (int i = 0; i < mounts.Count; i++)
            if (mounts[i].rounds > 0) return true;
        return false;
    }
    private void EnforceCrewLimit()
    {
        if (!Spawned || State != FlightState.Parked || Cargo?.innerContainer == null) return;
        ThingOwner container = Cargo.innerContainer;
        int seats = Seats;
        int pawnCount = 0;
        for (int i = 0; i < container.Count; i++)
            if (container[i] is Pawn) pawnCount++;
        if (pawnCount <= seats) { crewLimitWarned = false; return; }
        List<Pawn> occupants = new List<Pawn>(pawnCount);
        for (int i = 0; i < container.Count; i++)
            if (container[i] is Pawn pawn) occupants.Add(pawn);
        HashSet<Pawn> assignedSet = new(assignedCrew ?? Enumerable.Empty<Pawn>());
        occupants.Sort((a, b) =>
        {
            bool aAssigned = assignedSet.Contains(a) && IsEligiblePilot(a);
            bool bAssigned = assignedSet.Contains(b) && IsEligiblePilot(b);
            if (aAssigned != bAssigned) return bAssigned.CompareTo(aAssigned);
            bool aPilot = a.IsFreeColonist && !a.Downed;
            bool bPilot = b.IsFreeColonist && !b.Downed;
            if (aPilot != bPilot) return bPilot.CompareTo(aPilot);
            return a.thingIDNumber.CompareTo(b.thingIDNumber);
        });
        for (int i = seats; i < occupants.Count; i++)
        {
            // A failed drop must retain ownership; never abandon a passenger.
            container.TryDrop(occupants[i], Position, Map, ThingPlaceMode.Near, out _);
        }
        if (!crewLimitWarned)
        {
            crewLimitWarned = true;
            AV.Say($"{LabelCap}的乘员席位已满（{seats}席），正在将超出的乘员卸载到飞机旁。");
        }
    }
    private void TickTaxi()
    {
        if (taxi == null)
        {
            if (Find.TickManager.TicksGame < nextTaxiRetry) return;
            nextTaxiRetry = Find.TickManager.TicksGame + 180;
            IntVec3 goal = State == FlightState.TaxiOut ? activeRunway?.Start ?? IntVec3.Invalid : landingPad?.Position ?? IntVec3.Invalid;
            if (!goal.IsValid) { AbortGround("滑行目的地已移除。"); return; }
            taxi = AV.TaxiPath(Map, Position, goal, this); taxiIndex = 0;
            if (taxi == null) return;
        }
        if (taxiIndex >= taxi.Count)
        {
            float heading = State == FlightState.TaxiOut && activeRunway != null ? (AV.Flat(activeRunway.End) - AV.Flat(activeRunway.Start)).AngleFlat() : landingPad?.Heading ?? yaw;
            yaw = Mathf.MoveTowardsAngle(yaw, heading, 3.5f);
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, heading)) > 0.05f) return;
            if (State == FlightState.TaxiOut)
            {
                if (activeRunway == null) { AbortGround("跑道已移除。"); return; }
                if (activeRunway.Error(this) != null)
                {
                    taxi = null; nextTaxiRetry = Find.TickManager.TicksGame + 180; return;
                }
                if (fuel < TakeoffFuelCost + 3) { AbortGround("燃料不足，已中止起飞。"); return; }
                State = FlightState.TakingOff; fuel -= TakeoffFuelCost; phaseTicks = 0; BoostEngines();
            }
            else { State = FlightState.Parked; landingRequested = false; if (landingPad != null) landingPad.Bind(this); ReleaseReservations(); }
            return;
        }
        IntVec3 next = taxi[taxiIndex];
        if (!AV.Clear(next, Map, TaxiClearance, this))
        {
            IntVec3 blocker = AV.FindFirstBlockedCell(next, Map, TaxiClearance, this);
            lastBlockedTaxiCell = blocker;
            if (Find.TickManager.TicksGame >= nextTaxiBlockWarnTick)
            {
                nextTaxiBlockWarnTick = Find.TickManager.TicksGame + 600;
                string desc = blocker.IsValid ? AV.BlockDescription(Map, blocker, this) : "前方障碍";
                AV.SayAt($"{LabelCap}滑行受阻：{desc}，清除障碍后将继续滑行。", Map, blocker, MessageTypeDefOf.CautionInput);
            }
            if (Find.TickManager.TicksGame >= nextTaxiRetry)
            {
                nextTaxiRetry = Find.TickManager.TicksGame + 180;
                IntVec3 goal = State == FlightState.TaxiOut ? activeRunway.Start : landingPad.Position;
                taxi = AV.TaxiPath(Map, Position, goal, this); taxiIndex = 0;
            }
            return;
        }
        lastBlockedTaxiCell = IntVec3.Invalid;
        Vector3 target = AV.Flat(next);
        if (AV.Distance(realPos, target) > 0.02f) yaw = Mathf.MoveTowardsAngle(yaw, (target - realPos).AngleFlat(), 3.5f);
        realPos = Vector3.MoveTowards(realPos, target, 0.14f); SetPositionSafely();
        if (AV.Distance(realPos, target) < 0.02f) { realPos = target; SetPositionSafely(); taxiIndex++; }
    }
    private void SetPositionSafely()
    {
        if (Map == null) return;
        int halfSize = Mathf.Max(def.size.x, def.size.z) / 2 + 1;
        int maxX = Map.Size.x - 1 - halfSize;
        int maxZ = Map.Size.z - 1 - halfSize;
        if (maxX < halfSize || maxZ < halfSize) return;
        IntVec3 cell = realPos.ToIntVec3();
        cell.x = Mathf.Clamp(cell.x, halfSize, maxX);
        cell.z = Mathf.Clamp(cell.z, halfSize, maxZ);
        CellRect occupiedRect = GenAdj.OccupiedRect(cell, Rot4.North, def.size);
        if (occupiedRect.InBounds(Map)) Position = cell;
    }
    private void AbortGround(string reason) { State = FlightState.Parked; worldDeparture = false; pendingLanding = false; lastBlockedTaxiCell = IntVec3.Invalid; ReleaseReservations(); AV.Say(reason); }
    private void GoAround(string reason = null, IntVec3 blockedCell = default, bool retry = false)
    {
        State = FlightState.Flying; landingRequested = false; ReleaseReservations(); Loiter();
        pendingLanding = retry && !raid && Faction == Faction.OfPlayer;
        nextPendingLandingRetry = Find.TickManager.TicksGame + 180;
        lastBlockedTaxiCell = blockedCell;
        string msg = string.IsNullOrEmpty(reason)
            ? "降落条件变化，飞机复飞。"
            : $"{reason}，飞机复飞" + (pendingLanding ? "并盘旋等待降落。" : "。");
        AV.SayAt(msg, Map, blockedCell, MessageTypeDefOf.CautionInput);
    }
    private void ReleaseRunway() { if (activeRunway?.reserved == this) activeRunway.reserved = null; activeRunway = null; landingReversedOverride = false; }
    public void ReleaseReservations() { ReleaseRunway(); if (landingPad?.reserved == this) landingPad.reserved = null; landingPad = null; }

    public int Ammo(AttackKind kind) => mounts.Where(m => Ordnance.Matches(m.kind, kind)).Sum(m => m.rounds) + (!Heavy && kind == AttackKind.Cannon ? FixedCannon.rounds : 0);
    public int CommandShots(AttackKind kind) => kind == AttackKind.Rocket ? rocketSalvo : Ordnance.IsBomb(kind) ? 4 : kind == AttackKind.Cannon ? 40 : 1;
    public List<Vector3> PlanImpacts(AttackKind kind, Vector3 a, Vector3 b)
    {
        int limit = Ordnance.IsBomb(kind) ? Mathf.Clamp(Mathf.FloorToInt(AV.Distance(a, b) / 3f), 1, 4) : CommandShots(kind);
        int count = Math.Min(Ammo(kind), limit);
        return Enumerable.Range(0, count).Select(i => Vector3.Lerp(a, b, Ordnance.IsBomb(kind) ? (i + 0.5f) / count : count > 1 ? (float)i / (count - 1) : 0f)).ToList();
    }
    public static void DrawSingleImpactPreview(AttackKind kind, IntVec3 cell)
    {
        SingleCellDrawList.Clear();
        SingleCellDrawList.Add(cell);
        GenDraw.DrawFieldEdges(SingleCellDrawList, Color.yellow);
        float radius = Ordnance.PreviewRadius(kind);
        if (radius > 0) GenDraw.DrawRadiusRing(cell, radius);
    }
    public static void DrawAttackPreview(AttackKind kind, Vector3 a, Vector3 b, List<Vector3> impacts, int startIndex)
    {
        AV.Line(a, b, SimpleColor.Red);
        float radius = Ordnance.PreviewRadius(kind);
        for (int i = startIndex; i < impacts.Count; i++)
        {
            IntVec3 cell = impacts[i].ToIntVec3();
            SingleCellDrawList.Clear();
            SingleCellDrawList.Add(cell);
            GenDraw.DrawFieldEdges(SingleCellDrawList, Color.yellow);
            if (radius > 0) GenDraw.DrawRadiusRing(cell, radius);
        }
    }
    public static void DrawAttackPreview(AttackKind kind, Vector3 a, Vector3 b, IEnumerable<Vector3> impacts)
    {
        AV.Line(a, b, SimpleColor.Red);
        float radius = Ordnance.PreviewRadius(kind);
        foreach (Vector3 p in impacts)
        {
            IntVec3 cell = p.ToIntVec3();
            SingleCellDrawList.Clear();
            SingleCellDrawList.Add(cell);
            GenDraw.DrawFieldEdges(SingleCellDrawList, Color.yellow);
            if (radius > 0) GenDraw.DrawRadiusRing(cell, radius);
        }
    }
    public void CancelAttack()
    {
        attack = AttackKind.None; attackPhase = AttackPhase.None; attacking = false; shotsRemaining = 0; shotIndex = 0; plannedImpacts.Clear(); lockedTarget = null; requiresTarget = false; targetAttackTicks = 0;
    }
    private bool FollowExactPath()
    {
        float remaining = Speed / 60f;
        while (routeIndex < route.Count && remaining > 0.00001f)
        {
            Vector3 target = route[routeIndex]; float distance = AV.Distance(realPos, target);
            if (distance > 0.0001f) yaw = (target - realPos).AngleFlat();
            float move = Math.Min(distance, remaining);
            realPos = Vector3.MoveTowards(realPos, target, move); remaining -= move;
            if (distance <= move + 0.0001f) routeIndex++; else break;
        }
        return routeIndex >= route.Count;
    }
    private void TickAttack()
    {
        if (attackPhase == AttackPhase.Approach)
        {
            bool arrived;
            if (Heavy || flybyActive) arrived = FollowExactPath();
            else
            {
                float entryYaw = yaw;
                // VTOL translates like a move order, with a bounded turn rate.
                // Align at the final point before beginning the firing run.
                if (routeIndex < route.Count)
                {
                    Vector3 point = route[routeIndex];
                    if (AV.Distance(realPos, point) > 0.001f) yaw = Mathf.MoveTowardsAngle(yaw, (point - realPos).AngleFlat(), 5);
                    realPos = Vector3.MoveTowards(realPos, point, Speed / 60f);
                    if (AV.Distance(realPos, point) < 0.001f) routeIndex++;
                }
                arrived = routeIndex >= route.Count;
                if (arrived)
                {
                    yaw = Mathf.MoveTowardsAngle(yaw, (attackEnd - attackStart).AngleFlat(), 5);
                }
                yaw = Mathf.MoveTowardsAngle(entryYaw, yaw, 5);
                if (arrived) arrived = Mathf.Abs(Mathf.DeltaAngle(yaw, (attackEnd - attackStart).AngleFlat())) < 0.05f;
            }
            if (arrived)
            {
                realPos = attackRunStart; yaw = (attackEnd - attackStart).AngleFlat();
                attackPhase = AttackPhase.Run; attacking = true; nextShot = Find.TickManager.TicksGame;
            }
            return;
        }
        if (attackPhase == AttackPhase.Exit)
        {
            if (flybyActive) { BeginFlybyExit(); return; }
            realPos = Vector3.MoveTowards(realPos, attackExit, Speed / 60f);
            if (AV.Distance(realPos, attackExit) < 0.01f)
            {
                CancelAttack(); route.Clear(); routeIndex = 0;
                if (raid) { if (Heavy) BeginRaidExit(); else AirRaids.RaidPass(this); } else Loiter();
            }
            return;
        }
        if (attackPhase is AttackPhase.Hover or AttackPhase.Target) { TickTargetAttack(); return; }
        if (attackPhase != AttackPhase.Run) return;
        yaw = (attackEnd - attackStart).AngleFlat();
        int attempts = attack == AttackKind.Rocket ? 12 : 1;
        if (attack == AttackKind.Cannon)
        {
            // A nose-close capture has fewer firing ticks than a full approach.
            // Compress the finite burst into that window without extending it
            // into the orbit or trying to chase already-passed target cells.
            int firingTicks = Math.Max(1, Mathf.FloorToInt(AV.Distance(realPos, attackRunEnd) / (Speed / 60f)));
            attempts = Mathf.CeilToInt(shotsRemaining / (float)firingTicks);
        }
        bool ready = attack == AttackKind.Rocket || Find.TickManager.TicksGame >= nextShot;
        while (ready && attempts-- > 0 && shotsRemaining > 0 && shotIndex < plannedImpacts.Count)
        {
            float progress = Vector3.Dot(realPos - attackStart, AV.Dir(yaw));
            float release = Vector3.Dot(plannedImpacts[shotIndex] - attackStart, AV.Dir(yaw)) - (Ordnance.IsBomb(attack) ? 8f : ForwardLead);
            if (progress < (Ordnance.IsBomb(attack) ? Mathf.Max(0, release) : release)) break;
            int previous = shotIndex; FireMounted();
            if (previous == shotIndex) break;
        }
        realPos = Vector3.MoveTowards(realPos, attackRunEnd, Speed / 60f);
        if (AV.Distance(realPos, attackRunEnd) < 0.01f)
        {
            // Latch the exit before any generic route/loiter handling can run again.
            attackPhase = AttackPhase.Exit; attack = AttackKind.None; attacking = false; shotsRemaining = 0;
            route.Clear(); routeIndex = 0;
        }
    }
    public void FireMounted()
    {
        if (!attacking || shotsRemaining <= 0 || shotIndex >= plannedImpacts.Count || attackPhase is not (AttackPhase.Run or AttackPhase.Hover or AttackPhase.Target)) return;
        if (requiresTarget && !ValidGroundTarget(lockedTarget)) { FinishTargetAttack(); return; }
        Vector3 direction = attackPhase is AttackPhase.Hover or AttackPhase.Target ? attackEnd - realPos : attackEnd - attackStart;
        if (!Ordnance.IsBomb(attack) && Mathf.Abs(Mathf.DeltaAngle(yaw, direction.AngleFlat())) > 12) return;
        var eligible = Enumerable.Range(0, mounts.Count).Where(i => Ordnance.Matches(mounts[i].kind, attack) && mounts[i].rounds > 0 && CanMount(i, mounts[i].kind)).ToList();
        if (!Heavy && attack == AttackKind.Cannon && FixedCannon.rounds > 0) eligible.Insert(0, -1);
        if (eligible.Count == 0) { shotsRemaining = 0; return; }
        int index = eligible[shotIndex % eligible.Count]; Hardpoint mount = index < 0 ? FixedCannon : mounts[index];
        Vector3 origin = index < 0 ? FixedCannonPosition : MountPosition(index); IntVec3 dest = plannedImpacts[shotIndex].ToIntVec3();
        if (!dest.InBounds(Map)) { shotsRemaining = 0; return; }
        if (!Ordnance.IsBomb(attack) && Vector3.Dot(AV.Flat(dest) - origin, AV.Dir(yaw)) < 1f) return;
        Thing corrected = requiresTarget ? lockedTarget : FindCorrectedTarget(attack, origin, dest);
        LocalTargetInfo target = corrected != null ? new LocalTargetInfo(corrected) : new LocalTargetInfo(dest);
        Projectile shot = (Projectile)ThingMaker.MakeThing(Ordnance.ProjectileDef(attack));
        GenSpawn.Spawn(shot, origin.ToIntVec3(), Map);
        shot.Launch(this, origin, target, target, attack == AttackKind.Cannon ? ProjectileHitFlags.All : ProjectileHitFlags.IntendedTarget, preventFriendlyFire: true);
        mount.rounds--; shotsRemaining--; shotIndex++;
        int interval = Ordnance.IsBomb(attack) ? 28 : attack == AttackKind.Cannon ? 4 : 8;
        if (attackPhase == AttackPhase.Run) interval = Math.Min(interval, Math.Max(1, (int)(AV.Distance(attackRunStart, attackRunEnd) / (Speed / 60f * Math.Max(1, plannedImpacts.Count) * 2))));
        nextShot = Find.TickManager.TicksGame + interval;
        if (!Ordnance.IsBomb(attack)) FleckMaker.Static(origin, Map, FleckDefOf.ShotFlash, attack == AttackKind.Cannon ? 0.8f : 2f);
        Map.GetComponent<AirportMap>().MarkImpact(shot, target.Cell, attack);
    }
    public void BeginRaidExit()
    {
        if (!raid || raidExiting) return;
        CancelAttack(); ReleaseReservations(); raidEntering = false; raidExiting = true; route.Clear(); routeIndex = 0;
        Vector3 d = AV.Dir(yaw); float distance = 10000;
        if (d.x > 0.001f) distance = Math.Min(distance, (Map.Size.x - 5.5f - realPos.x) / d.x);
        if (d.x < -0.001f) distance = Math.Min(distance, (5.5f - realPos.x) / d.x);
        if (d.z > 0.001f) distance = Math.Min(distance, (Map.Size.z - 5.5f - realPos.z) / d.z);
        if (d.z < -0.001f) distance = Math.Min(distance, (5.5f - realPos.z) / d.z);
        attackExit = realPos + d * Mathf.Max(0, distance);
    }
    private void TickRaidTransit()
    {
        Vector3 target = raidEntering ? route[0] : attackExit;
        yaw = (target - realPos).AngleFlat(); realPos = Vector3.MoveTowards(realPos, target, Speed / 60f); SetPositionSafely();
        if (AV.Distance(realPos, target) > 0.05f) return;
        if (raidExiting) { Destroy(DestroyMode.Vanish); return; }
        raidEntering = false; route.Clear(); routeIndex = 0; AirRaids.RaidPass(this);
    }
    public void Unload()
    {
        if (State != FlightState.Parked) return;
        Cargo.CancelLoad(); Cargo.innerContainer.TryDropAll(Position + IntVec3.East * (Clearance + 2), Map, ThingPlaceMode.Near);
    }
    public override void PreApplyDamage(ref DamageInfo dinfo, out bool absorbed)
    {
        // Melee verbs tag their tool/body part/weapon; extra melee damage retains
        // the weapon even when it has no Tool. Leave projectiles and AA intact.
        if (dinfo.Tool != null || dinfo.WeaponBodyPartGroup != null || dinfo.WeaponLinkedHediff != null
            || dinfo.Weapon?.IsMeleeWeapon == true && !dinfo.Def.isRanged
            || dinfo.Instigator is Pawn && !dinfo.Def.isRanged && !dinfo.Def.isExplosive && dinfo.Def.ExternalViolenceFor(this)
                && (dinfo.Weapon?.race != null || dinfo.Def == DamageDefOf.Blunt || dinfo.Def.armorCategory == DamageArmorCategoryDefOf.Sharp))
        { absorbed = true; return; }
        // The ground explosion grid has no altitude. Ground bombs, overhead mortar shells, and
        // non-AA explosives must not hit an aircraft passing overhead; AA uses its explicit damage bridge.
        if (Airborne && !applyingAirDefenseDamage)
        {
            bool overheadWeapon = dinfo.Weapon?.Verbs != null && dinfo.Weapon.Verbs.Any(v => v.defaultProjectile?.projectile?.flyOverhead == true);
            if (dinfo.Def.isExplosive || dinfo.Def == DamageDefOf.Bomb || dinfo.Def.defName == "BombSuper" || dinfo.Def == DamageDefOf.Flame || overheadWeapon)
            {
                absorbed = true;
                return;
            }
            if (State != FlightState.Crashing && (dinfo.Def.isRanged || dinfo.Weapon?.IsRangedWeapon == true || dinfo.Instigator != null))
            {
                float evadeChance = attackPhase == AttackPhase.Hover ? 0.30f : IsInterceptor ? 0.78f : IsTransport ? 0.65f : 0.68f;
                if (Rand.Chance(evadeChance))
                {
                    absorbed = true;
                    return;
                }
                float mitigated = Mathf.Min(dinfo.Amount * 0.35f, MaxHitPoints * 0.08f);
                dinfo.SetAmount(Mathf.Max(1f, mitigated));
            }
        }
        base.PreApplyDamage(ref dinfo, out absorbed);
        if (!absorbed && Airborne && State != FlightState.Crashing && HitPoints - dinfo.Amount < MaxHitPoints * 0.12f)
        {
            HitPoints = Mathf.Max(1, Mathf.RoundToInt(MaxHitPoints * 0.12f)); absorbed = true; State = FlightState.Crashing; phaseTicks = 0;
            if (airborneRaid) HandleAirborneTransportShotDown();
        }
    }
    public void Crash()
    {
        if (!Spawned) return;
        Map map = Map; IntVec3 pos = Position;
        if (airborneRaid)
        {
            HandleAirborneTransportShotDown();
            DestroyRemainingAirborneOccupants();
            ReleaseReservations();
            Destroy(DestroyMode.KillFinalize);
            GenExplosion.DoExplosion(pos, map, 5.5f, DamageDefOf.Bomb, null, 75, 0.35f);
            return;
        }
        airborneDrops?.Clear();
        foreach (Pawn p in Cargo.innerContainer.OfType<Pawn>().ToList()) p.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 25));
        Cargo.innerContainer.TryDropAll(pos, map, ThingPlaceMode.Near);
        ReleaseReservations(); Destroy(DestroyMode.KillFinalize);
        GenExplosion.DoExplosion(pos, map, 4.5f, DamageDefOf.Bomb, null, 65, 0.3f);
    }
    private void DestroyInstanceMaterials()
    {
        if (bodyMaterial != null) { UnityEngine.Object.Destroy(bodyMaterial); bodyMaterial = null; }
        if (shadowMaterial != null) { UnityEngine.Object.Destroy(shadowMaterial); shadowMaterial = null; }
        if (storeMaterials.Count > 0)
        {
            foreach (Material mat in storeMaterials.Values)
                if (mat != null) UnityEngine.Object.Destroy(mat);
            storeMaterials.Clear();
        }
    }
    public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
    {
        if (Spawned && !transferInProgress)
        {
            ReleaseReservations();
            if (airborneRaid && mode != DestroyMode.Vanish)
            {
                HandleAirborneTransportShotDown();
                DestroyRemainingAirborneOccupants();
            }
            else if (!airborneRaid)
            {
                Cargo?.innerContainer.TryDropAll(Position, Map, ThingPlaceMode.Near);
            }
        }
        DestroyInstanceMaterials();
        base.Destroy(mode);
    }
    public override string GetInspectString() => AV.Inspect(base.GetInspectString(), $"{StateName(State)}{(pendingLanding ? "（等待降落）" : "")}  ·  乘员 {Cargo.innerContainer.OfType<Pawn>().Count()}/{Seats}\n机组：{CrewSummaryText()}\n货舱 {Cargo.MassUsage:F0}/{CargoCapacity:F0} kg  ·  挂载 {MountWeight:F0} kg\n飞行速度 {Speed:F1} 格/秒  ·  载荷效率 {FlightPerformance:P0}\n航程 {Range}  ·  备弹 {mounts.Sum(m => m.rounds) + (!Heavy ? FixedCannon.rounds : 0)}\n停机坪：{homePad?.LabelCap ?? "未绑定"}");
    public static string StateName(FlightState s) => s switch { FlightState.Parked => "停放", FlightState.TaxiOut => "滑向跑道", FlightState.TakingOff => "起飞", FlightState.Flying => "飞行", FlightState.Landing => "降落", FlightState.TaxiIn => "滑向停机坪", _ => "坠落" };
    public override IEnumerable<Gizmo> GetGizmos()
    {
        foreach (Gizmo g in base.GetGizmos()) yield return g;
        if (Faction != Faction.OfPlayer) yield break;
        yield return AV.Button("重命名", "修改飞机名称。", () => Find.WindowStack.Add(new Dialog_RenameAircraft(this)), "UI/Buttons/Rename");
        yield return AV.Button("挂载配置", "更换挂载、补充弹药。", () => Find.WindowStack.Add(new LoadoutWindow(this)), AviationArt.Command("CustomPayload"));
        if (HasWeapon(AttackKind.Rocket)) yield return WeaponCommand(AttackKind.Rocket, $"齐射 {rocketSalvo}", "切换火箭齐射数量：2、4、6、8、12枚。", () => { int[] counts = { 2, 4, 6, 8, 12 }; rocketSalvo = counts[(Array.IndexOf(counts, rocketSalvo) + 1) % counts.Length]; }, AviationArt.Command("RocketSalvoCount"));
        yield return AV.Button("抵达：" + ArrivalModeName(EffectiveArrivalMode), "设置世界航行抵达目标地图后的状态：降落 / 保持飞行 / 掠过攻击（进图画线打击后直接飞离返航）。", CycleArrivalMode, AviationArt.ArrivalMode);
        yield return AV.Button("低油量保护：" + (autoReturn ? "开" : "关"), "燃料偏低时优先就近降落；无机场时返回出发地。", () => autoReturn = !autoReturn, AviationArt.Chemfuel);
        if (IsTransport)
        {
            yield return AV.Button(airdropIncludeItems ? "投放：乘员与物品" : "投放：仅乘员",
                "点击循环切换运输机低空投放模式：仅投放除 2 名指定机组外的全部乘员，或连同货舱内全部物品一并投放。",
                () => airdropIncludeItems = !airdropIncludeItems,
                "UI/Commands/DropCarriedPawn");
        }
        if (State is FlightState.Parked or FlightState.Flying)
            yield return AV.Button("世界航行", "选择世界地图目的地。", () => WorldFlight.Choose(this), AviationArt.Command("TakeoffWorld"));
        if (State == FlightState.Parked)
        {
            if (!Heavy) yield return AV.Button("起飞：" + (runwayTakeoff ? "跑道" : "垂直"), "垂直起飞：耗油18，载荷1100 kg；跑道起飞：耗油5，载荷1800 kg。", () => runwayTakeoff = !runwayTakeoff, AviationArt.TakeoffMode(!runwayTakeoff));
            yield return AV.Button("货舱加油", "将货舱中的化合燃料加入油箱。", () => RefuelFromCargo(), "Things/Item/Resource/Chemfuel");
            yield return AV.Button("起飞", UsesRunwayTakeoff ? "检查跑道与通道后自动滑行、起飞。" : "检查净空并垂直起飞，固定消耗18燃料。", () => BeginTakeoff(), AviationArt.Command("Takeoff"));
            yield return AV.Button("卸载全部", "将人员和货物卸到飞机旁。", Unload, "UI/Designators/Cancel");
        }
        if (State == FlightState.Flying)
        {
            yield return AV.Button("移动", "Rukaya_AircraftMoveDescription".Translate(), () => AV.Target(OrderMove), AviationArt.Move);
            yield return AV.Button("降落", "选择可用停机坪并降落。", RequestLanding, AviationArt.Command("Landing"));
            if (returnBaseTile.Valid && returnBaseTile != Map.Tile) yield return AV.Button("返回出发地", "飞回出发机场并降落。", () => ReturnToBase(), AviationArt.ReturnHome);
            foreach (AttackKind k in new[] { AttackKind.Bomb, AttackKind.IncendiaryBomb, AttackKind.ClusterBomb, AttackKind.Rocket, AttackKind.Cannon })
            {
                AttackKind kind = k;
                if (!HasWeapon(kind)) continue;
                yield return WeaponCommand(kind, Ordnance.RouteLabel(kind), "依次选择航线起点、终点。" + (Ordnance.IsBomb(kind) ? "短航线减少投弹；集束弹圆圈表示散布范围。" : "向航线附近的目标射击。"), () => AV.Target(a =>
                {
                    // Schedule the second target after Targeter finishes the first callback.
                    Map.GetComponent<AirportMap>().pending = () => Find.Targeter.BeginTargeting(AV.LocationTargets,
                        t => OrderAttack(kind, a, t.Cell),
                        t => DrawAttackPreview(kind, AV.Flat(a), AV.Flat(t.Cell), PlanImpacts(kind, AV.Flat(a), AV.Flat(t.Cell))),
                        t => t.Cell.InBounds(Map));
                }));
            }
            if (HasWeapon(AttackKind.GroundMissile)) yield return WeaponCommand(AttackKind.GroundMissile, "空对地导弹", "指定单位或建筑，发射一枚制导导弹。直击伤害高、穿甲强。", () => TargetWeapon(AttackKind.GroundMissile));
            if (IsInterceptor && HasWeapon(AttackKind.ActiveMatterMissile)) yield return WeaponCommand(AttackKind.ActiveMatterMissile, "活性物质导弹打击", "指定地面点，发射一枚大范围毁伤导弹。", () => TargetWeapon(AttackKind.ActiveMatterMissile));
            if (!Heavy)
            {
                if (HasWeapon(AttackKind.Rocket)) yield return WeaponCommand(AttackKind.Rocket, "悬停火箭", "指定单位或建筑。按齐射数量发射，目标失效后停火。", () => TargetHover(AttackKind.Rocket));
                if (HasWeapon(AttackKind.Cannon)) yield return WeaponCommand(AttackKind.Cannon, "悬停机炮", "指定单位或建筑。最多射击40发，目标失效后停火。", () => TargetHover(AttackKind.Cannon));
            }
            if (IsTransport)
            {
                Command_Action dropCmd = AV.Button("投下乘员",
                    "令运输机压低至近地超低空掠过目标点，打开尾舱门将乘客（保留 2 名机组）直接低空投放至地面。",
                    BeginPlayerAirdropCommand, "UI/Commands/DropCarriedPawn");
                if (!HasAnyAirdropPayload(airdropIncludeItems))
                    dropCmd.Disable(airdropIncludeItems
                        ? "没有可投放的乘客或货舱物品（需保留 2 名指定机组）。"
                        : (HasAnyAirdropItems() ? "当前为“仅乘员”模式，机上无额外乘客（可切换为“乘员与物品”投放货舱物品）。" : "没有可投放的乘客（需保留 2 名指定机组）。"));
                yield return dropCmd;
            }
            yield return AV.Button("停止攻击", "停止射击并悬停或盘旋。", () => { CancelAttack(); CancelPlayerAirdrop(); CancelWorldExit(); flybyActive = false; flybyExiting = false; landingRequested = false; pendingLanding = false; lastBlockedTaxiCell = IntVec3.Invalid; ReleaseReservations(); Loiter(); }, AviationArt.Command("StopTaxing"));
        }
        if (State is FlightState.TaxiOut or FlightState.TaxiIn)
            yield return AV.Button("中止滑行", "停在当前位置并释放跑道预留。", () => AbortGround("滑行已中止。"), AviationArt.Command("StopTaxing"));
    }
    private void TargetHover(AttackKind kind) => TargetWeapon(kind, true);
    public override void ExposeData()
    {
        base.ExposeData(); ExposeOperations(); ExposeAirborneRaid(); ExposeFlyby(); ExposeCrewAndDrop(); Scribe_Values.Look(ref runwayTakeoff, "ravRunwayTakeoff"); Scribe_Deep.Look(ref fixedCannon, "ravFixedCannon"); Scribe_Values.Look(ref State, "state"); Scribe_Values.Look(ref realPos, "realPos"); Scribe_Values.Look(ref yaw, "yaw");
        Scribe_Values.Look(ref airPressure, "ravAirPressure"); Scribe_Values.Look(ref lastPressureTick, "ravLastPressureTick");
        Scribe_Collections.Look(ref mounts, "mounts", LookMode.Deep);
        Scribe_Values.Look(ref hardpointLayoutVersion, "ravHardpointLayoutVersion");
        Scribe_Collections.Look(ref retiredMounts, "ravRetiredMounts", LookMode.Deep);
        Scribe_Collections.Look(ref pendingAmmoRefunds, "ravAmmoRefunds", LookMode.Deep);
        Scribe_Values.Look(ref customName, "ravCustomName"); Scribe_Values.Look(ref aircraftNumber, "ravAircraftNumber");
        Scribe_Values.Look(ref pendingFuelUnload, "ravPendingFuelUnload"); Scribe_Values.Look(ref visualLift, "ravVisualLift", -1);
        Scribe_References.Look(ref homePad, "homePad"); Scribe_References.Look(ref landingPad, "landingPad"); Scribe_References.Look(ref activeRunway, "activeRunway");
        Scribe_Collections.Look(ref taxi, "taxi", LookMode.Value); Scribe_Values.Look(ref taxiIndex, "taxiIndex");
        Scribe_Collections.Look(ref route, "route", LookMode.Value); Scribe_Values.Look(ref routeIndex, "routeIndex");
        Scribe_Values.Look(ref exactMoveRoute, "ravExactMoveRoute");
        Scribe_Values.Look(ref attack, "attack"); Scribe_Values.Look(ref attackStart, "attackStart"); Scribe_Values.Look(ref attackEnd, "attackEnd");
        Scribe_References.Look(ref lockedTarget, "ravLockedTarget"); Scribe_Values.Look(ref requiresTarget, "ravRequiresTarget"); Scribe_Values.Look(ref targetAttackTicks, "ravTargetAttackTicks");
        Scribe_Values.Look(ref attacking, "attacking"); Scribe_Values.Look(ref landingRequested, "landingRequested");
        Scribe_Values.Look(ref pendingLanding, "ravPendingLanding"); Scribe_Values.Look(ref landingReversedOverride, "ravLandingReversedOverride");
        Scribe_Values.Look(ref attackPhase, "attackPhase"); Scribe_Values.Look(ref shotsRemaining, "shotsRemaining"); Scribe_Values.Look(ref shotIndex, "shotIndex");
        Scribe_Values.Look(ref rocketSalvo, "rocketSalvo", 6); Scribe_Collections.Look(ref plannedImpacts, "plannedImpacts", LookMode.Value); Scribe_Values.Look(ref attackExit, "attackExit");
        Scribe_Values.Look(ref attackRunStart, "attackRunStart"); Scribe_Values.Look(ref attackRunEnd, "attackRunEnd"); Scribe_Values.Look(ref attackGeometryVersion, "attackGeometryVersion");
        Scribe_Values.Look(ref loitering, "loitering"); Scribe_Values.Look(ref loiterCenter, "loiterCenter"); Scribe_Values.Look(ref loiterAngle, "loiterAngle"); Scribe_Values.Look(ref loiterDirection, "loiterDirection", 1);
        Scribe_Values.Look(ref raidEntering, "raidEntering"); Scribe_Values.Look(ref raidExiting, "raidExiting"); Scribe_Values.Look(ref raidDuration, "raidDuration", 3600);
        Scribe_Values.Look(ref raid, "raid"); Scribe_Values.Look(ref ageTicks, "ageTicks"); Scribe_Values.Look(ref passes, "passes");
        Scribe_Values.Look(ref phaseTicks, "phaseTicks"); Scribe_Values.Look(ref nextShot, "nextShot");
        Scribe_Values.Look(ref worldDestination, "worldDestination"); Scribe_Values.Look(ref worldDeparture, "worldDeparture");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            if (!returnBaseTile.Valid && homePad?.Spawned == true) returnBaseTile = homePad.Map.Tile;
            mounts ??= new(); route ??= new(); plannedImpacts ??= new(); NormalizeHardpoints(); RefreshCapacity();
            aircraftNumber = Current.Game.GetComponent<AircraftNames>().Register(this, aircraftNumber);
            if (attackPhase == AttackPhase.None) { attack = AttackKind.None; attacking = false; }
            else if (attackPhase == AttackPhase.Hover && (!requiresTarget || lockedTarget == null)) CancelAttack();
            else if (attackPhase is not (AttackPhase.Hover or AttackPhase.Target) && attackGeometryVersion < 1) CancelAttack();
            if (!Heavy)
            {
                // Legacy saves may retain a runway pointer on a VTOL. Release only
                // its own reservation; a fixed-wing aircraft's reservation is untouched.
                if (!UsesRunwayTakeoff) ReleaseRunway();
                loitering = false;
            }
        }
    }
}
