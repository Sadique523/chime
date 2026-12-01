(function () {
  "use strict";

  const bridge = window.chrome && window.chrome.webview ? window.chrome.webview : null;

  let currentView = "feed";
  let state = {
    connection: {
      phase: "idle",
      statusText: "Starting Bluetooth",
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
    headerStatus: document.getElementById("headerStatus"),
    dndToggle: document.getElementById("dndToggle"),
    scene: document.getElementById("scene"),
    phoneSketch: document.getElementById("phoneSketch"),
    svgPhoneLabel: document.getElementById("svgPhoneLabel"),

    navBtns: Array.from(document.querySelectorAll("[data-view]")),
    views: {
      feed: document.getElementById("view-feed"),
      apps: document.getElementById("view-apps"),
      connect: document.getElementById("view-connect")
    },

    feedKicker: document.getElementById("feedKicker"),
    feedHeading: document.getElementById("feedHeading"),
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
    setTimeout(() => el.remove(), 2800);
  }

  function triggerPulse() {
    els.scene.classList.remove("scene--pulse");
    void els.scene.offsetWidth;
    els.scene.classList.add("scene--pulse");
  }

  function setView(viewName) {
    currentView = viewName;
    els.navBtns.forEach((btn) => {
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

  function renderHeaderAndScene() {
    const conn = state.connection;
    const isConnected = conn.phase === "connected";

    els.headerStatus.textContent = state.settings.doNotDisturb
      ? `${conn.statusText} · DND`
      : conn.statusText;

    els.dndToggle.setAttribute("aria-pressed", String(state.settings.doNotDisturb));
    els.dndToggle.classList.toggle("nav-btn--active", state.settings.doNotDisturb);
    els.dndToggle.textContent = state.settings.doNotDisturb ? "DND on" : "DND";

    els.scene.classList.toggle("scene--connected", isConnected);
    els.scene.classList.toggle("scene--waiting", !isConnected);
    els.svgPhoneLabel.textContent = conn.connectedDeviceName || "iPhone";
  }

  function renderFeed() {
    const conn = state.connection;
    const isConnected = conn.phase === "connected";
    const items = state.notifications || [];
    const activeCount = items.filter((n) => !n.dismissed).length;

    els.feedKicker.textContent = activeCount > 0 ? `Notifications · ${activeCount}` : "Notifications";
    if (isConnected) {
      els.feedHeading.textContent = activeCount > 0
        ? `Listening to ${conn.connectedDeviceName || "iPhone"}.`
        : "All caught up.";
      els.feedSubline.textContent = state.settings.doNotDisturb
        ? "Do Not Disturb is on — alerts collect here silently."
        : "New alerts appear as native Windows notifications.";
      els.btnGoConnect.hidden = true;
    } else {
      els.feedHeading.textContent = items.length > 0 ? "Recent alerts." : "Quiet for now.";
      els.feedSubline.textContent = conn.statusText || "Pair your iPhone over Bluetooth to mirror notifications.";
      els.btnGoConnect.hidden = false;
    }

    els.btnClearFeed.hidden = items.length === 0;
    els.feedEmpty.hidden = items.length > 0;
    els.feedList.textContent = "";

    for (const item of items) {
      const li = document.createElement("li");
      li.className = "feed__item" + (item.dismissed ? " feed__item--dismissed" : "");

      const title = document.createElement("span");
      title.className = "feed__title";
      title.textContent = item.title || item.appName || "Notification";
      li.appendChild(title);

      if (item.subtitle) {
        const sub = document.createElement("span");
        sub.className = "feed__subtitle";
        sub.textContent = item.subtitle;
        li.appendChild(sub);
      }

      if (item.message) {
        const body = document.createElement("span");
        body.className = "feed__body";
        body.textContent = item.message;
        li.appendChild(body);
      }

      const meta = document.createElement("div");
      meta.className = "feed__meta";

      const appSpan = document.createElement("span");
      appSpan.textContent = item.appName || item.appIdentifier || "iPhone";
      meta.appendChild(appSpan);

      const sep1 = document.createElement("span");
      sep1.className = "feed__sep";
      sep1.textContent = "·";
      meta.appendChild(sep1);

      const timeSpan = document.createElement("span");
      timeSpan.textContent = formatTime(item.receivedAt);
      meta.appendChild(timeSpan);

      if (item.dismissed) {
        const sep2 = document.createElement("span");
        sep2.className = "feed__sep";
        sep2.textContent = "·";
        meta.appendChild(sep2);

        const doneSpan = document.createElement("span");
        doneSpan.textContent = "Dismissed";
        meta.appendChild(doneSpan);
      } else {
        if (item.hasPositiveAction && item.positiveActionLabel) {
          const sepP = document.createElement("span");
          sepP.className = "feed__sep";
          sepP.textContent = "·";
          meta.appendChild(sepP);

          const posBtn = document.createElement("button");
          posBtn.type = "button";
          posBtn.className = "link feed__action";
          posBtn.textContent = item.positiveActionLabel;
          posBtn.addEventListener("click", () => {
            post({ type: "notificationAction", uid: item.uid, action: "positive" });
          });
          meta.appendChild(posBtn);
        }

        const sepN = document.createElement("span");
        sepN.className = "feed__sep";
        sepN.textContent = "·";
        meta.appendChild(sepN);

        const negBtn = document.createElement("button");
        negBtn.type = "button";
        negBtn.className = "link feed__action";
        negBtn.textContent = item.negativeActionLabel || "Dismiss";
        negBtn.addEventListener("click", () => {
          post({ type: "notificationAction", uid: item.uid, action: "negative" });
        });
        meta.appendChild(negBtn);
      }

      li.appendChild(meta);
      els.feedList.appendChild(li);
    }
  }

  function renderApps() {
    const rulesObj = state.settings.appRules || {};
    const rules = Object.values(rulesObj).sort((a, b) => {
      return new Date(b.lastSeen).getTime() - new Date(a.lastSeen).getTime();
    });

    els.appsEmpty.hidden = rules.length > 0;
    els.appsList.textContent = "";

    for (const rule of rules) {
      const li = document.createElement("li");
      li.className = "rows__item";

      const main = document.createElement("div");
      main.className = "rows__main";

      const title = document.createElement("span");
      title.className = "rows__title";
      title.textContent = rule.displayName || rule.appIdentifier;
      main.appendChild(title);

      const meta = document.createElement("span");
      meta.className = "rows__meta";
      meta.textContent = `${rule.appIdentifier}  ·  ${rule.count} alert${rule.count === 1 ? "" : "s"}`;
      main.appendChild(meta);

      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "link rows__ctrl" + (rule.muted ? " link--soft" : "");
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
      ? conn.connectedDeviceName || "iPhone connected"
      : conn.statusText || "Waiting for iPhone";

    if (adapter.available) {
      const parts = [adapter.adapterName || "Bluetooth Adapter"];
      parts.push(adapter.lowEnergySupported ? "BLE ready" : "BLE unavailable");
      parts.push(adapter.peripheralRoleSupported ? "Peripheral role supported" : "Peripheral role unavailable");
      els.connectSummary.textContent = parts.join("  ·  ");
    } else {
      els.connectSummary.textContent = adapter.error || "No Bluetooth LE adapter detected.";
    }

    const devices = conn.pairedDevices || [];
    els.devicesEmpty.hidden = devices.length > 0;
    els.devicesList.textContent = "";

    for (const dev of devices) {
      const li = document.createElement("li");
      li.className = "rows__item";

      const main = document.createElement("div");
      main.className = "rows__main";

      const title = document.createElement("span");
      title.className = "rows__title";
      title.textContent = dev.name || "Bluetooth device";
      main.appendChild(title);

      const meta = document.createElement("span");
      meta.className = "rows__meta";
      meta.textContent = dev.hasAncs
        ? "Connected · Sharing notifications"
        : dev.isConnected
          ? "Connected · Checking ANCS"
          : "Paired";
      main.appendChild(meta);

      const btn = document.createElement("button");
      btn.type = "button";
      if (dev.hasAncs) {
        btn.className = "link link--soft rows__ctrl";
        btn.textContent = "Active";
        btn.disabled = true;
      } else {
        btn.className = "link link--go rows__ctrl";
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
    els.btnToggleAdv.classList.toggle("link--soft", !conn.isAdvertising);

    els.btnToggleStartup.textContent = state.settings.startWithWindows ? "On" : "Off";
    els.btnToggleStartup.classList.toggle("link--soft", !state.settings.startWithWindows);

    const logs = conn.recentLogs || [];
    els.btLogs.textContent = logs.length > 0 ? logs.join("\n") : "Waiting for events…";
  }

  function renderAll() {
    renderHeaderAndScene();
    renderFeed();
    renderApps();
    renderConnect();
  }

  // Event wiring
  els.navBtns.forEach((btn) => {
    btn.addEventListener("click", () => setView(btn.dataset.view));
  });

  els.dndToggle.addEventListener("click", () => {
    const next = !state.settings.doNotDisturb;
    post({ type: "setDnd", value: next });
    showNotice(next ? "Do Not Disturb on" : "Do Not Disturb off");
  });

  els.btnGoConnect.addEventListener("click", () => setView("connect"));

  els.btnTestToast.addEventListener("click", () => {
    post({ type: "sendTestNotification" });
    showNotice("Sent preview notification");
  });

  els.btnClearFeed.addEventListener("click", () => {
    post({ type: "clearHistory" });
    showNotice("History cleared");
  });

  els.btnOpenBt.addEventListener("click", () => {
    post({ type: "openBluetoothSettings" });
  });

  els.btnRefreshDevices.addEventListener("click", () => {
    post({ type: "refreshDevices" });
    showNotice("Refreshed paired devices");
  });

  els.btnReconnect.addEventListener("click", () => {
    post({ type: "reconnect" });
    showNotice("Reconnecting…");
  });

  els.btnToggleAdv.addEventListener("click", () => {
    const next = !state.connection.isAdvertising;
    post({ type: "setAdvertising", value: next });
  });

  els.btnToggleStartup.addEventListener("click", () => {
    const next = !state.settings.startWithWindows;
    post({ type: "setStartup", value: next });
    showNotice(next ? "Will start with Windows" : "Removed from Windows startup");
  });

  els.phoneSketch.addEventListener("click", () => {
    post({ type: "reconnect" });
    showNotice("Checking iPhone connection…");
  });
  els.phoneSketch.addEventListener("keydown", (e) => {
    if (e.key === "Enter" || e.key === " ") {
      e.preventDefault();
      post({ type: "reconnect" });
      showNotice("Checking iPhone connection…");
    }
  });

  if (bridge) {
    bridge.addEventListener("message", (event) => {
      const msg = event.data;
      if (!msg || !msg.type) return;
      if (msg.type === "state" && msg.data) {
        state = msg.data;
        renderAll();
      } else if (msg.type === "pulse") {
        triggerPulse();
      }
    });
    post({ type: "ready" });
  } else {
    renderAll();
  }
})();
