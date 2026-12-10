# RTX 5090 FE — Local AI Inference Pareto Frontier (Qwen 3.8 27B Q4_K_M)

![RTX 5090 FE Qwen 3.8 27B Prefill & Decode Pareto Frontier](images/rtx5090_llm_vf_pareto_frontier.png)

> **Model & Runtime:** `Qwen3.8-27B-Q4_K_M.gguf` (`15.66 GB`, `100%` VRAM offload `-ngl 99`) on `llama.cpp` CUDA 12 (`FlashAttention ON`, `ctx=8192`, `cache_prompt=false`, `temp=0`, `seed=42`)
> **Methodology:** 20 Hz direct native `nvml.dll` Power/Clock/Temp polling separated cleanly across **Prefill (`4,706` tokens, 3× measured)** and **Decode (`256` tokens, 3× measured)** · Windows Event Log TDR check · SHA-256 deterministic output hash check (**14/14 bit-exact match `d6b22fcf7694` · 0 TDRs · 0 Silent Data Corruption**).

---

## Key AI Roofline Findings

1. **Core OC vs. GDDR7 Bandwidth Decomposition (Exact Hardware Proof):**
   - **Prefill (`4,706` tok) is almost 100% Compute-Bound:** Adding `34 Gbps` VRAM alone (`Stock Core + 34G`) added only **`+0.3%`** (`3,798 → 3,808 tok/s`), whereas **`VF Taper Peak (28G Core-only)`** jumped **`+6.6%`** (`4,049 tok/s`), and **`VF Taper Peak (34G)`** hit **`4,071.6 tok/s` (`+7.22%`)** at `2,945 MHz`.
   - **Decode (`256` tok) is almost 100% GDDR7 Bandwidth-Bound:** `VF Taper Peak (28G Core-only)` added only **`+0.7%`** (`76.50 → 77.02 tok/s`), whereas `Stock Core + 34G VRAM` immediately jumped **`+4.2%`** (`79.69 tok/s`), and **`VF High-Tier 1085mV (+315 / 34G)`** peaked at **`81.34 tok/s` (`+6.33%`)** while using **`-32.4 W` less power** than Stock Decode!
2. **`VF Silent 900mV (+900 / 34G)` Is the Undisputed Daily AI Champion:**
   - **Prefill:** **`3,895.9 tok/s`** (**`+2.59%` faster than Stock**) at **`465.6 W` (`-70.9 W` below Stock!)** — beating `VF 950mV` (`3,876 tok/s @ 510 W`) while saving **`-44 W`**.
   - **Decode:** **`80.66 tok/s`** (**`+5.44%` faster than Stock — `99.2%` of peak decode speed!**) at **`454.0 W` (`-70.7 W` below Stock!)**.
3. **Breaking Below the 400 W Hardware Power-Limit Floor:**
   - RTX 5090 FE's VBIOS clamps NVML power limits at `400 W` minimum (`PL 350W` clamped to `397 W`), whereas **`VF 850mV (+900 / 34G)`** ran cleanly down at **`334 W` (`-202 W` below Stock, `65°C`)**!
   - *(Engineering note on `VF 825mV +900`: at `825 mV`, flattening `1,807 MHz` requires `-1,350 MHz` at `1240 mV`, hitting the `-1,000 MHz` delta clamp and leaking onto the high-voltage rail (`478 W @ 1,832 MHz`); `850 mV` is the clean lower bound for `+900 MHz` flat-UV.)*

---

## Complete 14-Profile Qwen 3.8 27B Benchmark Table (0 TDRs · 14/14 Bit-Exact)

Raw JSON: [docs/data/rtx5090_qwen38_27b_runs.json](data/rtx5090_qwen38_27b_runs.json)

