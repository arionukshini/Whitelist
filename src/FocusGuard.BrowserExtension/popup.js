const statusText = document.querySelector("#status");
const state = document.querySelector("#state");
const stateText = document.querySelector("#state-text");
const remaining = document.querySelector("#remaining");
const detail = document.querySelector("#detail");
const progress = document.querySelector("#progress");
const sitesCard = document.querySelector("#sites-card");
const sites = document.querySelector("#sites");
const hint = document.querySelector("#hint");
const connectButton = document.querySelector("#connect");
let currentSession;
let ticker;

function setState(kind, text) {
  state.className = `pill ${kind}`;
  stateText.textContent = text;
}

function renderSites(session) {
  sites.replaceChildren(...(session.websites || []).map(site => {
    const item = document.createElement("li");
    const link = document.createElement("a");
    link.href = `https://${site.domain}/`;
    link.target = "_blank";
    link.textContent = site.domain;
    item.append(link);
    return item;
  }));
  sitesCard.hidden = !session.active || !session.websites?.length;
}

function tick() {
  const session = currentSession;
  if (!session?.active || !(Date.parse(session.endTime) > Date.now())) {
    setState("", "No active session");
    remaining.textContent = "--:--:--";
    detail.textContent = "Start a session from Whitelist Lock In on your PC.";
    progress.hidden = true;
    sitesCard.hidden = true;
    return;
  }

  const blocking = isBlockingNow(session);
  setState(blocking ? "on" : "break", blocking ? "Locked in" : "On a break");
  const start = Date.parse(session.startTime);
  const end = Date.parse(session.endTime);
  if (session.untilRestart) {
    remaining.textContent = formatClock(Date.now() - start);
    detail.textContent = "Elapsed · ends when you restart your PC";
    progress.hidden = true;
  } else {
    remaining.textContent = formatClock(end - Date.now());
    detail.textContent = blocking
      ? `Only allowed websites open until ${new Date(end).toLocaleTimeString([], { hour: "numeric", minute: "2-digit" })}.`
      : "Every website is open during your break.";
    if (Number.isFinite(start) && end > start) {
      progress.hidden = false;
      progress.firstElementChild.style.width = `${Math.min(100, Math.max(0, (Date.now() - start) / (end - start) * 100))}%`;
    }
  }
}

function render(session, connection) {
  currentSession = session;
  statusText.textContent = connection?.transport === "loopback" ? "Connected · local fallback" : "Connected to desktop";
  connectButton.hidden = true;
  hint.textContent = "";
  renderSites(session || {});
  tick();
  clearInterval(ticker);
  ticker = setInterval(tick, 1000);
}

function showDisconnected(message = "", technical = "") {
  clearInterval(ticker);
  currentSession = undefined;
  statusText.textContent = "Desktop disconnected";
  setState("", "Not connected");
  remaining.textContent = "--:--:--";
  detail.textContent = message || "Click Connect to reach Whitelist Lock In.";
  progress.hidden = true;
  sitesCard.hidden = true;
  hint.textContent = technical;
  connectButton.hidden = false;
}

async function connect() {
  connectButton.disabled = true;
  connectButton.textContent = "Connecting…";
  statusText.textContent = "Connecting to desktop…";
  try {
    const result = await connectToDesktop();
    render(result.desktopSession, result.connection);
  } catch (error) {
    showDisconnected(error.message, error.detail || "");
  } finally {
    connectButton.disabled = false;
    connectButton.textContent = "Connect to desktop";
  }
}

async function showLastStatus() {
  try {
    const saved = await chrome.storage.local.get(["connection", "desktopSession"]);
    if (saved.connection?.connected && Date.now() - saved.connection.checkedAt < 90_000) {
      render(saved.desktopSession, saved.connection);
    } else {
      await connect();
    }
  } catch { showDisconnected("The extension could not read its connection status."); }
}

connectButton.addEventListener("click", connect);
showLastStatus();
