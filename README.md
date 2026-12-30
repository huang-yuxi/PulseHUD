# PulseHUD — Ultra-Minimal Anti-Cheat-Safe Windows Performance Overlay & Multi-GPU NVIDIA Tuning Utility

Lightweight, borderless-fullscreen Windows 11 performance overlay and hardware-aware GPU tuning lab powered by **Intel PresentMon v2 (ETW)**, **NVIDIA NVML**, **Native Per-Point NvAPI V/F (`nvapi64.dll`)**, **Win32 native per-core counters**, **LibreHardwareMonitor (PawnIO)**, and **HWiNFO64 Shared Memory** — with **zero DLL injection** and **no MSI Afterburner required**.

## Multi-GPU Architecture Support
PulseHUD automatically detects your NVIDIA GPU at runtime and adapts its V/F curve engine, memory scaling, slider bounds, quick presets, thermal stepdown ladder, and stress-worker compute kernels:

| Architecture | Native Per-Point NvAPI V/F | Preset Suite & UI | StressWorker Compute | Verified Study |
|---|---|---|---|---|
| **RTX 50-Series (Blackwell · e.g. RTX 5090 FE)** | `0x0733E009` (`±1000 MHz`, `15 MHz` bin, `1×` clock) | 5 Verified V/F Presets + `Smart UV` + `Level 1–3` + `28–34 Gbps` GDDR7 selector | D3D12 DMA + DXR 1.1 + CUDA `sm_80` Tensor MMA SDC | [RTX 5090 Gaming](docs/RTX5090_VF_PARETO_REPORT.md) · [RTX 5090 LLM](docs/RTX5090_LLM_VF_PARETO_REPORT.md) |
| **GTX 10-Series (Pascal · e.g. GTX 1080 Ti)** | `0x0733E009` (`0x182C` 80-pt mask, `GPC2CLK` `2×`, `12.667 MHz` bin + floor-snap) | 4 Verified Pascal V/F Presets (`850–1025 mV`) + `Max Power` + Strap-Safe GDDR5X selector | D3D12 DMA + D3D12 Raster + CUDA `sm_61` FP32 FMA SDC | [GTX 1080 Ti Pareto + 20-Loop + Onimusha](docs/GTX1080TI_VF_PARETO_REPORT.md) |
| **Other NVIDIA GPUs (Turing / Ampere / Ada)** | Automatic monotonic core extraction & safe defaults | Dynamic NVML slider bounds (`Stock` + `Max Power` + custom profiles) | D3D12 DMA + DXR / Raster + Auto `sm_80`/`sm_61` CUDA SDC | — |

## Core Overlay & Telemetry Features
- **Games-Only Auto-Hide (Default):** Stays hidden on Desktop, browsers, Discord, and IDEs, and appears automatically when a game enters the foreground.
- **3 Ultra-Minimal HUD Layouts + On-Demand Detailed Drawer:**
  - `MinimalBar`: Single-line pill (`FPS · AVG · 1% Low · Bottleneck Badge | GPU Load/Temp/Power/VRAM | CPU Load/Temp/Power | RAM | OC Badge | FrameTime Sparkline`)
  - `CornerBlock`: Compact translucent corner card with utilization bars, `FPS / AVG / 1% Low`, bottleneck readout, and per-core micro-bar strip
  - `GraphHud`: Live FrameTime stutter sparkline, Power sparkline, Bottleneck badge, and Per-Core load bars
  - `DetailedDrawer`: On-demand inspector (`Alt+Shift+D`) with full per-core grid, 1%/0.1% lows, GPU/CPU busy breakdown, clocks/fan/throttle, Disk/Net I/O, Top processes, and pinned sensors
