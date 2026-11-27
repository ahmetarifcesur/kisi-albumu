'use strict';

// ================= yardımcılar =================
const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];

const state = {
  folderId: null,
  folder: null,
  status: null,
  people: [],
  named: [],
  peopleFilter: 'all',
  person: null,
  faces: [],
  selected: new Set(),
  lastClicked: null,
  photoSel: new Set(),
  orgSel: new Set(),
  lastJob: null,
  handledJobs: new Set(),
  defaultTarget: null,
};

async function api(path, opts = {}) {
  const method = opts.method || (opts.body !== undefined ? 'POST' : 'GET');
  const init = { method, headers: {} };
  if (method !== 'GET') init.headers['X-Kisi-Albumu'] = '1';
  if (opts.body !== undefined) {
    init.headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(opts.body);
  }
  let res;
  try {
    res = await fetch('/api' + path, init);
  } catch {
    // Sunucuya hiç ulaşılamadı (Baslat.bat penceresi kapandı ya da sayfa dosyadan açıldı).
    setOffline(true);
    throw new Error(OFFLINE_MSG);
  }
  setOffline(false);
  const text = await res.text();
  let data = null;
  if (text) { try { data = JSON.parse(text); } catch { data = text; } }
  if (!res.ok) throw new Error((data && (data.error || data.title)) || `İstek başarısız (${res.status})`);
  return data;
}

const IS_DESKTOP = !!(window.chrome && window.chrome.webview);
const OFFLINE_MSG = IS_DESKTOP
  ? 'Uygulamanın arka planına ulaşılamıyor. Uygulamayı kapatıp yeniden aç.'
  : 'Uygulamanın sunucusuna ulaşılamıyor. Sunucu kapanmış olabilir; yeniden başlatıp bu sayfayı yenile.';

function setOffline(off) {
  const bar = $('#offline');
  if (bar.hidden === !off) return;
  bar.hidden = !off;
}

function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

function toast(msg, kind = 'info', ms = 5000) {
  const el = document.createElement('div');
  el.className = `toast ${kind}`;
  el.innerHTML = msg;
  $('#toasts').append(el);
  setTimeout(() => el.remove(), ms);
}

function fmtBytes(b) {
  const u = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (b >= 1024 && i < u.length - 1) { b /= 1024; i++; }
  return `${b.toFixed(i ? 1 : 0)} ${u[i]}`;
}

function fmtDate(s) {
  if (!s) return '—';
  const d = new Date(s);
  return d.toLocaleString('tr-TR', { dateStyle: 'medium', timeStyle: 'short' });
}

const personLabel = p => p.name || `İsimsiz #${p.id}`;
const faceUrl = id => `/api/faces/${id}/thumb`;

async function guard(fn) {
  try { await fn(); } catch (e) { toast(esc(e.message), 'error', 8000); }
}

async function pickFolder(input, title) {
  await guard(async () => {
    const r = await api('/pick-folder', { body: { initial: input.value || null, title } });
    if (r.path) { input.value = r.path; input.dispatchEvent(new Event('change')); }
  });
}

function reveal(path) {
  guard(() => api('/reveal', { body: { path } }));
}

// ================= sekmeler =================
function showTab(name) {
  $$('.tabs button').forEach(b => b.classList.toggle('active', b.dataset.tab === name));
  $$('.tab').forEach(t => t.classList.toggle('active', t.id === `tab-${name}`));
  try { localStorage.setItem('tab', name); } catch { }
  if (name === 'scan') loadFolders();
  if (name === 'people') { if (state.person) loadPerson(state.person.id); else loadPeople(); }
  if (name === 'photos') loadPhotoPeople();
  if (name === 'organize') loadOrganize();
  if (name === 'backup') loadBackupTab();
}
$$('.tabs button').forEach(b => b.addEventListener('click', () => showTab(b.dataset.tab)));
$('#current-folder').addEventListener('click', () => showTab('scan'));

// ================= iş takibi =================
async function pollJob() {
  try { renderJob(await api('/job')); } catch { }
  setTimeout(pollJob, state.lastJob?.running ? 500 : 2000);
}

function renderJob(j) {
  const bar = $('#jobbar');
  if (j && j.running) {
    bar.hidden = false;
    $('#job-title').textContent = j.title;
    $('#job-msg').textContent = j.message ? ` · ${j.message}` : '';
    const prog = $('.progress');
    const pct = j.total > 0 ? Math.min(100, (j.done / j.total) * 100) : 0;
    prog.classList.toggle('indeterminate', !(j.total > 0));
    $('#job-progress').style.width = j.total > 0 ? `${pct}%` : '';
    $('#job-count').textContent = j.total > 0
      ? (j.unit === 'bytes' ? `${fmtBytes(j.done)} / ${fmtBytes(j.total)}` : `${j.done} / ${j.total}`)
      : '';
  } else {
    bar.hidden = true;
  }
  if (j && !j.running && !state.handledJobs.has(j.id)) {
    state.handledJobs.add(j.id);
    if (state.lastJob !== null) onJobFinished(j);
  }
  state.lastJob = j || { running: false };
}

$('#job-cancel').addEventListener('click', () => guard(() => api('/job/cancel', { body: {} })));

async function startJob(path, body) {
  await api(path, { body });
  state.lastJob = { running: true };
  renderJob(await api('/job'));
}

