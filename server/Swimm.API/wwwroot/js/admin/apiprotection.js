// Скрипт страницы /Admin/ApiProtection (Pages/Admin/ApiProtection.cshtml, docs/admin-pages/apiprotection.md).
// Классический скрипт; esc() — глобальная из _Layout. Данные — GET /api/admin/apiprotection/overview.
// Только просмотр: никаких кнопок управления. Всё из ответа (хэши, User-Agent, пути — недоверенный текст с прода) — через esc().
// Tailwind-классы — только те, что уже есть в appinsights.js / AppInsights.cshtml (бандл не пересобирается).
(() => {
    const RANGES = ['1h', '24h', '7d'];

    // Как TILE_TONE в appinsights.js: рамка плитки и цвет числа.
    const TILE_TONE = {
        warning: ['border-admin-warning/60 bg-admin-warning/5', 'text-admin-warning'],
        neutral: ['border-admin-border', 'text-admin-text'],
    };

    const $ = id => document.getElementById(id);
    const els = { conn: $('ap-conn'), generated: $('ap-generated'), body: $('ap-body'), refresh: $('ap-refresh'), range: $('ap-range') };

    // Период живёт в query (?range=), чтобы ссылка открывалась так же; неверное — умолчание.
    const params = new URLSearchParams(location.search);
    const state = { range: RANGES.includes(params.get('range')) ? params.get('range') : '24h', busy: false };
    let seq = 0;

    const p2 = n => String(n).padStart(2, '0');
    // Местное время браузера, «ДД.ММ ЧЧ:ММ».
    const stamp = iso => { if (!iso) return '—'; const d = new Date(iso); return `${p2(d.getDate())}.${p2(d.getMonth() + 1)} ${p2(d.getHours())}:${p2(d.getMinutes())}`; };
    const fmtN = n => (n ?? 0).toLocaleString('ru-RU');

    function syncUrl() {
        history.replaceState(null, '', `${location.pathname}?${new URLSearchParams({ range: state.range })}${location.hash}`);
    }

    // Сегментные кнопки: активная — primary, остальные — ghost; на время запроса неактивны.
    function paintControls() {
        els.range.querySelectorAll('button').forEach(b => {
            const on = b.dataset.range === state.range;
            b.classList.toggle('admin-btn-primary', on);
            b.classList.toggle('admin-btn-ghost', !on);
            b.setAttribute('aria-pressed', on ? 'true' : 'false');
            b.disabled = state.busy;
        });
        els.refresh.disabled = state.busy;
    }

    // --- Шапка ---
    function renderHead(d) {
        const c = d.connection || {};
        const dot = c.state === 'ok' ? 'bg-admin-success' : c.state === 'failed' ? 'bg-admin-warning' : 'bg-admin-border';
        els.conn.innerHTML = `<span class="inline-block w-2 h-2 rounded-full mr-2 align-middle ${dot}"></span>` +
            `<strong class="text-admin-text">${esc(c.title)}</strong>` +
            (c.state === 'ok' && c.text ? ` <span>— ${esc(c.text)}</span>` : '');
        // «Кэш 2 мин» — только у прочитанных данных: состояния без данных сервер не кэширует.
        els.generated.textContent = d.generatedAt && c.state === 'ok' ? `данные на ${stamp(d.generatedAt)} (кэш 2 мин)` : '';
    }

    // --- Карточки состояния без данных / сбой запроса (как в appinsights.js) ---
    function copyBlock(text) {
        return `<div class="mt-3 flex items-start gap-3">
            <pre class="m-0 flex-1 min-w-0 overflow-x-auto rounded-md border border-admin-border bg-admin-bg p-3 text-[0.8rem] text-admin-text">${esc(text)}</pre>
            <button type="button" data-copy="${esc(text)}" class="admin-btn admin-btn-ghost py-1 px-2.5 text-xs shrink-0">Скопировать</button>
        </div>`;
    }

    function stateCard(c) {
        const frame = c.state === 'failed' ? 'border-admin-warning/60 bg-admin-warning/5' : 'border-admin-border';
        const heading = c.state === 'failed' ? 'text-admin-warning' : 'text-admin-text';
        return `<div class="admin-card p-6 ${frame}">
            <div class="text-lg font-semibold ${heading}">${esc(c.title)}</div>
            <div class="mt-1 text-sm text-admin-text-muted leading-relaxed">${esc(c.text)}</div>
            ${c.hint ? copyBlock(c.hint) : ''}
        </div>`;
    }

    function failCard(msg) {
        return `<div class="admin-card p-6 border-admin-warning/60 bg-admin-warning/5">
            <div class="text-lg font-semibold text-admin-warning">Не удалось загрузить</div>
            <div class="mt-1 text-sm text-admin-text-muted">${esc(msg)}</div>
            <button type="button" id="ap-retry" class="admin-btn admin-btn-primary mt-3 py-1 px-3">Повторить</button>
        </div>`;
    }

    // --- Плитки ---
    function tile(label, value, sub, warn) {
        const [frame, num] = TILE_TONE[warn ? 'warning' : 'neutral'];
        return `<div class="admin-card block w-full min-w-0 p-3 text-left ${frame}">
            <div class="text-[11px] font-semibold uppercase tracking-wide text-admin-text-muted">${esc(label)}</div>
            <div class="mt-1 break-words text-2xl font-bold leading-tight ${num}">${esc(value)}</div>
            <div class="mt-0.5 text-[11px] leading-snug text-admin-text-muted">${esc(sub)}</div>
        </div>`;
    }

    function tiles(d) {
        const t = d.totals;
        return `<div class="grid grid-cols-2 lg:grid-cols-3 gap-3 mb-6">
            ${tile('Запросов', fmtN(t.requests), `API ${fmtN(t.apiRequests)} · страницы ${fmtN(t.pageRequests)}`, false)}
            ${tile('Отказов 429', fmtN(t.rejected), 'лимит частоты и ступень 3', t.rejected > 0)}
            ${tile('Подозрительных', fmtN(t.suspects), 'записей «подозрительный клиент»', t.suspects > 0)}
            ${tile('Клиентов в пике', fmtN(t.peakKeys), 'разных за 5 минут, максимум', false)}
            ${tile('Замедляли', fmtN(t.slowed), 'разных клиентов на ступенях 1–2', t.slowed > 0)}
            ${tile('Блокировали', fmtN(t.blocked), 'разных клиентов на ступени 3 (429)', t.blocked > 0)}
            ${tile('Урезали', fmtN(t.stripped), 'ответов без наших выводов (ступень 2)', t.stripped > 0)}
        </div>`;
    }

    // --- Как это работает сейчас ---
    function rules(d) {
        const l = d.limits, th = d.thresholds;
        const limit = l
            ? `Лимит: ${fmtN(l.perMinute)} в минуту · ${fmtN(l.perDay)} в сутки на адрес; вошедшему вдвое больше.`
            : 'Лимит неизвестен: сводок за период нет.';
        // Числа З3д — действующие значения /Admin/Settings, сервер кладёт их в data-атрибуты #ap-body.
        const live = els.body.dataset, num = v => fmtN(Number(v) || 0);
        const bots = live.bots === '1'
            ? `Боты (клиент сам назвался роботом: curl, ClaudeBot, GPTBot…) — свой потолок за час: больше ${num(live.bot1)} запросов — задержка 1–3 с,
                больше ${num(live.bot2)} — задержка и ответы без наших выводов, больше ${num(live.bot3)} — 429;
                ${num(live.botDiversity)} разных пловцов или соревнований — сразу ступень 2 до конца часа.
                Одновременно — не больше ${num(live.botConcurrent)} запросов одного бота и ${num(live.botConcurrentTotal)} всех вместе; лишние ждут до ${num(live.botWait)} с, затем 429.`
            : 'Боты: свой потолок выключен — назвавшиеся роботом идут по общим порогам.';
        const pace = live.pace === '1'
            ? `Темп: ${num(live.pacePerMinute)} страниц за минуту (HTML, не запросы API; вошедшему вдвое больше) — ступень 2 до конца часа, как бы клиент ни назвался.`
            : 'Темп: проверка выключена.';
        const last = d.totals.lastSummaryAt ? `Последняя сводка пришла ${stamp(d.totals.lastSummaryAt)}.` : '';
        return `<div class="admin-card mb-4 px-4 py-3">
            <h2 class="m-0 flex items-center gap-1.5 text-base font-semibold text-admin-accent">Как это работает сейчас <span data-note="apiprotection.tip-rules"></span></h2>
            <p class="m-0 mt-2 text-sm text-admin-text">${esc(limit)} <span class="text-admin-text-muted">${esc(last)}</span></p>
            <p class="m-0 mt-1 text-sm text-admin-text">Клиент «подозрительный», когда за час набрал ${fmtN(th.suspectPerHour)} запросов,
                ${fmtN(th.suspectSwimmersPerHour)} разных пловцов или ${fmtN(th.suspectCompetitionsPerHour)} разных соревнований.</p>
            <p class="m-0 mt-1 text-sm text-admin-text">Ступени за час: больше ${fmtN(th.stage1PerHour)} запросов — задержка 1–3 с,
                больше ${fmtN(th.stage2PerHour)} — задержка и ответы без наших выводов (уровни, PB/SB, рекорды, рейтинги; протокол остаётся), больше ${fmtN(th.stage3PerHour)} — 429. Вошедшему вдвое выше;
                проверенных Googlebot и Bingbot пороги не касаются.</p>
            <p class="m-0 mt-1 text-sm text-admin-text">Разнообразие: ${fmtN(th.suspectSwimmersPerHour)} разных пловцов или ${fmtN(th.suspectCompetitionsPerHour)} разных соревнований за час —
                сразу ступень 2 этому клиенту до конца часа, сколько бы запросов он ни сделал (вошедшему вдвое больше).</p>
            <p class="m-0 mt-1 text-sm text-admin-text">${bots}</p>
            <p class="m-0 mt-1 text-sm text-admin-text">${pace}
                <span class="text-admin-text-muted">Числа ботов и темпа — действующие, из <a href="/Admin/Settings">/Admin/Settings</a> (<code>ReadApiBot…</code>, <code>ReadApiPagePace…</code>).</span></p>
            <p class="m-0 mt-0.5 text-[11px] text-admin-text-muted">Пороги — умолчания кода; на проде могут быть переопределены настройками <code>ReadApi__Watch__*</code> и <code>ReadApi__Degrade__*</code>
                (ступень по разнообразию и её пороги — на <a href="/Admin/Settings">/Admin/Settings</a>, все ключи — в блоке «Параметры защиты» внизу). Подозрение по числу запросов — только запись; замедляют и блокируют ступени.</p>
        </div>`;
    }

    // --- График: столбики запросов, поверх — 429 того же интервала ---
    function chart(d) {
        const rows = d.timeline || [];
        const head = `<div class="px-4 pt-3 pb-2"><h2 class="m-0 text-base font-semibold text-admin-accent">Запросы и отказы 429</h2></div>`;
        if (!rows.length) return `<div class="admin-card mb-4 overflow-hidden">${head}<div class="px-4 py-3 text-sm text-admin-text-muted">Данных для графика нет.</div></div>`;

        const H = 120, plot = 116, step = 10;
        const max = Math.max(...rows.map(r => r.requests), 1);
        const h = v => v > 0 ? Math.max(Math.round(v / max * plot), 2) : 0;
        const bars = rows.map((r, i) => {
            const x = i * step;
            const hr = h(r.requests), hx = h(r.rejected);
            return `<g><title>${esc(`${stamp(r.at)} — ${fmtN(r.requests)} запросов, ${fmtN(r.rejected)} отказов`)}</title>
                <rect x="${x}" y="0" width="${step}" height="${H}" fill="transparent"/>
                <g class="text-admin-text-muted"><rect x="${x + 1}" y="${H - hr}" width="${step - 2}" height="${hr}" fill="currentColor"/></g>
                <g class="text-admin-danger"><rect x="${x + 1}" y="${H - hx}" width="${step - 2}" height="${hx}" fill="currentColor"/></g></g>`;
        }).join('');
        return `<div class="admin-card mb-4 overflow-hidden">${head}
            <div class="px-4 pb-1"><svg viewBox="0 0 ${Math.max(rows.length, 24) * step} ${H}" preserveAspectRatio="none" width="100%" height="${H}" role="img" aria-label="Запросы и отказы 429 по интервалам">${bars}</svg></div>
            <div class="px-4 pb-3 text-[11px] text-admin-text-muted">Один столбик — ${esc(d.bucketLabel)}; серый — запросы, красный — отказы 429 (в пике ${fmtN(max)} запросов). Время — местное.</div>
        </div>`;
    }

    // --- Таблицы ---
    function section(title, hint, headers, rows, empty, note) {
        const table = rows.length
            ? `<div class="overflow-x-auto"><table class="admin-table"><thead><tr>${headers.map(h => `<th>${esc(h)}</th>`).join('')}</tr></thead>
               <tbody>${rows.join('')}</tbody></table></div>`
            : `<div class="px-4 py-3 text-sm text-admin-text-muted">${esc(empty)}</div>`;
        return `<div class="admin-card mb-4 overflow-hidden">
            <div class="px-4 pt-3 pb-2"><h2 class="m-0 flex items-center gap-1.5 text-base font-semibold text-admin-accent">${esc(title)}${note ? ` <span data-note="${note}"></span>` : ""}</h2>
            ${hint ? `<div class="text-[11px] text-admin-text-muted mt-0.5">${esc(hint)}</div>` : ''}</div>
            ${table}</div>`;
    }
    const when = iso => `<td class="whitespace-nowrap text-xs">${esc(stamp(iso))}</td>`;
    // Вошедший пользователь: имя из базы (его присылает только ProdAdmin) и номер; без имени — один номер.
    const userLabel = (d, id) => {
        const name = (d.userNames || {})[id];
        return name
            ? `${esc(name)} <span class="font-mono text-admin-text-muted">#${esc(id)}</span>`
            : `пользователь <span class="font-mono">${esc(id)}</span>`;
    };
    // Колонка «Вошёл» у клиента: «не вошёл» / «вошёл · кто». У сводок до 11.12.2026 номера нет — просто «вошёл».
    const signedCell = (d, c) => !c.signedIn
        ? '<span class="text-admin-text-muted">не вошёл</span>'
        : `вошёл${c.userId ? ` · ${userLabel(d, c.userId)}` : ''}`;
    const REASONS = { requests: 'запросов за час', swimmers: 'разных пловцов', competitions: 'разных соревнований' };

    function clients(d) {
        const rows = (d.clients || []).map(c => `<tr>
            <td class="font-mono text-xs">${esc(c.key)}${c.flagged ? ' <span class="text-admin-warning">⚠ подозрительный</span>' : ''}</td>
            <td class="text-xs">${esc(c.userAgentClass || '—')}</td>
            <td class="text-xs">${signedCell(d, c)}</td>
            <td class="text-right font-semibold">${fmtN(c.requests)}</td>
            <td class="text-right ${c.rejected > 0 ? 'text-admin-warning font-semibold' : 'text-admin-text-muted'}">${fmtN(c.rejected)}</td>
            <td class="text-right">${fmtN(c.peakHour)}</td>
            <td class="text-right">${fmtN(c.pagesPerMinute || 0)}</td>
            <td class="text-right">${fmtN(c.swimmers)}</td>
            <td class="text-right">${fmtN(c.competitions)}</td>
            <td class="text-right ${c.stripped > 0 ? 'text-admin-warning font-semibold' : 'text-admin-text-muted'}">${fmtN(c.stripped)}</td>
            ${when(c.firstSeen)}${when(c.lastSeen)}</tr>`);
        return section('Top API clients',
            'Клиент — суточный хэш адреса (у вошедшего — пользователя): соль меняется каждые сутки по Израилю и при каждом перезапуске сайта, поэтому один и тот же клиент бывает разными строками. У вошедшего в колонке «Вошёл» — кто это (имя — только в ProdAdmin, локально номер). Здесь только те, кто попадал в десятку сводки.',
            ['Клиент', 'User-Agent', 'Вошёл', 'Запросов', '429', 'Пик за час', 'Стр./мин', 'Пловцов', 'Соревнований', 'Урезано', 'Первый раз', 'Последний раз'],
            rows, 'Клиентов в сводках за период нет.', 'apiprotection.tip-clients');
    }

    const place = s => { const p = [s.country, s.city].filter(Boolean).join(', '); return p ? `<br>${esc(p)}` : ''; };

    function suspects(d) {
        const rows = (d.suspects || []).map(s => `<tr>
            ${when(s.at)}
            <td class="font-mono text-xs">${esc(s.key)}</td>
            <td class="text-xs"><span class="font-mono">${esc(s.ip || '—')}</span>${place(s)}${s.userId ? `<br>${userLabel(d, s.userId)}` : ''}</td>
            <td class="text-xs">${esc(REASONS[s.reason] || s.reason)}</td>
            <td class="text-right font-semibold">${fmtN(s.requests)}</td>
            <td class="text-right ${s.rejected > 0 ? 'text-admin-warning font-semibold' : 'text-admin-text-muted'}">${fmtN(s.rejected)}</td>
            <td class="text-right">${fmtN(s.swimmers)}</td>
            <td class="text-right">${fmtN(s.competitions)}</td>
            <td class="text-xs">${esc(s.userAgentClass || '—')}${s.signedIn ? ' · вошёл' : ''}</td>
            <td class="font-mono text-xs text-admin-text-muted">${(s.topPaths ? s.topPaths.split(';') : []).map(esc).join('<br>') || '—'}</td></tr>`);
        return section('Подозрительные клиенты', 'Свежие первыми, до 50. Адрес пишется только здесь, у подозрительных (и в таблице ступеней); страну определяет Azure по адресу. Адрес — это провайдер или прокси, а не человек. Путь — шаблон (числа заменены на N), после «=» — сколько раз.',
            ['Когда', 'Клиент', 'Кто', 'Порог', 'Запросов', '429', 'Пловцов', 'Соревнований', 'User-Agent', 'Топ путей'],
            rows, 'Подозрительных за период нет.', 'apiprotection.tip-suspects');
    }

    const STAGES = { 1: '1 · задержка', 2: '2 · задержка + урезание', 3: '3 · 429' };
    const DEGRADE_REASONS = { threshold: 'порог за час', diversity: 'разнообразие за час', 'bot-threshold': 'потолок ботов за час', 'bot-diversity': 'разнообразие (бот)', pace: 'темп страниц в минуту', 'force-stage2': 'ручной список → 2', 'force-stage3': 'ручной список → 3' };

    function degrades(d) {
        const rows = (d.degrades || []).map(g => `<tr>
            ${when(g.at)}
            <td class="text-xs ${g.stage >= 3 ? 'text-admin-danger font-semibold' : 'text-admin-warning'}">${esc(STAGES[g.stage] || String(g.stage))}</td>
            <td class="font-mono text-xs">${esc(g.key || '—')}</td>
            <td class="text-xs"><span class="font-mono">${esc(g.ip || '—')}</span>${place(g)}${g.userId ? `<br>${userLabel(d, g.userId)}` : ''}</td>
            <td class="text-right font-semibold">${fmtN(g.requests)}</td>
            <td class="text-xs">${esc(DEGRADE_REASONS[g.reason] || g.reason)}</td>
            <td class="text-xs">${esc(g.userAgentClass || '—')}${g.signedIn ? ' · вошёл' : ''}</td></tr>`);
        return section('Кого замедляли и блокировали', 'Запись — когда клиент поднялся на ступень (не чаще раза на ступень в час), свежие первыми, до 50. «Запросов в час» — счёт на момент записи. Что делать с записью — «ⓘ» у заголовка.',
            ['Когда', 'Ступень', 'Клиент', 'Кто', 'Запросов в час', 'Причина', 'User-Agent'],
            rows, 'За период никого не замедляли и не блокировали.', 'apiprotection.tip-degrades');
    }

    function render(d) {
        renderHead(d);
        if (d.connection?.state !== 'ok') { els.body.innerHTML = stateCard(d.connection || {}); return; }
        const none = d.totals.summaries === 0
            ? `<div class="admin-card mb-4 px-4 py-3 text-sm text-admin-text-muted">Сводок за период нет: читающих запросов не было или учёт выключен (<code>ReadApi:Watch:Enabled</code>).</div>`
            : '';
        els.body.innerHTML = tiles(d) + none + rules(d) + chart(d) + clients(d) + degrades(d) + suspects(d);
    }

    async function load(refresh) {
        const my = ++seq;
        state.busy = true;
        paintControls();
        syncUrl();
        els.body.innerHTML = '<div class="admin-card p-6 text-admin-text-muted text-sm">Загрузка…</div>';
        try {
            const r = await fetch(`/api/admin/apiprotection/overview?range=${state.range}${refresh ? '&refresh=true' : ''}`, { credentials: 'same-origin', cache: 'no-store' });
            if (!r.ok) throw new Error(`${r.status} ${r.statusText}`);
            const d = await r.json();
            if (my !== seq) return;
            render(d);
        } catch (e) {
            if (my !== seq) return;
            els.body.innerHTML = failCard(e.message || 'ошибка запроса');
        } finally {
            if (my === seq) { state.busy = false; paintControls(); }
        }
    }

    els.range.addEventListener('click', e => {
        const b = e.target.closest('button[data-range]');
        if (!b || state.busy || b.dataset.range === state.range) return;
        state.range = b.dataset.range;
        load(false);
    });
    els.refresh.addEventListener('click', () => { if (!state.busy) load(true); });

    document.addEventListener('click', async e => {
        if (e.target.closest('#ap-retry')) { load(true); return; }
        const copy = e.target.closest('[data-copy]');
        if (!copy) return;
        const text = copy.dataset.copy;
        try { await navigator.clipboard.writeText(text); }
        catch {
            const ta = document.createElement('textarea');
            ta.value = text; document.body.appendChild(ta); ta.select();
            try { document.execCommand('copy'); } catch { /* буфера нет — текст виден в блоке */ }
            ta.remove();
        }
        const old = copy.textContent;
        copy.textContent = 'Скопировано';
        setTimeout(() => { copy.textContent = old; }, 1500);
    });

    paintControls();
    load(false);
})();
