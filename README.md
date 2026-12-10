# PulseHUD — Ultra-Minimal Anti-Cheat-Safe Windows Performance Overlay & RTX Tuning Utility

Lightweight, borderless-fullscreen Windows 11 performance overlay powered by **Intel PresentMon v2 (ETW)**, **NVIDIA NVML**, **Win32 native per-core counters**, **LibreHardwareMonitor (PawnIO)**, and **HWiNFO64 Shared Memory** — with **zero DLL injection**.

## Features
- **Games-Only Auto-Hide (Default):** Stays hidden on Desktop, Chrome, Edge, Discord, IDEs, etc., and appears automatically when a game enters the foreground.
- **3 Ultra-Minimal HUD Layouts + On-Demand Detailed Drawer:**
  - `MinimalBar`: Single-line pill (`FPS · AVG · 1% Low · Bottleneck Badge | GPU Load/Temp/Power/VRAM | CPU Load/Temp/Power | RAM | OC Badge | FrameTime Sparkline`)
  - `CornerBlock`: Compact translucent corner card with utilization bars, `FPS / AVG / 1% Low`, bottleneck readout, and 24-core micro-bar strip
  - `GraphHud`: Live FrameTime stutter sparkline, Power sparkline, Bottleneck badge, and Per-Core load bars
  - `DetailedDrawer`: On-demand inspector (`Alt+Shift+D`) with full per-core grid, 1%/0.1% lows, GPU/CPU busy breakdown, clocks/fan/throttle, Disk/Net I/O, Top processes, and pinned sensors
- **Live Bottleneck Indicator:** Uses PresentMon v2 `GPUBusy` + `CPUBusy` vs `FrameTime` to show real-time `GPU-BND`, `CPU-BND`, `FPS-CAP`, or `BAL` status.
- **Post-Game Session Summary Popup:** Automatically records FPS, 1% lows, stutters, GPU/CPU power draw, energy (Wh), temperatures, and bottleneck split across your entire session (ignoring brief Alt-Tabs and triggering only when the game `.exe` exits), with interactive zoomable/hoverable timeline charts, session history, and CSV export.
- **Smart NVIDIA NVML & Native Per-Point NvAPI V/F Curve Tuning (RTX 5090 / Blackwell Ready):**
  - **1-Click Verified Per-Point V/F Flat-Top & Taper-OC Presets** in both Tray → **Quick OC (GPU)** and Settings → **Quick OC** powered by native `nvapi64.dll` (`0x0733E009`) P/Invoke (`NvApiVfCurveService`, full `±1000 MHz` Blackwell support):
    - `VF Ultra-Eco 875mV` (`875 mV Flat · +900 Core · 34 Gbps VRAM · MAX W`) — **`33.02 pts/W`** efficiency record (`13,770` Speed Way @ `417 W`, `65°C`, `-129 W` vs Stock)
    - `VF Silent 900mV ★` (`900 mV Flat · +900 Core · 34 Gbps VRAM · MAX W`) — **`14,730 / 14,700`** Speed Way (`-67 W`), **`159.18 FPS`** TSE GT1 (`-87 W`), and **`+5.4%` Qwen 27B Decode / `+2.6%` Prefill at `-71 W`**
    - `VF Sweet-Spot 1025mV ★` (`1025 mV Flat · +315 Core · 34 Gbps VRAM · MAX W`) — **`15,039`** Speed Way (`-6 W`), **`35,520`** Port Royal Top 1% (`-8 W`), **`4,002` Prefill / `81.15` Decode tok/s**
    - `VF High-Tier 1085mV` (`1085 mV Flat · +315 Core · 34 Gbps VRAM · MAX W`) — **`15,136`** Speed Way & **`81.34 tok/s`** Qwen 27B Decode peak (`+6.3%`, `-32 W`)
    - `VF Taper Peak` (`Taper >975 mV · +390 → +240 Core · 34 Gbps VRAM · MAX W`) — **`15,181`** Speed Way peak (`+5.2%`), **`165.34 FPS`** TSE GT1 (`3,027 MHz` avg, `+7.55%` vs TechPowerUp `+6.24%`), and **`4,072 tok/s`** Qwen 27B Prefill peak (`+7.2%`)
  - Plus standard presets (`Stock`, `Smart UV`, `Level 1/2/3`), quick `28 / 32 / 33 / 34 Gbps` VRAM clock selector, live V/F curve preview, **Per-Game Auto-OC + Auto-Stock on Desktop**, **Thermal Auto-Stepdown** (`Taper Peak → 1085 mV → 1025 mV → 900 mV → 875 mV → Stock`), and **Crash-Safe Boot Guard**
  - Built-in **15s In-Game A/B Benchmark (`Alt+Shift+B`)** with automatic GDDR7 silent ECC regression detection
