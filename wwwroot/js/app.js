'use strict';

const $ = (id) => document.getElementById(id);

const els = {
  preview: $('preview'),
  previewPlaceholder: $('preview-placeholder'),
  recBadge: $('rec-badge'),
  recLabel: $('rec-label'),
  timer: $('timer'),
  btnStart: $('btn-start'),
  btnStop: $('btn-stop'),
  chkMic: $('chk-mic'),
  recordStatus: $('record-status'),
  folderPath: $('folder-path'),
  btnPickFolder: $('btn-pick-folder'),
  btnOpenFolder: $('btn-open-folder'),
  folderStatus: $('folder-status'),
  btnRefresh: $('btn-refresh'),
  filesBody: $('files-body'),
  filesEmpty: $('files-empty'),
  filesStatus: $('files-status'),
  playerWrap: $('player-wrap'),
  playerTitle: $('player-title'),
  player: $('player'),
  btnClosePlayer: $('btn-close-player'),
};

// ---------- utilitários ----------

/** Chama a API local. Lança Error com a mensagem do servidor em caso de falha. */
async function api(path, options = {}) {
  const res = await fetch(path, {
    ...options,
    headers: { 'X-CapVideo': '1', ...(options.headers || {}) },
  });
  if (!res.ok) {
    let message = `${res.status} ${res.statusText}`;
    try {
      const problem = await res.json();
      message = problem.detail || problem.title || message;
    } catch { /* corpo não é JSON */ }
    throw new Error(message);
  }
  if (res.status === 204) return null;
  return (res.headers.get('content-type') || '').includes('json') ? res.json() : null;
}

function setStatus(el, text, kind = '') {
  el.textContent = text;
  el.className = `status ${kind}`.trim();
}

function formatSize(bytes) {
  const units = ['B', 'KB', 'MB', 'GB'];
  let i = 0;
  while (bytes >= 1024 && i < units.length - 1) { bytes /= 1024; i++; }
  return `${bytes.toFixed(i === 0 ? 0 : 1).replace('.', ',')} ${units[i]}`;
}

