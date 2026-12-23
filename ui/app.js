"use strict";
/* BUGjoy — painel (Estilo Bug). Conversa com o app pelo WebView2. */

const $ = s => document.querySelector(s);
const $$ = s => [...document.querySelectorAll(s)];
const host = window.chrome && window.chrome.webview;
const send = msg => host ? host.postMessage(msg) : demo.handle(msg);
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const pct = v => Math.round(v * 100) + "%";

const BTN = ["cross","circle","square","triangle","l1","r1","l3","r3","share","options","ps","touch","up","down","left","right","l2","r2"];
const BIT = Object.fromEntries(BTN.map((k, i) => [k, 1 << i]));
const PS_LABEL = { cross:"✕", circle:"○", square:"□", triangle:"△", l1:"L1", r1:"R1", l2:"L2", r2:"R2", l3:"L3", r3:"R3", share:"SHARE", options:"OPTIONS", ps:"PS", touch:"TOUCH", up:"↑", down:"↓", left:"←", right:"→" };
const XB_LABEL = { cross:"A", circle:"B", square:"X", triangle:"Y", l1:"LB", r1:"RB", l2:"LT", r2:"RT", l3:"LS", r3:"RS", share:"Back", options:"Start", ps:"Guide", touch:"Back", up:"↑", down:"↓", left:"←", right:"→" };
const REMAP_ORDER = ["cross","circle","square","triangle","l1","r1","l2","r2","l3","r3","share","options","ps","touch","up","down","left","right"];

const S = { config: null, live: null, drivers: null, page: "home", stick: "Left", testId: null, installing: false, inst: {}, bt: [], btScanning: false, original: null };
const prof = () => S.config ? S.config.Profiles.find(p => p.Name === S.config.ActiveProfile) || S.config.Profiles[0] : null;

/* ------------------------------------------------------------------ navegação */
const TITLES = { home:"Início", wheel:"Volante", profile:"Configurar controle", test:"Testar controle", bt:"Bluetooth", drivers:"Drivers e instalação", settings:"Ajustes" };
function go(page) {
  S.page = page;
  $$("#nav button").forEach(b => b.classList.toggle("on", b.dataset.page === page));
  $$(".page").forEach(p => p.classList.toggle("on", p.id === "p-" + page));
  $("#pageTitle").textContent = TITLES[page];
  if (page === "drivers" || page === "bt") send({ cmd: "drivers" });
  if (page === "bt") send({ cmd: "btList" });
}
$$("#nav button").forEach(b => b.onclick = () => go(b.dataset.page));
$$("[data-go]").forEach(b => b.onclick = () => go(b.dataset.go));
document.addEventListener("click", e => {
  const o = e.target.closest("[data-open]");
  if (o) send({ cmd: "open", url: o.dataset.open });
});

/* ------------------------------------------------------------------ toast */
let toastT;
function toast(msg) {
  const t = $("#toast");
  t.textContent = msg; t.classList.add("on");
  clearTimeout(toastT); toastT = setTimeout(() => t.classList.remove("on"), 3200);
}

/* ------------------------------------------------------------------ tema */
function applyTheme() {
  const light = S.config && S.config.Theme === "light";
  document.documentElement.classList.toggle("light", light);
  $("#themeBtn use").setAttribute("href", light ? "#i-moon" : "#i-sun");
}
$("#themeBtn").onclick = () => {
  S.config.Theme = S.config.Theme === "light" ? "dark" : "light";
  applyTheme(); send({ cmd: "theme", theme: S.config.Theme });
};

/* ------------------------------------------------------------------ componentes de formulário */
function setRow(parent, title, hint, control, val) {
  const row = document.createElement("div");
  row.className = "set";
  row.innerHTML = `<div>${title}${hint ? `<small>${hint}</small>` : ""}</div>`;
  if (val) row.appendChild(val);
  row.appendChild(control);
  parent.appendChild(row);
  return row;
}
function slider(parent, title, hint, obj, key, min, max, step, unit, onChange) {
  const r = document.createElement("input");
  r.type = "range"; r.min = min; r.max = max; r.step = step; r.value = obj[key];
  const v = document.createElement("span"); v.className = "val";
  const paint = () => { v.textContent = r.value + unit; r.style.setProperty("--p", ((r.value - min) / (max - min) * 100) + "%"); };
  paint();
  r.oninput = () => { obj[key] = Number(r.value); paint(); onChange && onChange(); };
  return setRow(parent, title, hint, r, v);
}
function toggle(parent, title, hint, obj, key, onChange) {
  const b = document.createElement("button");
  b.className = "switch" + (obj[key] ? " on" : "");
  b.setAttribute("aria-label", title.replace(/<[^>]+>/g, ""));
  b.onclick = () => { obj[key] = !obj[key]; b.classList.toggle("on", !!obj[key]); onChange && onChange(); };
  return setRow(parent, title, hint, b);
}
function select(parent, title, hint, obj, key, options, onChange) {
  const s = document.createElement("select");
  s.className = "inp";
  s.innerHTML = options.map(([v, l]) => `<option value="${esc(v)}">${esc(l)}</option>`).join("");
  s.value = obj[key];
  s.onchange = () => { obj[key] = s.value; onChange && onChange(); };
  return setRow(parent, title, hint, s);
}
function seg(el, options, value, onPick) {
  el.innerHTML = options.map(([v, l]) => `<button data-v="${esc(v)}" class="${v === value ? "on" : ""}">${esc(l)}</button>`).join("");
  el.querySelectorAll("button").forEach(b => b.onclick = () => {
    el.querySelectorAll("button").forEach(x => x.classList.toggle("on", x === b));
    onPick(b.dataset.v);
  });
}
/* ------------------------------------------------------------------ consertar gatilho gasto/quebrado */
// Mede até onde o gatilho chega de verdade e faz esse ponto valer 100% no jogo.
function fixTriggerRow(parent, k, after) {
  const b = document.createElement("button");
  b.className = "btn"; b.textContent = "Consertar " + k;
  b.onclick = () => calibrateTrigger(k, b, after);
  return setRow(parent, "Gatilho com defeito?", `Não chega ao fim? Clique e aperte o ${k} até onde ele for`, b);
}
let calibrating = false;
function calibrateTrigger(k, btn, after) {
  if (calibrating) return;
  const pads = S.live ? S.live.pads : [];
  if (!pads.length) { toast("Conecte o controle primeiro."); return; }
  calibrating = true;
  const idx = k === "L2" ? 4 : 5, t0 = Date.now(), total = 4000;
  let peak = 0;
  const label = btn.textContent;
  btn.disabled = true;
  toast(`Aperte o ${k} até o máximo que ele for e segure…`);
  const tick = setInterval(() => {
    for (const x of (S.live ? S.live.pads : [])) peak = Math.max(peak, x.raw[idx] || 0);
    const left = Math.ceil((total - (Date.now() - t0)) / 1000);
    btn.textContent = `Apertando… ${left}s · ${Math.round(peak * 100)}%`;
    if (Date.now() - t0 < total) return;
    clearInterval(tick); calibrating = false; btn.disabled = false; btn.textContent = label;
    const p = prof();
    if (peak < 0.08) { toast(`Não senti o ${k}. Tente de novo apertando mais forte.`); return; }
    // um pouco abaixo do pico, para o 100% ser alcançável sem esmagar o gatilho
    p[k].Max = Math.max(10, Math.min(100, Math.round(peak * 100) - 3));
    if (p[k].Deadzone >= p[k].Max - 5) p[k].Deadzone = Math.max(0, p[k].Max - 10);
    saveProfile(true);
    toast(peak > 0.93 ? `${k} está chegando ao fim normalmente. Ajustado para ${p[k].Max}%.` : `Pronto! O ${k} chega só a ${Math.round(peak * 100)}%; agora isso já vale 100% no jogo.`);
    after && after();
  }, 50);
}

