import { words } from './mots.js';

// A capture pasted in the box of a question. Windows reads its words on this computer and they come where the cursor is:
// the person reads them again, then sends them or not. The picture itself goes no further, and is kept nowhere.
const WIDEST = 6000, HEAVIEST = 3900000;

/** `limit()` is what the box accepts, `tell(text, wrong)` writes the line under it. */
export function readPastedPictures(box, { api, signal, limit, tell }) {
  let queue = Promise.resolve(), pending = 0, reading = new AbortController();
  signal.addEventListener('abort', () => reading.abort(), { once: true });
  document.addEventListener('paste', event => {
    // Whoever comes back from the capture tool pastes at once, wherever the page had left the keyboard.
    const field = event.target.closest?.('input, textarea, [contenteditable]');
    if (field ? field !== box : !box.offsetParent || document.querySelector('dialog[open]')) return;
    const given = event.clipboardData, picture = [...(given?.items || [])].find(item => item.kind === 'file' && item.type.startsWith('image/'))?.getAsFile();
    // The cells of a workbook come with their picture: their text is worth more than what would be read in it.
    if (!picture || given.getData('text/plain').trim()) return;
    event.preventDefault();
    const mine = reading;
    pending++;
    queue = queue.then(() => read(picture, mine));
  }, { signal });

  async function read(picture, mine) {
    if (mine.signal.aborted) return;
    tell(words.picture.reading);
    try {
      const encoded = await encode(picture);
      if (mine.signal.aborted) return;
      if (!encoded) return tell(words.picture.unread + ' ' + words.picture.crop, true);
      const { text } = await api.call('assistant.picture.read', { picture: encoded }, { signal: mine.signal });
      if (mine.signal.aborted) return;
      if (!text) return tell(words.picture.none, true);
      const from = box.selectionStart, to = box.selectionEnd, before = box.value.slice(0, from), after = box.value.slice(to);
      const said = (/\S$/.test(before) ? '\n' : '') + text + (/^\S/.test(after) ? '\n' : '');
      if (before.length + said.length + after.length > limit()) return tell(words.picture.long(text.length) + ' ' + words.picture.crop, true);
      box.setRangeText(said, from, to, 'end');
      box.dispatchEvent(new Event('input', { bubbles: true }));
      if (!document.activeElement?.closest('input, textarea, [contenteditable], dialog')) box.focus();
      tell(words.picture.read);
    } catch (error) { if (!mine.signal.aborted) tell((error?.message || words.picture.unread) + ' ' + words.picture.copy, true); }
    finally { if (mine === reading && pending > 0) pending--; }
  }
  function cancel() {
    if (!pending) return;
    // A new question must neither wait behind nor receive a picture read for the former one.
    reading.abort(); reading = new AbortController(); pending = 0; queue = Promise.resolve(); tell('');
  }
  return { reading: () => pending > 0, cancel };
}

/** A PNG in base 64, or a JPEG where the PNG is too heavy for one message to the host. Empty when it is no picture. */
async function encode(picture) {
  const image = await createImageBitmap(picture).catch(() => null);
  if (!image) return '';
  const scale = Math.min(1, WIDEST / Math.max(image.width, image.height)), canvas = document.createElement('canvas');
  canvas.width = Math.max(1, Math.round(image.width * scale)); canvas.height = Math.max(1, Math.round(image.height * scale));
  const paint = canvas.getContext('2d', { alpha: false });
  paint.fillStyle = '#fff'; paint.fillRect(0, 0, canvas.width, canvas.height);
  paint.drawImage(image, 0, 0, canvas.width, canvas.height);
  image.close();
  for (const [type, quality] of [['image/png'], ['image/jpeg', .92], ['image/jpeg', .7]]) {
    const blob = await new Promise(done => canvas.toBlob(done, type, quality));
    if (blob && blob.size < HEAVIEST * 3 / 4) return base64(blob);
  }
  return '';
}
const base64 = blob => new Promise((done, failed) => {
  const reader = new FileReader();
  reader.onload = () => done(reader.result.slice(reader.result.indexOf(',') + 1)); reader.onerror = () => failed(reader.error);
  reader.readAsDataURL(blob);
});
