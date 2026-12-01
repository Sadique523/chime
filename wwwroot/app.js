(function () {
  "use strict";

  const bridge = window.chrome && window.chrome.webview ? window.chrome.webview : null;

  let state = {
    connection: {
      phase: "idle",
      statusText: "Waiting for iPhone",
      connectedDeviceId: null,
      connectedDeviceName: null,
      isAdvertising: false,
      adapter: { available: false, lowEnergySupported: false, peripheralRoleSupported: false, adapterName: "" },
      pairedDevices: [],
      recentLogs: []
    },
    settings: {
      doNotDisturb: false,
      startWithWindows: false,
      autoAdvertise: true,
      appRules: {}
    },
    notifications: []
  };

  const els = {
    statusButton: document.getElementById("statusButton"),
    statusLabel: document.getElementById("statusLabel"),
    dndToggle: document.getElementById("dndToggle"),
    feedCount: document.getElementById("feedCount"),

    tabs: Array.from(document.querySelectorAll("[data-view]")),
    views: {
      feed: document.getElementById("view-feed"),
      apps: document.getElementById("view-apps"),
      connect: document.getElementById("view-connect")
    },

    feedSubline: document.getElementById("feedSubline"),
    btnGoConnect: document.getElementById("btnGoConnect"),
    btnTestToast: document.getElementById("btnTestToast"),
    btnClearFeed: document.getElementById("btnClearFeed"),
    feedList: document.getElementById("feedList"),
    feedEmpty: document.getElementById("feedEmpty"),

    appsList: document.getElementById("appsList"),
    appsEmpty: document.getElementById("appsEmpty"),

    connectHeading: document.getElementById("connectHeading"),
    connectSummary: document.getElementById("connectSummary"),
    connectStateBtn: document.getElementById("connectStateBtn"),
    connectStateLabel: document.getElementById("connectStateLabel"),
    btnOpenBt: document.getElementById("btnOpenBt"),
    btnRefreshDevices: document.getElementById("btnRefreshDevices"),
    btnReconnect: document.getElementById("btnReconnect"),
    devicesList: document.getElementById("devicesList"),
    devicesEmpty: document.getElementById("devicesEmpty"),
    btnToggleAdv: document.getElementById("btnToggleAdv"),
    btnToggleStartup: document.getElementById("btnToggleStartup"),
    btLogs: document.getElementById("btLogs"),
    notices: document.getElementById("notices")
  };

  function post(payload) {
    if (bridge) {
      bridge.postMessage(payload);
    }
  }

  function showNotice(text) {
    const el = document.createElement("div");
    el.className = "toast";
    el.textContent = text;
    els.notices.appendChild(el);
    setTimeout(() => el.remove(), 2200);
  }

  function setView(viewName) {
    els.tabs.forEach((btn) => {
      if (btn.dataset.view === viewName) {
        btn.setAttribute("aria-current", "page");
      } else {
        btn.removeAttribute("aria-current");
      }
    });
    Object.entries(els.views).forEach(([key, section]) => {
      section.hidden = key !== viewName;
    });
    window.scrollTo({ top: 0, behavior: "instant" });
  }

  function formatTime(iso) {
    try {
      const d = new Date(iso);
      return d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
    } catch {
      return "";
    }
  }

  function applyStatusButton(buttonEl, labelEl, conn) {
    buttonEl.classList.remove("status-btn--connected", "status-btn--connecting", "status-btn--waiting", "status-btn--error");

    if (conn.phase === "connected") {
      buttonEl.classList.add("status-btn--connected");
      labelEl.textContent = "Connected";
      buttonEl.title = `Connected to ${conn.connectedDeviceName || "iPhone"}`;
    } else if (conn.phase === "connecting") {
      buttonEl.classList.add("status-btn--connecting");
      labelEl.textContent = "Connecting";
      buttonEl.title = conn.statusText || "Connecting to iPhone";
    } else if (conn.phase === "error") {
      buttonEl.classList.add("status-btn--error");
      labelEl.textContent = "Unavailable";
      buttonEl.title = conn.statusText || "Bluetooth unavailable";
    } else {
      buttonEl.classList.add("status-btn--waiting");
      labelEl.textContent = "Not connected";
      buttonEl.title = conn.statusText || "Waiting for iPhone";
    }
  }

  function renderHeader() {
    const conn = state.connection;
    applyStatusButton(els.statusButton, els.statusLabel, conn);
    applyStatusButton(els.connectStateBtn, els.connectStateLabel, conn);

    els.dndToggle.setAttribute("aria-pressed", String(state.settings.doNotDisturb));
    els.dndToggle.classList.toggle("icon-pill--active", state.settings.doNotDisturb);
    els.dndToggle.textContent = state.settings.doNotDisturb ? "DND on" : "DND";
  }

  function renderFeed() {
    const conn = state.connection;
    const isConnected = conn.phase === "connected";
    const items = state.notifications || [];
    const activeCount = items.filter((n) => !n.dismissed).length;

    els.feedCount.hidden = activeCount === 0;
    els.feedCount.textContent = String(activeCount);

    if (isConnected) {
      els.feedSubline.textContent = state.settings.doNotDisturb
        ? `Connected to ${conn.connectedDeviceName || "iPhone"} · Do Not Disturb is on.`
        : `Listening to ${conn.connectedDeviceName || "iPhone"}.`;
      els.btnGoConnect.hidden = true;
    } else {
      els.feedSubline.textContent = conn.statusText || "Pair your iPhone over Bluetooth to mirror notifications.";
      els.btnGoConnect.hidden = false;
    }

    els.btnClearFeed.hidden = items.length === 0;
    els.feedEmpty.hidden = items.length > 0;
    els.feedList.textContent = "";

    for (const item of items) {
      const li = document.createElement("li");
      li.className = "feed__item" + (item.dismissed ? " feed__item--dismissed" : "");

      const top = document.createElement("div");
      top.className = "feed__top";

      const app = document.createElement("span");
      app.className = "feed__app";
      app.textContent = item.appName || item.appIdentifier || "iPhone";
      top.appendChild(app);

      const time = document.createElement("span");
      time.className = "feed__time";
      time.textContent = formatTime(item.receivedAt);
      top.appendChild(time);
      li.appendChild(top);

      const title = document.createElement("div");
      title.className = "feed__title";
      title.textContent = item.title || item.appName || "Notification";
      li.appendChild(title);

      if (item.subtitle) {
        const sub = document.createElement("div");
        sub.className = "feed__subtitle";
        sub.textContent = item.subtitle;
        li.appendChild(sub);
      }

      if (item.message) {
        const body = document.createElement("div");
        body.className = "feed__body";
        body.textContent = item.message;
        li.appendChild(body);
      }

      const footer = document.createElement("div");
      footer.className = "feed__footer";

      if (item.dismissed) {
        const lbl = document.createElement("span");
        lbl.className = "feed__dismissed-label";
        lbl.textContent = "Dismissed";
        footer.appendChild(lbl);
      } else {
        if (item.hasPositiveAction && item.positiveActionLabel) {
          const posBtn = document.createElement("button");
          posBtn.type = "button";
          posBtn.className = "btn";
          posBtn.textContent = item.positiveActionLabel;
          posBtn.addEventListener("click", () => {
            post({ type: "notificationAction", uid: item.uid, action: "positive" });
          });
          footer.appendChild(posBtn);
        }

        const negBtn = document.createElement("button");
        negBtn.type = "button";
        negBtn.className = "btn btn--ghost";
        negBtn.textContent = item.negativeActionLabel || "Dismiss";
        negBtn.addEventListener("click", () => {
          post({ type: "notificationAction", uid: item.uid, action: "negative" });
        });
        footer.appendChild(negBtn);
      }

      li.appendChild(footer);
      els.feedList.appendChild(li);
    }
  }

  function renderApps() {
    const rules = Object.values(state.settings.appRules || {}).sort((a, b) => {
      return new Date(b.lastSeen).getTime() - new Date(a.lastSeen).getTime();
    });

    els.appsEmpty.hidden = rules.length > 0;
    els.appsList.textContent = "";

    for (const rule of rules) {
      const li = document.createElement("li");
      li.className = "row";

      const main = document.createElement("div");
      main.className = "row__main";

      const title = document.createElement("span");
      title.className = "row__title";
      title.textContent = rule.displayName || rule.appIdentifier;
      main.appendChild(title);

      const meta = document.createElement("span");
      meta.className = "row__meta";
      meta.textContent = `${rule.appIdentifier} · ${rule.count} alert${rule.count === 1 ? "" : "s"}`;
      main.appendChild(meta);

      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "btn" + (rule.muted ? " btn--muted" : "");
      btn.textContent = rule.muted ? "Muted" : "Allowed";
      btn.addEventListener("click", () => {
        const nextMuted = !rule.muted;
        post({ type: "setAppMuted", appIdentifier: rule.appIdentifier, muted: nextMuted });
        showNotice(`${rule.displayName || rule.appIdentifier} ${nextMuted ? "muted" : "allowed"}`);
      });

      li.appendChild(main);
      li.appendChild(btn);
      els.appsList.appendChild(li);
    }
  }

  function renderConnect() {
    const conn = state.connection;
    const adapter = conn.adapter || {};

    els.connectHeading.textContent = conn.phase === "connected"
      ? conn.connectedDeviceName || "iPhone"
      : conn.statusText || "Waiting for iPhone";

    if (adapter.available) {
      const parts = [adapter.adapterName || "Bluetooth Adapter"];
      parts.push(adapter.lowEnergySupported ? "BLE ready" : "BLE unavailable");
      parts.push(adapter.peripheralRoleSupported ? "Peripheral supported" : "Peripheral unavailable");
      els.connectSummary.textContent = parts.join(" · ");
    } else {
      els.connectSummary.textContent = adapter.error || "No Bluetooth LE adapter detected.";
    }

    const devices = conn.pairedDevices || [];
    els.devicesEmpty.hidden = devices.length > 0;
    els.devicesList.textContent = "";

    for (const dev of devices) {
      const li = document.createElement("li");
      li.className = "row";

      const main = document.createElement("div");
      main.className = "row__main";

      const title = document.createElement("span");
      title.className = "row__title";
      title.textContent = dev.name || "Bluetooth device";
      main.appendChild(title);

      const meta = document.createElement("span");
      meta.className = "row__meta";
      meta.textContent = dev.hasAncs
        ? "Sharing notifications"
        : dev.isConnected
          ? "Connected · Checking ANCS"
          : "Paired";
      main.appendChild(meta);

      const btn = document.createElement("button");
      btn.type = "button";
      if (dev.hasAncs) {
        btn.className = "btn btn--active-green";
        btn.innerHTML = '<span class="status-dot" style="background:var(--green-dot)"></span>Connected';
        btn.disabled = true;
      } else {
        btn.className = "btn";
        btn.textContent = "Connect";
        btn.addEventListener("click", () => {
          post({ type: "connectDevice", deviceId: dev.id });
          showNotice(`Connecting to ${dev.name}…`);
        });
      }

      li.appendChild(main);
      li.appendChild(btn);
      els.devicesList.appendChild(li);
    }

    els.btnToggleAdv.textContent = conn.isAdvertising ? "On" : "Off";
    els.btnToggleAdv.classList.toggle("btn--muted", !conn.isAdvertising);

    els.btnToggleStartup.textContent = state.settings.startWithWindows ? "On" : "Off";
    els.btnToggleStartup.classList.toggle("btn--muted", !state.settings.startWithWindows);

    const logs = conn.recentLogs || [];
    els.btLogs.textContent = logs.length > 0 ? logs.join("\n") : "Waiting for events…";
  }

  function renderAll() {
    renderHeader();
    renderFeed();
    renderApps();
    renderConnect();
  }

  els.tabs.forEach((btn) => {
    btn.addEventListener("click", () => setView(btn.dataset.view));
  });

  els.statusButton.addEventListener("click", () => setView("connect"));
  els.connectStateBtn.addEventListener("click", () => {
    post({ type: "reconnect" });
    showNotice("Checking iPhone connection…");
  });

  els.dndToggle.addEventListener("click", () => {
    const next = !state.settings.doNotDisturb;
    post({ type: "setDnd", value: next });
    showNotice(next ? "Do Not Disturb on" : "Do Not Disturb off");
  });

  els.btnGoConnect.addEventListener("click", () => setView("connect"));

  els.btnTestToast.addEventListener("click", () => {
    post({ type: "sendTestNotification" });
    showNotice("Sent test notification");
  });

  els.btnClearFeed.addEventListener("click", () => {
    post({ type: "clearHistory" });
    showNotice("Cleared");
  });

  els.btnOpenBt.addEventListener("click", () => {
    post({ type: "openBluetoothSettings" });
  });

  els.btnRefreshDevices.addEventListener("click", () => {
    post({ type: "refreshDevices" });
    showNotice("Refreshed");
  });

  els.btnReconnect.addEventListener("click", () => {
    post({ type: "reconnect" });
    showNotice("Reconnecting…");
  });

  els.btnToggleAdv.addEventListener("click", () => {
    post({ type: "setAdvertising", value: !state.connection.isAdvertising });
  });

  els.btnToggleStartup.addEventListener("click", () => {
    const next = !state.settings.startWithWindows;
    post({ type: "setStartup", value: next });
    showNotice(next ? "Starts with Windows" : "Removed from startup");
  });

  if (bridge) {
    bridge.addEventListener("message", (event) => {
      const msg = event.data;
      if (!msg || !msg.type) return;
      if (msg.type === "state" && msg.data) {
        state = msg.data;
        renderAll();
      }
    });
    post({ type: "ready" });
  } else {
    renderAll();
  }
})();
