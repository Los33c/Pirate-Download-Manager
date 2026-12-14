"use strict";

const text = chrome.i18n.getMessage;
document.documentElement.lang = chrome.i18n.getUILanguage();
document.documentElement.dir = text("@@bidi_dir");
for (const e of document.querySelectorAll("[data-text]")) e.textContent = text(e.dataset.text);

const status = document.getElementById("status");
const enabled = document.getElementById("enabled");

function report(reply) {
  status.classList.toggle("bad", !reply?.ok);
  status.textContent = reply?.ok
    ? text("connected", reply.version ?? "")
    : reply?.missing
      ? text("missing")
      : text("noAnswer", reply?.reason ?? text("unknownError"));
}

chrome.storage.local.get({ enabled: true }).then((s) => (enabled.checked = s.enabled));
enabled.addEventListener("change", async () => {
  await chrome.storage.local.set({ enabled: enabled.checked });
  await chrome.runtime.sendMessage({ type: "state" });
});

for (const type of ["show", "options"])
  document.getElementById(type).addEventListener("click", async () => report(await chrome.runtime.sendMessage({ type })));

chrome.runtime.sendMessage({ type: "ping" }).then(report);
