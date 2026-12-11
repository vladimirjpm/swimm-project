// /Admin/Jobs — «Статистика за 7 дней» под полосой «Темп запросов к loglig».
// GET /api/admin/appinsights/loglig-pace (Log Analytics, оба процесса). Грузится при первом
// раскрытии блока, не при открытии страницы: запрос идёт 1–3 с и нужен не каждый раз.
(function () {
    const M = window.JobsMon;
    const esc = M.esc;
    const URL_STATS = '/api/admin/appinsights/loglig-pace';
    const box = document.getElementById('jobs-loglig-stats');
    const body = document.getElementById('jobs-loglig-stats-body');
    if (!box || !body) return;

    const ROLE = { prod: 'прод', prodadmin: 'ProdAdmin' };
    const role = r => esc(ROLE[r] || r);
    const utc = iso => {
        const d = new Date(iso);
        const p = n => String(n).padStart(2, '0');
        return `${p(d.getUTCDate())}.${p(d.getUTCMonth() + 1)} ${p(d.getUTCHours())}:${p(d.getUTCMinutes())}`;
    };
    const day = iso => { const d = new Date(iso); return `${String(d.getUTCDate()).padStart(2, '0')}.${String(d.getUTCMonth() + 1).padStart(2, '0')}`; };
    const lasted = (from, to) => {
        const min = Math.round((new Date(to) - new Date(from)) / 60000);
        return min < 60 ? `${min} мин` : `${Math.floor(min / 60)} ч ${min % 60} мин`;
    };

    function blocks(rows) {
        if (!rows.length) return `<p class="m-0 text-xs text-admin-text-muted">Отказов 429 за 7 дней нет.</p>`;
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>Отказ 429 (UTC)</th><th>Кто</th><th>Запросов до отказа: 5 мин</th><th>10 мин</th><th>30 мин</th><th>60 мин</th><th>Получили 429</th><th>Retry-After</th><th>Снова прошёл (UTC)</th><th>Блок держался не дольше</th></tr></thead>
            <tbody>${rows.map(b => `<tr>
                <td class="whitespace-nowrap font-mono text-xs">${utc(b.blockAt)}</td>
                <td class="whitespace-nowrap text-xs">${role(b.role)}</td>
                <td class="font-mono text-xs font-semibold text-admin-warning">${b.before5}</td>
                <td class="font-mono text-xs">${b.before10}</td>
                <td class="font-mono text-xs">${b.before30}</td>
                <td class="font-mono text-xs">${b.before60}</td>
                <td class="font-mono text-xs">${b.refused}</td>
                <td class="whitespace-nowrap font-mono text-xs">${b.retryAfter ? esc(b.retryAfter) : '<span class="text-admin-text-muted">—</span>'}</td>
                <td class="whitespace-nowrap font-mono text-xs">${b.nextOkAt ? utc(b.nextOkAt) : '—'}</td>
                <td class="whitespace-nowrap text-xs">${b.nextOkAt ? lasted(b.blockAt, b.nextOkAt) : 'ещё не ходил'}</td>
            </tr>`).join('')}</tbody></table></div>`;
    }

    function days(rows) {
        if (!rows.length) return `<p class="m-0 text-xs text-admin-text-muted">Запросов за 7 дней нет.</p>`;
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>День (UTC)</th><th>Кто</th><th>Запросов</th><th>Пик за минуту</th><th>Пик за 10 мин</th><th>Отказов 429</th><th>Другие отказы</th></tr></thead>
            <tbody>${rows.map(d => `<tr>
                <td class="whitespace-nowrap font-mono text-xs">${day(d.day)}</td>
                <td class="whitespace-nowrap text-xs">${role(d.role)}</td>
                <td class="font-mono text-xs">${d.requests}</td>
                <td class="font-mono text-xs">${d.peakPerMinute}</td>
                <td class="font-mono text-xs">${d.peakPer10Min}</td>
                <td class="font-mono text-xs ${d.refused429 ? 'font-semibold text-admin-warning' : 'text-admin-text-muted'}">${d.refused429}</td>
                <td class="font-mono text-xs ${d.otherFailed ? 'text-admin-warning' : 'text-admin-text-muted'}">${d.otherFailed}${d.otherCodes ? ` <span class="text-admin-text-muted">(${esc(d.otherCodes)})</span>` : ''}</td>
            </tr>`).join('')}</tbody></table></div>`;
    }

    function render(s) {
        if (s.connection.state !== 'ok') {
            body.innerHTML = `<p class="m-0 text-xs text-admin-warning">${esc(s.connection.title)}: ${esc(s.connection.text)}</p>`;
            return;
        }
        body.innerHTML = `
            <p class="m-0 mb-2 text-xs text-admin-text-muted">Порог loglig не объявлен — ищем его по своим отказам. Первая цифра («5 мин») — сколько запросов прошло перед самым отказом.</p>
            ${blocks(s.blocks)}
            <p class="m-0 mb-2 mt-3 text-xs text-admin-text-muted">По дням: сколько ходили и с каким пиком. День без отказа при высоком пике — нижняя граница порога.</p>
            ${days(s.days)}
            <p class="m-0 mt-2 text-xs text-admin-text-muted">Телеметрия доходит с задержкой в несколько минут; данные на ${utc(s.generatedAt)} UTC.
                <button type="button" id="jobs-loglig-stats-refresh" class="admin-btn admin-btn-ghost px-2.5 py-1">Обновить</button></p>`;
        document.getElementById('jobs-loglig-stats-refresh').addEventListener('click', () => load(true));
    }

    let loaded = false;
    async function load(refresh) {
        body.innerHTML = `<p class="m-0 text-xs text-admin-text-muted"><span class="admin-wait">Загрузка…</span></p>`;
        try {
            const res = await fetch(URL_STATS + (refresh ? '?refresh=true' : ''), { credentials: 'same-origin' });
            if (!res.ok) throw new Error('HTTP ' + res.status);
            render(await res.json());
            loaded = true;
        } catch (e) {
            body.innerHTML = `<p class="m-0 text-xs text-admin-warning">Статистика не загрузилась: ${esc(e.message)}</p>`;
        }
    }

    box.addEventListener('toggle', () => { if (box.open && !loaded) load(false); });
})();

