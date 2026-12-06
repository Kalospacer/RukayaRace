using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RukayaAviation;

/// <summary>
/// Prevents overhead/mortar turrets from targeting airborne aircraft, including the 50% random
/// colonist-building branch in <see cref="Building_TurretGun.TryFindNewTarget"/>.
/// </summary>
[HarmonyPatch(typeof(Building_TurretGun), "IsValidTarget")]
public static class Patch_Building_TurretGun_IsValidTarget_AirborneMortar
{
    [HarmonyPostfix]
    public static void Postfix(Building_TurretGun __instance, Thing t, ref bool __result)
    {
        if (!__result || t is not Aircraft plane || !plane.Airborne) return;
        if (__instance?.AttackVerb?.ProjectileFliesOverhead() == true)
            __result = false;
    }
}

[HarmonyPatch(typeof(Building_TurretGun), nameof(Building_TurretGun.TryFindNewTarget))]
public static class Patch_Building_TurretGun_TryFindNewTarget_AirborneMortar
{
    [HarmonyPostfix]
    public static void Postfix(Building_TurretGun __instance, ref LocalTargetInfo __result)
    {
        if (!__result.IsValid || __result.Thing is not Aircraft plane || !plane.Airborne) return;
        Verb verb = __instance?.AttackVerb;
        if (verb == null || !verb.ProjectileFliesOverhead()) return;

        // Re-pick from non-airborne colonist buildings within mortar range, falling back to normal target scan.
        Map map = __instance.Map;
        Faction faction = __instance.Faction;
        if (map != null && faction != null && faction.HostileTo(Faction.OfPlayer))
        {
            float range = verb.EffectiveRange;
            if (map.listerBuildings.allBuildingsColonist.Where(b =>
            {
                if (b is Aircraft a && a.Airborne) return false;
                float minRange = verb.verbProps.EffectiveMinRange(b, __instance);
                float distSq = b.Position.DistanceToSquared(__instance.Position);
                return distSq > minRange * minRange && distSq < range * range;
            }).TryRandomElement(out Building replacement))
            {
                __result = replacement;
                return;
            }
        }

        __result = LocalTargetInfo.Invalid;
    }
}
