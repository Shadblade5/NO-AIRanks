# AI Rank Restrictions (Nuclear Option)

A BepInEx plugin for **Nuclear Option** that gives friendly and hostile AI faction-spawned aircraft
rank restrictions similar to player rank progression. By default, a faction's AI can only field
aircraft whose required rank is at or below the cap its own score has earned — it cannot deploy
top-tier jets before "paying" for them.

Player spawns are never affected; the gate only intercepts AI deploys (`player == null`).

## How it works

Three Harmony patches:

| Patch | Purpose |
|---|---|
| `Airbase.TrySpawnAircraft` (prefix) | The gate. Blocks AI spawns of aircraft whose `rankRequired` exceeds the faction's current rank cap. Returns a clean "not allowed" result so the game's deploy loop simply moves on to another candidate — it never gets stuck. |
| `FactionHQ.DeployAIAircraft` (begin/end) | Captures which faction HQ is deploying so dynamic mode can read *that* faction's score. |
| `FactionHQ.SetScore` (postfix) | Logs rank-ups/rank-downs in real time. Purely cosmetic — gating reads the live score at spawn time. |

## Configuration

Config file: `BepInEx/config/com.airstudio.ai.rankrestrictions.cfg`
(editable in-game via BepInEx.ConfigurationManager if installed)

| Setting | Default | Description |
|---|---|---|
| `Enable AI Rank Gating` | `true` | Master on/off switch. |
| `AI Rank Calculation Mode` | `Dynamic` | `Static` = one fixed cap for all AI. `Dynamic` = per-faction rank from its own score. |
| `Max Allowed Aircraft Rank (Mode A)` | `6` | Static-mode cap (1 = lowest … 6 = highest). Only used in Static mode. |
| `Score Needed For Rank 2…6` | `50 / 150 / 300 / 300 / 600` | Per-tier dynamic thresholds, each its own entry. Below all thresholds → rank 1 only. A threshold ≤ 0 is skipped (that tier unlocks implicitly via higher tiers). |

### Dynamic mode example (defaults)

| Faction score | AI rank cap |
|---|---|
| 0 – 49 | 1 |
| 50 – 149 | 2 |
| 150 – 299 | 3 |
| 300 – 599 | 4–6 (ranks 4 & 5 unlock at 300; rank 6 at 600) |

Note: Rank 4 and Rank 5 both default to 300, so they unlock simultaneously. Rank 6 requires 600.

## Logging

The plugin is quiet by design. The log shows:

- Startup lines confirming each patch applied, e.g. `AI Rank Restrictions v1.3.0 loaded successfully`
- One-time rank transitions per match, e.g. `[AIRanks] Blue reached rank 2 at score 150 - higher-tier AI aircraft now unlocked!`

Blocked spawns are silent (normal behavior — the deploy loop falls through to the next candidate).

## Installation

Copy `bin/Release/net472/AIRankMod.dll` into:

```
<Steam>/steamapps/common/Nuclear Option/BepInEx/plugins/
```

Requires BepInEx 5.x (bundled with NOMM installs).

## Building

```bash
dotnet build -c Release        # .NET SDK, targets net472
```

The project references game assemblies directly from `GameDir` in the csproj — adjust that path
if your install lives elsewhere.

## AI Assistance Declaration

This mod was created with substantial generative/agentic AI assistance. The codebase was written
with an AI assistant under human direction, review, and testing (NOMNOM Policy §1.2). Declared as
`isAiAssisted: "True"` in the NOMNOM manifest.

## Multiplayer Note

This mod only *restricts* AI aircraft spawns; it grants no player advantage (no spawn manipulation,
fund/ammunition changes, or automation of any kind). Rank gating reads each faction's live score at
spawn time. For consistent behavior in multiplayer, install on the host/server — client-only installs
cannot override authoritative server-side gating.

## License

MIT — see [LICENSE](LICENSE).

## Changelog

### v1.3.0
- Removed per-attempt "AI spawn blocked" log spam (blocked spawns are normal behavior now)
- Fixed rank-cache leak across matches (destroyed FactionHQ entries are purged)
- Version string consolidated to a single constant
- Corrected misleading threshold help text; documented full README

### v1.2.x
- Per-rank threshold config entries (one line item per tier)
- Dynamic score-based mode (`FactionHQ.NetworkfactionScore`), default mode

### v1.0–1.1
- Initial static rank gating via `Airbase.TrySpawnAircraft` Harmony patch