function onJobFinished(j) {
  if (j.error) {
    toast(`<b>${esc(j.title)}</b><br>${esc(j.error)}`, 'error', 10000);
  }
  const r = j.result;
  switch (j.kind) {
    case 'models':
      if (!j.error) toast('Model indirildi.', 'success');
      loadStatus();
      break;
    case 'reembed':
      if (r) toast(`${esc(r.model)} ile ${r.updated} yüz yeniden hesaplandı. ${r.cluster.matchedKnown} yüz bilinen kişilere eşlendi, ${r.cluster.newGroups} isimsiz grup oluştu.`
        + (r.missing ? `<br><span class="muted">${r.missing} yüz (silinmiş/değişmiş fotoğraflarda) eski haliyle kaldı.</span>` : ''), 'success', 10000);
      loadStatus();
      if (state.person) loadPerson(state.person.id);
      break;
    case 'scan':
      if (r) {
        showScanResult(r);
        setFolder(r.folderId);
      }
      loadFolders();
      break;
    case 'organize':
      if (r) toast(`Düzenleme bitti: <b>${r.copied}</b> kopyalandı, <b>${r.moved}</b> taşındı`
        + (r.skipped ? `, ${r.skipped} zaten vardı` : '') + (r.errors ? `, <span class="bad">${r.errors} hata</span>` : '')
        + `<br><a href="#" data-reveal="${esc(r.target)}">Klasörü aç</a>`, r.errors ? 'error' : 'success', 10000);
      loadOps();
      break;
    case 'undo':
      if (r) toast(`Geri alındı: ${r.removedCopies} kopya silindi, ${r.movedBack} dosya yerine taşındı`
        + (r.kept ? ` (${r.kept} dosya değiştiği/kaybolduğu için olduğu gibi bırakıldı)` : ''), 'success', 9000);
      loadOps();
      break;
    case 'backup':
      if (r) toast(`Yedek tamam: ${r.files} dosya, ${esc(r.size)} `
        + (r.verified ? '<span class="ok">✓ doğrulandı</span>' : `<span class="bad">⚠ ${r.failedCount} dosya okunamadı</span>`)
        + `<br><a href="#" data-reveal="${esc(r.path)}">Yedeği göster</a>`, r.verified ? 'success' : 'error', 10000);
      loadBackups();
      break;
    case 'restore':
      if (r) toast(`Geri yüklendi: ${r.files} dosya → <a href="#" data-reveal="${esc(r.restoredTo)}">${esc(r.restoredTo)}</a>`, 'success', 10000);
      break;
  }
  refreshFolderInfo();
}

document.addEventListener('click', e => {
  const a = e.target.closest('[data-reveal]');
  if (a) { e.preventDefault(); reveal(a.dataset.reveal); }
});

// ================= durum & modeller =================
async function loadStatus() {
  state.status = await api('/status');
  const s = state.status;
  $('#models-card').hidden = s.modelsReady;
  $('#models-dir').textContent = s.modelsDir;
  $('#models-list').innerHTML = s.models.map(m =>
    `<li>${m.present ? '✓' : '○'} ${esc(m.title)} — <code>${esc(m.fileName)}</code></li>`).join('');
  $('#scan-start').disabled = !s.modelsReady;
  if (!$('#bk-target').value) $('#bk-target').value = s.defaultBackupDir;
  renderRecognizers(s);
}

function renderRecognizers(s) {
  $('#recognizers').innerHTML = s.recognizers.map(r => {
    const active = r.id === s.recognizer;
    return `
      <div class="rec ${active ? 'active' : ''}">
        <div class="rec-title">${esc(r.title)} ${active ? '<span class="tag">Kullanılıyor</span>' : ''}</div>
        <div class="muted small">${esc(r.description)}</div>
        <div class="actions">
          ${r.downloaded
            ? (active ? '<span class="ok small">✓ İndirildi</span>'
                      : `<button class="btn small primary" data-use-rec="${r.id}">Bu modeli kullan</button><span class="ok small">✓ İndirildi</span>`)
            : `<button class="btn small" data-dl-rec="${r.id}">İndir (${esc(r.size)})</button>`}
        </div>
      </div>`;
  }).join('');
  const box = $('#stale-box');
  box.hidden = !s.staleFaces;
  box.innerHTML = s.staleFaces
    ? `${s.staleFaces} yüz henüz seçili modelle hesaplanmadı; bu yüzler gruplamaya katılmıyor.
       <button class="btn small" id="reembed">Şimdi yeniden hesapla</button>`
    : '';
}

$('#recognizers').addEventListener('click', e => {
  const dl = e.target.closest('[data-dl-rec]');
  const use = e.target.closest('[data-use-rec]');
  if (dl) guard(async () => {
    const r = state.status.recognizers.find(x => x.id === dl.dataset.dlRec);
    if (r.id === 'arcface' && !confirm(`${r.title} indirilsin mi? (${r.size})\n\nKaynak: InsightFace (GitHub). Lisansı yalnızca ticari olmayan kullanıma izin verir; kişisel fotoğrafların için uygundur.\nİndirme bir kez yapılır, sonra internet gerekmez.`)) return;
    await startJob('/models/download', { recognizer: r.id });
  });
  if (use) guard(async () => {
    const r = state.status.recognizers.find(x => x.id === use.dataset.useRec);
    if (!confirm(`${r.title} kullanılsın mı?\n\nTaranmış tüm yüzler yeni modelle yeniden hesaplanacak (fotoğraf sayısına göre birkaç dakika sürebilir). İsimlerin, birleştirmelerin ve "bu kişi değil" kararların korunur.`)) return;
    const res = await api('/recognizer', { body: { recognizer: r.id } });
    if (res && res.reembedding === false) { toast(`${r.title} seçildi.`, 'success'); loadStatus(); }
    else { state.lastJob = { running: true }; renderJob(await api('/job')); }
  });
});
$('#stale-box').addEventListener('click', e => {
  if (e.target.id === 'reembed') guard(() => startJob('/reembed', {}));
});

