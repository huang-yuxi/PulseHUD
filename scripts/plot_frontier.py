import json
import os
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DATA_PATH = os.path.join(REPO_ROOT, "docs", "data", "rtx5090_speedway_runs.json")
OUT_PNG = os.path.join(REPO_ROOT, "docs", "images", "rtx5090_vf_pareto_frontier.png")

with open(DATA_PATH, "r", encoding="utf-8") as f:
    runs = json.load(f)

port_royal_runs = [
    {"id": "pr_stock", "label": "Stock (+0/+0)", "category": "Stock", "score": 33179, "power_w": 507.6, "core_avg": 2671.5, "temp_c": 76.0},
    {"id": "pr_950", "label": "VF Flat 950mV (+345)\nSilent Daily UV", "category": "PerPointVF", "score": 33193, "power_w": 450.8, "core_avg": 2610.6, "temp_c": 73.0},
    {"id": "pr_1025", "label": "VF Flat 1025mV (+315)\nSweet-Spot Daily", "category": "PerPointVF", "score": 34374, "power_w": 495.6, "core_avg": 2802.7, "temp_c": 75.0},
    {"id": "pr_1085", "label": "VF Flat 1085mV (+315)\nHigh-Tier Peak", "category": "PerPointVF", "score": 34937, "power_w": 524.3, "core_avg": 2902.6, "temp_c": 77.0},
]

plt.style.use("dark_background")
fig, (ax, ax2) = plt.subplots(1, 2, figsize=(16.5, 7.2), dpi=160, gridspec_kw={"width_ratios": [1.55, 1.0]})
fig.patch.set_facecolor("#0b0f17")
for a in (ax, ax2):
    a.set_facecolor("#111827")

colors = {
    "Stock": "#94a3b8",
    "PowerLimit": "#f59e0b",
    "ClockCap": "#38bdf8",
    "MaxOC": "#a78bfa",
    "PerPointVF": "#34d399",
}
markers = {
    "Stock": "X",
    "PowerLimit": "s",
    "ClockCap": "o",
    "MaxOC": "^",
    "PerPointVF": "*",
}
sizes = {
    "Stock": 150,
    "PowerLimit": 95,
    "ClockCap": 100,
    "MaxOC": 115,
    "PerPointVF": 250,
}

# --- LEFT PANEL: 3DMark Speed Way (23 runs) ---
passing = [r for r in runs if r.get("passed", True)]
failed = [r for r in runs if not r.get("passed", True)]

for cat in ["Stock", "PowerLimit", "ClockCap", "MaxOC", "PerPointVF"]:
    pts = [r for r in passing if r["category"] == cat]
    if not pts:
        continue
    ax.scatter(
        [p["power_w"] for p in pts],
        [p["score"] for p in pts],
        c=colors[cat], marker=markers[cat], s=sizes[cat],
        label=cat, zorder=5, edgecolors="#0b0f17", linewidths=0.8
    )

if failed:
    ax.scatter(
        [p["power_w"] for p in failed],
        [p["score"] for p in failed],
        c="#ef4444", marker="X", s=210,
        label="Unstable / TDR (Excluded)", zorder=7, edgecolors="#0b0f17", linewidths=0.9
    )

sorted_pts = sorted(passing, key=lambda r: (r["power_w"], -r["score"]))
frontier = []
best_score = -1
for r in sorted_pts:
    if r["score"] > best_score:
        frontier.append(r)
        best_score = r["score"]

if len(frontier) >= 2:
    ax.plot(
        [p["power_w"] for p in frontier],
        [p["score"] for p in frontier],
        color="#34d399", linestyle="--", linewidth=2.3, alpha=0.88,
        label="Verified Pareto Frontier", zorder=4
    )

# Clean non-overlapping labels for key points
sw_offsets = {
    "01_stock": (8, -24),
    "07_pl400_255": (8, -8),
    "08_pl450_255": (8, -14),
    "09_pl500_255": (-98, -24),
    "11_cap2650_255": (-108, -16),
    "02_uv2850_255": (10, -26),
    "03_uv2850_300": (-14, -34),
    "10_cap3050_255": (-95, -24),
    "04_maxoc_210": None,
    "05_maxoc_255": None,
    "06_maxoc_300": (8, -8),
    "19_vf_flat_900mv": (-2, 16),
    "16_vf_flat_920mv": (-115, 16),
    "12_vf_flat_950mv": (-128, 12),
    "22_vf_flat_950mv_390": (-128, 30),
    "13_vf_flat_985mv": (-145, 42),
    "21_vf_flat_1025mv_315": (-118, 42),
    "17_vf_flat_1050mv": (-12, 42),
    "18_vf_flat_1085mv": (24, 34),
    "15_vf_taper_375_285": (10, 10),
}
for r in passing:
    off = sw_offsets.get(r["id"], (8, 10))
    if off is None:
        continue
    dx, dy = off
    lbl = f"{r['label']}\n{r['score']:,} ({r['core_avg']:.0f} MHz)"
    ax.annotate(
        lbl, (r["power_w"], r["score"]), xytext=(dx, dy), textcoords="offset points",
        fontsize=7.3, color=colors.get(r["category"], "#e2e8f0"),
        fontweight="bold" if r["category"] in ("PerPointVF", "Stock") else "normal",
        bbox=dict(boxstyle="round,pad=0.18", facecolor="#0b0f17", edgecolor="none", alpha=0.80),
        arrowprops=dict(arrowstyle="-", color=colors.get(r["category"], "#475569"), alpha=0.45, lw=0.8),
        zorder=6,
    )

