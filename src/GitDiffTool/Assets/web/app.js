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
    state.editable = false;
    state.dirty = false;
    updateDirtyUi();
    if (state.diffEditor) {
      try { state.diffEditor.setModel(null); } catch (e) { }
    }
    disposeModels();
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

  function onDiff(msg) {
    if (!state.monacoReady) { state.pendingDiff = msg; return; }
    state.selected = { group: msg.group, path: msg.path };
    setHeaders(msg);
    $('diffTabBar').classList.remove('hidden');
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
    disposeModels();
    try { state.diffEditor.setModel(null); } catch (e) { }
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
    updateToolbar();
    requestAnimationFrame(function () {
      updateDiffStats();
      try { state.diffEditor.layout(); } catch (e) { }
      if (kept) restoreViewState(kept);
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
    return !!(state.monacoReady && state.lastDiff && !state.lastDiff.message && state.diffEditor);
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
    $('btnGotoFile').disabled = !nav;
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

  // ---------- toast / modal ----------
  var toastTimer = null;
  function showToast(text, error) {
    var t = $('toast');
    t.textContent = text || '';
    t.title = text || '';
    t.className = 'toast show' + (error ? ' error' : '');
    clearTimeout(toastTimer);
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
    state.sideBySide = !state.sideBySide;
    if (state.diffEditor) state.diffEditor.updateOptions({ renderSideBySide: state.sideBySide });
    $('btnInline').textContent = state.sideBySide ? '行内' : '并排';
    var hasDiff = state.lastDiff && $('placeholder').style.display === 'none';
    $('paneHeaders').style.display = (state.sideBySide && hasDiff) ? 'flex' : 'none';
    if (state.sideBySide && state.lastDiff && state.lastDiff.message) $('paneHeaders').style.display = 'flex';
  }

  // ---------- Monaco ----------
  function initMonaco() {
    monaco.editor.defineTheme('vs2026-dark', {
      base: 'vs-dark',
      inherit: true,
      rules: [],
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
    });
    state.diffEditor = monaco.editor.createDiffEditor($('editor'), {
      theme: 'vs2026-dark',
      automaticLayout: true,
      readOnly: true,
      originalEditable: false,
      renderSideBySide: true,
      renderOverviewRuler: true,
      renderIndicators: true,
      diffAlgorithm: 'advanced',
      ignoreTrimWhitespace: false,
      diffWordWrap: 'off',
      minimap: { enabled: false },
      scrollBeyondLastLine: false,
      smoothScrolling: true,
      fontFamily: 'Consolas, "Microsoft YaHei UI", monospace',
      fontSize: 13,
      lineHeight: 20,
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
    modified.onDidChangeCursorPosition(function () {
      var pos = modified.getPosition();
      if (pos) $('sbPos').textContent = '行: ' + pos.lineNumber + ', 列: ' + pos.column;
    });
    modified.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, function () { saveCurrent(); });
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
    if (!state.lastDiff) return;
    var line = 1;
    try {
      var pos = state.modifiedEditor ? state.modifiedEditor.getPosition() : null;
      if (pos) line = pos.lineNumber;
    } catch (e) { }
    post({ type: 'gotoFile', path: state.lastDiff.path, line: line });
  });
  $('confirmOk').addEventListener('click', function () { closeConfirm(true); });
  $('confirmCancel').addEventListener('click', function () { closeConfirm(false); });
  $('modalClose').addEventListener('click', hideModal);

  $('commitMsg').addEventListener('input', autoResizeCommitBox);
  autoResizeCommitBox();

  if (webview) webview.addEventListener('message', function (ev) { handleHostMessage(ev.data); });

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
