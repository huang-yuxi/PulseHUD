# GTX 1080 Ti (Pascal GP102) — Per-Point NvAPI V/F Pareto, 20-Loop Stress & Real-Game Optimization Report

![GTX 1080 Ti Per-Point V/F Pareto Frontier](images/gtx1080ti_vf_pareto_frontier.png)

> **Hardware:** NVIDIA GeForce GTX 1080 Ti (GP102 · 11 GB Micron GDDR5X · VBIOS `86.02.39.00.90` · Driver `582.78` · `250 W` stock / `300 W` max) + Intel Core i5-11400F (6C/12T) on MSI MEG Z590I UNIFY (`DDR4-3200 16-18-18-38 CR2` Gear 1) · Auto Fan throughout
> **Scope:** **31 Clean-OS 3DMark Steel Nomad (DX12) Pareto Runs** (`18 PASS`, `13` empirically mapped TDR silicon walls across `825–1025 mV` + uniform OC + Taper-OC), **4 × 20-Loop Steel Nomad Stress Tests** (`2` thermal-soak wall discoveries + `2` full 20/20 PASS certifications at `99.6%` and `98.9%`), and **4 × Onimusha: Way of the Sword Benchmark** runs (`1080p Medium, RT Off, FSR 3.1.4`).

---

## Executive Summary — Verified Native PulseHUD Pascal V/F Presets

All 4 winning curves are built directly into **PulseHUD** (`OverlayConfig.CreateDefaultOcProfilesForGpu` for Pascal GPUs) via native C# `NvApiVfCurveService` (`nvapi64.dll` `0x507B4B59` mask size `0x182C` → 80 Pascal core points, `GPC2CLK` `2×` scaling, `12.667 MHz` Boost 3.0 bin snap + `+2000 kHz` floor-rounding counter, and automatic thermal stepdown ladder):

| PulseHUD Preset | NvAPI V/F Curve | GDDR5X VRAM (`NVML / AB`) | 20-Loop Steel Nomad Stress | Onimusha Score / FPS | Onimusha Power / Temp / Fan |
|---|---|---|---:|---:|---:|
| **Stock** | `+0 MHz` (`250 W`, `48%` PwrCap) | `5,508 MHz` (`+0 / +0`) | *Baseline (`2,202` single)* | `18,992` (*Playable*) · `54.87 / 34.51` | `161.7 W` · `63 °C @ 30%` |
| **Pascal VF Ultra-Eco 850mV** | `850 mV` Flat (`+165` → `1,784 MHz`) | `5,899 MHz` (`+800 / +400`) | *Single: `2,180 @ 186.5 W` (`11.7 pts/W`)* | — | *~62 °C @ 26% fan* |
| **Pascal VF Silent 900mV** | `900 mV` Flat (`+114` → `1,835 MHz`) | `5,899 MHz` (`+800 / +400`) | *3 bins below `1,873 MHz` wall* | **`18,944`** (`99.7%` Stock) · `54.56 / 34.26` | **`130.6 W (-31.1 W)`** · **`60 °C @ 23%`** |
| **Pascal VF Sweet-Spot 950mV** ★ | `950 mV` Flat (`+89` → `1,885 MHz`) | `5,899 MHz` (`+800 / +400`) | **PASS 20/20 · `99.6%`** (`2,253 / 2,245`, `244.7 W`, `67 °C`) | **`19,311` (`+1.7%`)** · `55.90 / 35.39` | **`141.3 W (-20.4 W)`** · **`61 °C @ 26%`** |
| **Pascal VF Peak 1025mV** ★ | `1025 mV` Flat (`+63` → `1,949 MHz`) | `5,899 MHz` (`+800 / +400`) | **PASS 20/20 · `98.9%`** (`2,308 / 2,282`, `274.6 W`, `70 °C`) | **`20,020` (`Good`, `+5.4%`)** · **`57.79 / 36.43`** | **`163.0 W (+1.3 W)`** · **`62 °C @ 30%`** |

