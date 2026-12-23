'use strict';

/**
 * Mini-editor de áudio: mostra a forma de onda de um arquivo, permite marcar trechos (arrastando,
 * digitando os tempos, "Marcar aqui" durante a reprodução ou dividindo em partes iguais), dar um nome
 * a cada um e salvar cada trecho como um MP3 separado na pasta de destino.
 *
 * Usa api(), setStatus(), fileUrl() e loadFiles() definidos em app.js.
 */
const AudioEditor = (() => {
  const q = (id) => document.getElementById(id);
  const ui = {
    dialog: q('editor'), file: q('ed-file'), close: q('ed-close'), loading: q('ed-loading'), wave: q('ed-wave'),
    scroll: q('ed-scroll'), track: q('ed-track'), canvas: q('ed-canvas'), playhead: q('ed-playhead'),
    play: q('ed-play'), playSel: q('ed-play-sel'), pos: q('ed-pos'), dur: q('ed-dur'), zoom: q('ed-zoom'),
    selStart: q('ed-sel-start'), selEnd: q('ed-sel-end'), markStart: q('ed-mark-start'), markEnd: q('ed-mark-end'),
    selName: q('ed-sel-name'), add: q('ed-add'), parts: q('ed-parts'), split: q('ed-split'), clear: q('ed-clear'),
    segBody: q('ed-seg-body'), empty: q('ed-empty'), status: q('ed-status'), save: q('ed-save'), audio: q('ed-audio'),
  };

  const COLORS = ['#4f8cff', '#22b07d', '#f59e0b', '#e5484d', '#a855f7', '#14b8a6', '#ec4899', '#84cc16'];
  const CANVAS_H = 180;
  const RULER_H = 20;
  const MAX_CANVAS_PX = 32000; // limite de largura de canvas dos navegadores

  /** Estado do arquivo aberto (null quando o editor está fechado). */
  let st = null;
  let loadToken = 0;
  let nextSegId = 1;

  // ---------- tempo ----------

  function formatTime(t) {
    if (!Number.isFinite(t) || t < 0) t = 0;
    const totalMs = Math.round(t * 1000);
    const ms = totalMs % 1000;
    const totalS = Math.floor(totalMs / 1000);
    const s = String(totalS % 60).padStart(2, '0');
    const m = Math.floor(totalS / 60) % 60;
    const h = Math.floor(totalS / 3600);
    const head = h > 0 ? `${h}:${String(m).padStart(2, '0')}` : `${m}`;
    return `${head}:${s}.${String(ms).padStart(3, '0')}`;
  }

  function formatRuler(t, step) {
    const full = formatTime(t);            // m:ss.mmm
    return step < 1 ? full.slice(0, -2) : full.slice(0, -4); // m:ss.d ou m:ss
  }

  /** Aceita "10", "10.5", "10,5", "0:10", "1:02:03.250". Vazio → null; inválido → NaN. */
  function parseTime(text) {
    const v = text.trim().replace(',', '.');
    if (!v) return null;
    if (!/^\d+(:\d+){0,2}(\.\d+)?$/.test(v)) return NaN;
    return v.split(':').map(Number).reduce((acc, part) => acc * 60 + part, 0);
  }

  // ---------- abrir / fechar ----------

  async function open(file) {
    const token = ++loadToken;
    resetAudio();
    st = {
      file,
      baseName: file.name.replace(/\.[^.]+$/, ''),
      duration: 0, peaks: [], pps: 100, maxPeak: 1,
      zoom: 1, cssWidth: 0,
      selStart: null, selEnd: null,
      segments: [],
      stopAt: null, raf: 0, drag: null,
    };

    ui.file.textContent = file.name;
    ui.zoom.value = '1';
    ui.selName.value = '';
    ui.selName.placeholder = defaultName();
    setStatus(ui.status, '');
    ui.wave.hidden = true;
    ui.loading.hidden = false;
    setStatus(ui.loading, 'Carregando forma de onda…', 'busy');
    renderSegments();
    updateSelectionInputs();
    if (!ui.dialog.open) ui.dialog.showModal();

    try {
      const data = await api(`/api/files/${encodeURIComponent(file.name)}/waveform`);
      if (token !== loadToken) return;
      if (!(data.duration > 0)) throw new Error('o arquivo não tem áudio.');

      st.duration = data.duration;
      st.peaks = data.peaks;
      st.pps = data.peaksPerSecond;
      let max = 1;
      for (const p of data.peaks) if (p > max) max = p;
      st.maxPeak = max;

      ui.dur.textContent = formatTime(st.duration);
      ui.audio.src = fileUrl(file.name);
      ui.loading.hidden = true;
      ui.wave.hidden = false;
      layout();
    } catch (err) {
      if (token !== loadToken) return;
      setStatus(ui.loading, `Não foi possível abrir o áudio: ${err.message}`, 'error');
    }
  }

  function resetAudio() {
    if (st) cancelAnimationFrame(st.raf);
    ui.audio.pause();
    ui.audio.removeAttribute('src');
    ui.audio.load();
    ui.play.textContent = '▶ Tocar';
  }

  ui.close.addEventListener('click', () => ui.dialog.close());
  ui.dialog.addEventListener('close', () => {
    loadToken++;
    resetAudio();
    st = null;
  });

  // ---------- desenho ----------

  const t2x = (t) => (t / st.duration) * st.cssWidth;
  const x2t = (x) => Math.min(st.duration, Math.max(0, (x / st.cssWidth) * st.duration));
  const colorOf = (i) => COLORS[i % COLORS.length];

  function withAlpha(hex, alpha) {
    const n = parseInt(hex.slice(1), 16);
    return `rgba(${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}, ${alpha})`;
  }

  function hasSelection() {
    return st && st.selStart !== null && st.selEnd !== null && st.selEnd > st.selStart;
  }

  /** Recalcula a largura do canvas conforme o zoom e redesenha. */
  function layout() {
    if (!st || ui.wave.hidden || !st.duration) return;
    const viewW = ui.scroll.clientWidth;
    const dpr = window.devicePixelRatio || 1;
    const maxCss = Math.floor(MAX_CANVAS_PX / dpr);
    st.cssWidth = Math.max(viewW, Math.min(Math.round(viewW * st.zoom), maxCss));
    ui.track.style.width = `${st.cssWidth}px`;
    ui.canvas.style.width = `${st.cssWidth}px`;
    ui.canvas.width = Math.round(st.cssWidth * dpr);
    ui.canvas.height = Math.round(CANVAS_H * dpr);
    draw();
    updatePlayhead(false);
  }

  function draw() {
    if (!st || !st.cssWidth) return;
    const ctx = ui.canvas.getContext('2d');
    const dpr = ui.canvas.width / st.cssWidth;
    const w = st.cssWidth;
    const waveH = CANVAS_H - RULER_H;
    const mid = waveH / 2;

    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, CANVAS_H);

    // Forma de onda
    ctx.fillStyle = '#7aa7ff';
    const peaks = st.peaks;
    const n = peaks.length;
    const peaksPerPx = (st.duration * st.pps) / w;
    const scale = (mid - 4) / st.maxPeak;
    for (let x = 0; x < w; x++) {
      const i0 = Math.floor(x * peaksPerPx);
      const i1 = Math.max(i0 + 1, Math.floor((x + 1) * peaksPerPx));
      let m = 0;
      for (let i = i0; i < i1 && i < n; i++) if (peaks[i] > m) m = peaks[i];
      const half = Math.max(0.5, m * scale);
      ctx.fillRect(x, mid - half, 1, half * 2);
    }

    // Trechos já adicionados
    st.segments.forEach((seg, i) => {
      const x1 = t2x(seg.start);
      const x2 = t2x(seg.end);
      const color = colorOf(i);
      ctx.fillStyle = withAlpha(color, 0.35);
      ctx.fillRect(x1, 0, x2 - x1, waveH);
      ctx.fillStyle = color;
      ctx.fillRect(x1, 0, 1, waveH);
      ctx.fillRect(x2 - 1, 0, 1, waveH);
      ctx.save();
      ctx.beginPath();
      ctx.rect(x1, 0, x2 - x1, waveH);
      ctx.clip();
      const label = seg.name || `trecho ${i + 1}`;
      ctx.font = '600 11px "Segoe UI", sans-serif';
      ctx.fillStyle = color;
      ctx.fillRect(x1, 0, ctx.measureText(label).width + 10, 18);
      ctx.fillStyle = '#fff';
      ctx.fillText(label, x1 + 5, 13);
      ctx.restore();
    });

    // Seleção atual (ou só a marca de início/fim, se apenas uma estiver definida)
    ctx.fillStyle = 'rgba(255, 255, 255, 0.85)';
    if (hasSelection()) {
      const x1 = t2x(st.selStart);
      const x2 = t2x(st.selEnd);
      ctx.fillStyle = 'rgba(255, 255, 255, 0.3)';
      ctx.fillRect(x1, 0, x2 - x1, waveH);
      ctx.fillStyle = 'rgba(255, 255, 255, 0.85)';
      ctx.fillRect(x1, 0, 1, waveH);
      ctx.fillRect(x2 - 1, 0, 1, waveH);
    } else {
      if (st.selStart !== null) ctx.fillRect(t2x(st.selStart), 0, 1, waveH);
      if (st.selEnd !== null) ctx.fillRect(t2x(st.selEnd) - 1, 0, 1, waveH);
    }

    // Régua de tempo
    ctx.fillStyle = '#1a1f2b';
    ctx.fillRect(0, waveH, w, RULER_H);
    const pxPerSec = w / st.duration;
    const steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600];
    const step = steps.find((s) => s * pxPerSec >= 80) ?? 3600;
    ctx.fillStyle = '#8a93a8';
    ctx.font = '11px Consolas, monospace';
    for (let k = 0; k * step <= st.duration; k++) {
      const t = k * step;
      const x = t2x(t);
      ctx.fillRect(x, waveH, 1, 5);
      ctx.fillText(formatRuler(t, step), x + 3, waveH + 14);
    }
  }

  function updatePlayhead(follow) {
    if (!st || !st.cssWidth) return;
    const t = ui.audio.currentTime || 0;
    const x = t2x(t);
    ui.playhead.style.left = `${x}px`;
    ui.pos.textContent = formatTime(t);

    // Com zoom, a rolagem acompanha a reprodução.
    if (follow) {
      const left = ui.scroll.scrollLeft;
      const viewW = ui.scroll.clientWidth;
      if (x < left || x > left + viewW - 20) ui.scroll.scrollLeft = x - viewW * 0.1;
    }
  }

  ui.zoom.addEventListener('input', () => {
    if (!st || !st.cssWidth) return;
    const viewW = ui.scroll.clientWidth;
    const centerTime = x2t(ui.scroll.scrollLeft + viewW / 2);
    st.zoom = Number(ui.zoom.value);
    layout();
    ui.scroll.scrollLeft = t2x(centerTime) - viewW / 2;
  });

  window.addEventListener('resize', () => { if (st) layout(); });

  // ---------- mouse na forma de onda ----------

  const canvasX = (e) => e.clientX - ui.canvas.getBoundingClientRect().left;

  ui.canvas.addEventListener('pointerdown', (e) => {
    if (!st?.duration || e.button !== 0) return;
    ui.canvas.setPointerCapture(e.pointerId);
    const x = canvasX(e);
    st.drag = { x0: x, t0: x2t(x), moved: false };
  });

  ui.canvas.addEventListener('pointermove', (e) => {
    if (!st?.drag) return;
    const x = canvasX(e);
    if (!st.drag.moved && Math.abs(x - st.drag.x0) < 4) return;
    st.drag.moved = true;
    const t = x2t(x);
    st.selStart = Math.min(st.drag.t0, t);
    st.selEnd = Math.max(st.drag.t0, t);
    updateSelectionInputs();
    draw();
  });

  const endDrag = () => {
    if (!st?.drag) return;
    const { moved, t0 } = st.drag;
    st.drag = null;
    if (!moved) seek(t0); // clique simples: posiciona a reprodução
  };
  ui.canvas.addEventListener('pointerup', endDrag);
  ui.canvas.addEventListener('pointercancel', () => { if (st) st.drag = null; });

  // ---------- reprodução ----------

  function seek(t) {
    st.stopAt = null;
    ui.audio.currentTime = t;
    updatePlayhead(false);
  }

  function play() {
    ui.audio.play().catch((err) => setStatus(ui.status, `Não foi possível tocar: ${err.message}`, 'error'));
  }

  function togglePlay() {
    if (!st?.duration) return;
    if (ui.audio.paused) {
      st.stopAt = null;
      play();
    } else {
      ui.audio.pause();
    }
  }

  function playRange(start, end) {
    st.stopAt = end;
    ui.audio.currentTime = start;
    play();
  }

  function tick() {
    if (!st) return;
    if (st.stopAt !== null && ui.audio.currentTime >= st.stopAt) {
      ui.audio.pause(); // para no fim do trecho (precisão de ~1 quadro de tela)
      st.stopAt = null;
    }
    updatePlayhead(true);
    st.raf = requestAnimationFrame(tick);
  }

  ui.audio.addEventListener('play', () => {
    ui.play.textContent = '⏸ Pausar';
    if (!st) return;
    cancelAnimationFrame(st.raf);
    st.raf = requestAnimationFrame(tick);
  });
  const onStopped = () => {
    ui.play.textContent = '▶ Tocar';
    if (!st) return;
    cancelAnimationFrame(st.raf);
    updatePlayhead(false);
  };
  ui.audio.addEventListener('pause', onStopped);
  ui.audio.addEventListener('ended', onStopped);

  ui.play.addEventListener('click', togglePlay);
  ui.playSel.addEventListener('click', () => { if (hasSelection()) playRange(st.selStart, st.selEnd); });

  ui.dialog.addEventListener('keydown', (e) => {
    if (e.code !== 'Space' || e.target instanceof HTMLInputElement) return;
    e.preventDefault();
    togglePlay();
  });

  // ---------- seleção / novo trecho ----------

  function updateSelectionInputs() {
    ui.selStart.value = st && st.selStart !== null ? formatTime(st.selStart) : '';
    ui.selEnd.value = st && st.selEnd !== null ? formatTime(st.selEnd) : '';
    ui.selStart.classList.remove('invalid');
    ui.selEnd.classList.remove('invalid');
    ui.playSel.disabled = !hasSelection();
  }

  function onSelectionTyped() {
    const start = parseTime(ui.selStart.value);
    const end = parseTime(ui.selEnd.value);
    const badStart = Number.isNaN(start) || (start !== null && start > st.duration);
    const badEnd = Number.isNaN(end) || (end !== null && end > st.duration + 0.0005)
      || (!badStart && start !== null && end !== null && end <= start);
    ui.selStart.classList.toggle('invalid', badStart);
    ui.selEnd.classList.toggle('invalid', badEnd);
    if (!badStart) st.selStart = start;
    if (!badEnd) st.selEnd = end === null ? null : Math.min(end, st.duration);
    ui.playSel.disabled = !hasSelection();
    draw();
  }
  ui.selStart.addEventListener('change', onSelectionTyped);
  ui.selEnd.addEventListener('change', onSelectionTyped);

  ui.markStart.addEventListener('click', () => {
    if (!st?.duration) return;
    st.selStart = ui.audio.currentTime;
    if (st.selEnd !== null && st.selEnd <= st.selStart) st.selEnd = null;
    updateSelectionInputs();
    draw();
  });

  ui.markEnd.addEventListener('click', () => {
    if (!st?.duration) return;
    st.selEnd = ui.audio.currentTime;
    if (st.selStart !== null && st.selStart >= st.selEnd) st.selStart = null;
    updateSelectionInputs();
    draw();
  });

  function defaultName() {
    const used = new Set(st.segments.map((s) => s.name.trim().toLowerCase()));
    for (let n = 1; ; n++) {
      const candidate = `${st.baseName}_trecho${n}`;
      if (!used.has(candidate.toLowerCase())) return candidate;
    }
  }

  function addSegment() {
    if (!st?.duration) return;
    if (!hasSelection()) {
      setStatus(ui.status,
        'Defina o início e o fim do trecho: arraste sobre a forma de onda ou use “Marcar aqui”.', 'error');
      return;
    }
    const name = ui.selName.value.trim() || defaultName();
    st.segments.push({ id: nextSegId++, name, start: st.selStart, end: st.selEnd });
    st.segments.sort((a, b) => a.start - b.start);
    st.selStart = null;
    st.selEnd = null;
    ui.selName.value = '';
    ui.selName.placeholder = defaultName();
    updateSelectionInputs();
    renderSegments();
    draw();
    setStatus(ui.status, `Trecho “${name}” adicionado.`, 'ok');
  }
  ui.add.addEventListener('click', addSegment);
  ui.selName.addEventListener('keydown', (e) => { if (e.key === 'Enter') addSegment(); });

  ui.split.addEventListener('click', () => {
    if (!st?.duration) return;
    const n = Number.parseInt(ui.parts.value, 10);
    if (!(n >= 2 && n <= 200)) {
      ui.parts.classList.add('invalid');
      setStatus(ui.status, 'Informe um número de partes entre 2 e 200.', 'error');
      return;
    }
    ui.parts.classList.remove('invalid');
    const replaced = st.segments.length > 0;
    const len = st.duration / n;
    st.segments = Array.from({ length: n }, (_, i) => ({
      id: nextSegId++,
      name: `${st.baseName}_parte${i + 1}`,
      start: i * len,
      end: i === n - 1 ? st.duration : (i + 1) * len,
    }));
    ui.selName.placeholder = defaultName();
    renderSegments();
    draw();
    setStatus(ui.status,
      `Áudio dividido em ${n} partes${replaced ? ' (os trechos anteriores foram substituídos)' : ''}. `
      + 'Renomeie ou ajuste cada parte na lista abaixo.', 'ok');
  });

  ui.clear.addEventListener('click', () => {
    if (!st) return;
    st.segments = [];
    ui.selName.placeholder = defaultName();
    renderSegments();
    draw();
    setStatus(ui.status, '');
  });

  // ---------- lista de trechos ----------

  function timeInput(value, onValid) {
    const input = document.createElement('input');
    input.className = 'time-input';
    input.autocomplete = 'off';
    input.value = formatTime(value);
    input.addEventListener('change', () => {
      const t = parseTime(input.value);
      if (t === null || Number.isNaN(t) || !onValid(t)) {
        input.classList.add('invalid');
        return;
      }
      st.segments.sort((a, b) => a.start - b.start);
      renderSegments();
      draw();
    });
    return input;
  }

  function renderSegments() {
    const segments = st ? st.segments : [];
    ui.segBody.replaceChildren(...segments.map((seg, i) => {
      const tr = document.createElement('tr');

      const indexTd = document.createElement('td');
      const index = document.createElement('div');
      index.className = 'seg-index';
      const swatch = document.createElement('span');
      swatch.className = 'swatch';
      swatch.style.background = colorOf(i);
      index.append(swatch, String(i + 1));
      indexTd.append(index);

      const nameTd = document.createElement('td');
      const name = document.createElement('input');
      name.className = 'seg-name';
      name.autocomplete = 'off';
      name.value = seg.name;
      name.title = 'Nome do arquivo (será salvo como .mp3)';
      name.addEventListener('input', () => {
        seg.name = name.value;
        name.classList.toggle('invalid', !name.value.trim());
        draw();
      });
      nameTd.append(name);

      const startTd = document.createElement('td');
      startTd.append(timeInput(seg.start, (t) => {
        if (t >= seg.end) return false;
        seg.start = t;
        return true;
      }));

      const endTd = document.createElement('td');
      endTd.append(timeInput(seg.end, (t) => {
        if (t <= seg.start || t > st.duration + 0.0005) return false;
        seg.end = Math.min(t, st.duration);
        return true;
      }));

      const durTd = document.createElement('td');
      durTd.className = 'num';
      durTd.textContent = formatTime(seg.end - seg.start);

      const actionsTd = document.createElement('td');
      const actions = document.createElement('div');
      actions.className = 'actions';
      actions.append(
        makeButton('▶ Ouvir', () => playRange(seg.start, seg.end)),
        makeButton('Remover', () => {
          st.segments = st.segments.filter((s) => s.id !== seg.id);
          ui.selName.placeholder = defaultName();
          renderSegments();
          draw();
        }, 'btn ghost small'),
      );
      actionsTd.append(actions);

      tr.append(indexTd, nameTd, startTd, endTd, durTd, actionsTd);
      return tr;
    }));

    ui.empty.hidden = segments.length > 0;
    ui.save.disabled = segments.length === 0;
    ui.save.textContent = segments.length === 0
      ? 'Salvar trechos'
      : `Salvar ${segments.length} ${segments.length === 1 ? 'trecho' : 'trechos'}`;
  }

  // ---------- salvar ----------

  ui.save.addEventListener('click', async () => {
    if (!st || st.segments.length === 0) return;
    const unnamed = st.segments.findIndex((s) => !s.name.trim());
    if (unnamed >= 0) {
      setStatus(ui.status, `Dê um nome ao trecho ${unnamed + 1}.`, 'error');
      return;
    }

    const file = st.file;
    ui.save.disabled = true;
    setStatus(ui.status, `Salvando ${st.segments.length} trecho(s)…`, 'busy');
    try {
      const result = await api('/api/files/cut', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          name: file.name,
          segments: st.segments.map((s) => ({ name: s.name.trim(), start: s.start, end: s.end })),
        }),
      });
      if (st?.file === file) {
        setStatus(ui.status,
          `${result.files.length} arquivo(s) criado(s) na pasta: ${result.files.join(', ')}`, 'ok');
      }
      loadFiles();
    } catch (err) {
      if (st?.file === file) setStatus(ui.status, err.message, 'error');
    } finally {
      if (st?.file === file) ui.save.disabled = st.segments.length === 0;
    }
  });

  return { open };
})();
