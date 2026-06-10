namespace GregMc;

/// <summary>The single-page GUI served at "/". Plain HTML/JS, no build step.</summary>
public static class WebAssets
{
    public const string IndexHtml = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Greg-MC</title>
<style>
  :root { --bg:#0f1115; --panel:#181b22; --border:#2a2f3a; --text:#d7dae0; --dim:#8b93a1;
          --green:#3fb950; --red:#f85149; --accent:#58a6ff; }
  * { box-sizing:border-box; }
  body { margin:0; background:var(--bg); color:var(--text);
         font:14px/1.45 "Segoe UI", system-ui, sans-serif; height:100vh;
         display:flex; flex-direction:column; }
  header { padding:10px 16px; border-bottom:1px solid var(--border);
           display:flex; align-items:center; gap:10px; }
  header h1 { font-size:16px; margin:0; }
  header .sub { color:var(--dim); font-size:12px; }
  #layout { flex:1; display:flex; min-height:0; }
  aside { width:270px; border-right:1px solid var(--border); overflow-y:auto; padding:10px; }
  .card { background:var(--panel); border:1px solid var(--border); border-radius:8px;
          padding:10px 12px; margin-bottom:8px; cursor:pointer; }
  .card.sel { border-color:var(--accent); }
  .card .nm { font-weight:600; display:flex; align-items:center; gap:7px; }
  .dot { width:8px; height:8px; border-radius:50%; background:var(--red); flex:none; }
  .dot.on { background:var(--green); }
  .card .meta { color:var(--dim); font-size:12px; margin-top:2px; }
  main { flex:1; display:flex; flex-direction:column; min-width:0; }
  #bar { display:flex; align-items:center; gap:8px; padding:8px 12px;
         border-bottom:1px solid var(--border); flex-wrap:wrap; }
  #bar .nm { font-weight:600; margin-right:auto; }
  button { background:var(--panel); color:var(--text); border:1px solid var(--border);
           border-radius:6px; padding:5px 12px; cursor:pointer; font:inherit; }
  button:hover { border-color:var(--accent); }
  button:disabled { opacity:.45; cursor:default; }
  #console { flex:1; margin:0; padding:10px 12px; overflow-y:auto; background:#0a0c10;
             font:12px/1.5 Consolas, monospace; white-space:pre-wrap; word-break:break-word; }
  #cmdrow { display:flex; border-top:1px solid var(--border); }
  #cmd { flex:1; background:var(--panel); color:var(--text); border:0; padding:10px 12px;
         font:13px Consolas, monospace; outline:none; }
  #cmdrow button { border:0; border-left:1px solid var(--border); border-radius:0; }
  #note { color:var(--dim); font-size:12px; padding:4px 12px; border-top:1px solid var(--border); }
  #banner { display:none; background:#3d1d20; color:#ffb3b3; padding:6px 12px; font-size:13px; }
  dialog { background:var(--panel); color:var(--text); border:1px solid var(--border);
           border-radius:10px; max-height:80vh; width:540px; padding:0; }
  dialog::backdrop { background:rgba(0,0,0,.6); }
  dialog .dhead { padding:12px 16px; border-bottom:1px solid var(--border); font-weight:600; }
  dialog .dbody { padding:10px 16px; overflow-y:auto; max-height:55vh; }
  dialog .dfoot { padding:10px 16px; border-top:1px solid var(--border); text-align:right; }
  .prow { display:flex; gap:8px; margin-bottom:6px; align-items:center; }
  .prow label { width:230px; color:var(--dim); font-size:12px; overflow:hidden;
                text-overflow:ellipsis; white-space:nowrap; }
  .prow input { flex:1; background:#0a0c10; border:1px solid var(--border); color:var(--text);
                border-radius:5px; padding:4px 8px; font:12px Consolas, monospace; }
  #empty { margin:auto; color:var(--dim); }
</style>
</head>
<body>
<header><h1>Greg-MC</h1><span class="sub">all servers share game port <span id="gport">25565</span> &middot; one runs at a time</span></header>
<div id="banner"></div>
<div id="layout">
  <aside id="servers"></aside>
  <main id="main">
    <div id="bar" hidden>
      <span class="nm" id="selName"></span>
      <button id="bStart">Start</button>
      <button id="bStop">Stop</button>
      <button id="bRestart">Restart</button>
      <button id="bProps">Properties</button>
    </div>
    <pre id="console" hidden></pre>
    <div id="note" hidden></div>
    <div id="cmdrow" hidden>
      <input id="cmd" placeholder="Type a server command (e.g. say hello)..." autocomplete="off">
      <button id="bSend">Send</button>
    </div>
    <div id="empty">Select a server, or create one with <b>greg-mc create</b> on the host.</div>
  </main>
</div>
<dialog id="propsDialog">
  <div class="dhead">server.properties - <span id="propsName"></span></div>
  <div class="dbody" id="propsBody"></div>
  <div class="dfoot"><button id="bPropsCancel">Cancel</button> <button id="bPropsSave">Save</button></div>
</dialog>
<script>
const $ = id => document.getElementById(id);
let servers = [], sel = null, cursor = 0, live = false, busy = false;

function banner(msg) {
  const b = $('banner');
  b.textContent = msg; b.style.display = msg ? 'block' : 'none';
  if (msg) setTimeout(() => { if (b.textContent === msg) b.style.display = 'none'; }, 6000);
}

async function api(path, opts) {
  const r = await fetch('/api/' + path, opts);
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error || ('HTTP ' + r.status));
  return j;
}

