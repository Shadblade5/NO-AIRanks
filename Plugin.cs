using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System.Collections.Generic;
using System.Linq;

namespace AIRanks
{
    [BepInPlugin(Guid, "AI Rank Restrictions", "1.2.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.airstudio.ai.rankrestrictions";

        private ConfigEntry<RankMode> RankingMode;
        private ConfigEntry<bool> EnableRankGating;
        private ConfigEntry<int> StaticAIRank;
        private ConfigEntry<float[]> DynamicRankThresholds;

        public enum RankMode { Static, Dynamic }

        internal static Plugin Instance;
        internal static BepInEx.Logging.ManualLogSource Log;

        /// <summary>
        /// Set while FactionHQ.DeployAIAircraft() is running so the spawn gate knows
        /// WHICH faction is spawning. All of this runs synchronously on Unity's main
        /// thread, so a simple static field is safe here.
        /// </summary>
        internal static FactionHQ CurrentAIHQ;

        // Cache of last known AI rank per faction HQ, used only for change logging.
        internal static readonly Dictionary<FactionHQ, int> LastLoggedRank = new Dictionary<FactionHQ, int>();

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            EnableRankGating = Config.Bind("General", "Enable AI Rank Gating", true,
                "Block aircraft that require a higher rank than the faction has earned.");

            RankingMode = Config.Bind("General", "AI Rank Calculation Mode", RankMode.Static,
                "Static: one fixed rank cap for all AI. Dynamic: each faction's AI rank scales with its own score via the custom thresholds below.");

            StaticAIRank = Config.Bind("General", "Max Allowed Aircraft Rank (Mode A)", 6,
                "Maximum aircraft tier that can spawn when using static mode (1=lowest, 6=highest).");

            DynamicRankThresholds = Config.Bind("General", "Dynamic Rank Thresholds",
                new float[] { 5000f, 15000f, 30000f, 50000f, 75000f },
                "Score thresholds for dynamic mode. Index 0 = score needed for rank 2, index 4 = score for rank 6. " +
                "Below all thresholds = rank 1. Empty list disables AI rank gating in dynamic mode.");

            ApplyHarmonyPatches();
        }

        private void ApplyHarmonyPatches()
        {
            var harmony = new Harmony(Guid);

            // THE AI SPAWN GATE. FactionHQ.DeployAIAircraft() calls Airbase.TrySpawnAircraft(null, ...)
            // with a null player for AI units; real players always pass their Player object.
            var trySpawnMethod = AccessTools.Method(typeof(Airbase), "TrySpawnAircraft");
            if (trySpawnMethod != null)
            {
                harmony.Patch(trySpawnMethod, prefix: new HarmonyMethod(typeof(AIGatePatch), nameof(AIGatePatch.Prefix)));
                Logger.LogInfo("Patched Airbase.TrySpawnAircraft for AI rank gate");
            }
            else
            {
                Logger.LogError("Airbase.TrySpawnAircraft not found - THIS IS THE CRITICAL PATCH FOR AI SPAWNING");
            }

            // Faction context: remember which HQ is deploying AI aircraft so dynamic mode can
            // read THAT faction's score. DeployAIAircraft -> TrySpawnAircraft is synchronous.
            var deployMethod = AccessTools.Method(typeof(FactionHQ), "DeployAIAircraft");
            if (deployMethod != null)
            {
                harmony.Patch(deployMethod,
                    prefix: new HarmonyMethod(typeof(FactionContextTracker), nameof(FactionContextTracker.Begin)),
                    finalizer: new HarmonyMethod(typeof(FactionContextTracker), nameof(FactionContextTracker.End)));
                Logger.LogInfo("Patched FactionHQ.DeployAIAircraft for faction context tracking");
            }
            else
            {
                Logger.LogWarning("FactionHQ.DeployAIAircraft not found - dynamic mode will fall back to the lowest-ranked faction");
            }

            // Score tracker: AddScore() funnels into SetScore(), so patching SetScore covers every path.
            // Used only to log rank-ups in real time; gating itself reads the score live at spawn time.
            var setScoreMethod = AccessTools.Method(typeof(FactionHQ), "SetScore");
            if (setScoreMethod != null)
            {
                harmony.Patch(setScoreMethod, postfix: new HarmonyMethod(typeof(DynamicRankTracker), nameof(DynamicRankTracker.Postfix)));
                Logger.LogInfo("Patched FactionHQ.SetScore for dynamic rank tracking");
            }
            else
            {
                Logger.LogWarning("FactionHQ.SetScore not found - dynamic rank-up logging disabled (gating still works)");
            }

            Logger.LogInfo("AI Rank Restrictions v1.2.0 loaded successfully");
        }

        public bool IsEnabled => EnableRankGating.Value;
        public RankMode CurrentMode => RankingMode.Value;
        public int StaticRank => StaticAIRank.Value;
        public float[] DynamicThresholds => DynamicRankThresholds.Value ?? new float[0];

        /// <summary>
        /// Convert a faction's current score into an aircraft rank using the configured thresholds.
        /// Threshold index i unlocks rank i+2, so below all thresholds = rank 1.
        /// </summary>
        internal static int RankFromScore(float score, float[] thresholds)
        {
            for (int i = thresholds.Length - 1; i >= 0; i--)
            {
                if (score >= thresholds[i]) return i + 2;
            }
            return 1;
        }

        /// <summary>
        /// Resolve the effective rank cap for an AI spawn. Returns -1 when gating is off/undecidable.
        /// </summary>
        internal static int GetAIRankCap()
        {
            var plugin = Instance;
            if (plugin == null || !plugin.IsEnabled) return -1;

            if (plugin.CurrentMode == RankMode.Static)
                return plugin.StaticRank;

            // Dynamic mode: prefer the HQ that is actually deploying.
            float[] thresholds = plugin.DynamicThresholds;
            if (thresholds.Length == 0) return -1; // dynamic with no thresholds = gating disabled

            FactionHQ hq = CurrentAIHQ;
            if (hq != null)
                return RankFromScore(hq.NetworkfactionScore, thresholds);

            // Fallback: no context captured (unexpected spawn path). Be conservative and use the
            // lowest-ranked faction so we never leak a high-rank aircraft the AI hasn't earned.
            try
            {
                var allHQs = FactionRegistry.GetAllHQs();
                if (allHQs != null && allHQs.Count > 0)
                    return allHQs.Min(h => RankFromScore(h.NetworkfactionScore, thresholds));
            }
            catch (System.Exception ex)
            {
                Log?.LogError($"Fallback rank lookup failed: {ex.Message}");
            }
            return -1; // cannot decide -> allow
        }

        internal static string HQName(FactionHQ hq)
        {
            try { if (hq != null && hq.faction != null) return hq.faction.factionName; }
            catch { /* not critical */ }
            return "unknown faction";
        }
    }

