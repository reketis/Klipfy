// =====================================================================================
// hub.js — o app do Klipfy Hub (roda no navegador do celular, da TV ou de outro PC)
// =====================================================================================
// Conversa com o Klipfy do PC pela API (/api/...). A organização é a MESMA da Biblioteca:
// coleções (pastas) -> subpastas ("temporadas") -> vídeos ("episódios").
// Rotas (o que vem depois do # no endereço):
//   #/            início
//   #/c/<pasta>   uma pasta
//   #/s/<busca>   resultados da busca
//   #/p/<id>      player
// =====================================================================================
"use strict";

const $ = (s) => document.querySelector(s);
const view = $("#view");
const S = { lib: null, items: {}, nodes: {}, owner: {}, order: [], orderIndex: {}, loadedAt: 0 };

const IC = {
  play: '<svg viewBox="0 0 24 24"><path d="M8 5.5v13l10.5-6.5z"/></svg>',
  pause: '<svg viewBox="0 0 24 24"><path d="M7 5h4v14H7zm6 0h4v14h-4z"/></svg>',
  video: '<svg class="ph" viewBox="0 0 24 24"><path d="M4 5h11a2 2 0 0 1 2 2v2.5l4-2.5v10l-4-2.5V17a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2z"/></svg>',
  audio: '<svg class="ph" viewBox="0 0 24 24"><path d="M12 3v10.55A4 4 0 1 0 14 17V7h4V3h-6z"/></svg>',
  folder: '<svg class="ph" viewBox="0 0 24 24"><path d="M10 4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h6z"/></svg>',
  folderSm: '<svg viewBox="0 0 24 24"><path d="M10 4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h6z"/></svg>',
  replay: '<svg viewBox="0 0 24 24"><path d="M12 5V2L7 6l5 4V7a6 6 0 1 1-6 6H4a8 8 0 1 0 8-8z"/></svg>',
};

// ================================================================== ajudantes
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const norm = (s) => String(s ?? "").normalize("NFD").replace(/[̀-ͯ]/g, "").toLowerCase();
const thumbUrl = (id) => "/api/thumb/" + encodeURIComponent(id);

function fmt(sec) {
  sec = Math.max(0, Math.floor(sec || 0));
  const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  return h > 0 ? `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}` : `${m}:${String(s).padStart(2, "0")}`;
}
function fmtSize(b) {
  if (!b) return "";
  const u = ["B", "KB", "MB", "GB", "TB"]; let i = 0;
  while (b >= 1024 && i < u.length - 1) { b /= 1024; i++; }
  return (i >= 3 ? b.toFixed(1) : Math.round(b)) + " " + u[i];
}
function toast(msg) {
  const t = $("#toast"); t.textContent = msg; t.classList.remove("hidden");
  clearTimeout(toast.t); toast.t = setTimeout(() => t.classList.add("hidden"), 3200);
}
function platformLabel(it) { return it.platform === "Local" ? (it.kind === "audio" ? "Música" : "Vídeo") : it.platform; }

async function api(path, opts) {
  const r = await fetch(path, Object.assign({ credentials: "same-origin" }, opts));
  if (r.status === 401) { showLogin(); throw new Error("auth"); }
  return r;
}

// ================================================================== carregar a biblioteca
async function load() {
  try {
    const r = await api("/api/library");
    const lib = await r.json();
    S.lib = lib; S.items = lib.items; S.nodes = {}; S.owner = {}; S.order = []; S.orderIndex = {};
    $("#pc").textContent = lib.pc; $("#pc").classList.remove("off");
    // Índices: pasta por chave, pasta de cada vídeo e a ordem de "maratona" (para o Próximo episódio).
    const walk = (n, parent) => {
      n.parent = parent; S.nodes[n.key] = n;
      for (const id of n.files) { S.owner[id] = n.key; S.orderIndex[id] = S.order.length; S.order.push(id); }
      for (const c of n.children) walk(c, n.key);
    };
    for (const r0 of lib.roots) walk(r0, null);
    S.loadedAt = Date.now();
    route();
  } catch (e) {
    if (e.message !== "auth") {
      $("#pc").textContent = "PC desconectado"; $("#pc").classList.add("off");
      if (!S.lib) view.innerHTML = `<div class="empty">${IC.folder.replace('class="ph"', 'style="font-size:56px;color:var(--line3)"')}<h2>Não achei o Klipfy do PC</h2>
        <p>Confira se o PC está ligado, se o Hub está ligado no Klipfy e se você está no mesmo Wi-Fi.</p>
        <button class="btn blue" onclick="load()">Tentar de novo</button></div>`;
    }
  }
}

