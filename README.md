# Break Room Brawl Desktop (Transparent Click-Through Game)

© 2026 Y Hoysala Patel. All rights reserved.

A tiny standalone Windows desktop game (~40 KB `.exe`) that floats **transparently and click-through** over your entire desktop — Chrome, VS Code, Word, Excel, Discord, Explorer, and the Windows taskbar.

Stickmen detect the **real visible top edges of your open windows** (and the taskbar) as live climbable ledges!

## Run
Double-click **`BreakRoomBrawl.exe`** in this folder.
- Starts in **Play vs Bot** mode (you control P1 `#b83232`).
- Right-click the muted-red dot icon in the **Windows system tray** (bottom-right, near the clock) to switch modes (`Play vs Bot` / `Local 2P` / `Demo Bot vs Bot`), Bot Level, Opacity, **Show Window Ledges**, Reset, Controls, or Exit.

## Global Hotkeys
- **`Alt + B`** — Show / Hide overlay from anywhere
- **`Esc`** — Instant hide when playing (`Play vs Bot` or `Local 2P`)

## Controls (1 key per action)
| Action | **P1** (`#b83232`) | **P2** (`#7c858e`, 2P mode) |
|---|---|---|
| Move | `A` / `D` | `←` / `→` |
| Jump *(hold for jet)* | `W` | `↑` |
| Block *(hold on ledge to drop)* | `S` | `↓` |
| Dash | `Left Shift` | `Right Shift` |
| Hit *(×1 jab, ×2 kick)* | `Space` | `C` |
| Throw *(5s refill)* | `E` | `/` |

## Rebuild from source
Double-click **`build.bat`** (uses Windows' built-in .NET `csc.exe`, zero downloads required).
