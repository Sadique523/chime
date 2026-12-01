(function () {
  "use strict";

  const page = document.getElementById("page");
  const laptopRig = document.getElementById("laptopRig");
  const zoomTouchBtn = document.getElementById("zoomTouchBtn");
  const zoomTouchLabel = document.getElementById("zoomTouchLabel");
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
  let nudgeHideTimer = null;
  let nudgeHovered = false;

  function showNudgeTemporarily(durationMs) {
    clearTimeout(nudgeHideTimer);
    zoomTouchBtn.classList.add("is-visible");
    if (nudgeHovered) return;
    nudgeHideTimer = setTimeout(() => {
      if (!nudgeHovered) {
        zoomTouchBtn.classList.remove("is-visible");
      }
    }, durationMs);
  }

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

  function updateZoomState() {
    const zoomed = page.classList.contains("is-zoomed");
    zoomTouchLabel.textContent = zoomed ? "Zoom out" : "Zoom in";
    zoomTouchBtn.setAttribute(
      "aria-label",
      zoomed ? "Zoom out to full laptop view" : "Zoom in to notification area"
    );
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
    clearTimeout(nudgeHideTimer);
  }

  function playSequence() {
    clearSequenceTimers();

    winToast.classList.remove("is-visible");
    zoomTouchBtn.classList.remove("is-visible");
    page.classList.remove("is-open", "is-zoomed", "is-settled");
    laptopRig.style.setProperty("--tilt-x", "0deg");
    laptopRig.style.setProperty("--tilt-y", "0deg");
    updateZoomState();

    if (reducedMotion) {
      page.classList.add("is-open", "is-zoomed", "is-settled");
      updateZoomState();
      showNextToast(50);
      showNudgeTemporarily(4500);
      return;
    }

    void page.offsetWidth;

    // Beat 1: Auto-open laptop lid from closed clamshell
    openTimer = setTimeout(() => {
      page.classList.add("is-open");
    }, 120);

    // Beat 2: Camera smoothly zooms into the bottom-right Windows notification corner
    zoomTimer = setTimeout(() => {
      page.classList.add("is-zoomed");
      updateZoomState();
    }, 1450);

    // Beat 3: Notification slides in right as camera arrives
    toastStartTimer = setTimeout(() => {
      showNextToast(0);
    }, 2250);

    settleTimer = setTimeout(() => {
      page.classList.add("is-settled");
      showNudgeTemporarily(4500);
    }, 2950);
  }

  // Subtle parallax tilt + gently reveal touch nudge on pointer move
  if (!reducedMotion && window.matchMedia("(pointer: fine)").matches) {
    window.addEventListener("pointermove", (e) => {
      if (!page.classList.contains("is-settled")) return;
      const nx = (e.clientX / window.innerWidth) - 0.5;
      const ny = (e.clientY / window.innerHeight) - 0.5;
      const factor = page.classList.contains("is-zoomed") ? 1.4 : 2.8;
      laptopRig.style.setProperty("--tilt-y", `${(nx * factor).toFixed(2)}deg`);
      laptopRig.style.setProperty("--tilt-x", `${(-ny * factor * 0.75).toFixed(2)}deg`);
      showNudgeTemporarily(3200);
    });

    window.addEventListener("pointerleave", () => {
      laptopRig.style.setProperty("--tilt-x", "0deg");
      laptopRig.style.setProperty("--tilt-y", "0deg");
    });
  }

  zoomTouchBtn.addEventListener("mouseenter", () => {
    nudgeHovered = true;
    clearTimeout(nudgeHideTimer);
    zoomTouchBtn.classList.add("is-visible");
  });

  zoomTouchBtn.addEventListener("mouseleave", () => {
    nudgeHovered = false;
    showNudgeTemporarily(2500);
  });

  function toggleZoom() {
    clearTimeout(zoomTimer);
    page.classList.add("is-open", "is-settled");
    page.classList.toggle("is-zoomed");
    updateZoomState();
    showNudgeTemporarily(3200);
  }

  zoomTouchBtn.addEventListener("click", (e) => {
    e.stopPropagation();
    toggleZoom();
  });

  // Clicking anywhere on the laptop screen / stage area toggles zoom in & out
  page.addEventListener("click", (e) => {
    if (e.target.closest("a, button")) return;
    toggleZoom();
  });

  toastDismiss.addEventListener("click", (e) => {
    e.stopPropagation();
    showNextToast(320);
  });

  syncClock();
  setInterval(syncClock, 30000);

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", playSequence);
  } else {
    playSequence();
  }
})();