$('#models-download').addEventListener('click', () => guard(() => startJob('/models/download', {})));

// ================= klasör & tarama =================
async function setFolder(id) {
  state.folderId = id;
  state.person = null;
  state.photoSel.clear();
  state.orgSel.clear();
  try { localStorage.setItem('folderId', String(id ?? '')); } catch { }
  await refreshFolderInfo();
  $('#org-target').value = '';
  state.defaultTarget = null;
  const active = $('.tabs button.active')?.dataset.tab;
  if (active && active !== 'scan') showTab(active);
  else loadFolders();
}

async function refreshFolderInfo() {
  if (!state.folderId) {
    $('#current-folder').textContent = 'Klasör seçilmedi — tarayarak başla';
    return;
  }
  try {
    state.folder = await api(`/folders/${state.folderId}`);
    $('#current-folder').textContent = `📁 ${state.folder.path}`;
    $('#current-folder').title = state.folder.path;
    if (!$('#scan-path').value) $('#scan-path').value = state.folder.path;
    if (!$('#bk-source').value) $('#bk-source').value = state.folder.path;
  } catch {
    state.folderId = null;
    state.folder = null;
    $('#current-folder').textContent = 'Klasör seçilmedi — tarayarak başla';
  }
}

$('#scan-browse').addEventListener('click', () => pickFolder($('#scan-path'), 'Taranacak fotoğraf klasörünü seç'));
$('#scan-start').addEventListener('click', () => guard(async () => {
  const path = $('#scan-path').value.trim();
  if (!path) { toast('Önce bir klasör seç.', 'error'); return; }
  $('#scan-result').hidden = true;
  await startJob('/scan', { path, recursive: $('#scan-recursive').checked });
}));
$('#scan-path').addEventListener('keydown', e => { if (e.key === 'Enter') $('#scan-start').click(); });

function showScanResult(r) {
  const box = $('#scan-result');
  box.hidden = false;
  box.innerHTML = `
    <h2>Tarama tamamlandı</h2>
    <div class="stats">
      <div class="stat"><b>${r.found}</b>resim bulundu</div>
      <div class="stat"><b>${r.processed}</b>yeni/değişmiş tarandı</div>
      <div class="stat"><b>${r.unchanged}</b>değişmediği için atlandı</div>
      <div class="stat"><b>${r.faces}</b>yeni yüz</div>
      <div class="stat"><b>${r.cluster.matchedKnown}</b>bilinen kişiye eşlendi</div>
      <div class="stat"><b>${r.cluster.newGroups}</b>isimsiz grup</div>
      ${r.removed ? `<div class="stat"><b>${r.removed}</b>silinmiş dosya kaydı temizlendi</div>` : ''}
      ${r.errors ? `<div class="stat bad"><b>${r.errors}</b>okunamadı</div>` : ''}
    </div>
    ${r.firstError ? `<p class="muted small">Örnek hata: ${esc(r.firstError)}</p>` : ''}
    <div class="row end"><button class="btn primary" id="go-people">Kişilere geç →</button></div>`;
  $('#go-people').addEventListener('click', () => showTab('people'));
}

async function loadFolders() {
  const folders = await api('/folders');
  const box = $('#folders');
  if (!folders.length) { box.innerHTML = '<p class="muted">Henüz klasör taranmadı.</p>'; return; }
  box.innerHTML = folders.map(f => `
    <div class="folder-item ${f.id === state.folderId ? 'current' : ''}">
      <div class="grow">
        <div class="path">${esc(f.path)} ${f.exists ? '' : '<span class="bad small">(klasör bulunamıyor)</span>'}</div>
        <div class="muted small">${f.photoCount} fotoğraf · ${f.faceCount} yüz · ${f.noFaceCount} kişisiz
          ${f.errorCount ? ` · <span class="bad">${f.errorCount} okunamadı</span>` : ''} · son tarama ${fmtDate(f.lastScanAt)}</div>
      </div>
      ${f.id === state.folderId ? '<span class="muted small">Seçili</span>' : `<button class="btn small" data-act="select" data-id="${f.id}">Seç</button>`}
      <button class="btn small ghost" data-act="rescan" data-id="${f.id}" data-path="${esc(f.path)}" data-rec="${f.recursive}">Tekrar tara</button>
      <button class="btn small ghost" data-act="reveal" data-path="${esc(f.path)}">Aç</button>
      <button class="btn small ghost danger" data-act="remove" data-id="${f.id}" title="Sadece uygulamanın kaydını siler; fotoğraflara dokunmaz">Kaldır</button>
    </div>`).join('');
}

$('#folders').addEventListener('click', e => {
  const b = e.target.closest('button[data-act]');
  if (!b) return;
  const id = Number(b.dataset.id);
  if (b.dataset.act === 'select') setFolder(id);
  if (b.dataset.act === 'reveal') reveal(b.dataset.path);
  if (b.dataset.act === 'rescan') guard(() => startJob('/scan', { path: b.dataset.path, recursive: b.dataset.rec === 'true' }));
  if (b.dataset.act === 'remove') guard(async () => {
    if (!confirm('Bu klasörün tarama kayıtları uygulamadan kaldırılsın mı?\n\nFotoğraflara ve isim verdiğin kişilere dokunulmaz.')) return;
    await api(`/folders/${id}`, { method: 'DELETE' });
    if (id === state.folderId) await setFolder(null);
    loadFolders();
  });
});