- **Live Bottleneck Indicator:** Uses PresentMon v2 `GPUBusy` + `CPUBusy` vs `FrameTime` to show real-time `GPU-BND`, `CPU-BND`, `FPS-CAP`, or `BAL` status.
- **Post-Game Session Summary Popup:** Automatically records FPS, 1% lows, stutters, GPU/CPU power draw, energy (Wh), temperatures, and bottleneck split across your entire session (ignoring brief Alt-Tabs and triggering only when the game `.exe` exits), with interactive zoomable/hoverable timeline charts, session history, and CSV export.
- **Deep Metrics Sensor Browser:** Right-click Tray Icon → **Settings & Sensor Browser** to search and pin any sensor from NVML, LibreHardwareMonitor (PawnIO), or HWiNFO64 Shared Memory.
- **1-Click Start with Windows (Elevated, No UAC):** Built-in Windows Task Scheduler toggle in both Tray Menu and Settings.

## Verified Per-Point NvAPI V/F Curve Presets & Pareto Studies

### 1. NVIDIA GeForce RTX 5090 FE (Blackwell GB202 — 57 Clean-OS Runs)
- **Gaming Pareto (`43` runs: `37` Speed Way across `875–1240 mV` incl. `3` mapped TDR walls + `3` Port Royal + `3` Time Spy Extreme GT1 vs. TechPowerUp):** [**Read `docs/RTX5090_VF_PARETO_REPORT.md`**](docs/RTX5090_VF_PARETO_REPORT.md)
- **Local AI Inference Pareto (`14/14` bit-exact `Qwen3.8-27B-Q4_K_M` Prefill & Decode + Core vs. GDDR7 Roofline):** [**Read `docs/RTX5090_LLM_VF_PARETO_REPORT.md`**](docs/RTX5090_LLM_VF_PARETO_REPORT.md)
- **Built-in Presets** (auto-selected on RTX 50-series):
  - `VF Ultra-Eco 875mV` (`875 mV Flat · +900 Core · 34 Gbps`) — **`33.02 pts/W`** (`13,770` Speed Way @ `417 W`, `-129 W`, `65°C`)
  - `VF Silent 900mV ★` (`900 mV Flat · +900 Core · 34 Gbps`) — **`14,715`** Speed Way (`-67 W`), **`159.18 FPS`** TSE GT1 (`-87 W`), `+5.4%` Qwen 27B Decode at `-71 W`
  - `VF Sweet-Spot 1025mV ★` (`1025 mV Flat · +315 Core · 34 Gbps`) — **`15,039`** Speed Way (`-6 W`), **`35,520`** Port Royal Top 1% (`-8 W`)
  - `VF High-Tier 1085mV` (`1085 mV Flat · +315 Core · 34 Gbps`) — **`15,136`** Speed Way & **`81.34 tok/s`** Qwen 27B Decode peak
  - `VF Taper Peak` (`Taper >975 mV · +390 → +240 Core · 34 Gbps`) — **`15,181`** Speed Way peak (`+5.2%`), **`165.34 FPS`** TSE GT1 (`+7.55%`), **`4,072 tok/s`** Qwen 27B Prefill

### 2. NVIDIA GeForce GTX 1080 Ti (Pascal GP102 — 31 Steel Nomad + 4×20-Loop Stress + Onimusha + Forza Horizon 6)
- **Full Pascal Report, Chart & Raw Dataset:** [**Read `docs/GTX1080TI_VF_PARETO_REPORT.md`**](docs/GTX1080TI_VF_PARETO_REPORT.md) · [`docs/data/gtx1080ti_steelnomad_runs.json`](docs/data/gtx1080ti_steelnomad_runs.json)
- **Built-in Presets** (auto-selected on Pascal GTX 10-series, using strap-safe `+800 NVML` / `+400 AB` `5,899 MHz` GDDR5X & `300 W` budget):
  - `Pascal VF Ultra-Eco 850mV` (`850 mV Flat · +165 → 1,784 MHz`) — **`11.69 pts/W`** (`2,180` Steel Nomad @ `186.5 W`, `-61 W` vs Stock, `62°C @ 26%` fan)
  - `Pascal VF Silent 900mV` (`900 mV Flat · +114 → 1,835 MHz`) — **`99.7%`** of Stock FPS in Onimusha (`18,944`) at **`130.6 W` (`-31.1 W` / `-19.2%`)**, `60°C @ 23%` fan
  - `Pascal VF Sweet-Spot 950mV ★` (`950 mV Flat · +89 → 1,885 MHz`) — **20/20 Loop Steel Nomad Stress `99.6%` PASS** (`2,253 / 2,245`, `0` TDRs, `244.7 W`); beats Stock in Onimusha (`19,311`, `-20.4 W`); **2/2 PASS in Forza Horizon 6** (`73 FPS` / `1` stutter @ **`141.3 W`, `-24.5 W`**, `59°C @ 21%` fan)
  - `Pascal VF Peak 1025mV ★` (`1025 mV Flat · +63 → 1,949 MHz`) — **20/20 Loop Steel Nomad Stress `98.9%` PASS** (`2,308 / 2,282`, `0` TDRs, `274.6 W`); jumps Onimusha **`Playable → Good` (`20,020`, `+5.4%`)**; **2/2 PASS in Forza Horizon 6** (`75 FPS`, `77.5` GPU FPS @ **`160.8 W`, `-5.0 W`**, `60°C @ 26%` fan)

