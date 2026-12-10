// /Admin/Jobs — раскрывашка «Ночная очередь :2053» (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §8).
// GET /api/admin/jobs/loglig-night-queue: счёт очереди, остаток дня по видам ночи, элементы. Грузится при раскрытии.
// Единственная правка — «вернуть в очередь» у сдавшегося элемента (POST с antiforgery, _csrfToken — из _Layout).
(function () {
    const M = window.JobsMon;
    const esc = M.esc;
    const bidi = M.bidi;
    const URL_QUEUE = '/api/admin/jobs/loglig-night-queue';
    const box = document.getElementById('jobs-loglig-night');
    const body = document.getElementById('jobs-loglig-night-body');
    const sumEl = document.getElementById('jobs-loglig-night-sum');
    if (!box || !body) return;

    const KIND = { 'heat-pages': 'страницы', 'gender-card': 'пол', 'scale': 'шкала', 'splits': 'промежуточные' };
    const STATE = {
        pending: ['ждёт', 'text-admin-text-muted'],
        partial: ['частично', 'text-admin-accent'],
        done: ['сделано', 'text-admin-success'],
        'gave-up': ['сдался', 'text-admin-warning'],
    };
    const p = n => String(n).padStart(2, '0');
    const local = iso => {
        if (!iso) return '—';
        const d = new Date(iso);
        return `${p(d.getDate())}.${p(d.getMonth() + 1)} ${p(d.getHours())}:${p(d.getMinutes())}`;
    };

    function rooms(q) {
        const head = q.runs
            ? 'Остаток дня по видам ночи (сейчас):'
            : `Уровень ${esc(q.level)} — ночь не идёт, очередь копится. Остаток по видам (для уровня 2+):`;
        const cells = q.rooms.map(r => {
            const why = r.offBy ? ` <span class="text-admin-warning">выкл (${esc(r.offBy)})</span>`
                : r.room < r.min ? ` <span class="text-admin-text-muted">(нужно от ${esc(r.min)})</span>` : '';
            return `<span class="whitespace-nowrap">${esc(r.label)} <span class="font-mono font-semibold">${esc(r.room)}</span>${why}</span>`;
        }).join(' · ');
        return `<p class="m-0 mb-2 text-xs text-admin-text-muted">${head} ${cells}</p>`;
    }

    function competition(i) {
        const name = i.competitionName ? bidi(i.competitionName) : `compID ${esc(i.orgCompId)}`;
        const label = i.dayId ? `${name} <span class="text-admin-text-muted">(день #${esc(i.dayId)})</span>` : name;
        return i.competitionId ? `<a href="/Admin/Competitions/Edit?id=${esc(i.competitionId)}" class="text-admin-accent">${label}</a>` : label;
    }

    function pages(i) {
        if (i.kind !== 'heat-pages' && i.kind !== 'splits') return '<span class="text-admin-text-muted">—</span>';
        return i.pagesLeft == null ? '<span class="text-admin-text-muted">плана нет</span>' : `${esc(i.pagesLeft)} / ${esc(i.pagesTotal)}`;
    }

    function table(items) {
        if (!items.length) return '<p class="m-0 text-xs text-admin-text-muted">Очередь пуста.</p>';
        return `<div class="overflow-x-auto"><table class="admin-table">
            <thead><tr><th>Вид</th><th>Соревнование</th><th>Состояние</th><th>Страниц (дисциплин) осталось / всего</th><th>Запросов</th><th>Ночей</th><th>Последняя ночь</th><th></th></tr></thead>
            <tbody>${items.map(i => {
                const [state, tone] = STATE[i.state] || [i.state, ''];
                const idle = i.idleNights > 0 && i.state !== 'done' ? ` <span class="text-admin-text-muted">(пустых ${esc(i.idleNights)})</span>` : '';
                const back = i.state === 'gave-up'
                    ? `<button type="button" data-return="${esc(i.id)}" class="admin-btn admin-btn-ghost px-2.5 py-1">Вернуть в очередь</button>` : '';
                return `<tr>
                    <td class="whitespace-nowrap text-xs">${esc(KIND[i.kind] || i.kind)}</td>
                    <td class="text-xs">${competition(i)}</td>
                    <td class="whitespace-nowrap text-xs font-semibold ${tone}">${esc(state)}${idle}</td>
                    <td class="whitespace-nowrap font-mono text-xs">${pages(i)}</td>
                    <td class="font-mono text-xs">${esc(i.requests)}</td>
                    <td class="font-mono text-xs">${esc(i.nights)}</td>
                    <td class="text-xs"><span class="whitespace-nowrap font-mono">${local(i.lastRunAt)}</span>${i.lastNote ? ` — ${bidi(i.lastNote)}` : ''}</td>
                    <td>${back}</td>
                </tr>`;
            }).join('')}</tbody></table></div>`;
    }

    function render(q) {
        const c = q.counts;
        if (sumEl) sumEl.textContent = `— в очереди ${c.live} · частично ${c.partial} · сдались ${c.gaveUp}`;
        body.innerHTML = rooms(q) + table(q.items) +
            `<p class="m-0 mt-2 text-xs text-admin-text-muted">Три пустые ночи подряд — элемент сдаётся; сделанные и сдавшиеся старше 30 дней удаляются сами.
                <button type="button" id="jobs-loglig-night-refresh" class="admin-btn admin-btn-ghost px-2.5 py-1">Обновить</button></p>`;
        document.getElementById('jobs-loglig-night-refresh').addEventListener('click', load);
    }

    let loaded = false;
    async function load() {
        body.innerHTML = '<p class="m-0 text-xs text-admin-text-muted"><span class="admin-wait">Загрузка…</span></p>';
        try {
            const res = await fetch(URL_QUEUE, { credentials: 'same-origin' });
            if (!res.ok) throw new Error('HTTP ' + res.status);
            render(await res.json());
            loaded = true;
        } catch (e) {
            body.innerHTML = `<p class="m-0 text-xs text-admin-warning">Очередь не загрузилась: ${esc(e.message)}</p>`;
        }
    }

    body.addEventListener('click', async e => {
        const btn = e.target.closest('[data-return]');
        if (!btn) return;
        btn.disabled = true;
        try {
            const res = await fetch(`${URL_QUEUE}/${encodeURIComponent(btn.dataset.return)}/return`,
                { method: 'POST', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': _csrfToken } });
            if (!res.ok) throw new Error('HTTP ' + res.status);
            await load();
        } catch (err) {
            btn.disabled = false;
            btn.textContent = 'Не вышло: ' + err.message;
        }
    });

    box.addEventListener('toggle', () => { if (box.open && !loaded) load(); });
})();