function render() {
  const list = $('servers');
  list.innerHTML = '';
  for (const s of servers) {
    const d = document.createElement('div');
    d.className = 'card' + (s.name === sel ? ' sel' : '');
    d.innerHTML = '<div class="nm"><span class="dot' + (s.running ? ' on' : '') + '"></span>' +
      esc(s.name) + (s.current ? ' <span style="color:var(--dim)">(current)</span>' : '') + '</div>' +
      '<div class="meta">' + esc(s.type) + ' ' + esc(s.version) + ' &middot; ' +
      (s.running ? (s.supervised ? 'running (live console)' : 'running (external)') : 'stopped') + '</div>';
    d.onclick = () => select(s.name);
    list.appendChild(d);
  }
  const s = servers.find(x => x.name === sel);
  if (s) {
    $('selName').textContent = s.name;
    $('bStart').disabled = s.running || busy;
    $('bStop').disabled = !s.running || busy;
    $('bRestart').disabled = !s.running || busy;
    $('bSend').disabled = !s.running;
    $('gport').textContent = s.port;
  }
}

function select(name) {
  sel = name; cursor = 0; live = false;
  $('console').textContent = '';
  for (const el of ['bar','console','note','cmdrow']) $(el).hidden = false;
  $('empty').style.display = 'none';
  render();
  pollConsole();
}

async function refresh() {
  try { servers = await api('servers'); } catch (e) { banner(e.message); return; }
  if (sel && !servers.find(s => s.name === sel)) sel = null;
  render();
}

async function pollConsole() {
  if (!sel) return;
  const name = sel;
  try {
    const r = await api('servers/' + encodeURIComponent(name) + '/console?since=' + (live ? cursor : 0));
    if (name !== sel) return;
    const c = $('console');
    const atBottom = c.scrollHeight - c.scrollTop - c.clientHeight < 40;
    if (r.live) {
      if (!live) { c.textContent = ''; live = true; cursor = 0; }
      if (r.lines.length) c.textContent += r.lines.join('\n') + '\n';
      cursor = r.next;
      $('note').textContent = 'Live console (supervised by the web host).';
    } else {
      live = false;
      c.textContent = r.lines.length ? r.lines.join('\n') + '\n' : (r.running
        ? 'Server is running but was started outside the web host - showing logs/latest.log when available.\n'
        : 'Server is stopped. Press Start to launch it with a live console.\n');
      $('note').textContent = r.running
        ? 'Log-file view (started outside the web host). Commands go via RCON for Java servers.'
        : 'Stopped.';
    }
    if (atBottom) c.scrollTop = c.scrollHeight;
  } catch (e) { /* transient */ }
}

async function act(action) {
  if (!sel || busy) return;
  busy = true; render();
  try {
    const r = await api('servers/' + encodeURIComponent(sel) + '/' + action, { method: 'POST' });
    banner('');
    if (r.message) { $('console').textContent += '[greg-mc] ' + r.message + '\n'; }
  } catch (e) { banner(e.message); }
  busy = false;
  await refresh();
  pollConsole();
}

$('bStart').onclick = () => act('start');
$('bStop').onclick = () => act('stop');
$('bRestart').onclick = () => act('restart');

$('cmd').addEventListener('keydown', e => { if (e.key === 'Enter') $('bSend').click(); });
$('bSend').onclick = async () => {
  const v = $('cmd').value.trim();
  if (!v || !sel) return;
  $('cmd').value = '';
  try {
    const r = await api('servers/' + encodeURIComponent(sel) + '/command',
      { method: 'POST', headers: {'Content-Type': 'application/json'}, body: JSON.stringify({ command: v }) });
    if (!live) $('console').textContent += '> ' + v + '\n' + (r.message ? r.message + '\n' : '');
    const c = $('console'); c.scrollTop = c.scrollHeight;
  } catch (e) { banner(e.message); }
};

$('bProps').onclick = async () => {
  if (!sel) return;
  try {
    const r = await api('servers/' + encodeURIComponent(sel) + '/properties');
    const body = $('propsBody');
    body.innerHTML = '';
    for (const [k, v] of Object.entries(r.entries)) {
      const row = document.createElement('div');
      row.className = 'prow';
      const label = document.createElement('label'); label.textContent = k; label.title = k;
      const input = document.createElement('input'); input.value = v; input.dataset.key = k;
      if (k === 'server-port') input.disabled = true; // managed by greg-mc
      row.append(label, input);
      body.appendChild(row);
    }
    $('propsName').textContent = sel;
    $('propsDialog').showModal();
  } catch (e) { banner(e.message); }
};
$('bPropsCancel').onclick = () => $('propsDialog').close();
$('bPropsSave').onclick = async () => {
  const entries = {};
  for (const input of $('propsBody').querySelectorAll('input:not(:disabled)'))
    entries[input.dataset.key] = input.value;
  try {
    await api('servers/' + encodeURIComponent(sel) + '/properties',
      { method: 'PUT', headers: {'Content-Type': 'application/json'}, body: JSON.stringify(entries) });
    $('propsDialog').close();
    banner('Saved. Restart the server for changes to take effect.');
  } catch (e) { banner(e.message); }
};

function esc(s) { return String(s).replace(/[&<>"']/g, c => '&#' + c.charCodeAt(0) + ';'); }

refresh();
setInterval(refresh, 3000);
setInterval(pollConsole, 1500);
</script>
</body>
</html>
""";
}