| # | Profile | Prefill (`4,706` tok) | Δ Prefill | Prefill Power | Prefill Clock | Decode (`256` tok) | Δ Decode | Decode Power | Δ Decode W | Temp | Bit-Exact / TDR |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 1 | **Stock (`+0 / 28G`)** | **3,797.6 tok/s** | Baseline | 536.5 W | 2,695 MHz | **76.50 tok/s** | Baseline | 524.7 W | Baseline | 67°C | Exact · 0 TDR |
| 2 | Stock Core + `34G` VRAM | 3,808.2 tok/s | +0.3% | 541.4 W | 2,670 MHz | **79.69 tok/s** | **+4.2%** | 536.4 W | +11.7 W | 71°C | Exact · 0 TDR |
| 3 | PL `350 W` *(400W floor)* | 3,288.2 tok/s | -13.4% | 397.3 W | 2,356 MHz | 73.45 tok/s | -4.0% | 395.8 W | -128.9 W | 68°C | Exact · 0 TDR |
| 4 | PL `450 W` (`+255 / 34G`) | 3,533.5 tok/s | -7.0% | 445.7 W | 2,539 MHz | 77.84 tok/s | +1.8% | 444.9 W | -79.8 W | 72°C | Exact · 0 TDR |
| 5 | VF `825 mV` (`+900`) *(clamp leak)* | 2,841.0 tok/s | -25.2% | 478.6 W | 1,832 MHz | 64.84 tok/s | -15.2% | 452.7 W | -72.0 W | 75°C | Exact · 0 TDR |
| 6 | **VF `850 mV` (`+900 / 34G`)** | 3,142.7 tok/s | -17.2% | **334.3 W** | 2,128 MHz | 66.97 tok/s | -12.5% | **336.1 W** | **-188.6 W** | **69°C** | Exact · 0 TDR |
| 7 | **VF Ultra-Eco `875 mV` (`+900`)** | 3,589.5 tok/s | -5.5% | **427.5 W** | 2,459 MHz | 75.51 tok/s | -1.3% | **434.7 W** | **-90.0 W** | 72°C | Exact · 0 TDR |
| 8 | VF `900 mV` (`+600 / 34G`) | 3,592.5 tok/s | -5.4% | 422.8 W | 2,466 MHz | 76.11 tok/s | -0.5% | 414.1 W | -110.6 W | 73°C | Exact · 0 TDR |
| 9 | **VF Silent `900 mV` (`+900`)** | **3,895.9 tok/s** | **+2.6%** | **465.6 W** | 2,724 MHz | **80.66 tok/s** | **+5.4%** | **454.0 W** | **-70.7 W** | 75°C | **Exact · 0 TDR** |
| 10 | VF `950 mV` (`+375 / 34G`) | 3,876.2 tok/s | +2.1% | 509.6 W | 2,720 MHz | 80.83 tok/s | +5.7% | 479.5 W | -45.2 W | 77°C | Exact · 0 TDR |
| 11 | **VF Sweet-Spot `1025 mV` (`+315`)** | **4,001.6 tok/s** | **+5.4%** | 548.9 W | 2,847 MHz | **81.15 tok/s** | **+6.1%** | 493.4 W | -31.3 W | 79°C | **Exact · 0 TDR** |
| 12 | **VF High-Tier `1085 mV` (`+315`)** | **4,028.3 tok/s** | **+6.1%** | 564.8 W | 2,901 MHz | **81.34 tok/s** | **+6.3%** | **492.3 W** | **-32.4 W** | 79°C | **Exact · 0 TDR** |
| 13 | **VF Taper Peak (`>975mV +390→+240`)** | **4,071.6 tok/s** | **+7.2%** | **564.3 W** | **2,945 MHz** | **80.87 tok/s** | **+5.7%** | **483.6 W** | **-41.1 W** | 80°C | **Exact · 0 TDR** |
| 14 | VF Taper Peak (`28G` Core-only) | **4,049.2 tok/s** | **+6.6%** | 568.6 W | 2,960 MHz | 77.02 tok/s | +0.7% | 486.5 W | -38.2 W | 79°C | Exact · 0 TDR |
