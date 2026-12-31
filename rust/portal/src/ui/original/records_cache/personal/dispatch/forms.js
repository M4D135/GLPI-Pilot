// Hash the complete native observation inside this page. Only the same
// projection used by inspection, visibility and the digest leave WebView2.
async (args, inspect, project, stamp) => {
  const raw = inspect(args);
  const items = JSON.parse(raw);
  const forms = project(args, () => raw);
  if (!forms || forms.length !== items.length) return null;
  const encoder = new TextEncoder();
  const current = stamp(document,args);
  const summary = new Uint8Array(await crypto.subtle.digest('SHA-256',encoder.encode(JSON.stringify(current))));
  return Promise.all(forms.map(async (form, i) => {
    const bytes = encoder.encode(JSON.stringify([items[i],Array.from(summary)]));
    const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
    const fingerprint = Array.from(digest, n => n.toString(16).padStart(2, '0')).join('');
    return {...form, visibility: items[i].visibility, fingerprint};
  }));
}
