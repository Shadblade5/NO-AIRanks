using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace AIRanks
{
    [BepInPlugin(Guid, "AI Rank Restrictions", "1.0.2")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.airstudio.ai.rankrestrictions";
        
        private ConfigEntry<RankMode> RankingMode;
        private ConfigEntry<bool> EnableRankGating;
        private ConfigEntry<int> StaticAIRank;
        
        public enum RankMode { Static, Dynamic }

        internal static Plugin Instance;
        internal static BepInEx.Logging.ManualLogSource Log;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            
            EnableRankGating = Config.Bind("General", "Enable AI Rank Gating", true,
                "Block aircraft that require higher ranks than the faction has");
                
            RankingMode = Config.Bind("General", "AI Rank Calculation Mode", RankMode.Static,
                "Static: fixed rank for all AI | Dynamic: scale based on faction score");
            
            StaticAIRank = Config.Bind("General", "Max Allowed Aircraft Rank (Mode A)", 1,
                "Maximum aircraft tier that can spawn when using static mode. Higher values allow advanced jets.");
            
            ApplyHarmonyPatches();
        }

        private void ApplyHarmonyPatches()
        {
            var harmony = new Harmony(Guid);
            
            // Patch Airbase.TrySpawnAircraft - catches BOTH player AND AI spawns!
            // When sender is null -> AI spawn; otherwise it's a player request via CmdRequestSpawnAircraft
            // Actual signature from Cecil inspection:
            // TrySpawnResult TrySpawnAircraft(Player player, AircraftDefinition definition, LiveryKey livery, 
            //   Loadout loadout, Dictionary<VehicleDefinition,FactionHQ/RuntimeSupply> cargoSupply, float fuelLevel)
            
            var trySpawnMethod = AccessTools.Method(typeof(Airbase), "TrySpawnAircraft");
            
            if (trySpawnMethod != null) {
                Logger.LogInfo($"Patched Airbase.TrySpawnAircraft for AI rank gate");
                harmony.Patch(trySpawnMethod, new HarmonyMethod(typeof(AIGatePatch), nameof(AIGatePatch.Prefix)));
            } else {
                Logger.LogError("Airbase.TrySpawnAircraft not found - THIS IS THE CRITICAL PATCH FOR AI SPAWNING");
            }

            Logger.LogInfo($"AI Rank Restrictions v1.0.2 loaded successfully");
        }

        public bool IsEnabled => EnableRankGating.Value;
        public RankMode CurrentMode => RankingMode.Value;
        public int StaticRank => StaticAIRank.Value;
    }

    /// <summary>
    /// THE REAL AI SPAWN GATE! FactionHQ.DeployAIAircraft calls Airbase.TrySpawnAircraft(null, ...) directly.
    /// When sender/player is null -> we know it's an AI-controlled unit and can apply our rank limit.
    /// Signature confirmed by Cecil inspection above.
    /// </summary>
    [HarmonyPatch(typeof(Airbase), "TrySpawnAircraft")]
    internal static class AIGatePatch
    {
        public static bool Prefix(
            object player,                        // null == AI-spawned unit (will be NuclearOption.Networking.Player)
            AircraftDefinition definition,
            ref Airbase.TrySpawnResult __result)  // return value
        
        {
            var plugin = Plugin.Instance;

            // Let players through untouched; only gate AI (player == null)
            if (!plugin.IsEnabled || player != null || definition == null) return true;

            int requiredRank = definition.aircraftParameters?.rankRequired ?? 0;

            // For now only gate in Static (Mode A); Dynamic comes later
            if (plugin.CurrentMode != Plugin.RankMode.Static) return true;

            int currentRank = plugin.StaticRank;

            if (requiredRank > currentRank) {
                Plugin.Log?.LogInfo($"AI spawn blocked: '{definition.unitName}' requires rank {requiredRank}, faction cap is {currentRank}");
                
                // TrySpawnResult is a struct(allowed, hangar, delayedSpawn). Return Allowed=false.
                __result = new Airbase.TrySpawnResult(false, null, false);
                return false; // skip original - no aircraft spawns
            }

            return true;
        }
    }
}
