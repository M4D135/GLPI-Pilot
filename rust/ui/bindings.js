// Local test preview. Read the new buffer after each call, as Wasm memory can grow.
// UTF-16 preserves both full characters and partial selections in a text box.
function output(pointer) {
  const view = new Uint16Array(ui.memory.buffer, pointer, ui.text_len());
  let result = '';
  for (let i = 0; i < view.length; i += 8192) {
    result += String.fromCharCode(...view.subarray(i, i + 8192));
  }
  return result;
}
function render(fn, value) {
  const text = String(value ?? ''), at = ui.reserve_text(text.length);
  const target = new Uint16Array(ui.memory.buffer, at, text.length);
  for (let i = 0; i < text.length; i++) target[i] = text.charCodeAt(i);
  return output(fn());
}
export const spaced = text => render(ui.spaced, text);
export const stepped = text => render(ui.stepped, text);
export const seconds = ms => output(ui.seconds(ms));
export const workLine = (work, kept) =>
  output(ui.work_line(work?.read || 0, kept === 0 || !!kept, kept ?? 0, work?.removed?.length || 0));
