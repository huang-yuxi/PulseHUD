# RTX 5090 FE — Deep Per-Point NvAPI V/F Optimization Report (875–1240 mV)

![RTX 5090 FE Deep Per-Point V/F Pareto Frontier](images/rtx5090_vf_pareto_frontier.png)

> **Hardware:** NVIDIA GeForce RTX 5090 Founders Edition (GB202 A1 · 32 GB GDDR7 · VBIOS `98.02.2E.00.03` · Driver `621.40`) + Intel Core Ultra 7 270K Plus (24-core) · PCIe 5.0 x16 (ReBAR ON) · Auto Fan throughout
> **Scope:** **43 Clean-OS Benchmark Runs** (`37` Speed Way including `3` empirical TDR breaking-point walls + `3` Port Royal + `3` Time Spy Extreme GT1 vs. TechPowerUp) at `0.0%` background GPU 3D usage.

---

## Executive Summary — The 5 Verified Native PulseHUD V/F Presets

All 5 winning curves are built directly into **PulseHUD** (`Tray → Quick OC (GPU)` & `Settings → Quick OC`) via native C# `NvApiVfCurveService` (`nvapi64.dll` `0x0733E009` with lifted `+1000 MHz` Blackwell clamp + Flat-Top & Taper-OC support + automatic thermal stepdown):

| PulseHUD Preset | NvAPI V/F Curve | VRAM | Speed Way | vs Stock | SW Power | TSE GT1 (4K) | Port Royal | Temp | Verified |
|---|---|---|---:|---:|---:|---:|---:|---|---|
| **Stock** | `+0 MHz` | 28G | **14,429** | Baseline | 545.5 W | **153.73 FPS** (`516.6 W`) | **34,302** (`518.5 W`) | 73°C | Baseline |
| **VF Ultra-Eco 875mV** *(33.0 pts/W!)* | `875 mV` Flat (`+900 MHz` → `2,482 MHz`) | 34G | **13,770** | -4.6% | **417.0 W (-128.5 W)** | — | — | **65°C (-8°C)** | **PASS · 0 TDRs** |
| **VF Silent 900mV** *(new king!)* | `900 mV` Flat (`+900 MHz` → `2,820 MHz`) | 34G | **14,730 / 14,700** *(avg 14,715)* | **+286 (+2.0%)** | **479.0 W (-66.5 W)** | **159.18 FPS** (`429.4 W`, **-87.2 W**) | — | **68–70°C** | **3/3 · 0 TDRs** |
| **VF Sweet-Spot 1025mV** *(daily)* | `1025 mV` Flat (`+315 MHz` → `3,082 MHz`) | 34G | **15,039** | **+610 (+4.2%)** | **539.1 W (-6.4 W)** | — | **35,520** *(Top 1%, -7.9 W)* | **72°C** | **3/3 · 0 TDRs** |
| **VF High-Tier 1085mV** | `1085 mV` Flat (`+315 MHz` → `3,195 MHz`) | 34G | **15,136** | **+707 (+4.9%)** | 563.6 W (+18.1 W) | — | — | 73°C | **PASS · 0 TDRs** |
| **VF Taper Peak** *(all-time peak)* | Taper `>975 mV` (`+390 → +240 MHz`) | 34G | **15,181** | **+752 (+5.2%)** | **563.6 W (+18.1 W)** | **165.34 FPS** (`548.9 W`, **+7.55%**) | — | 75°C | **2/2 · 0 TDRs** |

---

## 3DMark Time Spy Extreme GT1 (4K) vs. TechPowerUp RTX 5090 FE

Matching TechPowerUp's exact test (**Custom Run → Graphics Test 1 only**, Demo/GT2/CPU OFF, 4K):

