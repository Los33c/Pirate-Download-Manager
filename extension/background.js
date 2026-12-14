"use strict";

const HOST = "com.piratedm.host";
const MENU = "download-with-pdm";
const text = chrome.i18n.getMessage;

// ---------------------------------------------------------------- app

/** Asks the app to take something. Resolves to {ok, reason}; never rejects. */
function send(message, timeoutMs = 15000) {
  return new Promise((resolve) => {
    const timer = setTimeout(() => resolve({ ok: false, reason: text("timeout") }), timeoutMs);
    chrome.runtime.sendNativeMessage(HOST, message, (reply) => {
      clearTimeout(timer);
      const error = chrome.runtime.lastError;
      resolve(error ? { ok: false, missing: true, reason: error.message } : reply ?? { ok: false });
    });
  });
}

async function isEnabled() {
  return (await chrome.storage.local.get({ enabled: true })).enabled;
}

async function showState() {
  const name = (await isEnabled()) ? "icon" : "off";
  await chrome.action.setIcon({ path: { 16: `icons/${name}16.png`, 32: `icons/${name}32.png` } });
}

// ---------------------------------------------------------------- what the browser sent for each address

const recent = new Map(); // url -> { method, cookie, referer, userAgent, time }

chrome.webRequest.onSendHeaders.addListener(
  (d) => {
    const header = (name) => d.requestHeaders?.find((h) => h.name.toLowerCase() === name)?.value;
    recent.delete(d.url);
    recent.set(d.url, { method: d.method, cookie: header("cookie"), referer: header("referer"), userAgent: header("user-agent"), time: Date.now() });
    for (const [url, r] of recent) {
      if (recent.size <= 200 && Date.now() - r.time < 120000) break;
      recent.delete(url);
    }
  },
  { urls: ["http://*/*", "https://*/*"], types: ["main_frame", "sub_frame", "other"] },
  ["requestHeaders", "extraHeaders"]
);

async function cookiesFor(url) {
  try {
    return (await chrome.cookies.getAll({ url })).map((c) => `${c.name}=${c.value}`).join("; ");
  } catch {
    return "";
  }
}

// ---------------------------------------------------------------- capturing downloads

/** True when the app took the download. */
async function offer(item) {
  const url = item.finalUrl || item.url;
  if (!/^https?:/i.test(url) || item.incognito || item.byExtensionId === chrome.runtime.id) return false;
  if (!(await isEnabled())) return false;
  const seen = recent.get(url) ?? recent.get(item.url);
  if (seen && seen.method !== "GET") return false; // the result of a form can't be requested again
  const reply = await send({
    type: "download",
    url,
    fileName: item.filename?.split(/[\\/]/).pop() || null,
    referrer: seen?.referer || item.referrer || null,
    userAgent: seen?.userAgent || navigator.userAgent,
    cookies: seen?.cookie ?? (await cookiesFor(url)),
    mime: item.mime || null,
    size: item.totalBytes > 0 ? item.totalBytes : null,
  });
  return reply.ok === true;
}

// Chrome holds the download here until suggest() is called, so nothing is lost if the app says no or is missing.
chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
  offer(item)
    .catch(() => false)
    .then(async (taken) => {
      if (!taken) return suggest();
      try {
        await chrome.downloads.cancel(item.id);
      } finally {
        suggest();
        chrome.downloads.erase({ id: item.id });
      }
    });
  return true;
});

// ---------------------------------------------------------------- context menu

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() =>
    chrome.contextMenus.create({
      id: MENU,
      title: text("menu"),
      contexts: ["link", "image", "video", "audio"],
      targetUrlPatterns: ["http://*/*", "https://*/*"],
    })
  );
  showState();
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const url = info.linkUrl || info.srcUrl;
  if (info.menuItemId !== MENU || !url) return;
  const reply = await send({
    type: "download",
    forced: true,
    url,
    referrer: info.frameUrl || info.pageUrl || null,
    userAgent: navigator.userAgent,
    cookies: await cookiesFor(url),
  });
  const tabId = tab?.id;
  await chrome.action.setBadgeBackgroundColor({ color: "#c0392b" });
  await chrome.action.setBadgeText({ tabId, text: reply.ok ? "" : "!" });
  await chrome.action.setTitle({ tabId, title: reply.ok ? "" : text("notSent", reply.reason ?? "") });
});

// ---------------------------------------------------------------- popup

chrome.runtime.onMessage.addListener((m, _sender, respond) => {
  if (m.type === "state") showState().then(() => respond({}));
  else send({ type: m.type }).then(respond);
  return true;
});

chrome.runtime.onStartup.addListener(showState);