function clearKeep(el) { const l = el.querySelector(".label"); el.innerHTML = ""; if (l) el.appendChild(l); return el; }

/* ------------------------------------------------------------------ salvar perfil */
let saveT;
function saveProfile(echo) {
  clearTimeout(saveT);
  saveT = setTimeout(() => {
    const p = prof();
    send({ cmd: "saveProfile", profile: p, original: S.original || p.Name, echo: echo ? "1" : "0" });
    S.original = p.Name;
  }, echo ? 0 : 250);
}
function saveSettings(extra) { send(Object.assign({ cmd: "saveSettings", settings: S.config }, extra || {})); }

/* ------------------------------------------------------------------ perfil: render */
function renderProfiles() {
  const sel = $("#profileSel");
  sel.innerHTML = S.config.Profiles.map(p => `<option>${esc(p.Name)}</option>`).join("");
  sel.value = S.config.ActiveProfile;
}
$("#profileSel").onchange = e => send({ cmd: "selectProfile", name: e.target.value });

function renderProfileEditor() {
  const p = prof();
  if (!p) return;
  S.original = p.Name;
  const name = $("#profName");
  name.value = p.Name;
  name.onchange = () => { const v = name.value.trim(); if (!v) { name.value = p.Name; return; } p.Name = v; S.config.ActiveProfile = v; saveProfile(true); };
  seg($("#outSeg"), [["xbox360", "Xbox 360"], ["ds4", "DualShock 4"], ["none", "Nenhuma"]], p.Output, v => { p.Output = v; saveProfile(); });
  renderGames();
  renderSticks();
  const t = $("#trigSettings"); t.innerHTML = "";
  for (const k of ["L2", "R2"]) {
    const h = document.createElement("div"); h.className = "label"; h.style.marginTop = k === "R2" ? "14px" : "0"; h.textContent = "Gatilho " + k; t.appendChild(h);
    slider(t, "Zona morta", "Ignora toques leves", p[k], "Deadzone", 0, 40, 1, "%", saveProfile);
    slider(t, "Curso máximo", "Chega em 100% antes do fim (gatilho gasto: diminua)", p[k], "Max", 10, 100, 1, "%", saveProfile);
    toggle(t, "Gatilho instantâneo", "Qualquer toque vale 100% (tiro rápido)", p[k], "Instant", saveProfile);
    fixTriggerRow(t, k, renderProfileEditor);
  }
  renderRemap();
  seg($("#gyroSeg"), [["off", "Desligado"], ["wheel", "Volante"], ["mouse", "Mouse"], ["stick", "Analógico"]], p.GyroMode, v => { p.GyroMode = v; saveProfile(); renderGyro(); renderWheel(); });
  renderGyro();
  renderMisc();
  renderWheel();
  $("#profDel").classList.remove("armed");
}

function renderGames() {
  const p = prof();
  $("#gameTags").innerHTML = p.Games.map((g, i) => `<span class="tag">${esc(g)}<button data-i="${i}" aria-label="Remover">×</button></span>`).join("") ||
    `<span class="muted" style="font-size:13px">Nenhum jogo vinculado.</span>`;
  $$("#gameTags button").forEach(b => b.onclick = () => { p.Games.splice(+b.dataset.i, 1); saveProfile(); renderGames(); });
}
$("#gameAdd").onclick = () => {
  let v = $("#gameInp").value.trim();
  if (!v) return;
  if (!/\.exe$/i.test(v)) v += ".exe";
  const p = prof();
  if (!p.Games.includes(v)) p.Games.push(v);
  $("#gameInp").value = ""; saveProfile(); renderGames();
};
$("#gameInp").onkeydown = e => { if (e.key === "Enter") $("#gameAdd").click(); };
$("#profNew").onclick = () => send({ cmd: "newProfile", name: "Novo perfil" });
$("#profDup").onclick = () => send({ cmd: "newProfile", name: prof().Name + " (cópia)", copyOf: prof().Name });
$("#profDel").onclick = e => {
  const b = e.currentTarget;
  if (S.config.Profiles.length < 2) { toast("Mantenha pelo menos um perfil."); return; }
  if (!b.classList.contains("armed")) { b.classList.add("armed"); b.lastChild.textContent = "Confirmar"; setTimeout(() => { b.classList.remove("armed"); b.lastChild.textContent = "Excluir"; }, 3000); return; }
  send({ cmd: "deleteProfile", name: prof().Name });
};

function renderSticks() {
  const p = prof(), s = p[S.stick], el = $("#stickSettings");
  el.innerHTML = "";
  slider(el, "Zona morta", "Elimina o “drift” do analógico", s, "Deadzone", 0, 40, 1, "%", saveProfile);
  slider(el, "Alcance externo", "Chega em 100% antes da borda", s, "Outer", 60, 100, 1, "%", saveProfile);
  slider(el, "Anti-zona-morta", "Vence a zona morta do jogo", s, "AntiDeadzone", 0, 40, 1, "%", saveProfile);
  slider(el, "Sensibilidade", "", s, "Sensitivity", 50, 200, 5, "%", saveProfile);
  const cw = document.createElement("div"); cw.className = "seg";
  setRow(el, "Curva de resposta", "Suave e precisa ajudam a mirar", cw);
  seg(cw, [["linear", "Linear"], ["suave", "Suave"], ["precisa", "Precisa"], ["agressiva", "Rápida"]], s.Curve, v => { s.Curve = v; saveProfile(); });
  toggle(el, "Inverter horizontal", "", s, "InvertX", saveProfile);
  toggle(el, "Inverter vertical", "", s, "InvertY", saveProfile);
  toggle(el, "Trocar os analógicos", "Esquerdo ↔ direito", p, "SwapSticks", saveProfile);
}
$$("#stickSeg button").forEach(b => b.onclick = () => {
  S.stick = b.dataset.s;
  $$("#stickSeg button").forEach(x => x.classList.toggle("on", x === b));
  renderSticks();
});

function renderRemap() {
  const p = prof(), xb = p.Output === "xbox360";
  const opts = [["", "Padrão"], ["none", "Desativado"], ...REMAP_ORDER.map(k => [k, PS_LABEL[k] + (xb ? " (" + XB_LABEL[k] + ")" : "")])];
  $("#remap").innerHTML = REMAP_ORDER.map(k => `
    <div class="row"><b>${PS_LABEL[k]}</b>
      <select class="inp" data-k="${k}">${opts.map(([v, l]) => `<option value="${v}">${esc(l)}</option>`).join("")}</select>
      <span class="turbo ${p.Turbo.includes(k) ? "on" : ""}" data-t="${k}" title="Turbo">⚡turbo</span></div>`).join("");
  $$("#remap select").forEach(s => {
    s.value = p.Remap[s.dataset.k] || "";
    s.onchange = () => { if (s.value) p.Remap[s.dataset.k] = s.value; else delete p.Remap[s.dataset.k]; saveProfile(); };
  });
  $$("#remap .turbo").forEach(t => t.onclick = () => {
    const k = t.dataset.t, i = p.Turbo.indexOf(k);
    if (i >= 0) p.Turbo.splice(i, 1); else p.Turbo.push(k);
    t.classList.toggle("on", i < 0); saveProfile();
  });
  const ts = $("#turboSet"); ts.innerHTML = "";
  slider(ts, "Velocidade do turbo", "Toques por segundo", p, "TurboRate", 4, 30, 1, "/s", saveProfile);
}

