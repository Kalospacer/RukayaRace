using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace RukayaAviation;

public class LoadoutWindow : Window
{
    private readonly Aircraft plane;
    private StoreKind[] draftKinds;
    private int selectedSlot;
    private StoreKind hoveredKind;
    private bool hasHoveredKind;
    private string status = "";
    private Vector2 catalogScroll;

    public override Vector2 InitialSize => new Vector2(plane.IsInterceptor ? 1260 : plane.IsTransport ? 940 : 1080, 820);

    public LoadoutWindow(Aircraft plane)
    {
        this.plane = plane;
        doCloseX = true;
        doCloseButton = false;
        absorbInputAroundWindow = true;
        ResetDraft();
    }

    private void ResetDraft()
    {
        draftKinds = plane.mounts.Select(m => m.kind).ToArray();
        selectedSlot = Mathf.Clamp(selectedSlot, 0, Math.Max(0, draftKinds.Length - 1));
    }

    private bool HasPendingChanges()
    {
        if (draftKinds == null || draftKinds.Length != plane.mounts.Count) return false;
        for (int i = 0; i < draftKinds.Length; i++)
            if (draftKinds[i] != plane.mounts[i].kind) return true;
        return false;
    }

    private (int steel, int components, int changedCount) CalculateApplyCost()
    {
        int steel = 0, comp = 0, changed = 0;
        for (int i = 0; i < draftKinds.Length; i++)
        {
            if (draftKinds[i] == plane.mounts[i].kind) continue;
            changed++;
            if (draftKinds[i] != StoreKind.Empty)
            {
                steel += 10;
                comp += 1;
            }
        }
        return (steel, comp, changed);
    }

    private void ComputeDraftStats(out float mountWeight, out float cargoCap, out int seats, out float maxFuel, out int range, out float perf, out float speed)
    {
        mountWeight = !plane.Heavy ? plane.FixedCannon.Weight : 0f;
        cargoCap = plane.IsTransport ? 6000f : plane.IsInterceptor ? 1200f : 300f;
        seats = plane.BaseSeats;
        int tanks = 0, pods = 0;

        for (int i = 0; i < draftKinds.Length; i++)
        {
            StoreKind k = draftKinds[i];
            int rounds = k == plane.mounts[i].kind ? plane.mounts[i].rounds : 0;
            mountWeight += EstimateStoreWeight(k, rounds);
            if (k == StoreKind.Tank) tanks++;
            else if (k == StoreKind.CargoPod) { cargoCap += 600f; pods++; }
            else if (k == StoreKind.PassengerPod) { seats += 1; cargoCap += 100f; pods++; }
        }
        maxFuel = plane.BaseFuel + tanks * plane.DropTankCapacity;
        range = (plane.IsTransport ? 240 : plane.IsInterceptor ? 180 : 45) + tanks * (plane.IsTransport ? 45 : plane.IsInterceptor ? 35 : 15);
        perf = 1f / (1f + pods * 0.06f + tanks * 0.03f
            + Mathf.Clamp01(((plane.Cargo?.MassUsage ?? 0f) + mountWeight) / plane.TakeoffLimit) * 0.15f);
        speed = (plane.IsTransport ? 14f : plane.IsInterceptor ? 21f : 10f) * perf;
    }

    private static float EstimateStoreWeight(StoreKind kind, int rounds) => kind switch
    {
        StoreKind.Bomb or StoreKind.IncendiaryBomb => rounds * 70f,
        StoreKind.ClusterBomb => rounds * 90f,
        StoreKind.GroundMissile => 25f + rounds * 65f,
        StoreKind.ActiveMatterMissile => 100f + rounds * 450f,
        StoreKind.Rocket => 30f + rounds * 4f,
        StoreKind.Cannon => 90f + rounds * 0.15f,
        StoreKind.Tank => 120f,
        StoreKind.CargoPod => 80f,
        StoreKind.PassengerPod => 120f,
        _ => 0f
    };