    /// <summary>
    /// THE AI SPAWN GATE. Only blocks spawns where player == null (AI), never players.
    /// </summary>
    [HarmonyPatch(typeof(Airbase), "TrySpawnAircraft")]
    internal static class AIGatePatch
    {
        public static bool Prefix(
            object player,                        // null == AI-spawned unit
            AircraftDefinition definition,
            ref Airbase.TrySpawnResult __result)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || !plugin.IsEnabled || player != null || definition == null)
                return true; // let players and edge cases through untouched

            int cap = Plugin.GetAIRankCap();
            if (cap == -1) return true; // gating off or dynamic thresholds empty

            int requiredRank = definition.aircraftParameters?.rankRequired ?? 0;
            if (requiredRank > cap)
            {
                Plugin.Log?.LogInfo($"[AIRanks] AI spawn blocked: '{definition.unitName}' requires rank {requiredRank}, but " +
                    (Plugin.CurrentAIHQ != null ? $"{Plugin.HQName(Plugin.CurrentAIHQ)}" : "AI") +
                    $" is at rank {cap} ({plugin.CurrentMode} mode)");

                __result = new Airbase.TrySpawnResult(false, null, false);
                return false; // skip original - no aircraft spawns
            }

            return true;
        }
    }

    /// <summary>
    /// Remembers which FactionHQ is currently running DeployAIAircraft() so the spawn gate
    /// can read that faction's score in dynamic mode. Synchronous, main-thread only.
    /// </summary>
    [HarmonyPatch(typeof(FactionHQ), "DeployAIAircraft")]
    internal static class FactionContextTracker
    {
        public static void Begin(FactionHQ __instance)
        {
            Plugin.CurrentAIHQ = __instance;
        }

        public static void End()
        {
            Plugin.CurrentAIHQ = null;
        }
    }

    /// <summary>
    /// Logs dynamic rank-ups as faction scores change. Gating itself does not depend on this -
    /// the spawn gate reads NetworkfactionScore live at spawn time.
    /// </summary>
    [HarmonyPatch(typeof(FactionHQ), "SetScore")]
    internal static class DynamicRankTracker
    {
        public static void Postfix(FactionHQ __instance, float score)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || !plugin.IsEnabled || plugin.CurrentMode != Plugin.RankMode.Dynamic) return;

            try
            {
                float[] thresholds = plugin.DynamicThresholds;
                if (thresholds.Length == 0) return;

                int newRank = Plugin.RankFromScore(score, thresholds);
                if (!Plugin.LastLoggedRank.TryGetValue(__instance, out int oldRank))
                {
                    Plugin.LastLoggedRank[__instance] = newRank;
                    return; // first sighting, nothing changed yet
                }

                if (newRank > oldRank)
                {
                    Plugin.LastLoggedRank[__instance] = newRank;
                    Plugin.Log?.LogInfo($"[AIRanks] {Plugin.HQName(__instance)} reached rank {newRank} at score {score:F0} - higher-tier AI aircraft now unlocked!");
                }
                else if (newRank < oldRank)
                {
                    // Score lost: update cache but keep gating rules as-is (rank cap follows live score from here).
                    Plugin.LastLoggedRank[__instance] = newRank;
                    Plugin.Log?.LogInfo($"[AIRanks] {Plugin.HQName(__instance)} rank dropped to {newRank} at score {score:F0}");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log?.LogError($"Dynamic rank tracking error: {ex.Message}");
            }
        }
    }
}