---

## Key Pascal (GP102) Engineering Findings

1. **Native NvAPI Per-Point V/F Works Identically to Blackwell Once Mask Size `0x182C` & `GPC2CLK` Scaling Are Handled:**
   - Querying `NvAPI_GPU_GetClockBoostMask (0x507B4B59)` with struct size `0x182C` exposes all **80 Pascal core V/F points** (`pt[0..79]`, `450–1243.8 mV`) plus 4 auxiliary memory points (`pt[80..83]`, automatically excluded by `ExtractMonotonicCorePoints`).
   - Both `GetStatus (0x21537AD4)` and `SetControl (0x0733E009)` operate in **`GPC2CLK` (`2×` actual GPU clock)** with Boost 3.0 bin size **`12.667 MHz` (`25,333 kHz` GPC2CLK)**. Because the driver **floors** positive `deltaKhz` values to the lower bin, adding `+2,000 kHz` before `SetControl` guarantees exact intended bin placement.
2. **GDDR5X Memory Divider Straps & 20-Minute Thermal Soak:**
   - Direct D3D12 VRAM DMA bandwidth sweeps revealed a repeating divider strap pattern on Micron GDDR5X: `+200/+600/+1000/+1400 NVML` drop `-5%` bandwidth, while **`+400/+800/+1200/+1600 NVML`** scale cleanly (`421.6 → 447.7 → 471.3 → 482.0 GB/s`).
   - While `+1200 NVML` (`+600 AB`, `6,106 MHz`) passed single 60-second Steel Nomad runs with zero EDC regression (`2,306` vs `+800 NVML` `2,289`), 20-minute continuous heat-soak Stress Testing tripped TDRs on Loop 4 (`950 mV +114`) and Loop 13 (`950 mV +101`). Stepping down 1 core bin and setting daily GDDR5X to **`+800 NVML` (`+400 AB`, `5,899 MHz`)** yielded **0 TDRs across 40 consecutive minutes** of 20-loop Stress Testing (`99.6%` at `950 mV` and `98.9%` at `1025 mV`).