    private static string DiffText(string label, float cur, float next, string format, string unit = "")
    {
        if (Mathf.Abs(cur - next) < 0.05f) return $"{label} {cur.ToString(format)}{unit}";
        return $"{label} {cur.ToString(format)} → {next.ToString(format)}{unit}";
    }

    public override void DoWindowContents(Rect rect)
    {
        if (plane.Destroyed) { Close(); return; }
        if (draftKinds == null || draftKinds.Length != plane.mounts.Count) ResetDraft();
        hasHoveredKind = false;

        float width = rect.width - 24f;
        float column = width / plane.mounts.Count;

        // Title
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(12f, 6f, width - 200f, 34f), plane.LabelCap + " — 挂载配置与预览");
        Text.Font = GameFont.Small;

        // Live stats comparison bar
        ComputeDraftStats(out float dMountW, out float dCargoCap, out int dSeats, out float dMaxFuel, out int dRange, out float dPerf, out float dSpeed);
        string line1 = $"{DiffText("货舱上限", plane.CargoCapacity, dCargoCap, "F0", " kg")}（已用 {plane.Cargo.MassUsage:F0}）  ·  {DiffText("挂载", plane.MountWeight, dMountW, "F0", " kg")}  ·  起飞上限 {plane.TakeoffLimit:F0} kg";
        string line2 = $"{DiffText("席位", plane.Seats, dSeats, "F0")}（乘员 {plane.Cargo.innerContainer.OfType<Pawn>().Count()}）  ·  {DiffText("油箱", plane.MaxFuel, dMaxFuel, "F0")}  ·  {DiffText("航程", plane.Range, dRange, "F0")}  ·  {DiffText("速度", plane.Speed, dSpeed, "F1", " 格/秒")}  ·  载荷效率 {dPerf:P0}";
        Widgets.Label(new Rect(12f, 42f, width, 44f), line1 + "\n" + line2);

        // Visual aircraft preview box with mounted stores overlay
        Rect previewBox = new Rect(12f, 90f, width, 210f);
        Widgets.DrawBoxSolid(previewBox, new Color(0.08f, 0.11f, 0.14f));
        Widgets.DrawBox(previewBox);

        float centerX = 12f + width / 2f;
        Rect iconRect = new Rect(centerX - 180f, 94f, 360f, 202f);
        GUI.DrawTexture(iconRect, plane.def.uiIcon, ScaleMode.ScaleToFit);

        // Draw previewed stores on hardpoint positions
        for (int i = 0; i < draftKinds.Length; i++)
        {
            GetPreviewHardpointXY(i, centerX, out float px, out float py);
            StoreKind k = draftKinds[i];
            if (k != StoreKind.Empty)
            {
                Texture2D storeTex = AV.Icon(Hardpoint.Texture(k));
                if (storeTex != null)
                {
                    Vector2 sz = AviationArt.StoreSize(k);
                    float drawW = Mathf.Clamp(sz.x * 26f, 22f, 48f);
                    float drawH = Mathf.Clamp(sz.y * 26f, 22f, 48f);
                    GUI.DrawTexture(new Rect(px - drawW / 2f, py - drawH / 2f + 16f, drawW, drawH), storeTex, ScaleMode.ScaleToFit);
                }
            }
            bool isSelected = i == selectedSlot;
            bool isDirty = draftKinds[i] != plane.mounts[i].kind;
            Color badgeCol = isSelected ? new Color(0.18f, 0.58f, 0.88f) : isDirty ? new Color(0.75f, 0.55f, 0.14f) : new Color(0.1f, 0.1f, 0.1f, 0.85f);
            Rect dotRect = new Rect(px - 11f, py - 11f, 22f, 22f);
            Widgets.DrawBoxSolid(dotRect, badgeCol);
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(dotRect, (i + 1).ToString());
            Text.Anchor = TextAnchor.UpperLeft;
            if (Widgets.ButtonInvisible(dotRect)) selectedSlot = i;
        }

