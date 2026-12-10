using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PulseHUD.Core.Models;

namespace PulseHUD.Core.Services;

/// <summary>
/// Lightweight embedded localhost HTTP status dashboard (http://127.0.0.1:47890/)
/// so the user can monitor Auto-Tune progress, live RTX 5090 telemetry, VRAM GB/s curve,
/// and Warm Shootout results right in Chrome/Edge — resilient even during WDDM TDRs.
/// </summary>
public sealed class AutoTuneWebServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly int _port;
    private readonly Func<TelemetrySnapshot> _getTelemetry;
    private readonly Func<AutoTuneStateSnapshot> _getTuneState;
    private readonly Func<AutoTuneMode, bool> _startTune;
    private readonly Action _stopTune;
    private readonly Action _resetStock;
    private readonly Action _importCandidates;
    private readonly Func<string, bool>? _armValidation;
    private readonly Func<ExternalValidationRecord?>? _finishValidation;
    private readonly Func<string, bool>? _stepDownCandidate;
    private readonly Func<(bool Launched, string Message)>? _launch3DMark;

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public string Url => $"http://127.0.0.1:{_port}/";
    public bool IsListening => _listener?.IsListening == true;

    public AutoTuneWebServer(
        Func<TelemetrySnapshot> getTelemetry,
        Func<AutoTuneStateSnapshot> getTuneState,
        Func<AutoTuneMode, bool> startTune,
        Action stopTune,
        Action resetStock,
        Action importCandidates,
        int port = 47890,
        Func<string, bool>? armValidation = null,
        Func<ExternalValidationRecord?>? finishValidation = null,
        Func<string, bool>? stepDownCandidate = null,
        Func<(bool Launched, string Message)>? launch3DMark = null)
    {
        _port = port;
        _getTelemetry = getTelemetry;
        _getTuneState = getTuneState;
        _startTune = startTune;
        _stopTune = stopTune;
        _resetStock = resetStock;
        _importCandidates = importCandidates;
        _armValidation = armValidation;
        _finishValidation = finishValidation;
        _stepDownCandidate = stepDownCandidate;
        _launch3DMark = launch3DMark;
    }

    public bool Start()
    {
        if (IsListening) return true;
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => ListenLoopAsync(_cts.Token));
            return true;
        }
        catch
        {
            _listener = null;
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            try
            {
                var ctx = await _listener.GetContextAsync().WaitAsync(ct);
                _ = Task.Run(() => HandleRequest(ctx), CancellationToken.None);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private void HandleRequest(HttpListenerContext ctx)
    {
        try
        {
            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            string method = ctx.Request.HttpMethod;

            if (path == "/" || path == "/index.html")
            {
                WriteText(ctx.Response, DashboardHtml, "text/html; charset=utf-8");
                return;
            }

            if (path == "/api/status")
            {
                var tel = _getTelemetry();
                var tune = _getTuneState();
                var payload = new
                {
                    url = Url,
                    isElevated = tel.IsElevated,
                    gpu = new
                    {
                        name = tel.Gpu.Name,
                        loadPct = tel.Gpu.UtilizationPct,
                        tempC = tel.Gpu.TemperatureC,
                        powerW = tel.Gpu.PowerWatts,
                        powerLimitW = tel.Gpu.PowerLimitWatts,
                        clockMhz = tel.Gpu.GraphicsClockMhz,
                        memClockMhz = tel.Gpu.MemoryClockMhz,
                        vramUsedGb = tel.Gpu.VramUsedGb,
                        vramTotalGb = tel.Gpu.VramTotalGb,
                        fanPct = tel.Gpu.FanSpeedPct,
                        throttle = tel.Gpu.ThrottleReason
                    },
                    cpu = new
                    {
                        name = tel.Cpu.Name,
                        loadPct = tel.Cpu.TotalLoadPct,
                        tempC = tel.Cpu.PackageTempC,
                        powerW = tel.Cpu.PackagePowerWatts,
                        clockMhz = tel.Cpu.AvgClockMhz
                    },
                    tune
                };
                WriteText(ctx.Response, JsonSerializer.Serialize(payload, JsonOptions), "application/json; charset=utf-8");
                return;
            }

            if (method == "POST" && path == "/api/start")
            {
                string? modeStr = ctx.Request.QueryString["mode"];
                var mode = Enum.TryParse<AutoTuneMode>(modeStr, true, out var parsed) ? parsed : AutoTuneMode.QuickTwoBand;
                bool started = _startTune(mode);
                WriteText(ctx.Response, JsonSerializer.Serialize(new { started, mode = mode.ToString() }, JsonOptions), "application/json");
                return;
            }

            if (method == "POST" && path == "/api/stop")
            {
                _stopTune();
                WriteText(ctx.Response, "{\"stopped\":true}", "application/json");
                return;
            }

            if (method == "POST" && path == "/api/reset-stock")
            {
                _resetStock();
                WriteText(ctx.Response, "{\"reset\":true}", "application/json");
                return;
            }

            if (method == "POST" && path == "/api/import-presets")
            {
                _importCandidates();
                WriteText(ctx.Response, "{\"imported\":true}", "application/json");
                return;
            }

            if (method == "POST" && path == "/api/validate-start")
            {
                string prof = ctx.Request.QueryString["profile"] ?? "Auto UV 2850";
                bool ok = _armValidation?.Invoke(prof) ?? false;
                WriteText(ctx.Response, JsonSerializer.Serialize(new { armed = ok, profile = prof }, JsonOptions), "application/json");
                return;
            }

            if (method == "POST" && path == "/api/validate-finish")
            {
                var rec = _finishValidation?.Invoke();
                WriteText(ctx.Response, JsonSerializer.Serialize(new { finished = rec != null, record = rec }, JsonOptions), "application/json");
                return;
            }

            if (method == "POST" && path == "/api/step-down")
            {
                string prof = ctx.Request.QueryString["profile"] ?? "Auto Max OC";
                bool ok = _stepDownCandidate?.Invoke(prof) ?? false;
                WriteText(ctx.Response, JsonSerializer.Serialize(new { stepped = ok, profile = prof }, JsonOptions), "application/json");
                return;
            }

            if (method == "POST" && path == "/api/launch-3dmark")
            {
                var res = _launch3DMark?.Invoke() ?? (false, "Not wired");
                WriteText(ctx.Response, JsonSerializer.Serialize(new { launched = res.Launched, message = res.Message }, JsonOptions), "application/json");
                return;
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch
        {
            try { ctx.Response.Close(); } catch { }
        }
    }

    private static void WriteText(HttpListenerResponse resp, string body, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        resp.ContentType = contentType;
        resp.ContentLength64 = bytes.Length;
        resp.Headers.Add("Cache-Control", "no-store");
        resp.OutputStream.Write(bytes, 0, bytes.Length);
        resp.OutputStream.Close();
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _cts?.Dispose();
    }

    private const string DashboardHtml = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1"/>
<title>PulseTune — Live RTX Auto-Tune Status</title>
<style>
  :root{--bg:#090d14;--card:#111827;--border:#1f2d42;--text:#f1f5f9;--muted:#94a3b8;--cyan:#38bdf8;--green:#34d399;--amber:#fbbf24;--red:#f87171;--violet:#a78bfa;}
  *{box-sizing:border-box;margin:0;padding:0}
  body{background:var(--bg);color:var(--text);font-family:'Segoe UI Variable','Segoe UI',system-ui,sans-serif;padding:20px;max-width:1180px;margin:0 auto;}
  .mono{font-family:'Cascadia Mono','Consolas',monospace;font-variant-numeric:tabular-nums;}
  header{display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap;margin-bottom:16px;}
  h1{font-size:22px;font-weight:650;display:flex;align-items:center;gap:10px;}
  .pill{font-size:11px;padding:3px 9px;border-radius:99px;font-weight:600;border:1px solid var(--border);background:#162033;color:var(--cyan);}
  .pill.run{background:#0f2f2b;border-color:var(--green);color:var(--green);}
  .pill.err{background:#3b1419;border-color:var(--red);color:var(--red);}
  .controls{display:flex;gap:8px;flex-wrap:wrap;}
  button{background:#182438;color:var(--text);border:1px solid #2b3f5e;border-radius:7px;padding:8px 13px;font-size:12.5px;font-weight:600;cursor:pointer;transition:.15s;}
  button:hover{background:#22334f;border-color:var(--cyan);}
  button.primary{background:#0369a1;border-color:var(--cyan);}
  button.danger{background:#7f1d1d;border-color:var(--red);}
  button.good{background:#0f766e;border-color:var(--green);}
  button:disabled{opacity:.45;cursor:not-allowed;}
  .banner{background:var(--card);border:1px solid var(--border);border-radius:10px;padding:13px 16px;margin-bottom:14px;}
  .prog-track{height:8px;background:#1b2638;border-radius:99px;overflow:hidden;margin-top:8px;}
  .prog-fill{height:100%;background:linear-gradient(90deg,var(--cyan),var(--green));width:0%;transition:width .4s ease;}
  .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(175px,1fr));gap:10px;margin-bottom:14px;}
  .card{background:var(--card);border:1px solid var(--border);border-radius:9px;padding:12px 14px;}
  .card .lbl{font-size:10.5px;color:var(--muted);font-weight:600;text-transform:uppercase;letter-spacing:.04em;}
  .card .val{font-size:21px;font-weight:700;margin-top:3px;}
  .card .sub{font-size:11px;color:var(--muted);margin-top:2px;}
  .split{display:grid;grid-template-columns:1fr 1fr;gap:14px;margin-bottom:14px;}
  @media(max-width:860px){.split{grid-template-columns:1fr;}}
  table{width:100%;border-collapse:collapse;font-size:12px;margin-top:8px;}
  th,td{text-align:left;padding:7px 8px;border-bottom:1px solid #1b2638;}
  th{color:var(--muted);font-size:10.5px;text-transform:uppercase;}
  .log-box{background:#0a0f18;border:1px solid var(--border);border-radius:8px;padding:10px;height:240px;overflow-y:auto;font-size:11.5px;line-height:1.5;}
  .log-pass{color:var(--green);} .log-warn{color:var(--amber);} .log-error{color:var(--red);} .log-info{color:#cbd5e1;}
  svg{width:100%;height:175px;display:block;margin-top:6px;background:#0b111c;border-radius:7px;}
</style>
</head>
<body>
<header>
  <h1>PulseTune Live Status <span id="stagePill" class="pill">IDLE</span> <span id="adminPill" class="pill">CHECKING</span></h1>
  <div class="controls">
    <button id="btnVram" onclick="startTune('VramSweepOnly')">VRAM Sweep (28→34G)</button>
    <button id="btnQuick" class="primary" onclick="startTune('QuickTwoBand')">Quick 2-Band (~15m)</button>
    <button id="btnFull" onclick="startTune('FullTwoBand')">Thorough 30m (DXR+Tensor)</button>
    <button id="btnImport" class="good" onclick="post('/api/import-presets')" style="display:none">Import Candidates to Presets</button>
    <button id="btnStop" class="danger" onclick="post('/api/stop')" disabled>Stop &amp; Reset Stock</button>
  </div>
</header>

<div class="banner">
  <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;">
    <div>
      <div id="statusBanner" style="font-size:14px;font-weight:600;">Connecting to PulseHUD...</div>
      <div id="actionLine" class="mono" style="font-size:12px;color:var(--muted);margin-top:2px;">Waiting for telemetry...</div>
    </div>
    <div id="pctLabel" class="mono" style="font-size:18px;font-weight:700;color:var(--cyan);">0%</div>
  </div>
  <div class="prog-track"><div id="progFill" class="prog-fill"></div></div>
</div>

<div class="grid">
  <div class="card"><div class="lbl">GPU Core Clock</div><div id="gClock" class="val mono" style="color:var(--cyan)">--- MHz</div><div id="gName" class="sub">NVIDIA GPU</div></div>
  <div class="card"><div class="lbl">VRAM Clock / Used</div><div id="gMem" class="val mono" style="color:var(--violet)">--- MHz</div><div id="gVram" class="sub">-- / -- GB</div></div>
  <div class="card"><div class="lbl">GPU Power</div><div id="gPower" class="val mono" style="color:var(--amber)">--- W</div><div id="gLimit" class="sub">Limit --- W · Throttle: None</div></div>
  <div class="card"><div class="lbl">GPU Temp / Fan</div><div id="gTemp" class="val mono" style="color:var(--red)">-- °C</div><div id="gFan" class="sub">Fan --% · Load --%</div></div>
  <div class="card"><div class="lbl">Active Candidate</div><div id="candVal" class="val mono" style="color:var(--green)">Stock</div><div id="candSub" class="sub">Best VRAM: +0 MHz</div></div>
</div>

<div class="split">
  <div class="card">
    <div class="lbl">GDDR7 VRAM Bandwidth Curve (D3D12 P0 · +0 to +3000 MHz in +500 Steps)</div>
    <svg id="vramSvg" viewBox="0 0 500 175"></svg>
    <div id="vramSummary" class="sub mono" style="margin-top:6px;">No VRAM sweep points yet.</div>
    <table style="margin-top:8px;">
      <thead><tr><th>Offset</th><th>Target</th><th>Peak Mem</th><th>Peak Core</th><th>Clean BW</th><th>Min</th><th>CV%</th><th>Status</th></tr></thead>
      <tbody id="vramBody" class="mono"><tr><td colspan="8" style="color:var(--muted)">No sweep data yet.</td></tr></tbody>
    </table>
  </div>
  <div class="card">
    <div class="lbl">Live Tuning Log</div>
    <div id="logBox" class="log-box mono"></div>
  </div>
</div>

<div class="card" style="margin-bottom:14px;">
  <div style="display:flex;justify-content:space-between;align-items:center;">
    <div class="lbl">Warm Multi-Engine Shootout (DXR 1.1 Gaming + CUDA Tensor Workstation)</div>
    <div id="driftNote" class="sub mono"></div>
  </div>
  <table>
    <thead>
      <tr><th>Profile</th><th>Core / Cap</th><th>VRAM</th><th>DXR FPS</th><th>vs Stock</th><th>Tensor TFLOPS</th><th>Avg / Peak Clock</th><th>Avg Power</th><th>Peak Temp</th><th>DXR / 100W</th><th>Status / Note</th></tr>
    </thead>
    <tbody id="shootoutBody" class="mono">
      <tr><td colspan="11" style="color:var(--muted)">Run Quick (~15m) or Thorough 30m Tune to populate warm DXR 1.1 + Tensor shootout results.</td></tr>
    </tbody>
  </table>
</div>

<div class="card">
  <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
    <div>
      <div class="lbl">Real-Engine Final Validator (3DMark Speed Way / Port Royal / Any Game)</div>
      <div class="sub">Applies a candidate, tracks PresentMon FPS + Clocks + Power + Windows TDR Events, and auto-steps down -15 MHz on driver reset.</div>
    </div>
    <div class="controls">
      <button onclick="post('/api/launch-3dmark')">Launch 3DMark</button>
      <button id="btnValUv" onclick="post('/api/validate-start?profile=Auto+UV+2850')">Arm &amp; Watch: Auto UV</button>
      <button id="btnValMax" onclick="post('/api/validate-start?profile=Auto+Max+OC')">Arm &amp; Watch: Auto Max OC</button>
      <button id="btnValFinish" class="good" onclick="post('/api/validate-finish')" disabled>Finish &amp; Score Run</button>
      <button onclick="post('/api/step-down?profile=Auto+UV+2850')">UV -15 MHz</button>
      <button onclick="post('/api/step-down?profile=Auto+Max+OC')">Max OC -15 MHz</button>
    </div>
  </div>
  <table style="margin-top:10px;">
    <thead>
      <tr><th>Time</th><th>Profile</th><th>App</th><th>Offsets</th><th>Dur</th><th>Avg FPS</th><th>1% Low</th><th>Avg / Peak Clk</th><th>Power</th><th>Peak Temp</th><th>Result</th></tr>
    </thead>
    <tbody id="valBody" class="mono">
      <tr><td colspan="11" style="color:var(--muted)">No external 3DMark / game validations recorded yet.</td></tr>
    </tbody>
  </table>
</div>

<script>
async function post(url){ try{ await fetch(url,{method:'POST'}); poll(); }catch(e){} }
async function startTune(mode){ await post('/api/start?mode='+mode); }

function renderVramChart(points){
  const svg=document.getElementById('vramSvg');
  if(!points||points.length===0){ svg.innerHTML='<text x="250" y="92" fill="#64748b" font-size="12" text-anchor="middle">Run VRAM Sweep or Auto-Tune to measure real D3D12 P0 GB/s</text>'; return; }
  const maxBw=Math.max(...points.map(p=>p.medianBandwidthGbPerSec),1200)*1.08;
  const minBw=Math.min(...points.map(p=>p.medianBandwidthGbPerSec))*0.92;
  const padL=48,padR=22,padT=18,padB=28,w=500-padL-padR,h=175-padT-padB;
  const xAt=(i)=>points.length===1?padL+w/2:padL+(i/(points.length-1))*w;
  const yAt=(v)=>padT+(1-Math.max(0,Math.min(1,(v-minBw)/(maxBw-minBw||1))))*h;
  let html='';
  for(let g=0;g<=2;g++){
    const v=minBw+(maxBw-minBw)*(g/2), y=yAt(v);
    html+=`<line x1="${padL}" y1="${y}" x2="${padL+w}" y2="${y}" stroke="#1f2d42" stroke-width="1"/>`;
    html+=`<text x="4" y="${y+3}" fill="#94a3b8" font-size="10">${v.toFixed(0)}</text>`;
  }
  const poly=points.map((p,i)=>`${xAt(i)},${yAt(p.medianBandwidthGbPerSec)}`).join(' ');
  html+=`<polyline fill="none" stroke="#38bdf8" stroke-width="2.2" points="${poly}"/>`;
  points.forEach((p,i)=>{
    const cx=xAt(i), cy=yAt(p.medianBandwidthGbPerSec);
    const col=p.passed?'#34d399':(p.isEccRegressed?'#fbbf24':'#f87171');
    html+=`<circle cx="${cx}" cy="${cy}" r="4.5" fill="${col}"/>`;
    html+=`<text x="${cx}" y="${cy-8}" fill="#e2e8f0" font-size="9.5" text-anchor="middle">${p.medianBandwidthGbPerSec.toFixed(0)}</text>`;
    html+=`<text x="${cx}" y="166" fill="#94a3b8" font-size="9.5" text-anchor="middle">+${p.afterburnerMemMhz}</text>`;
  });
  svg.innerHTML=html;
}

async function poll(){
  try{
    const r=await fetch('/api/status');
    const d=await r.json();
    const g=d.gpu, t=d.tune;
    document.getElementById('adminPill').textContent=d.isElevated?'ADMIN OK':'NEEDS ADMIN';
    document.getElementById('adminPill').className='pill '+(d.isElevated?'run':'err');

    const sp=document.getElementById('stagePill');
    sp.textContent=t.stage;
    sp.className='pill '+(t.isRunning?'run':(t.stage==='Failed'||t.stage==='PausedAfterHardReboot'?'err':''));

    document.getElementById('statusBanner').textContent=t.statusBanner||'Ready';
    document.getElementById('actionLine').textContent=t.currentAction||'';
    document.getElementById('pctLabel').textContent=Math.round(t.progressPct||0)+'%';
    document.getElementById('progFill').style.width=(t.progressPct||0)+'%';

    document.getElementById('btnVram').disabled=t.isRunning||!d.isElevated;
    document.getElementById('btnQuick').disabled=t.isRunning||!d.isElevated;
    document.getElementById('btnFull').disabled=t.isRunning||!d.isElevated;
    document.getElementById('btnStop').disabled=!t.isRunning;
    document.getElementById('btnImport').style.display=(!t.isRunning&&(t.bandResults.length>0||t.vramPoints.length>0))?'inline-block':'none';

    document.getElementById('gClock').textContent=g.clockMhz+' MHz';
    document.getElementById('gName').textContent=g.name;
    document.getElementById('gMem').textContent=g.memClockMhz+' MHz';
    document.getElementById('gVram').textContent=`VRAM ${g.vramUsedGb.toFixed(1)} / ${g.vramTotalGb.toFixed(0)} GB`;
    document.getElementById('gPower').textContent=g.powerW.toFixed(0)+' W';
    document.getElementById('gLimit').textContent=`Limit ${g.powerLimitW.toFixed(0)}W · ${g.throttle}`;
    document.getElementById('gTemp').textContent=g.tempC.toFixed(0)+' °C';
    document.getElementById('gFan').textContent=`Fan ${g.fanPct}% · Load ${g.loadPct.toFixed(0)}%`;

    document.getElementById('candVal').textContent=t.isTestingCandidate
      ? `+${t.pendingCoreOffsetMhz} / +${t.pendingMemOffsetMhz}`
      : (t.bandResults.length>0 ? `${t.bandResults.length} Bands Ready` : 'Stock');
    document.getElementById('candSub').textContent=`Best VRAM: +${t.bestVramOffsetMhz} MHz (${(28+(t.bestVramOffsetMhz*2)/1000).toFixed(0)} Gbps · ${t.bestVramBandwidthGbPerSec.toFixed(0)} GB/s)`;

    renderVramChart(t.vramPoints);
    if(t.vramPoints.length>0){
      const best=t.vramPoints.reduce((a,b)=>b.passed&&b.medianBandwidthGbPerSec>(a?.medianBandwidthGbPerSec||0)?b:a,null);
      document.getElementById('vramSummary').textContent=best?`Peak Verified: +${best.afterburnerMemMhz} MHz (${best.effectiveGbps.toFixed(0)} Gbps) @ ${best.medianBandwidthGbPerSec.toFixed(1)} GB/s (min ${best.minTrialBandwidthGbPerSec.toFixed(1)} GB/s)`:'Testing...';
      document.getElementById('vramBody').innerHTML=t.vramPoints.map(p=>`<tr>
        <td><b>+${p.afterburnerMemMhz}</b></td>
        <td>${p.effectiveGbps.toFixed(0)}G</td>
        <td style="color:var(--violet)">${p.peakMemClockMhz>0?p.peakMemClockMhz+' MHz':'-'}</td>
        <td style="color:var(--cyan)">${p.peakCoreClockMhz>0?p.peakCoreClockMhz+' MHz':'-'}</td>
        <td><b>${p.medianBandwidthGbPerSec.toFixed(1)}</b> GB/s</td>
        <td>${p.minTrialBandwidthGbPerSec.toFixed(0)}</td>
        <td>${p.cvPercent.toFixed(1)}%</td>
        <td style="color:${p.passed?'var(--green)':(p.isEccRegressed?'var(--amber)':'var(--red)')}">${p.passed?'✓ OK':p.note}</td>
      </tr>`).join('');
    }

    const lb=document.getElementById('logBox');
    const atBottom=lb.scrollHeight-lb.scrollTop-lb.clientHeight<40;
    lb.innerHTML=(t.logs||[]).map(l=>{
      const tm=new Date(l.timestamp).toLocaleTimeString();
      return `<div class="log-${l.level}">[${tm}] [${l.stage}] ${l.message}</div>`;
    }).join('');
    if(atBottom) lb.scrollTop=lb.scrollHeight;

    const tb=document.getElementById('shootoutBody');
    document.getElementById('driftNote').textContent=t.shootoutDriftPct>0?`Thermal Drift (Stock #1 vs #2): ${t.shootoutDriftPct.toFixed(2)}%`:'';
    if(t.shootoutRows&&t.shootoutRows.length>0){
      tb.innerHTML=t.shootoutRows.map(row=>`<tr>
        <td><b>${row.profileName}</b></td>
        <td>${row.coreOffsetMhz>=0?'+':''}${row.coreOffsetMhz} ${row.clockCeilingMhz>0?'· Cap '+row.clockCeilingMhz:'· Uncap'}</td>
        <td>+${row.memOffsetMhz} (${28+(row.memOffsetMhz*2)/1000}G)</td>
        <td>${row.graphicsScore.toFixed(1)}</td>
        <td style="color:${row.scoreVsStockPct>=101?'var(--green)':'var(--text)'}">${row.scoreVsStockPct.toFixed(1)}%</td>
        <td style="color:var(--violet)">${row.tensorTflops>0?row.tensorTflops.toFixed(1):'-'}</td>
        <td>${row.avgGpuClockMhz.toFixed(0)} / ${row.peakGpuClockMhz} MHz</td>
        <td>${row.avgPowerW.toFixed(0)} W</td>
        <td>${row.peakTempC.toFixed(0)} °C</td>
        <td style="color:var(--cyan)">${row.scorePer100W.toFixed(1)}</td>
        <td>${row.clockAssertionPassed?'✓':'⚠'} ${row.note}</td>
      </tr>`).join('');
    }

    document.getElementById('btnValUv').disabled=t.isRunning||t.isExternalValidationArmed||!d.isElevated;
    document.getElementById('btnValMax').disabled=t.isRunning||t.isExternalValidationArmed||!d.isElevated;
    document.getElementById('btnValFinish').disabled=!t.isExternalValidationArmed;
    const vb=document.getElementById('valBody');
    if(t.externalValidations&&t.externalValidations.length>0){
      vb.innerHTML=t.externalValidations.map(v=>`<tr>
        <td>${new Date(v.timestamp).toLocaleTimeString()}</td>
        <td><b>${v.profileName}</b></td>
        <td>${v.targetAppName}</td>
        <td>+${v.coreOffsetMhz} / +${v.memOffsetMhz}${v.clockCeilingMhz>0?' · Cap '+v.clockCeilingMhz:''}</td>
        <td>${v.durationSeconds.toFixed(0)}s</td>
        <td>${v.avgFps>0?v.avgFps.toFixed(1):'-'}</td>
        <td>${v.onePercentLowFps>0?v.onePercentLowFps.toFixed(1):'-'}</td>
        <td>${v.avgGpuClockMhz.toFixed(0)} / ${v.peakGpuClockMhz} MHz</td>
        <td>${v.avgPowerW.toFixed(0)} W</td>
        <td>${v.peakTempC.toFixed(0)} °C</td>
        <td style="color:${v.passed?'var(--green)':'var(--red)'}">${v.passed?'✓ ':'✗ '}${v.note}</td>
      </tr>`).join('');
    }
  }catch(e){}
}
poll();
setInterval(poll,1000);
</script>
</body>
</html>
""";
}