function renderGyro() {
  const p = prof(), g = p.Gyro, el = $("#gyroSettings");
  el.innerHTML = "";
  if (p.GyroMode === "off") { el.innerHTML = `<p class="muted" style="margin-top:12px">Use o movimento do controle como <b>volante</b>, <b>mouse</b> (mirar em jogos de PC) ou somado ao <b>analógico direito</b> (mirar em qualquer jogo).</p>`; return; }
  if (p.GyroMode === "wheel") { el.innerHTML = `<p class="muted" style="margin-top:12px">Ajustes completos na aba <a href="#" id="toWheel">Volante</a>.</p>`; $("#toWheel").onclick = e => { e.preventDefault(); go("wheel"); }; return; }
  slider(el, "Sensibilidade", "", g, "Sensitivity", 10, 400, 5, "%", saveProfile);
  select(el, "Ativar", "Quando o giroscópio age", g, "Activate",
    [["always", "Sempre"], ["l2", "Segurando L2 (mirar)"], ["r2", "Segurando R2"], ["l1", "Segurando L1"], ["r1", "Segurando R1"], ["touch", "Tocando o touchpad"]], saveProfile);
  slider(el, "Zona morta", "Ignora tremidas da mão", g, "Deadzone", 0, 10, 1, "°/s", saveProfile);
  if (p.GyroMode === "stick") slider(el, "Anti-zona-morta", "Vence a zona morta do jogo", g, "AntiDeadzone", 0, 40, 1, "%", saveProfile);
  toggle(el, "Inverter horizontal", "", g, "InvertX", saveProfile);
  toggle(el, "Inverter vertical", "", g, "InvertY", saveProfile);
}

function renderMisc() {
  const p = prof(), el = $("#miscSettings");
  el.innerHTML = "";
  const c = document.createElement("input"); c.type = "color"; c.value = p.LightColor;
  c.oninput = () => { p.LightColor = c.value; saveProfile(); };
  setRow(el, "Cor da luz", "DualShock 4 e DualSense", c);
  slider(el, "Brilho da luz", "", p, "LightBrightness", 0, 100, 5, "%", saveProfile);
  toggle(el, "Cor pela bateria", "Verde cheio → vermelho vazio", p, "LightBattery", saveProfile);
  slider(el, "Força da vibração", "Vibração vinda do jogo", p, "Rumble", 0, 150, 5, "%", saveProfile);
  toggle(el, "Touchpad como mouse", "Deslize para mover; clique = esquerdo; 2 dedos = direito", p, "TouchMouse", saveProfile);
  slider(el, "Velocidade do touchpad", "", p, "TouchSensitivity", 25, 300, 5, "%", saveProfile);
}

/* ------------------------------------------------------------------ volante */
function renderWheel() {
  const p = prof(), w = p.Wheel;
  $("#wheelToggle").classList.toggle("on", p.GyroMode === "wheel");
  const a = clearKeep($("#wheelSettings"));
  slider(a, "Giro para esterço total", "Quanto girar o controle até o fim do volante", w, "Range", 20, 180, 5, "°", saveProfile);
  slider(a, "Zona morta central", "Folga no centro", w, "Deadzone", 0, 10, 1, "°", saveProfile);
  slider(a, "Anti-zona-morta", "Vence a zona morta do jogo", w, "AntiDeadzone", 0, 40, 1, "%", saveProfile);
  slider(a, "Precisão no centro", "100 = linear; mais = movimentos finos na reta", w, "Linearity", 50, 250, 5, "", saveProfile);
  slider(a, "Suavização", "Adaptativa: firme parado, sem atraso nas curvas", w, "Smoothing", 0, 100, 5, "%", saveProfile);
  toggle(a, "Inverter direção", "", w, "Invert", saveProfile);
  const b = clearKeep($("#wheelSettings2"));
  select(b, "Acelerador", "", w, "Gas", [["r2", "R2 (gatilho)"], ["ry", "Analógico direito ↑"], ["cross", "Botão ✕"]], saveProfile);
  select(b, "Freio", "", w, "Brake", [["l2", "L2 (gatilho)"], ["ry", "Analógico direito ↓"], ["square", "Botão □"]], saveProfile);
  if (w.Gas === "r2") fixTriggerRow(b, "R2", renderProfileEditor).querySelector("div").firstChild.textContent = "Acelerador não chega a 100%?";
  if (w.Brake === "l2") fixTriggerRow(b, "L2", renderProfileEditor).querySelector("div").firstChild.textContent = "Freio não chega a 100%?";
  select(b, "Direção sai no", "", w, "Axis", [["lx", "Analógico esquerdo"], ["rx", "Analógico direito"]], saveProfile);
  toggle(b, "Giroscópio + acelerômetro", "Fusão dos sensores (DS4/DualSense): mais suave e rápido", w, "UseGyro", saveProfile);
  toggle(b, "Vibrar no fim do curso", "Avisa quando o volante chegou ao máximo", w, "EdgeRumble", saveProfile);
  toggle(b, "Usar analógico junto", "O analógico continua funcionando ao lado do volante", w, "KeepLeftStick", saveProfile);
}
$("#wheelToggle").onclick = () => {
  const p = prof();
  p.GyroMode = p.GyroMode === "wheel" ? "off" : "wheel";
  saveProfile(); renderWheel(); renderGyro();
  seg($("#gyroSeg"), [["off", "Desligado"], ["wheel", "Volante"], ["mouse", "Mouse"], ["stick", "Analógico"]], p.GyroMode, v => { p.GyroMode = v; saveProfile(); renderGyro(); renderWheel(); });
  if (p.GyroMode === "wheel") { send({ cmd: "wheelCenter" }); toast("Volante ligado e centralizado."); }
};
$("#calCenter").onclick = () => {
  if (prof().GyroMode !== "wheel") $("#wheelToggle").click();
  send({ cmd: "wheelCenter" });
  $("#calCenter").classList.remove("next"); $("#calRight").classList.add("next");
  toast("Centralizado! Agora gire para a direita e clique em 2.");
};
$("#calRight").onclick = () => {
  send({ cmd: "wheelRight" });
  $("#calRight").classList.remove("next"); $("#calCenter").classList.add("next");
};

function updateWheelLive(pad) {
  const deg = pad ? pad.wheelDeg : 0, out = pad ? pad.wheelOut : 0;
  $("#wheelSvg").style.transform = `rotate(${Math.max(-450, Math.min(450, deg))}deg)`;
  $("#wheelDeg").textContent = Math.round(deg) + "°";
  const bar = $("#steerBar");
  bar.style.left = (out < 0 ? 50 + out * 50 : 50) + "%";
  bar.style.width = Math.abs(out) * 50 + "%";
  $("#steerPct").textContent = pct(out);
  const o = pad ? pad.out : [0, 0, 0, 0, 0, 0];
  $("#gasBar").style.height = pct(o[5]); $("#gasPct").textContent = pct(o[5]);
  $("#brakeBar").style.height = pct(o[4]); $("#brakePct").textContent = pct(o[4]);
  let hint;
  if (!pad) hint = "Conecte um controle para usar o volante.";
  else if (!pad.accel) hint = pad.model === "DualShock 3" ? "O DualShock 3 precisa do DsHidMini no modo SXS para enviar o movimento. Veja a aba Drivers." : "Este controle não enviou dados de movimento.";
  else if (prof().GyroMode !== "wheel") hint = "Ligue o modo volante acima. Depois clique em Centralizar.";
  else hint = (pad.gyro ? "Giroscópio + acelerômetro ativos. " : "Acelerômetro ativo. ") + "Saída: " + (pad.output === "ds4" ? "DualShock 4 virtual." : pad.output ? "Xbox 360 virtual." : "nenhuma.");
  $("#wheelHint").textContent = hint;
}