        Widgets.Label(new Rect(24f, 102f, 280f, 70f), plane.IsTransport
            ? "Rukaya_TransportHardpoints".Translate().ToString()
            : plane.Heavy ? "1—7号挂点\n3、4、5号可挂副油箱与吊舱" : "1—5号挂点，含固定机炮\n3号仅限副油箱与吊舱");
        Widgets.Label(new Rect(width - 252f, 102f, 256f, 70f), plane.IsTransport
            ? "Rukaya_TransportPilotRequirement".Translate().ToString()
            : plane.Heavy ? "4号挂点双倍备弹\n活性物质导弹限4号" : "垂直起飞：1100 kg / 18燃料\n跑道起飞：1800 kg / 5燃料");

        // Hardpoint cards row
        float cardY = 308f;
        for (int i = 0; i < plane.mounts.Count; i++)
        {
            int idx = i;
            Hardpoint actual = plane.mounts[i];
            StoreKind shownKind = draftKinds[i];
            bool isSelected = i == selectedSlot;
            bool isDirty = shownKind != actual.kind;
            float x = 12f + i * column;
            float cardW = column - 6f;
            Rect card = new Rect(x, cardY, cardW, 138f);
            Widgets.DrawMenuSection(card);
            if (isSelected) Widgets.DrawBoxSolidWithOutline(card, new Color(0.2f, 0.45f, 0.7f, 0.18f), new Color(0.35f, 0.75f, 1f), 2);
            else if (isDirty) Widgets.DrawBoxSolidWithOutline(card, new Color(0.65f, 0.48f, 0.12f, 0.14f), new Color(0.95f, 0.78f, 0.25f), 1);

            string tag = isDirty ? " [待应用]" : "";
            Widgets.Label(new Rect(x + 8f, cardY + 6f, cardW - 16f, 22f), $"挂点 {i + 1}{tag}");

            if (shownKind != StoreKind.Empty)
                GUI.DrawTexture(new Rect(x + 8f, cardY + 32f, 30f, 34f), AV.Icon(Hardpoint.Texture(shownKind)), ScaleMode.ScaleToFit);

            Rect pickBtn = new Rect(x + 40f, cardY + 32f, cardW - 46f, 34f);
            if (Widgets.ButtonText(pickBtn, Hardpoint.Name(shownKind).Split('（')[0]))
                selectedSlot = idx;

            int shownCap = plane.StoreCapacity(i, shownKind);
            int shownRounds = isDirty ? 0 : actual.rounds;
            Widgets.Label(new Rect(x + 8f, cardY + 72f, cardW - 16f, 22f), shownCap > 0 ? $"备弹 {shownRounds}/{shownCap}" : $"满载重 {EstimateStoreWeight(shownKind, shownCap):F0} kg");

            if (!isDirty && plane.StoreCapacity(i, actual.kind) > 0)
            {
                Rect rearmRect = new Rect(x + 8f, cardY + 100f, cardW - 16f, 28f);
                if (Widgets.ButtonText(rearmRect, "补充弹药")) Rearm(idx);
                var costs = Ordnance.RearmCost(actual.kind, Math.Max(0, plane.StoreCapacity(i, actual.kind) - actual.rounds));
                TooltipHandler.TipRegion(rearmRect, costs.Any(c => c.count > 0) ? "补满需要：" + string.Join("、", costs.Where(c => c.count > 0).Select(c => $"{c.count} {c.def.LabelCap}")) : "弹药已满。");
            }
            else if (isDirty)
            {
                GUI.color = new Color(0.95f, 0.82f, 0.35f);
                Widgets.Label(new Rect(x + 8f, cardY + 102f, cardW - 16f, 24f), "点击下方应用生效");
                GUI.color = Color.white;
            }
            if (Widgets.ButtonInvisible(new Rect(x, cardY, cardW, 96f))) selectedSlot = idx;
        }

