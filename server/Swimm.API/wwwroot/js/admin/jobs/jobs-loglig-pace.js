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