// /Admin/Jobs — «Прогноз обращений к loglig и :2053 на 24 часа» (09.12.2026).
// GET /api/admin/appinsights/loglig-forecast: заходы расписаний по настройкам и «Входящим», запросов за заход —
// замер телеметрии за 7 дней. Два сценария: «данные есть сразу» и «данных ещё нет».
(function () {
    const M = window.JobsMon;
    const esc = M.esc;
    const URL_FORECAST = '/api/admin/appinsights/loglig-forecast';
    const box = document.getElementById('jobs-loglig-forecast');
    const body = document.getElementById('jobs-loglig-forecast-body');
    const sumEl = document.getElementById('jobs-loglig-forecast-sum');
    if (!box || !body) return;

    const p = n => String(n).padStart(2, '0');
    const local = iso => {
        const d = new Date(iso);
        return `${p(d.getDate())}.${p(d.getMonth() + 1)} ${p(d.getHours())}:${p(d.getMinutes())}`;
    };
    // Ответ даёт «loglig всего» и «из них :2053»; Владу нужно раздельно (09.12.2026): loglig.com (PDF) и :2053.
    const pdf = req => req ? req.loglig - req.port2053 : null;
    const p2053 = req => req ? req.port2053 : null;
    const num = v => v == null ? '—' : String(v);
    const pair = (a, b) => a === b ? a : `${a} / ${b}`;
    const range = (a, b) => { const lo = Math.min(a, b), hi = Math.max(a, b); return lo === hi ? String(lo) : `${lo}–${hi}`; };
    const total = (rows, scenario, part) => rows.reduce((t, r) => t + (part(r[scenario]) || 0), 0);

    // Итог в заголовке блока — виден без раскрытия: от меньшего сценария до большего.
    // Тот же итог уходит событием jobs:loglig-forecast — его показывает чип строки «loglig» (jobs-loglig-line.js).
    const publish = detail => document.dispatchEvent(new CustomEvent('jobs:loglig-forecast', { detail }));
    function summary(f) {
        if (f.costs.state !== 'ok') {
            if (sumEl) sumEl.textContent = '— запросы за заход не замерены';
            publish({ state: 'no-costs', jobs2053Enabled: f.jobs2053Enabled });
            return;
        }
        const unknown = f.rows.some(r => r.enabled && (!r.withData || !r.noData));
        const loglig = range(total(f.rows, 'withData', pdf), total(f.rows, 'noData', pdf));
        const port = range(total(f.rows, 'withData', p2053), total(f.rows, 'noData', p2053));
        if (sumEl) sumEl.textContent = `— loglig.com: ${loglig} · :2053: ${port}${unknown ? ' (без незамеренных)' : ''}`;
        publish({ state: 'ok', loglig, port, unknown, jobs2053Enabled: f.jobs2053Enabled, from: f.from, to: f.to });
    }

    function table(rows) {
        const sum = (key, part) => total(rows, key, part);
        const unknown = rows.some(r => r.enabled && (!r.withData || !r.noData));
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>Задача</th><th>Где</th><th>Заходов: есть данные / нет</th>
                <th>loglig.com (PDF): есть данные</th><th>нет данных</th>
                <th>:2053: есть данные</th><th>нет данных</th><th>Пояснение</th></tr></thead>
            <tbody>${rows.map(r => `<tr class="${r.enabled ? '' : 'text-admin-text-muted'}">
                <td class="whitespace-nowrap font-mono text-xs">${esc(r.job)}</td>
                <td class="whitespace-nowrap text-xs">${esc(r.where || '—')}</td>
                <td class="font-mono text-xs">${r.enabled ? pair(r.runsWithData, r.runsNoData) : 'выкл'}</td>
                <td class="font-mono text-xs">${num(pdf(r.withData))}</td>
                <td class="font-mono text-xs">${num(pdf(r.noData))}</td>
                <td class="font-mono text-xs ${p2053(r.withData) ? 'font-semibold text-admin-warning' : ''}">${num(p2053(r.withData))}</td>
                <td class="font-mono text-xs ${p2053(r.noData) ? 'font-semibold text-admin-warning' : ''}">${num(p2053(r.noData))}</td>
                <td class="text-xs text-admin-text-muted">${esc(r.note || '')}</td>
            </tr>`).join('')}
            <tr class="font-semibold">
                <td class="text-xs" colspan="3">Всего${unknown ? ' (без незамеренных)' : ''}</td>
                <td class="font-mono text-xs">${sum('withData', pdf)}</td>
                <td class="font-mono text-xs">${sum('noData', pdf)}</td>
                <td class="font-mono text-xs">${sum('withData', p2053)}</td>
                <td class="font-mono text-xs">${sum('noData', p2053)}</td>
                <td></td>
            </tr></tbody></table></div>`;
    }

    function render(f) {
        summary(f);
        const costs = f.costs.state === 'ok'
            ? ''
            : `<p class="m-0 mb-2 text-xs text-admin-warning">Число запросов за заход не прочиталось (${esc(f.costs.title)}: ${esc(f.costs.text)}) — показаны только заходы.</p>`;
        body.innerHTML = `
            <p class="m-0 mb-2 text-xs text-admin-text-muted">Расписания с ${local(f.from)} до ${local(f.to)} (время браузера).
                «Есть данные» — каждую строку забирают один раз и целиком (заходы тяжелее, их меньше);
                «нет данных» — заходят и уходят ни с чем, перепроверяя (заходы лёгкие, их больше).
                Запросов за заход — как в самом тяжёлом / самом лёгком заходе задачи за 7 дней по телеметрии.
                Ручная работа из админки (Затянуть, кнопки) сюда не входит.</p>
            <p class="m-0 mb-2 text-xs ${f.jobs2053Enabled ? 'text-admin-warning' : 'text-admin-text-muted'}">
                :2053 для расписаний — ${f.jobs2053Enabled ? 'ВКЛЮЧЁН' : 'выключен (Loglig2053JobsEnabled = false), к :2053 ноль'}.</p>
            ${costs}
            ${table(f.rows)}
            <p class="m-0 mt-2"><button type="button" id="jobs-loglig-forecast-refresh" class="admin-btn admin-btn-ghost px-2.5 py-1">Обновить</button></p>`;
        document.getElementById('jobs-loglig-forecast-refresh').addEventListener('click', () => load(true));
    }

    async function load(refresh) {
        body.innerHTML = `<p class="m-0 text-xs text-admin-text-muted"><span class="admin-wait">Загрузка…</span></p>`;
        if (sumEl) sumEl.textContent = '— считаю…';
        publish({ state: 'loading' });
        try {
            const res = await fetch(URL_FORECAST + (refresh ? '?refresh=true' : ''), { credentials: 'same-origin' });
            if (!res.ok) throw new Error('HTTP ' + res.status);
            render(await res.json());
        } catch (e) {
            body.innerHTML = `<p class="m-0 text-xs text-admin-warning">Прогноз не загрузился: ${esc(e.message)}</p>`;
            if (sumEl) sumEl.textContent = '— не загрузился';
            publish({ state: 'failed', error: e.message });
        }
    }

    // Итог нужен сразу (решение Влада 09.12.2026): грузим при открытии страницы, а не при раскрытии блока.
    load(false);
})();