        // Fixed cannon row (light fighter)
        float selectorTop = 454f;
        if (!plane.Heavy)
        {
            Widgets.Label(new Rect(16f, selectorTop, 420f, 28f), $"固定机炮 · 中线 · 备弹 {plane.FixedCannon.rounds}/160（不可更换）");
            Rect cannonBtn = new Rect(446f, selectorTop, 160f, 28f);
            if (Widgets.ButtonText(cannonBtn, "补充机炮弹药")) Rearm(-1);
            TooltipHandler.TipRegion(cannonBtn, "每20发消耗1钢铁；固定机炮不可更换或拆除。");
            selectorTop += 34f;
        }

        // Bottom half: Left = selectable catalog for selectedSlot; Right = live detailed preview card
        float selectorHeight = rect.height - selectorTop - 86f;
        float leftW = Mathf.Clamp(width * 0.44f, 340f, 480f);
        Rect leftPanel = new Rect(12f, selectorTop, leftW, selectorHeight);
        Rect rightPanel = new Rect(12f + leftW + 10f, selectorTop, width - leftW - 10f, selectorHeight);
        DrawStoreCatalog(leftPanel);
        StoreKind detailKind = hasHoveredKind ? hoveredKind : draftKinds[selectedSlot];
        DrawStoreDetailsCard(rightPanel, selectedSlot, detailKind);

        // Footer: status + Apply / Reset / Close
        float footerY = rect.height - 76f;
        Widgets.Label(new Rect(14f, footerY, width, 24f), string.IsNullOrEmpty(status)
            ? "选择挂点后可在下方自由预览外观与属性，点击“应用更改”后才会消耗材料（每处新增/更换消耗 10 钢铁、1 工业组件，18 格内）。"
            : status);

        float btnY = rect.height - 44f;
        var (needSteel, needComp, changed) = CalculateApplyCost();
        bool dirty = changed > 0;
        Rect applyBtn = new Rect(12f, btnY, 270f, 36f);
        string applyLabel = !dirty ? "无待应用更改"
            : (needSteel > 0 || needComp > 0) ? $"应用更改（{needSteel} 钢铁、{needComp} 组件）" : "应用更改（免费拆卸）";
        if (dirty) GUI.color = new Color(0.75f, 1f, 0.8f);
        if (Widgets.ButtonText(applyBtn, applyLabel, active: dirty))
            TryApplyDraft();
        GUI.color = Color.white;

        if (Widgets.ButtonText(new Rect(292f, btnY, 130f, 36f), "重置草稿", active: dirty))
        {
            ResetDraft();
            status = "已还原为当前实际挂载配置。";
        }

