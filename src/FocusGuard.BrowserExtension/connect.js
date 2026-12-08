// Shared by the popup and the welcome page: reads the desktop session and hands it to the service worker.
const nativeHostName = "com.whitelistlockin.host";
const sessionEndpoint = "http://127.0.0.1:47837/api/session";

function requestNativeSession() {
  return new Promise((resolve, reject) => {
    let port;
    try { port = chrome.runtime.connectNative(nativeHostName); }
    catch (error) { reject(error); return; }
    let settled = false;
    const timeout = setTimeout(() => finish(new Error("Native messaging host timed out.")), 7000);
    function finish(error, session) {
      if (settled) return;
      settled = true;
      clearTimeout(timeout);
      try { port.disconnect(); } catch { }
      if (error) reject(error); else resolve(session);
    }
    port.onMessage.addListener(message => message?.error
      ? finish(new Error(message.detail || message.error))
      : finish(null, message));
    port.onDisconnect.addListener(() => {
      if (!settled) finish(new Error(chrome.runtime.lastError?.message || "Native host disconnected."));
    });
    try { port.postMessage({ type: "get-session" }); }
    catch (error) { finish(error); }
  });
}

async function applySession(session, transport) {
  const state = await chrome.runtime.sendMessage({ type: "session-from-popup", session, transport });
  if (!state?.connection?.connected) throw new Error(state?.connection?.error || "The browser rules could not be updated.");
  return state;
}

/** Connects through the native host, falling back to the local loopback bridge. */
async function connectToDesktop() {
  try {
    return await applySession(await requestNativeSession(), "native");
  } catch (nativeError) {
    try {
      const response = await fetch(sessionEndpoint, { cache: "no-store", signal: AbortSignal.timeout(20_000) });
      if (!response.ok) throw new Error(`Desktop returned ${response.status}`);
      return await applySession(await response.json(), "loopback");
    } catch (loopbackError) {
      const error = new Error(String(nativeError).includes("not found")
        ? "The desktop bridge isn't registered. Open Whitelist Lock In → Websites and choose Set up for your browser, then reload this extension."
        : "Whitelist Lock In isn't reachable. Make sure the desktop app is running.");
      error.detail = `Native: ${String(nativeError)} · Local fallback: ${String(loopbackError)}`;
      throw error;
    }
  }
}

function isBlockingNow(session, now = Date.now()) {
  if (!session?.active) return false;
  const end = Date.parse(session.endTime);
  if (!(end > now)) return false;
  const start = Date.parse(session.startTime);
  if (!Number.isFinite(start)) return session.blocking !== false;
  const elapsed = now - start;
  const work = (session.workMinutes || 0) * 60_000;
  const rest = (session.breakMinutes || 0) * 60_000;
  if (session.breakMode === "pomodoro" && work > 0 && rest > 0) return elapsed % (work + rest) < work;
  if (session.breakMode === "allowance") return elapsed >= (session.allowanceMinutes || 0) * 60_000;
  return true;
}

function formatClock(ms) {
  if (!Number.isFinite(ms) || ms <= 0) return "00:00:00";
  const seconds = Math.floor(ms / 1000);
  return [Math.floor(seconds / 3600), Math.floor(seconds % 3600 / 60), seconds % 60]
    .map(value => String(value).padStart(2, "0")).join(":");
}