/* ------------------------------------------------------------------ início */
const PAD_ICON = `<svg fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><use href="#i-pad"/></svg>`;
let padsKey = "";
function renderHome() {
  const L = S.live, pads = L ? L.pads : [];
  $("#stPads").textContent = pads.length;
  const p = prof();
  $("#stOut").textContent = !p ? "—" : p.Output === "ds4" ? "DS4" : p.Output === "none" ? "off" : "Xbox";
  $("#stDsu").textContent = L ? L.dsuClients : 0;
  $("#stWheel").textContent = p && p.GyroMode === "wheel" ? "on" : p && p.GyroMode !== "off" ? p.GyroMode : "off";
  $("#heroTitle").textContent = pads.length ? (pads.length === 1 ? pads[0].model + " pronto para jogar" : pads.length + " controles prontos") : "Nenhum controle conectado";
  $("#heroSub").textContent = pads.length ? "Os jogos veem um controle " + (p.Output === "ds4" ? "DualShock 4" : "Xbox 360") + " virtual. Perfil: " + (L.profile || "") + (L.auto ? " (automático)" : "") + "."
    : "Conecte um DualShock 3 ou DualShock 4 por cabo, ou pareie pelo Bluetooth.";
  const badges = [];
  if (L) badges.push(L.vigem ? `<span class="badge dot b-ok">Controle virtual OK</span>` : `<span class="badge dot b-warn">Falta o ViGEmBus</span>`);
  if (L && L.dsuOn) badges.push(`<span class="badge b-blue">DSU ${L.dsuClients ? "em uso" : "ligado"}</span>`);
  if (S.drivers && S.drivers.restart) badges.push(`<span class="badge b-warn">Reinício pendente</span>`);
  $("#heroBadges").innerHTML = badges.join("");

  const key = pads.map(x => x.id + ":" + x.wireless + x.output + x.exclusive + x.outError).join("|");
  if (key !== padsKey) {
    padsKey = key;
    $("#pads").innerHTML = pads.length ? pads.map(x => `
      <div class="card pad-card" data-id="${x.id}">
        <div class="model"><i>${PAD_ICON}</i><div style="flex:1;min-width:0"><b>${esc(x.model)}</b><span class="muted" style="font-size:12px">${esc(x.name)}</span></div><span class="slot" title="Jogador">P${x.slot}</span></div>
        <div class="badges" style="margin-top:10px">
          <span class="badge ${x.wireless ? "b-blue" : "b-muted"}">${x.wireless ? "Bluetooth" : "Cabo USB"}</span>
          ${x.output ? `<span class="badge b-ok">${x.output === "ds4" ? "DS4 virtual" : "Xbox virtual"}</span>` : `<span class="badge b-warn" title="${esc(x.outError)}">Sem saída</span>`}
          ${x.gyro || x.accel ? `<span class="badge b-blue">Movimento</span>` : ""}
          ${x.exclusive === "on" ? `<span class="badge b-ok">Exclusivo</span>` : x.exclusive === "admin" ? `<span class="badge b-warn">Exclusivo: precisa permissão</span>` : ""}
        </div>
        ${x.outError ? `<p class="bad" style="font-size:13px;margin-top:8px">${esc(x.outError)}</p>` : ""}
        <div class="battery"><span class="label">Bateria</span><div class="bar"><div></div></div><b class="num bat"></b></div>
        <div class="mini"><div class="stickviz l"><div class="p"></div></div><div class="stickviz r"><div class="p"></div></div>
          <div class="trig"><div class="tbar">L2<div class="bar"><div class="l2"></div></div></div><div class="tbar">R2<div class="bar"><div class="r2"></div></div></div></div></div>
        <div class="chips"></div>
        <div class="btns">
          ${x.rumble ? `<button class="btn" data-act="rumble"><svg fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><use href="#i-vib"/></svg>Vibrar</button>` : ""}
          <button class="btn" data-act="test"><svg fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><use href="#i-test"/></svg>Testar</button>
          ${x.wireless ? `<button class="btn" data-act="off"><svg fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><use href="#i-power"/></svg>Desligar</button>` : ""}
          ${x.exclusive === "admin" ? `<button class="btn primary" data-act="hide">Ativar exclusivo</button>` : ""}
        </div>
      </div>`).join("")
      : `<div class="card empty" style="grid-column:1/-1"><svg fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><use href="#i-pad"/></svg>
          <h2>Conecte seu controle</h2><p class="muted">PS4: cabo micro-USB ou Bluetooth (SHARE + PS). PS3: cabo mini-USB (precisa do driver DsHidMini).</p>
          <div class="btns" style="justify-content:center"><button class="btn primary" data-go2="bt">Parear sem fio</button><button class="btn" data-go2="drivers">Ver drivers</button></div></div>`;
    $$("#pads [data-act]").forEach(b => b.onclick = () => {
      const id = +b.closest("[data-id]").dataset.id, a = b.dataset.act;
      if (a === "rumble") send({ cmd: "rumble", id });
      if (a === "off") send({ cmd: "disconnect", id });
      if (a === "test") { S.testId = id; go("test"); }
      if (a === "hide") send({ cmd: "hideNow" });
    });
    $$("[data-go2]").forEach(b => b.onclick = () => go(b.dataset.go2));
  }
  for (const x of pads) {
    const c = document.querySelector(`.pad-card[data-id="${x.id}"]`);
    if (!c) continue;
    const bat = x.battery;
    c.querySelector(".battery .bar div").style.width = (bat < 0 ? 100 : bat) + "%";
    c.querySelector(".battery .bar div").style.background = bat >= 0 && bat <= 20 ? "var(--bad)" : "var(--ok)";
    c.querySelector(".bat").textContent = bat < 0 ? (x.wireless ? "?" : "cabo") : bat + "%" + (x.charging ? " ⚡" : "");
    dot(c.querySelector(".stickviz.l .p"), x.out[0], x.out[1]);
    dot(c.querySelector(".stickviz.r .p"), x.out[2], x.out[3]);
    c.querySelector(".l2").style.width = pct(x.out[4]);
    c.querySelector(".r2").style.width = pct(x.out[5]);
    c.querySelector(".chips").innerHTML = BTN.filter(k => x.rawBtn & BIT[k]).map(k => `<span class="chip on">${PS_LABEL[k]}</span>`).join("") || `<span class="chip">aperte um botão</span>`;
  }
  // alertas
  const ban = [];
  if (L && !L.vigem) ban.push(banner("warn", "Falta o driver do controle virtual (ViGEmBus). Sem ele os jogos não veem o controle.", "Instalar agora", "drivers"));
  if (L && L.error) ban.push(banner("bad", esc(L.error)));
  if (S.drivers) {
    const ds3 = S.drivers.detected.filter(d => d.Model === "DualShock 3");
    const dsh = S.drivers.items.find(i => i.id === "dshidmini");
    if (ds3.length && dsh && !dsh.installed) ban.push(banner("warn", "Encontrei um DualShock 3 sem driver. Instale o DsHidMini para ele funcionar.", "Instalar", "drivers"));
  }
  $("#homeBanners").innerHTML = ban.join("");
  $$("#homeBanners [data-go3]").forEach(b => b.onclick = () => go(b.dataset.go3));
  $('#nav [data-page="drivers"]').classList.toggle("alert", !!(L && !L.vigem));
}
function banner(kind, html, action, page) {
  const icon = kind === "ok" ? "i-check" : "i-alert";
  return `<div class="banner ${kind}"><svg fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><use href="#${icon}"/></svg><div>${html}</div>${action ? `<button class="btn primary" data-go3="${page}">${action}</button>` : ""}</div>`;
}
function dot(el, x, y) { if (!el) return; el.style.left = (50 + x * 42) + "%"; el.style.top = (50 - y * 42) + "%"; }