## PulseTune Auto-Tuner & Safety Guardrails
- **Isolated Multi-Arch Stress Worker (`PulseHUD.StressWorker`):**
  - **Hardware DMA VRAM Bandwidth Sweeper (`CopyBufferRegion`)** with bit-exact verify & automatic GPU-aware sweep ranges (GDDR7 `+0..+3000` on RTX 50-series, GDDR5X strap-safe `+0..+1600` on Pascal, safe `+0..+1500` on other GPUs)
  - **DXR 1.1 Hardware Raytracing** (`ID3D12Device5` SM 6.5 `RayQuery` with automatic D3D12 high-load Raster fallback on non-DXR GPUs like GTX 1080 Ti)
  - **Multi-Arch CUDA Compute SDC Verifier** (`sm_80+` Tensor Core FP16→FP32 MMA on Ampere/Ada/Blackwell; automatic `sm_61` bit-exact FP32 FMA fallback on Pascal/Volta/Turing)
- **Live Localhost Web Dashboard (`http://127.0.0.1:47890/`):** Real-time telemetry, auto-scaling VRAM GB/s SVG chart, warm shootout table, streaming logs, and 1-click import into Quick OC presets.
- **Safety First:** **Per-Game Auto-OC + Auto-Stock on Desktop**, **Thermal Auto-Stepdown** (both Blackwell & Pascal V/F ladders), **15s In-Game A/B Benchmark (`Alt+Shift+B`)** with silent VRAM ECC/EDC regression detection, and **Hard-Reboot Crash-Safe Boot Guard**.

## Default Hotkeys
| Hotkey | Action |
|---|---|
| `Alt + Shift + H` | Toggle visibility (or Peek on desktop while in Games-Only mode) |
| `Ctrl + Alt + O` / `Alt + Shift + O` | Quick-cycle layout in-game (`MinimalBar` → `CornerBlock` → `GraphHud`) |
| `Alt + Shift + D` | Toggle on-demand **Detailed Inspector Drawer** |
| `Alt + Shift + L` | Toggle **Drag / Unlock Mode** (click-through off so you can move the overlay) |
| `Alt + Shift + B` | Run 15-second **In-Game A/B Benchmark** (FPS, 1% Low, Power, VRAM ECC/EDC regression check) |

*(Click any hotkey field in **Settings → Hotkeys & Rules** and press any single key or combo to rebind instantly.)*

## Building & Running from Source
Prerequisites: **.NET 10 SDK** on Windows 10/11 x64.

```powershell
# 1. Download Intel's official standalone PresentMon v2 console binary into tools/presentmon/
.\scripts\setup-presentmon.ps1

# 2. Build & run unit tests
dotnet build .\PulseHUD.sln -c Release
dotnet test .\PulseHUD.sln -c Release

# 3. Launch (run from an elevated terminal or use Tray -> Restart as Admin for ETW FPS + CPU temps + NVML/NvAPI OC)
.\src\PulseHUD.App\bin\Release\net10.0-windows\PulseHUD.exe --peek
```

### Diagnostics Mode
```powershell
.\src\PulseHUD.App\bin\Release\net10.0-windows\PulseHUD.exe --diagnostics
```
