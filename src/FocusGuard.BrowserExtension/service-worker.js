const sessionEndpoint = "http://127.0.0.1:47837/api/session";
const nativeHostName = "com.whitelistlockin.host";
const blockRuleId = 1;
const allowRuleIdBase = 100;
const syncAlarm = "desktop-session-sync";
const expiryAlarm = "focus-session-expiry";
const changeAlarm = "focus-session-change";
let syncInFlight;

// ── Schedule (mirrors FocusSchedule in the desktop app so breaks work offline) ──

function isBlockingAt(session, now = Date.now()) {
  if (!session?.active) return false;
  const end = Date.parse(session.endTime);
  if (!Number.isFinite(end) || end <= now) return false;
  const start = Date.parse(session.startTime);
  if (!Number.isFinite(start)) return session.blocking !== false;
  const elapsed = now - start;
  if (elapsed < 0) return false;
  const work = (session.workMinutes || 0) * 60_000;
  const rest = (session.breakMinutes || 0) * 60_000;
  if (session.breakMode === "pomodoro" && work > 0 && rest > 0) return elapsed % (work + rest) < work;
  if (session.breakMode === "allowance") return elapsed >= (session.allowanceMinutes || 0) * 60_000;
  return true;
}

function nextChangeAt(session, now = Date.now()) {
  const end = Date.parse(session?.endTime);
  if (!Number.isFinite(end)) return undefined;
  const start = Date.parse(session.startTime);
  if (!Number.isFinite(start) || now >= end) return end;
  const elapsed = now - start;
  const work = (session.workMinutes || 0) * 60_000;
  const rest = (session.breakMinutes || 0) * 60_000;
  let next = end;
  if (session.breakMode === "pomodoro" && work > 0 && rest > 0) {
    const cycleStart = start + Math.floor(elapsed / (work + rest)) * (work + rest);
    next = now < cycleStart + work ? cycleStart + work : cycleStart + work + rest;
  } else if (session.breakMode === "allowance") {
    const allowanceEnd = start + (session.allowanceMinutes || 0) * 60_000;
    if (now < allowanceEnd) next = allowanceEnd;
  }
  return Math.min(next, end);
}

// ── Desktop connection ──

function readSessionFromNativeHost() {
  return new Promise((resolve, reject) => {
    let port;
    try { port = chrome.runtime.connectNative(nativeHostName); }
    catch (error) { reject(error); return; }

    let settled = false;
    const timeout = setTimeout(() => finish(new Error("Native host response timed out.")), 7000);
    function finish(error, session) {
      if (settled) return;
      settled = true;
      clearTimeout(timeout);
      try { port.disconnect(); } catch { }
      if (error) reject(error); else resolve(session);
    }

    port.onMessage.addListener(message => {
      if (message?.error) finish(new Error(message.detail || message.error));
      else finish(null, message);
    });
    port.onDisconnect.addListener(() => {
      const error = chrome.runtime.lastError?.message;
      if (!settled) finish(new Error(error || "Native host disconnected before replying."));
    });
    try { port.postMessage({ type: "get-session" }); }
    catch (error) { finish(error); }
  });
}

async function fetchDesktopSession() {
  let nativeError;
  try { return { session: await readSessionFromNativeHost(), transport: "native" }; }
  catch (error) { nativeError = error; }

  try {
    const response = await fetch(sessionEndpoint, { cache: "no-store", signal: AbortSignal.timeout(4000) });
    if (!response.ok) throw new Error(`Desktop returned ${response.status}`);
    return { session: await response.json(), transport: "loopback" };
  } catch (error) {
    throw new Error(`Native host: ${String(nativeError)}. Loopback fallback: ${String(error)}`);
  }
}

// ── Rules ──

function blockedPageUrl() {
  try { return chrome.runtime.getURL("blocked.html"); }
  catch { return undefined; }
}

function buildRules(session) {
  if (!isBlockingAt(session)) return [];
  const blockedPage = blockedPageUrl();
  const rules = [{
    id: blockRuleId,
    priority: 1,
    // Carry the original address in the fragment so the blocked page can say what was blocked.
    action: blockedPage
      ? { type: "redirect", redirect: { regexSubstitution: `${blockedPage}#\\0` } }
      : { type: "redirect", redirect: { extensionPath: "/blocked.html" } },
    condition: { regexFilter: "^https?://.*", resourceTypes: ["main_frame"] }
  }];

  const websites = [...new Map((session.websites || []).map(site => [
    String(site.domain || "").toLowerCase().replace(/^www\./, "").replace(/\.$/, ""),
    site
  ])).entries()]
    .map(([domain, site]) => ({ ...site, domain }))
    .filter(site => /^[a-z0-9.-]+$/.test(site.domain) && !site.domain.includes(".."));

  if (websites.length > 4000) throw new Error("The allowlist is too large to synchronize.");
  websites.forEach((site, index) => rules.push({
    id: allowRuleIdBase + index,
    priority: 2,
    action: { type: "allow" },
    condition: {
      regexFilter: `^https?://${site.includeSubdomains ? "(?:[^/:?#]+\\.)?" : ""}${site.domain.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}([/:?#]|$)`,
      resourceTypes: ["main_frame"]
    }
  }));
  return rules;
}