// ================================================================== cards
function cardHTML(it, showFolder) {
  const pct = it.duration > 0 && it.position > 5 && !it.watched ? Math.min(100, (it.position / it.duration) * 100) : 0;
  const meta = [showFolder ? it.folder : "", it.height ? (it.height >= 2160 ? "4K" : it.height + "p") : (it.kind === "audio" ? it.ext.toUpperCase() : ""), fmtSize(it.size)].filter(Boolean).join(" • ");
  return `<a class="card${it.online ? "" : " off"}" href="#/p/${encodeURIComponent(it.id)}" data-play="${esc(it.id)}">
    <div class="thumb${it.thumb ? " has-img" : ""}" ${it.thumb ? `style="background-image:url('${thumbUrl(it.id)}')"` : ""}>
      ${it.kind === "audio" ? IC.audio : IC.video}
      <span class="badge tl">${esc(platformLabel(it))}</span>
      ${it.duration > 0 ? `<span class="badge br">${fmt(it.duration)}</span>` : ""}
      ${it.watched ? `<span class="badge bl">✓ Assistido</span>` : ""}
      ${it.online ? "" : `<span class="badge off">Disco desconectado</span>`}
      ${pct ? `<div class="prog"><i style="width:${pct}%"></i></div>` : ""}
    </div>
    <div class="ctitle">${esc(it.title)}</div>
    <div class="cmeta">${esc(meta)}</div>
  </a>`;
}

function folderHTML(n) {
  const cover = n.cover ? `style="background-image:url('${thumbUrl(n.cover)}')"` : "";
  return `<a class="card folder${n.offline ? " off" : ""}" href="#/c/${encodeURIComponent(n.key)}">
    <div class="thumb${n.cover ? " has-img" : ""}" ${cover}>${IC.folder}
      <div class="count">${IC.folderSm}${n.videos + n.audios}</div>
      ${n.offline ? `<span class="badge off">Disco desconectado</span>` : ""}
    </div>
    <div class="ctitle">${esc(n.name)}</div>
    <div class="cmeta">${esc(n.info)}</div>
  </a>`;
}

function section(title, inner, more) {
  return `<section class="section"><div class="section-head"><h2>${esc(title)}</h2>${more ? `<a class="more" href="${more}">Ver tudo ›</a>` : ""}</div>${inner}</section>`;
}
const row = (html) => `<div class="row">${html}</div>`;
const grid = (html) => `<div class="grid">${html}</div>`;

// Próximo vídeo a assistir numa pasta: o que você parou no meio, senão o primeiro não assistido.
function nextInNode(n) {
  const ids = []; const walk = (x) => { ids.push(...x.files); x.children.forEach(walk); }; walk(n);
  const its = ids.map((id) => S.items[id]).filter((i) => i && i.online);
  return its.filter((i) => !i.watched && i.position > 5).sort((a, b) => (b.played || "").localeCompare(a.played || ""))[0]
      || its.find((i) => !i.watched) || its[0] || null;
}

function heroHTML(bgId, kicker, title, text, buttons) {
  return `<div class="hero${bgId ? "" : " nocover"}">${bgId ? `<div class="bg" style="background-image:url('${thumbUrl(bgId)}')"></div>` : ""}
    <div class="content"><span class="kicker">${esc(kicker)}</span><h1>${esc(title)}</h1>${text ? `<p>${esc(text)}</p>` : ""}<div class="actions">${buttons}</div></div></div>`;
}
const playBtn = (it, label) => `<a class="btn" href="#/p/${encodeURIComponent(it.id)}">${IC.play}${esc(label)}</a>`;

