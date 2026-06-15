// TASK-19 extension side. Holds a native-messaging port to com.aegis.host (the
// AEGIS relay). AEGIS pushes a command down the port; we run the tabs API and post
// the result back. The open port also keeps this MV3 service worker alive.

let port = null;

function connect() {
  try {
    port = chrome.runtime.connectNative("com.aegis.host");
  } catch (e) {
    port = null;
    return;
  }
  port.onMessage.addListener(handleCommand);
  port.onDisconnect.addListener(() => {
    port = null;
    // AEGIS not running / host exited. Retry on a slow timer so we reconnect
    // once AEGIS comes back, without hammering.
    setTimeout(connect, 3000);
  });
}

async function handleCommand(msg) {
  const reply = { id: msg.id };
  try {
    switch (msg.command) {
      case "list_tabs": {
        const tabs = await chrome.tabs.query({});
        reply.tabs = tabs.map((t) => ({ id: t.id, title: t.title || "", url: t.url || "" }));
        break;
      }
      case "switch_tab": {
        const tab = await chrome.tabs.get(msg.tab_id);
        await chrome.tabs.update(msg.tab_id, { active: true });
        if (tab && tab.windowId !== undefined) {
          await chrome.windows.update(tab.windowId, { focused: true });
        }
        reply.ok = true;
        break;
      }
      case "close_tabs": {
        const needle = (msg.match || "").toLowerCase();
        let closed = 0;
        if (needle.length > 0) {
          const tabs = await chrome.tabs.query({});
          const doomed = tabs.filter(
            (t) =>
              (t.url || "").toLowerCase().includes(needle) ||
              (t.title || "").toLowerCase().includes(needle)
          );
          for (const t of doomed) {
            await chrome.tabs.remove(t.id);
            closed++;
          }
        }
        reply.closed = closed;
        break;
      }
      default:
        reply.error = "unknown command";
    }
  } catch (e) {
    reply.error = String(e);
  }
  if (port) port.postMessage(reply);
}

connect();
