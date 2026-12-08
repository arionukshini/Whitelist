const hostLabel = document.querySelector("#host");
const remaining = document.querySelector("#remaining");
const timerLabel = document.querySelector("#timer-label");
const state = document.querySelector("#state");
const stateText = document.querySelector("#state-text");
const progress = document.querySelector("#progress");
const allowed = document.querySelector("#allowed");
const sites = document.querySelector("#sites");
let session;

// The block rule passes the original address after "#".
let blockedUrl = location.hash.slice(1);
try { blockedUrl = decodeURIComponent(blockedUrl); } catch { }
try {
  if (blockedUrl) hostLabel.textContent = new URL(blockedUrl).hostname.replace(/^www\./, "");
} catch { }

document.querySelector("#back").addEventListener("click", () => {
  if (history.length > 1) history.back();
  else window.close();
});

function tick() {
  if (!session?.active) return;
  const start = Date.parse(session.startTime);
  const end = Date.parse(session.endTime);
  if (session.untilRestart) {
    timerLabel.textContent = "UNTIL YOU RESTART";
    remaining.textContent = formatClock(Date.now() - start);
  } else {
    remaining.textContent = formatClock(end - Date.now());
    if (Number.isFinite(start) && end > start) {
      progress.hidden = false;
      progress.firstElementChild.style.width = `${Math.min(100, Math.max(0, (Date.now() - start) / (end - start) * 100))}%`;
    }
  }
  const blocking = isBlockingNow(session);
  state.className = `pill ${blocking ? "on" : "break"}`;
  stateText.textContent = blocking ? "Locked in" : "On a break";
  // A break started (or the session ended) while this tab was open: let the page load again.
  // The guard stops a reload loop if the worker hasn't removed its rules yet.
  const lastRetry = Number(sessionStorage.getItem("retry-at") || 0);
  if (!blocking && blockedUrl.startsWith("http") && Date.now() - lastRetry > 10_000) {
    sessionStorage.setItem("retry-at", String(Date.now()));
    chrome.runtime.sendMessage({ type: "connect-desktop" }).finally(() => location.replace(blockedUrl));
  }
}

chrome.storage.local.get("desktopSession").then(saved => {
  session = saved.desktopSession;
  const list = session?.websites || [];
  sites.replaceChildren(...list.map(site => {
    const item = document.createElement("li");
    const link = document.createElement("a");
    link.href = `https://${site.domain}/`;
    link.textContent = site.domain;
    item.append(link);
    return item;
  }));
  allowed.hidden = list.length === 0;
  tick();
  setInterval(tick, 1000);
}).catch(() => { });