// ================================================================== telas
function renderHome() {
  const L = S.lib;
  if (!L.roots.length) {
    view.innerHTML = `<div class="empty"><h2>A biblioteca está vazia</h2><p>Baixe vídeos ou adicione pastas na Biblioteca do Klipfy, no PC.</p></div>`;
    return;
  }
  let html = "";
  const resume = L.resume.map((id) => S.items[id]).filter(Boolean);
  const recent = L.recent.map((id) => S.items[id]).filter(Boolean);
  const star = resume[0] || recent.find((i) => i.thumb && i.online) || recent[0];
  if (star) {
    const isResume = resume[0] === star;
    const folder = S.owner[star.id];
    html += heroHTML(star.thumb ? star.id : null, isResume ? "Continue assistindo" : "Adicionado recentemente", star.title,
      [star.folder, star.duration ? fmt(star.duration) : ""].filter(Boolean).join(" • "),
      playBtn(star, isResume ? `Continuar de ${fmt(star.position)}` : "Assistir") +
      (folder ? `<a class="btn ghost" href="#/c/${encodeURIComponent(folder)}">${IC.folderSm}Abrir pasta</a>` : ""));
  }
  if (resume.length) html += section("Continuar assistindo", row(resume.map((i) => cardHTML(i, true)).join("")));
  html += section("Suas pastas", row(L.roots.map(folderHTML).join("")));
  // Uma fileira por coleção (como as séries na Netflix)
  for (const r0 of L.roots) {
    const inner = r0.children.map(folderHTML).join("") + r0.files.slice(0, 24).map((id) => cardHTML(S.items[id], false)).join("");
    if (inner) html += section(r0.name, row(inner), "#/c/" + encodeURIComponent(r0.key));
  }
  if (recent.length) html += section("Adicionados recentemente", row(recent.map((i) => cardHTML(i, true)).join("")));
  view.innerHTML = html;
}

function renderFolder(key) {
  const n = S.nodes[key];
  if (!n) { location.hash = "#/"; return; }
  // Caminho: Início › Coleção › Pasta
  const chain = []; for (let k = key; k; k = S.nodes[k].parent) chain.unshift(S.nodes[k]);
  let crumbs = `<nav class="crumbs"><a href="#/">Início</a>`;
  chain.forEach((c, i) => {
    crumbs += `<span class="sep">›</span>` + (i === chain.length - 1 ? `<span class="cur">${esc(c.name)}</span>` : `<a href="#/c/${encodeURIComponent(c.key)}">${esc(c.name)}</a>`);
  });
  crumbs += `</nav>`;

  const next = nextInNode(n);
  let btn = "";
  const verb = n.videos === 0 && n.audios > 0 ? "Ouvir" : "Assistir";
  if (next) btn = playBtn(next, next.position > 5 && !next.watched ? `Continuar: ${next.title}` : (next === S.items[n.files[0]] || !n.files.length ? verb : `${verb}: ${next.title}`));
  let html = crumbs + heroHTML(n.cover, n.parent ? "Pasta" : "Coleção", n.name, n.offline ? "Disco desconectado • " + n.info : n.info, btn)
    .replace('class="hero"', 'class="hero folder-hero"');

  if (n.children.length) html += section(n.children.length === 1 ? "1 pasta" : `${n.children.length} pastas`, grid(n.children.map(folderHTML).join("")));
  if (n.files.length) {
    const its = n.files.map((id) => S.items[id]).filter(Boolean);
    const allAudio = its.every((i) => i.kind === "audio");
    const list = its.map((it, i) => {
      const pct = it.duration > 0 && it.position > 5 && !it.watched ? Math.min(100, (it.position / it.duration) * 100) : 0;
      const meta = [it.duration ? fmt(it.duration) : "", it.height ? (it.height >= 2160 ? "4K" : it.height + "p") : "", fmtSize(it.size), it.watched ? "✓ assistido" : "", it.online ? "" : "disco desconectado"].filter(Boolean).join(" • ");
      return `<a class="ep${it.online ? "" : " off"}" href="#/p/${encodeURIComponent(it.id)}">
        <div class="num">${i + 1}</div>
        <div class="thumb${it.thumb ? " has-img" : ""}" ${it.thumb ? `style="background-image:url('${thumbUrl(it.id)}')"` : ""}>${it.kind === "audio" ? IC.audio : IC.video}
          ${pct ? `<div class="prog"><i style="width:${pct}%"></i></div>` : ""}</div>
        <div><h3>${esc(it.title)}</h3><div class="meta">${esc(meta)}</div></div></a>`;
    }).join("");
    html += section(n.children.length ? "Soltos nesta pasta" : (allAudio ? "Músicas" : "Episódios"), `<div class="eps">${list}</div>`);
  }
  view.innerHTML = html;
}

