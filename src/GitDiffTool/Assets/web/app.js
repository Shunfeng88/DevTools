(function () {
  'use strict';

  var $ = function (id) { return document.getElementById(id); };
  var webview = window.chrome && window.chrome.webview;
  var VIEW = 'all';
  try { VIEW = new URLSearchParams(location.search).get('view') || 'all'; } catch (e) { }
  if (VIEW === 'changes' || VIEW === 'diff') document.body.classList.add('view-' + VIEW);
  if (VIEW === 'changes') {
    var tb = $('tbTitle'); if (tb) tb.textContent = 'GitDiff';
    var sp = $('sideTitlePrefix'); if (sp) sp.textContent = 'GitDiff';
    var ca = document.querySelector('.commit-actions');
    var tst = $('toast');
    if (ca && tst) ca.appendChild(tst);
  }

  var state = {
    status: null,
    selected: { group: null, path: null },
    monacoReady: false,
    pendingDiff: null,
    diffEditor: null,
    originalModel: null,
    modifiedModel: null,
    sideBySide: true,
    lastDiff: null,
    aiBusy: false,
    jumpPending: false,
    editable: false,
    dirty: false,
    hunks: [],
    modifiedEditor: null,
    originalEditor: null,
    focusSide: 'modified',
    cursorModifiedLine: 1,
    cursorOriginalLine: 1,
    revertButtons: null,
    revertLineKey: null,
    contextMenuLine: 0,
    plainEditor: null,
    editorFontFamily: null,
    editorFontSize: 0,
    editorLineHeight: 0,
    themeColors: null,
    themeColorsKey: null,
    editTimer: null,
    collapsed: {} // 折叠状态 key
  };

  function post(obj) {
    if (webview) webview.postMessage(obj);
  }

  // ---------- 语言识别 ----------
  var LANG_BY_EXT = {
    cs: { id: 'csharp', label: 'C#' },
    csproj: { id: 'xml', label: 'XML' },
    props: { id: 'xml', label: 'XML' },
    targets: { id: 'xml', label: 'XML' },
    xml: { id: 'xml', label: 'XML' },
    config: { id: 'xml', label: 'XML' },
    json: { id: 'json', label: 'JSON' },
    js: { id: 'javascript', label: 'JS' },
    mjs: { id: 'javascript', label: 'JS' },
    cjs: { id: 'javascript', label: 'JS' },
    jsx: { id: 'javascript', label: 'JSX' },
    ts: { id: 'typescript', label: 'TS' },
    tsx: { id: 'typescript', label: 'TSX' },
    html: { id: 'html', label: 'HTML' },
    htm: { id: 'html', label: 'HTML' },
    cshtml: { id: 'html', label: 'CSHTML' },
    css: { id: 'css', label: 'CSS' },
    scss: { id: 'scss', label: 'SCSS' },
    less: { id: 'less', label: 'LESS' },
    md: { id: 'markdown', label: 'MD' },
    sql: { id: 'sql', label: 'SQL' },
    py: { id: 'python', label: 'Python' },
    java: { id: 'java', label: 'Java' },
    cpp: { id: 'cpp', label: 'C++' },
    cc: { id: 'cpp', label: 'C++' },
    cxx: { id: 'cpp', label: 'C++' },
    h: { id: 'cpp', label: 'C++' },
    hpp: { id: 'cpp', label: 'C++' },
    c: { id: 'c', label: 'C' },
    ps1: { id: 'powershell', label: 'PS1' },
    sh: { id: 'shell', label: 'SH' },
    bat: { id: 'bat', label: 'BAT' },
    cmd: { id: 'bat', label: 'BAT' },
    yml: { id: 'yaml', label: 'YAML' },
    yaml: { id: 'yaml', label: 'YAML' },
    go: { id: 'go', label: 'Go' },
    php: { id: 'php', label: 'PHP' },
    rb: { id: 'ruby', label: 'Ruby' },
    rs: { id: 'rust', label: 'Rust' },
    ini: { id: 'ini', label: 'INI' },
    txt: { id: 'plaintext', label: 'Text' }
  };

  function detectLang(path) {
    var name = path.split('/').pop();
    var idx = name.lastIndexOf('.');
    var ext = idx > 0 ? name.slice(idx + 1).toLowerCase() : '';
    if (LANG_BY_EXT[ext]) return LANG_BY_EXT[ext];
    if (name.toLowerCase().indexOf('.config') >= 0) return { id: 'xml', label: 'XML' };
    return { id: 'plaintext', label: 'Text' };
  }

  function baseName(path) { return path.split('/').pop(); }
  function dirName(path) { var i = path.lastIndexOf('/'); return i < 0 ? '' : path.slice(0, i); }

  function el(tag, cls, text) {
    var d = document.createElement(tag);
    if (cls) d.className = cls;
    if (text != null) d.textContent = text;
    return d;
  }

  var ICON_UNDO = '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path d="M4 3.2v3.2h3.2M4 6.4a4.6 4.6 0 114.1 5.9" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>';
  var ICON_PLUS = '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path d="M8 3v10M3 8h10" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>';
  var ICON_MINUS = '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path d="M3 8h10" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/></svg>';

  function iconActionBtn(iconHtml, title, onClick) {
    var b = el('span', 'row-icon-btn');
    b.title = title;
    b.innerHTML = iconHtml;
    b.addEventListener('click', function (ev) {
      ev.stopPropagation();
      onClick();
    });
    return b;
  }

  function folderIconHtml() {
    return '<svg viewBox="0 0 16 16" width="15" height="15" aria-hidden="true"><path d="M1.5 3.5h4.2L7.2 5h7.3v7.5H1.5z" fill="currentColor" opacity=".92"/></svg>';
  }

  function fileIconHtml(path) {
    var lang = detectLang(path);
    switch (lang.id) {
      case 'csharp': return '<span class="ficon cs">C#</span>';
      case 'json': return '<span class="ficon json">{}</span>';
      case 'sql': return '<span class="ficon sql">SQL</span>';
      case 'javascript': return '<span class="ficon js">JS</span>';
      case 'typescript': return '<span class="ficon ts">TS</span>';
      case 'xml': return '<span class="ficon xml">&lt;/&gt;</span>';
      case 'html': return '<span class="ficon html">&lt;&gt;</span>';
      case 'css': case 'scss': case 'less': return '<span class="ficon css">CSS</span>';
      case 'markdown': return '<span class="ficon md">MD</span>';
      default:
        return '<span class="ficon file-doc"><svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path d="M3.5 1.5h5.2l3.3 3.3v9.7h-8.5z" fill="none" stroke="currentColor" stroke-width="1.2"/><path d="M8.7 1.5v3.3h3.3" fill="none" stroke="currentColor" stroke-width="1.2"/></svg></span>';
    }
  }

  // ---------- 侧栏文件树 ----------
  function codeClass(code) {
    if (code === 'A' || code === 'U') return 'add';
    if (code === 'D') return 'del';
    return '';
  }

  function renderTree() {
    var root = $('fileTree');
    root.innerHTML = '';
    var st = state.status;
    if (!st || !st.repoPath) {
      root.appendChild(el('div', 'tree-empty', '尚未打开仓库。点击右上角“选择仓库…”选择 Git 仓库目录。'));
      return;
    }
    var staged = st.staged || [];
    var unstaged = st.unstaged || [];
    if (staged.length === 0 && unstaged.length === 0) {
      root.appendChild(el('div', 'tree-empty', '工作区干净，没有改动。'));
      return;
    }
    if (staged.length > 0) root.appendChild(renderSection('暂存的更改', staged, 'staged'));
    if (unstaged.length > 0) root.appendChild(renderSection('更改', unstaged, 'unstaged'));
  }

  function renderSection(title, files, group) {
    var sec = el('div', 'section');
    var head = el('div', 'sec-head');
    var caret = el('span', 'sec-caret', '▾');
    head.appendChild(caret);
    head.appendChild(el('span', 'sec-title', title));
    head.appendChild(el('span', 'sec-count', '(' + files.length + ')'));
    var treeWrap = el('div', 'tree');
    var tree = buildTree(files);
    renderDirNode(tree, group, treeWrap, 0, '');
    head.addEventListener('click', function () {
      var collapsed = treeWrap.classList.toggle('collapsed');
      caret.textContent = collapsed ? '▸' : '▾';
    });
    sec.appendChild(head);
    sec.appendChild(treeWrap);
    return sec;
  }

  function buildTree(files) {
    var root = { dirs: {}, dirOrder: [], files: [] };
    for (var i = 0; i < files.length; i++) {
      var f = files[i];
      var parts = f.path.split('/');
      var node = root;
      for (var j = 0; j < parts.length - 1; j++) {
        var seg = parts[j];
        if (!node.dirs[seg]) {
          node.dirs[seg] = { dirs: {}, dirOrder: [], files: [] };
          node.dirOrder.push(seg);
        }
        node = node.dirs[seg];
      }
      node.files.push(f);
    }
    return root;
  }

  function renderDirNode(node, group, container, depth, prefix) {
    var pad = 12 + depth * 14;
    for (var d = 0; d < node.dirOrder.length; d++) {
      (function (dname) {
        var child = node.dirs[dname];
        var key = group + ':' + prefix + dname;
        var collapsed = !!state.collapsed[key];
        var row = el('div', 'tree-row folder');
        row.style.paddingLeft = pad + 'px';
        row.appendChild(el('span', 'caret', collapsed ? '▸' : '▾'));
        var folderIcon = el('span', 'folder-icon');
        folderIcon.innerHTML = folderIconHtml();
        row.appendChild(folderIcon);
        row.appendChild(el('span', 'folder-name', dname));
        var folderPath = prefix + dname;
        var actions = el('span', 'row-actions');
        if (group === 'staged') {
          actions.appendChild(iconActionBtn(ICON_MINUS, '取消暂存文件夹', function () { post({ type: 'unstageFolder', path: folderPath }); }));
        } else {
          actions.appendChild(iconActionBtn(ICON_PLUS, '暂存文件夹', function () { post({ type: 'stageFolder', path: folderPath }); }));
        }
        row.appendChild(actions);
        row.addEventListener('click', function () {
          if (state.collapsed[key]) delete state.collapsed[key];
          else state.collapsed[key] = true;
          renderTree();
        });
        container.appendChild(row);
        if (!collapsed) renderDirNode(child, group, container, depth + 1, prefix + dname + '/');
      })(node.dirOrder[d]);
    }
    for (var i = 0; i < node.files.length; i++) {
      (function (f) {
        var isSel = state.selected.group === group && state.selected.path === f.path;
        var row = el('div', 'tree-row file' + (isSel ? ' selected' : ''));
        row.style.paddingLeft = (pad + 14) + 'px';
        row.title = f.path;
        var fileIcon = el('span', 'file-icon');
        fileIcon.innerHTML = fileIconHtml(f.path);
        row.appendChild(fileIcon);
        row.appendChild(el('span', 'name', baseName(f.path)));
        var actions = el('span', 'row-actions');
        if (group === 'staged') {
          var bUnstage = iconActionBtn(ICON_MINUS, '取消暂存', function () { post({ type: 'unstage', path: f.path }); });
          actions.appendChild(bUnstage);
        } else {
          var bUndo = iconActionBtn(ICON_UNDO, '撤回更改', function () {
            confirmDialog('确定撤回该文件的全部更改吗？此操作不可恢复（未跟踪文件将被删除）。', '撤回更改').then(function (ok) {
              if (ok) post({ type: 'discardFile', path: f.path });
            });
          });
          actions.appendChild(bUndo);
          var bPlus = iconActionBtn(ICON_PLUS, '暂存', function () { post({ type: 'stage', path: f.path }); });
          actions.appendChild(bPlus);
        }
        row.appendChild(actions);
        row.appendChild(el('span', 'code ' + codeClass(f.code), f.code));
        row.addEventListener('click', function () { selectFile(group, f.path); });
        container.appendChild(row);
      })(node.files[i]);
    }
  }

  function selectFile(group, path) {
    state.selected = { group: group, path: path };
    renderTree();
    post({ type: 'select', group: group, path: path });
  }

  // ---------- 差异区域 ----------
  function disposeModels() {
    if (state.plainEditor) { try { state.plainEditor.setModel(null); } catch (e) { } }
    if (state.originalModel) { try { state.originalModel.dispose(); } catch (e) { } state.originalModel = null; }
    if (state.modifiedModel) { try { state.modifiedModel.dispose(); } catch (e) { } state.modifiedModel = null; }
  }

  function resetStats() {
    $('changeSummary').textContent = '—';
    $('statMinus').textContent = '';
    $('statPlus').textContent = '';
    $('sbPos').textContent = '';
  }

  function clearDiffArea(text) {
    state.lastDiff = null;
    state.hunks = [];
    clearRevertButtons();
    state.editable = false;
    state.dirty = false;
    updateDirtyUi();
    if (state.diffEditor) {
      try { state.diffEditor.setModel(null); } catch (e) { }
    }
    disposeModels();
    var pe = $('plainEditor');
    if (pe) pe.style.display = 'none';
    $('placeholder').style.display = 'flex';
    $('placeholder').textContent = text || '';
    $('editor').style.visibility = 'hidden';
    $('paneHeaders').style.display = 'none';
    $('diffTabBar').classList.add('hidden');
    var hp = $('hunkPanel');
    if (hp) hp.classList.add('hidden');
    resetStats();
  }

  function setHeaders(msg) {
    var name = baseName(msg.path);
    var dir = dirName(msg.path);
    var crumb = dir ? dir.split('/').join('  ›  ') : '(仓库根目录)';
    var icon = fileIconHtml(msg.path);
    $('leftLang').innerHTML = icon;
    $('rightLang').innerHTML = icon;
    $('leftName').textContent = name;
    $('rightName').textContent = name;
    $('leftTag').textContent = '(' + msg.leftLabel + ')';
    $('rightTag').textContent = '(' + msg.rightLabel + ')';
    $('leftCrumb').textContent = crumb;
    $('rightCrumb').textContent = crumb;
    $('diffTabText').textContent = '差异 - ' + name;
  }

  function ensurePlainEditor() {
    if (state.plainEditor) return state.plainEditor;
    var ed = monaco.editor.create($('plainEditor'), {
      theme: 'vs2026-dark',
      automaticLayout: true,
      readOnly: true,
      bracketPairColorization: { enabled: false },
      minimap: { enabled: false },
      scrollBeyondLastLine: false,
      smoothScrolling: true,
      fontFamily: state.editorFontFamily || 'NSimSun, "新宋体", monospace',
      fontSize: state.editorFontSize || 13.3333,
      lineHeight: state.editorLineHeight || 16,
      glyphMargin: false,
      lineNumbersMinChars: 3,
      folding: false,
      stickyScroll: { enabled: false },
      contextmenu: true,
      scrollbar: { verticalScrollbarSize: 14, horizontalScrollbarSize: 12, useShadows: false },
      fixedOverflowWidgets: true
    });
    ed.onDidChangeCursorPosition(function () {
      var pos = ed.getPosition();
      if (pos) {
        state.cursorModifiedLine = pos.lineNumber;
        state.focusSide = 'modified';
        $('sbPos').textContent = '行: ' + pos.lineNumber + ', 列: ' + pos.column;
      }
    });
    ed.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, function () { saveCurrent(); });
    ed.addCommand(monaco.KeyCode.F12, function () { gotoSourceFile(ed); });
    ed.onDidFocusEditorText(function () { state.focusSide = 'modified'; });
    state.plainEditor = ed;
    return ed;
  }

  function showPlainFile(msg) {
    var lang = detectLang(msg.path);
    var prev = state.lastDiff;
    var sameDoc = !!(prev && prev.path === msg.path && prev.group === msg.group && prev.newFile && !prev.message);
    var kept = sameDoc ? captureViewState() : null;
    if (!sameDoc) {
      state.focusSide = 'modified';
      state.cursorModifiedLine = 1;
      state.cursorOriginalLine = 1;
    }
    disposeModels();
    try { state.diffEditor.setModel(null); } catch (e) { }
    $('placeholder').style.display = 'none';
    $('editor').style.visibility = 'hidden';
    $('plainEditor').style.display = 'block';
    $('paneHeaders').style.display = 'none';
    var ed = ensurePlainEditor();
    state.modifiedModel = monaco.editor.createModel(msg.rightText || '', lang.id);
    ed.setModel(state.modifiedModel);
    try { ed.updateOptions({ readOnly: !msg.editable }); } catch (e) { }
    try { ed.layout(); } catch (e) { }
    state.hunks = [];
    state.hunkActions = false;
    state.editable = !!msg.editable;
    state.dirty = false;
    clearRevertButtons();
    updateDirtyUi();
    state.jumpPending = false;
    state.modifiedEditor = ed;
    state.modifiedModel.onDidChangeContent(function () {
      if (!state.editable) return;
      if (!state.dirty) {
        state.dirty = true;
        updateDirtyUi();
        post({ type: 'dirty', path: state.lastDiff ? state.lastDiff.path : null, dirty: true });
      }
      scheduleEditNotify();
    });
    state.lastDiff = msg;
    var hp = $('hunkPanel');
    if (hp) hp.classList.add('hidden');
    $('sbLeft').textContent = msg.path;
    renderTree();
    updateDiffStats();
    updateToolbar();
    requestAnimationFrame(function () {
      try { ed.layout(); } catch (e) { }
      if (kept) restoreViewState(kept);
    });
  }

  function onDiff(msg) {
    if (!state.monacoReady) { state.pendingDiff = msg; return; }
    state.selected = { group: msg.group, path: msg.path };
    setHeaders(msg);
    $('diffTabBar').classList.remove('hidden');
    if (msg.newFile) { showPlainFile(msg); return; }
    if (msg.message) {
      clearDiffArea(msg.message);
      state.lastDiff = msg;
      $('diffTabBar').classList.remove('hidden');
      $('paneHeaders').style.display = state.sideBySide ? 'flex' : 'none';
      renderTree();
      updateToolbar();
      return;
    }
    var lang = detectLang(msg.path);
    var prev = state.lastDiff;
    var sameDoc = !!(prev && prev.path === msg.path && prev.group === msg.group && !prev.message);
    var kept = sameDoc ? captureViewState() : null;
    if (!sameDoc) {
      state.focusSide = 'modified';
      state.cursorModifiedLine = 1;
      state.cursorOriginalLine = 1;
    }
    disposeModels();
    try { state.diffEditor.setModel(null); } catch (e) { }
    var pe = $('plainEditor');
    if (pe) pe.style.display = 'none';
    state.originalModel = monaco.editor.createModel(msg.leftText || '', lang.id);
    state.modifiedModel = monaco.editor.createModel(msg.rightText || '', lang.id);
    state.hunks = msg.hunks || [];
    state.hunkActions = !!msg.hunkActions;
    state.editable = !!msg.editable;
    state.dirty = false;
    updateDirtyUi();
    try {
      state.diffEditor.updateOptions({ readOnly: !state.editable, originalEditable: false });
    } catch (e) { }
    state.jumpPending = !sameDoc;
    state.modifiedEditor = state.diffEditor.getModifiedEditor();
    state.diffEditor.setModel({ original: state.originalModel, modified: state.modifiedModel });
    state.modifiedModel.onDidChangeContent(function () {
      if (!state.editable) return;
      if (!state.dirty) {
        state.dirty = true;
        updateDirtyUi();
        post({ type: 'dirty', path: state.lastDiff ? state.lastDiff.path : null, dirty: true });
      }
      scheduleEditNotify();
    });
    state.lastDiff = msg;
    $('placeholder').style.display = 'none';
    $('editor').style.visibility = 'visible';
    $('paneHeaders').style.display = state.sideBySide ? 'flex' : 'none';
    $('sbLeft').textContent = msg.path;
    renderTree();
    renderHunkPanel();
    updateDiffStats();
    updateRevertButtons();
    updateToolbar();
    requestAnimationFrame(function () {
      updateDiffStats();
      try { state.diffEditor.layout(); } catch (e) { }
      if (kept) restoreViewState(kept);
      schedulePositionRevertButtons();
    });
  }

  function captureViewState() {
    if (!state.modifiedEditor) return null;
    try {
      return { top: state.modifiedEditor.getScrollTop(), pos: state.modifiedEditor.getPosition() };
    } catch (e) {
      return null;
    }
  }

  function restoreViewState(v) {
    if (!v || !state.modifiedEditor) return;
    try {
      state.modifiedEditor.setScrollTop(v.top);
      if (v.pos) state.modifiedEditor.setPosition(v.pos);
    } catch (e) { }
  }

  function updateDirtyUi() {
    var el = $('sbDirty');
    if (el) el.textContent = state.dirty ? '● 已修改（Ctrl+S 保存）' : '';
  }

  function scheduleEditNotify() {
    if (state.editTimer) clearTimeout(state.editTimer);
    state.editTimer = setTimeout(function () {
      state.editTimer = null;
      if (!state.lastDiff || !state.modifiedModel) return;
      post({ type: 'edit', path: state.lastDiff.path, text: state.modifiedModel.getValue() });
    }, 400);
  }

  function saveCurrent(reqId) {
    if (!state.editable || !state.modifiedModel || !state.lastDiff) {
      if (reqId) post({ type: 'saveNoop', reqId: reqId });
      return;
    }
    if (state.editTimer) { clearTimeout(state.editTimer); state.editTimer = null; }
    post({ type: 'save', path: state.lastDiff.path, text: state.modifiedModel.getValue(), reqId: reqId || null });
  }

  function updateDiffStats() {
    var d = state.lastDiff;
    if (!d || d.message) { resetStats(); return; }
    if (d.newFile) {
      var text = d.rightText || '';
      var n = text.length === 0 ? 0 : text.split('\n').length;
      $('changeSummary').textContent = '新文件（' + n + ' 行）';
      $('statMinus').textContent = '';
      $('statPlus').textContent = '';
      return;
    }
    var hunks = state.hunks || [];
    var count = hunks.length;
    var added = 0;
    var removed = 0;
    for (var i = 0; i < hunks.length; i++) {
      added += (hunks[i].newEnd - hunks[i].newStart);
      removed += (hunks[i].oldEnd - hunks[i].oldStart);
    }
    $('changeSummary').textContent = count > 0 ? (count + ' 个更改') : '无更改';
    $('statMinus').textContent = removed > 0 ? ('- ' + removed) : '';
    $('statPlus').textContent = added > 0 ? ('+ ' + added) : '';
  }

  function hunkLineLabel(h) {
    if (h.newEnd > h.newStart) {
      var s = h.newStart + 1, e = h.newEnd;
      return '行 ' + (e > s ? (s + '–' + e) : s);
    }
    var os = h.oldStart + 1, oe = h.oldEnd;
    return '行 ' + (oe > os ? (os + '–' + oe) : os);
  }

  function jumpToHunk(h) {
    if (!state.modifiedEditor || !h) return;
    var line = h.newEnd > h.newStart ? h.newStart + 1 : Math.max(1, h.newStart + 1);
    try {
      state.modifiedEditor.revealLineInCenterIfOutsideViewport(line, monaco.editor.ScrollType.Immediate);
      state.modifiedEditor.setPosition({ lineNumber: line, column: 1 });
      state.modifiedEditor.focus();
    } catch (e) { }
  }

  function renderHunkPanel() {
    var list = $('hunkList');
    list.innerHTML = '';
    var hunks = state.hunks || [];
    var d = state.lastDiff;
    $('hunkCount').textContent = d && !d.message ? (hunks.length + ' 块') : '';
    if (!d || d.message || hunks.length === 0) {
      list.appendChild(el('div', 'hunk-empty', d && d.message ? '没有可显示的块' : '没有差异'));
      return;
    }
    var staged = d.group === 'staged';
    for (var i = 0; i < hunks.length; i++) {
      (function (idx) {
        var h = hunks[idx];
        var row = el('div', 'hunk-row');
        var top = el('div', 'hunk-row-top');
        top.appendChild(el('span', 'hunk-title', '块 ' + (idx + 1) + ' · ' + hunkLineLabel(h)));
        var stats = el('span', 'hunk-stats');
        var removed = h.oldEnd - h.oldStart;
        var added = h.newEnd - h.newStart;
        if (removed > 0) stats.appendChild(el('span', 'minus', '−' + removed));
        if (added > 0) stats.appendChild(el('span', 'plus', '+' + added));
        top.appendChild(stats);
        row.appendChild(top);
        var actions = el('div', 'hunk-row-actions');
        if (!state.hunkActions) {
          // 新增/删除等整文件场景不支持逐块操作
        } else if (staged) {
          var bUn = el('button', 'btn', '取消暂存区块');
          bUn.addEventListener('click', function (ev) {
            ev.stopPropagation();
            post({ type: 'unstageHunk', path: state.lastDiff.path, hunkIndex: idx });
          });
          actions.appendChild(bUn);
        } else {
          var bStage = el('button', 'btn', '暂存区块');
          bStage.addEventListener('click', function (ev) {
            ev.stopPropagation();
            post({ type: 'stageHunk', path: state.lastDiff.path, hunkIndex: idx });
          });
          actions.appendChild(bStage);
          var bDiscard = el('button', 'btn', '丢弃区块');
          bDiscard.addEventListener('click', function (ev) {
            ev.stopPropagation();
            confirmDialog('确定丢弃该区块的更改吗？', '丢弃区块').then(function (ok) {
              if (ok) post({ type: 'discardHunk', path: state.lastDiff.path, hunkIndex: idx });
            });
          });
          actions.appendChild(bDiscard);
        }
        row.appendChild(actions);
        row.addEventListener('click', function () { jumpToHunk(h); });
        list.appendChild(row);
      })(i);
    }
  }

  function jumpToFirstChange() {
    var de = state.diffEditor;
    if (!de) return;
    if (state.hunks && state.hunks.length > 0) {
      var h = state.hunks[0];
      var line = h.newEnd > h.newStart ? h.newStart + 1 : Math.max(1, h.newStart + 1);
      var modified = state.modifiedEditor || de.getModifiedEditor();
      try {
        modified.revealLineInCenterIfOutsideViewport(line, monaco.editor.ScrollType.Immediate);
        modified.setPosition({ lineNumber: line, column: 1 });
        modified.focus();
      } catch (e) { }
    }
  }

  function canNav() {
    return !!(state.monacoReady && state.lastDiff && !state.lastDiff.message && !state.lastDiff.newFile && state.diffEditor);
  }

  function clearRevertButtons() {
    state.revertButtons = null;
    if (state.revertLineKey) state.revertLineKey.set(false);
    var ov = $('revertOverlay');
    if (ov) ov.innerHTML = '';
  }

  function revertLineAt(line) {
    if (!state.lastDiff || state.lastDiff.group !== 'unstaged' || state.lastDiff.newFile || state.lastDiff.message) return;
    if (!line || line < 1) return;
    var hunks = state.hunks || [];
    var inHunk = false;
    for (var i = 0; i < hunks.length; i++) {
      if (line > hunks[i].newStart && line <= hunks[i].newEnd) { inHunk = true; break; }
    }
    if (!inHunk) { showToast('该行不是改动行', true); return; }
    confirmDialog('确定撤销此行更改吗？', '撤销更改').then(function (ok) {
      if (ok && state.lastDiff) post({ type: 'discardLine', path: state.lastDiff.path, line: line });
    });
  }

  function updateRevertButtons() {
    clearRevertButtons();
    var ed = state.modifiedEditor;
    if (!ed || ed === state.plainEditor) return;
    if (!state.lastDiff || state.lastDiff.group !== 'unstaged' || state.lastDiff.newFile || state.lastDiff.message) return;
    var hunks = state.hunks || [];
    if (!hunks.length) return;
    var ov = $('revertOverlay');
    if (!ov) return;
    if (state.revertLineKey) state.revertLineKey.set(true);
    var list = [];
    for (var i = 0; i < hunks.length; i++) {
      var h = hunks[i];
      if (h.newEnd <= h.newStart) continue;
      (function (line, hunkIndex, isBlock) {
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'revert-line-btn';
        btn.innerHTML = ICON_UNDO;
        btn.title = isBlock ? '撤销此块更改' : '撤销此行更改';
        btn.addEventListener('click', function (ev) {
          ev.stopPropagation();
          confirmDialog(isBlock ? '确定撤销此块更改吗？' : '确定撤销此行更改吗？', '撤销更改').then(function (ok) {
            if (ok && state.lastDiff) post({ type: 'discardHunk', path: state.lastDiff.path, hunkIndex: hunkIndex });
          });
        });
        ov.appendChild(btn);
        list.push({ line: line, el: btn });
      })(h.newStart + 1, i, (h.newEnd - h.newStart) > 1);
    }
    state.revertButtons = list;
    positionRevertButtons();
  }

  var revertPosPending = false;
  function schedulePositionRevertButtons() {
    if (revertPosPending) return;
    revertPosPending = true;
    requestAnimationFrame(function () { revertPosPending = false; positionRevertButtons(); });
  }

  function positionRevertButtons() {
    var list = state.revertButtons;
    if (!list || !list.length) return;
    var ed = state.modifiedEditor;
    if (!ed) return;
    var dom = ed.getDomNode();
    if (!dom) return;
    var wrap = $('editorWrap');
    if (!wrap) return;
    var wr = wrap.getBoundingClientRect();
    var er = dom.getBoundingClientRect();
    if (er.width <= 0 || er.height <= 0) return;
    var scrollTop = ed.getScrollTop();
    var layout = ed.getLayoutInfo();
    var lineH = ed.getOption(monaco.editor.EditorOption.lineHeight) || 16;
    var btnH = 18;
    var right = er.right - wr.left - 34;
    var topBase = er.top - wr.top;
    for (var i = 0; i < list.length; i++) {
      var b = list[i];
      var y = ed.getTopForLineNumber(b.line) - scrollTop;
      if (y < 0 || y > layout.height - lineH) { b.el.style.display = 'none'; continue; }
      b.el.style.display = 'block';
      b.el.style.left = (right - 20) + 'px';
      b.el.style.top = (topBase + y + Math.max(0, (lineH - btnH) / 2)) + 'px';
    }
  }

  function updateToolbar() {
    var sel = state.selected;
    var matched = !!(sel.path && state.lastDiff && state.lastDiff.path === sel.path && state.lastDiff.group === sel.group);
    var isStaged = sel.group === 'staged';
    $('btnStageFile').style.display = matched && !isStaged ? '' : 'none';
    $('btnDiscardFile').style.display = matched && !isStaged ? '' : 'none';
    $('btnUnstageFile').style.display = matched && isStaged ? '' : 'none';
    var nav = matched && canNav();
    $('btnPrevDiff').disabled = !nav;
    $('btnNextDiff').disabled = !nav;
    $('btnInline').disabled = !nav;
    $('btnHunks').disabled = !nav;
    $('btnGotoFile').disabled = !(matched && state.lastDiff && !state.lastDiff.message);
  }

  function updateCommitState() {
    var count = state.status && state.status.staged ? state.status.staged.length : 0;
    $('btnCommit').disabled = count === 0;
    $('btnAi').disabled = count === 0 || state.aiBusy;
  }

  // ---------- 宿主消息 ----------
  function onStatus(msg) {
    state.status = msg;
    var sel = msg.selected || {};
    state.selected = { group: sel.group || null, path: sel.path || null };
    if (msg.repoPath) {
      $('repoName').textContent = msg.repoName || '';
      $('sideRepo').textContent = msg.repoName || '';
      $('branchChip').textContent = msg.branch || '(无分支)';
      $('sideBranch').textContent = msg.branch || '(无分支)';
      $('btnPickRepo').textContent = '切换仓库…';
    } else {
      $('repoName').textContent = '未选择仓库';
      $('sideRepo').textContent = '—';
      $('branchChip').textContent = '—';
      $('sideBranch').textContent = '—';
      $('btnPickRepo').textContent = '选择仓库…';
    }
    renderTree();
    updateCommitState();
    if (!msg.repoPath) {
      clearDiffArea('请先选择 Git 仓库目录（右上角“选择仓库…”）');
    } else if (!state.selected.path) {
      clearDiffArea('选择左侧文件以查看差异');
    } else if (!state.lastDiff || state.lastDiff.path !== state.selected.path || state.lastDiff.group !== state.selected.group) {
      clearDiffArea('正在读取差异…');
    }
    updateToolbar();
  }

  function setAiBusy(busy) {
    state.aiBusy = busy;
    $('btnAi').textContent = busy ? 'AI 生成中…' : 'AI 写日志';
    updateCommitState();
  }

  function autoResizeCommitBox() {
    var box = $('commitMsg');
    box.style.height = 'auto';
    var maxH = Math.max(120, Math.round(window.innerHeight * 0.45));
    var h = Math.min(maxH, Math.max(44, box.scrollHeight + 2));
    box.style.height = h + 'px';
  }

  function setCommitMessage(text) {
    var box = $('commitMsg');
    box.value = text || '';
    autoResizeCommitBox();
    box.focus();
    box.setSelectionRange(box.value.length, box.value.length);
    box.scrollTop = 0;
  }

  function onCommitResult(msg) {
    if (msg.ok) {
      $('commitMsg').value = '';
      autoResizeCommitBox();
      hideModal();
      showToast('提交成功');
    } else {
      showToast('提交失败', true);
      showModal('提交失败', msg.output || '');
    }
  }

  function handleHostMessage(data) {
    if (!data || !data.type) return;
    switch (data.type) {
      case 'status': onStatus(data); break;
      case 'diff': onDiff(data); break;
      case 'toast': showToast(data.text, data.error); break;
      case 'font': applyEditorFont(data.family, data.size); break;
      case 'theme': applyThemeColors(data.colors); break;
      case 'aiBusy': setAiBusy(!!data.busy); break;
      case 'setCommitMessage': setCommitMessage(data.text); break;
      case 'commitResult': onCommitResult(data); break;
      case 'saved':
        if (data.ok) {
          state.dirty = false;
          updateDirtyUi();
          if (!data.auto) showToast('已保存');
        } else {
          showToast('保存失败：' + (data.error || ''), true);
        }
        break;
      case 'requestSave': saveCurrent(data.reqId); break;
    }
  }

  function applyCodeFontFace(name) {
    var st = document.getElementById('gitdiff-code-font');
    if (!st) {
      st = document.createElement('style');
      st.id = 'gitdiff-code-font';
      document.head.appendChild(st);
    }
    var esc = String(name).replace(/\\/g, '\\\\').replace(/"/g, '\\"');
    st.textContent = '@font-face{font-family:"GitDiffCode";src:local("' + esc + '");unicode-range:U+0-9F,U+A1-10FFFF;}@font-face{font-family:"GitDiffCode";src:local("Consolas");unicode-range:U+A0;}';
    return '"GitDiffCode", "' + esc + '", Consolas, monospace';
  }

  function applyEditorFont(family, sizePt) {
    var name = String(family || '').replace(/^["']|["']$/g, '').trim();
    var pt = parseFloat(sizePt);
    if (!name || !(pt > 0)) return;
    var fam = applyCodeFontFace(name);
    var px = Math.round(pt * 96 / 72 * 100) / 100;
    var lh = Math.round(pt * 96 / 72 * 1.2);
    if (state.editorFontFamily === fam && state.editorFontSize === px && state.editorLineHeight === lh) return;
    state.editorFontFamily = fam;
    state.editorFontSize = px;
    state.editorLineHeight = lh;
    var opts = { fontFamily: fam, fontSize: px, lineHeight: lh };
    if (state.diffEditor) {
      try { state.diffEditor.updateOptions(opts); } catch (e) { }
      try { state.diffEditor.getModifiedEditor().updateOptions(opts); } catch (e) { }
      try { state.diffEditor.getOriginalEditor().updateOptions(opts); } catch (e) { }
    }
    if (state.plainEditor) { try { state.plainEditor.updateOptions(opts); } catch (e) { } }
  }

  // ---------- toast / modal ----------
  var toastTimer = null;
  function showToast(text, error) {
    var t = $('toast');
    t.textContent = text || '';
    t.title = text || '';
    t.className = 'toast show' + (error ? ' error' : '');
    clearTimeout(toastTimer);
    if (/^正在/.test(text || '')) return;
    toastTimer = setTimeout(function () { t.className = 'toast' + (error ? ' error' : ''); }, error ? 4500 : 2600);
  }

  function showModal(title, body) {
    $('modalTitle').textContent = title;
    $('modalBody').textContent = body;
    $('modal').classList.remove('hidden');
  }

  function hideModal() { $('modal').classList.add('hidden'); }

  var confirmResolve = null;
  function confirmDialog(text, title) {
    return new Promise(function (resolve) {
      confirmResolve = resolve;
      $('confirmTitle').textContent = title || '确认';
      $('confirmBody').textContent = text || '';
      $('confirmModal').classList.remove('hidden');
    });
  }
  function closeConfirm(result) {
    $('confirmModal').classList.add('hidden');
    var r = confirmResolve;
    confirmResolve = null;
    if (r) r(result);
  }

  // ---------- 动作 ----------
  function doCommit() {
    var text = $('commitMsg').value.trim();
    if (!text) { showToast('请输入提交信息', true); return; }
    var count = state.status && state.status.staged ? state.status.staged.length : 0;
    if (count === 0) { showToast('暂存区没有可提交的更改', true); return; }
    post({ type: 'commit', message: text });
  }

  function toggleInline() {
    if (state.lastDiff && state.lastDiff.newFile) return;
    state.sideBySide = !state.sideBySide;
    if (state.diffEditor) state.diffEditor.updateOptions({ renderSideBySide: state.sideBySide });
    $('btnInline').textContent = state.sideBySide ? '行内' : '并排';
    var hasDiff = state.lastDiff && $('placeholder').style.display === 'none';
    $('paneHeaders').style.display = (state.sideBySide && hasDiff) ? 'flex' : 'none';
    if (state.sideBySide && state.lastDiff && state.lastDiff.message) $('paneHeaders').style.display = 'flex';
    schedulePositionRevertButtons();
  }

  // ---------- Monaco ----------
  var DEFAULT_THEME_COLORS = {
    plain: '#DCDCDC', keyword: '#569CD6', comment: '#57A64A', string: '#D69D85', escape: '#FFD68F',
    number: '#B5CEA8', operator: '#B4B4B4', type: '#4EC9B0', method: '#DCDCAA', local: '#9CDCFE',
    parameter: '#9CDCFE', 'class': '#4EC9B0', enum: '#B8D7A3', struct: '#86C691',
    property: '#DCDCDC', field: '#DCDCDC', 'namespace': '#DCDCDC', preproc: '#9B9B9B', xmldoc: '#57A64A'
  };

  function buildThemeRules() {
    var c = {};
    var k;
    for (k in DEFAULT_THEME_COLORS) c[k] = DEFAULT_THEME_COLORS[k];
    if (state.themeColors) {
      for (k in state.themeColors) { if (state.themeColors[k]) c[k] = state.themeColors[k]; }
    }
    var rules = [];
    function add(tokens, color) {
      if (!color) return;
      var fg = String(color).replace('#', '');
      for (var i = 0; i < tokens.length; i++) rules.push({ token: tokens[i], foreground: fg });
    }
    add(['comment', 'xmldoc'], c.comment);
    add(['keyword'], c.keyword);
    add(['string'], c.string);
    add(['string.escape', 'string.escape.invalid'], c.escape || c.string);
    add(['number', 'number.float', 'number.hex'], c.number);
    add(['operator', 'delimiter'], c.operator);
    add(['identifier', 'namespace'], c.plain);
    add(['type'], c.type);
    add(['method'], c.method);
    add(['local'], c.local);
    add(['parameter'], c.parameter);
    add(['class'], c['class']);
    add(['enum'], c.enum);
    add(['struct'], c.struct);
    add(['property'], c.property);
    add(['field'], c.field);
    add(['preprocessor'], c.preproc);
    return rules;
  }

  function buildEditorTheme() {
    return {
      base: 'vs-dark',
      inherit: true,
      semanticHighlighting: true,
      rules: buildThemeRules(),
      colors: {
        'editor.background': '#1e1e1e',
        'editor.foreground': '#dcdcdc',
        'editorLineNumber.foreground': '#9aa5b1',
        'editorLineNumber.activeForeground': '#dcdcdc',
        'editorGutter.background': '#1e1e1e',
        'editor.lineHighlightBackground': '#282828',
        'editor.lineHighlightBorder': '#00000000',
        'editor.selectionBackground': '#264f78',
        'editor.inactiveSelectionBackground': '#3a3d41',
        'editorIndentGuide.background1': '#404040',
        'scrollbarSlider.background': '#4f4f4f66',
        'scrollbarSlider.hoverBackground': '#5f5f5f88',
        'scrollbarSlider.activeBackground': '#7f7f7f99',
        'diffEditor.insertedLineBackground': '#1d3b25',
        'diffEditor.removedLineBackground': '#442228',
        'diffEditor.insertedTextBackground': '#2e6b3f',
        'diffEditor.removedTextBackground': '#7a3038',
        'diffEditor.insertedTextBorder': '#4f9e6180',
        'diffEditor.removedTextBorder': '#c05a6280',
        'diffEditor.border': '#3f3f46',
        'diffEditorOverview.insertedForeground': '#3fb950cc',
        'diffEditorOverview.removedForeground': '#f14c4ccc'
      }
    };
  }

  function defineEditorTheme() {
    monaco.editor.defineTheme('vs2026-dark', buildEditorTheme());
  }

  function applyThemeColors(colors) {
    if (!colors) return;
    var key = JSON.stringify(colors);
    if (state.themeColorsKey === key) return;
    state.themeColorsKey = key;
    state.themeColors = colors;
    try {
      defineEditorTheme();
      monaco.editor.setTheme('vs2026-dark');
    } catch (e) { }
  }

  var SEM_TOKEN_TYPES = ['method', 'local', 'parameter', 'class', 'enum', 'struct', 'type', 'property', 'field', 'namespace'];
  var SEM_TOKEN_INDEX = {};
  for (var sti = 0; sti < SEM_TOKEN_TYPES.length; sti++) SEM_TOKEN_INDEX[SEM_TOKEN_TYPES[sti]] = sti;
  var CS_KEYWORDS = {};
  (function () {
    var words = ('abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while var async await dynamic get set add remove partial where yield nameof when').split(' ');
    for (var i = 0; i < words.length; i++) CS_KEYWORDS[words[i]] = true;
  })();
  var semRegistered = false;

  function registerCSharpSemanticTokens() {
    if (semRegistered || !monaco.languages.registerDocumentSemanticTokensProvider) return;
    semRegistered = true;
    monaco.languages.registerDocumentSemanticTokensProvider('csharp', {
      getLegend: function () { return { tokenTypes: SEM_TOKEN_TYPES, tokenModifiers: [] }; },
      provideDocumentSemanticTokens: function (model) {
        try {
          var text = model.getValue();
          if (!text || text.length > 2000000) return null;
          return { data: computeCSharpSemanticTokens(text) };
        } catch (e) {
          return null;
        }
      },
      releaseDocumentSemanticTokens: function () { }
    });
  }

  function computeCSharpSemanticTokens(text) {
    var lineStarts = [0];
    for (var i = 0; i < text.length; i++) {
      if (text.charCodeAt(i) === 10) lineStarts.push(i + 1);
    }
    function posOf(idx) {
      var lo = 0, hi = lineStarts.length - 1;
      while (lo < hi) {
        var mid = (lo + hi + 1) >> 1;
        if (lineStarts[mid] <= idx) lo = mid; else hi = mid - 1;
      }
      return [lo, idx - lineStarts[lo]];
    }
    function prevNonWs(idx) {
      while (idx >= 0) {
        var c = text.charCodeAt(idx);
        if (c !== 32 && c !== 9 && c !== 13 && c !== 10) return text.charAt(idx);
        idx--;
      }
      return '';
    }
    function nextNonWs(idx) {
      while (idx < text.length) {
        var c = text.charCodeAt(idx);
        if (c !== 32 && c !== 9 && c !== 13 && c !== 10) return text.charAt(idx);
        idx++;
      }
      return '';
    }
    var re = /\/\/[^\n]*|\/\*[\s\S]*?\*\/|@"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|[A-Za-z_][A-Za-z0-9_]*/g;
    var out = [];
    var prevLine = 0, prevCol = 0, hasPrev = false;
    var m;
    while ((m = re.exec(text)) !== null) {
      var word = m[0];
      var ch0 = word.charAt(0);
      if (ch0 === '/' || ch0 === '"' || ch0 === '\'' || ch0 === '@') continue;
      if (CS_KEYWORDS[word]) continue;
      var prev = prevNonWs(m.index - 1);
      var next = nextNonWs(m.index + word.length);
      var type;
      if (prev === '.') {
        type = next === '(' ? 'method' : 'property';
      } else if (next === '(') {
        type = (ch0 >= 'A' && ch0 <= 'Z') ? 'class' : 'method';
      } else if (ch0 >= 'A' && ch0 <= 'Z') {
        type = 'class';
      } else {
        type = 'local';
      }
      var p = posOf(m.index);
      var line = p[0], col = p[1];
      var dLine = hasPrev ? line - prevLine : line;
      var dCol = (hasPrev && dLine === 0) ? col - prevCol : col;
      out.push(dLine, dCol, word.length, SEM_TOKEN_INDEX[type], 0);
      prevLine = line; prevCol = col; hasPrev = true;
    }
    return new Uint32Array(out);
  }

  function initMonaco() {
    defineEditorTheme();
    registerCSharpSemanticTokens();
    state.diffEditor = monaco.editor.createDiffEditor($('editor'), {
      theme: 'vs2026-dark',
      automaticLayout: true,
      readOnly: true,
      originalEditable: false,
      renderSideBySide: true,
      renderOverviewRuler: true,
      renderIndicators: true,
      bracketPairColorization: { enabled: false },
      diffAlgorithm: 'advanced',
      ignoreTrimWhitespace: true,
      diffWordWrap: 'off',
      minimap: { enabled: false },
      scrollBeyondLastLine: false,
      smoothScrolling: true,
      fontFamily: state.editorFontFamily || 'NSimSun, "新宋体", monospace',
      fontSize: state.editorFontSize || 13.3333,
      lineHeight: state.editorLineHeight || 16,
      glyphMargin: false,
      lineNumbersMinChars: 3,
      folding: false,
      stickyScroll: { enabled: false },
      hideUnchangedRegions: { enabled: false },
      contextmenu: true,
      scrollbar: { verticalScrollbarSize: 14, horizontalScrollbarSize: 12, useShadows: false },
      fixedOverflowWidgets: true
    });
    state.diffEditor.onDidUpdateDiff(function () {
      updateDiffStats();
      if (state.jumpPending) {
        state.jumpPending = false;
        jumpToFirstChange();
      }
    });
    var modified = state.diffEditor.getModifiedEditor();
    state.modifiedEditor = modified;
    modified.onDidScrollChange(function () { schedulePositionRevertButtons(); });
    modified.onDidLayoutChange(function () { schedulePositionRevertButtons(); });
    modified.onDidChangeCursorPosition(function () {
      var pos = modified.getPosition();
      if (pos) {
        state.cursorModifiedLine = pos.lineNumber;
        state.focusSide = 'modified';
        $('sbPos').textContent = '行: ' + pos.lineNumber + ', 列: ' + pos.column;
      }
    });
    modified.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, function () { saveCurrent(); });
    modified.addCommand(monaco.KeyCode.F12, function () { gotoSourceFile(modified); });
    modified.onContextMenu(function (e) {
      var t = (e && e.target) || (e && e.event && e.event.target);
      var p = t && t.position;
      state.contextMenuLine = p ? p.lineNumber : 0;
    });
    state.revertLineKey = (typeof modified.createContextKey === 'function')
      ? modified.createContextKey('gitdiffRevertLine', false)
      : null;
    modified.addAction({
      id: 'gitdiff-revert-line',
      label: '撤销此行更改',
      precondition: 'gitdiffRevertLine',
      contextMenuGroupId: '1_modification',
      contextMenuOrder: 0.05,
      run: function (ed) {
        var line = state.contextMenuLine || (ed.getPosition() ? ed.getPosition().lineNumber : 0);
        state.contextMenuLine = 0;
        revertLineAt(line);
      }
    });
    var original = state.diffEditor.getOriginalEditor();
    state.originalEditor = original;
    modified.onDidFocusEditorText(function () { state.focusSide = 'modified'; });
    original.onDidFocusEditorText(function () { state.focusSide = 'original'; });
    original.onDidChangeCursorPosition(function () {
      var pos = original.getPosition();
      if (pos) {
        state.cursorOriginalLine = pos.lineNumber;
        state.focusSide = 'original';
      }
    });
    original.addCommand(monaco.KeyCode.F12, function () { gotoSourceFile(original); });
    state.monacoReady = true;
    if (state.pendingDiff) {
      var d = state.pendingDiff;
      state.pendingDiff = null;
      onDiff(d);
    }
  }

  // ---------- 事件绑定 ----------
  $('btnPickRepo').addEventListener('click', function () { post({ type: 'pickRepo' }); });
  $('btnRefresh').addEventListener('click', function () { post({ type: 'refresh' }); });
  $('btnPull').addEventListener('click', function () { post({ type: 'pull' }); });
  $('btnPush').addEventListener('click', function () { post({ type: 'push' }); });
  $('btnSync').addEventListener('click', function () { post({ type: 'sync' }); });
  $('btnCommit').addEventListener('click', doCommit);
  $('btnAi').addEventListener('click', function () { if (!state.aiBusy) post({ type: 'ai' }); });
  $('commitMsg').addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); doCommit(); }
  });
  $('btnPrevDiff').addEventListener('click', function () { if (canNav()) state.diffEditor.goToDiff('previous'); });
  $('btnNextDiff').addEventListener('click', function () { if (canNav()) state.diffEditor.goToDiff('next'); });
  $('btnStageFile').addEventListener('click', function () { if (state.selected.path) post({ type: 'stage', path: state.selected.path }); });
  $('btnDiscardFile').addEventListener('click', function () {
    var path = state.lastDiff ? state.lastDiff.path : state.selected.path;
    if (!path) return;
    confirmDialog('确定撤消该文件的全部更改吗？此操作不可恢复（未跟踪文件将被删除）。', '全部撤消').then(function (ok) {
      if (ok) post({ type: 'discardFile', path: path });
    });
  });
  $('btnUnstageFile').addEventListener('click', function () { if (state.selected.path) post({ type: 'unstage', path: state.selected.path }); });
  $('btnInline').addEventListener('click', toggleInline);
  $('btnHunks').addEventListener('click', function () {
    var p = $('hunkPanel');
    if (p) p.classList.toggle('hidden');
  });
  $('btnGotoFile').addEventListener('click', function () {
    var ed = (state.focusSide === 'original' && state.originalEditor) ? state.originalEditor : state.modifiedEditor;
    gotoSourceFile(ed);
  });

  function mapOldLineToNew(line) {
    var hunks = state.hunks || [];
    var delta = 0;
    for (var i = 0; i < hunks.length; i++) {
      var h = hunks[i];
      if (line >= h.oldEnd) {
        delta += (h.newEnd - h.newStart) - (h.oldEnd - h.oldStart);
        continue;
      }
      if (line >= h.oldStart) {
        if (h.oldEnd <= h.oldStart) return h.newStart + 1;
        var off = line - h.oldStart;
        var len = h.newEnd - h.newStart;
        if (off >= len) off = Math.max(0, len - 1);
        return h.newStart + off + 1;
      }
      break;
    }
    return line + delta;
  }

  function gotoSourceFile(ed) {
    if (!state.lastDiff || state.lastDiff.message) return;
    var isOriginal = !!(ed && ed === state.originalEditor);
    var line = 1;
    try {
      var pos = ed ? ed.getPosition() : null;
      if (pos) line = pos.lineNumber;
    } catch (e) { }
    var tracked = isOriginal ? state.cursorOriginalLine : state.cursorModifiedLine;
    if (line <= 1 && tracked > 1) line = tracked;
    if (line <= 1 && state.hunks && state.hunks.length > 0) {
      line = state.hunks[0].newStart + 1;
      if (isOriginal) line = mapOldLineToNew(state.hunks[0].oldStart + 1);
    } else if (isOriginal) {
      line = mapOldLineToNew(line);
    }
    post({ type: 'gotoFile', path: state.lastDiff.path, line: line });
  }
  $('confirmOk').addEventListener('click', function () { closeConfirm(true); });
  $('confirmCancel').addEventListener('click', function () { closeConfirm(false); });
  $('modalClose').addEventListener('click', hideModal);

  $('commitMsg').addEventListener('input', autoResizeCommitBox);
  autoResizeCommitBox();

  if (webview) webview.addEventListener('message', function (ev) { handleHostMessage(ev.data); });
  window.addEventListener('resize', function () { schedulePositionRevertButtons(); });

  // ---------- 启动 ----------
  window.MonacoEnvironment = {
    getWorkerUrl: function () { return location.origin + '/vs/base/worker/workerMain.js'; }
  };
  require.config({ paths: { vs: location.origin + '/vs' } });
  require(['vs/editor/editor.main'], function () {
    try { initMonaco(); } catch (e) { console.error(e); showToast('Monaco 初始化失败：' + e.message, true); }
  });
  post({ type: 'ready', view: VIEW });
})();
