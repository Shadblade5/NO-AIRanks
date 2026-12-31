using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using System.Collections.Generic;
using UnityEngine;

namespace AIRanks
{
    [BepInPlugin(Guid, "AI Rank Restrictions", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.airstudio.ai.rankrestrictions";
        internal static ManualLogSource Log;
        
        // Mode selection config
        private ConfigEntry<RankMode> RankingMode;
        private ConfigEntry<bool> EnableRankGating;
        
        // Mode A: Static rank
        private ConfigEntry<int> StaticAIRank;
        
        public enum RankMode { Static, Dynamic }

        internal static Plugin Instance;

        private void Awake()
        {
            Log = Logger;
            Instance = this;
            
            EnableRankGating = Config.Bind("General", "Enable AI Rank Gating", true,
                "Block aircraft that require higher ranks than the faction has");
                
            RankingMode = Config.Bind("General", "AI Rank Calculation Mode", RankMode.Static,
                "Static: fixed rank for all AI | Dynamic: scale based on faction score");
            
            StaticAIRank = Config.Bind("General", "Max Allowed Aircraft Rank (Mode A)", 1,
                "Maximum aircraft tier that can spawn when using static mode. Higher values allow advanced jets.");
            
            ApplyHarmonyPatches();
            
            Log.LogInfo($"AI Rank Restrictions loaded! Mode: {(RankingMode.Value == RankMode.Static ? "Static" : "Dynamic")}, Enable: {EnableRankGating.Value}");
        }

        private void ApplyHarmonyPatches()
        {
            var harmony = new Harmony(Guid);
            
            // Patch Spawner.CmdRequestSpawnAircraft to filter out aircraft above AI rank limits
            var origCmdReqSpawn = AccessTools.Method(typeof(Spawner), "CmdRequestSpawnAircraft");
            if (origCmdReqSpawn != null) {
                Log.LogInfo("Found Spawner.CmdRequestSpawnAircraft method - patching for dynamic spawn prevention");
                
                // Prefix takes same params as original plus INetworkPlayer sender at end
                harmony.Patch(origCmdReqSpawn, new HarmonyMethod(typeof(SpawnFilterPatch), nameof(SpawnFilterPatch.Prefix)), null);
            } else {
                Log.LogWarning("Spawner.CmdRequestSpawnAircraft not found - mod may not work correctly");
            }

            Log.LogInfo("Patches applied successfully");
        }

        // Access to config for other classes
        public bool IsEnabled => EnableRankGating.Value;
        public RankMode CurrentMode => RankingMode.Value;
        public int StaticRank => StaticAIRank.Value;
    }

    /// <summary>
    /// Harmony prefix patch to prevent spawning aircraft above AI rank limits
    /// </summary>
    [HarmonyPatch(typeof(Spawner), "CmdRequestSpawnAircraft")]
    internal static class SpawnFilterPatch
    {
        public static bool Prefix(Airbase airbase, AircraftDefinition definition, LiveryKey livery, Loadout loadout, float fuelAmount, object sender = null)
        {
            var plugin = Plugin.Instance;
            
            // Skip if gating disabled or invalid definition
            if (!plugin.IsEnabled || definition == null) return true;

            // Get current AI rank for the spawning faction (simplified: use first HQ we find)
            int currentRank = GetCurrentAIRank(airbase);
            
            int requiredRank = definition.aircraftParameters.rankRequired;
            
            if (requiredRank > currentRank) {
                // Reject spawn attempt due to insufficient rank
                Plugin.Log?.LogWarning($"Spawn blocked: '{definition.unitName}' requires rank {requiredRank}, but faction has only rank {currentRank}");
                return false; // don't run original method - block it completely
            }

            return true; // allow normal behavior
        }

        private static int GetCurrentAIRank(Airbase airbase)
        {
            // For now: don't depend on HQ - we can add faction-specific tracking later if needed
            if (airbase == null) return Plugin.Instance.StaticRank; // fallback to static
            
            var plugin = Plugin.Instance;
            
            // Mode A only for now - return static rank directly
            return plugin.StaticRank;
        }
    }
}