async function applyRules(session) {
  const current = await chrome.declarativeNetRequest.getDynamicRules();
  await chrome.declarativeNetRequest.updateDynamicRules({
    removeRuleIds: current.map(rule => rule.id),
    addRules: buildRules(session)
  });

  const end = Date.parse(session?.endTime);
  if (session?.active && end > Date.now()) {
    await chrome.storage.local.set({ sessionEndTime: session.endTime });
    chrome.alarms.create(expiryAlarm, { when: end });
    const next = nextChangeAt(session);
    if (next && next < end) chrome.alarms.create(changeAlarm, { when: next });
    else await chrome.alarms.clear(changeAlarm);
  } else {
    await chrome.storage.local.remove("sessionEndTime");
    await chrome.alarms.clear(expiryAlarm);
    await chrome.alarms.clear(changeAlarm);
  }
  await updateBadge(session);
}

async function installSessionRules(session, transport = "native") {
  await applyRules(session);
  await chrome.storage.local.set({
    connection: { connected: true, checkedAt: Date.now(), active: !!session.active, transport },
    desktopSession: session
  });
}

async function clearExpiredRules() {
  const { sessionEndTime } = await chrome.storage.local.get("sessionEndTime");
  if (!sessionEndTime) return false;
  const endTime = Date.parse(sessionEndTime);
  if (!Number.isFinite(endTime) || endTime <= Date.now()) {
    const current = await chrome.declarativeNetRequest.getDynamicRules();
    await chrome.declarativeNetRequest.updateDynamicRules({ removeRuleIds: current.map(rule => rule.id) });
    await chrome.storage.local.remove("sessionEndTime");
    await chrome.alarms.clear(expiryAlarm);
    await chrome.alarms.clear(changeAlarm);
    await updateBadge(undefined);
    return false;
  }
  chrome.alarms.create(expiryAlarm, { when: endTime });
  return true;
}

// ── Toolbar badge ──

async function updateBadge(session) {
  const action = chrome.action;
  if (!action?.setBadgeText) return;
  let text = "";
  let color = "#3E9B5C";
  if (session?.active && Date.parse(session.endTime) > Date.now()) {
    if (!isBlockingAt(session)) {
      text = "BRK";
      color = "#B9822E";
    } else if (session.untilRestart) {
      text = "ON";
    } else {
      const minutes = Math.ceil((Date.parse(session.endTime) - Date.now()) / 60_000);
      text = minutes >= 100 ? `${Math.round(minutes / 60)}h` : `${minutes}m`;
    }
  }
  try {
    await action.setBadgeText({ text });
    await action.setBadgeBackgroundColor({ color });
    if (action.setBadgeTextColor) await action.setBadgeTextColor({ color: "#FFFFFF" });
  } catch { }
}

// ── Sync ──

async function syncRules() {
  try {
    const result = await fetchDesktopSession();
    await installSessionRules(result.session, result.transport);
  } catch (error) {
    // Keep enforcing the last session offline, including its breaks, until it expires.
    const stillActive = await clearExpiredRules();
    const { desktopSession } = await chrome.storage.local.get("desktopSession");
    if (stillActive && desktopSession?.active) await applyRules(desktopSession);
    await chrome.storage.local.set({ connection: { connected: false, checkedAt: Date.now(), error: String(error) } });
  }
}

function requestSync() {
  if (!syncInFlight) syncInFlight = syncRules().finally(() => { syncInFlight = undefined; });
  return syncInFlight;
}

chrome.runtime.onInstalled.addListener(details => {
  chrome.alarms.create(syncAlarm, { periodInMinutes: 0.5 });
  if (details?.reason === "install" && chrome.tabs?.create) chrome.tabs.create({ url: "welcome.html" });
});
chrome.runtime.onStartup.addListener(() => {
  chrome.alarms.create(syncAlarm, { periodInMinutes: 0.5 });
  return requestSync();
});
chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message?.type === "connect-desktop") {
    requestSync().then(async () => sendResponse(await chrome.storage.local.get(["connection", "desktopSession"])))
      .catch(error => sendResponse({ connection: { connected: false, error: String(error) } }));
    return true;
  }
  if (message?.type === "session-from-popup" && sender.id === chrome.runtime.id && message.session) {
    installSessionRules(message.session, message.transport || "native")
      .then(async () => sendResponse(await chrome.storage.local.get(["connection", "desktopSession"])))
      .catch(error => sendResponse({ connection: { connected: false, error: String(error) } }));
    return true;
  }
});
chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm.name === syncAlarm || alarm.name === expiryAlarm || alarm.name === changeAlarm) requestSync();
});
requestSync();