// ================= kişiler =================
function needFolder(container) {
  if (state.folderId) return false;
  container.innerHTML = '<div class="empty">Önce <b>Klasör &amp; Tarama</b> sekmesinden bir klasör tara.</div>';
  return true;
}

async function loadPeople() {
  $('#person-view').hidden = true;
  $('#people-list-view').hidden = false;
  const grid = $('#people-grid');
  if (needFolder(grid)) return;
  state.people = await api(`/people?folderId=${state.folderId}`);
  const unnamed = state.people.filter(p => !p.name && !p.hidden && p.photoCount > 1).length;
  $('#people-badge').hidden = unnamed === 0;
  $('#people-badge').textContent = unnamed;
  renderPeople();
}

function renderPeople() {
  const grid = $('#people-grid');
  const f = state.peopleFilter;
  const min2 = $('#people-min2').checked;
  const showHidden = $('#people-hidden').checked;
  const list = state.people.filter(p =>
    (showHidden || !p.hidden) &&
    (f === 'all' || (f === 'named' ? !!p.name : !p.name)) &&
    (!min2 || p.photoCount > 1 || p.name));
  if (!list.length) {
    grid.innerHTML = `<div class="empty">${state.people.length ? 'Bu filtreye uyan kişi yok.' : 'Bu klasörde yüz bulunamadı.'}</div>`;
    return;
  }
  grid.innerHTML = list.map(p => `
    <div class="person-card ${p.hidden ? 'hidden-person' : ''}" data-id="${p.id}">
      <img class="cover" loading="lazy" src="${p.coverFaceId ? faceUrl(p.coverFaceId) : ''}" alt="" data-open="${p.id}">
      <div class="info">
        <div class="name ${p.name ? '' : 'unnamed'}" data-open="${p.id}">${esc(personLabel(p))}${p.hidden ? ' · gizli' : ''}</div>
        <div class="count">${p.photoCount} fotoğraf${p.faceCount !== p.photoCount ? ` · ${p.faceCount} yüz` : ''}</div>
        <input value="${esc(p.name || '')}" placeholder="İsim ver…" data-rename="${p.id}" maxlength="60">
      </div>
    </div>`).join('');
}

$('#people-grid').addEventListener('click', e => {
  const t = e.target.closest('[data-open]');
  if (t) loadPerson(Number(t.dataset.open));
});
$('#people-grid').addEventListener('keydown', e => {
  const input = e.target.closest('input[data-rename]');
  if (!input || e.key !== 'Enter') return;
  guard(() => rename(Number(input.dataset.rename), input.value, true));
});

async function rename(id, name, reloadList) {
  const r = await api(`/people/${id}/rename`, { body: { name } });
  if (r.id !== id) toast(`"${esc(name)}" zaten vardı; iki grup birleştirildi.`, 'success');
  else toast(name.trim() ? `Kaydedildi: <b>${esc(name)}</b>` : 'İsim kaldırıldı.', 'success', 2500);
  if (reloadList) await loadPeople();
  return r.id;
}

$$('#people-filter button').forEach(b => b.addEventListener('click', () => {
  state.peopleFilter = b.dataset.f;
  $$('#people-filter button').forEach(x => x.classList.toggle('active', x === b));
  renderPeople();
}));
$('#people-min2').addEventListener('change', renderPeople);
$('#people-hidden').addEventListener('change', renderPeople);
$('#people-recluster').addEventListener('click', () => guard(async () => {
  const r = await api('/recluster', { body: {} });
  toast(`Yeniden gruplandı: ${r.matchedKnown} yüz bilinen kişilere eşlendi, ${r.newGroups} isimsiz grup.`, 'success');
  loadPeople();
}));

// ---- kişi ayrıntısı ----
async function loadPerson(id) {
  const person = await api(`/people/${id}`).catch(() => null);
  if (!person) { state.person = null; loadPeople(); return; }
  state.person = person;
  state.faces = await api(`/people/${id}/faces?folderId=${state.folderId}`);
  if (!state.faces.length) { state.person = null; loadPeople(); return; }
  state.selected.clear();
  $('#people-list-view').hidden = true;
  $('#person-view').hidden = false;
  $('#person-name').value = person.name || '';
  $('#person-name').placeholder = person.name ? '' : `İsimsiz #${person.id} — isim ver…`;
  $('#person-cover').src = faceUrl(state.faces[0].id);
  $('#person-hide').textContent = person.hidden ? 'Gizlemeyi kaldır' : 'Gizle (yabancı)';
  $('#person-hide').title = 'Gizlenen kişiler düzenlemeye katılmaz';
  renderFaces();
}

function renderFaces() {
  const suspect = $('#sort-suspect').checked;
  const faces = [...state.faces].sort((a, b) => suspect ? a.similarity - b.similarity : b.similarity - a.similarity);
  $('#face-grid').innerHTML = faces.map(f => `
    <div class="face ${state.selected.has(f.id) ? 'selected' : ''} ${f.similarity < 0.45 ? 'low' : ''}" data-face="${f.id}"
         title="${esc(f.fileName)} — benzerlik ${Math.round(f.similarity * 100)}%${f.confirmed ? ' · onaylı' : ''}">
      <img loading="lazy" src="${faceUrl(f.id)}" alt="">
      <button class="open" data-photo="${f.photoId}">Büyüt</button>
      <div class="meta"><span class="fn">${esc(f.fileName)}</span><span class="sim">${Math.round(f.similarity * 100)}%</span></div>
    </div>`).join('');
  updateSelection();
}