        if (Widgets.ButtonText(new Rect(rect.width - 142f, btnY, 130f, 36f), "关闭"))
            Close();
    }

    private void GetPreviewHardpointXY(int i, float centerX, out float px, out float py)
    {
        if (plane.IsTransport)
        {
            px = centerX + (i == 0 ? -56f : 56f);
            py = 190f;
            return;
        }
        float offset = i - plane.CenterHardpoint;
        px = centerX + offset * (plane.Heavy ? 38f : 42f);
        py = 216f + (plane.CenterHardpoint - Mathf.Abs(offset)) * 11f;
    }

    private void DrawStoreCatalog(Rect rect)
    {
        Widgets.DrawMenuSection(rect);
        Rect inner = rect.ContractedBy(8f);
        Widgets.Label(new Rect(inner.x, inner.y, inner.width, 24f), $"挂点 {selectedSlot + 1} 可选挂载（点击预览，应用前不扣材料）");
        List<StoreKind> allowed = Enum.GetValues<StoreKind>().Where(k => plane.CanMount(selectedSlot, k)).ToList();

        Rect listOut = new Rect(inner.x, inner.y + 28f, inner.width, inner.height - 28f);
        Rect listView = new Rect(0f, 0f, listOut.width - 16f, allowed.Count * 34f);
        Widgets.BeginScrollView(listOut, ref catalogScroll, listView);
        float y = 0f;
        for (int i = 0; i < allowed.Count; i++)
        {
            StoreKind k = allowed[i];
            Rect row = new Rect(0f, y, listView.width, 32f);
            bool selected = draftKinds[selectedSlot] == k;
            bool installed = plane.mounts[selectedSlot].kind == k;
            if (selected) Widgets.DrawBoxSolidWithOutline(row, new Color(0.22f, 0.45f, 0.68f, 0.35f), new Color(0.45f, 0.8f, 1f), 1);
            else if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);

            if (Mouse.IsOver(row))
            {
                hoveredKind = k;
                hasHoveredKind = true;
            }
            if (k != StoreKind.Empty)
                GUI.DrawTexture(new Rect(4f, y + 2f, 28f, 28f), AV.Icon(Hardpoint.Texture(k)), ScaleMode.ScaleToFit);

            Text.Anchor = TextAnchor.MiddleLeft;
            string suffix = installed ? "（当前已装）" : selected ? "（已选草稿）" : "";
            Widgets.Label(new Rect(38f, y, listView.width - 44f, 32f), Hardpoint.Name(k) + suffix);
            Text.Anchor = TextAnchor.UpperLeft;

            if (Widgets.ButtonInvisible(row))
            {
                if (plane.State != FlightState.Parked) status = "请先降落后再修改挂载。";
                else { draftKinds[selectedSlot] = k; status = ""; }
            }
            y += 34f;
        }
        Widgets.EndScrollView();
    }

    private void DrawStoreDetailsCard(Rect rect, int slotIndex, StoreKind kind)
    {
        Widgets.DrawMenuSection(rect);
        Rect inner = rect.ContractedBy(12f);
        float curY = inner.y;

        if (kind != StoreKind.Empty)
            GUI.DrawTexture(new Rect(inner.x, curY, 56f, 56f), AV.Icon(Hardpoint.Texture(kind)), ScaleMode.ScaleToFit);
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(inner.x + 68f, curY + 2f, inner.width - 70f, 32f), Hardpoint.Name(kind));
        Text.Font = GameFont.Small;
        Widgets.Label(new Rect(inner.x + 68f, curY + 34f, inner.width - 70f, 24f), StoreRoleSummary(kind));
        curY += 68f;

        Widgets.DrawLineHorizontal(inner.x, curY, inner.width);
        curY += 10f;

        int cap = plane.StoreCapacity(slotIndex, kind);
        float emptyW = EstimateStoreWeight(kind, 0);
        float fullW = EstimateStoreWeight(kind, cap);
        List<string> lines = new();

        if (kind == StoreKind.Empty)
        {
            lines.Add("• 拆卸此挂点，减轻机体负载并提升飞行速度与载荷效率。");
            lines.Add("• 拆卸不消耗钢铁或组件。");
        }
        else if (kind == StoreKind.Tank)
        {
            lines.Add($"• 燃料容量：+{plane.DropTankCapacity:F0} 单位化合燃料");
            lines.Add($"• 航程增益：+{(plane.IsTransport ? 45 : plane.IsInterceptor ? 35 : 15)} 格");
            lines.Add($"• 挂载自重：{emptyW:F0} kg（略微降低载荷效率与航速）");
            lines.Add("• 拆卸副油箱时，多余燃油会安全卸出为地面化合燃料。");
        }
        else if (kind == StoreKind.CargoPod)
        {
            lines.Add("• 货舱容量：+600 kg");
            lines.Add($"• 挂载自重：{emptyW:F0} kg（会小幅降低飞行速度）");
        }
        else if (kind == StoreKind.PassengerPod)
        {
            lines.Add("• 乘员席位：+1 席，货舱容量：+100 kg");
            lines.Add($"• 挂载自重：{emptyW:F0} kg（会小幅降低飞行速度）");
        }
        else
        {
            AttackKind attackKind = StoreToAttack(kind);
            ThingDef projDef = attackKind != AttackKind.None ? Ordnance.ProjectileDef(attackKind) : null;
            lines.Add($"• 本挂点备弹上限：{cap} 发" + (plane.IsInterceptor && slotIndex == plane.CenterHardpoint && cap > Hardpoint.Capacity(kind) ? "（4号中线挂点双倍容量）" : ""));
            lines.Add($"• 挂载重量：空架 {emptyW:F0} kg / 满弹 {fullW:F0} kg");

            if (projDef?.projectile != null)
            {
                AviationWarheadExtension warhead = projDef.GetModExtension<AviationWarheadExtension>();
                ClusterProjectileExtension cluster = projDef.GetModExtension<ClusterProjectileExtension>();
                if (cluster != null && cluster.fragmentProjectile?.projectile != null)
                {
                    var frag = cluster.fragmentProjectile.projectile;
                    lines.Add($"• 子弹药：{cluster.fragmentCount} 枚子炸弹，散布半径 {cluster.fragmentSearchRadius:F1} 格");
                    lines.Add($"• 单枚子炸弹：伤害 {frag.GetDamageAmount((Thing)null)} / 穿甲 {frag.GetArmorPenetration():P0} / 爆破半径 {frag.explosionRadius:F1} 格");
                }
                else
                {
                    if (warhead != null && warhead.directDamage > 0f)
                        lines.Add($"• 直击弹头：伤害 {warhead.directDamage:F0} / 穿甲 {warhead.directArmorPenetration:P0}");
                    string radiusText = projDef.projectile.explosionRadius > 0.1f ? $" / 爆破半径 {projDef.projectile.explosionRadius:F1} 格" : " / 精准直击";
                    lines.Add($"• 弹药威力：伤害 {projDef.projectile.GetDamageAmount((Thing)null)} / 穿甲 {projDef.projectile.GetArmorPenetration():P0}{radiusText}");
                }
            }
            var fullCost = Ordnance.RearmCost(kind, cap);
            if (fullCost.Count > 0)
                lines.Add("• 补满弹药消耗：" + string.Join("、", fullCost.Select(c => $"{c.count} {c.def.LabelCap}")));
        }

        lines.Add("• 更换此挂点安装耗材：" + (kind == StoreKind.Empty ? "无（免费拆卸）" : "10 钢铁、1 工业组件"));
        Widgets.Label(new Rect(inner.x, curY, inner.width, inner.yMax - curY), string.Join("\n", lines));
    }

    private static AttackKind StoreToAttack(StoreKind k) => k switch
    {
        StoreKind.Bomb => AttackKind.Bomb,
        StoreKind.IncendiaryBomb => AttackKind.IncendiaryBomb,
        StoreKind.ClusterBomb => AttackKind.ClusterBomb,
        StoreKind.Rocket => AttackKind.Rocket,
        StoreKind.Cannon => AttackKind.Cannon,
        StoreKind.GroundMissile => AttackKind.GroundMissile,
        StoreKind.ActiveMatterMissile => AttackKind.ActiveMatterMissile,
        _ => AttackKind.None
    };

    private static string StoreRoleSummary(StoreKind k) => k switch
    {
        StoreKind.Bomb => "常规对地高爆航弹，适合摧毁工事与密集阵地",
        StoreKind.IncendiaryBomb => "大范围纵火燃烧弹，适合封锁区域与清理敌军掩体",
        StoreKind.ClusterBomb => "广域集束反人员航弹，优先覆盖敌方步兵集群",
        StoreKind.Rocket => "高速齐射火箭巢，兼顾范围压制与定点打击",
        StoreKind.Cannon => "高射速航空机炮吊舱，弹药充足且穿甲优良",
        StoreKind.GroundMissile => "制导高穿甲反装甲导弹，精准点杀重甲机械体与炮台",
        StoreKind.ActiveMatterMissile => "战略级超大当量毁伤导弹，仅限截击机 4 号中线挂点",
        StoreKind.Tank => "外挂副油箱，大幅延长航程与滞空时间",
        StoreKind.CargoPod => "外挂货物吊舱，扩展机载货舱载重上限",
        StoreKind.PassengerPod => "外挂人员吊舱，增加 1 名乘员席位与少量载重",
        _ => "不挂载任何外挂物，保持最佳机动性与航速"
    };

    private void TryApplyDraft()
    {
        if (plane.State != FlightState.Parked) { status = "请先降落后再应用挂载更改。"; return; }
        if (!HasPendingChanges()) return;

        // Validate hardpoint compatibility and capacity constraints as a batch.
        ComputeDraftStats(out _, out float newCap, out int newSeats, out _, out _, out _, out _);
        for (int i = 0; i < draftKinds.Length; i++)
        {
            if (!plane.CanMount(i, draftKinds[i])) { status = $"挂点 {i + 1} 无法安装 {Hardpoint.Name(draftKinds[i])}。"; return; }
        }
        if (plane.Cargo.innerContainer.OfType<Pawn>().Count() > newSeats || plane.Cargo.MassUsage > newCap)
        {
            status = "请先卸下部分乘员或货物；应用后席位或货舱容量不足。";
            return;
        }

        bool willLoseAmmo = false;
        for (int i = 0; i < draftKinds.Length; i++)
            if (draftKinds[i] != plane.mounts[i].kind && plane.mounts[i].rounds > 0)
                willLoseAmmo = true;

        if (willLoseAmmo)
        {
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("即将更换的挂点中仍有剩余弹药，应用后会清除这些剩余弹药。确认继续？", ApplyDraftConfirmed));
            return;
        }
        ApplyDraftConfirmed();
    }

    private void ApplyDraftConfirmed()
    {
        if (plane.State != FlightState.Parked) return;
        var (needSteel, needComp, _) = CalculateApplyCost();
        if (!DebugSettings.godMode)
        {
            if (needSteel > 0 && !Has(ThingDefOf.Steel, needSteel) || needComp > 0 && !Has(ThingDefOf.ComponentIndustrial, needComp))
            {
                status = $"缺少安装材料：需要 {needSteel} 钢铁、{needComp} 工业组件（飞机 18 格内）。";
                return;
            }
            if (needSteel > 0) AV.Spend(plane.Map, plane.Position, ThingDefOf.Steel, needSteel);
            if (needComp > 0) AV.Spend(plane.Map, plane.Position, ThingDefOf.ComponentIndustrial, needComp);
        }

        for (int i = 0; i < draftKinds.Length; i++)
        {
            Hardpoint m = plane.mounts[i];
            if (m.kind == draftKinds[i]) continue;
            if (m.kind == StoreKind.Tank) plane.RemoveDropTankFuel();
            m.kind = draftKinds[i];
            m.rounds = 0;
        }
        plane.RefreshCapacity();
        ResetDraft();
        status = "挂载配置已应用完成。";
    }

    public void Install(int index, StoreKind kind)
    {
        if (plane.State != FlightState.Parked || index < 0 || index >= plane.mounts.Count) return;
        if (!plane.CanMount(index, kind)) { status = "此挂点无法安装该挂载。"; return; }
        draftKinds[index] = kind;
        TryApplyDraft();
    }

    private bool Has(ThingDef def, int n) => plane.Map.listerThings.ThingsOfDef(def)
        .Where(t => !t.IsForbidden(Faction.OfPlayer) && t.Position.InHorDistOf(plane.Position, 18)).Sum(t => t.stackCount) >= n;

    public void Rearm(int index)
    {
        if (plane.State != FlightState.Parked) { status = "请先降落。"; return; }
        if (index < 0 && plane.Heavy || index >= plane.mounts.Count) return;
        Hardpoint m = index < 0 ? plane.FixedCannon : plane.mounts[index];
        int n = (index < 0 ? 160 : plane.StoreCapacity(index, m.kind)) - m.rounds;
        if (n <= 0) return;
        if (DebugSettings.godMode) { m.rounds += n; status = "弹药补给完成。"; return; }
        var costs = Ordnance.RearmCost(m.kind, n);
        if (costs.Count == 0) return;
        if (costs.Any(c => !Has(c.def, c.count)))
        { status = "需要：" + string.Join("、", costs.Select(c => $"{c.count} {c.def.LabelCap}")); return; }
        foreach (var c in costs) AV.Spend(plane.Map, plane.Position, c.def, c.count);
        m.rounds += n; status = "弹药补给完成。";
    }
}
