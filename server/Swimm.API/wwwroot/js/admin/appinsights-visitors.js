// /Admin/AppInsights — блок «Посетители за 7 дней» (решение Влада 07.12.2026).
// GET /api/admin/appinsights/visitors (Log Analytics, только прод-сайт). Грузится при первом раскрытии
// блока, не при открытии страницы: запрос идёт 1–3 с и нужен не каждый раз. Что значит каждая цифра —
// docs/admin-pages/appinsights.md, «Посетители».
(function () {
    const URL_STATS = '/api/admin/appinsights/visitors';
    const box = document.getElementById('ai-visitors');
    const body = document.getElementById('ai-visitors-body');
    if (!box || !body) return;

    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const p2 = n => String(n).padStart(2, '0');
    // День приходит полночью по Израилю (KQL datetime_utc_to_local) — показываем дату как есть.
    const day = iso => { const d = new Date(iso); return `${p2(d.getUTCDate())}.${p2(d.getUTCMonth() + 1)}`; };
    const stamp = iso => { const d = new Date(iso); return `${p2(d.getDate())}.${p2(d.getMonth() + 1)} ${p2(d.getHours())}:${p2(d.getMinutes())}`; };

    function days(rows) {
        if (!rows.length) return `<p class="m-0 text-xs text-admin-text-muted">Запросов за 7 дней нет.</p>`;
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>День</th><th>Живых: Израиль</th><th title="И посетители без места. В основном роботы под видом браузера">Живых: заграница</th><th>Вошли</th><th title="Браузер не назвался роботом; скрипт сайта мог и не выполниться — живые только в колонке «Живых людей»">Страниц открыто (не роботы по UA)</th><th>Страниц открыто роботами</th><th>Запросов роботов</th><th>Проб сканеров</th></tr></thead>
            <tbody>${rows.map(d => `<tr>
                <td class="whitespace-nowrap font-mono text-xs">${day(d.day)}</td>
                <td class="font-mono text-xs font-semibold text-white">${d.humansIsrael}</td>
                <td class="font-mono text-xs text-admin-text-muted">${d.humans - d.humansIsrael}</td>
                <td class="font-mono text-xs">${d.signedIn}</td>
                <td class="font-mono text-xs">${d.pageLoads}</td>
                <td class="font-mono text-xs text-admin-text-muted">${d.botPageLoads}</td>
                <td class="font-mono text-xs text-admin-text-muted">${d.botRequests}</td>
                <td class="font-mono text-xs text-admin-text-muted">${d.scannerRequests}</td>
            </tr>`).join('')}</tbody></table></div>`;
    }

    // Ключ без названия — соревнования нет в базе этой админки (локальная отстаёт от прода).
    const KINDS = { e: 'событие', c: 'соревнование', s: 'стартовый лист' };
    const unnamed = key => `${KINDS[key[0]] || 'соревнование'} №${key.slice(1)}`;

    function competitions(rows) {
        if (!rows.length) return `<p class="m-0 text-xs text-admin-text-muted">По соревнованиям данных пока нет — метка пишется с выката 24.12.2026.</p>`;
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>День</th><th>Соревнование</th><th>Израиль</th><th>Заграница</th></tr></thead>
            <tbody>${rows.map(c => `<tr>
                <td class="whitespace-nowrap font-mono text-xs">${day(c.day)}</td>
                <td class="text-xs"><bdi>${esc(c.name || unnamed(c.key))}</bdi></td>
                <td class="font-mono text-xs font-semibold text-white">${c.israel}</td>
                <td class="font-mono text-xs text-admin-text-muted">${c.humans - c.israel}</td>
            </tr>`).join('')}</tbody></table></div>`;
    }

    function places(rows) {
        if (!rows.length) return `<p class="m-0 text-xs text-admin-text-muted">Живых посетителей с местом пока нет — метки пишутся с выката 07.12.2026.</p>`;
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>Страна</th><th>Город</th><th>Посетителе-дней</th></tr></thead>
            <tbody>${rows.map(p => `<tr>
                <td class="whitespace-nowrap text-xs">${esc(p.country || '—')}</td>
                <td class="whitespace-nowrap text-xs">${esc(p.city || '—')}</td>
                <td class="font-mono text-xs">${p.humans}</td>
            </tr>`).join('')}</tbody></table></div>`;
    }

    function render(s) {
        if (s.connection.state !== 'ok') {
            body.innerHTML = `<p class="m-0 text-xs text-admin-warning">${esc(s.connection.title)}: ${esc(s.connection.text)}</p>`;
            return;
        }
        body.innerHTML = `
            <p class="m-0 mb-2 text-xs text-admin-text-muted">«Живой» — страница сайта выполнила скрипт и не представилась роботом; один человек — один адрес с одним браузером за день. Свои не считаются с 24.12.2026: администратор и компьютеры с его адреса; в днях до этого они внутри. Дни до 07.12.2026 — нули: метки пишутся с этого выката.</p>
            ${days(s.days)}
            <p class="m-0 mb-2 mt-3 text-xs text-admin-text-muted">Сколько разных людей за день смотрело соревнование: результаты или стартовый лист. Кто смотрел два соревнования — есть в обеих строках.</p>
            ${competitions(s.competitions)}
            <p class="m-0 mb-2 mt-3 text-xs text-admin-text-muted">Откуда живые посетители: место Azure определяет по адресу, сам адрес не хранит. Человек, заходивший три дня, считается трижды.</p>
            ${places(s.places)}
            <p class="m-0 mt-2 text-xs text-admin-text-muted">Телеметрия доходит с задержкой в несколько минут; данные на ${stamp(s.generatedAt)}.
                <button type="button" id="ai-visitors-refresh" class="admin-btn admin-btn-ghost px-2.5 py-1">Обновить</button></p>`;
        document.getElementById('ai-visitors-refresh').addEventListener('click', () => load(true));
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
