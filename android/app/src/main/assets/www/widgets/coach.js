import { api, curPage, h, haptic, icon, pages, t, toast } from '../main.js';
import { W } from '../registry.js';
import { wholeTitle } from './helpers.js';

// ---------------------------------------------------------------- Call coach
// While a call plays on the computer: what the others just said, a question to ask next and the topics still open. The
// agent hears the computer's own output (Coach.cs), never a microphone, and only after the start button, which says that
// everyone in the call knows. The phone gets text only. It asks for that text while the widget is in sight; out of sight
// for 45 seconds the agent ends the session, so it never listens on without its red light being shown.

const clock = (s) => (s >= 3600 ? Math.floor(s / 3600) + ':' : '') + String(Math.floor(s / 60) % 60).padStart(s >= 3600 ? 2 : 1, '0') + ':' + String(s % 60).padStart(2, '0');

W.coach = {
  needs: ['tick'],
  create(box, { page, w }) {
    const wq = 'widget=' + encodeURIComponent(`${page.id}/${w.id}`);
    let alive = true, data = null, failed = false, timer = 0, was = null, key = '';
    const visible = () => !document.body.classList.contains('night') && pages[curPage] === page && !box.closest('.stack-item:not(.active)');
    const button = (cls, label, run) => { const b = h('button', cls, label); b.type = 'button'; b.onclick = () => { haptic(); run(b); }; return b; };
    const post = async (action, more = '') => {
      try { await api(`/coach/${action}?${wq}${more}`, 'POST', 8000); }
      catch (e) { if (alive) toast(t(action === 'start' ? 'w.coach.err.sound' : 'w.offline'), 'err'); }
      return load();
    };

    // ---- before the call: what it hears, where that goes, and what to tell the others
    const where = h('div', 'co-where');
    const start = button('co-start', t('w.coach.start'), async (b) => { b.disabled = true; await post('start', '&told=true'); b.disabled = false; });
    const why = h('div', 'co-why');
    const ready = h('div', 'co-ready', h('div', 'co-name', icon('headphones'), h('span', '', t('w.coach.hears'))), h('div', 'co-tell', t('w.coach.tell')), where, start, why);

    // ---- during the call. The three texts are one live region each, so a screen reader reads a new question
    const time = h('span', 'co-time'), to = h('span', 'co-to');
    const head = h('div', 'co-head', h('i', 'co-dot'), h('span', 'co-live', t('w.coach.listening')), time, to, button('co-stop', t('w.coach.stop'), () => post('stop')));
    const saidEl = h('div', 'co-said');
    const askEl = h('div', 'co-ask');
    askEl.setAttribute('aria-live', 'polite');
    const askLabel = h('div', 'co-label ask', t('w.coach.ask'));
    const next = button('co-next', t('w.coach.next'), () => { askEl.classList.add('gone'); post('next'); });
    const topics = h('div', 'co-topics');
    const main = h('div', 'co-main', h('div', 'co-label', t('w.coach.said')), saidEl, askLabel, askEl, next);
    const call = h('div', 'co-call', head, h('div', 'co-body', main, topics));

    // ---- after the call: what stayed open; the words are gone
    const left = h('div', 'co-topics');
    const ended = h('div', 'co-ended', h('div', 'co-name', h('span', '', t('w.coach.ended'))), left, button('co-start', t('w.coach.done'), () => { was = null; render(true); }));
    box.append(ready, call, ended);
    const showAsk = wholeTitle(askEl, box);

    const row = (topic, i, tap) => {
      const b = button('co-topic' + (topic.done ? ' done' : ''), '', () => { if (tap) { topic.done = !topic.done; render(true); post('tick', `&topic=${i}&on=${topic.done}`); } });
      b.append(h('i', 'co-mark', topic.done ? icon('check') : null), h('span', '', topic.text));
      b.setAttribute('aria-pressed', String(!!topic.done));
      b.disabled = !tap;
      return b;
    };
    const place = (d) => (d.online?.length ? t('w.coach.online', { hosts: d.online.join(', ') }) : t('w.coach.local'));
    const problem = (d) => (!d.error ? '' : t(d.error === 'key' ? 'w.coach.err.key' : d.errorFrom === 'chat' && ['slow', 'answer'].includes(d.error) ? 'w.coach.err.slow' : d.error === 'limit' ? 'w.coach.err.limit' : 'w.coach.err.' + d.errorFrom));

    const render = (force) => {
      if (!alive) return;
      const live = data?.state === 'listening' || data?.state === 'starting';
      if (live) { was = { topics: data.topics }; time.textContent = clock(data.seconds || 0); }
      const shown = JSON.stringify([failed, was && !live, data && { ...data, seconds: 0 }]);
      if (!force && shown === key) return;
      key = shown;
      const over = !live && !!was && !failed;
      call.hidden = !live;
      ended.hidden = !over;
      ready.hidden = live || over;
      if (live) {
        const error = failed ? t('w.offline') : problem(data);
        head.classList.toggle('bad', !!error);
        to.textContent = error || place(data);
        const quote = data.ask?.quote || data.said.map((l) => l.text).join(' ');
        // the end of a long passage is what was said last
        saidEl.textContent = quote ? '“' + (quote.length > 160 ? '…' + quote.slice(-160).replace(/^\S*\s/, '') : quote) + '”' : t('w.coach.waiting');
        saidEl.classList.toggle('none', !quote);
        askEl.classList.remove('gone');
        askEl.classList.toggle('none', !data.ask);
        askLabel.hidden = askEl.hidden = next.hidden = !data.coach;
        next.disabled = !data.ask;
        showAsk(data.ask ? data.ask.text : quote ? t('w.coach.thinking') : '…');
        topics.replaceChildren(...data.topics.map((x, i) => row(x, i, true)));
      } else {
        // the words leave the screen's elements too, not only its sight
        saidEl.textContent = '';
        showAsk('');
      }
      if (over) left.replaceChildren(...was.topics.map((x, i) => row(x, i, false)));
      else if (!live) {
        const state = failed || !data ? '' : data.state;
        where.textContent = data ? place(data) : '';
        where.classList.toggle('out', !!data?.online?.length);
        start.disabled = state !== 'ready';
        why.textContent = failed ? t('w.offline') : { off: t('w.coach.off'), setup: t('w.coach.setup'), online: t('w.coach.blocked'), busy: t('w.coach.busy') }[state] || '';
        ready.classList.toggle('blocked', !!why.textContent);
      }
    };

    let turn = 0;
    const load = async () => {
      const mine = ++turn;
      let d = null, bad = false;
      try { d = await api('/coach?' + wq, 'GET', 5000); } catch (_) { bad = true; }
      if (!alive || mine !== turn) return; // an answer older than a tap must not undo it
      failed = bad;
      if (!bad) data = d;
      render();
    };
    const loop = async () => {
      clearTimeout(timer);
      if (!alive) return;
      if (visible()) await load();
      if (alive) { clearTimeout(timer); timer = setTimeout(loop, call.hidden ? 5000 : 1000); }
    };
    render(true);
    loop();
    return { destroy() { alive = false; clearTimeout(timer); showAsk.stop(); } };
  },
};