function updateSelection() {
  const n = state.selected.size;
  $('#sel-count').textContent = n ? `${n} yüz seçili` : `${state.faces.length} yüz · seçmek için tıkla (Shift ile aralık)`;
  $('#sel-not').disabled = !n;
  $('#sel-move').disabled = !n;
  $('#sel-all').textContent = n === state.faces.length && n ? 'Seçimi temizle' : 'Tümünü seç';
}

$('#face-grid').addEventListener('click', e => {
  const open = e.target.closest('[data-photo]');
  if (open) { e.stopPropagation(); openPhoto(Number(open.dataset.photo)); return; }
  const el = e.target.closest('[data-face]');
  if (!el) return;
  const id = Number(el.dataset.face);
  if (e.shiftKey && state.lastClicked !== null) {
    const ids = $$('#face-grid [data-face]').map(x => Number(x.dataset.face));
    const [a, b] = [ids.indexOf(state.lastClicked), ids.indexOf(id)].sort((x, y) => x - y);
    ids.slice(a, b + 1).forEach(x => state.selected.add(x));
  } else if (state.selected.has(id)) state.selected.delete(id);
  else state.selected.add(id);
  state.lastClicked = id;
  $$('#face-grid [data-face]').forEach(x => x.classList.toggle('selected', state.selected.has(Number(x.dataset.face))));
  updateSelection();
});
$('#face-grid').addEventListener('dblclick', e => {
  const el = e.target.closest('[data-face]');
  if (el) openPhoto(state.faces.find(f => f.id === Number(el.dataset.face)).photoId);
});

$('#sel-all').addEventListener('click', () => {
  if (state.selected.size === state.faces.length) state.selected.clear();
  else state.faces.forEach(f => state.selected.add(f.id));
  renderFaces();
});
$('#sort-suspect').addEventListener('change', renderFaces);
$('#person-back').addEventListener('click', () => { state.person = null; loadPeople(); });
$('#person-save').addEventListener('click', () => guard(async () => {
  const id = await rename(state.person.id, $('#person-name').value, false);
  await loadPerson(id);
}));
$('#person-name').addEventListener('keydown', e => { if (e.key === 'Enter') $('#person-save').click(); });
$('#person-hide').addEventListener('click', () => guard(async () => {
  await api(`/people/${state.person.id}/hide`, { body: { hidden: !state.person.hidden } });
  await loadPerson(state.person.id);
}));
$('#person-forget').addEventListener('click', () => guard(async () => {
  if (!confirm(`"${personLabel(state.person)}" unutulsun mu?\n\nİsmi ve onayların silinir, yüzleri yeniden otomatik gruplanır. Fotoğraflara dokunulmaz.`)) return;
  await api(`/people/${state.person.id}/forget`, { body: {} });
  state.person = null;
  loadPeople();
}));
$('#person-merge').addEventListener('click', () => guard(async () => {
  const choice = await pickPerson({ title: `"${personLabel(state.person)}" kimle birleşsin?`, excludeId: state.person.id, allowNew: false });
  if (!choice) return;
  await api(`/people/${state.person.id}/merge`, { body: { targetId: choice.id } });
  toast('Birleştirildi.', 'success');
  await loadPerson(choice.id);
}));
$('#sel-not').addEventListener('click', () => guard(async () => {
  await api('/faces/assign', { body: { faceIds: [...state.selected], targetId: null } });
  toast(`${state.selected.size} yüz bu kişiden çıkarıldı.`, 'success', 2500);
  await loadPerson(state.person.id);
}));
$('#sel-move').addEventListener('click', () => guard(async () => {
  const choice = await pickPerson({ title: `${state.selected.size} yüzü kime taşıyalım?`, excludeId: state.person.id, allowNew: true });
  if (!choice) return;
  await api('/faces/assign', {
    body: { faceIds: [...state.selected], targetId: choice.id ?? null, newPerson: !!choice.newName, newName: choice.newName ?? null },
  });
  toast('Taşındı.', 'success', 2500);
  await loadPerson(state.person.id);
}));

