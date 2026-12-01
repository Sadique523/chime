(function () {
  "use strict";

  const page = document.getElementById("page");
  const laptopRig = document.getElementById("laptopRig");
  const replayBtn = document.getElementById("replayBtn");
  const zoomToggleBtn = document.getElementById("zoomToggleBtn");
  const winToast = document.getElementById("winToast");
  const trayChime = document.getElementById("trayChime");
  const trayClock = document.getElementById("trayClock");
  const toastApp = document.getElementById("toastApp");
  const toastTitle = document.getElementById("toastTitle");
  const toastBody = document.getElementById("toastBody");
  const toastTime = document.getElementById("toastTime");
  const toastDismiss = document.getElementById("toastDismiss");

  const samples = [
    { app: "Messages", title: "Maya", body: "Grabbing coffee downstairs, want one?", time: "now" },
    { app: "WhatsApp", title: "Alex", body: "Pushed the latest build—ready whenever you are.", time: "now" },
    { app: "Calendar", title: "Design Review", body: "Starts in 10 minutes · Room 4B", time: "1m" },
    { app: "Mail", title: "GitHub", body: "[chime] Release v1.0.0 ready to download", time: "2m" }
  ];

  const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  let sampleIdx = 0;
  let openTimer = null;
  let zoomTimer = null;
  let settleTimer = null;
  let toastStartTimer = null;
  let toastCycleTimer = null;

  function syncClock() {
    try {
      trayClock.textContent = new Date().toLocaleTimeString([], {
        hour: "numeric",
        minute: "2-digit"
      });
    } catch {
      trayClock.textContent = "9:41 PM";
    }
  }

  function updateZoomLabel() {
    zoomToggleBtn.textContent = page.classList.contains("is-zoomed") ? "Full view" : "Zoom in";
  }

  function renderToast(index) {
    const item = samples[index % samples.length];
    toastApp.textContent = item.app;
    toastTitle.textContent = item.title;
    toastBody.textContent = item.body;
    toastTime.textContent = item.time;
  }

  function pingTray() {
    trayChime.classList.add("is-ping");
    setTimeout(() => trayChime.classList.remove("is-ping"), 450);
  }

  function showNextToast(delayMs) {
    clearTimeout(toastCycleTimer);
    winToast.classList.remove("is-visible");

    toastCycleTimer = setTimeout(() => {
      renderToast(sampleIdx);
      sampleIdx = (sampleIdx + 1) % samples.length;
      pingTray();
      winToast.classList.add("is-visible");

      toastCycleTimer = setTimeout(() => {
        showNextToast(420);
      }, 4200);
    }, delayMs);
  }

  function clearSequenceTimers() {
    clearTimeout(openTimer);
    clearTimeout(zoomTimer);
    clearTimeout(settleTimer);
    clearTimeout(toastStartTimer);
    clearTimeout(toastCycleTimer);
  }

  function playSequence() {
    clearSequenceTimers();

    winToast.classList.remove("is-visible");
    page.classList.remove("is-open", "is-zoomed", "is-settled");
    laptopRig.style.setProperty("--tilt-x", "0deg");
    laptopRig.style.setProperty("--tilt-y", "0deg");
    updateZoomLabel();

    if (reducedMotion) {
      page.classList.add("is-open", "is-zoomed", "is-settled");
      updateZoomLabel();
      showNextToast(50);
      return;
    }

    // Force reflow so the closed lid starts cleanly at -87deg
    void page.offsetWidth;

    // Beat 1: Auto-open laptop lid from closed clamshell
    openTimer = setTimeout(() => {
      page.classList.add("is-open");
    }, 120);

    // Beat 2: Camera smoothly pushes into the bottom-right Windows notification corner
    zoomTimer = setTimeout(() => {
      page.classList.add("is-zoomed");
      updateZoomLabel();
    }, 1450);

    // Beat 3: Notification slides in right as camera arrives at the notification zone
    toastStartTimer = setTimeout(() => {
      showNextToast(0);
    }, 2250);

    settleTimer = setTimeout(() => {
      page.classList.add("is-settled");
    }, 3000);
  }

  // Subtle parallax tilt after camera settles
  if (!reducedMotion && window.matchMedia("(pointer: fine)").matches) {
    window.addEventListener("pointermove", (e) => {
      if (!page.classList.contains("is-settled")) return;
      const nx = (e.clientX / window.innerWidth) - 0.5;
      const ny = (e.clientY / window.innerHeight) - 0.5;
      const factor = page.classList.contains("is-zoomed") ? 1.4 : 2.8;
      laptopRig.style.setProperty("--tilt-y", `${(nx * factor).toFixed(2)}deg`);
      laptopRig.style.setProperty("--tilt-x", `${(-ny * factor * 0.75).toFixed(2)}deg`);
    });

    window.addEventListener("pointerleave", () => {
      laptopRig.style.setProperty("--tilt-x", "0deg");
      laptopRig.style.setProperty("--tilt-y", "0deg");
    });
  }

  zoomToggleBtn.addEventListener("click", () => {
    clearTimeout(zoomTimer);
    page.classList.add("is-open", "is-settled");
    page.classList.toggle("is-zoomed");
    updateZoomLabel();
  });

  toastDismiss.addEventListener("click", () => {
    showNextToast(320);
  });

  replayBtn.addEventListener("click", () => {
    sampleIdx = 0;
    playSequence();
  });

  syncClock();
  setInterval(syncClock, 30000);

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", playSequence);
  } else {
    playSequence();
  }
})();
