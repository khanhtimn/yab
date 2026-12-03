const result = document.querySelector("#result");
const button = document.querySelector("#fill");
const trace = document.documentElement.dataset;

document.addEventListener("pointerdown", event => {
  trace.pointer = JSON.stringify({ x: event.clientX, y: event.clientY, target: event.target.id });
});

function bounded(operation, phase) {
  trace.phase = phase;
  return Promise.race([
    operation,
    new Promise((_, reject) => setTimeout(() => reject(new Error(`${phase} did not return`)), 2000)),
  ]);
}

async function describe() {
  const contexts = await chrome.runtime.getContexts({ documentUrls: [location.href] });
  const active = await chrome.tabs.query({ active: true, currentWindow: true });
  return {
    version: chrome.runtime.getManifest().version,
    saved: (await chrome.storage.local.get("receipt")).receipt ?? null,
    context: contexts[0]?.contextType ?? null,
    hasHostGrant: await chrome.permissions.contains({ origins: ["http://127.0.0.1/*"] }),
    active: active[0]?.url ?? null,
    privateContext: chrome.extension.inIncognitoContext,
  };
}

button.addEventListener("click", async event => {
  trace.clicked = String(event.isTrusted);
  const expected = new URLSearchParams(location.search).get("target");
  let before = {};
  let target;
  try {
    before = await bounded(describe(), "describe context");
    const url = new URL(expected);
    if (url.protocol !== "http:" || url.hostname !== "127.0.0.1" || url.pathname !== "/extension-login.html") {
      throw new Error("This fixture can only act on a local sign-in form");
    }
    const tabs = await bounded(chrome.tabs.query({}), "list tabs");
    target = tabs.find(tab => tab.url === expected);
    if (!target) throw new Error("The selected fixture was not exposed to the extension");
    const [operation] = await bounded(chrome.scripting.executeScript({
      target: { tabId: target.id },
      func: () => {
        document.querySelector("#username").value = "yab-fixture-user";
        document.querySelector("#password").value = "yab-disposable-value";
        return Boolean(document.querySelector("#username").value && document.querySelector("#password").value);
      },
    }), "fill tab");
    result.textContent = JSON.stringify({ ...before, trusted: event.isTrusted, filled: operation.result, target: target.url });
  } catch (error) {
    result.textContent = JSON.stringify({ ...before, trusted: event.isTrusted, error: error.message, target: target?.url ?? null });
  }
});

describe().then(state => { result.textContent = JSON.stringify(state); });
