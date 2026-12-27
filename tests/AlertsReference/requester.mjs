import { guide, under } from '@guide@';
import { talk } from '@state@';

const assert = (ok, name) => { if (!ok) throw Error(name); };
const step = 'Appuyez sur Windows + Espace.';
const render = (state, solved = false, warning = '') => {
  Object.assign(talk, {
    state, request: false, requested: false, scope: '', title: '', told: [], written: null,
    results: new Map(), notes: solved ? [{ verdict: 'worked', key: 'one' }] : [],
    view: state === 'answer' ? { gestures: [{ key: 'one', steps: [step], sources: [] }], advice: [], warning } : null,
  });
  const ctx = {
    env: { installation: 'synthetic.invalid', state: { session: { scope: 'one' } }, user: false },
    focus() {}, connectNotice() {}, pastMessages: () => [], toldLine() {},
    paint() { document.body.replaceChildren(...[...guide(ctx), ...under(ctx)].filter(Boolean)); },
  };
  ctx.paint();
};
try {
  render('answer');
  assert(document.querySelector('.as-said')?.textContent === step, 'single step');
  for (const [state, solved] of [['empty'], ['stopped'], ['answer', true], ['resumed']]) {
    render(state, solved);
    document.querySelector('[data-focus="request"]')?.click();
    assert(talk.scope === 'one' && document.querySelector('textarea'), state);
  }
  render('answer', false, 'Avertissement de test');
  document.querySelector('[data-focus="request"]')?.click();
  assert(document.querySelector('textarea') && document.body.textContent.includes('Avertissement de test'), 'warning');
  document.body.textContent = 'REQUESTER PASS';
} catch (error) {
  document.body.textContent = 'REQUESTER FAIL ' + error.message.slice(0, 100);
}
