using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 全灭判定修复（用户工坊反馈：全员进塔触发"没人了"失败结局）。
    ///
    /// 原理（1.7 反编译定罪）：
    /// - GameEnder.CheckOrUpdateGameOver 数殖民者用的是 mapPawns.FreeColonistsSpawnedOrInPlayerEjectablePodsCount，
    ///   只认"地图上已生成"或"在可弹出舱体里"（cryptosleep 棺/运输舱/Building_Enterable/生物雕塑舱）。
    ///   本 mod 塔的 ThingOwner 两者都不沾 → 塔里的人对全灭判定隐形。
    /// - 检查是事件驱动（Pawn.SpawnSetup / Destroy / SetFaction / 绑架登记时触发），
    ///   袭击中有人死亡或被绑走、或有任何 Pawn 出生时，若全员都在塔里 → gameEnding=true
    ///   → GameEndTick 每 tick 倒计时 400 → 弹 "GameOverEveryoneDead" 失败信件。
    ///
    /// 修法：双后缀补丁 + 塔侧静态登记表（零扫描）。
    /// - CheckOrUpdateGameOver 后缀：判定翻 true 且塔里有活自由殖民者 → 翻回 false。
    /// - GameEndTick 后缀：兜底时序缝隙（DeSpawn 先于入容器的瞬间检查已翻 true 无人纠正），
    ///   每 tick 只多读一个 bool，gameEnding=false 时直接返回。
    /// </summary>
    [StaticConstructorOnStartup]
    public static class ShootingWallHarmony
    {
        static ShootingWallHarmony()
        {
            new Harmony("decrabbits.shootingwall").PatchAll();
        }
    }

    [HarmonyPatch(typeof(GameEnder), nameof(GameEnder.CheckOrUpdateGameOver))]
    public static class GameEnder_Check_TowerHeldPatch
    {
        public static void Postfix(GameEnder __instance)
        {
            if (__instance.gameEnding && Building_TurretGun_Sentry.AnyFreeColonistInsideTower)
            {
                __instance.gameEnding = false;
            }
        }
    }

    [HarmonyPatch(typeof(GameEnder), nameof(GameEnder.GameEndTick))]
    public static class GameEnder_Tick_TowerHeldPatch
    {
        public static void Postfix(GameEnder __instance)
        {
            if (__instance.gameEnding && Building_TurretGun_Sentry.AnyFreeColonistInsideTower)
            {
                __instance.gameEnding = false;
            }
        }
    }
}