for r in failed:
    if "950mv" in r["id"]:
        dx, dy = (-195, 62)
        lbl = f"UNSTABLE (TDR)\n950mV (+435) · Peak {r['core_peak']} MHz"
    else:
        dx, dy = (-130, 56)
        lbl = f"UNSTABLE (TDR r2)\n1025mV (+360) · {r['score']:,}"
    ax.annotate(
        lbl, (r["power_w"], r["score"]), xytext=(dx, dy), textcoords="offset points",
        fontsize=7.6, color="#f87171", fontweight="bold",
        bbox=dict(boxstyle="round,pad=0.22", facecolor="#1f0a0a", edgecolor="#ef4444", alpha=0.9),
        arrowprops=dict(arrowstyle="-", color="#ef4444", alpha=0.8, lw=1.0),
        zorder=8,
    )

ax.set_xlim(365, 595)
ax.set_ylim(11850, 15350)
x_grid = np.linspace(365, 588, 100)
for eff in [26, 28, 30, 32]:
    ax.plot(x_grid, x_grid * eff, color="#1f2937", linestyle=":", linewidth=1.0, zorder=1)
ax.grid(True, color="#1e293b", linestyle="-", linewidth=0.7, alpha=0.6)
ax.set_xlabel("Average GPU Power During Speed Way (Watts)", fontsize=10.5, fontweight="bold", color="#cbd5e1", labelpad=8)
ax.set_ylabel("3DMark Speed Way Graphics Score", fontsize=10.5, fontweight="bold", color="#cbd5e1", labelpad=8)
ax.set_title("Speed Way — 375 W to 560 W Pareto Frontier (23 Runs)", fontsize=12.5, fontweight="bold", color="#f8fafc", pad=12)
ax.legend(loc="lower right", frameon=True, facecolor="#0f172a", edgecolor="#334155", fontsize=8.3)

# --- RIGHT PANEL: 3DMark Port Royal Cross-Validation (4 runs) ---
pr_stock = [p for p in port_royal_runs if p["category"] == "Stock"]
pr_vf = [p for p in port_royal_runs if p["category"] == "PerPointVF"]

ax2.scatter(
    [p["power_w"] for p in pr_stock], [p["score"] for p in pr_stock],
    c=colors["Stock"], marker="X", s=190, label="Stock (+0 / +0 / 575W)", zorder=6, edgecolors="#0b0f17", linewidths=0.9
)
ax2.scatter(
    [p["power_w"] for p in pr_vf], [p["score"] for p in pr_vf],
    c=colors["PerPointVF"], marker="*", s=320, label="Verified Per-Point V/F (0 TDRs)", zorder=6, edgecolors="#0b0f17", linewidths=0.9
)
ax2.plot(
    [p["power_w"] for p in pr_vf], [p["score"] for p in pr_vf],
    color="#34d399", linestyle="--", linewidth=2.4, alpha=0.9, label="Port Royal V/F Frontier", zorder=4
)

pr_offsets = {
    "pr_stock": (-110, -34),
    "pr_950": (10, 14),
    "pr_1025": (-135, 18),
    "pr_1085": (-140, 14),
}
for p in port_royal_runs:
    dx, dy = pr_offsets[p["id"]]
    delta_pct = (p["score"] / 33179.0 - 1.0) * 100.0
    delta_w = p["power_w"] - 507.6
    tag = "Baseline" if p["category"] == "Stock" else f"{delta_pct:+.1f}% | {delta_w:+.1f}W"
    lbl = f"{p['label']}\n{p['score']:,} ({tag})\n{p['core_avg']:.0f} MHz · {p['temp_c']:.0f}°C"
    ax2.annotate(
        lbl, (p["power_w"], p["score"]), xytext=(dx, dy), textcoords="offset points",
        fontsize=8.1, color=colors[p["category"]], fontweight="bold",
        bbox=dict(boxstyle="round,pad=0.25", facecolor="#0b0f17", edgecolor=colors[p["category"]], alpha=0.85, lw=0.7),
        arrowprops=dict(arrowstyle="-", color=colors[p["category"]], alpha=0.7, lw=1.0),
        zorder=7,
    )

ax2.set_xlim(435, 545)
ax2.set_ylim(32750, 35450)
ax2.grid(True, color="#1e293b", linestyle="-", linewidth=0.7, alpha=0.6)
ax2.set_xlabel("Average GPU Power During Port Royal (Watts)", fontsize=10.5, fontweight="bold", color="#cbd5e1", labelpad=8)
ax2.set_ylabel("3DMark Port Royal Graphics Score", fontsize=10.5, fontweight="bold", color="#cbd5e1", labelpad=8)
ax2.set_title("Port Royal — Cross-Benchmark Validation (0 TDRs)", fontsize=12.5, fontweight="bold", color="#f8fafc", pad=12)
ax2.legend(loc="lower right", frameon=True, facecolor="#0f172a", edgecolor="#334155", fontsize=8.3)

fig.suptitle("RTX 5090 FE — Per-Point NvAPI V/F Curve Optimization (Speed Way + Port Royal)", fontsize=14.5, fontweight="bold", color="#f8fafc", y=0.98)
plt.tight_layout(rect=[0, 0, 1, 0.95])
plt.savefig(OUT_PNG, dpi=160)
print(f"SAVED {OUT_PNG}")