function renderSearch(q) {
  const nq = norm(q);
  const its = Object.values(S.items).filter((i) => norm(i.title).includes(nq) || norm(i.folder).includes(nq) || norm(i.platform).includes(nq));
  const folders = Object.values(S.nodes).filter((n) => norm(n.name).includes(nq));
  let html = `<div style="height:14px"></div>`;
  if (folders.length) html += section("Pastas", grid(folders.slice(0, 24).map(folderHTML).join("")));
  if (its.length) html += section(`Vídeos e músicas (${its.length})`, grid(its.slice(0, 300).map((i) => cardHTML(i, true)).join("")));
  if (!its.length && !folders.length) html = `<div class="empty"><h2>Nada encontrado</h2><p>Nenhum vídeo ou pasta com "${esc(q)}".</p></div>`;
  view.innerHTML = html;
}

// ================================================================== rotas
let lastView = "";
function route() {
  if (!S.lib) return;
  const h = decodeURIComponent(location.hash || "#/");
  if (h.startsWith("#/p/")) {
    if (!lastView) { renderHome(); lastView = "#/"; }
    openPlayer(h.slice(4));
    return;
  }
  closePlayer(false);
  if (h !== lastView) window.scrollTo(0, 0);
  lastView = h;
  if (h.startsWith("#/c/")) renderFolder(h.slice(4));
  else if (h.startsWith("#/s/")) { const q = h.slice(4); $("#q").value = q; renderSearch(q); }
  else renderHome();
}
window.addEventListener("hashchange", route);

let searchT;
$("#q").addEventListener("input", (e) => {
  clearTimeout(searchT);
  const q = e.target.value.trim();
  searchT = setTimeout(() => { location.hash = q ? "#/s/" + encodeURIComponent(q) : "#/"; }, 250);
});

// Clique num card: marca que o player foi aberto daqui (para o "voltar" funcionar direitinho).
document.addEventListener("click", (e) => {
  const a = e.target.closest("a[href^='#/p/']");
  if (a) P.pushed = true;
});

// ================================================================== player
const video = $("#video"), player = $("#player");
const P = { item: null, offset: 0, transcoding: false, pushed: false, lastSave: 0, idleT: 0, upT: 0, dragging: false, open: false };

const dur = () => (P.item && P.item.duration > 0 ? P.item.duration : P.offset + (isFinite(video.duration) ? video.duration : 0));
const pos = () => P.offset + (video.currentTime || 0);

function openPlayer(id) {
  const it = S.items[id];
  if (!it) { location.hash = "#/"; return; }
  if (!it.online) { toast("Esse arquivo está num disco desconectado do PC."); history.back(); return; }
  if (P.open && P.item && P.item.id === id) return;
  if (P.open) saveProgress(true);

  P.item = it; P.open = true; P.offset = 0; P.transcoding = false; P.ended = false;
  player.classList.remove("hidden");
  hideUpNext();
  $("#ptitle").textContent = it.title;
  $("#psub").textContent = [it.folder, platformLabel(it)].filter(Boolean).join(" • ");
  $("#pmsg").classList.add("hidden");
  const cover = $("#cover");
  if (it.kind === "audio" && it.thumb) { cover.src = thumbUrl(it.id); cover.classList.remove("hidden"); } else cover.classList.add("hidden");
  $("#pnext").classList.toggle("hidden", !nextId());

  const start = !it.watched && it.position > 5 && it.position < (it.duration || 1e9) - 3 ? it.position : 0;
  if (it.direct) {
    video.src = "/api/stream/" + encodeURIComponent(it.id);
    video.addEventListener("loadedmetadata", function once() { video.removeEventListener("loadedmetadata", once); if (start) video.currentTime = start; }, { once: true });
  } else startTranscode(start);
  play();
  showControls();
  player.focus();
}