/* ------------------------------------------------------------------ testar */
const PAD_SVG = `
  <path class="body" d="M150 60h220c48 0 84 30 98 80l34 110c8 28-12 40-34 34-26-7-46-40-66-66H118c-20 26-40 59-66 66-22 6-42-6-34-34l34-110c14-50 50-80 98-80z"/>
  <rect class="b" id="b-l2" x="96" y="14" width="74" height="26" rx="10"/><text x="133" y="27">L2</text>
  <rect class="b" id="b-r2" x="350" y="14" width="74" height="26" rx="10"/><text x="387" y="27">R2</text>
  <rect class="b" id="b-l1" x="96" y="44" width="74" height="18" rx="8"/><text x="133" y="53">L1</text>
  <rect class="b" id="b-r1" x="350" y="44" width="74" height="18" rx="8"/><text x="387" y="53">R1</text>
  <rect class="b" id="b-up" x="111" y="94" width="26" height="28" rx="6"/><text x="124" y="108">↑</text>
  <rect class="b" id="b-down" x="111" y="146" width="26" height="28" rx="6"/><text x="124" y="160">↓</text>
  <rect class="b" id="b-left" x="83" y="121" width="28" height="26" rx="6"/><text x="97" y="134">←</text>
  <rect class="b" id="b-right" x="137" y="121" width="28" height="26" rx="6"/><text x="151" y="134">→</text>
  <circle class="b" id="b-triangle" cx="396" cy="100" r="16"/><text x="396" y="100">△</text>
  <circle class="b" id="b-cross" cx="396" cy="168" r="16"/><text x="396" y="168">✕</text>
  <circle class="b" id="b-square" cx="362" cy="134" r="16"/><text x="362" y="134">□</text>
  <circle class="b" id="b-circle" cx="430" cy="134" r="16"/><text x="430" y="134">○</text>
  <rect class="b" id="b-touch" x="196" y="70" width="128" height="62" rx="10"/><text x="260" y="101">TOUCH</text>
  <rect class="b" id="b-share" x="168" y="74" width="22" height="34" rx="8"/><text x="179" y="91" style="font-size:9px">SH</text>
  <rect class="b" id="b-options" x="330" y="74" width="22" height="34" rx="8"/><text x="341" y="91" style="font-size:9px">OP</text>
  <circle class="b" id="b-ps" cx="260" cy="168" r="14"/><text x="260" y="168" style="font-size:10px">PS</text>
  <circle class="b" id="b-l3" cx="196" cy="196" r="30"/><text x="196" y="196">L3</text>
  <circle class="b" id="b-r3" cx="324" cy="196" r="30"/><text x="324" y="196">R3</text>`;
$("#padSvg").innerHTML = PAD_SVG;
const hist = [];
function renderTest() {
  const pads = S.live ? S.live.pads : [];
  $("#testEmpty").style.display = pads.length ? "none" : "";
  $("#testBody").style.display = pads.length ? "flex" : "none";
  if (!pads.length) return;
  const pick = $("#testPick"), opts = pads.map(x => `<option value="${x.id}">P${x.slot} · ${esc(x.model)}</option>`).join("");
  if (pick.dataset.k !== opts) { pick.innerHTML = opts; pick.dataset.k = opts; }
  let x = pads.find(q => q.id === S.testId) || pads[0];
  S.testId = x.id; pick.value = x.id;
  $("#testName").textContent = x.model + (x.wireless ? " · Bluetooth" : " · cabo");
  for (const k of BTN) {
    const el = document.getElementById("b-" + k);
    if (!el) continue;
    let on = (x.rawBtn & BIT[k]) !== 0;
    if (k === "l2") on = x.raw[4] > 0.05; if (k === "r2") on = x.raw[5] > 0.05;
    el.classList.toggle("on", on);
  }
  const L = $("#tL").children, R = $("#tR").children;
  dot(L[0], x.raw[0], x.raw[1]); dot(L[1], x.out[0], x.out[1]);
  dot(R[0], x.raw[2], x.raw[3]); dot(R[1], x.out[2], x.out[3]);
  $("#tLv").textContent = `${x.raw[0].toFixed(2)} / ${x.raw[1].toFixed(2)} → ${x.out[0].toFixed(2)} / ${x.out[1].toFixed(2)}`;
  $("#tRv").textContent = `${x.raw[2].toFixed(2)} / ${x.raw[3].toFixed(2)} → ${x.out[2].toFixed(2)} / ${x.out[3].toFixed(2)}`;
  $("#tL2").style.width = pct(x.raw[4]); $("#tL2v").textContent = pct(x.raw[4]);
  $("#tR2").style.width = pct(x.raw[5]); $("#tR2v").textContent = pct(x.raw[5]);
  ["gx", "gy", "gz"].forEach((id, i) => $("#" + id).textContent = x.gyro ? x.g[i].toFixed(0) : "—");
  ["ax", "ay", "az"].forEach((id, i) => $("#" + id).textContent = x.accel ? x.a[i].toFixed(1) : "—");
  hist.push(x.g.slice()); if (hist.length > 150) hist.shift();
  drawGraph();
  const tp = $("#touchpad");
  tp.innerHTML = x.touch ? [x.t1, x.t2].filter(Boolean).map(t => `<i style="left:${t[0] * 100}%;top:${t[1] * 100}%"></i>`).join("") : `<div class="muted" style="padding:12px;font-size:13px">Este controle não tem touchpad.</div>`;
}
$("#testPick").onchange = e => S.testId = +e.target.value;
$("#testRumble").onclick = () => send({ cmd: "rumble", id: S.testId });
function drawGraph() {
  const c = $("#graph"), g = c.getContext("2d"), w = c.width, h = c.height;
  g.clearRect(0, 0, w, h);
  const css = getComputedStyle(document.documentElement);
  g.strokeStyle = css.getPropertyValue("--line"); g.lineWidth = 1;
  g.beginPath(); g.moveTo(0, h / 2); g.lineTo(w, h / 2); g.stroke();
  const colors = [css.getPropertyValue("--red"), css.getPropertyValue("--blue"), css.getPropertyValue("--ok")];
  for (let a = 0; a < 3; a++) {
    g.strokeStyle = colors[a]; g.lineWidth = 2; g.beginPath();
    hist.forEach((v, i) => { const X = i / 149 * w, Y = h / 2 - Math.max(-1, Math.min(1, v[a] / 360)) * (h / 2 - 4); i ? g.lineTo(X, Y) : g.moveTo(X, Y); });
    g.stroke();
  }
}

/* ------------------------------------------------------------------ prévia do analógico (perfil) */
function updateStickPreview() {
  const pads = S.live ? S.live.pads : [];
  const x = pads[0], c = $("#stickPrev").children;
  if (!x) { dot(c[0], 0, 0); dot(c[1], 0, 0); return; }
  const left = S.stick === "Left";
  dot(c[0], x.raw[left ? 0 : 2], x.raw[left ? 1 : 3]);
  dot(c[1], x.out[left ? 0 : 2], x.out[left ? 1 : 3]);
}

