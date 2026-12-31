# AI Rank Restrictions Mod for Nuclear Option

## Overview
This mod gates what aircraft the AI can spawn based on a virtual faction rank system, similar to how players unlock aircraft through ranking. The AI won't have access to advanced jets until their "faction score" reaches certain thresholds.

## Features
- **Mode A (Static)**: Fixed maximum rank - simplest for testing and debugging  
- **Mode B (Dynamic)**: Score-based progression - scales with actual gameplay progress (requires more work)
- **Selective Gating**: Block specific aircraft tiers while allowing others

## Installation
1. Build the DLL using `dotnet build` or Visual Studio
2. Copy `AIRankMod.dll` to your game's BepInEx plugins folder OR add via NOMM

## Configuration (BepInEx Config File)
Navigate to: `%AppData%\..\LocalLow\Sandbox Interactive GmbH\Nuclear Option\BepInEx\config\<guid>.cfg`

### General Settings
- `Enable AI Rank Gating`: Enable/disable the entire system
- `AI Rank Calculation Mode`: Static | Dynamic  
- `Max Allowed Aircraft Rank (Mode A)`: When using static mode, set max tier allowed (default=1 = basic trainers only)

### Mode B Thresholds (for future use)
These control when AI unlocks higher-tier aircraft based on faction score accumulation.

## Testing Plan
**Start with Mode A first:**
1. Set `RankingMode` to `Static` 
2. Adjust `Max Allowed Aircraft Rank` - start at 1 (basic prop trainers), incrementally increase as needed
3. Watch for log warnings showing blocked spawns

Once working well, switch to `Dynamic` mode for organic progression.

## Development Notes
- Uses Harmony to intercept aircraft spawn attempts before they happen
- Currently patches Spawner.CmdRequestSpawnAircraft as the gate point  
- FactionHQ.NetworkfactionScore is read directly from network state (no local caching yet)
- Per-faction tracking ready in AIRankState class but simplified for initial test

## Future Enhancements
- Add per-faction configuration so different factions can have different ranks
- Cache score calculations to avoid repeated reads
- Optional: Show rank requirements on HUD during mission brief