// ---- kişi seçme penceresi ----
async function pickPerson({ title, excludeId, allowNew }) {
  const named = await api('/people/named');
  const map = new Map();
  state.people.forEach(p => map.set(p.id, p));
  named.forEach(p => { if (!map.has(p.id)) map.set(p.id, p); });
  const all = [...map.values()].filter(p => p.id !== excludeId && !p.hidden)
    .sort((a, b) => (!!b.name - !!a.name) || (b.photoCount || 0) - (a.photoCount || 0));

  const dlg = $('#picker');
  $('#picker-title').textContent = title;
  const search = $('#picker-search');
  search.value = '';
  search.placeholder = allowNew ? 'Ara ya da yeni kişi adı yaz…' : 'Ara…';

  return new Promise(resolve => {
    let done = false;
    const finish = v => { if (done) return; done = true; dlg.close(); resolve(v); };
    const render = () => {
      const q = search.value.trim().toLocaleLowerCase('tr');
      const items = all.filter(p => !q || personLabel(p).toLocaleLowerCase('tr').includes(q)).slice(0, 80);
      const exact = all.some(p => (p.name || '').toLocaleLowerCase('tr') === q);
      $('#picker-list').innerHTML =
        (allowNew && q && !exact ? `<button data-new="1"><span style="font-size:20px">＋</span> Yeni kişi: <b>${esc(search.value.trim())}</b></button>` : '') +
        (allowNew && !q ? `<button data-new="1"><span style="font-size:20px">＋</span> Yeni isimsiz kişi</button>` : '') +
        items.map(p => `<button data-id="${p.id}">
            <img src="${p.coverFaceId ? faceUrl(p.coverFaceId) : ''}" alt="">
            <span>${esc(personLabel(p))}</span>
            <span class="muted small">${p.photoCount ? p.photoCount + ' fotoğraf' : (p.faceCount ? 'başka klasörlerde' : '')}</span>
          </button>`).join('') ||
        '<p class="muted">Kimse bulunamadı.</p>';
    };
    search.oninput = render;
    search.onkeydown = e => { if (e.key === 'Enter') $('#picker-list button')?.click(); };
    $('#picker-list').onclick = e => {
      const b = e.target.closest('button');
      if (!b) return;
      if (b.dataset.new) finish({ newName: search.value.trim() || '' });
      else finish({ id: Number(b.dataset.id) });
    };
    dlg.onclose = () => finish(null);
    render();
    dlg.showModal();
    search.focus();
  });
}

// ================= fotoğraf görüntüleyici =================
async function openPhoto(id) {
  await guard(async () => {
    const p = await api(`/photos/${id}`);
    const dlg = $('#viewer');
    $('#viewer-name').textContent = p.fileName;
    $('#viewer-reveal').onclick = () => reveal(p.path);
    const stage = $('#viewer-stage');
    $$('.box', stage).forEach(b => b.remove());
    const img = $('#viewer-img');
    img.onload = () => {
      p.faces.forEach(f => {
        const b = document.createElement('div');
        b.className = `box ${f.name ? '' : 'unknown'}`;
        b.style.left = `${(f.x / p.width) * 100}%`;
        b.style.top = `${(f.y / p.height) * 100}%`;
        b.style.width = `${(f.w / p.width) * 100}%`;
        b.style.height = `${(f.h / p.height) * 100}%`;
        b.innerHTML = `<span>${esc(f.name || (f.personId ? `İsimsiz #${f.personId}` : '?'))}</span>`;
        stage.append(b);
      });
    };
    img.src = `/api/photos/${id}/image`;
    if (!dlg.open) dlg.showModal();
  });
}
$$('dialog [data-close]').forEach(b => b.addEventListener('click', () => b.closest('dialog').close()));
$$('dialog').forEach(d => d.addEventListener('click', e => { if (e.target === d) d.close(); }));

// ================= fotoğraf ara =================
async function loadPhotoPeople() {
  const box = $('#photo-people');
  if (needFolder(box)) { $('#photo-grid').innerHTML = ''; return; }
  state.people = await api(`/people?folderId=${state.folderId}`);
  const list = state.people.filter(p => !p.hidden && (p.name || p.photoCount > 1));
  box.innerHTML = list.map(p => `
    <button class="chip ${state.photoSel.has(p.id) ? 'on' : ''}" data-id="${p.id}">
      <img src="${p.coverFaceId ? faceUrl(p.coverFaceId) : ''}" alt="">${esc(personLabel(p))} <span class="muted small">${p.photoCount}</span>
    </button>`).join('') || '<p class="muted">Henüz kişi yok.</p>';
  loadPhotos();
}

$('#photo-people').addEventListener('click', e => {
  const b = e.target.closest('.chip');
  if (!b) return;
  const id = Number(b.dataset.id);
  state.photoSel.has(id) ? state.photoSel.delete(id) : state.photoSel.add(id);
  b.classList.toggle('on');
  loadPhotos();
});
$('#photo-noface').addEventListener('click', () => {
  state.photoSel.clear();
  $$('#photo-people .chip').forEach(c => c.classList.remove('on'));
  loadPhotos(true);
});

async function loadPhotos(noFaces = false) {
  const grid = $('#photo-grid');
  if (!noFaces && !state.photoSel.size) {
    grid.innerHTML = '';
    $('#photo-count').textContent = 'Yukarıdan bir ya da birkaç kişi seç.';
    return;
  }
  const q = noFaces ? 'noFaces=true' : `people=${[...state.photoSel].join(',')}`;
  const photos = await api(`/photos?folderId=${state.folderId}&${q}`);
  $('#photo-count').textContent = noFaces
    ? `Kimsenin olmadığı ${photos.length} fotoğraf`
    : `${photos.length} fotoğraf${state.photoSel.size > 1 ? ' (seçilenlerin hepsi birlikte)' : ''}`;
  grid.innerHTML = photos.map(p => `
    <div class="photo" data-photo="${p.id}" title="${esc(p.fileName)}"><img loading="lazy" src="/api/photos/${p.id}/thumb" alt=""></div>`).join('');
}
$('#photo-grid').addEventListener('click', e => {
  const el = e.target.closest('[data-photo]');
  if (el) openPhoto(Number(el.dataset.photo));
});