/* ------------------------------------------------------------------ drivers */
function essentials() {
  const d = S.drivers; if (!d) return [];
  const want = ["vigem", "hidhide"];
  const hasDs3 = d.detected.some(x => x.Model === "DualShock 3");
  if (hasDs3 || S.wantPs3) want.push("dotnet10", "dshidmini");
  if ((hasDs3 || S.wantPs3) && d.radio.present && S.wantPs3Bt !== false) want.push("bthps3");
  return want.filter(id => { const i = d.items.find(c => c.id === id); return i && !i.installed; });
}
function renderDrivers() {
  const d = S.drivers; if (!d) return;
  const sel = S.sel || (S.sel = new Set());
  $("#comps").innerHTML = d.items.map(c => {
    const st = S.inst[c.id];
    return `<div class="comp">
      <span class="check ${c.installed ? "disabled" : sel.has(c.id) ? "on" : ""}" data-id="${c.id}" role="checkbox" aria-label="${esc(c.name)}"></span>
      <div><b>${esc(c.name)}</b> <span class="num muted" style="font-size:12px">v${esc(c.version)}</span><small>${esc(c.desc)}</small>
        ${st ? `<small class="${st.state === "error" ? "bad" : ""}">${esc(st.msg)}</small>${st.state === "percent" || st.state === "progress" ? `<div class="progress"><div style="width:${st.p || 0}%"></div></div>` : ""}` : ""}</div>
      ${c.installed ? `<span class="badge dot b-ok">Instalado</span>` : st && st.state !== "error" && st.state !== "done" ? `<span class="spin"></span>` : `<span class="badge b-muted">Não instalado</span>`}
    </div>`;
  }).join("");
  $$("#comps .check").forEach(ch => ch.onclick = () => {
    if (ch.classList.contains("disabled")) return;
    const id = ch.dataset.id; sel.has(id) ? sel.delete(id) : sel.add(id);
    if (id === "dshidmini" && sel.has(id)) sel.add("dotnet10");
    renderDrivers();
  });
  $("#detected").innerHTML = d.detected.length ? d.detected.map(x => {
    const ok = !x.Problem && x.Service;
    const need = x.Model === "DualShock 3" && !/dshidmini/i.test(x.Service || "");
    return `<div class="row"><i style="color:var(--blue)">${PAD_ICON.replace("<svg", '<svg width="26" height="26"')}</i><div><b>${esc(x.Model)}</b><small>${esc(x.Connection)} · driver: ${esc(x.Service || "nenhum")}</small></div>
      ${need ? `<span class="badge b-warn">Precisa do DsHidMini</span>` : ok ? `<span class="badge dot b-ok">OK</span>` : `<span class="badge b-warn">Com problema</span>`}</div>`;
  }).join("") : `<div class="muted" style="font-size:14px">Nenhum controle PlayStation encontrado agora. Conecte por cabo para o BUGjoy identificar o modelo.</div>`;
  const miss = essentials();
  const ai = $("#autoInstall");
  ai.disabled = S.installing || !miss.length;
  ai.textContent = S.installing ? "Instalando…" : miss.length ? `Instalar o que falta (${miss.length})` : "Tudo instalado ✓";
  $("#instSel").disabled = S.installing || !sel.size;
  const ban = [];
  if (d.restart) ban.push(banner("warn", "Um driver pediu para <b>reiniciar o PC</b>. Reinicie antes de conectar o controle.", "Reiniciar", "restart"));
  if (d.dshmMode && d.dshmMode !== "SXS") ban.push(banner("warn", `O DsHidMini está no modo <b>${esc(d.dshmMode)}</b>. O BUGjoy usa o modo SXS para ler o movimento do DualShock 3.`, "Corrigir", "dshm"));
  if (!miss.length && !d.restart) ban.push(banner("ok", "Drivers essenciais instalados. É só conectar o controle e jogar!"));
  $("#drvBanners").innerHTML = ban.join("");
  $$("#drvBanners [data-go3]").forEach(b => b.onclick = () => send({ cmd: b.dataset.go3 === "dshm" ? "dshmSxs" : "restart" }));
  renderBt();
}
function install(ids) {
  if (!ids.length || S.installing) return;
  S.installing = true; S.inst = {};
  ids.forEach(id => S.inst[id] = { state: "progress", msg: "Na fila…" });
  const log = $("#instLog"); log.style.display = "block"; log.innerHTML = "";
  send({ cmd: "install", ids: ids.join(",") });
  renderDrivers();
}
$("#autoInstall").onclick = () => install(essentials());
$("#instSel").onclick = () => install([...S.sel]);
$("#drvRefresh").onclick = () => send({ cmd: "drivers" });
$("#hideNow").onclick = () => send({ cmd: "hideNow" });
$("#unhide").onclick = () => send({ cmd: "unhideAll" });
function onInstall(m) {
  const log = $("#instLog");
  if (m.msg && m.state !== "percent") { const l = document.createElement("div"); l.className = m.state === "error" ? "bad" : m.state === "done" ? "ok" : ""; l.textContent = m.msg; log.appendChild(l); log.scrollTop = 1e9; }
  if (m.id) {
    const cur = S.inst[m.id] || {};
    if (m.state === "percent") S.inst[m.id] = Object.assign(cur, { state: "percent", p: +m.msg });
    else S.inst[m.id] = Object.assign(cur, { state: m.state, msg: m.msg });
  }
  if (m.state === "finished" || m.state === "restart") {
    S.installing = false;
    toast(m.state === "restart" ? "Instalado! Reinicie o PC para concluir." : "Instalação concluída.");
    send({ cmd: "drivers" });
  }
  renderDrivers();
}

/* ------------------------------------------------------------------ bluetooth */
/* Bluetooth dedicado: o adaptador passa a ser só dos controles (como o ScpToolkit). */
function renderDedicated(g, radio) {
  const el = $("#btDedicated");
  if (!el) return;
  g = g || { owned: false, canTake: false, running: false, address: "", count: 0, error: "" };
  const head = `<div class="card-head"><svg width="26" height="26" fill="none" stroke="var(--blue)" stroke-width="2" stroke-linecap="round"><use href="#i-bt"/></svg>
    <div style="flex:1"><h2>Bluetooth dedicado ao controle</h2><span class="muted" style="font-size:13px">O BUGjoy assume o adaptador e conversa direto com o DualShock 3, igual ao ScpToolkit. Funciona até com adaptador genérico.</span></div>
    ${g.owned ? (g.running ? `<span class="badge dot b-ok">Ativo</span>` : `<span class="badge b-warn">Parado</span>`) : `<span class="badge">Desligado</span>`}</div>`;
  let body;
  if (g.owned) {
    body = `<div class="list">
        <div class="row"><div><b style="font-size:14px">${g.running ? "Pronto para controles" : "Iniciando…"}</b><small class="num">${g.address ? "Endereço do adaptador: " + esc(g.address) : ""}${g.error ? " · " + esc(g.error) : ""}</small></div></div>
        <div class="row"><div><b style="font-size:14px">${g.count} controle(s) conectado(s) por aqui</b><small>DualShock 3 já pareado: é só apertar <kbd>PS</kbd>. Controle novo: ligue no cabo uma vez (o endereço deste adaptador é gravado nele).</small></div></div>
      </div>
      <div class="btns"><button class="btn danger" id="btRestore">Devolver o Bluetooth ao Windows</button></div>`;
  } else if (g.canTake) {
    const warn = radio && (radio.clone || radio.ds3Denied);
    body = `<ol class="howto">
        <li>Clique em <b>Usar este adaptador só para controles</b> e aceite a permissão do Windows.</li>
        <li>Aperte <kbd>PS</kbd> no DualShock 3 (sem cabo). Ele conecta em poucos segundos.</li>
      </ol>
      <div class="muted" style="font-size:13px;margin:8px 0">Enquanto estiver ativo, fones, mouse e outros aparelhos Bluetooth não funcionam neste adaptador. Dá para voltar quando quiser com um clique.${warn ? " <b>Recomendado para o seu adaptador.</b>" : ""}</div>
      <div class="btns"><button class="btn primary" id="btTake">Usar este adaptador só para controles</button></div>`;
  } else {
    body = `<div class="muted" style="font-size:13px">Conecte um adaptador Bluetooth USB para usar este modo.</div>`;
  }
  el.innerHTML = head + body;
  const t = $("#btTake"); if (t) t.onclick = () => { if (confirm("O Bluetooth do Windows vai parar de funcionar neste adaptador (só os controles vão usar). Continuar?")) { send({ cmd: "btTakeover" }); t.disabled = true; t.textContent = "Trocando o driver…"; } };
  const rs = $("#btRestore"); if (rs) rs.onclick = () => { send({ cmd: "btRestore" }); rs.disabled = true; rs.textContent = "Devolvendo…"; };
}
setInterval(() => { if (S.page === "bt" && window.chrome && window.chrome.webview) send({ cmd: "drivers" }); }, 4000);

