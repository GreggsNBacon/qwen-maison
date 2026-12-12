/* maison chat page. Talks to the C# ChatLink with JSON messages (see src/Services/Chat/ChatLink.cs).
   Every piece of dynamic text goes in through textContent; model replies go through DOMPurify. */
(function () {
  'use strict';
  var MODE = window.MAISON_MODE || 'webview';
  var $ = function (id) { return document.getElementById(id); };
  var MAX_FILES = 5, MAX_FILE = 20 * 1024 * 1024, MAX_TOTAL = 22 * 1024 * 1024;   // 22 MB raw is about 29 MB as base64, under the 30 MB message cap
  var NOT_RUNNING = "The AI engine isn't running. Open Advanced → Dashboard and press Start.";

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  // ------------------------------------------------------------------ transport
  var send = function () {};
  var helloDone = false;
  if (MODE === 'webview') {
    send = function (m) { window.chrome.webview.postMessage(m); };
    window.chrome.webview.addEventListener('message', function (e) { handle(e.data); });
  } else {
    var ws = null, attempt = 0, delays = [1000, 2000, 5000];
    var connect = function () {
      ws = new WebSocket(location.origin.replace(/^http/, 'ws') + '/ws/chat');
      ws.onopen = function () { attempt = 0; $('conn').hidden = true; hello(); };
      ws.onmessage = function (e) { try { handle(JSON.parse(e.data)); } catch (x) { window.__errs.push(String(x)); } };
      ws.onclose = function () {
        $('conn').hidden = false;
        setTimeout(connect, delays[Math.min(attempt++, delays.length - 1)]);
      };
    };
    send = function (m) { if (ws && ws.readyState === 1) ws.send(JSON.stringify(m)); };
    $('pc-link').hidden = false;
    connect();
  }
  function hello() {
    send({ t: 'hello' });
    if (cur && cur.id) send({ t: 'open', id: cur.id });
  }

  // ------------------------------------------------------------------ state
  var cur = null;          // the open conversation: { id, title, messages: [...] }
  var busy = false;
  var sending = false;     // a message is on its way to the host
  var status = null;       // { pill, footer, ready, warning }
  var transient = [];      // notes that aren't saved with the chat: { id, text, kind }
  var pending = [];        // files waiting to be sent: { name, file, url, isImage }
  var els = {};            // message id -> its element
  var thumbs = {};         // "convId/file" -> data URL
  var thumbAsked = {};
  var items = [];          // conversation list
  var query = '';
  var railOpen = false;
  var lastSent = null;
  var ctxTarget = null;

  // ------------------------------------------------------------------ markdown
  if (window.DOMPurify) {
    DOMPurify.addHook('afterSanitizeAttributes', function (n) {
      if (n.tagName === 'A') { n.setAttribute('target', '_blank'); n.setAttribute('rel', 'noopener noreferrer'); }
    });
  }
  function renderMarkdown(text) {
    var html;
    try { html = marked.parse(text || '', { gfm: true, breaks: true }); }
    catch (e) { return document.createTextNode(text || ''); }
    var clean = DOMPurify.sanitize(html, {
      USE_PROFILES: { html: true },
      FORBID_TAGS: ['img', 'style', 'form', 'input', 'textarea', 'select', 'button', 'iframe', 'video', 'audio', 'source'],
      FORBID_ATTR: ['style'],
      RETURN_DOM_FRAGMENT: true
    });
    return clean;
  }
  function copyText(text, btn) {
    var done = function () { var old = btn.textContent; btn.textContent = 'Copied'; setTimeout(function () { btn.textContent = old; }, 1200); };
    var fallback = function () {
      var t = document.createElement('textarea');
      t.value = text; t.style.position = 'fixed'; t.style.opacity = '0';
      document.body.appendChild(t); t.select();
      try { document.execCommand('copy'); done(); } catch (e) {}
      document.body.removeChild(t);
    };
    if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(done, fallback);
    else fallback();
  }
  function decorateCode(root) {
    var pres = root.querySelectorAll('pre');
    for (var i = 0; i < pres.length; i++) {
      var pre = pres[i];
      var wrap = el('div', 'codewrap');
      pre.parentNode.insertBefore(wrap, pre);
      wrap.appendChild(pre);
      var b = el('button', 'copy', 'Copy');
      b.type = 'button';
      (function (p, btn) { btn.addEventListener('click', function () { copyText(p.textContent, btn); }); })(pre, b);
      wrap.appendChild(b);
    }
  }

  // ------------------------------------------------------------------ messages
  function nearBottom() { var s = $('scroll'); return s.scrollHeight - s.scrollTop - s.clientHeight < 90; }
  function toBottom() { var s = $('scroll'); s.scrollTop = s.scrollHeight; }

  function isLastAssistant(m) {
    if (!cur) return false;
    for (var i = cur.messages.length - 1; i >= 0; i--) {
      var x = cur.messages[i];
      if (x.role === 'assistant') return x === m;
    }
    return false;
  }

  function thumbKey(a) { return cur.id + '/' + a.file; }
  function setThumb(img, a) {
    var k = thumbKey(a);
    img.dataset.key = k;
    if (thumbs[k]) { img.src = thumbs[k]; return; }
    if (!thumbAsked[k]) { thumbAsked[k] = true; send({ t: 'file', id: cur.id, file: a.file }); }
  }

  function buildUser(m) {
    var w = el('div', 'msg user');
    if (m.attachments && m.attachments.length) {
      var row = el('div', 'atts');
      m.attachments.forEach(function (a) {
        if (a.kind === 'image' && a.file) {
          var box = el('div', 'att img');
          var img = el('img'); img.alt = a.name; img.title = a.name;
          setThumb(img, a);
          box.appendChild(img); row.appendChild(box);
        } else if (a.kind === 'link') {
          row.appendChild(el('div', 'att', '📄 Read: ' + a.name));
        } else {
          row.appendChild(el('div', 'att', '📄 ' + a.name + (a.pages > 0 ? ' · ' + a.pages + (a.pages === 1 ? ' page' : ' pages') : '')));
        }
      });
      w.appendChild(row);
    }
    w.appendChild(el('div', 'bubble', m.text));
    return w;
  }

  function buildAi(m) {
    var w = el('div', 'msg ai');
    var body = el('div', 'ai-body');
    var think = el('details', 'think');
    think.appendChild(el('summary', null, 'Thinking…'));
    think.appendChild(el('div', 'tt'));
    think.hidden = true;
    var md = el('div', 'md');
    var tail = el('div');
    body.appendChild(think); body.appendChild(md); body.appendChild(tail);
    w.appendChild(body);
    w._parts = { think: think, md: md, tail: tail };
    fillAi(w, m);
    return w;
  }

  function fillAi(w, m) {
    var p = w._parts;
    if (m.thinking) { p.think.hidden = false; p.think.lastChild.textContent = m.thinking; } else p.think.hidden = true;
    var streaming = busy && isLastAssistant(m) && !m.stopped && !m.error;
    p.md.textContent = '';
    p.md.classList.toggle('typing', streaming && !m.text);
    if (m.text) { p.md.appendChild(renderMarkdown(m.text)); decorateCode(p.md); }
    p.tail.textContent = '';
    p.tail.className = '';
    if (m.stopped) { p.tail.className = 'tail'; p.tail.textContent = '(stopped)'; }
    if (m.error) {
      p.tail.className = 'err';
      p.tail.appendChild(el('span', null, 'Something went wrong: ' + m.error + '. Your message is saved; press ↻ to try again.'));
      if (isLastAssistant(m) && !busy) p.tail.appendChild(retryButton());
    }
  }

  function retryButton() {
    var b = el('button', 'retry', '↻');
    b.type = 'button'; b.title = 'Try again';
    b.addEventListener('click', function () { if (cur) send({ t: 'retry', id: cur.id }); });
    return b;
  }

  function buildNote(m) { return el('div', 'note', m.text); }

  function renderAll() {
    var msgs = $('msgs');
    msgs.textContent = '';
    els = {};
    if (cur) {
      cur.messages.forEach(function (m) {
        var node = m.role === 'user' ? buildUser(m) : m.role === 'assistant' ? buildAi(m) : buildNote(m);
        els[m.id] = node;
        msgs.appendChild(node);
      });
    }
    renderTransient();
    var empty = !cur || cur.messages.length === 0;
    $('empty').hidden = !(empty && !sending);
    updateComposer();
    toBottom();
  }

  function renderTransient() {
    var msgs = $('msgs');
    var old = msgs.querySelectorAll('.note.tr');
    for (var i = 0; i < old.length; i++) old[i].remove();
    transient.forEach(function (n) {
      var d = el('div', 'note tr' + (n.kind === 'error' ? ' bad' : ''));
      d.appendChild(el('span', null, n.text));
      if (n.kind === 'error') { d.appendChild(retryButton()); }
      if (n.kind === 'water' || n.kind === 'info' || n.kind === 'error') {
        var x = el('button', 'x', '✕');
        x.type = 'button'; x.title = 'Dismiss';
        x.addEventListener('click', function () { transient = transient.filter(function (t) { return t !== n; }); d.remove(); });
        d.appendChild(x);
      }
      msgs.appendChild(d);
    });
  }

  function addTransient(text, kind) {
    var stick = nearBottom();
    transient.push({ text: text, kind: kind });
    renderTransient();
    if (stick) toBottom();
  }

  var rafPending = {};
  function scheduleFill(m) {
    if (rafPending[m.id]) return;
    rafPending[m.id] = true;
    requestAnimationFrame(function () {
      rafPending[m.id] = false;
      var node = els[m.id];
      if (!node || node.className.indexOf('ai') < 0) return;
      var stick = nearBottom();
      fillAi(node, m);
      if (stick) toBottom();
    });
  }

  // ------------------------------------------------------------------ side panel
  function applyRail(open, animate) {
    railOpen = !!open;
    var r = $('rail');
    if (!animate) r.classList.add('no-anim');
    r.classList.toggle('open', railOpen);
    $('btn-menu').title = railOpen ? 'Hide chats' : 'Show chats';
    $('btn-menu').setAttribute('aria-label', $('btn-menu').title);
    if (!animate) { void r.offsetWidth; r.classList.remove('no-anim'); }
  }
  function toggleRail() { applyRail(!railOpen, true); send({ t: 'sidebar', open: railOpen }); return railOpen; }

  function dayStart(d) { return new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime(); }
  function renderList() {
    var box = $('list');
    box.textContent = '';
    if (!items.length) { box.appendChild(el('div', 'none', query ? 'No chats found' : 'No chats yet')); return; }
    var today = dayStart(new Date());
    var groups = [['Today', []], ['Last week', []], ['Older', []]];
    items.forEach(function (it) {
      var t = dayStart(new Date(it.updated));
      (t >= today ? groups[0][1] : today - t <= 7 * 86400000 ? groups[1][1] : groups[2][1]).push(it);
    });
    groups.forEach(function (g) {
      if (!g[1].length) return;
      box.appendChild(el('div', 'grp', g[0]));
      g[1].forEach(function (it) {
        var b = el('button', 'item' + (cur && cur.id === it.id ? ' on' : ''), it.title);
        b.type = 'button'; b.title = it.title; b.dataset.id = it.id;
        b.addEventListener('click', function () { if (!cur || cur.id !== it.id) openConv(it.id); if (window.innerWidth <= 640) toggleRail(); });
        b.addEventListener('contextmenu', function (e) { e.preventDefault(); showMenu(it, e.clientX, e.clientY); });
        var timer = null;
        b.addEventListener('touchstart', function (e) {
          var t = e.touches[0];
          timer = setTimeout(function () { timer = null; showMenu(it, t.clientX, t.clientY); }, 500);
        }, { passive: true });
        ['touchend', 'touchmove', 'touchcancel'].forEach(function (n) { b.addEventListener(n, function () { if (timer) { clearTimeout(timer); timer = null; } }, { passive: true }); });
        box.appendChild(b);
      });
    });
  }
  function openConv(id) { transient = []; send({ t: 'open', id: id }); }

  function showMenu(it, x, y) {
    ctxTarget = it;
    var m = $('ctx');
    m.hidden = false;
    m.style.left = Math.max(4, Math.min(x, window.innerWidth - 140)) + 'px';
    m.style.top = Math.max(4, Math.min(y, window.innerHeight - 90)) + 'px';
  }
  function hideMenu() { $('ctx').hidden = true; }

  // ------------------------------------------------------------------ dialogs
  function dialog(text, opts) {
    return new Promise(function (resolve) {
      var m = $('modal'), inp = $('dlg-input'), ok = $('dlg-ok'), cancel = $('dlg-cancel');
      $('dlg-text').textContent = text;
      inp.hidden = !opts.input;
      inp.value = opts.value || '';
      ok.textContent = opts.ok || 'OK';
      ok.className = opts.danger ? 'danger' : 'primary';
      m.hidden = false;
      (opts.input ? inp : ok).focus();
      if (opts.input) inp.select();
      var finish = function (v) {
        m.hidden = true;
        ok.onclick = cancel.onclick = inp.onkeydown = m.onclick = null;
        resolve(v);
      };
      ok.onclick = function () { finish(opts.input ? inp.value : true); };
      cancel.onclick = function () { finish(null); };
      m.onclick = function (e) { if (e.target === m) finish(null); };
      inp.onkeydown = function (e) { if (e.key === 'Enter') { e.preventDefault(); finish(inp.value); } else if (e.key === 'Escape') finish(null); };
    });
  }
  $('ctx').addEventListener('click', function (e) {
    var act = e.target.dataset && e.target.dataset.act;
    var it = ctxTarget;
    hideMenu();
    if (!act || !it) return;
    if (act === 'rename') {
      dialog('Rename chat', { input: true, value: it.title, ok: 'Rename' }).then(function (v) {
        if (v && v.trim()) send({ t: 'rename', id: it.id, title: v.trim() });
      });
    } else {
      dialog('Delete "' + it.title + '"? This can\'t be undone.', { ok: 'Delete', danger: true }).then(function (v) {
        if (v) send({ t: 'delete', id: it.id });
      });
    }
  });
  document.addEventListener('click', function (e) { if (!$('ctx').contains(e.target)) hideMenu(); });
  window.addEventListener('blur', hideMenu);

  // ------------------------------------------------------------------ composer
  function updateComposer() {
    var ready = !status || status.ready;
    var inp = $('input'), btn = $('btn-send');
    inp.disabled = !ready;
    inp.placeholder = 'Message maison';   // when not ready, the line above says why
    $('btn-attach').disabled = !ready;
    $('not-ready').hidden = ready;
    $('not-ready').textContent = ready ? '' : NOT_RUNNING;
    btn.classList.toggle('stop', busy);
    btn.textContent = busy ? '■' : '➤';
    btn.title = busy ? 'Stop' : 'Send';
    btn.setAttribute('aria-label', btn.title);
    btn.disabled = busy ? false : (!ready || (!inp.value.trim() && !pending.length));
  }
  function autoGrow() {
    var t = $('input');
    t.style.height = 'auto';
    var line = parseFloat(getComputedStyle(t).lineHeight) || 22;
    t.style.height = Math.min(t.scrollHeight, line * 6 + 14) + 'px';
  }

  function renderChips() {
    var box = $('chips');
    box.textContent = '';
    pending.forEach(function (p) {
      var c = el('div', 'chip');
      if (p.isImage) { var im = el('img'); im.src = p.url; im.alt = ''; c.appendChild(im); }
      c.appendChild(el('span', null, p.name));
      var x = el('button', null, '✕');
      x.type = 'button'; x.title = 'Remove ' + p.name;
      x.addEventListener('click', function () {
        pending = pending.filter(function (q) { return q !== p; });
        if (p.url) URL.revokeObjectURL(p.url);
        renderChips(); updateComposer();
      });
      c.appendChild(x);
      box.appendChild(c);
    });
  }
  function addFiles(list) {
    var arr = Array.prototype.slice.call(list || []);
    arr.forEach(function (f) {
      if (pending.length >= MAX_FILES) { addTransient('You can attach up to ' + MAX_FILES + ' files at a time.', 'info'); return; }
      if (f.size > MAX_FILE) { addTransient(f.name + ' is bigger than 20 MB, which is too big to attach.', 'info'); return; }
      var total = pending.reduce(function (s, p) { return s + p.file.size; }, 0) + f.size;
      if (total > MAX_TOTAL) { addTransient('Those files are too big to send together. Try fewer or smaller files.', 'info'); return; }
      var isImage = /^image\//.test(f.type);
      pending.push({ name: f.name || 'file', file: f, isImage: isImage, url: isImage ? URL.createObjectURL(f) : null });
    });
    renderChips(); updateComposer();
  }
  function toBase64(file) {
    return new Promise(function (resolve, reject) {
      var r = new FileReader();
      r.onload = function () { var s = String(r.result); resolve(s.slice(s.indexOf(',') + 1)); };
      r.onerror = function () { reject(r.error); };
      r.readAsDataURL(file);
    });
  }

  async function submit() {
    if (busy || (status && !status.ready)) return;
    var inp = $('input');
    var text = inp.value.trim();
    if (!text && !pending.length) return;
    var files;
    try {
      files = await Promise.all(pending.map(function (p) { return toBase64(p.file).then(function (d) { return { name: p.name, data: d }; }); }));
    } catch (e) { addTransient("I couldn't read one of the files.", 'info'); return; }
    lastSent = { text: inp.value, pending: pending };
    inp.value = '';
    pending = [];
    renderChips();
    autoGrow();
    transient = [];
    busy = true; sending = true;
    $('empty').hidden = true;
    send({ t: 'send', id: cur ? cur.id : '', text: text, files: files });
    updateComposer();
    toBottom();
  }

  $('btn-send').addEventListener('click', function () {
    if (busy) { if (cur) send({ t: 'stop', id: cur.id }); } else submit();
  });
  $('input').addEventListener('input', function () { autoGrow(); updateComposer(); });
  $('input').addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); submit(); }
  });
  $('btn-attach').addEventListener('click', function () { $('file').click(); });
  $('file').addEventListener('change', function (e) { addFiles(e.target.files); e.target.value = ''; });
  $('btn-new').addEventListener('click', function () { transient = []; send({ t: 'new' }); $('input').focus(); });
  $('btn-menu').addEventListener('click', toggleRail);
  $('scrim').addEventListener('click', toggleRail);
  $('btn-mic').addEventListener('click', function () { if (window.maisonVoice) window.maisonVoice.toggle(); });
  $('water-info').addEventListener('click', function (e) { e.stopPropagation(); var p = $('water-pop'); p.hidden = !p.hidden; });
  document.addEventListener('click', function () { $('water-pop').hidden = true; });

  var searchTimer = null;
  $('search').addEventListener('input', function () {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(function () { query = $('search').value.trim(); send({ t: 'list', q: query }); }, 250);
  });

  document.querySelectorAll('.card').forEach(function (c) {
    c.addEventListener('click', function () {
      var inp = $('input');
      switch (c.dataset.card) {
        case 'write': inp.value = 'Help me write '; break;
        case 'decide': inp.value = 'Help me decide between '; break;
        case 'doc': $('file').click(); return;
        case 'photo': $('file').click(); return;
      }
      inp.focus(); inp.setSelectionRange(inp.value.length, inp.value.length);
      autoGrow(); updateComposer();
    });
  });

  // drag and drop, paste
  var dragDepth = 0;
  window.addEventListener('dragenter', function (e) { if (hasFiles(e)) { e.preventDefault(); dragDepth++; $('composer').classList.add('drop'); } });
  window.addEventListener('dragover', function (e) { if (hasFiles(e)) e.preventDefault(); });
  window.addEventListener('dragleave', function () { if (--dragDepth <= 0) { dragDepth = 0; $('composer').classList.remove('drop'); } });
  window.addEventListener('drop', function (e) {
    if (!hasFiles(e)) return;
    e.preventDefault(); dragDepth = 0; $('composer').classList.remove('drop');
    if (!status || status.ready) addFiles(e.dataTransfer.files);
  });
  function hasFiles(e) { return e.dataTransfer && Array.prototype.indexOf.call(e.dataTransfer.types || [], 'Files') >= 0; }
  document.addEventListener('paste', function (e) {
    var cd = e.clipboardData;
    if (!cd || !cd.items) return;
    var files = [];
    for (var i = 0; i < cd.items.length; i++) {
      var it = cd.items[i];
      if (it.kind === 'file') {
        var f = it.getAsFile();
        if (f) {
          if (!f.name || /^image\.(png|jpe?g)$/i.test(f.name)) {
            var ext = (f.type.split('/')[1] || 'png').replace('jpeg', 'jpg');
            var d = new Date(), p2 = function (n) { return (n < 10 ? '0' : '') + n; };
            f = new File([f], 'screenshot-' + d.getFullYear() + p2(d.getMonth() + 1) + p2(d.getDate()) + '-' + p2(d.getHours()) + p2(d.getMinutes()) + p2(d.getSeconds()) + '.' + ext, { type: f.type });
          }
          files.push(f);
        }
      }
    }
    if (files.length) { e.preventDefault(); if (!status || status.ready) addFiles(files); }
  });

  // ------------------------------------------------------------------ host messages
  function applyTheme(m) {
    var root = document.documentElement.style;
    var hex = /^#[0-9a-fA-F]{6}$/.test(m.accent || '') ? m.accent : '#8B6CFF';
    root.setProperty('--accent', hex);
    root.setProperty('--accent-soft', hex + '33');
    var r = parseInt(hex.slice(1, 3), 16), g = parseInt(hex.slice(3, 5), 16), b = parseInt(hex.slice(5, 7), 16);
    root.setProperty('--on-accent', (0.299 * r + 0.587 * g + 0.114 * b) > 165 ? '#1a1a1a' : '#ffffff');
    root.setProperty('--fs', m.textSize === 'small' ? '13px' : m.textSize === 'large' ? '17px' : '15px');
    autoGrow();
  }
  function applyStatus(m) {
    status = m;
    $('pill').textContent = m.pill || '';
    $('pill').classList.toggle('bad', !m.ready);
    $('footer').textContent = m.footer || '';
    $('banner').hidden = !m.warning;
    $('banner').textContent = m.warning || '';
    updateComposer();
  }
  function findMsg(id) {
    if (!cur) return null;
    for (var i = 0; i < cur.messages.length; i++) if (cur.messages[i].id === id) return cur.messages[i];
    return null;
  }
  function hasNote(text) { return !!cur && cur.messages.some(function (x) { return x.role === 'note' && x.text === text; }); }

  function handle(m) {
    switch (m.t) {
      case 'theme': applyTheme(m); break;
      case 'status': applyStatus(m); break;
      case 'sidebar': applyRail(m.open, helloDone); helloDone = true; break;
      case 'list':
        items = m.items || [];
        renderList();
        // The open chat was deleted somewhere (not just filtered out by a search)
        if (!query && cur && cur.messages.length && !busy && !items.some(function (i) { return i.id === cur.id; })) { cur = null; transient = []; renderAll(); renderList(); }
        break;
      case 'conv':
        var starting = sending && !m.conv.messages.length;   // the host opened a new chat for the message we just sent
        cur = m.conv;
        busy = !!m.busy || starting;
        sending = starting;
        if (!m.busy) transient = transient.filter(function (t) { return t.kind === 'info'; });
        renderAll();
        renderList();
        break;
      case 'delta': {
        if (!cur || cur.id !== m.id) break;
        var msg = findMsg(m.msgId);
        if (!msg) break;
        if (m.text != null) {
          var have = (msg.text || '').length, off = m.offset || 0;
          if (off + m.text.length > have) msg.text = (msg.text || '') + m.text.slice(Math.max(0, have - off));
        }
        if (m.thinking != null) {
          var hv = (msg.thinking || '').length, o2 = m.thinkingOffset || 0;
          if (o2 + m.thinking.length > hv) msg.thinking = (msg.thinking || '') + m.thinking.slice(Math.max(0, hv - o2));
        }
        scheduleFill(msg);
        break;
      }
      case 'busy':
        if (!cur || cur.id !== m.id) break;
        busy = !!m.on;
        if (!busy) sending = false;
        updateComposer();
        if (!busy) cur.messages.forEach(function (x) { if (x.role === 'assistant') scheduleFill(x); });
        break;
      case 'note':
        if (!cur || cur.id !== m.id) break;
        if ((m.kind === 'trim' || m.kind === 'doc') && hasNote(m.text)) break;   // already shown from the saved chat
        if (m.kind === 'error') {
          var last = cur.messages[cur.messages.length - 1];
          if (last && last.error) break;   // shown under the reply
        }
        addTransient(m.text, m.kind);
        break;
      case 'water':
        $('water').textContent = m.text || '';
        if (m.info) { $('water-pop').textContent = m.info; $('water-info').title = m.info; }
        break;
      case 'refused':
        busy = false; sending = false;
        if (lastSent && !$('input').value && !pending.length) {
          $('input').value = lastSent.text; pending = lastSent.pending; renderChips(); autoGrow();
        }
        lastSent = null;
        if (cur && !cur.messages.length) renderAll(); else updateComposer();
        addTransient(m.text, 'info');
        break;
      case 'voice':
        if (window.maisonVoice && window.maisonVoice.onHost) { window.maisonVoice.onHost(m); break; }
        if (m.state === 'text' && m.text) { var inp = $('input'); inp.value = (inp.value ? inp.value + ' ' : '') + m.text; autoGrow(); updateComposer(); }
        else if (m.state === 'error') addTransient(m.text || 'Voice input failed.', 'info');
        break;
      case 'file':
        thumbs[m.id + '/' + m.file] = 'data:' + m.mime + ';base64,' + m.data;
        document.querySelectorAll('img[data-key]').forEach(function (im) { if (im.dataset.key === m.id + '/' + m.file) im.src = thumbs[im.dataset.key]; });
        break;
    }
  }

  // ------------------------------------------------------------------ voice
  // Records, downsamples to 16 kHz mono WAV here, and sends it to the PC for local speech recognition.
  (function () {
    var NO_MIC = "This browser won't let maison use the microphone here." +
      (MODE === 'ws' ? ' Phones only allow it on a trusted (HTTPS) address; see Settings \u2192 Web portal \u2192 HTTPS certificate.' : '');
    var rec = null, starting = false, note = null;
    var btn = $('btn-mic');

    function say(text) { $('foot-voice').textContent = text || ''; $('foot-voice').hidden = !text; }

    function wav(chunks, rate) {
      var n = chunks.reduce(function (a, c) { return a + c.length; }, 0), all = new Float32Array(n), at = 0;
      chunks.forEach(function (c) { all.set(c, at); at += c.length; });
      var step = rate / 16000, out = Math.floor(n / step), view = new DataView(new ArrayBuffer(44 + out * 2));
      function str(o, t) { for (var i = 0; i < t.length; i++) view.setUint8(o + i, t.charCodeAt(i)); }
      str(0, 'RIFF'); view.setUint32(4, 36 + out * 2, true); str(8, 'WAVEfmt '); view.setUint32(16, 16, true);
      view.setUint16(20, 1, true); view.setUint16(22, 1, true); view.setUint32(24, 16000, true); view.setUint32(28, 32000, true);
      view.setUint16(32, 2, true); view.setUint16(34, 16, true); str(36, 'data'); view.setUint32(40, out * 2, true);
      for (var i = 0; i < out; i++) {   // average the source samples that fall into each 16 kHz sample
        var from = Math.floor(i * step), to = Math.min(n, Math.floor((i + 1) * step)), sum = 0;
        for (var j = from; j < to; j++) sum += all[j];
        var v = Math.max(-1, Math.min(1, to > from ? sum / (to - from) : all[from] || 0));
        view.setInt16(44 + i * 2, v < 0 ? v * 0x8000 : v * 0x7fff, true);
      }
      var bytes = new Uint8Array(view.buffer), bin = '';
      for (var k = 0; k < bytes.length; k += 0x8000) bin += String.fromCharCode.apply(null, bytes.subarray(k, k + 0x8000));
      return btoa(bin);
    }

    function stop() {
      if (!rec) return;
      var r = rec; rec = null;
      clearTimeout(r.cap);
      r.node.disconnect(); r.source.disconnect();
      r.stream.getTracks().forEach(function (t) { t.stop(); });
      var rate = r.ctx.sampleRate;
      r.ctx.close();
      btn.classList.remove('rec'); btn.title = 'Speak';
      if (!r.chunks.length) { say(''); return; }
      say('Writing down what you said\u2026');
      send({ t: 'voice', wav: wav(r.chunks, rate) });
    }

    function start() {
      if (starting) return;
      if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { addTransient(NO_MIC, 'info'); return; }
      starting = true;
      navigator.mediaDevices.getUserMedia({ audio: true }).then(function (stream) {
        starting = false;
        var ctx = new (window.AudioContext || window.webkitAudioContext)();
        var source = ctx.createMediaStreamSource(stream), node = ctx.createScriptProcessor(4096, 1, 1), chunks = [];
        node.onaudioprocess = function (e) { chunks.push(new Float32Array(e.inputBuffer.getChannelData(0))); };
        source.connect(node); node.connect(ctx.destination);
        rec = { stream: stream, ctx: ctx, source: source, node: node, chunks: chunks, cap: setTimeout(stop, 120000) };
        btn.classList.add('rec'); btn.title = 'Stop';
        say('Listening\u2026 tap the microphone again when you\u2019re done.');
      }).catch(function () { starting = false; addTransient(NO_MIC, 'info'); });
    }

    window.maisonVoice = {
      toggle: function () { if (rec) stop(); else start(); },
      onHost: function (m) {
        if (m.state === 'downloading') { say('Downloading the speech model (about 150 MB, once)\u2026 ' + Math.round((m.progress || 0) * 100) + '%'); return; }
        say('');
        if (m.state === 'text' && m.text) { var inp = $('input'); inp.value = (inp.value ? inp.value + ' ' : '') + m.text; autoGrow(); updateComposer(); inp.focus(); }
        else if (m.state === 'error') addTransient(m.text || 'Voice input failed.', 'info');
      }
    };
    btn.hidden = false;
  })();

  // ------------------------------------------------------------------ boot
  window.maisonTest = {
    get ready() { return !!status && helloDone; },
    send: function (text) { $('input').value = text; autoGrow(); updateComposer(); submit(); return true; },
    toggleSidebar: function () { return toggleRail(); },
    state: function () {
      var last = null;
      if (cur) for (var i = cur.messages.length - 1; i >= 0; i--) if (cur.messages[i].role === 'assistant') { last = cur.messages[i]; break; }
      return JSON.stringify({
        ready: !!status && helloDone, busy: busy, count: cur ? cur.messages.length : 0, id: cur ? cur.id : null,
        reply: last ? last.text : null, error: last ? last.error || null : null,
        pill: status ? status.pill : null, footer: status ? status.footer : null, water: $('water').textContent,
        railOpen: railOpen, listItems: items.length, errs: window.__errs
      });
    }
  };
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape') { hideMenu(); $('water-pop').hidden = true; } });
  window.addEventListener('resize', autoGrow);
  window.addEventListener('contextmenu', function (e) { if (!e.target.closest('.item, textarea, input, .md')) e.preventDefault(); });
  renderAll();
  renderList();
  if (MODE === 'webview') hello();
  $('input').focus();
})();