| Configuration | Avg GPU Clock | VRAM | GT1 FPS | Gain vs Stock | Avg Power | Peak Temp |
|---|---:|---|---:|---:|---:|---:|
| **TechPowerUp RTX 5090 FE Stock** *(9800X3D bench)* | ~2,680 MHz | 28 Gbps | 157.1 FPS | Baseline | ~575 W limit | — |
| **TechPowerUp RTX 5090 FE OC + Max Power** *(uniform OC)* | 2,938 MHz | 34 Gbps | 166.9 FPS | **+6.24%** | 600 W limit | — |
| **Our RTX 5090 FE Stock** *(Core Ultra 7 270K, Auto Fan)* | 2,720 MHz | 28 Gbps | **153.73 FPS** | Baseline | 516.6 W | 73°C |
| **Our `VF Silent 900mV (+900)`** | 2,700 MHz | 34 Gbps | **159.18 FPS** | **+3.55%** | **429.4 W (-87.2 W)** | **68°C (-5°C)** |
| **Our `VF Taper Peak (>975mV +390→+240)`** | **3,027 MHz** *(+89 MHz vs TPU!)* | 34 Gbps | **165.34 FPS** | **+7.55% (+1.31% vs TPU!)** | **548.9 W** | **75°C** |

> **Key Takeaway:** Our Per-Point NvAPI Taper-OC ran **`+89 MHz` faster avg clock** (`3,027` vs `2,938 MHz`) and delivered **`+7.55%` OC scaling vs TechPowerUp's `+6.24%`** on RTX 5090 FE — while **`VF Silent 900mV (+900)`** beat TechPowerUp's Stock FE (`159.18` vs `157.1 FPS`) at only **`429.4 W` (`-87 W` below our Stock!)**.

---

## Deep Low-Voltage & Breaking-Point Discovery (`875–950 mV` + High-End Taper)

Why did pushing `875–900 mV` up to `+900 MHz` shatter the entire `390–505 W` frontier?
- Below `940 mV`, NVIDIA's stock RTX 5090 V/F table is steep (`~13.8 MHz/mV`: `875 mV = 1,582 MHz`, `900 mV = 1,920 MHz`, `915 mV = 2,092 MHz`, `925 mV = 2,257 MHz`, `940 mV = 2,430 MHz`, `950 mV = 2,520 MHz`), leaving massive untouched voltage headroom.
- **All 3 Empirical TDR Breaking Points Mapped:**
  1. `900 mV +1000 MHz` (`2,925 MHz` flat): **TDR FAIL** (`nvlddmkm 14/153 ×8`) on launch — exact safe peak is **`900 mV +900` (`2,820 MHz` flat, `14,730 / 14,700` @ `479 W`, 2/2 clean)**.
  2. `925 mV +660 MHz` (`2,917 MHz` flat): **TDR FAIL** (`nvlddmkm 14/153 ×8`) at 46s — safe peak `+600` (`14,555 @ 489 W`), strictly dominated by `900 mV +900`.
  3. `VF Taper >1025 mV (+405 → +300 MHz)`: **TDR FAIL** (`nvlddmkm 14/153 ×7`) at 29s on a `3,172 MHz` transition spike — exact safe peak is **`VF Taper >975 mV (+390 → +240 MHz)` (`15,181 @ 563.6 W`, `0` TDRs)**.

---

## Complete Clean-OS 3DMark Speed Way Dataset (37 Runs · 34 PASS + 3 Mapped TDR Walls)

Raw JSON: [docs/data/rtx5090_speedway_runs.json](data/rtx5090_speedway_runs.json)