function renderBt() {
  const d = S.drivers;
  const r = d ? d.radio : null;
  $("#btRadio").innerHTML = `<div class="card-head"><svg width="30" height="30" fill="none" stroke="${r && r.present ? "var(--blue)" : "var(--muted)"}" stroke-width="2" stroke-linecap="round"><use href="#i-bt"/></svg>
    <div style="flex:1"><h2>${r && r.present ? esc(r.name || "Bluetooth") : "Bluetooth desligado ou ausente"}</h2>
    <span class="muted num" style="font-size:13px">${r && r.address ? "Endereço do PC: " + esc(r.address) : "Ligue o Bluetooth do PC para usar controles sem fio."}</span></div>
    ${r && r.present ? `<span class="badge dot b-ok">Pronto</span>` : `<button class="btn primary" id="btOn">Ligar Bluetooth</button>`}</div>` +
    (r && (r.clone || r.ds3Denied) ? `<div class="banner" style="margin-top:12px"><svg fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><use href="#i-alert"/></svg>
      <div style="font-size:13px"><b>${r.ds3Denied ? "O DualShock 3 tentou conectar sem fio, mas chegou sem nome e foi recusado." : "Adaptador Bluetooth genérico (CSR falsificado) detectado."}</b><br>
      ${r.clone ? "Esse adaptador (endereço 00:1A:7D:DA:71:…) é uma cópia barata que não informa o nome do controle, e sem o nome o driver BthPS3 não aceita o DS3. " : "Normalmente é o adaptador Bluetooth que falha na consulta do nome. "}
      Pelo cabo funciona normal. Para jogar sem fio, use outro adaptador (Bluetooth do notebook, ou adaptador com chip Intel, Realtek ou Broadcom).</div></div>` : "");
  const on = $("#btOn"); if (on) on.onclick = () => { send({ cmd: "btRadio" }); toast("Ligando o Bluetooth…"); };
  renderDedicated(d ? d.dongle : null, r);
  const items = d ? d.items : [];
  const has = id => (items.find(i => i.id === id) || {}).installed;
  const chk = (ok, t, sub) => `<div class="row"><svg width="22" height="22" fill="none" stroke="${ok ? "var(--ok)" : "var(--warn)"}" stroke-width="2" stroke-linecap="round"><use href="#${ok ? "i-check" : "i-alert"}"/></svg><div><b style="font-size:14px">${t}</b><small>${sub}</small></div></div>`;
  $("#ds3Checks").innerHTML =
    chk(has("dshidmini"), "Driver DsHidMini", has("dshidmini") ? "Instalado" : "Instale na aba Drivers") +
    chk(has("bthps3"), "Driver Bluetooth BthPS3", has("bthps3") ? "Instalado: o Bluetooth do Windows aceita o DS3" : "Instale na aba Drivers") +
    chk(d && d.dshmMode === "SXS", "Modo SXS (movimento)", d && d.dshmMode === "SXS" ? "Configurado pelo BUGjoy" : "Clique em “Reaplicar configuração do DS3”");
  const list = $("#btList");
  if (S.btScanning) list.innerHTML = `<div class="row"><span class="spin"></span><div>Procurando… deixe o controle piscando.</div></div>`;
  else list.innerHTML = S.bt.length ? S.bt.map(x => `<div class="row"><i style="color:var(--blue)">${PAD_ICON.replace("<svg", '<svg width="24" height="24"')}</i>
      <div><b>${esc(x.Name)}</b><small class="num">${esc(x.Address)} · ${x.Connected ? "conectado" : x.Paired ? "pareado" : "encontrado"}</small></div>
      ${x.Paired ? `<button class="btn danger" data-rm="${esc(x.Address)}">Esquecer</button>` : `<button class="btn primary" data-pair="${esc(x.Address)}">Parear</button>`}</div>`).join("")
    : `<div class="muted" style="font-size:13px">Nenhum controle pareado ainda.</div>`;
  $$("[data-pair]").forEach(b => b.onclick = () => { send({ cmd: "btPair", address: b.dataset.pair }); b.disabled = true; b.textContent = "Pareando…"; });
  $$("[data-rm]").forEach(b => b.onclick = () => send({ cmd: "btRemove", address: b.dataset.rm }));
}
$("#btScan").onclick = () => send({ cmd: "btScan" });
$("#ds3Fix").onclick = () => send({ cmd: "dshmSxs" });

/* ------------------------------------------------------------------ ajustes */
function renderSettings(autostart) {
  const c = S.config;
  const a = clearKeep($("#appSettings"));
  const st = { v: !!autostart };
  toggle(a, "Iniciar com o Windows", "Os controles funcionam assim que o PC liga", st, "v", () => saveSettings({ autostart: st.v }));
  toggle(a, "Iniciar minimizado", "Abre direto na bandeja", c, "StartMinimized", () => saveSettings());
  toggle(a, "Fechar para a bandeja", "O X esconde a janela; os controles seguem funcionando", c, "CloseToTray", () => saveSettings());
  toggle(a, "Avisos de bateria", "Aviso quando um controle sem fio passar de 20%", c, "BatteryWarnings", () => saveSettings());
  toggle(a, "Modo Sol (tema claro)", "", { v: c.Theme === "light" }, "v", () => $("#themeBtn").click());
  const b = clearKeep($("#appSettings2"));
  toggle(b, "Modo exclusivo", "Esconde o controle original dos jogos (HidHide)", c, "Exclusive", () => saveSettings());
  toggle(b, "Trocar perfil por jogo", "Usa a lista de jogos de cada perfil", c, "AutoProfiles", () => saveSettings());
  toggle(b, "Desligar com PS + OPTIONS", "Segure 3 s para desligar um controle sem fio", c, "DisconnectCombo", () => saveSettings());
  toggle(b, "Servidor de movimento (DSU)", "Giroscópio para Cemu, Ryujinx, Dolphin, Citra, Yuzu, PCSX2…", c, "DsuEnabled", () => saveSettings());
  const port = document.createElement("input"); port.className = "inp num"; port.value = c.DsuPort; port.type = "number";
  port.onchange = () => { c.DsuPort = Math.max(1024, Math.min(65535, +port.value || 26760)); port.value = c.DsuPort; saveSettings(); };
  setRow(b, "Porta DSU", "Nos emuladores: servidor 127.0.0.1, esta porta", port);
}

/* ------------------------------------------------------------------ boas-vindas (1ª execução) */
function maybeWelcome() {
  if (!S.config || S.config.FirstRunDone || !S.drivers || S.welcomeShown) return;
  S.welcomeShown = true;
  const pick = new Set(["ps4"]);
  if (S.drivers.detected.some(x => x.Model === "DualShock 3")) pick.add("ps3");
  const wbt = $("#wBt");
  wbt.classList.toggle("on", !!S.drivers.radio.present);
  const draw = () => {
    $$("#wPick .pbtn").forEach(b => { b.classList.toggle("blue", pick.has(b.dataset.k)); b.classList.toggle("next", pick.has(b.dataset.k)); });
    S.wantPs3 = pick.has("ps3"); S.wantPs3Bt = wbt.classList.contains("on");
    wbt.parentElement.style.display = S.wantPs3 ? "" : "none";
    const ids = essentials();
    $("#wList").innerHTML = ids.length ? ids.map(id => { const c = S.drivers.items.find(i => i.id === id); return `<div class="row"><svg width="20" height="20" fill="none" stroke="var(--blue)" stroke-width="2" stroke-linecap="round"><use href="#i-download"/></svg><div><b style="font-size:14px">${esc(c.name)}</b><small>${esc(c.desc)}</small></div></div>`; }).join("")
      : `<div class="row"><svg width="20" height="20" fill="none" stroke="var(--ok)" stroke-width="2" stroke-linecap="round"><use href="#i-check"/></svg><div>Tudo já está instalado!</div></div>`;
    $("#wGo").textContent = ids.length ? "Instalar e começar" : "Começar";
  };
  $$("#wPick .pbtn").forEach(b => b.onclick = () => { pick.has(b.dataset.k) ? pick.delete(b.dataset.k) : pick.add(b.dataset.k); if (!pick.size) pick.add("ps4"); draw(); });
  wbt.onclick = () => { wbt.classList.toggle("on"); draw(); };
  const finish = () => { S.config.FirstRunDone = true; saveSettings(); $("#welcome").classList.remove("on"); };
  $("#wGo").onclick = () => { const ids = essentials(); finish(); if (ids.length) { go("drivers"); install(ids); } };
  $("#wSkip").onclick = finish;
  draw();
  $("#welcome").classList.add("on");
}