async function startTranscode(at) {
  P.transcoding = true;
  const id = P.item.id, token = (P.token = (P.token || 0) + 1);
  spinner(true);
  // Pergunta ao PC onde o vídeo vai começar de verdade (para a barra de tempo ficar certa).
  let t = Math.max(0, at || 0), enc = 0;
  try {
    const r = await api(`/api/seekpoint/${encodeURIComponent(id)}?t=${t.toFixed(2)}`);
    if (r.ok) { const j = await r.json(); t = j.t; enc = j.enc; }
  } catch { }
  if (token !== P.token || !P.open || P.item.id !== id) return;   // pulou de novo no meio do caminho
  P.offset = t;
  video.src = `/api/transcode/${encodeURIComponent(id)}?start=${t.toFixed(3)}${enc ? "&enc=1" : ""}`;
  play();
}

function play() { const p = video.play(); if (p) p.catch(() => showControls(true)); }

function closePlayer(navigate) {
  if (!P.open) return;
  saveProgress(true);
  P.open = false;
  hideUpNext();
  video.pause(); video.removeAttribute("src"); video.load();
  player.classList.add("hidden");
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  if (navigate) {
    if (P.pushed) { P.pushed = false; history.back(); } else location.hash = lastView || "#/";
  }
  setTimeout(load, 400);   // atualiza "continuar assistindo"
}

function saveProgress(force) {
  if (!P.item || !P.open) return;
  const now = Date.now();
  if (!force && now - P.lastSave < 5000) return;
  P.lastSave = now;
  const d = dur(), p = P.ended ? d : pos();
  if (!(d > 0)) return;
  P.item.position = p >= d * 0.92 ? 0 : p;
  if (p >= d * 0.92) P.item.watched = true;
  fetch(`/api/progress/${encodeURIComponent(P.item.id)}?pos=${p.toFixed(1)}&dur=${d.toFixed(1)}`, { method: "POST", keepalive: true, credentials: "same-origin" }).catch(() => {});
}

function nextId() {
  if (!P.item) return null;
  const i = S.orderIndex[P.item.id];
  if (i == null) return null;
  for (let j = i + 1; j < S.order.length; j++) {
    const n = S.items[S.order[j]];
    if (n && n.online && S.owner[n.id].split("/")[0] === S.owner[P.item.id].split("/")[0]) return n.id;   // só dentro da mesma coleção
  }
  return null;
}
function goNext() { const n = nextId(); if (n) { saveProgress(true); location.replace("#/p/" + encodeURIComponent(n)); } }

// ---------- eventos do vídeo ----------
video.addEventListener("timeupdate", () => { if (!P.dragging) paint(); if (!video.paused) saveProgress(false); });
video.addEventListener("progress", paint);
video.addEventListener("play", () => { $("#pplay").innerHTML = IC.pause; idleSoon(); });
video.addEventListener("pause", () => { $("#pplay").innerHTML = IC.play; showControls(true); saveProgress(true); });
video.addEventListener("waiting", () => spinner(true));
video.addEventListener("playing", () => { spinner(false); $("#pmsg").classList.add("hidden"); });
video.addEventListener("canplay", () => spinner(false));
video.addEventListener("ended", () => {
  P.ended = true; saveProgress(true);
  const n = nextId();
  if (n) showUpNext(n); else { $("#pplay").innerHTML = IC.replay; showControls(true); }
});
video.addEventListener("error", () => {
  if (!P.open || !video.getAttribute("src")) return;
  if (!P.transcoding) {
    // O navegador não abriu esse formato (ex.: vídeo HEVC): o PC converte na hora.
    msg("Preparando este vídeo para tocar aqui…");
    startTranscode(pos());
  } else { spinner(false); msg("Não deu para tocar este arquivo. Confira se o Klipfy do PC tem o FFmpeg instalado."); }
});