- **PulseTune Auto-Tuner (Phase 2) & Live Web Status Dashboard (`http://127.0.0.1:47890/`):**
  - Isolated **Direct3D 12 + DXR 1.1 + CUDA Stress Worker** (`PulseHUD.StressWorker`) combining:
    - **Hardware DMA GDDR7 VRAM Bandwidth Sweeper (`CopyBufferRegion`)** with dual-buffer bit-exact verify (`1,497 → 1,683 GB/s` from `28 → 34 Gbps` on RTX 5090, `<0.4%` CV)
    - **DXR 1.1 Hardware Raytracing (`ID3D12Device5` BLAS/TLAS, SM 6.5 `RayQuery` via `Vortice.Dxc`, TMU sampling, `Vdroop` transient spikes, pixel-hash verify)**
    - **CUDA Tensor Core FP16→FP32 MMA (`mma.sync.aligned.m16n8k16` via `nvcuda.dll`) Silent Data Corruption (SDC) Verifier** (`~196–217 TFLOPS` on RTX 5090)
  - Automated **Clock-Stretching Auto-Stop**, **3-Path Confirmation Gate** (DXR 1.1 + Tensor MMA + High-Power Raster Soak), **Assisted 3DMark/Real-Game External Validator**, and **Warm Head-to-Head Shootout**
  - **Live Localhost Web Dashboard** (`http://127.0.0.1:47890/` via Tray → **Auto-Tune GPU Lab** or Settings → **Quick OC → Auto-Tune Web Lab**) with real-time telemetry, interactive VRAM GB/s SVG chart, shootout table, streaming logs, and 1-click import into Quick OC presets
  - **Hard-Reboot Safe Recovery:** Atomic `WriteThrough` state journal; on unexpected reboot, resets GPU to Stock, halts the interrupted band at its last safe offset (`-45 MHz` safety margin), and never auto-starts stress on boot
- **Blackwell / RTX 5090 Per-Point NvAPI V/F Curve Utility & Pareto Studies (57 Clean-OS Runs):**
  - Direct `nvapi64.dll` per-point V/F curve controller ([`scripts/nvapi_vf.ps1`](scripts/nvapi_vf.ps1), `0x0733E009`) supporting flat-top UV and tapered OC curves up to `±1000 MHz` with verified readback
  - **3DMark Gaming Pareto Frontier (`43` Clean-OS runs: `37` Speed Way across `875–1240 mV` incl. `3` mapped TDR walls + `3` Port Royal + `3` Time Spy Extreme GT1 vs. TechPowerUp):** [**Read `docs/RTX5090_VF_PARETO_REPORT.md`**](docs/RTX5090_VF_PARETO_REPORT.md)
  - **Local AI Inference Pareto Frontier (`14/14` bit-exact `Qwen3.8-27B-Q4_K_M` Prefill & Decode runs + Core vs. GDDR7 Roofline decomposition):** [**Read `docs/RTX5090_LLM_VF_PARETO_REPORT.md`**](docs/RTX5090_LLM_VF_PARETO_REPORT.md)
- **Deep Metrics Sensor Browser:** Right-click Tray Icon → **Settings & Sensor Browser** to search and pin any sensor from NVML, LibreHardwareMonitor (PawnIO), or HWiNFO64 Shared Memory.
- **1-Click Start with Windows (Elevated, No UAC):** Built-in Windows Task Scheduler toggle in both Tray Menu and Settings.

## Default Hotkeys
| Hotkey | Action |
|---|---|
| `Alt + Shift + H` | Toggle visibility (or Peek on desktop while in Games-Only mode) |
| `Ctrl + Alt + O` / `Alt + Shift + O` | Quick-cycle layout in-game (`MinimalBar` → `CornerBlock` → `GraphHud`) |
| `Alt + Shift + D` | Toggle on-demand **Detailed Inspector Drawer** |
| `Alt + Shift + L` | Toggle **Drag / Unlock Mode** (click-through off so you can move the overlay) |
| `Alt + Shift + B` | Run 15-second **In-Game A/B Benchmark** (FPS, 1% Low, Power, GDDR7 ECC regression check) |

*(Click any hotkey field in **Settings → Hotkeys & Rules** and press any single key or combo to rebind instantly.)*

## Building & Running from Source
Prerequisites: **.NET 10 SDK** on Windows 10/11 x64.

```powershell
# 1. Download Intel's official standalone PresentMon v2 console binary into tools/presentmon/
.\scripts\setup-presentmon.ps1

# 2. Build & run unit tests
dotnet build .\PulseHUD.sln -c Release
dotnet test .\PulseHUD.sln -c Release

# 3. Launch (run from an elevated terminal or use Tray -> Restart as Admin for ETW FPS + CPU temps + NVML OC)
.\src\PulseHUD.App\bin\Release\net10.0-windows\PulseHUD.exe --peek
```

### Diagnostics Mode
```powershell
.\src\PulseHUD.App\bin\Release\net10.0-windows\PulseHUD.exe --diagnostics
```
