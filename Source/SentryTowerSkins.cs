using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace ShootingWall
{
    /// <summary>
    /// 塔型外观皮肤注册表：按塔建筑 defName 分族注册（哨戒塔 10 款 / 炮塔 正面+镜像）。
    /// 每座塔实例各自持有 skinIdx（随存档 ExposeData 持久化），互不影响。
    /// 每个 skin 克隆一份所属 def 的 GraphicData（继承 drawSize/drawOffset/shader）——
    /// 1.7 的 drawOffset 在 Graphic.Draw 内部经 DrawOffsetForRot 应用，裸 Graphic_Single 会丢 offset。
    /// </summary>
    public static class SentryTowerSkins
    {
        // ---------- 哨戒塔（Turret_SentryTower）----------
        private static readonly string[] SentryPaths =
        {
            ShootingWallMod.TexFront,
            ShootingWallMod.TexSide,
            ShootingWallMod.TexTop,
            ShootingWallMod.TexDiag,
            ShootingWallMod.TexFrontView,
            ShootingWallMod.TexScout,
            ShootingWallMod.TexSideM,
            ShootingWallMod.TexTopM,
            ShootingWallMod.TexDiagM,
            ShootingWallMod.TexScoutM
        };

        // 皮肤标签键：双语走 Keyed（SW_Skin_*），访问时翻译
        private static readonly string[] SentryLabelKeys =
        {
            "SW_Skin_Front", "SW_Skin_Side", "SW_Skin_Top", "SW_Skin_Angled", "SW_Skin_FrontView", "SW_Skin_Scout",
            "SW_Skin_SideM", "SW_Skin_TopM", "SW_Skin_AngledM", "SW_Skin_ScoutM"
        };

        // ---------- 炮塔（Turret_BombardTower）----------
        private static readonly string[] BombardPaths =
        {
            "Things/Building/Security/BombardTower",
            "Things/Building/Security/BombardTower_M"
        };

        private static readonly string[] BombardLabelKeys = { "SW_Skin_Front", "SW_Skin_Mirror" };

        private static readonly Dictionary<string, GraphicData> gdCache = new Dictionary<string, GraphicData>();

        /// <summary>某塔族的皮肤路径列表。</summary>
        public static string[] PathsFor(string towerDefName)
        {
            return towerDefName == "Turret_BombardTower" ? BombardPaths : SentryPaths;
        }

        /// <summary>某塔族的皮肤标签列表（Keyed 键）。</summary>
        public static string[] LabelsFor(string towerDefName)
        {
            return towerDefName == "Turret_BombardTower" ? BombardLabelKeys : SentryLabelKeys;
        }

        /// <summary>取某塔族第 idx 套外观的 Graphic（按 texPath 缓存）。</summary>
        public static Graphic GetGraphic(string towerDefName, int idx)
        {
            string[] paths = PathsFor(towerDefName);
            if (idx < 0 || idx >= paths.Length)
            {
                idx = 0;
            }
            string tex = paths[idx];
            if (!gdCache.TryGetValue(tex, out GraphicData gd) || gd == null)
            {
                // 以所属 def 的 graphicData 为模板克隆，只换 texPath（尺寸/偏移/着色器全跟随 def）
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(towerDefName);
                GraphicData src = def?.graphicData;
                gd = new GraphicData();
                gd.graphicClass = typeof(Graphic_Single);
                gd.texPath = tex;
                if (src != null)
                {
                    gd.drawSize = src.drawSize;
                    gd.drawOffset = src.drawOffset;
                    gd.shaderType = src.shaderType;
                    gd.color = src.color;
                }
                if (gd.drawSize.x <= 0f)
                {
                    gd.drawSize = new Vector2(7.36f, 7.36f);
                }
                gdCache[tex] = gd;
            }
            return gd.Graphic;
        }
    }

    /// <summary>
    /// 选中塔后的"更换外观"指令：点开浮窗选一套，只影响这一座塔。
    /// </summary>
    public class Command_SelectTowerSkin : Command
    {
        public Building_TurretGun_Sentry tower;

        public override void ProcessInput(Event ev)
        {
            base.ProcessInput(ev);
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            string[] labels = SentryTowerSkins.LabelsFor(tower.def.defName);
            for (int i = 0; i < labels.Length; i++)
            {
                int idx = i;
                string label = labels[idx].Translate();
                if (idx == tower.SkinIdx)
                {
                    label = "SW_Skin_Current".Translate(label);
                }
                options.Add(new FloatMenuOption(label, delegate
                {
                    tower.SetSkin(idx);
                }));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }
    }
}
