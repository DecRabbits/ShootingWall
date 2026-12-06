using RimWorld;
using UnityEngine;
using Verse;

namespace ShootingWall
{
    public class ShootingWallModSettings : ModSettings
    {
        /// <summary>DEV 强制射击按钮开关（默认关；与 Prefs.DevMode 双门控）。</summary>
        public bool devForceFire = false;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref devForceFire, "devForceFire", false);
        }
    }

    public class ShootingWallMod : Mod
    {
        public const string TexFront = "Things/Building/Security/SentryTower_Front";
        public const string TexSide = "Things/Building/Security/SentryTower_Side";
        public const string TexTop = "Things/Building/Security/SentryTower_Top";
        public const string TexDiag = "Things/Building/Security/SentryTower_Diag";
        public const string TexFrontView = "Things/Building/Security/SentryTower_FrontView";
        public const string TexScout = "Things/Building/Security/SentryTower_Scout";
        public const string TexSideM = "Things/Building/Security/SentryTower_Side_M";
        public const string TexTopM = "Things/Building/Security/SentryTower_Top_M";
        public const string TexDiagM = "Things/Building/Security/SentryTower_Diag_M";
        public const string TexScoutM = "Things/Building/Security/SentryTower_Scout_M";

        public static ShootingWallModSettings Settings { get; private set; }

        public ShootingWallMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<ShootingWallModSettings>();
        }

        public override string SettingsCategory()
        {
            return "SW_SettingsTab".Translate();
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Listing_Standard list = new Listing_Standard();
            list.Begin(inRect);
            bool dev = Settings.devForceFire;
            list.CheckboxLabeled(
                "SW_DevForceFireSetting".Translate(),
                ref dev,
                "SW_DevForceFireSettingTip".Translate());
            Settings.devForceFire = dev;
            list.End();
            base.DoSettingsWindowContents(inRect);
        }
    }
}