// ================= düzenle =================
async function loadOrganize() {
  const chips = $('#org-people');
  if (!state.folderId) {
    $('#org-preview-box').hidden = false;
    $('#org-preview-box').innerHTML = '<div class="empty">Önce bir klasör tara.</div>';
    $('#ops').innerHTML = '';
    return;
  }
  $('#org-preview-box').hidden = true;
  if (!$('#org-target').value) {
    const r = await api(`/organize/default-target?folderId=${state.folderId}`);
    $('#org-target').value = r.target;
  }
  state.people = await api(`/people?folderId=${state.folderId}`);
  chips.innerHTML = state.people.filter(p => !p.hidden && p.name).map(p => `
    <button class="chip ${state.orgSel.has(p.id) ? 'on' : ''}" data-id="${p.id}">
      <img src="${p.coverFaceId ? faceUrl(p.coverFaceId) : ''}" alt="">${esc(personLabel(p))}
    </button>`).join('') || '<p class="muted small">Henüz isim verilmiş kişi yok.</p>';
  loadOps();
}

$('#org-people').addEventListener('click', e => {
  const b = e.target.closest('.chip');
  if (!b) return;
  const id = Number(b.dataset.id);
  state.orgSel.has(id) ? state.orgSel.delete(id) : state.orgSel.add(id);
  b.classList.toggle('on');
});
$('#org-browse').addEventListener('click', () => pickFolder($('#org-target'), 'Düzenlenmiş fotoğrafların konacağı klasörü seç'));

function orgOptions() {
  return {
    folderId: state.folderId,
    target: $('#org-target').value.trim(),
    mode: $('input[name=org-mode]:checked').value,
    multi: $('input[name=org-multi]:checked').value,
    includeUnnamed: $('#org-unnamed').checked,
    noFaceFolder: $('#org-noface').checked,
    personIds: [...state.orgSel],
    backupFirst: $('#org-backup').checked,
    backupDir: $('#bk-target').value.trim() || null,
  };
}

$$('input[name=org-mode]').forEach(r => r.addEventListener('change', () => {
  if (r.checked && r.value === 'move') $('#org-backup').checked = true;
}));

async function preview() {
  const r = await api('/organize/preview', { body: orgOptions() });
  const box = $('#org-preview-box');
  box.hidden = false;
  box.innerHTML = `
    <h3>Önizleme</h3>
    <p><b>${r.photos}</b> / ${r.totalPhotos} fotoğraf, <b>${r.groups.length}</b> klasöre yerleşecek
      (${r.fileOps} dosya işlemi). ${r.unplaced ? `${r.unplaced} fotoğraf yerinde kalacak (isimsiz/gizli kişiler ya da okunamayanlar).` : ''}</p>
    <p class="muted small">Hedef: ${esc(r.target)}</p>
    ${r.warnings.length ? `<div class="warnings">${r.warnings.map(esc).join('<br>')}</div>` : ''}
    <div class="preview-groups">${r.groups.map(g => `<div><span>📁 ${esc(g.folder)}</span><span class="muted">${g.count}</span></div>`).join('')}</div>`;
  return r;
}

$('#org-preview').addEventListener('click', () => guard(preview));
$('#org-run').addEventListener('click', () => guard(async () => {
  const r = await preview();
  if (!r.photos) return;
  const o = orgOptions();
  const msg = o.mode === 'move'
    ? `${r.photos} fotoğraf orijinal yerinden TAŞINACAK:\n${r.target}\n\n${o.backupFirst ? 'Önce ZIP yedeği alınacak. ' : 'YEDEK ALINMAYACAK! '}İşlem "Geri al" ile geri döndürülebilir.\n\nDevam edilsin mi?`
    : `${r.photos} fotoğraf şuraya kopyalanacak:\n${r.target}\n\nOrijinallere dokunulmaz. Devam edilsin mi?`;
  if (!confirm(msg)) return;
  await startJob('/organize', o);
}));

async function loadOps() {
  if (!state.folderId) return;
  const ops = await api(`/operations?folderId=${state.folderId}`);
  $('#ops').innerHTML = ops.length ? `
    <table>
      <tr><th>Tarih</th><th>Yöntem</th><th>Hedef</th><th>Dosya</th><th></th></tr>
      ${ops.map(o => `<tr>
        <td>${fmtDate(o.createdAt)}</td>
        <td>${o.mode === 'move' ? 'Taşıma' : 'Kopyalama'}</td>
        <td class="path">${esc(o.target)}</td>
        <td>${o.fileCount}</td>
        <td style="white-space:nowrap">${o.undone
          ? '<span class="muted">geri alındı</span>'
          : `<button class="btn small ghost" data-reveal="${esc(o.target)}">Aç</button>
             <button class="btn small" data-undo="${o.id}">Geri al</button>`}</td>
      </tr>`).join('')}
    </table>` : '<p class="muted">Henüz düzenleme yapılmadı.</p>';
}
$('#ops').addEventListener('click', e => {
  const b = e.target.closest('[data-undo]');
  if (!b) return;
  guard(async () => {
    if (!confirm('Bu düzenleme geri alınsın mı?\n\nKopyalar silinir, taşınan fotoğraflar eski yerlerine döner. Sonradan değiştirdiğin dosyalara dokunulmaz.')) return;
    await startJob(`/operations/${b.dataset.undo}/undo`, {});
  });
});

// ================= yedekler =================
async function loadBackupTab() {
  if (state.folder && !$('#bk-source').value) $('#bk-source').value = state.folder.path;
  loadBackups();
}
$('#bk-source-browse').addEventListener('click', () => pickFolder($('#bk-source'), 'Yedeklenecek klasörü seç'));
$('#bk-target-browse').addEventListener('click', () => pickFolder($('#bk-target'), 'Yedeğin konacağı yeri seç'));
$('#bk-start').addEventListener('click', () => guard(async () => {
  const source = $('#bk-source').value.trim();
  if (!source) { toast('Yedeklenecek klasörü seç.', 'error'); return; }
  await startJob('/backups', { source, target: $('#bk-target').value.trim() || null, kind: $('input[name=bk-kind]:checked').value });
}));

