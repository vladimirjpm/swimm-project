// /Admin/Jobs — блок «Уровень обращений к loglig.com:2053» (docs/plans/loglig-request-levels-plan.md §6) и
// таблица «Старты окна start-list» (§6.4).
// GET /api/admin/jobs/loglig-level?days=N — переключатель на три уровня, параметры «уровень 1 / 2 / 3» (потолок дня,
// общие слоты заборов, на что идёт остаток дня) и одна на все уровни таблица обязательных запросов на соревнование
// (docs/plans/loglig-week-budget-plan.md §8; считает сервер теми же правилами, что ведут обход). Сохранение — тот же
// PUT /api/admin/settings/{key}, что в карточках служб и на /Admin/Settings.
(function () {
    const M = window.JobsMon;
    const esc = M.esc;
    const root = document.getElementById('jobs-loglig-level-body');
    if (!root) return;

    let days = 3;
    let costOpen = false;
    let tableOpen = false;
    let defaultTable = '';
    const status = {};

    const fmt = r => r.min === r.max ? String(r.min) : `${r.min}–${r.max}`;

    function cell(c, active) {
        if (c.setting) {
            const s = c.setting;
            const value = s.value == null ? (s.defaultValue ?? '') : s.value;
            const changed = s.defaultValue != null && s.value != null && String(s.value) !== String(s.defaultValue);
            return `<div class="flex flex-wrap items-center gap-1.5">
                <input class="admin-input w-24 px-2 py-1 font-mono text-xs" data-level-setting="${esc(s.key)}" value="${esc(value)}" aria-label="${esc(s.key)}">
                <button type="button" data-level-save="${esc(s.key)}" class="admin-btn admin-btn-ghost px-2.5 py-1">Сохранить</button>
                <code class="font-mono text-[11px] ${changed ? 'text-admin-warning' : 'text-admin-text-muted'}" title="${esc(s.description || '')}">${esc(s.key)}${changed ? ` · умолчание ${esc(s.defaultValue)}` : ''}</code>
                <span role="status" aria-live="polite" data-level-status="${esc(s.key)}" class="text-[11px] text-admin-text-muted">${esc(status[s.key] || '')}</span>
            </div>`;
        }
        return `<span class="text-xs ${active ? 'text-admin-text' : 'text-admin-text-muted'}">${esc(c.text || '—')}</span>`;
    }

    function costTable(t) {
        return `<div class="min-w-0">
            <div class="overflow-x-auto"><table class="admin-table">
                <thead><tr><th>До старта</th><th>Когда</th><th>Проверок</th><th>Запросов (1 день)</th><th>Запросов (${t.days} дн.)</th></tr></thead>
                <tbody>${t.rows.map(r => `<tr>
                    <td class="whitespace-nowrap text-xs">${esc(r.label)}</td>
                    <td class="text-xs text-admin-text-muted">${esc(r.when)}</td>
                    <td class="font-mono text-xs">${fmt(r.checks)}</td>
                    <td class="font-mono text-xs">${fmt(r.oneDay)}</td>
                    <td class="font-mono text-xs">${fmt(r.multiDay)}</td>
                </tr>`).join('')}
                <tr><td class="text-xs font-semibold text-white">итого</td><td></td><td></td>
                    <td class="font-mono text-xs font-semibold text-white">${fmt(t.totalOneDay)}</td>
                    <td class="font-mono text-xs font-semibold text-white">${fmt(t.totalMultiDay)}</td></tr>
                </tbody></table></div>
            ${t.notes.map(n => `<p class="m-0 mt-1 text-[11px] text-admin-text-muted">${esc(n)}</p>`).join('')}
        </div>`;
    }

    // Таблица «вид запроса × уровень» (loglig-week-budget-plan §15): число запросов вида в день на каждом уровне
    // (0 — выключено) и приоритет. Сохраняется целиком одной настройкой Loglig2053Table.
    function kindTable(t, lvl) {
        const num = (row, field, value, def, max, label) => `<input type="number" min="${field === 'priority' ? 1 : 0}" max="${max}" value="${value}"
            data-table-row="${esc(row)}" data-table-field="${field}" aria-label="${esc(label)}"
            class="admin-input w-16 px-2 py-1 font-mono text-xs ${value !== def ? 'text-admin-warning' : ''}" title="умолчание ${def}">`;
        const th = n => `<th class="${lvl === n ? 'text-white' : ''}">Уровень ${n}${lvl === n ? ' ●' : ''}</th>`;
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>Вид запроса</th><th>Приоритет</th>${th(1)}${th(2)}${th(3)}</tr></thead>
            <tbody>${t.rows.map(r => `<tr>
                <td class="text-xs">${esc(r.label)} <code class="font-mono text-[11px] text-admin-text-muted">${esc(r.key)}</code>
                    ${r.pull ? '<span class="text-[11px] text-admin-text-muted">· забор</span>' : ''}
                    ${r.stage ? `<span class="text-[11px] text-admin-warning">· кода ещё нет — ${esc(r.stage)}</span>` : ''}</td>
                <td>${num(r.key, 'priority', r.priority, r.defaultPriority, t.maxPriority, r.label + ' — приоритет')}</td>
                ${r.quotas.map((q, i) => `<td>${num(r.key, 'q' + i, q, r.defaults[i], t.maxQuota, r.label + ' — уровень ' + (i + 1))}</td>`).join('')}
            </tr>`).join('')}
            <tr><td class="text-xs font-semibold text-white">Потолок дня</td><td></td>
                ${t.caps.map(c => `<td class="font-mono text-xs font-semibold text-white">${c}</td>`).join('')}</tr>
            </tbody></table></div>
            <div class="mt-2 flex flex-wrap items-center gap-2">
                <button type="button" data-table-save class="admin-btn admin-btn-primary px-2.5 py-1">Сохранить таблицу</button>
                <button type="button" data-table-reset class="admin-btn admin-btn-ghost px-2.5 py-1">Вернуть умолчания</button>
                <code class="font-mono text-[11px] text-admin-text-muted">${esc(t.key)}${t.isDefault ? ' · умолчание' : ''}</code>
                <span role="status" aria-live="polite" data-level-status="${esc(t.key)}" class="text-[11px] text-admin-text-muted">${esc(status[t.key] || '')}</span>
            </div>
            <p class="m-0 mt-1 text-[11px] text-admin-text-muted">Число — сколько запросов этого вида фон может сделать к :2053 за сутки; 0 — вид выключен. Потолок дня — итог поверх таблицы: сумма ячеек может быть больше него. Под заборы держится резерв дня по календарю, остальные виды идут в остаток в порядке приоритета. Ручную работу числа не держат (её держит потолок), кроме карточек на импорте.</p>`;
    }

    // Собрать текст настройки из полей таблицы: «вид=приоритет:ур1/ур2/ур3;…».
    function tableText() {
        const rows = {};
        root.querySelectorAll('[data-table-row]').forEach(el => {
            (rows[el.dataset.tableRow] ||= {})[el.dataset.tableField] = parseInt(el.value, 10);
        });
        const parts = [];
        for (const [key, r] of Object.entries(rows)) {
            if ([r.priority, r.q0, r.q1, r.q2].some(n => !Number.isInteger(n) || n < 0)) return null;
            parts.push(`${key}=${r.priority}:${r.q0}/${r.q1}/${r.q2}`);
        }
        return parts.join(';');
    }

    function render(d) {
        const sw = d.switch;
        const buttons = sw.options.map(o => `<button type="button" data-level-value="${esc(o.value)}" aria-pressed="${o.value === sw.value}"
            class="admin-btn ${o.value === sw.value ? 'admin-btn-primary' : 'admin-btn-ghost'} px-2.5 py-1 font-mono">${esc(o.label)}</button>`).join('');
        const hints = sw.options.map(o => `<li class="${o.value === sw.value ? 'text-admin-text' : 'text-admin-text-muted'}"><b class="font-mono">${esc(o.label)}</b> — ${esc(o.hint)}</li>`).join('');
        const lvl = d.level;
        const th = n => `<th class="${lvl === n ? 'text-white' : ''}">Уровень ${n}${lvl === n ? ' ●' : ''}</th>`;
        // Общий для всех уровней параметр (level2/level3 = null) — одна ячейка на три колонки.
        const cells = r => r.shared
            ? `<td colspan="3">${cell(r.level1, true)}</td>`
            : [r.level1, r.level2, r.level3].map((c, i) => `<td>${cell(c, lvl === i + 1)}</td>`).join('');
        const params = `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>Служба</th><th>Параметр</th>${th(1)}${th(2)}${th(3)}</tr></thead>
            <tbody>${d.parameters.map(r => `<tr>
                <td class="whitespace-nowrap text-xs">${esc(r.service)}</td>
                <td class="text-xs">${esc(r.param)}</td>
                ${cells(r)}
            </tr>`).join('')}</tbody></table></div>`;
        const cost = `<details id="jobs-loglig-level-cost" class="mt-2" ${costOpen ? 'open' : ''}>
            <summary class="cursor-pointer text-xs font-semibold text-white">Сколько обязательных запросов к :2053 уходит на одно соревнование
                <span class="font-mono font-normal text-admin-text-muted">· ${fmt(d.cost.totalOneDay)} (однодневное) · одинаково на всех уровнях</span></summary>
            <div class="mt-2 flex flex-wrap items-center gap-2 text-xs text-admin-text-muted">
                <label for="jobs-loglig-level-days">Дней соревнования для второй колонки</label>
                <input id="jobs-loglig-level-days" type="number" min="1" max="31" value="${days}" class="admin-input w-24 px-2 py-1 font-mono text-xs">
                <span>Считается из текущих настроек теми же правилами, что ведут обход: поправили параметр — таблица изменилась.</span>
            </div>
            <div class="mt-2 flex flex-col gap-4">${costTable(d.cost)}</div>
        </details>`;

        root.innerHTML = `<div class="flex flex-wrap items-center gap-2">
                <span class="flex items-center gap-1.5 font-semibold text-white">Уровень обращений к <span class="font-mono">loglig.com:2053</span> <span data-note="setting.loglig-level"></span></span>
                <div class="flex flex-wrap items-center gap-2" role="group" aria-label="Уровень обращений">${buttons}</div>
                <code class="font-mono text-[11px] text-admin-text-muted">${esc(sw.key)}${sw.isDefault ? ' · умолчание' : ''}</code>
                <span role="status" aria-live="polite" data-level-status="${esc(sw.key)}" class="text-[11px] text-admin-text-muted">${esc(status[sw.key] || '')}</span>
            </div>
            <ul class="m-0 mt-1.5 flex list-none flex-col gap-1 p-0 text-xs leading-snug">${hints}</ul>
            <p class="m-0 mt-1 text-[11px] text-admin-text-muted">Один уровень на все фоновые службы. Заборы на всех уровнях одинаковые — уровни отличает потолок дня и то, на что идёт его остаток. Кнопки и CLI уровень не слушают (их держит Loglig2053ManualEnabled), но потолок дня считают. Действует со следующего тика, деплой не нужен.</p>
            <details class="mt-2">
                <summary class="cursor-pointer text-xs font-semibold text-white">Параметры уровней — правятся здесь</summary>
                <div class="mt-2">${params}</div>
            </details>
            <details id="jobs-loglig-level-table" class="mt-2" ${tableOpen ? 'open' : ''}>
                <summary class="cursor-pointer text-xs font-semibold text-white">Виды запросов по уровням — сколько в день и в каком порядке</summary>
                <div class="mt-2">${kindTable(d.table, lvl)}</div>
            </details>
            ${cost}`;
        defaultTable = d.table.rows.map(r => `${r.key}=${r.defaultPriority}:${r.defaults.join('/')}`).join(';');
        if (window.AdminNotes) window.AdminNotes.scan(root);
    }

    async function load() {
        try {
            const res = await fetch(`/api/admin/jobs/loglig-level?days=${days}`, { credentials: 'same-origin' });
            if (!res.ok) throw new Error(`HTTP ${res.status}`);
            render(await res.json());
        } catch (err) {
            root.innerHTML = `<span class="text-admin-warning">Уровень не загрузился: ${esc(err.message)}</span>`;
        }
    }

    async function save(key, value) {
        status[key] = 'Сохраняю…';
        const st = root.querySelector(`[data-level-status="${CSS.escape(key)}"]`);
        if (st) st.textContent = status[key];
        try {
            const res = await fetch('/api/admin/settings/' + encodeURIComponent(key), {
                method: 'PUT', credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': _csrfToken },
                body: JSON.stringify({ value: String(value) }),
            });
            if (!res.ok) throw new Error(res.status === 400 ? 'значение вне границ или не того типа' : `HTTP ${res.status}`);
            status[key] = `✓ ${key} = ${value} (${M.hms(Date.now())})`;
            // Карточки служб (бейджи уровня, «Следующий») — со свежим уровнем, не ждём опроса.
            const refresh = document.getElementById('jobs-refresh');
            if (refresh) refresh.click();
        } catch (err) {
            status[key] = `Ошибка: ${err.message}`;
        }
        await load();
    }

    root.addEventListener('click', e => {
        const lv = e.target.closest('[data-level-value]');
        if (lv) {
            if (lv.getAttribute('aria-pressed') !== 'true') save('LogligLevel', lv.dataset.levelValue);
            return;
        }
        if (e.target.closest('[data-table-save]')) {
            const text = tableText();
            if (text == null) { status['Loglig2053Table'] = 'Ошибка: в ячейках должны быть целые числа'; load(); }
            else save('Loglig2053Table', text);
            return;
        }
        if (e.target.closest('[data-table-reset]')) { save('Loglig2053Table', defaultTable); return; }
        const sv = e.target.closest('[data-level-save]');
        if (sv) {
            const input = root.querySelector(`[data-level-setting="${CSS.escape(sv.dataset.levelSave)}"]`);
            if (input) save(sv.dataset.levelSave, input.value.trim());
        }
    });
    root.addEventListener('toggle', e => {
        if (e.target.id === 'jobs-loglig-level-cost') costOpen = e.target.open;
        if (e.target.id === 'jobs-loglig-level-table') tableOpen = e.target.open;
    }, true);
    root.addEventListener('change', e => {
        if (e.target.id !== 'jobs-loglig-level-days') return;
        const n = parseInt(e.target.value, 10);
        if (n >= 1 && n <= 31) { days = n; load(); }
    });

    load();

    // ── Старты окна start-list (§6.4): грузится при раскрытии ─────────────────────────────
    const planBox = document.getElementById('jobs-start-list-plan');
    const planBody = document.getElementById('jobs-start-list-plan-body');
    if (!planBox || !planBody) return;

    const VERDICT = {
        due: 'пора — в ближайший тик',
        tooEarly: '',
        started: 'начался — не трогаем',
        waitingLogligId: 'ждёт loglig-id (суточная догрузка)',
        outOfLevelWindow: 'за окном слотов (StartListL1WindowDays)',
    };
    const local = iso => new Date(iso).toLocaleString('ru-RU', { timeZone: 'Asia/Jerusalem', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
    const inText = (iso, nowMs) => {
        const min = Math.round((M.ms(iso) - nowMs) / 60000);
        if (min <= 0) return '';
        return min < 60 ? `через ${min} мин` : min < 48 * 60 ? `через ${Math.floor(min / 60)} ч ${min % 60} мин` : `через ${Math.round(min / 1440)} дн.`;
    };
    // Дата старта — календарная (полночь без зоны): берём из строки, без пересчёта часовых поясов.
    const dayOnly = iso => `${String(iso).slice(8, 10)}.${String(iso).slice(5, 7)}`;

    function planTable(p) {
        if (!p.rows.length) return `<p class="m-0 text-xs text-admin-text-muted">В окне ${p.daysAhead} дн. стартов нет.</p>`;
        const nowMs = M.ms(p.now);
        return `<p class="m-0 mb-1.5 text-xs text-admin-text-muted">Уровень ${p.level} · окно ${p.window} дн. (StartListDaysAhead ${p.daysAhead}) · ${p.anyDue ? 'есть кому пора — тик пойдёт' : 'сейчас никому не пора — тик не заводится'} · время по Израилю</p>
        <div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>compID</th><th>Название</th><th>Старт (дней)</th><th>Посев</th><th>Последний забор</th><th>Следующая проверка</th><th>Запросов за проверку</th></tr></thead>
            <tbody>${p.rows.map(r => `<tr>
                <td class="font-mono text-xs"><a class="text-admin-accent" href="https://isr.org.il/comp.asp?compID=${r.orgCompId}" target="_blank" rel="noopener">${r.orgCompId} ↗</a></td>
                <td class="text-xs"><bdi>${esc(r.name)}</bdi></td>
                <td class="whitespace-nowrap text-xs">${dayOnly(r.dateStart)}${r.dateEnd && String(r.dateEnd).slice(0, 10) !== String(r.dateStart).slice(0, 10) ? '–' + dayOnly(r.dateEnd) : ''} (${r.daysToStart})</td>
                <td class="text-xs">${r.seeded ? 'есть' : '<span class="text-admin-text-muted">нет</span>'}${r.hasLogligId ? '' : ' <span class="text-admin-warning">· нет loglig-id</span>'}</td>
                <td class="whitespace-nowrap text-xs">${r.lastPullAt ? `${local(r.lastPullAt)} <span class="text-admin-text-muted">${esc(r.lastPullStatus || '')}${r.lastEntries != null ? ' · ' + r.lastEntries : ''}</span>` : '<span class="text-admin-text-muted">не тянули</span>'}</td>
                <td class="text-xs">${r.nextDueAt ? `${local(r.nextDueAt)} <span class="text-admin-text-muted">${inText(r.nextDueAt, nowMs)}</span>` : ''}
                    <span class="text-admin-text-muted">${esc(VERDICT[r.verdict] || '')}${r.verdict === 'outOfLevelWindow' && r.nextDueAt ? ' — с этого времени' : ''}</span>
                    ${r.sheetEmptyOnStartDay ? '<div class="text-admin-warning">SL пуст в день старта — проверьте дату у loglig (кнопка «Обновить» на странице соревнования)</div>' : ''}</td>
                <td class="font-mono text-xs">${r.requestsPerCheck}</td>
            </tr>`).join('')}</tbody></table></div>`;
    }

    async function loadPlan() {
        planBody.innerHTML = `<span class="admin-wait text-xs">Загрузка…</span>`;
        try {
            const res = await fetch('/api/admin/jobs/start-list/plan', { credentials: 'same-origin' });
            if (!res.ok) throw new Error(`HTTP ${res.status}`);
            planBody.innerHTML = planTable(await res.json());
        } catch (err) {
            planBody.innerHTML = `<span class="text-xs text-admin-warning">Не загрузилось: ${esc(err.message)}</span>`;
        }
    }
    planBox.addEventListener('toggle', () => { if (planBox.open) loadPlan(); });
})();
