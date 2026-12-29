"use strict";
// Читает и двигает ползунок громкости на странице SoundCloud, как это сделала бы мышь.
(() => {
  const port = browser.runtime.connect();
  const one = s => document.querySelector(".playControls " + s);
  let loud = 0;       // громкость до выключения звука
  let done = 0;       // номер последней выполненной команды
  let broken = false; // ползунок не послушался: Eclipse вернётся к громкости Firefox
  let sent = "";

  const level = () => Math.round(Number(one(".volume__sliderWrapper").getAttribute("aria-valuenow")) * 100);

  function report() {
    const volume = one(".volume"), slider = one(".volume__sliderWrapper"), link = one(".playbackSoundBadge__titleLink");
    if (!volume || !slider || !link) return;
    const now = level(), silent = volume.classList.contains("muted");
    if (!silent) loud = now;
    const state = { title: link.getAttribute("title") || link.textContent, volume: silent ? loud : now, muted: silent && loud > 0, done, broken };
    const text = JSON.stringify(state);
    if (text === sent) return;
    sent = text;
    port.postMessage(state);
  }

  function press(y) {
    const slider = one(".volume__sliderWrapper"), box = slider.getBoundingClientRect();
    const at = { clientX: box.left + box.width / 2, clientY: y, bubbles: true, cancelable: true, button: 0 };
    slider.dispatchEvent(new MouseEvent("mousedown", { ...at, buttons: 1 }));
    slider.dispatchEvent(new MouseEvent("mouseup", at));
  }

  function setVolume(want) {
    const line = one(".volume__sliderBackground").getBoundingClientRect();
    let y = Math.round(line.bottom - line.height * want / 100);
    // Шкала сайта немного сдвинута относительно рисунка, поэтому сверяемся и поправляем.
    for (let i = 0; i < 6; i++) {
      press(y);
      const off = level() - want;
      if (off === 0) break;
      y += Math.round(off * line.height / 100) || Math.sign(off);
    }
    broken = Math.abs(level() - want) > 2;
    loud = level();
  }

  port.onMessage.addListener(m => {
    try {
      if (m.toggle) one(".volume__button").click();
      else setVolume(m.volume);
    } catch (e) {
      broken = true;
    }
    done = m.id;
    report();
  });

  function watch() {
    const bar = document.querySelector(".playControls");
    if (!bar) { setTimeout(watch, 1000); return; }
    new MutationObserver(report).observe(bar, { subtree: true, childList: true, attributes: true, attributeFilter: ["class", "aria-valuenow", "title"] });
    report();
  }
  watch();
})();