function spinner(on) { $("#spinner").classList.toggle("hidden", !on); }
function msg(t) { const m = $("#pmsg"); m.textContent = t; m.classList.remove("hidden"); clearTimeout(msg.t); msg.t = setTimeout(() => m.classList.add("hidden"), 4000); }

// ---------- barra de tempo ----------
function paint() {
  const d = dur(), p = pos();
  const f = d > 0 ? Math.min(1, p / d) : 0;
  $("#fill").style.width = f * 100 + "%";
  $("#knob").style.left = f * 100 + "%";
  $("#ptime").textContent = `${fmt(p)} / ${fmt(d)}`;
  try {
    if (video.buffered.length && d > 0) $("#buffered").style.width = Math.min(100, ((P.offset + video.buffered.end(video.buffered.length - 1)) / d) * 100) + "%";
  } catch { }
}

function seekTo(t) {
  const d = dur();
  t = Math.max(0, Math.min(t, d > 0 ? d - 1 : t));
  if (P.ended) { P.ended = false; hideUpNext(); }
  if (!P.transcoding) { video.currentTime = t; return; }
  // Convertendo ao vivo: se o ponto já chegou do PC, pula ali; senão pede ao PC para começar dali.
  const rel = t - P.offset;
  try {
    for (let i = 0; i < video.buffered.length; i++)
      if (rel >= video.buffered.start(i) && rel <= video.buffered.end(i)) { video.currentTime = rel; return; }
  } catch { }
  startTranscode(t);
}
function seekBy(s) { seekTo(pos() + s); bump(s); showControls(); }

const seek = $("#seek");
function seekFrac(e) { const r = seek.getBoundingClientRect(); return Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)); }
seek.addEventListener("pointerdown", (e) => { P.dragging = true; seek.setPointerCapture(e.pointerId); preview(e); });
seek.addEventListener("pointermove", (e) => { if (P.dragging) preview(e); else hoverTip(e); });
seek.addEventListener("pointerleave", () => { if (!P.dragging) $("#tip").classList.add("hidden"); });
seek.addEventListener("pointerup", (e) => { if (!P.dragging) return; P.dragging = false; $("#tip").classList.add("hidden"); seekTo(seekFrac(e) * dur()); });
function preview(e) {
  const f = seekFrac(e); $("#fill").style.width = f * 100 + "%"; $("#knob").style.left = f * 100 + "%"; hoverTip(e); showControls();
}
function hoverTip(e) { const f = seekFrac(e), t = $("#tip"); t.textContent = fmt(f * dur()); t.style.left = f * 100 + "%"; t.classList.remove("hidden"); }

// ---------- botões ----------
$("#pplay").addEventListener("click", togglePlay);
$("#prew").addEventListener("click", () => seekBy(-10));
$("#pfwd").addEventListener("click", () => seekBy(10));
$("#pnext").addEventListener("click", goNext);
$("#pfull").addEventListener("click", toggleFull);
$("#pback").addEventListener("click", () => closePlayer(true));
function togglePlay() {
  if (P.ended) { P.ended = false; seekTo(0); play(); return; }
  if (video.paused) play(); else video.pause();
}
function toggleFull() {
  if (document.fullscreenElement) { document.exitFullscreen().catch(() => {}); return; }
  if (player.requestFullscreen) player.requestFullscreen().then(() => { try { screen.orientation.lock("landscape").catch(() => {}); } catch { } }).catch(() => {});
  else if (video.webkitEnterFullscreen) video.webkitEnterFullscreen();   // iPhone
}

// ---------- controles aparecem/somem ----------
function showControls(stay) { player.classList.remove("idle"); clearTimeout(P.idleT); if (!stay) idleSoon(); }
function idleSoon() { clearTimeout(P.idleT); P.idleT = setTimeout(() => { if (!video.paused && !P.dragging) player.classList.add("idle"); }, 3000); }
player.addEventListener("mousemove", () => showControls());

