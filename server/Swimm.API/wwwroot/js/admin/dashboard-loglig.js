// Блок «loglig :2053» дашборда /Admin (docs/admin-pages/index.md, раздел «Блок loglig»;
// план docs/plans/loglig-week-budget-plan.md §7). Рисует строку блока и панель деталей из ответа
// GET /api/admin/dashboard/loglig (LogligDayCard): сегодня по процессам, прогноз обязательных на 7 суток,
// счётчик за 7 прошедших суток. Цвет и тексты пометок считает сервер (LogligDayCardRules).
// Классический скрипт: грузится ДО dashboard.js, отдаёт window.AdminDashLoglig.build(card).
// esc() и fmtN() — глобальные, из _Layout.cshtml. Классы Tailwind собирает @source по wwwroot/js/admin/**.
(function () {
    // Полные литералы классов — иначе Tailwind их не увидит.
    const NOTE = { ok: 'text-admin-text-muted', warn: 'text-admin-warning', danger: 'text-admin-danger' };
    const TONE = { ok: 'text-admin-success', warn: 'text-admin-warning', danger: 'text-admin-danger' };
    const PROC = { prod: 'прод', prodadmin: 'ProdAdmin', local: 'local' };

    const dm = iso => { const [, m, d] = String(iso).split('-'); return `${d}.${m}`; };
    const wd = iso => ['вс', 'пн', 'вт', 'ср', 'чт', 'пт', 'сб'][new Date(`${iso}T12:00:00Z`).getUTCDay()];
    const num = (v, cls) => `<td class="px-0.5 py-1 text-right ${v ? (cls || 'text-admin-text') : 'text-admin-text-muted/50'}">${v ? fmtN(v) : '·'}</td>`;
    const th = (label, title) => `<th class="px-0.5 py-1 text-right font-normal"${title ? ` title="${esc(title)}"` : ''}>${esc(label)}</th>`;
    const h4 = text => `<h4 class="mt-4 mb-1 px-1 text-[10px] font-normal tracking-[.04em] uppercase text-admin-text-muted">${esc(text)}</h4>`;
    const table = (head, body) => `<table class="w-full border-collapse font-mono text-[11px]">
        <thead><tr class="text-admin-text-muted border-b border-admin-border">${head}</tr></thead><tbody>${body}</tbody></table>`;

    // Коробка пилюли — одна на дашборд и на строку «loglig» страницы /Admin/Jobs (chip ниже).
    const BOX = 'inline-flex items-center gap-1 bg-admin-bg border border-admin-border rounded-md px-2.5 py-1 text-[11px] whitespace-nowrap';

    function pill(value, label, cls) {
        return `<span class="${BOX}"><span class="font-bold text-[13px] ${cls || 'text-admin-text'}">${esc(value)}</span><span class="text-admin-text-muted">${esc(label)}</span></span>`;
    }

    // Чип «подпись: значение» для строки /Admin/Jobs (jobs-loglig-line.js): та же коробка, подпись впереди.
    function chip(key, label, value, cls, title) {
        return `<span data-chip="${esc(key)}" class="${BOX}"${title ? ` title="${esc(title)}"` : ''}><span class="text-admin-text-muted">${esc(label)}:</span><span class="font-bold ${cls || 'text-admin-text'}">${esc(value)}</span></span>`;
    }

    // Процесс, чьи цифры в карточке главные: тот, где идут заборы по расписанию.
    const headOf = c => c.todayByProcess.find(t => t.runsPulls) || c.todayByProcess[0];

    // --- Строка блока ---
    function buildRowHtml(c, head) {
        const pills = [
            pill(`Ур. ${c.level}`, `потолок ${fmtN(c.cap)}`),
            pill(`${fmtN(head.used.total)} / ${fmtN(c.cap)}`, `сегодня · ${PROC[head.process] || head.process}`, TONE[c.tone]),
            c.jobsEnabled ? pill(fmtN(head.reserve), 'заборам ещё') : pill('выкл', ':2053 для фона', 'text-admin-warning'),
            pill(fmtN(head.left), 'остаток', head.left ? 'text-admin-success' : 'text-admin-warning'),
            // Проба :2053 — только когда включена: подряд без 429, последний исход 429 — красным.
            c.probe && c.probe.enabled ? pill(fmtN(c.probe.streak), 'проба: подряд без 429', (c.probe.lastStatus === '429' || c.probe.lastStatus === 'still') ? 'text-admin-danger' : 'text-admin-text') : '',
        ].join('');
        const note = c.notes.length ? `<div class="text-[11px] ${NOTE[c.tone]} truncate" title="${esc(c.notes.join('\n'))}">${esc(c.notes[0])}${c.notes.length > 1 ? ` · ещё ${c.notes.length - 1}` : ''}</div>` : '';
        return `<div class="flex flex-wrap gap-1.5 items-center">${pills}</div>${note}`;
    }

    // --- Таблицы панели ---
    const USAGE_HEAD = th('SL', 'старт-листы') + th('рег', 'регламент') + th('зач', 'клубный зачёт') + th('прог', 'программа соревнования')
        + th('проба', 'проба «есть ли промежуточные»') + th('карт', 'карточки пловцов') + th('пром', 'промежуточные')
        + th('проч', 'страницы заплывов, шкала очков, прочее') + th('всего') + th('ост', 'осталось неиспользованным')
        + th('429', 'ответов 429') + th('отказ', 'не пущено дневным потолком');
    function usageCells(u) {
        return num(u.sl) + num(u.regulation) + num(u.standings) + num(u.programme) + num(u.probe) + num(u.cards) + num(u.splits)
            + num(u.other) + num(u.total, 'text-white font-bold') + `<td class="px-0.5 py-1 text-right text-admin-text-muted">${u.unused == null ? '—' : fmtN(u.unused)}</td>`
            + num(u.refused429, 'text-admin-danger') + num(u.capRefused, 'text-admin-danger');
    }

    function todayHtml(c) {
        const rows = c.todayByProcess.map(t => `<tr class="border-b border-admin-border/50">
            <td class="px-0.5 py-1 text-left text-admin-text whitespace-nowrap">${esc(PROC[t.process] || t.process)}</td>${usageCells({ ...t.used, unused: t.left })}</tr>`).join('');
        const e = c.expectedToday;
        const expected = !e ? 'прогноз не посчитался'
            : e.total ? `ещё ожидается сегодня: ${fmtN(e.total)} обязательных — SL ${fmtN(e.sl)}, регламент ${fmtN(e.regulation)}, зачёт ${fmtN(e.standings)}, программа ${fmtN(e.programme)}${e.probe ? `, проба ${fmtN(e.probe)}` : ''}`
            : 'обязательных до конца суток не ожидается';
        return h4(`Сегодня, ${dm(c.today)} — ушло (в колонке «ост» — остаток для необязательного)`)
            + table(`<th class="px-0.5 py-1 text-left font-normal">процесс</th>${USAGE_HEAD}`, rows)
            + `<div class="mt-1 px-1 text-[11px] text-admin-text-muted">${esc(expected)}</div>`;
    }

    function futureHtml(c) {
        if (!c.future.length) return h4('Будущие 7 суток') + `<div class="px-1 text-[11px] text-admin-warning">прогноз не посчитался</div>`;
        const rows = c.future.map(d => {
            const cls = d.left < 0 ? 'text-admin-danger' : d.total && d.total >= d.cap * 0.8 ? 'text-admin-warning' : 'text-admin-success';
            return `<tr class="border-b border-admin-border/50">
                <td class="px-0.5 py-1 text-left text-admin-text whitespace-nowrap">${dm(d.day)} <span class="text-admin-text-muted">${wd(d.day)}</span></td>
                ${num(d.sl)}${num(d.regulation)}${num(d.standings)}${num(d.programme)}${num(d.probe)}${num(d.total, 'text-white font-bold')}
                <td class="px-0.5 py-1 text-right text-admin-text-muted">${fmtN(d.cap)}</td>
                <td class="px-0.5 py-1 text-right font-bold ${cls}">${d.left < 0 ? `не хватает ${fmtN(-d.left)}` : fmtN(d.left)}</td></tr>`;
        }).join('');
        return h4('Будущие 7 суток — обязательные запросы и что останется карточкам')
            + table(`<th class="px-0.5 py-1 text-left font-normal">день</th>${th('SL')}${th('рег', 'регламент')}${th('зач', 'клубный зачёт')}${th('прог', 'программа')}${th('проба')}${th('обяз.', 'всего обязательных')}${th('потолок')}${th('останется')}`, rows);
    }

    function pastHtml(c) {
        if (!c.counterSince)
            return h4('Прошедшие 7 суток') + `<div class="px-1 text-[11px] text-admin-text-muted">нет данных — счётчик ещё пуст. До него — <a class="text-admin-accent no-underline hover:underline" href="/Admin/Jobs">«Статистика loglig» на /Admin/Jobs</a>.</div>`;
        let lastDay = null, noData = 0;
        const rows = c.past.map(u => {
            if (u.noData) { noData++; return ''; }
            const first = u.day !== lastDay; lastDay = u.day;
            return `<tr class="${first ? 'border-t border-admin-border' : ''}">
                <td class="px-0.5 py-1 text-left text-admin-text whitespace-nowrap">${first ? `${dm(u.day)} <span class="text-admin-text-muted">${wd(u.day)}</span>` : ''}</td>
                <td class="px-0.5 py-1 text-left text-admin-text-muted whitespace-nowrap">${esc(PROC[u.process] || u.process)}</td>
                <td class="px-0.5 py-1 text-right text-admin-text-muted whitespace-nowrap" title="уровень дня и его потолок">${esc(u.levels)}${u.cap == null ? '' : ` / ${fmtN(u.cap)}`}</td>${usageCells(u)}</tr>`;
        }).join('');
        const since = noData ? `<div class="mt-1 px-1 text-[11px] text-admin-text-muted">раньше ${dm(c.counterSince)} — нет данных (счётчик с ${dm(c.counterSince)}); до него — <a class="text-admin-accent no-underline hover:underline" href="/Admin/Jobs">«Статистика loglig» на /Admin/Jobs</a>.</div>` : '';
        return h4('Прошедшие 7 суток — по факту')
            + table(`<th class="px-0.5 py-1 text-left font-normal">день</th><th class="px-0.5 py-1 text-left font-normal">проц.</th>${th('ур./пот.', 'уровень дня и его потолок')}${USAGE_HEAD}`, rows)
            + since;
    }

    // --- Проба :2053 (задача loglig-2053-probe): включатель, последняя проба, подряд без 429, следующая, последние 429 ---
    const PROBE_STATUS = {
        ok: ['ответ', 'text-admin-success'], '429': ['429', 'text-admin-danger'],
        still: ['всё ещё 429', 'text-admin-danger'], series: ['серия', 'text-admin-text'],
        blocked: ['закрыто', 'text-admin-warning'], error: ['сбой сети', 'text-admin-warning'], failed: ['прогон упал', 'text-admin-danger'],
    };
    function probeHtml(c) {
        const p = c.probe;
        if (!p) return h4('Проба :2053') + `<div class="px-1 text-[11px] text-admin-warning">журнал пробы не прочитался</div>`;
        const [label, cls] = PROBE_STATUS[p.lastStatus] || ['—', 'text-admin-text-muted'];
        const facts = [
            `<span class="${p.enabled ? 'text-admin-success' : 'text-admin-text-muted'}">${p.enabled ? 'включена' : 'выключена'}</span> (${esc(p.enabledKey)}), раз в ${fmtN(p.intervalHours)} ч (${esc(p.intervalKey)})`,
            `только проба: <span class="font-bold ${p.probeOnly ? 'text-admin-warning' : 'text-admin-text-muted'}">${p.probeOnly ? 'вкл — :2053 закрыт всем, кроме пробы' : 'выкл'}</span> (${esc(p.probeOnlyKey)})`,
            `User-Agent пробы: <span class="font-bold text-admin-text">${esc(p.userAgent || 'neutral')}</span> (${esc(p.userAgentKey)})`
                + ((p.byUserAgent || []).length ? ' · за журнал: ' + p.byUserAgent.map(t => `${esc(t.userAgent)} — проб ${fmtN(t.probes)}, 429: <span class="${t.tooMany ? 'text-admin-danger' : 'text-admin-text'}">${fmtN(t.tooMany)}</span>`).join('; ') : ''),
            `замер блока после 429: ${p.blockCheckMinutes > 0 ? `раз в ${fmtN(p.blockCheckMinutes)} мин` : '<span class="text-admin-text-muted">выкл — проба уважает Retry-After</span>'} (${esc(p.blockCheckKey)})`
                + (p.measuringSince ? ` · <span class="font-bold text-admin-warning">идёт сейчас: с ${esc(p.measuringSinceText)}, проверок ${fmtN(p.measuringChecks)}</span>` : ''),
            `серия: ${p.seriesEnabled ? `<span class="font-bold text-admin-warning">вкл — в следующий срок, до ${fmtN(p.seriesMax)} запросов, пауза ${fmtN(p.seriesGapSeconds)} с</span>` : 'выкл'} (${esc(p.seriesEnabledKey)}, ${esc(p.seriesMaxKey)}, ${esc(p.seriesGapKey)})`
                + (p.lastSeries ? ` · последняя: ${esc(p.lastSeries.atText)} — ${esc(p.lastSeries.summary)}` : ''),
            p.lastAt ? `последняя: ${esc(p.lastAtText)} — <span class="font-bold ${cls}">${esc(label)}</span>${p.lastSummary ? ` · ${esc(p.lastSummary)}` : ''}` : 'проб ещё не было',
            `подряд без 429: <span class="font-bold text-admin-text">${fmtN(p.streak)}</span>`,
            `следующая: ${esc(p.nextText)}`,
        ].map(f => `<div>${f}</div>`).join('');
        const rows = p.recent429.map(r => `<tr class="border-b border-admin-border/50">
            <td class="px-0.5 py-1 text-left text-admin-text whitespace-nowrap">${esc(r.atText)} <span class="text-admin-text-muted">${esc(PROC[r.process] || r.process)}</span></td>
            <td class="px-0.5 py-1 text-right text-admin-text" title="${r.sinceDay ? `с суток ${dm(r.sinceDay)} (счётчик суточный)` : 'с начала счётчика'}">${r.requestsSincePrevious == null ? '?' : fmtN(r.requestsSincePrevious)}</td>
            ${num(r.probesBefore)}
            <td class="px-0.5 py-1 text-right text-admin-danger whitespace-nowrap" title="${r.retryAfterSeconds == null ? '' : `${fmtN(r.retryAfterSeconds)} с`}">${esc(r.retryAfterText)}</td>
            <td class="px-0.5 py-1 text-right ${r.lastedSeconds != null ? 'text-admin-success' : 'text-admin-text-muted'} whitespace-nowrap">${esc(r.lastedText || '—')}</td>
            <td class="px-0.5 py-1 text-right text-admin-text-muted whitespace-nowrap">${esc(r.untilText || '—')}</td>
            <td class="px-0.5 py-1 text-right text-admin-text whitespace-nowrap">${esc(r.userAgent || 'none')}</td>
            <td class="px-0.5 py-1 text-right text-admin-text whitespace-nowrap" title="${esc(r.denialText || '')}">${esc(r.deniedBy === 'cloudflare' ? 'Cloudflare' : r.deniedBy === 'origin' ? 'сервер' : '—')}</td></tr>`).join('');
        const recent = rows
            ? table(`<th class="px-0.5 py-1 text-left font-normal">429 пришёл</th>${th('запросов', 'запросов процесса к :2053 с суток прошлого 429 (все виды)')}${th('проб', 'проб подряд без 429 перед этим')}${th('Retry-After')}${th('длился', 'замер блока: от 429 до первого ответа не 429 — верхняя граница, точность — шаг проверки; «идёт…» — замер сейчас; «—» — не мерили')}${th('закрыто до')}${th('UA', 'режим User-Agent пробы: neutral — нейтральный робот-UA, none — без заголовка')}${th('отказал', 'Cloudflare или сервер за ним — по заголовкам cf-* и странице отказа; подробности — во всплывающей подсказке')}`, rows)
            : `<div class="px-1 text-[11px] text-admin-text-muted">429 в журнале пробы нет</div>`;
        return h4('Проба :2053 — один запрос раз в интервал (после 429 — замер блока), мимо выключателей и потолка')
            + `<div class="px-1 text-[11px] text-admin-text-muted flex flex-col gap-0.5">${facts}</div>`
            + h4(`Последние 429 (до 5)`) + recent;
    }

    function buildDetailHtml(c) {
        const notes = c.notes.map(n => `<div class="px-1 text-xs ${NOTE[c.tone]}">⚠ ${esc(n)}</div>`).join('');
        return `<div class="mt-2 flex items-center gap-2 px-1 text-[11px] text-admin-text-muted"><span data-note="dashboard.loglig"></span>сутки — по Израилю; счёт и потолок свои у каждого процесса</div>
            ${notes ? `<div class="mt-2 flex flex-col gap-0.5">${notes}</div>` : ''}
            <div class="overflow-x-auto">${todayHtml(c)}${futureHtml(c)}${pastHtml(c)}${probeHtml(c)}</div>`;
    }

    // Блок для дашборда. c — ответ /dashboard/loglig (или null — не загрузился).
    function build(c) {
        const base = { key: 'loglig', title: 'loglig :2053', href: '/Admin/Jobs', metrics: [] };
        if (!c) return { ...base, heroValue: '—', heroSubs: 'карточка запросов к loglig.com:2053 не загрузилась' };
        const head = headOf(c);
        return {
            ...base,
            heroValue: `<span class="${TONE[c.tone] || ''}">${fmtN(head.used.total)}</span><span class="text-admin-text-muted text-sm font-normal"> / ${fmtN(c.cap)}</span>`,
            heroSubs: c.headline,
            rowHtml: buildRowHtml(c, head),
            detailHtml: buildDetailHtml(c),
        };
    }

    // chip / head / tone / noteTone / proc — для строки и панели «loglig» на /Admin/Jobs: те же правила и та же коробка.
    window.AdminDashLoglig = {
        build, chip, head: headOf,
        tone: c => TONE[c.tone] || '', noteTone: c => NOTE[c.tone] || '', proc: p => PROC[p] || p,
    };
})();
