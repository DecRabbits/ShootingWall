using RimWorld;
using Verse;

namespace ShootingWall
{
    /// <summary>逐塔可购科技索引（存塔实例的位掩码，随存档持久化）。</summary>
    public static class TowerUpgradeIdx
    {
        public const int Fortify = 0;   // 加固工事（石匠）：耐久 ×1.3
        public const int Lens = 1;      // 瞭望镜：本塔索敌射程 +6
        public const int Drill = 2;     // 炮组操练：本塔冷却 ×0.85
        public const int Count = 3;
    }

    /// <summary>
    /// 逐塔可购科技的静态描述表。分工原则（用户定稿）：
    /// 弹药/透镜产制 = 全局供应链科技（研究完成全体受益）；
    /// 塔身上的工程（石匠加固、登高装镜、炮组操练）= 塔自己的事——
    /// 研究只解锁"能不能买"，购买后消耗材料、石匠逐塔施工，进度实装，禁止虚空攀升。
    /// </summary>
    public static class TowerUpgrades
    {
        public struct Info
        {
            public string LabelKey;
            public string DescKey;
            /// <summary>完工后实际生效的数值效果（gizmo 悬停/信息卡展示；Desc 保持设定文案不写数值）。</summary>
            public string EffectKey;
            public string ResearchName;
            public string Mat1Name;
            public int Mat1Count;
            public string Mat2Name;
            public int Mat2Count;
            public float WorkTotal;
            public string DoneKey;
            public string IconPath;

            // 双语：实际文案从 Keyed 翻译表取（访问时翻译，切换语言即时生效）
            public string Label => LabelKey.Translate();
            public string Desc => DescKey.Translate();
            public string Effect => EffectKey.Translate();
            public string DoneMsg => DoneKey.Translate();
        }

        public static readonly Info[] All = new Info[TowerUpgradeIdx.Count]
        {
            new Info
            {
                LabelKey = "SW_Upgrade_Fortify_Label",
                DescKey = "SW_Upgrade_Fortify_Desc",
                EffectKey = "SW_Upgrade_Fortify_Effect",
                ResearchName = "ShootingWall_Fortify",
                Mat1Name = "Steel", Mat1Count = 150,
                Mat2Name = "WoodLog", Mat2Count = 250,
                WorkTotal = 3000f,
                DoneKey = "SW_Upgrade_Fortify_Done",
                IconPath = "Things/Building/Linked/WallBricks_MenuIcon"
            },
            new Info
            {
                LabelKey = "SW_Upgrade_Lens_Label",
                DescKey = "SW_Upgrade_Lens_Desc",
                EffectKey = "SW_Upgrade_Lens_Effect",
                ResearchName = "ShootingWall_Lookout",
                Mat1Name = "Silver", Mat1Count = 200,
                Mat2Name = "Steel", Mat2Count = 50,
                WorkTotal = 2200f,
                DoneKey = "SW_Upgrade_Lens_Done",
                IconPath = "Things/Building/Joy/Telescope"
            },
            new Info
            {
                LabelKey = "SW_Upgrade_Drill_Label",
                DescKey = "SW_Upgrade_Drill_Desc",
                EffectKey = "SW_Upgrade_Drill_Effect",
                ResearchName = "ShootingWall_RapidReload",
                Mat1Name = "Silver", Mat1Count = 300,
                Mat2Name = null, Mat2Count = 0,
                WorkTotal = 2600f,
                DoneKey = "SW_Upgrade_Drill_Done",
                IconPath = "Things/Item/Book/Schematic/Schematic"
            }
        };

        /// <summary>gizmo 图标：各科技专属原版图，缺失时统一退回塔激活图标。</summary>
        public static UnityEngine.Texture2D Icon(int idx)
        {
            UnityEngine.Texture2D t = ContentFinder<UnityEngine.Texture2D>.Get(All[idx].IconPath, false);
            return t ?? ContentFinder<UnityEngine.Texture2D>.Get("UI/Commands/ActivateTurret", false);
        }

        private static bool Fin(string defName)
        {
            ResearchProjectDef d = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(defName);
            return d != null && d.IsFinished;
        }

        public static bool Unlocked(int idx)
        {
            return idx >= 0 && idx < All.Length && Fin(All[idx].ResearchName);
        }

        /// <summary>找活器跳过用：三项研究一项都没完成就不扫描。</summary>
        public static bool AnyUnlocked()
        {
            for (int i = 0; i < All.Length; i++)
            {
                if (Unlocked(i))
                {
                    return true;
                }
            }
            return false;
        }

        public static ThingDef MatDef(int idx, int slot)
        {
            string name = slot == 0 ? All[idx].Mat1Name : All[idx].Mat2Name;
            return name == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(name);
        }

        public static int MatCount(int idx, int slot)
        {
            return slot == 0 ? All[idx].Mat1Count : All[idx].Mat2Count;
        }
    }
}