function formatElapsed(ms) {
  const total = Math.floor(ms / 1000);
  const h = Math.floor(total / 3600);
  const m = String(Math.floor((total % 3600) / 60)).padStart(2, '0');
  const s = String(total % 60).padStart(2, '0');
  return h > 0 ? `${h}:${m}:${s}` : `${m}:${s}`;
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// ---------- gravação ----------

/** Estado da gravação em andamento (null quando parado). */
let rec = null;
/** true enquanto ainda há envio/conversão pendente; avisa antes de fechar a aba. */
let busy = false;

function pickMimeType(mode) {
  const candidates = mode === 'audio'
    ? ['audio/webm;codecs=opus', 'audio/webm']
    : ['video/webm;codecs=vp9,opus', 'video/webm;codecs=vp8,opus', 'video/webm'];
  return candidates.find((t) => MediaRecorder.isTypeSupported(t)) || '';
}

/** 'video' (vídeo + áudio → MP4) ou 'audio' (somente áudio → MP3). */
function selectedMode() {
  return document.querySelector('input[name="rec-mode"]:checked').value;
}

function setModeEnabled(enabled) {
  document.querySelectorAll('input[name="rec-mode"]').forEach((r) => { r.disabled = !enabled; });
}

async function uploadChunk(id, index, blob) {
  for (let attempt = 1; ; attempt++) {
    try {
      await api(`/api/recordings/${id}/chunks/${index}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/octet-stream' },
        body: blob,
      });
      return;
    } catch (err) {
      if (attempt >= 3) throw err;
      await sleep(500 * attempt);
    }
  }
}

async function startRecording() {
  if (!navigator.mediaDevices?.getDisplayMedia || typeof MediaRecorder === 'undefined') {
    setStatus(els.recordStatus, 'Este navegador não suporta captura de tela. Use Chrome ou Edge.', 'error');
    return;
  }

  const mode = selectedMode();
  els.btnStart.disabled = true;
  setModeEnabled(false);
  setStatus(els.recordStatus, mode === 'audio'
    ? 'Escolha a aba ou a tela cujo som será gravado (o navegador sempre pede uma imagem, mas só o áudio é salvo)…'
    : 'Escolha o que deseja gravar na janela do navegador…');

  let display;
  try {
    display = await navigator.mediaDevices.getDisplayMedia({
      video: { frameRate: { ideal: 30 } },
      audio: {
        echoCancellation: false,
        noiseSuppression: false,
        autoGainControl: false,
        suppressLocalAudioPlayback: false,
      },
      systemAudio: 'include',
      selfBrowserSurface: 'exclude', // não oferece gravar a própria aba do CapVideo
      surfaceSwitching: 'include',
      monitorTypeSurfaces: 'include',
    });
  } catch (err) {
    els.btnStart.disabled = false;
    setModeEnabled(true);
    if (err.name === 'NotAllowedError') setStatus(els.recordStatus, 'Captura cancelada.');
    else setStatus(els.recordStatus, `Não foi possível iniciar a captura: ${err.message}`, 'error');
    return;
  }

  const warnings = [];
  let mic = null;
  if (els.chkMic.checked) {
    try {
      mic = await navigator.mediaDevices.getUserMedia({ audio: true });
    } catch {
      warnings.push('microfone indisponível, gravando sem ele');
    }
  }

  // Monta o stream final: vídeo da tela + áudio (sistema/aba, microfone, ou os dois mixados).
  const audioSources = [display, mic].filter((s) => s && s.getAudioTracks().length > 0);
  if (display.getAudioTracks().length === 0 && !(mode === 'audio' && mic)) {
    warnings.push('sem áudio do sistema — compartilhe uma aba ou a tela inteira marcando a opção de áudio');
  }

  let audioContext = null;
  let audioTracks = [];
  if (audioSources.length === 1) {
    audioTracks = audioSources[0].getAudioTracks();
  } else if (audioSources.length > 1) {
    audioContext = new AudioContext();
    const destination = audioContext.createMediaStreamDestination();
    for (const source of audioSources) {
      audioContext.createMediaStreamSource(new MediaStream(source.getAudioTracks())).connect(destination);
    }
    audioTracks = destination.stream.getAudioTracks();
  }
  const abort = (message) => {
    display.getTracks().forEach((t) => t.stop());
    mic?.getTracks().forEach((t) => t.stop());
    audioContext?.close();
    els.btnStart.disabled = false;
    setModeEnabled(true);
    setStatus(els.recordStatus, message, 'error');
  };

  if (mode === 'audio' && audioTracks.length === 0) {
    abort('Nenhum áudio foi compartilhado. Escolha uma aba (com “Compartilhar áudio da guia” ligado), '
      + 'a tela inteira (com “Compartilhar áudio do sistema”) ou marque “Incluir microfone”.');
    return;
  }

  // No modo áudio, a imagem só serve de prévia: o gravador recebe apenas as faixas de som.
  const stream = mode === 'audio'
    ? new MediaStream(audioTracks)
    : new MediaStream([...display.getVideoTracks(), ...audioTracks]);

  let id;
  try {
    ({ id } = await api(`/api/recordings?mode=${mode}`, { method: 'POST' }));
  } catch (err) {
    abort(`Erro ao iniciar no servidor: ${err.message}`);
    return;
  }

  const mimeType = pickMimeType(mode);
  const recorder = new MediaRecorder(stream, {
    ...(mimeType && { mimeType }),
    ...(mode === 'video' && { videoBitsPerSecond: 8_000_000 }),
    audioBitsPerSecond: 192_000,
  });

  rec = {
    id, mode, display, mic, audioContext, recorder,
    nextIndex: 0,
    uploads: Promise.resolve(),
    uploadError: null,
    startedAt: Date.now(),
    timerHandle: null,
    stopping: false,
  };
  const session = rec;

  // Cada pedaço (1 s) é enviado em ordem para o servidor, que grava direto no disco.
  recorder.ondataavailable = (e) => {
    if (e.data.size === 0) return;
    const index = session.nextIndex++;
    session.uploads = session.uploads.then(async () => {
      if (session.uploadError) return; // após uma falha, os próximos pedaços ficariam fora de ordem
      try {
        await uploadChunk(session.id, index, e.data);
      } catch (err) {
        session.uploadError = err;
        setStatus(els.recordStatus,
          `Falha ao enviar a gravação (${err.message}). O trecho já enviado será salvo.`, 'error');
      }
    });
  };
  recorder.onstop = () => finishRecording(session);

  // Usuário clicou em "Parar compartilhamento" na barra do navegador.
  display.getVideoTracks()[0].addEventListener('ended', stopRecording);

  recorder.start(1000);
  busy = true;

  els.preview.srcObject = display; // prévia sempre muda, para não gerar eco
  els.previewPlaceholder.hidden = true;
  els.recBadge.hidden = false;
  els.recLabel.textContent = mode === 'audio' ? 'REC ÁUDIO' : 'REC';
  els.timer.textContent = '00:00';
  session.timerHandle = setInterval(() => {
    els.timer.textContent = formatElapsed(Date.now() - session.startedAt);
  }, 500);
  els.btnStop.disabled = false;
  els.chkMic.disabled = true;

  setStatus(els.recordStatus,
    warnings.length
      ? `Gravando — atenção: ${warnings.join('; ')}.`
      : (mode === 'audio' ? 'Gravando somente o áudio…' : 'Gravando…'),
    warnings.length ? 'error' : '');
}

function stopRecording() {
  if (!rec || rec.stopping) return;
  rec.stopping = true;
  els.btnStop.disabled = true;
  if (rec.recorder.state !== 'inactive') rec.recorder.stop();
}

async function finishRecording(session) {
  clearInterval(session.timerHandle);
  session.display.getTracks().forEach((t) => t.stop());
  session.mic?.getTracks().forEach((t) => t.stop());
  session.audioContext?.close();
  rec = null;

  els.preview.srcObject = null;
  els.previewPlaceholder.hidden = false;
  els.recBadge.hidden = true;
  els.btnStop.disabled = true;

  setStatus(els.recordStatus, 'Enviando o final da gravação…', 'busy');
  await session.uploads;

  setStatus(els.recordStatus,
    `Convertendo para ${session.mode === 'audio' ? 'MP3' : 'MP4'}… (pode levar alguns segundos)`, 'busy');
  try {
    const result = await api(`/api/recordings/${session.id}/finish`, { method: 'POST' });
    const note = session.uploadError ? ' (gravação incompleta por falha no envio)' : '';
    setStatus(els.recordStatus, `Salvo: ${result.file}${note}`, session.uploadError ? 'error' : 'ok');
  } catch (err) {
    setStatus(els.recordStatus, err.message, 'error');
  } finally {
    busy = false;
    els.btnStart.disabled = false;
    els.chkMic.disabled = false;
    setModeEnabled(true);
    loadFiles();
  }
}

window.addEventListener('beforeunload', (e) => {
  if (busy) e.preventDefault();
});

// ---------- pasta de destino ----------

async function loadSettings() {
  try {
    const s = await api('/api/settings');
    els.folderPath.textContent = s.outputFolder;
  } catch (err) {
    setStatus(els.folderStatus, err.message, 'error');
  }
}

async function pickFolder() {
  els.btnPickFolder.disabled = true;
  setStatus(els.folderStatus, 'Selecione a pasta na janela do Windows que abriu (pode estar atrás do navegador)…', 'busy');
  try {
    const result = await api('/api/settings/folder/pick', { method: 'POST' });
    els.folderPath.textContent = result.outputFolder;
    setStatus(els.folderStatus, result.changed ? 'Pasta alterada.' : 'Nenhuma pasta escolhida; mantida a atual.',
      result.changed ? 'ok' : '');
    if (result.changed) loadFiles();
  } catch (err) {
    setStatus(els.folderStatus, err.message, 'error');
  } finally {
    els.btnPickFolder.disabled = false;
  }
}

async function openFolder() {
  try {
    await api('/api/settings/folder/open', { method: 'POST' });
  } catch (err) {
    setStatus(els.folderStatus, err.message, 'error');
  }
}

// ---------- arquivos salvos ----------

function fileUrl(name) {
  return `/api/files/${encodeURIComponent(name)}`;
}

function makeButton(label, onClick, cls = 'btn small') {
  const b = document.createElement('button');
  b.className = cls;
  b.textContent = label;
  b.addEventListener('click', onClick);
  return b;
}

async function loadFiles() {
  try {
    const data = await api('/api/files');
    els.folderPath.textContent = data.folder;
    els.filesBody.replaceChildren(...data.files.map(renderFileRow));
    els.filesEmpty.hidden = data.files.length > 0;
  } catch (err) {
    setStatus(els.filesStatus, `Erro ao listar arquivos: ${err.message}`, 'error');
  }
}

function renderFileRow(file) {
  const tr = document.createElement('tr');

  const nameTd = document.createElement('td');
  nameTd.className = 'name';
  const kind = document.createElement('span');
  kind.className = `kind ${file.kind}`;
  kind.textContent = file.kind === 'video' ? 'vídeo' : 'áudio';
  nameTd.append(kind, file.name);

  const sizeTd = document.createElement('td');
  sizeTd.className = 'num';
  sizeTd.textContent = formatSize(file.size);

  const dateTd = document.createElement('td');
  dateTd.className = 'date';
  dateTd.textContent = new Date(file.modified).toLocaleString('pt-BR');

  const actionsTd = document.createElement('td');
  const actions = document.createElement('div');
  actions.className = 'actions';
  actions.append(makeButton('Reproduzir', () => play(file)));
  if (file.kind === 'video') {
    actions.append(
      makeButton('Somente vídeo', (e) => split(file, 'video', e.currentTarget)),
      makeButton('Somente áudio', (e) => split(file, 'audio', e.currentTarget)),
    );
  }
  actions.append(makeButton('Cortar áudio', () => {
    els.player.pause();
    AudioEditor.open(file);
  }));
  actionsTd.append(actions);

  tr.append(nameTd, sizeTd, dateTd, actionsTd);
  return tr;
}

function play(file) {
  els.playerTitle.textContent = file.name;
  els.player.src = fileUrl(file.name);
  els.playerWrap.hidden = false;
  els.player.play().catch(() => { /* autoplay bloqueado: usuário clica no play */ });
  els.playerWrap.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
}

function closePlayer() {
  els.player.pause();
  els.player.removeAttribute('src');
  els.player.load();
  els.playerWrap.hidden = true;
}

async function split(file, mode, button) {
  const label = mode === 'video' ? 'somente vídeo' : 'somente áudio';
  button.disabled = true;
  setStatus(els.filesStatus, `Gerando ${label} de ${file.name}…`, 'busy');
  try {
    const result = await api('/api/files/split', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: file.name, mode }),
    });
    setStatus(els.filesStatus, `Criado: ${result.file}`, 'ok');
    await loadFiles();
  } catch (err) {
    setStatus(els.filesStatus, err.message, 'error');
    button.disabled = false;
  }
}

// ---------- inicialização ----------

els.btnStart.addEventListener('click', startRecording);
els.btnStop.addEventListener('click', stopRecording);
els.btnPickFolder.addEventListener('click', pickFolder);
els.btnOpenFolder.addEventListener('click', openFolder);
els.btnRefresh.addEventListener('click', loadFiles);
els.btnClosePlayer.addEventListener('click', closePlayer);

loadSettings();
loadFiles();
