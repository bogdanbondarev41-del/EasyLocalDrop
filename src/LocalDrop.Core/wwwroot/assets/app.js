(function () {
  "use strict";

  const LARGE_PASTE_CHARS = 200000;
  const SVG_NS = "http://www.w3.org/2000/svg";
  const $ = (id) => document.getElementById(id);

  const state = {
    data: null,
    itemsSignature: "",
    transferRows: new Map(),
    uploads: new Map(),
    pendingText: null,
    textSendInFlight: null,
    activeTab: "files",
    sheetItemId: null,
    sheetLastFocus: null,
    copying: false,
    events: null,
    presence: "connecting",
    refreshTimer: 0,
    refreshInFlight: false,
    refreshQueued: false,
    revoked: false,
    toastTimer: 0
  };

  const numberFormat = new Intl.NumberFormat("ru-RU");
  const timeFormat = new Intl.DateTimeFormat("ru-RU", { hour: "2-digit", minute: "2-digit" });
  const dateFormat = new Intl.DateTimeFormat("ru-RU", { day: "2-digit", month: "2-digit" });

  // ---------------------------------------------------------------------
  // Small DOM and formatting helpers
  // ---------------------------------------------------------------------

  function icon(name, size = 18, cls = "icon") {
    const svg = document.createElementNS(SVG_NS, "svg");
    svg.setAttribute("class", cls);
    svg.setAttribute("width", String(size));
    svg.setAttribute("height", String(size));
    svg.setAttribute("aria-hidden", "true");
    const use = document.createElementNS(SVG_NS, "use");
    use.setAttribute("href", "/assets/icons.svg#i-" + name);
    svg.appendChild(use);
    return svg;
  }

  function appendChildren(node, kids) {
    for (const kid of kids.flat(Infinity)) {
      if (kid === null || kid === undefined || kid === false) continue;
      node.append(kid.nodeType ? kid : document.createTextNode(String(kid)));
    }
  }

  function h(tag, attrs, ...kids) {
    const node = document.createElement(tag);
    if (attrs) {
      for (const [key, value] of Object.entries(attrs)) {
        if (value === null || value === undefined || value === false) continue;
        if (key === "class") node.className = value;
        else if (key === "text") node.textContent = value;
        else if (key === "on") {
          for (const [eventName, handler] of Object.entries(value)) node.addEventListener(eventName, handler);
        } else if (value === true) node.setAttribute(key, "");
        else node.setAttribute(key, String(value));
      }
    }
    appendChildren(node, kids);
    return node;
  }

  function plural(n, one, few, many) {
    const mod10 = n % 10;
    const mod100 = n % 100;
    if (mod10 === 1 && mod100 !== 11) return one;
    if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return few;
    return many;
  }

  function formatBytes(value) {
    const n = Number(value) || 0;
    if (n < 1024) return Math.round(n) + " Б";
    const units = ["КБ", "МБ", "ГБ", "ТБ"];
    let v = n;
    let i = -1;
    do {
      v /= 1024;
      i += 1;
    } while (v >= 1024 && i < units.length - 1);
    const digits = v >= 100 ? 0 : 1;
    return v.toLocaleString("ru-RU", { minimumFractionDigits: digits, maximumFractionDigits: digits }) + " " + units[i];
  }

  function formatTime(iso) {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return "";
    const now = new Date();
    const sameDay = d.getFullYear() === now.getFullYear() && d.getMonth() === now.getMonth() && d.getDate() === now.getDate();
    if (sameDay) return timeFormat.format(d);
    return dateFormat.format(d) + ", " + timeFormat.format(d);
  }

  function showToast(message, tone = "ok") {
    const node = $("toast");
    node.textContent = message;
    node.dataset.tone = tone;
    node.classList.add("show");
    clearTimeout(state.toastTimer);
    state.toastTimer = setTimeout(() => node.classList.remove("show"), 3300);
  }

  function setPresence(kind, text) {
    state.presence = kind;
    const node = $("presence");
    node.dataset.state = kind;
    const labels = {
      connecting: "Подключаюсь…",
      online: "ПК на связи",
      reconnecting: "Переподключаюсь…",
      offline: "Нет связи"
    };
    $("presenceText").textContent = text || labels[kind] || labels.connecting;
  }

  function newId() {
    const bytes = new Uint8Array(16);
    if (window.crypto && window.crypto.getRandomValues) {
      window.crypto.getRandomValues(bytes);
    } else {
      for (let i = 0; i < bytes.length; i += 1) bytes[i] = Math.floor(Math.random() * 256);
    }
    let out = "";
    for (const b of bytes) out += b.toString(16).padStart(2, "0");
    return out;
  }

  // ---------------------------------------------------------------------
  // Tabs and composer
  // ---------------------------------------------------------------------

  function selectTab(which) {
    const isFiles = which === "files";
    state.activeTab = which;
    $("tabFiles").setAttribute("aria-selected", String(isFiles));
    $("tabText").setAttribute("aria-selected", String(!isFiles));
    $("tabFiles").tabIndex = isFiles ? 0 : -1;
    $("tabText").tabIndex = isFiles ? 0 : -1;
    $("panelFiles").hidden = !isFiles;
    $("panelText").hidden = isFiles;
  }

  function updateTextCount() {
    if (state.pendingText) {
      $("textCount").textContent = "";
      return;
    }
    const count = $("textInput").value.length;
    $("textCount").textContent = count === 0
      ? "0 символов"
      : numberFormat.format(count) + " " + plural(count, "символ", "символа", "символов");
  }

  function updateSendButton() {
    $("sendTextBtn").disabled = !!state.textSendInFlight || (!!state.pendingText ? false : $("textInput").value.length === 0);
  }

  function setPendingText(pending) {
    state.pendingText = pending || null;
    const card = $("largeTextCard");
    if (pending) {
      $("largeTextName").textContent = pending.title || "";
      $("largeTextMeta").textContent = (pending.kind === "file" ? "Текст из файла" : "Вставленный текст") + " · " + formatBytes(pending.size);
      card.hidden = false;
      $("textInput").hidden = true;
      $("textInput").value = "";
      $("textCount").textContent = "";
    } else {
      card.hidden = true;
      $("textInput").hidden = false;
      updateTextCount();
      $("textFileInput").value = "";
    }
    updateSendButton();
  }

  function onTextPaste(event) {
    const text = event.clipboardData && event.clipboardData.getData ? event.clipboardData.getData("text/plain") : "";
    if (!text || text.length <= LARGE_PASTE_CHARS) return;
    event.preventDefault();
    const prefix = $("textInput").value ? $("textInput").value + "\n" : "";
    const combined = prefix + text;
    setPendingText({
      kind: "string",
      text: combined,
      title: "Большой текст",
      size: new Blob([combined]).size
    });
    showToast("Большой текст готов к отправке");
  }

  // ---------------------------------------------------------------------
  // Uploads (XHR gives reliable upload progress; bodies are streamed by the browser)
  // ---------------------------------------------------------------------

  function runUpload(id, url, body, contentType, handlers = {}) {
    const xhr = new XMLHttpRequest();
    state.uploads.set(id, xhr);
    xhr.open("POST", url, true);
    xhr.setRequestHeader("Content-Type", contentType);
    xhr.setRequestHeader("X-LocalDrop-Client", "web");
    xhr.upload.addEventListener("progress", () => {
      if (!state.revoked) scheduleRefresh(70);
    });
    xhr.addEventListener("load", () => {
      state.uploads.delete(id);
      if (xhr.status >= 200 && xhr.status < 300) {
        let data = null;
        try { data = JSON.parse(xhr.responseText); } catch (_) { /* ignore */ }
        if (handlers.onSuccess) handlers.onSuccess(data || {});
        scheduleRefresh(0);
      } else if (xhr.status === 409) {
        scheduleRefresh(0);
      } else {
        let message = "Не удалось отправить. Попробуйте ещё раз";
        try {
          const data = JSON.parse(xhr.responseText);
          if (data && data.error) message = data.error;
        } catch (_) { /* ignore */ }
        showToast(message, "error");
        scheduleRefresh(0);
      }
      if (handlers.onSettled) handlers.onSettled(xhr.status);
    });
    xhr.addEventListener("error", () => {
      state.uploads.delete(id);
      setPresence("reconnecting");
      showToast("Связь с ПК пропала — переподключаюсь", "error");
      scheduleRefresh(800);
      if (handlers.onSettled) handlers.onSettled(-1);
    });
    xhr.addEventListener("abort", () => {
      state.uploads.delete(id);
      scheduleRefresh(0);
      if (handlers.onSettled) handlers.onSettled(-2);
    });
    xhr.send(body);
    scheduleRefresh(50);
    return xhr;
  }

  function uploadFile(file) {
    const id = newId();
    const url = "/api/upload?id=" + id + "&name=" + encodeURIComponent(file.name || "file");
    runUpload(id, url, file, "application/octet-stream", {
      onSuccess: () => showToast("Файл отправлен: " + file.name)
    });
  }

  function sendTextMessage() {
    if (state.textSendInFlight) return;
    const pending = state.pendingText;

    if (pending) {
      const id = newId();
      const title = pending.title || "Большой текст";
      const url = "/api/text?id=" + id + "&title=" + encodeURIComponent(title);
      const body = pending.kind === "file" ? pending.file : pending.text;
      state.textSendInFlight = id;
      updateSendButton();
      runUpload(id, url, body, "text/plain; charset=utf-8", {
        onSuccess: () => {
          if (state.pendingText === pending) setPendingText(null);
          showToast(pending.kind === "file" ? "Текст из файла отправлен на ПК" : "Текст отправлен на ПК");
        },
        onSettled: (status) => {
          if (state.textSendInFlight === id) state.textSendInFlight = null;
          updateSendButton();
          if (status === -2) showToast("Отправка отменена");
        }
      });
      return;
    }

    const text = $("textInput").value;
    if (text.length === 0) return;
    const id = newId();
    state.textSendInFlight = id;
    updateSendButton();
    runUpload(id, "/api/text?id=" + id, text, "text/plain; charset=utf-8", {
      onSuccess: () => {
        if ($("textInput").value === text) {
          $("textInput").value = "";
          updateTextCount();
        }
        showToast("Текст отправлен на ПК");
      },
      onSettled: (status) => {
        if (state.textSendInFlight === id) state.textSendInFlight = null;
        updateSendButton();
        if (status === -2) showToast("Отправка отменена");
      }
    });
  }

  async function cancelTransfer(id) {
    let ok = false;
    try {
      const res = await fetch("/api/transfers/" + encodeURIComponent(id) + "/cancel", {
        method: "POST",
        credentials: "same-origin",
        headers: { "X-LocalDrop-Client": "web" }
      });
      ok = res.ok;
    } catch (_) { /* ignore */ }

    const xhr = state.uploads.get(id);
    if (xhr) {
      try { xhr.abort(); } catch (_) { /* ignore */ }
      state.uploads.delete(id);
    }
    if (ok) showToast("Передача отменена");
    scheduleRefresh(0);
  }

  // ---------------------------------------------------------------------
  // Rendering transfers (keyed, patched in place so progress stays smooth)
  // ---------------------------------------------------------------------

  function buildTransferRow(transfer) {
    const nameEl = h("div", { class: "transfer-name" });
    const percentEl = h("span", { class: "transfer-percent" });
    const fillEl = h("div", { class: "lane-fill" });
    const laneEl = h("div", { class: "lane", "aria-hidden": "true" }, fillEl);
    const metaEl = h("div", { class: "transfer-meta" });
    const cancelEl = h("button", {
      class: "transfer-cancel",
      type: "button",
      on: {
        click: () => {
          cancelEl.disabled = true;
          cancelTransfer(transfer.id).finally(() => { cancelEl.disabled = false; });
        }
      }
    }, "Отменить");
    const root = h("article", { class: "transfer-card" },
      h("div", { class: "transfer-head" }, nameEl, percentEl),
      laneEl,
      h("div", { class: "transfer-foot" }, metaEl, cancelEl)
    );
    return { root, nameEl, percentEl, fillEl, laneEl, metaEl, cancelEl };
  }

  function updateTransferRow(row, t) {
    const total = Math.max(0, Number(t.totalBytes) || 0);
    const bytes = Math.max(0, Number(t.bytes) || 0);
    const fraction = total > 0 ? Math.max(0, Math.min(1, bytes / total)) : 0;
    row.nameEl.textContent = t.name || "Передача";
    row.fillEl.style.transform = "scaleX(" + fraction.toFixed(4) + ")";
    row.laneEl.dataset.indeterminate = total > 0 ? "false" : "true";
    row.percentEl.textContent = total > 0 ? Math.round(fraction * 100) + "%" : "…";
    let meta = (t.direction === "upload" ? "Телефон → ПК" : "ПК → телефон") + " · " + formatBytes(bytes);
    if (total > 0) meta += " из " + formatBytes(total);
    if (t.bytesPerSecond > 0) meta += " · " + formatBytes(t.bytesPerSecond) + "/с";
    row.metaEl.textContent = meta;
  }

  function syncTransfers(transfers) {
    const list = transfers || [];
    $("transfersSection").hidden = list.length === 0;
    $("transferCount").textContent = list.length ? String(list.length) : "";
    const seen = new Set();
    for (const t of list) {
      seen.add(t.id);
      let row = state.transferRows.get(t.id);
      if (!row) {
        row = buildTransferRow(t);
        state.transferRows.set(t.id, row);
        $("transferList").appendChild(row.root);
      }
      updateTransferRow(row, t);
    }
    for (const [id, row] of state.transferRows) {
      if (!seen.has(id)) {
        row.root.remove();
        state.transferRows.delete(id);
      }
    }
  }

  // ---------------------------------------------------------------------
  // Rendering items: incoming from PC, outgoing to PC
  // ---------------------------------------------------------------------

  function itemMeta(item) {
    const meta = h("p", { class: "item-meta" },
      item.kind === "text" ? "Текст" : "Файл",
      h("span", { class: "meta-sep", "aria-hidden": "true" }, "·"),
      formatBytes(item.size),
      h("span", { class: "meta-sep", "aria-hidden": "true" }, "·"),
      formatTime(item.createdAt),
      h("span", { class: "meta-sep", "aria-hidden": "true" }, "·")
    );
    if (item.downloadedAt) {
      meta.append(h("span", { class: "meta-status-ok" }, icon("check", 12), "Доставлено"));
    } else {
      meta.append(h("span", { class: "meta-new" }, "Новое"));
    }
    return meta;
  }

  function buildIncomingCard(item) {
    const isText = item.kind === "text";
    const active = !!item.active;
    const unavailable = item.available === false;

    let title;
    if (isText) {
      title = h("button", {
        class: "item-name item-title-btn",
        type: "button",
        on: { click: () => openTextSheet(item.id) }
      }, item.name || "Текст");
    } else {
      title = h("h3", { class: "item-name", text: item.name || "Файл" });
    }

    const head = h("div", { class: "item-head" },
      h("span", { class: "item-icon", "aria-hidden": "true" }, icon(isText ? "file-text" : "file", 19)),
      h("div", { class: "item-info" }, title, itemMeta(item))
    );

    const card = h("article", { class: "item-card", "data-item-id": item.id }, head);

    if (isText && item.snippet) {
      card.append(h("p", { class: "item-snippet", text: item.snippet }));
    }

    const actions = h("div", { class: "item-actions" });
    const downloadHref = "/api/items/" + encodeURIComponent(item.id) + "/download";

    if (isText) {
      actions.append(
        h("button", {
          class: "btn btn-primary",
          type: "button",
          disabled: unavailable,
          on: { click: () => openTextSheet(item.id) }
        }, icon("file-text", 16), unavailable ? "Текст недоступен" : "Открыть"),
        h("a", {
          class: "btn btn-secondary",
          href: downloadHref,
          download: "",
          "aria-label": "Скачать текст в TXT",
          on: { click: () => setTimeout(() => scheduleRefresh(0), 400) }
        }, icon("download", 16), "Скачать TXT")
      );
    } else if (unavailable) {
      actions.append(h("button", { class: "btn btn-primary", type: "button", disabled: true }, "Файл недоступен"));
    } else if (active) {
      actions.append(h("button", { class: "btn btn-primary", type: "button", disabled: true }, icon("download", 16), "Скачивается…"));
    } else {
      actions.append(h("a", {
        class: "btn btn-primary",
        href: downloadHref,
        download: "",
        "aria-label": (item.downloadedAt ? "Скачать ещё раз: " : "Скачать: ") + (item.name || "файл"),
        on: { click: () => setTimeout(() => scheduleRefresh(0), 400) }
      }, icon("download", 16), item.downloadedAt ? "Скачать ещё" : "Скачать"));
    }
    if (unavailable && isText) {
      const a = actions.querySelector("a");
      if (a) a.setAttribute("aria-disabled", "true");
    }
    card.append(actions);
    return card;
  }

  function renderIncoming(items) {
    const list = $("incomingList");
    list.replaceChildren();
    if (items.length === 0) {
      list.append(h("div", { class: "empty-state" },
        icon("inbox", 18),
        h("div", {}, h("strong", { text: "Пока пусто" }), "Всё, что отправит ПК, появится здесь.")
      ));
      return;
    }
    for (const item of items) list.append(buildIncomingCard(item));
  }

  function renderSent(items) {
    $("sentSection").hidden = items.length === 0;
    $("sentCount").textContent = items.length ? String(items.length) : "";
    const list = $("sentList");
    list.replaceChildren();
    for (const item of items) {
      list.append(h("div", { class: "plain-row" },
        h("span", { class: "plain-icon", "aria-hidden": "true" }, icon(item.kind === "text" ? "file-text" : "file", 16)),
        h("div", { class: "plain-info" },
          h("span", { class: "plain-name", text: item.name || (item.kind === "text" ? "Текст" : "Файл") }),
          h("span", { class: "plain-meta", text: (item.kind === "text" ? "Текст" : "Файл") + " · " + formatBytes(item.size) + " · " + formatTime(item.createdAt) })
        )
      ));
    }
  }

  function renderItems(items) {
    const incoming = items.filter((item) => item.fromPc);
    const sent = items.filter((item) => !item.fromPc);
    $("incomingCount").textContent = incoming.length ? String(incoming.length) : "";
    renderIncoming(incoming);
    renderSent(sent);
  }

  function renderAll(data) {
    const items = data.items || [];
    const signature = JSON.stringify(items.map((i) => [i.id, i.fromPc, i.kind, i.downloadedAt, i.active, i.available, i.name, i.size, i.snippet]));
    syncTransfers(data.transfers || []);
    if (signature !== state.itemsSignature) {
      state.itemsSignature = signature;
      renderItems(items);
    }
    if (state.sheetItemId && !items.some((i) => i.id === state.sheetItemId)) closeTextSheet();
  }

  // ---------------------------------------------------------------------
  // State refresh and live connection
  // ---------------------------------------------------------------------

  async function refreshState() {
    if (state.revoked) return;
    if (state.refreshInFlight) {
      state.refreshQueued = true;
      return;
    }
    state.refreshInFlight = true;
    try {
      const response = await fetch("/api/state", { cache: "no-store", credentials: "same-origin" });
      if (response.status === 401) {
        showRevoked();
        return;
      }
      if (!response.ok) throw new Error("state " + response.status);
      const data = await response.json();
      state.data = data;
      $("pcName").textContent = data.pcName ? "ПК · " + data.pcName : "";
      renderAll(data);
    } catch (_) {
      if (!state.revoked) setPresence("offline");
    } finally {
      state.refreshInFlight = false;
      if (state.refreshQueued) {
        state.refreshQueued = false;
        scheduleRefresh(30);
      }
    }
  }

  function scheduleRefresh(delay = 50) {
    if (state.revoked) return;
    clearTimeout(state.refreshTimer);
    state.refreshTimer = setTimeout(refreshState, delay);
  }

  function connectEvents() {
    if (state.revoked) return;
    if (state.events) {
      try { state.events.close(); } catch (_) { /* ignore */ }
    }
    const source = new EventSource("/api/events");
    state.events = source;
    source.onopen = () => {
      setPresence("online");
      scheduleRefresh(0);
    };
    source.onerror = () => {
      if (!state.revoked) setPresence("reconnecting");
    };
    source.addEventListener("changed", () => scheduleRefresh(45));
  }

  function showRevoked() {
    if (state.revoked) return;
    state.revoked = true;
    clearTimeout(state.refreshTimer);
    if (state.events) {
      try { state.events.close(); } catch (_) { /* ignore */ }
      state.events = null;
    }
    for (const xhr of state.uploads.values()) {
      try { xhr.abort(); } catch (_) { /* ignore */ }
    }
    state.uploads.clear();
    if (state.sheetItemId) closeTextSheet();
    setPresence("offline");
    $("revoked").hidden = false;
  }

  // ---------------------------------------------------------------------
  // Text sheet: preview, full copy, TXT download
  // ---------------------------------------------------------------------

  function openTextSheet(id) {
    const items = state.data ? state.data.items || [] : [];
    const item = items.find((i) => i.id === id);
    if (!item) return;

    state.sheetItemId = id;
    state.sheetLastFocus = document.activeElement;
    $("sheetTitle").textContent = item.name || "Текст";
    $("sheetMeta").textContent = "Текст · " + formatBytes(item.size) + " · " + formatTime(item.createdAt);
    $("sheetNote").hidden = true;
    $("sheetNote").textContent = "";
    $("sheetPreview").textContent = "Загружаю текст…";
    $("copyTextBtn").disabled = true;
    $("copyTextLabel").textContent = "Скопировать весь текст";
    $("downloadTextLink").href = "/api/items/" + encodeURIComponent(id) + "/download";
    $("sheetBody").scrollTop = 0;

    const layer = $("textSheet");
    layer.hidden = false;
    document.body.classList.add("sheet-open");
    requestAnimationFrame(() => {
      layer.classList.add("open");
      $("sheetClose").focus({ preventScroll: true });
    });
    loadTextPreview(id);
  }

  async function loadTextPreview(id) {
    try {
      const response = await fetch("/api/items/" + encodeURIComponent(id) + "/text", { cache: "no-store", credentials: "same-origin" });
      if (!response.ok) throw new Error("preview " + response.status);
      const data = await response.json();
      if (state.sheetItemId !== id) return;
      $("sheetPreview").textContent = data.preview || "";
      if (data.truncated) {
        $("sheetNote").hidden = false;
        $("sheetNote").textContent = "Показано начало — " + numberFormat.format(data.previewChars) + " " +
          plural(data.previewChars, "символ", "символа", "символов") + " из " + formatBytes(data.size) +
          ". Скопируйте или скачайте весь текст.";
      } else {
        $("sheetNote").hidden = true;
      }
      $("sheetBody").scrollTop = 0;
      $("copyTextBtn").disabled = false;
      scheduleRefresh(0);
    } catch (_) {
      if (state.sheetItemId === id) {
        const preview = $("sheetPreview");
        preview.replaceChildren();
        preview.append("Не удалось загрузить текст. Попробуйте закрыть окно и открыть его снова.");
      }
    }
  }

  function closeTextSheet() {
    if (!state.sheetItemId) return;
    state.sheetItemId = null;
    const layer = $("textSheet");
    layer.classList.remove("open");
    document.body.classList.remove("sheet-open");
    const lastFocus = state.sheetLastFocus;
    state.sheetLastFocus = null;
    setTimeout(() => {
      if (!layer.classList.contains("open")) layer.hidden = true;
    }, 320);
    if (lastFocus && typeof lastFocus.focus === "function") {
      try { lastFocus.focus({ preventScroll: true }); } catch (_) { /* ignore */ }
    }
  }

  function copyWithExecCommand(text) {
    const area = document.createElement("textarea");
    area.value = text;
    area.setAttribute("readonly", "");
    area.style.cssText = "position:fixed;top:0;left:0;width:1px;height:1px;padding:0;border:0;opacity:0;";
    document.body.appendChild(area);
    let copied = false;
    try {
      area.focus({ preventScroll: true });
      area.select();
      area.setSelectionRange(0, area.value.length);
      copied = document.execCommand("copy");
    } catch (_) {
      copied = false;
    }
    area.remove();
    if (!copied) {
      // iOS Safari can refuse a read-only textarea; a brief contenteditable pre works there.
      try {
        const pre = document.createElement("pre");
        pre.textContent = text;
        pre.contentEditable = "true";
        pre.style.cssText = "position:fixed;top:0;left:0;width:1px;height:1px;overflow:hidden;opacity:0;";
        document.body.appendChild(pre);
        const range = document.createRange();
        range.selectNodeContents(pre);
        const selection = window.getSelection();
        selection.removeAllRanges();
        selection.addRange(range);
        copied = document.execCommand("copy");
        selection.removeAllRanges();
        pre.remove();
      } catch (_) {
        copied = false;
      }
    }
    return copied;
  }

  // On an HTTP LAN origin the async Clipboard API is unavailable, but a one-shot copy
  // event can still hand the full text to the browser clipboard. This avoids stuffing
  // huge strings into a textarea and selecting tens of megabytes of DOM.
  function copyViaCopyEvent(text) {
    let handled = false;
    const onCopy = (event) => {
      try {
        if (!event.clipboardData) return;
        event.clipboardData.setData("text/plain", text);
        event.preventDefault();
        handled = true;
      } catch (_) {
        handled = false;
      }
    };
    document.addEventListener("copy", onCopy, true);
    try {
      const ok = document.execCommand("copy");
      return ok && handled;
    } catch (_) {
      return false;
    } finally {
      document.removeEventListener("copy", onCopy, true);
    }
  }

  async function copyFullText() {
    if (state.copying || !state.sheetItemId) return;
    const id = state.sheetItemId;
    state.copying = true;
    const button = $("copyTextBtn");
    const label = $("copyTextLabel");
    button.disabled = true;
    label.textContent = "Копирую…";
    let copied = false;
    try {
      const response = await fetch("/api/items/" + encodeURIComponent(id) + "/download?inline=1", {
        cache: "no-store",
        credentials: "same-origin"
      });
      if (!response.ok) throw new Error("download " + response.status);

      if (window.ClipboardItem && navigator.clipboard && navigator.clipboard.write) {
        try {
          const blob = await response.clone().blob();
          await navigator.clipboard.write([new ClipboardItem({ "text/plain": blob })]);
          copied = true;
        } catch (_) { /* insecure LAN origin or browser refusal: use fallback */ }
      }
      if (!copied) {
        const text = await response.text();
        if (navigator.clipboard && navigator.clipboard.writeText) {
          try {
            await navigator.clipboard.writeText(text);
            copied = true;
          } catch (_) { copied = false; }
        }
        if (!copied) copied = copyViaCopyEvent(text);
        if (!copied && text.length <= 16000000) copied = copyWithExecCommand(text);
      }
      showToast(copied ? "Весь текст скопирован" : "Браузер не дал скопировать. Скачайте TXT", copied ? "ok" : "error");
      scheduleRefresh(0);
    } catch (_) {
      showToast("Не удалось получить текст с ПК", "error");
    } finally {
      state.copying = false;
      if (state.sheetItemId) {
        button.disabled = false;
        label.textContent = "Скопировать весь текст";
      } else {
        label.textContent = "Скопировать весь текст";
      }
    }
  }

  // ---------------------------------------------------------------------
  // VivoBrowser -> Chrome handoff
  // ---------------------------------------------------------------------

  async function openInChrome() {
    const button = $("openChromeBtn");
    if (button.disabled) return;
    button.disabled = true;
    button.textContent = "Открываю Chrome…";
    $("openChromeFallback").hidden = true;
    try {
      const response = await fetch("/api/handoff", {
        method: "POST",
        credentials: "same-origin",
        headers: { "X-LocalDrop-Client": "web" }
      });
      if (!response.ok) throw new Error("handoff " + response.status);
      const data = await response.json();
      const url = new URL(data.path, location.href).href;
      const fallback = $("openChromeFallback");
      fallback.href = url;
      fallback.hidden = false;
      const rest = url.replace(/^https?:\/\//i, "");
      location.href = "intent://" + rest +
        "#Intent;scheme=http;package=com.android.chrome;S.browser_fallback_url=" +
        encodeURIComponent(url) + ";end";
    } catch (_) {
      showToast("Не получилось открыть Chrome. Попробуйте ещё раз", "error");
    } finally {
      setTimeout(() => {
        button.disabled = false;
        button.textContent = "Открыть в Chrome";
      }, 4000);
    }
  }

  function setupBrowserHint() {
    if (!/VivoBrowser/i.test(navigator.userAgent || "")) return;
    $("browserHint").hidden = false;
    $("openChromeBtn").addEventListener("click", openInChrome);
  }

  // ---------------------------------------------------------------------
  // Wiring
  // ---------------------------------------------------------------------

  function trapSheetFocus(event) {
    if (event.key === "Escape") {
      event.preventDefault();
      closeTextSheet();
      return;
    }
    if (event.key !== "Tab") return;
    const layer = $("textSheet");
    const focusable = Array.from(layer.querySelectorAll('button:not([disabled]), a[href], [tabindex="0"]'))
      .filter((el) => el.offsetParent !== null);
    if (focusable.length === 0) return;
    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    }
  }

  function init() {
    $("tabFiles").addEventListener("click", () => selectTab("files"));
    $("tabText").addEventListener("click", () => selectTab("text"));
    document.querySelector(".tabs").addEventListener("keydown", (event) => {
      if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
      event.preventDefault();
      const next = state.activeTab === "files" ? "text" : "files";
      selectTab(next);
      (next === "files" ? $("tabFiles") : $("tabText")).focus();
    });

    $("chooseFiles").addEventListener("click", () => $("fileInput").click());
    $("fileInput").addEventListener("change", () => {
      const files = Array.from($("fileInput").files || []);
      $("fileInput").value = "";
      if (files.length === 0) return;
      if (files.length > 1) showToast("Отправляю файлов: " + files.length);
      for (const file of files) uploadFile(file);
    });

    $("textInput").addEventListener("input", () => {
      updateTextCount();
      updateSendButton();
    });
    $("textInput").addEventListener("paste", onTextPaste);

    $("chooseTextFile").addEventListener("click", () => $("textFileInput").click());
    $("textFileInput").addEventListener("change", () => {
      const file = $("textFileInput").files && $("textFileInput").files[0];
      if (!file) return;
      setPendingText({
        kind: "file",
        file,
        title: file.name.replace(/\.txt$/i, "") || file.name,
        size: file.size
      });
      $("textFileInput").value = "";
    });
    $("clearLargeText").addEventListener("click", () => {
      if (state.textSendInFlight) return;
      setPendingText(null);
    });
    $("sendTextBtn").addEventListener("click", sendTextMessage);

    $("sheetClose").addEventListener("click", closeTextSheet);
    $("sheetBackdrop").addEventListener("click", closeTextSheet);
    $("copyTextBtn").addEventListener("click", copyFullText);
    $("downloadTextLink").addEventListener("click", () => setTimeout(() => scheduleRefresh(0), 500));
    document.addEventListener("keydown", trapSheetFocus);
    $("sheetBody").addEventListener("keydown", (event) => {
      if (event.key === "Escape") {
        event.preventDefault();
        closeTextSheet();
      }
    });

    document.addEventListener("visibilitychange", () => {
      if (document.hidden || state.revoked) return;
      scheduleRefresh(0);
      if (!state.events || state.events.readyState === EventSource.CLOSED) connectEvents();
    });
    window.addEventListener("online", () => scheduleRefresh(0));

    setupBrowserHint();
    updateTextCount();
    updateSendButton();
    setPresence("connecting");
    refreshState();
    connectEvents();
    setInterval(() => {
      if (!document.hidden && !state.revoked) scheduleRefresh(0);
    }, 4000);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
  } else {
    init();
  }
})();
