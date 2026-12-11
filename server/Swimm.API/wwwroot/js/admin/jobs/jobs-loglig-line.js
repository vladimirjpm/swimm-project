// /Admin/Jobs — строка «loglig» (десять чипов) и узкая панель справа с теми же показателями развёрнуто
// (решение Влада 11.12.2026: блок loglig занимал весь экран). Весь прежний блок — в попапе «Подробно»
// (jobs-loglig-pop.js). Нового серверного кода нет — показатели собраны из готовых ответов:
//   • GET /api/admin/dashboard/loglig — карточка дашборда (уровень, сегодня / потолок, 429 по счётчику, «закрыт до»);
//     правила «чей процесс главный» и цвет — из dashboard-loglig.js (window.AdminDashLoglig), не копия;
//   • событие jobs:loglig-forecast — итог прогноза на 24 ч, который и так считает jobs-loglig-pace.js;
//   • GET /api/admin/jobs/loglig-night-queue — счёт ночной очереди (тот же ответ, что у раскрывашки);
//   • событие jobs:monitor — ответ /api/admin/jobs/monitor (ближайшие запуски start-list и results-auto);
//   • #jobs-loglig-server — что страница знает при отрисовке (пауза, выключатели :2053, «перезатянуть»).
(function () {
    const M = window.JobsMon;
    const D = window.AdminDashLoglig;
    const esc = M.esc;
    const line = document.getElementById('jobs-loglig-line-open');
    const chipsEl = document.getElementById('jobs-loglig-chips');
    const panel = document.getElementById('jobs-loglig-panel');
    const panelBody = document.getElementById('jobs-loglig-panel-body');
    if (!line || !chipsEl || !panel || !panelBody || !D) return;

    const server = JSON.parse(document.getElementById('jobs-loglig-server').textContent);
    // undefined — ещё грузится, null — не загрузилось.
    const state = { card: undefined, forecast: { state: 'loading' }, night: undefined, monitor: undefined };

    const WAIT = '…';
    const onOff = v => (v ? 'вкл' : 'выкл');
    const dm = iso => { const [, m, d] = String(iso).slice(0, 10).split('-'); return `${d}.${m}`; };
    const when = (iso, nowMs) => { const t = M.dayHm(iso, nowMs); return /^\d\d:\d\d$/.test(t) ? `сегодня ${t}` : t; };
    const muted = text => `<span class="text-admin-text-muted">${esc(text)}</span>`;
    const warn = text => `<span class="text-admin-warning">${esc(text)}</span>`;
    const danger = text => `<span class="text-admin-danger">${esc(text)}</span>`;
    const code = text => `<code class="font-mono text-[11px]">${esc(text)}</code>`;

    // ── Показатели: один список кормит и чипы, и панель ───────────────────────────────────
    // { key, label, value, cls, details[] } — details уже разметка (по строке на элемент).

    function levelItem(c) {
        if (!c) return { value: c === null ? '—' : WAIT, details: [muted(c === null ? 'Карточка запросов к :2053 не загрузилась.' : 'Загрузка…')] };
        return {
            value: String(c.level),
            details: [`потолок дня — <b class="text-admin-text">${fmtN(c.cap)}</b> запросов к :2053`,
                muted('Один уровень на все фоновые службы. Переключатель и параметры уровней — в «Подробно».')],
        };
    }

    const USAGE = [['sl', 'старт-листы'], ['regulation', 'регламент'], ['standings', 'зачёт'], ['programme', 'программа'],
        ['probe', 'проба'], ['cards', 'карточки'], ['splits', 'промежуточные'], ['other', 'прочее']];
    function todayItem(c) {
        if (!c) return { value: c === null ? '—' : WAIT, details: [] };
        const head = D.head(c);
        const parts = USAGE.filter(([k]) => head.used[k]).map(([k, word]) => `${word} ${fmtN(head.used[k])}`);
        const details = [
            `${esc(D.proc(head.process))}: ${c.jobsEnabled ? `заборам ещё ${fmtN(head.reserve)} · ` : ''}остаток ${fmtN(head.left)}`,
            parts.length ? esc(parts.join(' · ')) : muted('запросов к :2053 сегодня не было'),
        ];
        const others = c.todayByProcess.filter(t => t !== head && t.used.total);
        if (others.length) details.push(esc(others.map(t => `${D.proc(t.process)}: ${fmtN(t.used.total)}`).join(' · ')));
        for (const n of c.notes) details.push(`<span class="${D.noteTone(c)}">⚠ ${esc(n)}</span>`);
        details.push(muted('Сутки — по Израилю; счёт и потолок свои у каждого процесса.'));
        return { value: `${fmtN(head.used.total)} / ${fmtN(c.cap)}`, cls: D.tone(c), details };
    }

    function stateItem(c, nowMs) {
        const blocks = c ? c.todayByProcess.filter(t => t.blockedUntil) : [];
        const own = server.blocked.filter(b => b.host.includes(':2053'));
        const details = [
            `админка и CLI — <b class="text-admin-text">${onOff(server.manual)}</b> ${code('Loglig2053ManualEnabled')}`,
            `расписания — <b class="text-admin-text">${onOff(server.jobs)}</b> ${code('Loglig2053JobsEnabled')}`,
        ];
        for (const t of blocks) details.push(danger(`${D.proc(t.process)}: остановлен после 429 до ${when(t.blockedUntil, nowMs)}`));
        for (const b of server.blocked)
            details.push(warn(`этот процесс: ${b.host} остановлен до ${when(b.until, nowMs)} (Retry-After: ${b.retryAfter || 'нет'})`));
        details.push(muted(`После отказа 429 адрес останавливается на ${server.blockPauseMinutes} мин (или на срок из Retry-After).`));
        const until = blocks.length ? blocks[0].blockedUntil : own.length ? own[0].until : null;
        if (until) return { value: `остановлен после 429 до ${when(until, nowMs)}`, cls: 'text-admin-danger', details };
        if (!server.manual && !server.jobs) return { value: 'закрыт настройкой', cls: 'text-admin-warning', details };
        if (!server.manual || !server.jobs)
            return { value: `закрыт частично (${server.jobs ? 'админка' : 'расписания'} выкл)`, cls: 'text-admin-warning', details };
        return { value: 'открыт', cls: 'text-admin-success', details };
    }

    function refusedItem(c) {
        if (!c) return { value: c === null ? '—' : WAIT, details: [] };
        const rows = [...c.past.filter(u => !u.noData), ...c.todayByProcess.map(t => ({ ...t.used, day: c.today }))];
        const n = rows.reduce((s, u) => s + (u.refused429 || 0), 0);
        const cap = rows.reduce((s, u) => s + (u.capRefused || 0), 0);
        const details = rows.filter(u => u.refused429)
            .map(u => `${dm(u.day)} · ${esc(D.proc(u.process))} — <b class="text-admin-danger">${fmtN(u.refused429)}</b>`);
        if (!n) details.push(muted('Ответов 429 от :2053 не было.'));
        if (cap) details.push(warn(`не пущено дневным потолком: ${fmtN(cap)}`));
        details.push(muted(c.counterSince
            ? `По счётчику запросов к :2053 — 7 прошедших суток и сегодня (счётчик с ${dm(c.counterSince)}). Серии отказов с пиками — «Статистика loglig за 7 дней» в «Подробно».`
            : 'Счётчик запросов к :2053 ещё пуст. Отказы по телеметрии — «Статистика loglig за 7 дней» в «Подробно».'));
        return { value: fmtN(n), cls: n ? 'text-admin-danger' : '', details };
    }

    function forecastItem(f) {
        if (f.state === 'loading') return { value: WAIT, details: [muted('Считаю…')] };
        if (f.state === 'failed') return { value: '—', cls: 'text-admin-warning', details: [warn(`Прогноз не загрузился: ${f.error}`)] };
        if (f.state === 'no-costs')
            return { value: 'не замерен', cls: 'text-admin-warning', details: [warn('Число запросов за заход не прочиталось — в «Подробно» показаны только заходы.')] };
        return {
            value: `loglig ${f.loglig} · :2053 ${f.port}`,
            details: [
                muted('От сценария «данные есть сразу» до «данных ещё нет». Только расписания; ручная работа из админки не входит.'),
                `:2053 для расписаний — ${f.jobs2053Enabled ? '<b class="text-admin-text">включён</b>' : muted('выключен, к :2053 ноль')}`,
                ...(f.unknown ? [warn('без незамеренных задач')] : []),
            ],
        };
    }

    function skippedItem() {
        const list = server.skipped;
        const details = list.length
            ? list.map(c => `<a href="/Admin/Competitions/Edit?id=${c.id}" class="text-admin-accent no-underline hover:underline" title="помечено ${esc(M.full(c.skippedAt))}">#${c.id} <bdi>${esc(c.name)}</bdi></a> ${muted(`(${c.date})`)}`)
            : [muted('Затянутых без :2053 нет.')];
        if (list.length) details.push(muted('Затянуты при закрытом :2053: не добраны зачёт, промежуточные, игроки и пол. Перезатянуть, когда :2053 откроется.'));
        return { value: fmtN(list.length), cls: list.length ? 'text-admin-warning' : '', details };
    }

    function nightItem(q) {
        if (!q) return { value: q === null ? '—' : WAIT, details: q === null ? [warn('Очередь не загрузилась.')] : [] };
        const c = q.counts;
        const rooms = q.rooms.map(r => `${r.label} ${r.room}${r.offBy ? ` (выкл: ${r.offBy})` : r.room < r.min ? ` (нужно от ${r.min})` : ''}`).join(' · ');
        return {
            value: fmtN(c.live),
            cls: c.gaveUp ? 'text-admin-warning' : '',
            details: [
                `частично ${fmtN(c.partial)} · ${c.gaveUp ? warn(`сдались ${fmtN(c.gaveUp)}`) : 'сдались 0'}`,
                q.runs ? 'ночь на этом уровне идёт' : muted(`уровень ${q.level} — ночь не идёт, очередь копится`),
                ...(rooms ? [muted(`остаток дня по видам ночи: ${rooms}`)] : []),
            ],
        };
    }

    // Ближайший запуск службы — тем же правилом, что низ плитки «Стены» (JobsMon.nextShort).
    function slotItem(d, key) {
        if (!d) return { value: d === null ? '—' : WAIT, details: [] };
        const j = d.jobs.find(x => x.key === key);
        if (!j) return { value: '—', details: [muted('Службы в этом процессе нет.')] };
        const nowMs = M.ms(d.now);
        const short = M.nextShort(j, nowMs);
        const value = /^≈?\d\d:\d\d$/.test(short) ? short.replace(/(\d\d:\d\d)$/, 'сегодня $1') : short;
        const second = (j.planned || []).find(p => j.nextAt && M.ms(p) > M.ms(j.nextAt));
        const details = [];
        if (j.status === 'off') details.push(muted(M.offReason(j)));
        else if (j.nextAt) details.push(`ближайший — ${esc(when(j.nextAt, nowMs))}${second ? ` · затем — ${esc(when(second, nowMs))}` : ''}${j.nextApprox ? muted(' (приблизительно)') : ''}`);
        details.push(`${muted('прошлый —')} ${esc(M.wasText(j, nowMs))}${j.lastSummary ? ` · <span dir="auto">${M.bidi(j.lastSummary)}</span>` : ''}`);
        details.push(`<button type="button" data-job="${esc(j.key)}" class="cursor-pointer border-0 bg-transparent p-0 text-xs text-admin-accent hover:underline">карточка службы →</button>`);
        return { value, cls: j.status === 'off' ? 'text-admin-text-muted' : j.status === 'failed' ? 'text-admin-danger' : j.status === 'overdue' ? 'text-admin-warning' : '', details };
    }

    function items() {
        const c = state.card;
        const nowMs = state.monitor ? M.ms(state.monitor.now) : Date.now();
        return [
            { key: 'level', label: 'Уровень', ...levelItem(c) },
            { key: 'today', label: 'Сегодня', sub: 'запросов к :2053 / потолок дня', ...todayItem(c) },
            { key: 'state', label: ':2053', sub: 'состояние', ...stateItem(c, nowMs) },
            { key: 'refused', label: '429 за 7 дней', ...refusedItem(c) },
            { key: 'forecast', label: 'Прогноз 24 ч', ...forecastItem(state.forecast) },
            { key: 'skipped', label: 'Перезатянуть', sub: 'затянуто без :2053', ...skippedItem() },
            { key: 'night', label: 'Ночная очередь', ...nightItem(state.night) },
            { key: 'start-list', label: 'Следующий стартлист', ...slotItem(state.monitor, 'start-list') },
            { key: 'results', label: 'Следующие результаты', ...slotItem(state.monitor, 'results-auto') },
            {
                key: 'gap', label: 'Пауза', value: `${server.gapSeconds} с`,
                details: [`между запросами к loglig.com / isr.org.il — ${esc(server.rateLabel)}`,
                    `${code('LogligRequestGapMs')} · <a href="/Admin/Settings" class="text-admin-accent no-underline hover:underline">изменить в Settings</a>`],
            },
        ];
    }

    // ── Отрисовка ────────────────────────────────────────────────────────────────────────
    let focusKey = null; // чип, по которому открыли панель: его раздел подсвечен

    function render() {
        const list = items();
        chipsEl.innerHTML = list.map(i => D.chip(i.key, i.label, i.value, i.cls, i.sub ? `${i.label} — ${i.sub}` : '')).join('');
        if (panel.hidden) return;
        const scroll = panelBody.scrollTop;
        panelBody.innerHTML = list.map(i => `<section data-item="${esc(i.key)}" class="border-b border-admin-border px-5 py-3 ${i.key === focusKey ? 'bg-admin-surface-hover' : ''}">
            <h3 class="m-0 text-[11px] font-bold uppercase tracking-[.08em] text-admin-text-muted">${esc(i.label)}${i.sub ? ` <span class="font-normal normal-case tracking-normal">— ${esc(i.sub)}</span>` : ''}</h3>
            <div class="mt-1 text-base font-bold ${i.cls || 'text-white'}">${esc(i.value)}</div>
            ${i.details.length ? `<ul class="m-0 mt-1.5 flex list-none flex-col gap-1 p-0 text-xs leading-snug text-admin-text">${i.details.map(x => `<li>${x}</li>`).join('')}</ul>` : ''}
        </section>`).join('');
        panelBody.scrollTop = scroll;
    }

    // ── Панель справа ────────────────────────────────────────────────────────────────────
    function openPanel(key) {
        if (M.detailKey && M.detailKey()) M.closeDetail(); // панель службы на том же месте — не обе сразу
        focusKey = key || null;
        panel.hidden = false;
        line.setAttribute('aria-expanded', 'true');
        render();
        const target = key && panelBody.querySelector(`[data-item="${CSS.escape(key)}"]`);
        if (target) target.scrollIntoView({ block: 'nearest' }); else panelBody.scrollTop = 0;
        panel.querySelector('[data-loglig-panel-close]').focus({ preventScroll: true });
    }

    function closePanel(returnFocus) {
        if (panel.hidden) return;
        panel.hidden = true;
        focusKey = null;
        line.setAttribute('aria-expanded', 'false');
        if (returnFocus) line.focus({ preventScroll: true });
    }

    line.addEventListener('click', e => {
        const chip = e.target.closest('[data-chip]');
        openPanel(chip ? chip.dataset.chip : null);
    });
    panel.addEventListener('click', e => {
        if (e.target.closest('[data-loglig-panel-close]')) closePanel(true);
        // «карточка службы →»: её панель открывает общий обработчик страницы (data-job), эта уступает место.
        else if (e.target.closest('[data-job]')) closePanel(false);
    });
    // Клик вне панели закрывает её. Не считаются: сама строка, попап «Подробно», справка «ⓘ».
    document.addEventListener('pointerdown', e => {
        if (panel.hidden || !e.target.closest) return;
        if (e.target.closest('#jobs-loglig-panel, #jobs-loglig-line, #jobs-loglig-pop, #admin-note-pop')) return;
        closePanel(false);
    });
    document.addEventListener('keydown', e => {
        // Попап «Подробно» поверх панели закрывается первым (jobs-loglig-pop.js).
        if (e.key !== 'Escape' || panel.hidden || e.defaultPrevented) return;
        const pop = document.getElementById('jobs-loglig-pop');
        if (pop && !pop.hidden) return;
        e.preventDefault();
        closePanel(true);
    });

    // ── Данные ───────────────────────────────────────────────────────────────────────────
    async function load() {
        const [card, night] = await Promise.all([
            api('/api/admin/dashboard/loglig').catch(() => null),
            api('/api/admin/jobs/loglig-night-queue').catch(() => null),
        ]);
        state.card = card;
        state.night = night;
        render();
    }

    document.addEventListener('jobs:loglig-forecast', e => { state.forecast = e.detail; render(); });
    document.addEventListener('jobs:monitor', e => { state.monitor = e.detail; render(); });
    // «Обновить» страницы (его же нажимает сохранение уровня) — перечитать и карточку с очередью.
    const refresh = document.getElementById('jobs-refresh');
    if (refresh) refresh.addEventListener('click', load);

    M.logligPanel = { open: openPanel, close: closePanel, isOpen: () => !panel.hidden };

    render();
    load();
})();
