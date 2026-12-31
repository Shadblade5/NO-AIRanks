using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System.Collections.Generic;
using System.Linq;

namespace AIRanks
{
    [BepInPlugin(Guid, "AI Rank Restrictions", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.airstudio.ai.rankrestrictions";
        public const string Version = "1.3.0";

        private ConfigEntry<RankMode> RankingMode;
        private ConfigEntry<bool> EnableRankGating;
        private ConfigEntry<int> StaticAIRank;
        private ConfigEntry<float> ThresholdRank2;
        private ConfigEntry<float> ThresholdRank3;
        private ConfigEntry<float> ThresholdRank4;
        private ConfigEntry<float> ThresholdRank5;
        private ConfigEntry<float> ThresholdRank6;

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

            RankingMode = Config.Bind("General", "AI Rank Calculation Mode", RankMode.Dynamic,
                "Static: one fixed rank cap for all AI. Dynamic: each faction's AI rank scales with its own score via the custom thresholds below.");

            StaticAIRank = Config.Bind("General", "Max Allowed Aircraft Rank (Mode A)", 6,
                "Maximum aircraft tier that can spawn when using static mode (1=lowest, 6=highest).");

            ThresholdRank2 = Config.Bind("General", "Score Needed For Rank 2",
                100f, "Faction score required to unlock rank 2 AI aircraft (dynamic mode). A threshold of 0 or less disables that tier's check." +
                " Below all thresholds = rank 1 only. To disable gating entirely, turn off 'Enable AI Rank Gating' instead.");
            ThresholdRank3 = Config.Bind("General", "Score Needed For Rank 3",
                200f, "Faction score required to unlock rank 3 AI aircraft (dynamic mode).");
            ThresholdRank4 = Config.Bind("General", "Score Needed For Rank 4",
                300f, "Faction score required to unlock rank 4 AI aircraft (dynamic mode).");
            ThresholdRank5 = Config.Bind("General", "Score Needed For Rank 5",
                400f, "Faction score required to unlock rank 5 AI aircraft (dynamic mode).");
            ThresholdRank6 = Config.Bind("General", "Score Needed For Rank 6",
                500f, "Faction score required to unlock rank 6 (highest) AI aircraft (dynamic mode).");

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

            Logger.LogInfo($"AI Rank Restrictions v{Version} loaded successfully");
        }

        public bool IsEnabled => EnableRankGating.Value;
        public RankMode CurrentMode => RankingMode.Value;
        public int StaticRank => StaticAIRank.Value;
        /// <summary>
        /// The five per-rank thresholds in ascending order: index 0 = score for rank 2, etc.
        /// Any threshold at or below zero is skipped entirely - that tier is then only
        /// unlocked implicitly when a higher tier's threshold is met.
        /// </summary>
        public float[] DynamicThresholds => new[]
        {
            ThresholdRank2.Value,
            ThresholdRank3.Value,
            ThresholdRank4.Value,
            ThresholdRank5.Value,
            ThresholdRank6.Value
        };

        /// <summary>
        /// Convert a faction's current score into an aircraft rank using the configured thresholds.
        /// Threshold index i unlocks rank i+2, so below all thresholds = rank 1.
        /// </summary>
        internal static int RankFromScore(float score, float[] thresholds)
        {
            for (int i = thresholds.Length - 1; i >= 0; i--)
            {
                if (thresholds[i] > 0f && score >= thresholds[i]) return i + 2;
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
                // Purge entries for destroyed FactionHQ instances (match ended) so the cache
                // never grows across matches and a fresh HQ is always measured from scratch.
                var stale = new List<FactionHQ>();
                foreach (var key in Plugin.LastLoggedRank.Keys)
                    if (key == null)
                        stale.Add(key);
                foreach (var key in stale)
                    Plugin.LastLoggedRank.Remove(key);

                float[] thresholds = plugin.DynamicThresholds;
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