| Run ID | Method / Curve | Score | Avg Power | Efficiency | Avg Core | Peak Core | Temp | Status |
|---|---|---:|---:|---:|---:|---:|---:|---|
| `c01_stock` | **Stock (`+0 / 28G / 575W`)** | **14,429** | 545.5 W | 26.45 pts/W | 2,666 MHz | 2,700 MHz | 73°C | PASS |
| `c02_pl400` | PL `400 W` (`+255 / 34G`) | 12,252 | 400.0 W | 30.63 pts/W | 2,123 MHz | 2,235 MHz | 64°C | PASS |
| `c03_pl450` | PL `450 W` (`+255 / 34G`) | 13,340 | 450.2 W | 29.63 pts/W | 2,434 MHz | 2,557 MHz | 65°C | PASS |
| `c04_pl500` | PL `500 W` (`+255 / 34G`) | 14,141 | 500.0 W | 28.28 pts/W | 2,673 MHz | 2,760 MHz | 69°C | PASS |
| `c05_cap2850` | NVML Cap `2850` (`+255 / 34G`) | 14,660 | 515.6 W | 28.43 pts/W | 2,587 MHz | 2,610 MHz | 70°C | PASS |
| `c06_maxoc_255` | Uniform MaxOC `+255 / 34G` | 14,989 | 568.2 W | 26.38 pts/W | 2,873 MHz | 2,917 MHz | 74°C | PASS |
| `c07_vf_900_345` | VF Flat `900 mV` (`+345`) | 12,764 | 390.9 W | 32.65 pts/W | 2,173 MHz | 2,182 MHz | 64°C | PASS |
| `c22_vf_900_450` | VF Flat `900 mV` (`+450`) | 13,196 | 409.3 W | 32.24 pts/W | 2,262 MHz | 2,272 MHz | 66°C | PASS |
| `c33_vf_875_900` | **VF Ultra-Eco `875 mV` (`+900`)** | **13,770** | **417.0 W** | **33.02 pts/W** | 2,365 MHz | 2,377 MHz | **65°C** | **PASS (Record Eff)** |
| `c23_vf_900_600` | VF Flat `900 mV` (`+600`) | 13,871 | 441.8 W | 31.40 pts/W | 2,369 MHz | 2,385 MHz | 68°C | PASS |
| `c08_vf_925_345` | VF Flat `925 mV` (`+345`) | 14,061 | 464.6 W | 30.26 pts/W | 2,400 MHz | 2,415 MHz | 67°C | PASS |
| `c24_vf_900_750` | **VF Flat `900 mV` (`+750`)** | **14,425** | **469.5 W** | **30.72 pts/W** | 2,464 MHz | 2,490 MHz | 69°C | **PASS (Stock @ -76W)** |
| `c27_vf_915_645` | VF Flat `915 mV` (`+645`) | 14,475 | 472.0 W | 30.67 pts/W | 2,494 MHz | 2,527 MHz | 71°C | PASS |
| `c25_vf_900_900` | **VF Silent `900 mV` (`+900`) r1** | **14,730** | **479.6 W** | **30.71 pts/W** | 2,568 MHz | 2,595 MHz | **69°C** | **PASS (2/2 King)** |
| `c34_vf_900_900_r2` | **VF Silent `900 mV` (`+900`) r2** | **14,700** | **478.4 W** | **30.73 pts/W** | 2,573 MHz | 2,610 MHz | 71°C | **PASS (2/2 King)** |
| `c26_vf_900_1000` | VF Flat `900 mV` (`+1000`) | — | ~485 W | — | — | 2,925 MHz | — | **TDR FAIL (launch)** |
| `c28_vf_915_750` | VF Flat `915 mV` (`+750`) | 14,602 | 487.7 W | 29.94 pts/W | 2,574 MHz | 2,610 MHz | 72°C | PASS |
| `c29_vf_925_600` | VF Flat `925 mV` (`+600`) | 14,555 | 488.9 W | 29.77 pts/W | 2,565 MHz | 2,602 MHz | 70°C | PASS |
| `c30_vf_925_660` | VF Flat `925 mV` (`+660`) | — | 491.2 W | — | 2,611 MHz | 2,647 MHz | 67°C | **TDR FAIL (46s)** |
| `c31_vf_940_450` | VF Flat `940 mV` (`+450`) | 14,571 | 492.0 W | 29.62 pts/W | 2,567 MHz | 2,610 MHz | 72°C | PASS |
| `c09_vf_950_345` | VF Flat `950 mV` (`+345`) | 14,585 | 502.1 W | 29.05 pts/W | 2,554 MHz | 2,587 MHz | 70°C | PASS |
| `c10_vf_950_375` | VF Flat `950 mV` (`+375`) r1 | 14,676 | 503.3 W | 29.16 pts/W | 2,577 MHz | 2,617 MHz | 69°C | PASS |
| `c20_vf_950_375_r2` | VF Flat `950 mV` (`+375`) r2 | 14,651 | 501.7 W | 29.20 pts/W | 2,584 MHz | 2,625 MHz | 69°C | PASS |
| `c32_vf_950_405` | VF Flat `950 mV` (`+405`) | 14,689 | 503.4 W | 29.18 pts/W | 2,599 MHz | 2,647 MHz | 71°C | PASS |
| `c11_vf_985_330` | VF Flat `985 mV` (`+330`) | 14,753 | 508.9 W | 28.99 pts/W | 2,662 MHz | 2,737 MHz | 71°C | PASS |
| `c12_vf_1010_330` | VF Flat `1010 mV` (`+330`) | 14,912 | 528.6 W | 28.21 pts/W | 2,733 MHz | 2,775 MHz | 71°C | PASS |
| `c13_vf_1025_315` | **VF Sweet-Spot `1025 mV` (`+315`)** | **15,039** | **539.1 W** | **27.90 pts/W** | 2,768 MHz | 2,812 MHz | **72°C** | **PASS (15K <Stock W)** |
| `c14_vf_1025_330` | VF Flat `1025 mV` (`+330`) | 15,004 | 539.1 W | 27.83 pts/W | 2,776 MHz | 2,820 MHz | 72°C | PASS (stretch) |
| `c15_vf_1055_330` | VF Flat `1050 mV` (`+330`) | 15,111 | 553.6 W | 27.30 pts/W | 2,846 MHz | 2,895 MHz | 73°C | PASS |
| `c19_vram2500` | VRAM Check: `1085 mV` (`+315 / 33G`) | 15,057 | 561.4 W | 26.82 pts/W | 2,889 MHz | 2,940 MHz | 74°C | PASS (`-79 pts` vs 34G) |
| `c16_vf_1085_315` | **VF High-Tier `1085 mV` (`+315`)** | **15,136** | 563.6 W | 26.86 pts/W | 2,881 MHz | 2,925 MHz | 73°C | PASS |
| `c17_vf_1085_345` | VF Flat `1085 mV` (`+345`) | 15,124 | 564.2 W | 26.81 pts/W | 2,915 MHz | 2,962 MHz | 74°C | PASS (stretch) |
| `c36_vf_taper_375_270` | VF Taper `>1000 mV` (`+375→+270`) | 15,103 | 562.0 W | 26.87 pts/W | 2,925 MHz | 3,037 MHz | 76°C | PASS |
| `c37_vf_taper_390_240` | **VF Taper Peak `>975 mV` (`+390→+240`)** | **15,181** | **563.6 W** | **26.94 pts/W** | 2,938 MHz | 3,060 MHz | 75°C | **PASS (Peak @ -7.4W)** |
| `c18_vf_taper` | VF Taper `>1025 mV` (`+345→+270`) r1 | 15,155 | 569.0 W | 26.63 pts/W | 2,938 MHz | 2,992 MHz | 74°C | PASS |
| `c21_vf_taper_r2` | VF Taper `>1025 mV` (`+345→+270`) r2 | 15,181 | 571.0 W | 26.59 pts/W | 2,939 MHz | 2,985 MHz | 74°C | PASS |
| `c35_vf_taper_405_300` | VF Taper `>1025 mV` (`+405→+300`) | — | 540.9 W | — | 2,979 MHz | 3,172 MHz | 68°C | **TDR FAIL (29s)** |
