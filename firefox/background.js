"use strict";
// Посредник между вкладками SoundCloud и программой Eclipse на этом же компьютере. В интернет ничего не отправляет.
const ADDRESS = "ws://localhost:47653/";
const tabs = new Map(); // номер вкладки -> { port, state }
let socket = null;

function send(message) {
  if (socket && socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
}

function connect() {
  if (socket) return;
  const s = socket = new WebSocket(ADDRESS);
  s.onopen = () => { for (const [tab, t] of tabs) if (t.state) send({ tab, ...t.state }); };
  s.onmessage = e => {
    const m = JSON.parse(e.data), t = tabs.get(m.tab);
    if (t) t.port.postMessage(m);
  };
  s.onclose = () => { if (socket === s) socket = null; };
}

browser.runtime.onConnect.addListener(port => {
  const tab = port.sender.tab.id;
  tabs.set(tab, { port, state: null });
  port.onMessage.addListener(state => {
    const t = tabs.get(tab);
    if (t && t.port === port) { t.state = state; send({ tab, ...state }); }
  });
  port.onDisconnect.addListener(() => {
    // После перехода новая страница могла подключиться раньше, чем отключилась старая.
    const t = tabs.get(tab);
    if (t && t.port === port) { tabs.delete(tab); send({ tab, gone: true }); }
  });
});

connect();
setInterval(connect, 3000); // Eclipse могли запустить позже Firefox