3. **Why Flat-Top Curves Beat Taper-OC on Pascal:**
   - Unlike RTX 5090 (Blackwell), where high-voltage Taper-OC thrives, Pascal Boost 3.0 cold-boot spikes hit the upper V/F ceiling instantly (`p2_vf_taper_114_76` spiked to `2,037 MHz` at `50.8 °C` and TDR'd within 6s). Capping the upper plateau flat at `1025 mV` (`1,949 MHz`) eliminated both cold-boot overshoot TDRs and the `35%` power-limit oscillation seen under uniform OC (`1.1%` PowerCap across 20 loops!).

---

## Real-Game Validation #1 — Onimusha: Way of the Sword Benchmark (`1080p Medium, RT Off, FSR 3.1.4`)

| Profile | Rating | Score | Avg FPS | 1% Low | Cinematic (Avg / 1%) | Battle (Avg / 1%) | Avg Core / Mem | Avg Power | Efficiency | Peak Temp / Fan |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **Stock (`250 W`)** | *Playable* | `18,992` | `54.87` | `34.51` | `66.39 / 43.90` | `43.23 / 33.29` | `1917 / 5508` | `161.7 W` | `0.339 FPS/W` | `63 °C @ 30%` |
| **Pascal VF Silent 900mV** | *Playable* | `18,944` (`-0.3%`) | `54.56` | `34.26` | `66.13 / 44.23` | `42.91 / 33.38` | `1834 / 5899` | **`130.6 W` (`-31.1 W`)** | **`0.418 FPS/W` (`+23.1%`)** | **`60 °C @ 23%`** |
| **Pascal VF Sweet-Spot 950mV** | *Playable* | **`19,311` (`+1.7%`)** | **`55.90`** | **`35.39`** | `67.73 / 43.66` | `43.90 / 34.42` | `1885 / 5899` | **`141.3 W` (`-20.4 W`)** | **`0.396 FPS/W` (`+16.6%`)** | **`61 °C @ 26%`** |
| **Pascal VF Peak 1025mV** | **Good** | **`20,020` (`+5.4%`)** | **`57.79`** | **`36.43`** | **`70.13 / 43.95`** | **`45.33 / 35.39`** | `1949 / 5899` | **`163.0 W` (`+1.3 W`)** | **`0.355 FPS/W` (`+4.5%`)** | **`62 °C @ 30%`** |

---

## Real-Game Validation #2 — Forza Horizon 6 Benchmark Mode (`1080p Medium, VSync Off, Unlocked FPS`)

> **Stability Discovery:** On Pascal legacy security driver `582.78`, Factory Stock (`1911 MHz` floating Boost 3.0) passed fresh launches (`73 FPS`) but crashed `2/2` times on `[Y] Restart` with `FHC11` (`DXGI_ERROR_DEVICE_HUNG` `[PAGEFAULT] TrackPresentation11::RenderModelInstances`). Both flat-locked NvAPI V/F curves (`950 mV` and `1025 mV`) passed **`2/2` consecutive runs including `[Y] Restart` (`0` TDRs)** — delivering higher efficiency and fewer stutters than Stock!

| Profile | Stability (incl. Restart) | Achieved FPS | GPU (Avg / 1% / 0.1%) | CPU Render (Avg / 1% / 0.1%) | GPU-Bound | Stutters | Avg Power | GPU FPS/W | Peak Temp / Fan |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **Stock (`250 W`)** | 1/3 (`FHC11` on reload) | `73 FPS` | `76.1 / 65.5 / 63.1` | `82.5 / 58.1 / 50.5` | `66.9%` | `5` | `165.8 W` | `0.459` | `61 °C @ 28%` |
| **Pascal VF Sweet-Spot 950mV** *(T1 / T2)* | **2/2 PASS (`0` TDRs)** | **`73 FPS`** *(72 / 73)* | **`75.9 / 65.8 / 63.4`** | `88.7 / 64.4 / 55.8` | `86.0%` | **`1`** | **`141.3 W` (`-24.5 W`)** | **`0.537` (`+17.0%`)** | **`59 °C @ 21%`** |
| **Pascal VF Peak 1025mV** *(T1 / T2)* | **2/2 PASS (`0` TDRs)** | **`75 FPS`** *(74 / 75)* | **`77.5 / 66.5 / 63.9`** | `88.8 / 65.3 / 57.5` | `83.1%` | **`3`** | **`160.8 W` (`-5.0 W`)** | **`0.482` (`+5.0%`)** | **`60 °C @ 26%`** |

---

## 20-Loop Steel Nomad Stress Test Certification

| Profile | Loops Completed | Result | Frame Rate Stability | Best / Worst Loop | Avg Core | Avg Power | Peak Temp / Fan | TDRs |
|---|---:|---|---:|---:|---:|---:|---:|---:|
| `VF 950 mV +114` / `+1200` VRAM | 4 / 20 | FAIL | — | — | `1,911 MHz` | `240.6 W` | `66 °C @ 38%` | 1 |
| `VF 950 mV +101` / `+1200` VRAM | 13 / 20 | FAIL | — | — | `1,898 MHz` | `243.3 W` | `67 °C @ 42%` | 1 |
| **`Pascal VF Sweet-Spot 950mV` (`+89` / `+800`)** | **20 / 20** | **PASS** | **`99.6%`** | **`2,253 / 2,245`** | **`1,885 MHz`** | **`244.7 W`** | **`67 °C @ 42%`** | **0** |
| **`Pascal VF Peak 1025mV` (`+63` / `+800`)** | **20 / 20** | **PASS** | **`98.9%`** | **`2,308 / 2,282`** | **`1,936 MHz`** | **`274.6 W`** | **`70 °C @ 50%`** | **0** |

---

## Complete 31-Run Clean-OS Steel Nomad Pareto Sweep

Raw JSON: [docs/data/gtx1080ti_steelnomad_runs.json](data/gtx1080ti_steelnomad_runs.json)

| # | Run ID | Configuration | Score | Avg Power | Efficiency | Core Avg / Peak | Peak Temp / Fan | Status |
|---:|---|---|---:|---:|---:|---:|---:|---|
| 1 | `r01_stock_check` | **Stock (`250 W`, `+0 / +0`)** | **2,202** | `247.4 W` | `8.90 pts/W` | `1870 / 1949` | `67 °C / 38%` | **PASS** |
| 2 | `r02_maxpwr_300w` | Max Power (`300 W`, `+0 / +0`) | 2,235 | `267.5 W` | `8.36 pts/W` | `1909 / 1923` | `67 °C / 40%` | PASS |
| 3 | `r03_vram_800` | `300 W` + VRAM `+800 NVML` (`5,899 MHz`) | 2,289 | `278.8 W` | `8.21 pts/W` | `1910 / 1923` | `68 °C / 42%` | PASS |
| 4 | `r04_vram_1200` | `300 W` + VRAM `+1200 NVML` (`6,106 MHz`) | 2,306 | `280.3 W` | `8.23 pts/W` | `1908 / 1923` | `69 °C / 43%` | PASS |
| 5 | `r_uni_50` | Uniform OC `+50 / +1200 / 300 W` | 2,344 | `282.9 W` | `8.29 pts/W` | `1943 / 1961` | `69 °C / 44%` | PASS |
| 6 | `r_uni_75` | **Uniform OC `+75 / +1200 / 300 W`** | **2,359** | `282.7 W` | `8.34 pts/W` | `1962 / 1987` | `69 °C / 44%` | **PASS (Peak Single)** |
| 7 | `r_uni_100` | Uniform OC `+100 / +1200 / 300 W` | — | `174.9 W` | — | `1998 / 2012` | `57 °C / 17%` | **TDR WALL** |
| 8 | `p2_vf_825_139` | **VF Flat `825 mV` (`+139` → `1708 MHz`)** | **2,126** | **`173.4 W`** | **`12.26 pts/W`** | `1708 / 1708` | `62 °C / 23%` | **PASS (Record Eff)** |
| 9 | `p2_vf_850_139` | VF Flat `850 mV` (`+139` → `1759 MHz`) | 2,157 | `184.4 W` | `11.70 pts/W` | `1759 / 1759` | `63 °C / 27%` | PASS |
| 10 | `p2_vf_850_165` | **VF Flat `850 mV` (`+165` → `1784 MHz`)** | **2,180** | **`186.5 W`** | **`11.69 pts/W`** | `1783 / 1784` | `62 °C / 26%` | **PASS (Ultra-Eco)** |
| 11 | `r_vf_875_150` | **VF Flat `875 mV` (`+150` → `1809 MHz`)** | **2,209** | **`199.3 W`** | **`11.08 pts/W`** | `1809 / 1809` | `63 °C / 28%` | **PASS (Stock @ -48W)** |
| 12 | `p2_vf_875_165` | VF Flat `875 mV` (`+165` → `1823 MHz`) | — | `189.6 W` | — | `1826 / 1835` | `62 °C / 24%` | **TDR WALL** |
| 13 | `r_vf_875_200` | VF Flat `875 mV` (`+200` → `1873 MHz`) | — | `93.4 W` | — | `1873 / 1873` | `51 °C / 16%` | **TDR WALL** |
| 14 | `p2_vf_900_114` | VF Flat `900 mV` (`+114` → `1825 MHz`) | 2,206 | `205.6 W` | `10.73 pts/W` | `1825 / 1835` | `63 °C / 29%` | PASS |
| 15 | `p2_vf_900_127` | **VF Flat `900 mV` (`+127` → `1838 MHz`)** | **2,241** | **`207.8 W`** | **`10.78 pts/W`** | `1838 / 1847` | `63 °C / 30%` | **PASS (Silent)** |
| 16 | `p2_vf_900_139` | VF Flat `900 mV` (`+139` → `1850 MHz`) | 2,226 | `208.9 W` | `10.66 pts/W` | `1850 / 1860` | `63 °C / 30%` | PASS (stretch) |
| 17 | `r_vf_900_150` | VF Flat `900 mV` (`+150` → `1873 MHz`) | — | `203.2 W` | — | `1873 / 1885` | `63 °C / 27%` | **TDR WALL** |
| 18 | `p2_vf_925_114` | VF Flat `925 mV` (`+114` → `1862 MHz`) | 2,263 | `220.3 W` | `10.27 pts/W` | `1862 / 1873` | `64 °C / 32%` | PASS |
| 19 | `p2_vf_925_127` | VF Flat `925 mV` (`+127` → `1875 MHz`) | 2,248 | `223.2 W` | `10.07 pts/W` | `1875 / 1885` | `65 °C / 33%` | PASS (stretch) |
| 20 | `r_vf_950_112` | **VF Flat `950 mV` (`+112` → `1912 MHz`)** | **2,317** | **`239.9 W`** | **`9.66 pts/W`** | `1912 / 1923` | `65 °C / 34%` | **PASS (Single Knee)** |
| 21 | `p2_vf_950_127` | VF Flat `950 mV` (`+127` → `1923 MHz`) | — | `222.7 W` | — | `1923 / 1936` | `64 °C / 32%` | **TDR WALL** |
| 22 | `r_vf_950_150` | VF Flat `950 mV` (`+150` → `1949 MHz`) | — | `109.4 W` | — | `1961 / 1961` | `52 °C / 17%` | **TDR WALL** |
| 23 | `p2_vf_975_101` | VF Flat `975 mV` (`+101` → `1924 MHz`) | 2,319 | `251.4 W` | `9.22 pts/W` | `1924 / 1936` | `66 °C / 37%` | PASS |
| 24 | `p2_vf_975_114` | VF Flat `975 mV` (`+114` → `1947 MHz`) | — | `188.7 W` | — | `1947 / 1949` | `55 °C / 17%` | **TDR WALL** |
| 25 | `p2_vf_1000_89` | VF Flat `1000 mV` (`+89` → `1948 MHz`) | — | `241.0 W` | — | `1948 / 1949` | `66 °C / 35%` | **TDR WALL** |
| 26 | `r_vf_1000_125` | VF Flat `1000 mV` (`+125` → `1974 MHz`) | — | `180.3 W` | — | `1983 / 1987` | `56 °C / 9%` | **TDR WALL** |
| 27 | `p2_vf_1025_76` | **VF Flat `1025 mV` (`+76` → `1952 MHz`)** | **2,342** | **`269.7 W`** | **`8.68 pts/W`** | `1952 / 1961` | `68 °C / 40%` | **PASS (Low-Throttle Peak)** |
| 28 | `p2_vf_1025_89` | VF Flat `1025 mV` (`+89` → `1975 MHz`) | — | `239.9 W` | — | `1975 / 1987` | `62 °C / 24%` | **TDR WALL** |
| 29 | `r_vf_1025_112` | VF Flat `1025 mV` (`+112` → `1987 MHz`) | — | `188.9 W` | — | `1989 / 1999` | `57 °C / 8%` | **TDR WALL** |
| 30 | `p2_uni_87` | Uniform OC `+87 / +1200 / 300 W` | — | `256.9 W` | — | `1977 / 1999` | `66 °C / 34%` | **TDR WALL** |
| 31 | `p2_vf_taper_114_76` | VF Taper `>950 mV` (`+114 → +76`, `2037 MHz`) | — | `139.2 W` | — | `2012 / 2037` | `53 °C / 15%` | **TDR WALL** |