async function loadBackups() {
  const list = await api('/backups');
  $('#backups').innerHTML = list.length ? `
    <table>
      <tr><th>Tarih</th><th>Kaynak</th><th>Yedek</th><th>Boyut</th><th>Durum</th><th></th></tr>
      ${list.map(b => `<tr>
        <td>${fmtDate(b.createdAt)}</td>
        <td class="path">${esc(b.source)}</td>
        <td class="path">${esc(b.path)}<br><span class="muted small">${b.kind === 'zip' ? 'ZIP' : 'Klasör'} · ${b.fileCount} dosya</span></td>
        <td>${esc(b.size)}</td>
        <td>${!b.exists ? '<span class="bad">yerinde yok</span>' : b.verified ? '<span class="ok">✓ doğrulandı</span>' : '<span class="bad">⚠ eksik</span>'}</td>
        <td style="white-space:nowrap">
          ${b.exists ? `<button class="btn small ghost" data-reveal="${esc(b.path)}">Göster</button>
          <button class="btn small" data-restore="${b.id}">Geri yükle</button>` : ''}
          <button class="btn small ghost danger" data-del="${b.id}" data-exists="${b.exists}">Sil</button>
        </td>
      </tr>`).join('')}
    </table>` : '<p class="muted">Henüz yedek yok.</p>';
}

$('#backups').addEventListener('click', e => {
  const r = e.target.closest('[data-restore]');
  const d = e.target.closest('[data-del]');
  if (r) guard(async () => {
    const s = await api(`/backups/${r.dataset.restore}/restore-target`);
    const target = prompt('Yedek nereye geri yüklensin?\n(Boş ya da var olmayan bir klasör olmalı — hiçbir dosyanın üzerine yazılmaz.)', s.target);
    if (!target) return;
    await startJob(`/backups/${r.dataset.restore}/restore`, { target });
  });
  if (d) guard(async () => {
    const msg = d.dataset.exists === 'true'
      ? 'Bu yedek Geri Dönüşüm Kutusu\'na gönderilsin mi?'
      : 'Bu yedek kaydı listeden kaldırılsın mı?';
    if (!confirm(msg)) return;
    await api(`/backups/${d.dataset.del}`, { method: 'DELETE' });
    loadBackups();
  });
});

// ================= masaüstü: klasör açma, sürükle-bırak, kısayollar =================

/** Pencere (C#) bu fonksiyonu çağırır: sürüklenen ya da komut satırından verilen klasör. */
window.kisiAlbumu = {
  openFolder(path) {
    $('#scan-path').value = path;
    showTab('scan');
    $('#scan-path').scrollIntoView({ block: 'center' });
    const btn = $('#scan-start');
    toast(`Klasör seçildi: <b>${esc(path)}</b><br>Taramak için <b>Taramayı başlat</b>'a bas.`, 'success', 7000);
    btn.focus();
  },
};

let dragDepth = 0;
const hasFiles = e => [...(e.dataTransfer?.types || [])].includes('Files');
document.addEventListener('dragenter', e => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  if (dragDepth++ === 0 && IS_DESKTOP) $('#drop-overlay').hidden = false;
});
document.addEventListener('dragleave', e => {
  if (!hasFiles(e)) return;
  if (--dragDepth <= 0) { dragDepth = 0; $('#drop-overlay').hidden = true; }
});
document.addEventListener('dragover', e => { if (hasFiles(e)) e.preventDefault(); });
document.addEventListener('drop', e => {
  if (!hasFiles(e)) return;
  e.preventDefault(); // sayfa dosyaya gitmesin
  dragDepth = 0;
  $('#drop-overlay').hidden = true;
  if (IS_DESKTOP) window.chrome.webview.postMessageWithAdditionalObjects('drop', e.dataTransfer.files);
  else toast('Sürükle-bırak yalnızca masaüstü uygulamasında çalışır. "Gözat…" ile klasör seç.', 'info');
});

// Ctrl+1…5: sekmeler arası geçiş.
const TAB_KEYS = ['scan', 'people', 'photos', 'organize', 'backup'];
document.addEventListener('keydown', e => {
  if (!e.ctrlKey || e.altKey || e.shiftKey) return;
  const n = Number(e.key);
  if (n >= 1 && n <= TAB_KEYS.length) { e.preventDefault(); showTab(TAB_KEYS[n - 1]); }
});
$$('.tabs button').forEach((b, i) => { b.title = `Ctrl+${i + 1}`; });

// ================= başlangıç =================
(async function init() {
  await guard(loadStatus);
  try {
    const j = await api('/job');
    if (j && !j.running) state.handledJobs.add(j.id);
    state.lastJob = j || { running: false };
  } catch { }
  let saved = null;
  try { saved = Number(localStorage.getItem('folderId')) || null; } catch { }
  if (!saved) {
    const folders = await api('/folders').catch(() => []);
    saved = folders[0]?.id ?? null;
  }
  if (saved) { state.folderId = saved; await refreshFolderInfo(); }
  let tab = 'scan';
  try { tab = localStorage.getItem('tab') || 'scan'; } catch { }
  showTab(state.folderId ? tab : 'scan');
  pollJob();
})();