/* ------------------------------------------------------------------ canais (Robin Bug) */
const U = "eusourobinbug";
const SOC_MAIN = [["YouTube","YT","#ff0033","https://www.youtube.com/@"+U],["Instagram","IG","#d62976","https://www.instagram.com/"+U],["TikTok","TT","#111111","https://www.tiktok.com/@"+U],["Facebook","FB","#1877f2","https://www.facebook.com/profile.php?id=61597163637330"],["Kwai","KW","#ff7a00","https://www.kwai.com/@"+U],["X","X","#000000","https://x.com/"+U]];
const SOC_FORUM = [["Reddit","RD","#ff4500","https://www.reddit.com/user/"+U],["GitHub","GH","#24292f","https://github.com/"+U],["TabNews","TN","#0e7a4a","https://www.tabnews.com.br/"+U]];
const soc = l => l.map(([n, a, c, u]) => `<a class="soc" href="${u}" target="_blank" rel="noopener" aria-label="${n} @${U}"><i style="background:${c}">${a}</i><span>${n}</span></a>`).join("");
$("#socMain").innerHTML = soc(SOC_MAIN);
$("#socForum").innerHTML = soc(SOC_FORUM);
document.addEventListener("click", e => {
  const a = e.target.closest("a.soc");
  if (a && host) { e.preventDefault(); send({ cmd: "open", url: a.href }); }
});

/* ------------------------------------------------------------------ mensagens do app */
function onMessage(m) {
  switch (m.type) {
    case "config": {
      S.config = m.config;
      $("#ver").textContent = m.version; $("#ver2").textContent = "v" + m.version;
      applyTheme(); renderProfiles(); renderProfileEditor(); renderSettings(m.autostart);
      maybeWelcome();
      break;
    }
    case "live": {
      S.live = m;
      $("#autoBadge").style.display = m.auto ? "" : "none";
      if (S.config && m.profile && $("#profileSel").value !== m.profile && m.auto) $("#profileSel").value = m.profile;
      if (S.page === "home") renderHome();
      if (S.page === "wheel") updateWheelLive(m.pads[0]);
      if (S.page === "test") renderTest();
      if (S.page === "profile") updateStickPreview();
      break;
    }
    case "drivers": S.drivers = m; if (m.installing) S.installing = true; renderDrivers(); renderHome(); maybeWelcome(); break;
    case "install": onInstall(m); break;
    case "bt": S.btScanning = m.scanning; if (m.devices) S.bt = m.devices; renderBt(); break;
    case "toast": toast(m.msg); break;
  }
}
if (host) host.addEventListener("message", e => onMessage(e.data));

/* ------------------------------------------------------------------ modo demonstração (abrir no navegador) */
const demo = {
  t: 0,
  handle(msg) {
    if (msg.cmd === "ready") {
      const mk = (n, extra) => Object.assign({ Name: n, Games: [], Output: "xbox360", Left: { Deadzone: 6, Outer: 98, AntiDeadzone: 0, Curve: "linear", Sensitivity: 100 }, Right: { Deadzone: 6, Outer: 98, AntiDeadzone: 0, Curve: "linear", Sensitivity: 100 }, L2: { Deadzone: 2, Max: 100 }, R2: { Deadzone: 2, Max: 100 }, Remap: {}, Turbo: [], TurboRate: 12, Rumble: 100, LightColor: "#3aa8ff", LightBrightness: 80, GyroMode: "off", Wheel: { Range: 90, Deadzone: 2, AntiDeadzone: 10, Linearity: 100, Smoothing: 45, Axis: "lx", Gas: "r2", Brake: "l2", EdgeRumble: true, UseGyro: true }, Gyro: { Sensitivity: 100, Activate: "always", Deadzone: 2, AntiDeadzone: 18 }, TouchSensitivity: 100 }, extra);
      setTimeout(() => onMessage({ type: "config", version: "1.0.1", autostart: false, config: { Theme: "dark", CloseToTray: true, Exclusive: true, DsuEnabled: true, DsuPort: 26760, AutoProfiles: true, BatteryWarnings: true, DisconnectCombo: true, FirstRunDone: true, ActiveProfile: "Corrida (volante)", Profiles: [mk("Padrão"), mk("Corrida (volante)", { GyroMode: "wheel", Games: ["ForzaHorizon5.exe"] }), mk("Emuladores (DS4)", { Output: "ds4" })] } }), 10);
      setTimeout(() => onMessage({ type: "drivers", items: [
        { id: "vigem", name: "ViGEmBus", version: "1.22.0", desc: "Cria o controle virtual (Xbox 360 / DualShock 4) que todos os jogos reconhecem.", installed: true },
        { id: "hidhide", name: "HidHide", version: "1.5.230", desc: "Esconde o controle original dos jogos para não haver comandos duplicados.", installed: true },
        { id: "dotnet10", name: ".NET Desktop Runtime 10", version: "10.0.15", desc: "Necessário para o painel oficial do DsHidMini.", installed: false },
        { id: "dshidmini", name: "DsHidMini", version: "3.28.0", desc: "Driver do DualShock 3 (PS3) por cabo e por Bluetooth, com sensores de movimento.", installed: false },
        { id: "bthps3", name: "BthPS3", version: "3.2.1", desc: "Ensina o Bluetooth do Windows a aceitar o DualShock 3 (PS3) sem fio.", installed: false }],
        detected: [{ Model: "DualShock 4", Connection: "Bluetooth", Service: "HidBth" }, { Model: "DualShock 3", Connection: "Cabo USB", Service: "" }],
        radio: { present: true, name: "Bluetooth do PC", address: "00:1A:7D:DA:71:13", clone: true, ds3Denied: true }, dongle: { owned: false, canTake: true }, dshmMode: "", restart: false }), 20);
      setInterval(() => {
        demo.t += 0.033;
        const t = demo.t, deg = Math.sin(t * 0.8) * 70, out = Math.max(-1, Math.min(1, deg / 90));
        onMessage({ type: "live", vigem: true, profile: "Corrida (volante)", auto: false, dsuClients: 1, dsuOn: true, error: "", pads: [{
          id: 1, name: "PS4 Controller", model: "DualShock 4", slot: 1, wireless: true, battery: 70, charging: false, gyro: true, accel: true, touch: true, led: true, rumble: true,
          output: "xbox360", outError: "", exclusive: "on", raw: [Math.sin(t), Math.cos(t) * .5, 0.1, 0, (Math.sin(t * 2) + 1) / 2 * .4, (Math.cos(t) + 1) / 2],
          rawBtn: (Math.floor(t) % 3 === 0 ? BIT.cross : 0) | BIT.r1 * (Math.floor(t * 2) % 2), out: [out, 0, 0.1, 0, (Math.sin(t * 2) + 1) / 2 * .4, (Math.cos(t) + 1) / 2], outBtn: 0,
          g: [Math.sin(t * 3) * 40, Math.cos(t * 2) * 90, Math.sin(t) * 120], a: [Math.sin(t) * 3, 9.6, 1.2], wheelDeg: deg, wheelOut: out, wheelOn: true, t1: [0.3 + Math.sin(t) * .2, 0.5], t2: null }] });
      }, 50);
    }
    if (msg.cmd === "btScan") { onMessage({ type: "bt", scanning: true }); setTimeout(() => onMessage({ type: "bt", scanning: false, devices: [{ Name: "Wireless Controller", Address: "A4:53:85:11:22:33", Paired: false, Connected: false }] }), 1500); }
    if (msg.cmd === "theme") { /* ok */ }
  },
};

send({ cmd: "ready" });