// Toque: 1 toque mostra/esconde os controles; 2 toques nas laterais pulam 10 s (como no YouTube).
let lastTap = { t: 0, side: "" };
function tapZone(side) {
  return (e) => {
    const now = Date.now();
    if (now - lastTap.t < 300 && lastTap.side === side) { seekBy(side === "l" ? -10 : 10); lastTap.t = 0; return; }
    lastTap = { t: now, side };
    if (e.pointerType === "mouse") { setTimeout(() => { if (lastTap.t === now) togglePlay(); }, 250); return; }
    if (player.classList.contains("idle")) showControls(); else player.classList.add("idle");
  };
}
$("#tapL").addEventListener("pointerup", tapZone("l"));
$("#tapR").addEventListener("pointerup", tapZone("r"));
video.addEventListener("pointerup", (e) => { if (e.pointerType === "mouse") togglePlay(); else if (player.classList.contains("idle")) showControls(); else player.classList.add("idle"); });

function bump(s) {
  const b = $("#bump"); b.textContent = (s > 0 ? "+" : "−") + Math.abs(s) + " s"; b.className = "bump " + (s > 0 ? "r" : "l");
  clearTimeout(bump.t); bump.t = setTimeout(() => b.classList.add("hidden"), 600);
}

document.addEventListener("keydown", (e) => {
  if (!P.open) { if (e.key === "/" && document.activeElement !== $("#q")) { e.preventDefault(); $("#q").focus(); } return; }
  const k = e.key.toLowerCase();
  if (k === " " || k === "k") togglePlay();
  else if (k === "arrowleft" || k === "j") seekBy(-10);
  else if (k === "arrowright" || k === "l") seekBy(10);
  else if (k === "arrowup") video.volume = Math.min(1, video.volume + 0.1);
  else if (k === "arrowdown") video.volume = Math.max(0, video.volume - 0.1);
  else if (k === "f") toggleFull();
  else if (k === "m") video.muted = !video.muted;
  else if (k === "n") goNext();
  else if (k === "escape") { if (!document.fullscreenElement) closePlayer(true); }
  else return;
  e.preventDefault(); showControls();
});

// ---------- próximo episódio ----------
function showUpNext(id) {
  const it = S.items[id]; let n = 5;
  $("#uptitle").textContent = it.title; $("#upcount").textContent = n;
  $("#upnext").classList.remove("hidden"); showControls(true);
  clearInterval(P.upT);
  P.upT = setInterval(() => { n--; $("#upcount").textContent = n; if (n <= 0) { hideUpNext(); goNext(); } }, 1000);
}
function hideUpNext() { clearInterval(P.upT); $("#upnext").classList.add("hidden"); }
$("#upgo").addEventListener("click", () => { hideUpNext(); goNext(); });
$("#upcancel").addEventListener("click", () => { hideUpNext(); $("#pplay").innerHTML = IC.replay; });

// ================================================================== código de acesso
function showLogin() { $("#login").classList.remove("hidden"); setTimeout(() => $("#code").focus(), 50); }
async function tryCode() {
  const code = $("#code").value.trim();
  const r = await fetch("/api/login?code=" + encodeURIComponent(code), { credentials: "same-origin" });
  if (r.ok) { $("#login").classList.add("hidden"); $("#codeerr").classList.add("hidden"); load(); }
  else { $("#codeerr").classList.remove("hidden"); $("#code").select(); }
}
$("#codego").addEventListener("click", tryCode);
$("#code").addEventListener("keydown", (e) => { if (e.key === "Enter") tryCode(); });

// ================================================================== "baixe o app" (Android)
(() => {
  const android = /android/i.test(navigator.userAgent);
  const installed = window.matchMedia("(display-mode: standalone)").matches;
  let dismissed = false;
  try { dismissed = localStorage.getItem("klipfy-getapp") === "no"; } catch { }
  if (android && !installed && !dismissed) $("#getapp").classList.remove("hidden");
  $("#getapp-x").addEventListener("click", () => {
    $("#getapp").classList.add("hidden");
    try { localStorage.setItem("klipfy-getapp", "no"); } catch { }
  });
})();

// ================================================================== início
document.addEventListener("visibilitychange", () => { if (!document.hidden && !P.open && Date.now() - S.loadedAt > 20000) load(); });
(async () => {
  try {
    const h = await (await fetch("/api/hello")).json();
    $("#pc").textContent = h.name;
    if (h.needsCode && !h.authorized) { showLogin(); return; }
  } catch { }
  load();
})();
