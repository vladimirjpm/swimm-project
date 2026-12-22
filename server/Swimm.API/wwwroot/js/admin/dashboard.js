// Скрипт страницы /Admin (Pages/Admin/Index.cshtml). Вынесен из разметки как есть (09.10.2026):
// классический скрипт, не модуль — функции из onclick в разметке остаются глобальными.
// Tailwind-классы отсюда собирает @source в Styles/admin.css.
(async function () {
    const API = '/api/admin';
    let allUsers = [];
    let allRoles = [];
    let selectedUserId = null;

    // --- Helpers ---
    function fmtDate(iso) {
        if (!iso) return '—';
        return new Date(iso).toLocaleDateString('ru-RU');
    }
    function fmtDateTime(iso) {
        if (!iso) return '—';
        const d = new Date(iso);
        return d.toLocaleDateString('ru-RU') + ' ' + d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
    }
    function roleBadge(r) {
        const cls = r === 'Admin' ? 'bg-[#ff6b6b] text-white' : 'bg-[#4fc3f7] text-[#0f3460]';
        return `<span class="inline-block py-0.5 px-2 rounded text-xs font-semibold ${cls}">${esc(r)}</span>`;
    }

    // --- Дашборд «Здоровье данных» (1c: master-detail) ---
    // Нулевые метрики сворачиваются в чипы «✓ Название · 0».
    const COLLAPSE_ZERO = true;
    // Порог «рекорды устарели», месяцев.
    const RECORDS_STALE_MONTHS = 3;
    const ORDER_KEY = 'admin:dashboard:block-order';

    // Цвет значения метрики по семантике README: зелёный=0 проблем, оранжевый=есть работа,
    // красный=блокирующее, серый=не проверялось/долг, голубой=инфо.
    const TONE_CLS = {
        ok:     'text-admin-success',
        warn:   'text-admin-warning',
        danger: 'text-admin-danger',
        gray:   'text-admin-text-muted',
        info:   'text-admin-accent',
    };
    function toneCls(tone, v) { return TONE_CLS[v === 0 ? 'ok' : tone] || TONE_CLS.gray; }
    // «812 Б», «41 КБ», «1,8 МБ» — как CacheOverview.Human на сервере.
    function fmtBytes(b) {
        b = b || 0;
        if (b < 1024) return `${b} Б`;
        if (b < 1024 * 1024) return `${Math.round(b / 1024)} КБ`;
        return `${(b / (1024 * 1024)).toFixed(1).replace('.', ',')} МБ`;
    }
    // Короткая дата чипа: «07.12»; «сегодня 09:14» / «вчера 09:14» / «завтра 09:14» / «07.12 09:14».
    function shortDate(iso) {
        if (!iso) return '—';
        const d = new Date(iso);
        return `${String(d.getDate()).padStart(2, '0')}.${String(d.getMonth() + 1).padStart(2, '0')}`;
    }
    function shortWhen(iso) {
        if (!iso) return '—';
        const d = new Date(iso), day = x => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
        const diff = Math.round((day(d) - day(new Date())) / 86400000);
        const time = d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
        return `${diff === 0 ? 'сегодня' : diff === -1 ? 'вчера' : diff === 1 ? 'завтра' : shortDate(iso)} ${time}`;
    }
    function fmtDT(iso) {
        if (!iso) return '—';
        const d = new Date(iso);
        return d.toLocaleDateString('ru-RU') + ' ' + d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
    }

    let dashStatus = null;
    let dashCache = null;   // сводка кэша — отдельным живым запросом (buildCacheBlock)
    let dashJobs = null;    // ответ GET /jobs/monitor — отдельным живым запросом (buildJobsBlock)
    let dashLoglig = null;  // карточка запросов к loglig.com:2053 — GET /dashboard/loglig, отдельным запросом (dashboard-loglig.js)
    let dashJobKey = null;  // служба, подсвеченная кликом по квадратику «карты служб»
    let dashAi;             // сводка App Insights: undefined — грузится, null — упала; отдельный запрос (buildAppInsightsBlock)
    let dashAp;             // защита читающего API за 24 ч: undefined — грузится, null — упала; отдельный запрос (buildApiProtectionBlock)
    let dashSourceDocs = null; // документы внешних источников (source-docs) — GET /dashboard/source-docs, отдельным запросом (buildSourceDocsBlock)
    // Свежесть источников рекордов из журнала проверок (records-freshness-plan U4) — тоже
    // своим запросом: сбой журнала не роняет блок «Рекорды».
    let recFresh = null;
    // «Ждём национальные / можно брать» (решение Влада 11.12.2026) — GET /records/countries/waiting-status.
    let recWaiting = null;
    let dashOrder = null;   // массив ключей блоков в текущем порядке
    let dashSelected = null; // ключ выбранного блока
    let dashDrag = null;    // ключ блока, который тащат

    // Строит массив блоков 1c из DashboardStatusSummary. Каждый блок: key, title, href,
    // heroValue, heroSubs, metrics: [{ v, label, sub, tone, href, chip? }].
    function buildBlocks(s) {
        const sw = s.swimmers, cl = s.clubs, co = s.competitions, re = s.results,
              me = s.media, ug = s.usersGroups;

        return [
            buildChecksBlock(s.checks || null),
            {
                key: 'swimmers', title: 'Пловцы', href: '/Admin/Swimmers',
                heroValue: fmtN(sw.total),
                heroSubs: `isr ${fmtN(sw.originIsr)} · local ${fmtN(sw.originLocal)} · SYNTH ${fmtN(sw.synthetic)}`,
                metrics: [
                    { v: sw.unsureCandidates, label: 'Спорные дубли', sub: `уверенных: ${fmtN(sw.sureCandidates)}`, tone: 'warn', href: '/Admin/Swimmers?filter=dedup-unsure' },
                    { v: sw.orphans, label: 'Сироты', sub: 'без результатов/групп/медиа', tone: 'warn', href: '/Admin/Swimmers?filter=orphans' },
                    { v: sw.noOrgId, label: 'Без SwimmerOrgId', sub: 'isr без ID федерации', tone: 'warn', href: '/Admin/Swimmers?filter=no-org-id' },
                    { v: sw.noResults, label: 'Без результатов', sub: 'ни одного заплыва', tone: 'warn', href: '/Admin/Swimmers?filter=no-results' },
                    { v: sw.loglig.unlinked, label: 'Loglig не привязано', sub: `на проверке ${fmtN(sw.loglig.suggested)} · отклонено ${fmtN(sw.loglig.rejected)}`, tone: 'info', href: '/Admin/Swimmers/Loglig?filter=loglig-unlinked' },
                    { v: sw.clubChanges7d || 0, label: 'Club changes, 7 days', sub: 'клуб в карточке сменился: подтвердил loglig или руками', tone: 'info', href: '/Admin/Swimmers?filter=club-changes' },
                    { v: sw.clubCandidates?.total || 0, label: 'Club changes pending', sub: clubPendingSub(sw.clubCandidates), tone: 'warn', href: '/Admin/Swimmers?filter=club-changes' },
                    { v: sw.clubFromMasters?.mixed || 0, label: 'Club from masters', sub: `мастерс-клуб в карточке, обычные старты за другой; флаг у ${fmtN(sw.clubFromMasters?.flagged || 0)}`, tone: 'info', href: '/Admin/Swimmers?filter=club-changes' },
                ],
                extraDetailHtml: renderClubChanges(sw.recentClubChanges || []) + renderClubCandidates(sw.clubCandidates) + renderClubFromMasters(sw.clubFromMasters),
            },
            {
                key: 'clubs', title: 'Клубы', href: '/Admin/Clubs',
                heroValue: fmtN(cl.total),
                heroSubs: `реальных ${fmtN(cl.total - cl.pseudo)} · псевдо ${fmtN(cl.pseudo)}`,
                metrics: [
                    { v: cl.unsureCandidates, label: 'Спорные дубли', sub: `уверенных: ${fmtN(cl.sureCandidates)}`, tone: 'warn', href: '/Admin/Clubs?filter=dedup-unsure' },
                    { v: cl.noSwimmers, label: 'Без пловцов', sub: 'мусор после merge', tone: 'warn', href: '/Admin/Clubs?filter=no-swimmers' },
                    { v: cl.noCountry, label: 'Без страны', sub: 'CountryId is null', tone: 'gray', href: '/Admin/Clubs?filter=no-country' },
                    { v: cl.clubRequestsPending, label: 'Заявки на статус клуба', sub: 'pending — очередь админа', tone: 'warn', href: '/Admin/HubGroupClubRequests?status=pending' },
                ],
            },
            {
                key: 'competitions', title: 'Соревнования', href: '/Admin/Competitions',
                heroValue: fmtN(co.total),
                heroSubs: `с результатами ${fmtN(co.withResults)} · пустых ${fmtN(co.total - co.withResults)}`,
                metrics: [
                    { v: co.discoveryNew, label: 'Входящие не загружено', sub: 'discovery: new', tone: 'warn', href: '/Admin/Competitions?filter=discovery-new' },
                    { v: co.discoveryErrors, label: 'Discovery с ошибкой', sub: 'без принятых «нет результатов» и будущих стартов', tone: 'danger', href: '/Admin/Competitions?filter=discovery-error' },
                    // results-auto (П5, режим report): за сутки — что задача взяла бы сама и что ждёт Влада.
                    { v: co.autoPullBlocked24h || 0, label: 'Results-auto: ждут тебя', sub: `за сутки; взяла или затянула сама ${fmtN(co.autoPullWouldTake24h || 0)}`, tone: 'warn', href: '/Admin/Competitions?filter=autopull-blocked' },
                    { v: co.autoPullWouldTake24h || 0, label: 'Results-auto: взяла / затянула сама', sub: 'за сутки; report — только «взяла бы», import — затянула сама', tone: 'info', href: '/Admin/Competitions?filter=autopull-would-take' },
                    { v: co.duplicateStandings, label: 'Дубль клубного зачёта', sub: 'два ❄ или ☀ у группы за сезон — ошибка в 🏆/бассейне', tone: 'danger', href: '/Admin/Competitions?kind=champ' },
                    { v: co.noOrgCompId, label: 'Без OrgCompId', sub: 'долг бэкфилла', tone: 'gray', href: '/Admin/Competitions?filter=no-org-comp-id' },
                    { v: co.total - co.withResults, label: 'Без результатов', sub: 'импорт упал/забыт', tone: 'warn', href: '/Admin/Competitions?filter=no-results' },
                    { v: co.discoveryIgnored, label: 'Ignored', sub: '', tone: 'gray', chip: true, href: '/Admin/Competitions?filter=ignored' },
                ],
            },
            buildClubPointsBlock(s.clubPoints || null),
            {
                key: 'results', title: 'Результаты', href: '/Admin/Results',
                heroValue: fmtN(re.total),
                heroSubs: `TimeFail (DQ/DNS/DNF) ${fmtN(re.timeFail)}`,
                metrics: [
                    { v: re.fkAnomalies, label: 'FK-аномалии', sub: 'без клуба / без пловца', tone: 'danger', href: '/Admin/Results?filter=fk-anomaly' },
                    { v: re.emptyRelays, label: 'Эстафеты без участников', sub: 'Relay без RelayMember', tone: 'warn', href: '/Admin/Results?filter=empty-relay' },
                ],
            },
            buildRecordsBlock(s.recordSets || [], s.recordQuality || null),
            {
                key: 'media', title: 'Медиа', href: '/Admin/Media',
                heroValue: fmtN(me.total),
                heroSubs: `видео ${fmtN(me.video)} · фото ${fmtN(me.photo)}`,
                metrics: [
                    { v: me.broken, label: 'Битые ссылки', sub: 'LinkOk = false', tone: 'danger', href: '/Admin/Media?filter=broken-links' },
                    { v: me.unchecked, label: 'Не проверялось', sub: 'LinkCheckedAt is null', tone: 'gray', href: '/Admin/Media?filter=unchecked' },
                    { v: me.moderationPending, label: 'На модерации', sub: 'pending visibility — очередь', tone: 'warn', href: '/Admin/Media?filter=moderation-pending' },
                    { v: me.reportsOpen, label: 'Жалобы', sub: `ждут решения · спрятано ${fmtN(me.reportsHidden)}`, tone: 'danger', href: '/Admin/MediaReports' },
                ],
            },
            {
                key: 'usersGroups', title: 'Пользователи и группы', href: '/Admin/Users',
                heroValue: fmtN(ug.usersTotal),
                heroSubs: `активных за 7 дн ${fmtN(ug.active7d)} · деактив. ${fmtN(ug.deactivated)}`,
                metrics: [
                    { v: ug.joinRequestsPending, label: 'Заявки на вступление', sub: 'approval-группы', tone: 'warn', href: '/Admin/HubGroups?tab=requests' },
                    { v: ug.groupsTotal, label: 'Группы', sub: `официальных ${fmtN(ug.groupsOfficial)}`, tone: 'info', href: '/Admin/HubGroups' },
                ],
            },
            buildCacheBlock(dashCache),
            buildJobsBlock(dashJobs),
            window.AdminDashLoglig.build(dashLoglig),
            buildAppInsightsBlock(dashAi),
            buildApiProtectionBlock(dashAp),
            buildSourceDocsBlock(dashSourceDocs),
        ];
    }

    // Блок «Документы источников» (docs/admin-pages/index.md п. 13): итоговые протоколы внешних источников,
    // которые задача source-docs складывает в папку Azure. GET /api/admin/dashboard/source-docs — только база,
    // счёт и цвет считает сервер (SourceDocsCardRules). Главная цифра — «скачано / всего».
    const SD_HREF = '/Admin/Jobs#job-source-docs';
    const SD_TRIGGER = { schedule: 'расписание', manual: 'кнопка', cli: 'CLI' };
    function buildSourceDocsBlock(d) {
        const base = { key: 'sourcedocs', title: 'Документы источников', href: SD_HREF, metrics: [] };
        if (!d) return { ...base, heroValue: '—', heroSubs: 'сводка документов источников не загрузилась' };

        const t = d.totals;
        const heroCls = d.tone === 'warning' ? 'text-admin-warning' : d.tone === 'ok' ? 'text-admin-success' : 'text-admin-text-muted';
        const run = d.lastRun;
        const state = `задача ${d.enabled ? 'включена' : 'выключена'}`;
        const subs = t.total === 0
            ? `${state} · протоколов в журнале нет${run ? '' : ' — задача ещё не запускалась'}`
            : `итоговых протоколов скачано · ${state} · соревнований ${fmtN(t.competitions)} · ${fmtBytes(t.downloadedBytes)}`;

        const line = (label, html) => `<div class="flex items-baseline gap-2 py-0.5 px-2 text-[12px]">
            <span class="w-24 flex-shrink-0 text-admin-text-muted">${label}</span><span class="flex-1 min-w-0 break-words text-admin-text">${html}</span></div>`;
        const head = (text) => `<div class="mt-3 text-admin-text-muted/70 text-[11px] uppercase tracking-wide px-2">${text}</div>`;

        let detail = head('Состояние')
            + line('Задача', d.enabled ? '<span class="text-admin-success">включена</span>' : 'выключена (SourceDocsEnabled)')
            + line('Склад', `<span class="${d.storeConfigured ? '' : 'text-admin-text-muted'}">${esc(d.store)}</span>`)
            + line('Фильтр', `<code>${esc(d.filter)}</code>`)
            + line('Lenex', d.lenex
                ? `скачан ${fmtN(d.lenex.downloaded)} · есть, не скачан ${fmtN(d.lenex.present)} · нет ${fmtN(d.lenex.absent)} · не проверено ${fmtN(d.lenex.unknown)}`
                : '<span class="text-admin-text-muted">нет данных</span>')
            + line('Последний прогон', run
                ? `${esc(fmtDT(run.startedAt))} · ${esc(SD_TRIGGER[run.trigger] || run.trigger)}${run.runBy ? ` · ${esc(run.runBy)}` : ''}<br>
                   <span class="${run.success ? 'text-admin-text-muted' : 'text-admin-danger'}">${esc(run.success ? (run.summary || 'итога нет') : (run.error || 'упал, причина не записана'))}</span>`
                : '<span class="text-admin-text-muted">ещё не запускалась</span>');

        if (d.reasons.length)
            detail += `${head('Почему жёлтая')}<ul class="mt-1 mb-0 pl-6 text-[12px] text-admin-warning">${d.reasons.map(r => `<li>${esc(r)}</li>`).join('')}</ul>`;

        if (d.sources.length > 1)
            detail += head('По источникам') + d.sources.map(s =>
                line(esc(s.sourceKey), `${fmtN(s.counts.downloaded)} / ${fmtN(s.counts.total)} · ждут ${fmtN(s.counts.waiting)} · ошибок ${fmtN(s.counts.failed)}`)).join('');

        if (d.recentFailed.length)
            detail += head(`Не скачалось — последние ${d.recentFailed.length} из ${fmtN(t.failed)}`) + d.recentFailed.map(f => `
                <div class="py-1 px-2 text-[12px]">
                    <div class="flex items-baseline gap-2">
                        <a href="${esc(f.url)}" target="_blank" rel="noopener" class="flex-1 min-w-0 truncate text-admin-text hover:underline">${esc(f.competition)}</a>
                        <span class="text-admin-text-muted/70 text-[11px] whitespace-nowrap">попыток ${fmtN(f.attempts)} · ${esc(fmtDT(f.lastAttemptAt))}</span>
                    </div>
                    <div class="text-admin-warning break-words">${esc(f.error || 'причина не записана')}</div>
                </div>`).join('');

        if (d.recentDownloaded.length)
            detail += head('Последние скачанные') + d.recentDownloaded.map(f => `
                <div class="py-1 px-2 text-[12px]">
                    <div class="flex items-baseline gap-2">
                        <span class="flex-1 min-w-0 truncate text-admin-text">${esc(f.competition)}</span>
                        <span class="text-admin-text-muted/70 text-[11px] whitespace-nowrap">${fmtBytes(f.size)} · ${esc(fmtDT(f.downloadedAt))}</span>
                    </div>
                    <div class="text-admin-text-muted/70 text-[11px] break-all">${esc(f.blobPath || '')}</div>
                </div>`).join('');

        return {
            ...base,
            heroValue: `<span class="whitespace-nowrap ${heroCls}">${fmtN(t.downloaded)} / ${fmtN(t.total)}</span>`,
            heroSubs: subs,
            rowNote: run
                ? `прогон ${shortWhen(run.startedAt)}${run.success ? '' : ' — упал'}${d.enabled ? '' : ' · задача выключена'}`
                : (d.enabled ? 'ещё не запускалась' : 'задача выключена'),
            metrics: [
                { v: t.failed, label: 'Ошибки', sub: 'файл не скачался; повтор — когда соревнованию снова пора', tone: 'warn', href: SD_HREF },
                { v: t.waiting, label: 'Ждут', sub: 'ссылка есть, файл ещё не скачан', tone: 'info', href: SD_HREF },
                { v: t.gone, label: 'Пропали', sub: 'ссылка исчезла со страницы источника', tone: 'gray', href: SD_HREF, detailOnly: true },
            ],
            extraDetailHtml: detail,
        };
    }

    // Блок «API protection» (docs/admin-pages/index.md п. 11): кто читает сайт и API за 24 ч — тот же ответ,
    // что у страницы, GET /api/admin/apiprotection/overview?range=24h (Log Analytics, кэш 2 мин).
    // Главная цифра — подозрительные клиенты; жёлтый — есть подозрительные или отказы 429.
    function buildApiProtectionBlock(d) {
        const base = { key: 'apiprotection', title: 'API protection', href: '/Admin/ApiProtection', metrics: [] };
        if (d === undefined) return { ...base, heroValue: '…', heroSubs: 'Загрузка…' };
        if (!d) return { ...base, heroValue: '—', heroSubs: 'сводка защиты API не загрузилась' };

        const c = d.connection || {};
        if (c.state !== 'ok') {
            return { ...base, heroValue: '—', heroSubs: c.title || 'нет данных',
                extraDetailHtml: `<div class="mt-3 px-2 text-[12px] text-admin-text-muted leading-relaxed">
                    <div class="text-admin-text font-semibold">${esc(c.title)}</div>
                    <div>${esc(c.text)}</div>
                    ${c.hint ? `<pre class="mt-2 mb-0 overflow-x-auto rounded-md border border-admin-border bg-admin-bg p-2 text-[11px]"><code>${esc(c.hint)}</code></pre>` : ''}
                </div>` };
        }

        const t = d.totals;
        const hero = t.suspects > 0
            ? `<span class="text-admin-warning">${fmtN(t.suspects)}</span>`
            : '<span class="text-admin-success">✓</span>';
        const subs = t.summaries === 0
            ? 'сводок за 24 ч нет: читающих запросов не было или учёт выключен'
            : `${t.suspects > 0 ? 'подозрительных клиентов за 24 ч' : 'подозрительных нет'} · запросов ${fmtN(t.requests)} · клиентов в пике ${fmtN(t.peakKeys)}`;
        const l = d.limits;
        const last = (d.suspects || [])[0];
        const detail = last
            ? `<div class="mt-3 px-2 text-[12px] text-admin-warning">Последний подозрительный: ${esc(fmtDT(last.at))} · ${esc(last.ip || last.key)}${last.userId ? ` · пользователь ${esc(last.userId)}` : ''}${last.country ? ` · ${esc(last.country)}` : ''}</div>`
            : '<div class="mt-3 px-2 text-[12px] text-admin-text-muted">Подозрительных за 24 ч нет.</div>';
        return {
            ...base,
            heroValue: hero,
            heroSubs: subs,
            rowNote: l ? `лимит ${fmtN(l.perMinute)}/мин · ${fmtN(l.perDay)}/сутки` : '',
            metrics: [
                { v: t.suspects, label: 'Подозрительные клиенты', sub: 'пробили порог за час', tone: 'warn', href: '/Admin/ApiProtection' },
                { v: t.rejected, label: 'Отказы 429', sub: 'сработал лимит частоты', tone: 'warn', href: '/Admin/ApiProtection' },
            ],
            extraDetailHtml: detail,
        };
    }

    // Блок «App Insights» (docs/admin-pages/index.md п. 10): сводка телеметрии прод-сайта из
    // GET /api/admin/appinsights/summary. Тоны и тексты считает сервер — здесь только раскраска.
    // dashAi: undefined — ещё грузится, null — запрос упал (роняет только этот блок).
    const AI_TONE = { ok: 'ok', warning: 'warn', danger: 'danger', info: 'info', neutral: 'gray' };
    const AI_VALUE_CLS = { ok: 'text-admin-success', warning: 'text-admin-warning', danger: 'text-admin-danger' };
    const AI_ANCHOR = { errors: '#errors', exceptions: '#exceptions', background: '#background', slow: '#slow', ingestion: '#ingestion' };
    function buildAppInsightsBlock(s) {
        const base = { key: 'appinsights', title: 'App Insights', href: '/Admin/AppInsights', metrics: [] };
        if (s === undefined) return { ...base, heroValue: '…', heroSubs: 'Загрузка…' };
        if (!s) return { ...base, heroValue: '—', heroSubs: 'сводка App Insights не загрузилась' };

        const valueCls = AI_VALUE_CLS[s.valueTone] || 'text-admin-text-muted';
        const reasons = s.reasons || [];
        // Главная цифра — по valueTone; если блок жёлтый/красный по другой причине (сайт молчит, сбои фона),
        // рядом точка цвета блока: одна зелёная ✓ при проблемах вводила бы в заблуждение.
        const dot = (s.tone === 'warning' || s.tone === 'danger') && s.valueTone === 'ok'
            ? ` <span class="${AI_VALUE_CLS[s.tone]} text-base" title="${esc(reasons.join('; '))}">●</span>` : '';

        // Пилюли метрик умеют только числа: нечисловое («0,1 % лимита») уходит в rowNote.
        const metrics = [];
        const notes = [];
        for (const m of (s.metrics || [])) {
            const val = String(m.value ?? '');
            if (/^\d[\d\s\u00a0]*$/.test(val)) {
                metrics.push({ v: parseInt(val.replace(/\D/g, ''), 10), label: m.label, tone: AI_TONE[m.tone] || 'gray',
                               // «Подозрительные клиенты API» (З2б) ведёт на свою страницу, остальные — к таблицам App Insights.
                               href: m.key === 'scrape' ? '/Admin/ApiProtection' : `/Admin/AppInsights${AI_ANCHOR[m.key] || ''}` });
            } else {
                notes.push(`${m.label.toLowerCase()} ${val}`);
            }
        }

        const c = s.connection || {};
        let detail;
        if (c.state !== 'ok') {
            detail = `<div class="mt-3 px-2 text-[12px] text-admin-text-muted leading-relaxed">
                <div class="text-admin-text font-semibold">${esc(c.title)}</div>
                <div>${esc(c.text)}</div>
                ${c.hint ? `<pre class="mt-2 mb-0 overflow-x-auto rounded-md border border-admin-border bg-admin-bg p-2 text-[11px]"><code>${esc(c.hint)}</code></pre>` : ''}
            </div>`;
        } else if (reasons.length) {
            detail = `<div class="mt-3 px-2 text-[11px] uppercase tracking-wide text-admin-text-muted">Почему такой тон</div>
                <ul class="mt-1 mb-0 pl-6 text-[12px] ${AI_VALUE_CLS[s.tone] || 'text-admin-text'}">${reasons.map(r => `<li>${esc(r)}</li>`).join('')}</ul>`;
        } else {
            detail = '<div class="mt-3 px-2 text-[12px] text-admin-text-muted">Замечаний нет.</div>';
        }

        return {
            ...base,
            heroValue: `<span class="${valueCls}">${esc(s.value)}</span>${dot}`,
            heroSubs: (reasons.length ? `${reasons[0]} · ` : '') + (s.caption || ''),
            rowNote: notes.join(' · '),
            metrics,
            extraDetailHtml: detail,
        };
    }

    // Блок «Jobs» (docs/admin-pages/index.md): строку и панель рисует dashboard-jobs.js из ответа
    // GET /api/admin/jobs/monitor (одного — он же даёт сводку, те же цифры, что на /Admin/Jobs).
    function buildJobsBlock(m) { return window.AdminDashJobs.build(m, dashJobKey); }

    // Блок «Кэш» (docs/admin-pages/index.md): сводка из GET /api/admin/cache/summary — живая, не из
    // двухминутной сводки дашборда, иначе после кнопки сброса число ещё две минуты было бы старым.
    // Размер — байты JSON (сколько заняло бы в Redis); записи данных сервер меряет при первом
    // взгляде админки, путь посетителя за это не платит. Кнопки — общий adminCacheReset.
    function buildCacheBlock(c) {
        const buttons = `
            <div class="flex flex-wrap gap-2 mt-3 px-2">
                <button id="btn-cache-reset-all" class="admin-btn admin-btn-primary cursor-pointer">Сбросить весь серверный кэш</button>
                <button id="btn-cache-reset-clubs" class="admin-btn admin-btn-ghost cursor-pointer">Сбросить кэш всех клубов</button>
            </div>`;
        if (!c) return { key: 'cache', title: 'Кэш', href: '/Admin/Cache', heroValue: '—',
                         heroSubs: 'сводка кэша не загрузилась', metrics: [], extraDetailHtml: buttons };

        const reset = c.lastFullReset;
        const recent = (c.recentResets || []).map(r =>
            `<div class="flex items-baseline gap-2 py-1 px-2 text-[11px]">
                <span class="text-admin-text-muted whitespace-nowrap">${fmtDT(r.at)}</span>
                <span class="flex-1 min-w-0 text-admin-text">${esc(r.reason)}</span>
                <span class="text-admin-text-muted whitespace-nowrap">${r.all ? 'весь · ' : ''}−${fmtN(r.droppedCount)}</span>
            </div>`).join('');

        return {
            key: 'cache', title: 'Кэш', href: '/Admin/Cache',
            heroValue: `${fmtN(c.entries)}<span class="text-admin-text-muted text-sm font-normal"> · ${fmtBytes(c.bytes)}</span>`,
            heroSubs: `записи и их размер (байты JSON) · с запуска ${fmtDT(c.since)}`,
            rowNote: reset ? `общий сброс ${fmtDT(reset.at)}` : 'общих сбросов с запуска не было',
            metrics: [
                { v: c.untagged, label: 'Без меток данных', sub: 'такую запись сбросит только общий сброс', tone: 'danger', href: '/Admin/Cache' },
            ],
            extraDetailHtml: `
                <div class="mt-3 px-2 text-[12px] text-admin-text-muted leading-relaxed">
                    <div>Ответы API: <strong class="text-admin-text">${fmtN(c.apiEntries)}</strong> · ${fmtBytes(c.apiBytes)}</div>
                    <div>Записи данных: <strong class="text-admin-text">${fmtN(c.dataEntries)}</strong> · ${fmtBytes(c.dataBytes)}</div>
                    <div>Процесс: ${fmtBytes(c.processBytes)}, куча .NET ${fmtBytes(c.managedHeapBytes)}</div>
                    <div>Последний общий сброс: ${reset
                        ? `<strong class="text-admin-text">${fmtDT(reset.at)}</strong> — ${esc(reset.reason)}`
                        : 'с запуска процесса не было'}</div>
                </div>
                ${buttons}
                <div class="mt-3 text-admin-text-muted/70 text-[11px] uppercase tracking-wide px-2">Последние сбросы</div>
                ${recent || '<div class="px-2 py-1 text-[11px] text-admin-text-muted">с запуска не было</div>'}
                <a href="/Admin/Cache" class="block px-2 mt-1 text-admin-accent text-[11px] no-underline">вся история → /Admin/Cache</a>`,
        };
    }

    // Блок «Проверки данных» — сводка реестра (docs/data-integrity.md, Д3). Дашборд НЕ считает
    // это сам: числа берутся из последнего прогона, потому дата прогона стоит на видном месте.
    // Прогонов не было — говорим об этом прямо: нули тут читались бы как «всё чисто».
    function buildChecksBlock(c) {
        const neverRan = !c || !c.lastRunAt;
        const open = neverRan ? 0 : c.errors + c.warnings + c.infos;

        const metrics = neverRan ? [] : [
            { v: c.errors, label: 'Ошибки', sub: 'испорченные данные', tone: 'danger', href: '/Admin/Health' },
            { v: c.warnings, label: 'Предупреждения', sub: 'подозрительно — смотреть глазами', tone: 'warn', href: '/Admin/Health' },
            { v: c.infos, label: 'Инфо', sub: 'есть что почистить', tone: 'gray', href: '/Admin/Health' },
        ];
        if (!neverRan && c.failedChecks) {
            metrics.push({ v: c.failedChecks, label: 'Проверки упали', sub: 'их числа недостоверны', tone: 'danger', href: '/Admin/Health' });
        }

        // Разбивка по проверкам — только в панели деталей: в строке она не поместится.
        const lines = (c && c.lines || []).map(l =>
            `<a href="/Admin/Health" class="flex items-baseline gap-3 py-1.5 px-2 no-underline hover:bg-admin-surface-hover rounded-md">
                <span class="w-14 text-right text-[13px] font-bold ${l.failed ? TONE_CLS.danger : TONE_CLS[['gray', 'warn', 'danger'][l.severity]]}">${l.failed ? '—' : fmtN(l.total)}</span>
                <span class="flex-1 min-w-0 font-mono text-[11px] text-admin-text-muted">${esc(l.checkId)}</span>
                ${l.failed ? '<span class="text-admin-danger text-[11px]">не выполнилась</span>' : ''}
            </a>`).join('');

        return {
            key: 'checks', title: 'Проверки данных', href: '/Admin/Health',
            heroValue: neverRan ? '—' : fmtN(open),
            // esc не нужен: renderDashDetail экранирует heroSubs сам.
            heroSubs: neverRan
                ? 'прогонов не было — открой /Admin/Health и нажми «Прогнать»'
                : `прогон ${fmtDT(c.lastRunAt)} · ${c.lastRunTrigger || ''}`,
            metrics,
            extraDetailHtml: lines
                ? `<div class="mt-3 text-admin-text-muted/70 text-[11px] uppercase tracking-wide px-2">По проверкам</div>${lines}`
                : '',
        };
    }

    // Блок «Клубные очки» — итоги ручной сверки зачёта с официальным (admin-pages/pointsrules.md).
    // Соревнование с расхождением — единственное место, где сайт ПУБЛИЧНО спорит с федерацией,
    // поэтому они перечислены поимённо в панели деталей, а не свёрнуты в счётчик.
    function buildClubPointsBlock(cp) {
        if (!cp) return { key: 'clubPoints', title: 'Клубные очки', href: '/Admin/PointsRules',
                          heroValue: '—', heroSubs: 'нет данных', metrics: [] };

        const metrics = [
            { v: cp.mismatchEvents, label: 'Расходятся с официальным', sub: 'сверено вручную, верны наши', tone: 'warn', href: '/Admin/PointsRules?kind=clubs&filter=mismatch' },
            // Бейдж «★ расхождение» без пояснения читатель проверить не может — это долг.
            { v: cp.mismatchWithoutNote, label: 'Без пояснения', sub: 'бейдж на витрине без доказательства', tone: 'danger', href: '/Admin/PointsRules?kind=clubs&filter=mismatch' },
            { v: cp.noRuleEvents, label: 'Без правила очков', sub: 'клубный зачёт такого соревнования пуст', tone: 'warn', href: '/Admin/Competitions?season=all' },
            { v: cp.uncheckedEvents, label: 'Не сверялось', sub: 'правило есть, глазами не смотрели', tone: 'gray', href: '/Admin/PointsRules?kind=clubs&filter=none' },
        ];

        const rows = (cp.mismatches || []).map(m => {
            // Эталона может не быть: он приезжает только из пособытийного источника loglig.
            const diff = m.officialPoints == null ? null : m.ourPoints - m.officialPoints;
            const diffTxt = diff == null
                ? 'эталона нет — величина расхождения только в пояснении'
                : `наши ${fmtN(m.ourPoints)} · официальные ${fmtN(m.officialPoints)} · ${diff > 0 ? '+' : ''}${fmtN(diff)}` +
                  (m.mismatchedRows ? ` · строк ${fmtN(m.mismatchedRows)}` : '');
            return `<div class="py-2 px-2 rounded-md hover:bg-admin-surface-hover">
                <div class="flex items-baseline gap-2">
                    <a href="/competitions/${m.competitionId}" target="_blank" rel="noopener"
                       class="flex-1 min-w-0 truncate text-[13px] text-admin-text no-underline hover:text-admin-accent">${esc(m.name)}</a>
                    <span class="text-[11px] text-admin-text-muted whitespace-nowrap">${esc(m.date)}</span>
                </div>
                <div class="text-[11px] text-admin-text-muted mt-0.5">${esc(diffTxt)}</div>
                ${m.hasNote
                    ? ''
                    : '<div class="text-[11px] text-admin-danger mt-0.5">пояснения нет — бейдж без доказательства</div>'}
            </div>`;
        }).join('');

        return {
            key: 'clubPoints', title: 'Клубные очки', href: '/Admin/PointsRules',
            heroValue: fmtN(cp.mismatchEvents),
            heroSubs: `сверено ${fmtN(cp.verifiedEvents)} · принято ${fmtN(cp.acceptedEvents)} · не сверялось ${fmtN(cp.uncheckedEvents)}`,
            metrics,
            extraDetailHtml: rows
                ? `<div class="mt-3 text-admin-text-muted/70 text-[11px] uppercase tracking-wide px-2">Где спорим с федерацией</div>${rows}`
                : '',
        };
    }

    // Заголовок набора рекордов: world → «World», country/ISR → «Israel», сводка чужих стран
    // → «Другие страны» (после Фазы 11 их больше двухсот, и плитка на каждую превратила бы блок в
    // простыню — см. countries-other в DashboardRecordSetStatus), иначе «type:code».
    function recordSetTitle(rs) {
        if (rs.regionType === 'world') return 'World';
        if (rs.regionType === 'country' && rs.regionCode === 'ISR') return 'Israel';
        if (rs.regionType === 'countries-other') return 'Другие страны';
        return `${rs.regionType}:${rs.regionCode}`;
    }
    function recordSetHref(rs) {
        if (rs.regionType === 'world') return '/Admin/Records?region=world';
        if (rs.regionType === 'country' && rs.regionCode === 'ISR') return '/Admin/Records?region=israel';
        return '/Admin/Records';
    }
    function isRecordSetStale(rs) {
        const ms = Date.now() - new Date(rs.lastUpdatedAt).getTime();
        return ms > RECORDS_STALE_MONTHS * 30.4 * 24 * 3600 * 1000;
    }

    function buildRecordsBlock(recordSets, quality) {
        const metrics = recordSets.map(rs => {
            const stale = isRecordSetStale(rs);
            // «стран: N», а не «N стран»: падежи (233 стран / 2 страны) тут не за что ловить.
            const countries = rs.countries > 1 ? `стран: ${fmtN(rs.countries)} · ` : '';
            return {
                v: rs.count,
                label: recordSetTitle(rs),
                sub: `${countries}обновлено ${fmtDT(rs.lastUpdatedAt)}${stale ? ` · устарело (> ${RECORDS_STALE_MONTHS} мес)` : ''}`,
                tone: stale ? 'gray' : 'info',
                href: recordSetHref(rs),
                detailOnly: true, // счётчики наборов — только в панели (Влад, 11.12.2026); в боксе — «Обновлено: …»
            };
        });
        // Качество справочника: спорные записи + сверка с нашими протоколами.
        // ⚠ «Не найдено» НЕ означает ошибку источника — протоколы загружены не за все годы,
        // поэтому тон серый (нейтральный), а не warning. Формулировку не «улучшать».
        // Свежесть источников (U4): «пора проверить» — не проверялся, старше недели или
        // последняя попытка упала. Появляется, только когда есть что проверять.
        // «Ждём национальные / можно брать» — чипом в самом боксе (просьба Влада 11.12.2026): это важнее
        // сверки с протоколами, прятать его в панель нельзя. Правило и числа — с сервера (recWaiting,
        // RecordsWaitingStatus); полный текст и «когда проверено» — строкой в панели (renderRecordsCheck).
        if (recWaiting && recWaiting.waiting > 0) metrics.push(recWaiting.state === 'ready'
            ? { v: recWaiting.updated, label: 'Национальные обновились — можно брать',
                sub: `из ${fmtN(recWaiting.waiting)} ожидающих · «Прогнать только ожидающие» в /Admin/Import`,
                tone: 'ok', href: recWaiting.link || '/Admin/Import?diff=records' }
            : { v: recWaiting.waiting, label: 'Ждём национальные',
                sub: recWaiting.state === 'failed' ? 'проверить источник не удалось'
                    : recWaiting.state === 'unknown' ? 'источник ещё не проверяли'
                    : 'источник ещё не обновил',
                tone: 'warn', href: '/Admin/Import?diff=records' });
        const staleSources = (recFresh || []).filter(f => f.needsCheck);
        if (staleSources.length > 0) metrics.push({
            v: staleSources.length, label: 'Источники: пора проверить',
            sub: staleSources.some(f => f.lastOutcome === 'failed')
                ? 'есть упавшие — см. «Проверить апдейты»'
                : 'старше 7 дней или ни разу — «Проверить апдейты»',
            tone: 'warn', href: '/Admin/Import?diff=records', detailOnly: true,
        });
        const pendingSources = (recFresh || []).filter(f => f.pendingAdded + f.pendingChanged > 0);
        if (pendingSources.length > 0) metrics.push({
            v: pendingSources.reduce((a, f) => a + f.pendingAdded + f.pendingChanged, 0),
            label: 'Изменения ждут Apply',
            sub: pendingSources.map(f => f.source).join(', '),
            tone: 'warn', href: '/Admin/Import?diff=records',
        });
        // Мировые свежее национальных (правило CountryRunBehindWorld) — в панели есть строкой.
        const behindSince = (recFresh || []).find(f => f.source === 'worldrecords-countries')?.behindWorldSince;
        if (behindSince) metrics.push({
            label: '⚠ Мировые свежее национальных', text: `страны не сверялись с ${shortWhen(behindSince)}`,
            tone: 'warn', boxOnly: true,
        });
        // Даты апдейтов справочника + «пора проверить» одним чипом (выбор Влада 11.12.2026).
        if (recordSets.length > 0) metrics.push({
            label: 'Обновлено',
            text: recordSets.map(rs => `${recordSetTitle(rs)} ${shortDate(rs.lastUpdatedAt)}`).join(' · ')
                + (staleSources.length > 0 ? ` · пора проверить: ${staleSources.length}` : ''),
            tone: staleSources.length > 0 ? 'warn' : 'info', boxOnly: true,
        });
        // Джоб records-check: когда шёл, чем кончился, когда следующий (данные /jobs/monitor).
        const recJob = (dashJobs?.jobs || []).find(j => j.key === 'records-check');
        if (recJob) {
            const failed = recJob.lastRun ? recJob.lastRun.success === false : !!recJob.lastError;
            metrics.push({ label: 'Проверено', text: recJob.lastRunAt ? shortWhen(recJob.lastRunAt) : 'ещё не было',
                tone: recJob.lastRunAt ? 'info' : 'warn', boxOnly: true });
            const outcome = failed ? (recJob.lastError || 'сбой') : (recJob.lastSummary || recJob.lastRun?.summary);
            if (outcome) metrics.push({ label: failed ? 'Сбой' : 'Итог', text: outcome, tone: failed ? 'danger' : 'gray', boxOnly: true });
            if (recJob.nextAt) metrics.push({
                label: 'Следующий заход', text: (recJob.nextApprox ? '~' : '') + (recJob.dueNow ? 'сейчас' : shortWhen(recJob.nextAt)),
                tone: 'gray', boxOnly: true });
        }
        if (quality) {
            metrics.push({
                v: quality.issuesOpen, label: 'Спорные записи',
                sub: quality.issuesTotal > quality.issuesOpen
                    ? `открытых из ${fmtN(quality.issuesTotal)} · ошибки источника не чиним`
                    : 'ошибки источника не чиним, а помечаем',
                tone: 'warn', href: '/Admin/Records?filter=issues',
            });
            // Кандидаты сторожа импорта (docs/data-integrity.md И-20): неправдоподобное время
            // из источника. На сайте их нет, пока человек не переведёт в open, — поэтому
            // метрика появляется только когда есть что разбирать.
            if (quality.issuesCandidates > 0) metrics.push({
                v: quality.issuesCandidates, label: 'Кандидаты в спорные',
                sub: 'нашёл сторож импорта — на сайте не видны до перевода в open',
                tone: 'warn', href: '/Admin/Records?tab=issues&status=candidate',
            });
            metrics.push({
                v: quality.found - quality.foundWrongDate, label: 'Подтверждены протоколом',
                sub: 'нашёлся заплыв с этим временем и в этот день',
                tone: 'info', href: '/Admin/Records', detailOnly: true,
            });
            metrics.push({
                // Время встречается часто, поэтому совпадение без даты — слабый сигнал,
                // а не подтверждение: скорее всего это чужой заплыв с тем же временем.
                v: quality.foundWrongDate, label: 'Время совпало, дата другая',
                sub: 'слабое совпадение — смотреть глазами',
                tone: 'gray', href: '/Admin/Records', detailOnly: true,
            });
            metrics.push({
                v: quality.notFound, label: 'Не найдены в протоколах',
                sub: 'данные загружены не за все годы — это НЕ баг',
                tone: 'gray', href: '/Admin/Records', detailOnly: true,
            });
        }
        return {
            key: 'records', title: 'Рекорды', href: '/Admin/Records',
            heroValue: fmtN(recordSets.reduce((a, r) => a + r.count, 0)),
            heroSubs: recordSets.map(recordSetTitle).join(' · ') || 'нет наборов',
            metrics,
            extraDetailHtml: renderRecordsCheck() + renderRecordQuality(quality),
        };
    }

    // --- «Проверить апдейты» рекордов: синхронный dry-run fetch+дифф по всем источникам ---
    // Рекорды НЕ пишутся (fetch только строит превью, см. RecordsImportController), а строка
    // журнала Sys_RecordSourceChecks — пишется: так дата «проверено» у источника сдвигается,
    // откуда бы ни нажали. Применение — на /Admin/Import. Состояние живёт в recCheck и
    // переживает переключение блоков.
    //
    // Строки источников видны и ДО нажатия — со свежестью из журнала (recFresh, U4): иначе
    // вопрос «когда мы последний раз сверялись» остаётся без ответа.
    const REC_SOURCES = [
        { key: 'worldrecords',   label: 'World Aquatics',   pool: '25m' },
        { key: 'wa-masters',     label: 'Masters WR (worldaquatics)', pool: '50m' },
        { key: 'wa-junior',      label: 'World Junior (worldaquatics)', pool: '50m' },
        { key: 'isrorg-age',     label: 'Age (isr.org.il)', pool: '25m' },
        { key: 'isrorg-masters', label: 'Masters (isr.org.il)', pool: '50m' },
        { key: 'rus-junior',     label: 'Russia Junior (russwimming.ru)', pool: '50m' },
    ];
    let recCheck = { status: 'idle', src: {}, total: 0 };

    // «3 дн. назад» — давность проверки человеческим языком; полная дата уходит в title.
    function agoRu(iso) {
        if (!iso) return 'не проверялся';
        const days = Math.floor((Date.now() - new Date(iso).getTime()) / 86400000);
        if (days <= 0) return 'проверено сегодня';
        if (days === 1) return 'проверено вчера';
        return `проверено ${days} дн. назад`;
    }

    // Свежесть одного источника: давность, исход, что ждёт Apply. Жёлтым — пора проверить.
    function freshNote(f) {
        if (!f) return '';
        const parts = [agoRu(f.checkedAt)];
        if (f.lastOutcome === 'failed') parts.push(`последняя попытка упала: ${f.lastError || 'ошибка'}`);
        if (f.pendingAdded + f.pendingChanged > 0) parts.push(`ждёт Apply: +${f.pendingAdded} / ~${f.pendingChanged}`);
        return parts.join(' · ');
    }

    function renderRecordsCheck() {
        const running = recCheck.status === 'running';
        const fresh = Object.fromEntries((recFresh || []).map(f => [f.source, f]));
        const rows = REC_SOURCES.map(s => {
            const st = recCheck.src[s.key];
            const f = fresh[s.key];
            let mark = f?.needsCheck
                ? '<span class="text-admin-warning" title="Пора проверить: старше 7 дней, ни разу или последняя попытка упала">!</span>'
                : '<span class="text-admin-text-muted/60">·</span>';
            let note = freshNote(f);
            const noteClass = f?.needsCheck && !st ? 'text-admin-warning' : 'text-admin-text-muted';
            const noteTitle = f?.checkedAt ? `Последняя успешная проверка: ${fmtDT(f.checkedAt)}` : '';
            if (st?.state === 'running') mark = '<span class="admin-spinner size-2.5 text-admin-accent"></span>';
            else if (st?.state === 'ok') { mark = '<span class="text-admin-success">✓</span>'; note = st.changes > 0 ? `+${st.added} / ~${st.changed}` : 'без изменений'; }
            else if (st?.state === 'err') { mark = '<span class="text-admin-danger">✗</span>'; note = st.error; }
            return `<div class="flex items-center gap-2 text-[12px] py-0.5">
                <span class="w-3 flex-shrink-0 text-center">${mark}</span>
                <span class="text-admin-text">${esc(s.label)}</span>
                <span class="${noteClass} truncate" title="${esc(noteTitle)}">${esc(note)}</span></div>`;
        }).join('');
        const summary = recCheck.status === 'done'
            ? (recCheck.total > 0
                ? `<a href="/Admin/Import?diff=records" class="text-admin-warning text-[12px] font-semibold no-underline hover:underline">Найдено изменений: ${recCheck.total} → дифф в /Admin/Import</a>`
                : `<span class="text-admin-success text-[12px]">Изменений нет — рекорды актуальны.</span>`)
            : '';
        // «Мировые свежее национальных» (решение Влада 07.12.2026): правило на сервере
        // (CountryRunBehindWorld), здесь только показ. Прогон по странам «Проверить апдейты»
        // не запускает — ссылка ведёт туда, где его кнопка.
        const behind = fresh['worldrecords-countries']?.behindWorldSince;
        const behindHtml = behind
            ? `<a href="/Admin/Import?diff=records" class="block mt-1.5 text-admin-warning text-[12px] font-semibold no-underline hover:underline"
                 title="Мировые применены ${esc(fmtDT(behind))}">⚠ Мировые свежее национальных: страны не сверялись после применения мировых → «Прогнать все страны» в /Admin/Import</a>`
            : '';
        // «Ждём национальные / можно брать» (решение Влада 11.12.2026): правило и текст на сервере
        // (RecordsWaitingStatus), проба источника — хвост records-check. Здесь — показ и «когда».
        const w = recWaiting;
        const wWhen = w?.checkedAt ? ` (проверено ${agoRu(w.checkedAt)})` : '';
        const wTitle = w?.checkedAt ? `Последняя проба источника: ${fmtDT(w.checkedAt)}` : 'Проба источника ещё не шла';
        const waitingHtml = !w?.text ? ''
            : w.state === 'ready'
                ? `<a href="${esc(w.link || '/Admin/Import?diff=records')}" class="block mt-1.5 text-admin-success text-[12px] font-semibold no-underline hover:underline"
                     title="${esc(wTitle)}">✅ ${esc(w.text + wWhen)} → «Прогнать только ожидающие» в /Admin/Import</a>`
                : `<div class="mt-1.5 text-[12px] ${w.state === 'failed' ? 'text-admin-warning' : 'text-admin-text-muted'}"
                     title="${esc(wTitle)}">⏳ ${esc(w.text + wWhen)}</div>`;
        return `<div class="mt-3">
            <button id="btn-check-records" ${running ? 'disabled aria-busy="true"' : ''}
                class="admin-btn admin-btn-primary text-sm">${running ? 'Проверяю…' : 'Проверить апдейты'}</button>
            ${recCheck.status !== 'idle' || recFresh ? `<div class="mt-2">${rows}</div>` : ''}
            ${summary ? `<div class="mt-1.5">${summary}</div>` : ''}${behindHtml}${waitingHtml}</div>`;
    }

    // --- Качество рекордов: сверка с протоколами + реестр спорных записей ---
    // docs/plans/records-quality-plan.md. Ошибки федерации НЕ чиним: наша копия обязана
    // совпадать с источником, иначе следующий импорт вернёт всё назад.
    let recVerify = { status: 'idle', text: '' };

    function renderRecordQuality(q) {
        if (!q) return '';
        const issueRow = i => `
            <div class="py-1 border-t border-admin-border/60">
                <div class="text-[12px] text-admin-text">
                    <span class="font-semibold">${esc(i.style)} ${esc(i.distance)}</span>
                    · ${esc(i.poolType)} · ${esc(i.gender === 'female' ? '♀' : i.gender === 'mixed' ? '⚥' : '♂')}
                    · ${esc(i.regionType === 'world' ? 'WR' : i.regionCode)}
                    · ${esc(i.category)}${i.ageKey ? ' ' + esc(i.ageKey) : ''}
                    <span class="text-admin-warning font-semibold ml-1">${esc(i.flaggedTime)}</span>
                </div>
                <div class="text-[11px] text-admin-text-muted line-clamp-2">${esc(i.note)}</div>
            </div>`;
        const issues = (q.issues || []).map(issueRow).join('');
        const candidates = (q.candidates || []).map(issueRow).join('');
        const running = recVerify.status === 'running';
        return `<div class="mt-4 pt-3 border-t border-admin-border">
            <div class="text-[12px] font-semibold text-admin-text mb-1">Сверка с протоколами</div>
            <div class="text-[11px] text-admin-text-muted mb-2">
                Последняя сверка: ${q.lastCheckedAt ? esc(fmtDT(q.lastCheckedAt)) : 'не запускалась'}.
                «Не найдено» — это не ошибка справочника: у нас загружены не все годы.
            </div>
            <button id="btn-verify-records" ${running ? 'disabled aria-busy="true"' : ''}
                class="admin-btn text-sm">${running ? 'Сверяю…' : 'Сверить с протоколами'}</button>
            ${recVerify.text ? `<div class="mt-1.5 text-[12px] text-admin-text-muted">${esc(recVerify.text)}</div>` : ''}
            ${renderAgeAxis(q)}
            ${candidates ? `<div class="mt-3"><div class="text-[12px] font-semibold text-admin-text mb-1">Кандидаты сторожа импорта (candidate) — разобрать в <a href="/Admin/Records?tab=issues&status=candidate" class="text-admin-warning no-underline hover:underline">реестре</a></div>${candidates}</div>` : ''}
            ${issues ? `<div class="mt-3"><div class="text-[12px] font-semibold text-admin-text mb-1">Спорные записи (open)</div>${issues}</div>` : ''}
        </div>`;
    }

    // Ось возраста ступеней: по какой оси ступень справочника сходится с найденным пловцом.
    // Оси различимы только у заплывов сентября–декабря, поэтому «обе» — самая частая метка
    // и она НИЧЕГО не говорит об источнике. Смотреть надо на «только календарная» vs
    // «только сезонная» (docs/data-integrity.md §13).
    function renderAgeAxis(q) {
        if (!q || !q.ageAxisChecked) return '';

        const axisLabel = q.ageAxis === 'season'
            ? 'сезонная (год окончания сезона)'
            : 'календарная (год заплыва, как федерация)';
        const decisive = q.ageAxisCalendarOnly + q.ageAxisSeasonOnly;
        const mismatchCls = q.ageAxisMismatch > 0 ? 'text-admin-warning' : 'text-admin-text-muted';

        return `<div class="mt-3 pt-2 border-t border-admin-border/60">
            <div class="text-[12px] font-semibold text-admin-text mb-1">Ось возраста ступеней</div>
            <div class="text-[11px] text-admin-text-muted mb-1">
                Текущая настройка RecordAgeAxis: <span class="text-admin-text">${esc(axisLabel)}</span>.
                Проверено ступеней: ${fmtN(q.ageAxisChecked)}.
            </div>
            <div class="text-[12px] text-admin-text">
                Различают ось: <span class="font-semibold">${fmtN(decisive)}</span>
                → календарная <span class="font-semibold">${fmtN(q.ageAxisCalendarOnly)}</span>
                · сезонная <span class="font-semibold">${fmtN(q.ageAxisSeasonOnly)}</span>
            </div>
            <div class="text-[11px] text-admin-text-muted">
                Обе оси совпали (заплыв янв–авг): ${fmtN(q.ageAxisBoth)} ·
                ступень не сошлась вовсе: ${fmtN(q.ageAxisNone)}
            </div>
            <div class="text-[12px] mt-1 ${mismatchCls}">
                Не сходится с текущей осью: <span class="font-semibold">${fmtN(q.ageAxisMismatch)}</span>
                ${q.ageAxisMismatch > 0 ? ' — на этих записях сверка попадёт не в ту строку справочника' : ''}
            </div>
        </div>`;
    }

    async function verifyRecords() {
        recVerify = { status: 'running', text: '' };
        renderRows();
        try {
            const res = await fetch('/api/admin/records/verify', {
                method: 'POST', credentials: 'same-origin',
                headers: { 'X-XSRF-TOKEN': _csrfToken }
            });
            const data = await res.json();
            if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
            recVerify = { status: 'done', text: `Проверено ${data.checked}: найдено ${data.found}, не найдено ${data.notFound}${data.foundWrongDate ? `, с другой датой ${data.foundWrongDate}` : ''}. Перезагрузите страницу, чтобы обновить счётчики.` };
        } catch (e) {
            recVerify = { status: 'done', text: `Ошибка: ${e.message}` };
        }
        renderRows();
    }

    async function checkRecordUpdates() {
        recCheck = { status: 'running', src: {}, total: 0 };
        REC_SOURCES.forEach(s => recCheck.src[s.key] = { state: 'wait' });
        renderRows();
        for (const s of REC_SOURCES) {
            recCheck.src[s.key] = { state: 'running' };
            renderRows();
            try {
                const form = new FormData();
                form.append('source', s.key);
                form.append('poolType', s.pool);
                const res = await fetch('/api/admin/records/fetch', {
                    method: 'POST', credentials: 'same-origin',
                    headers: { 'X-XSRF-TOKEN': _csrfToken }, body: form
                });
                const data = await res.json();
                if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
                const added = data.addedCount || 0, changed = data.changedCount || 0;
                recCheck.src[s.key] = { state: 'ok', added, changed, changes: added + changed };
                recCheck.total += added + changed;
            } catch (e) {
                recCheck.src[s.key] = { state: 'err', error: e.message };
            }
            renderRows();
        }
        recCheck.status = 'done';
        // Журнал сдвинулся — перечитываем свежесть, иначе строки покажут вчерашнее.
        recFresh = await api(`${API}/records/freshness`).catch(() => recFresh);
        renderRows();
    }

    function buildSystemItems(sys) {
        // «Почта» — из конфига процесса, Razor кладёт её в data-атрибуты #dash-system.
        const mail = document.getElementById('dash-system').dataset;
        return [
            { label: 'Почта', val: mail.emailLabel || '—', href: '/Admin/Settings#email', warn: mail.emailWarn === '1' },
            { label: 'Последний импорт', val: `${fmtDT(sys.lastImportAt)}${sys.lastImportAt ? (sys.lastImportApproved ? ' · OK' : ' · ?') : ''}`, href: '/Admin/ImportHistory', warn: false },
            { label: 'Проверка медиа-ссылок', val: fmtDT(sys.lastMediaCheckAt), href: '/Admin/Media?filter=unchecked', warn: false },
            { label: 'Discovery-скан', val: fmtDT(sys.lastDiscoverySeenAt), href: '/Admin/Competitions?filter=discovery-new', warn: false },
            { label: 'Действия audit за 7 дней', val: fmtN(sys.auditActions7d), href: '/Admin/Audit?period=7d', warn: sys.auditActions7d > 0 },
        ];
    }

    // --- Рендер: строка блока (мини-пилюли метрик) ---
    // Текстовый чип (m.text): подпись жирным + текст, без числа — «Проверено сегодня 09:14».
    // m.boxOnly — только в боксе (в панели то же сказано подробнее); m.detailOnly — только в панели.
    function renderMini(m) {
        if (m.text != null)
            return `<span class="inline-flex items-center gap-1 bg-admin-bg border border-admin-border rounded-md px-2.5 py-1 text-[11px] max-w-[340px]" title="${esc(m.title || `${m.label} ${m.text}`)}">
                <span class="font-bold whitespace-nowrap ${TONE_CLS[m.tone] || TONE_CLS.gray}">${esc(m.label)}</span>
                <span class="text-admin-text-muted truncate">${esc(m.text)}</span></span>`;
        if (m.chip || (m.v === 0 && COLLAPSE_ZERO)) {
            const cls = m.v === 0 ? 'text-admin-success border-admin-success/35' : `${toneCls(m.tone, m.v)} border-current/35`;
            const mark = m.v === 0 ? '✓ ' : '';
            return `<span class="inline-flex items-center rounded-full border px-2.5 py-0.5 text-[11px] font-semibold ${cls}">${mark}${esc(m.label)} · ${fmtN(m.v)}</span>`;
        }
        return `<span class="inline-flex items-center gap-1 bg-admin-bg border border-admin-border rounded-md px-2.5 py-1 text-[11px] whitespace-nowrap">
            <span class="font-bold text-[13px] ${toneCls(m.tone, m.v)}">${fmtN(m.v)}</span>
            <span class="text-admin-text-muted">${esc(m.label)}</span></span>`;
    }

    function renderRow(b, isSelected) {
        const rowCls = isSelected
            ? 'bg-[#20242e] border-admin-accent'
            : 'bg-admin-surface border-admin-border hover:border-admin-accent/50';
        return `<div data-key="${b.key}" draggable="false"
                class="flex items-center gap-3.5 rounded-lg border px-4 py-3 cursor-pointer transition-colors ${rowCls}">
            <span draggable="true" data-drag-handle="1" title="Перетащить — изменить порядок; первый блок открывает детали автоматически"
                  class="cursor-grab text-admin-text-muted/70 hover:text-admin-accent select-none px-0.5 flex-shrink-0 text-[15px] leading-none">⠿</span>
            <div class="w-[190px] flex-shrink-0">
                <div class="text-admin-text text-[13px] font-semibold">${esc(b.title)}</div>
                <div class="text-admin-text text-xl font-bold mt-0.5">${b.heroValue}</div>
            </div>
            ${b.rowHtml != null ? `<div class="flex-1 min-w-0 flex flex-col gap-1.5">${b.rowHtml}</div>` : `<div class="flex-1 flex flex-wrap gap-1.5 items-center min-w-0">${b.metrics.filter(m => !m.detailOnly).map(renderMini).join('')}${b.rowNote ? `<span class="text-[11px] text-admin-text-muted">${esc(b.rowNote)}</span>` : ''}</div>`}
            <div class="text-admin-text-muted/60 text-sm flex-shrink-0">›</div>
        </div>`;
    }

    // Последние смены клуба в карточках пловцов (журнал Sys_SwimmerClubChanges, Р95): автоматика
    // меняет клуб сама при импорте — здесь её видно, а откатить можно на /Admin/Swimmers.
    function renderClubChanges(list) {
        if (!list.length) return '';
        const src = { import: 'импорт', cli: 'догон', admin: 'руками', loglig: 'loglig' };
        const rows = list.map(c => `
            <div class="flex items-baseline gap-2 py-1 px-2 text-[12px]">
                <a href="/swimmers/${c.swimmerId}" target="_blank" rel="noopener" dir="rtl" class="text-admin-text hover:underline">${esc(c.swimmerName)}</a>
                <span class="text-admin-text-muted">#${c.swimmerId}</span>
                <span class="flex-1 min-w-0 truncate text-admin-text-muted" dir="auto">${esc(c.fromClubName ?? '—')} → <span class="text-admin-text">${esc(c.toClubName ?? '—')}</span></span>
                <span class="text-admin-text-muted/70 text-[11px] whitespace-nowrap">${esc(src[c.source] ?? c.source)} · ${fmtDT(c.changedAt)}</span>
            </div>`).join('');
        return `<div class="mt-3 text-admin-text-muted/70 text-[11px] uppercase tracking-wide px-2">Club changes, 7 days</div>${rows}
            <a href="/Admin/Swimmers?filter=club-changes" class="block px-2 mt-1 text-admin-accent text-[11px] no-underline hover:underline">весь журнал →</a>`;
    }

    // Ждущие кандидаты на смену клуба (Р98): правило дало новый клуб, но loglig его не подтвердил.
    // Порядок причин — от «решает человек» к «подождать».
    const CLUB_VERDICTS = [
        ['archive', 'loglig: archive', 'ארכיון איגוד — пловец снят с регистрации; решает человек (руками + закрепление)'],
        ['other', 'loglig: другой клуб', 'на loglig третий клуб или незнакомое название — часто дубль клуба'],
        ['no-loglig-id', 'нет loglig-id', 'сверять не с чем — привязать loglig-id или решить руками'],
        ['old', 'loglig = старый клуб', 'федерация ещё не перевела — перепроверка раз в сутки'],
        ['unavailable', 'loglig не открылся', 'повтор при следующем прогоне'],
        ['unchecked', 'ещё не сверяли', 'ждут фоновой сверки (/Admin/Jobs)'],
    ];

    function clubPendingSub(p) {
        if (!p || !p.total) return 'смена клуба ждёт подтверждения loglig';
        return CLUB_VERDICTS.filter(([k]) => p.byVerdict[k]).map(([k, label]) => `${label} ${p.byVerdict[k]}`).join(' · ');
    }

    function renderClubCandidates(p) {
        if (!p || !p.total) return '';
        const groups = CLUB_VERDICTS.filter(([k]) => p.byVerdict[k]).map(([k, label, hint]) => {
            const items = p.items.filter(c => (c.verdict ?? 'unchecked') === k);
            const rows = items.map(c => `
                <div class="flex items-baseline gap-2 py-0.5 px-2 text-[12px]">
                    <a href="/Admin/Swimmers?club=${c.swimmerId}" dir="rtl" class="text-admin-text hover:underline">${esc(c.swimmerName)}</a>
                    <span class="text-admin-text-muted">#${c.swimmerId}</span>
                    <span class="flex-1 min-w-0 truncate text-admin-text-muted" dir="auto">${esc(c.fromClubName ?? '—')} → <span class="text-admin-text">${esc(c.toClubName)}</span>${c.logligClubName ? ` · loglig: ${esc(c.logligClubName)}` : ''}</span>
                    <span class="text-admin-text-muted/70 text-[11px] whitespace-nowrap">${esc(c.lastSwimDate)}</span>
                </div>`).join('');
            const more = p.byVerdict[k] > items.length ? `<div class="px-2 text-[11px] text-admin-text-muted/70">… ещё ${fmtN(p.byVerdict[k] - items.length)}</div>` : '';
            return `<div class="mt-2 px-2 text-[12px] text-admin-text">${esc(label)} <span class="text-admin-text-muted">${fmtN(p.byVerdict[k])} — ${esc(hint)}</span></div>${rows}${more}`;
        }).join('');
        return `<div class="mt-3 text-admin-text-muted/70 text-[11px] uppercase tracking-wide px-2">Club changes pending — ждут loglig</div>${groups}
            <a href="/Admin/Swimmers?filter=club-changes" class="block px-2 mt-1 text-admin-accent text-[11px] no-underline hover:underline">все ждущие →</a>`;
    }

    // Пловцы с флагом «клуб по мастерс-стартам» (Р109), у которых есть обычные старты за другой клуб:
    // карточка держит мастерс-клуб, обычные старты её не двигают. Снять флаг — /Admin/Swimmers.
    function renderClubFromMasters(m) {
        if (!m || !m.mixed) return '';
        const rows = m.items.map(c => `
            <div class="flex items-baseline gap-2 py-0.5 px-2 text-[12px]">
                <a href="/Admin/Swimmers?club=${c.swimmerId}" dir="rtl" class="text-admin-text hover:underline">${esc(c.swimmerName)}</a>
                <span class="text-admin-text-muted">#${c.swimmerId}</span>
                <span class="flex-1 min-w-0 truncate text-admin-text-muted" dir="auto"><span class="text-admin-text">${esc(c.clubName ?? '—')}</span> · обычные старты: ${esc(c.otherClubs.join(', '))}</span>
            </div>`).join('');
        const more = m.mixed > m.items.length ? `<div class="px-2 text-[11px] text-admin-text-muted/70">… ещё ${fmtN(m.mixed - m.items.length)}</div>` : '';
        return `<div class="mt-3 text-admin-text-muted/70 text-[11px] uppercase tracking-wide px-2">Club from masters — мастерс-клуб в карточке, обычные старты за другой (${fmtN(m.mixed)} из ${fmtN(m.flagged)})</div>${rows}${more}`;
    }

    function renderDetailRow(m) {
        return `<a href="${m.href}" class="flex items-baseline gap-3 py-2.5 px-2 border-b border-admin-border/70 rounded-md hover:bg-admin-surface-hover no-underline">
            <span class="w-14 text-right text-[17px] font-bold ${toneCls(m.tone, m.v)}">${fmtN(m.v)}</span>
            <span class="flex-1 min-w-0"><span class="text-admin-text text-[13px]">${esc(m.label)}</span>${m.sub ? `<span class="text-admin-text-muted/70 text-[11px]"> — ${esc(m.sub)}</span>` : ''}</span>
            <span class="text-admin-accent text-[11px] whitespace-nowrap">${m.href.replace(/^\/Admin/, '')} →</span>
        </a>`;
    }

    function renderDashDetail(b) {
        document.getElementById('dash-detail').innerHTML = `
            <a href="${b.href}" class="text-white text-base font-semibold no-underline hover:text-admin-accent">${esc(b.title)}</a>
            <a href="${b.href}" class="block text-admin-accent text-xs mt-0.5 hover:text-[#81d4fa] no-underline">${b.href} →</a>
            <div class="flex items-baseline gap-2.5 mt-3.5 mb-1">
                <span class="text-admin-text text-[34px] font-bold leading-none">${b.heroValue}</span>
                <span class="text-admin-text-muted text-xs">${esc(b.heroSubs)}</span>
            </div>
            ${b.detailHtml != null ? b.detailHtml : `<div class="flex flex-col mt-3">${b.metrics.filter(m => !m.boxOnly).map(renderDetailRow).join('')}</div>
            ${b.extraDetailHtml || ''}
            <div class="mt-4 border border-dashed border-[#3a3f4c] rounded-lg h-[100px] flex items-center justify-center text-admin-text-muted/70 font-mono text-[11px]">тренд метрики по снапшотам — v2</div>`}`;
    }

    function renderSystem(s) {
        document.getElementById('dash-system').innerHTML = buildSystemItems(s).map(i =>
            `<a href="${i.href}" class="no-underline hover:text-admin-text-muted">${esc(i.label)}: <span class="${i.warn ? 'text-admin-warning' : 'text-admin-text-muted'}">${esc(i.val)}</span></a>`
        ).join('');
    }

    // --- Порядок блоков (localStorage) ---
    function loadOrder(keys) {
        let order;
        try { order = JSON.parse(localStorage.getItem(ORDER_KEY) || 'null'); } catch { order = null; }
        if (!Array.isArray(order)) order = [];
        // оставляем только реально существующие ключи, сохраняя сохранённый порядок
        order = order.filter(k => keys.includes(k));
        // дописываем недостающие (новые блоки) в дефолтном порядке в конец
        keys.forEach(k => { if (!order.includes(k)) order.push(k); });
        return order;
    }
    function saveOrder(order) {
        localStorage.setItem(ORDER_KEY, JSON.stringify(order));
    }

    function renderRows() {
        const blocks = buildBlocks(dashStatus);
        const byKey = Object.fromEntries(blocks.map(b => [b.key, b]));
        if (!dashOrder) dashOrder = loadOrder(blocks.map(b => b.key));
        if (dashSelected == null) dashSelected = dashOrder[0];

        const rowsHtml = dashOrder.map(k => renderRow(byKey[k], k === dashSelected)).join('');
        document.getElementById('dash-rows').innerHTML = rowsHtml;
        renderDashDetail(byKey[dashSelected] || blocks[0]);
        renderSystem(dashStatus.system);
        wireRowEvents(byKey);
    }

    function wireRowEvents(byKey) {
        const container = document.getElementById('dash-rows');
        container.querySelectorAll('[data-key]').forEach(row => {
            const key = row.dataset.key;
            row.addEventListener('click', (e) => {
                if (e.target.closest('[data-drag-handle]')) return;
                // Квадратик «карты служб»: выбираем блок Jobs и подсвечиваем строку службы в панели.
                const tile = e.target.closest('[data-job-key]');
                if (tile) dashJobKey = dashJobKey === tile.dataset.jobKey ? null : tile.dataset.jobKey;
                dashSelected = key;
                renderRows();
                if (tile && dashJobKey)
                    document.querySelector('#dash-detail [data-job-row].ring-1')?.scrollIntoView({ block: 'nearest' });
            });
            row.addEventListener('dragover', (e) => e.preventDefault());
            row.addEventListener('drop', (e) => {
                e.preventDefault();
                if (dashDrag == null || dashDrag === key) return;
                const from = dashOrder.indexOf(dashDrag);
                const to = dashOrder.indexOf(key);
                if (from < 0 || to < 0) return;
                const order = [...dashOrder];
                const [moved] = order.splice(from, 1);
                order.splice(to, 0, moved);
                dashOrder = order;
                dashSelected = order[0]; // первый блок после drag открывает свои детали
                saveOrder(dashOrder);
                dashDrag = null;
                renderRows();
            });
            const handle = row.querySelector('[data-drag-handle]');
            handle.addEventListener('dragstart', (e) => {
                dashDrag = key;
                e.dataTransfer.effectAllowed = 'move';
            });
            handle.addEventListener('dragend', () => { dashDrag = null; });
        });
    }

    async function loadStatus() {
        // App Insights — ОТДЕЛЬНО от Promise.all: ответ идёт до 15 с (таймаут Azure) и не должен
        // задерживать остальные блоки. Блок сначала рисуется как «Загрузка…», по ответу — перерисовка.
        loadAppInsights();
        loadApiProtection(); // тоже Log Analytics — так же отдельно
        // Сводка кэша — своим запросом: сбой её не роняет остальные блоки.
        [dashStatus, dashCache, dashJobs, recFresh, dashLoglig, recWaiting, dashSourceDocs] = await Promise.all([
            api(`${API}/dashboard/status`),
            api(`${API}/cache/summary`).catch(() => null),
            api(`${API}/jobs/monitor`).catch(() => null),
            api(`${API}/records/freshness`).catch(() => null),
            api(`${API}/dashboard/loglig`).catch(() => null),
            api(`${API}/records/countries/waiting-status`).catch(() => null),
            api(`${API}/dashboard/source-docs`).catch(() => null),
        ]);
        renderRows();
    }

    async function loadAppInsights() {
        dashAi = await api(`${API}/appinsights/summary`).catch(() => null);
        if (dashStatus) renderRows(); // если основной запрос ещё идёт — блок возьмёт готовое при его отрисовке
    }

    async function loadApiProtection() {
        dashAp = await api(`${API}/apiprotection/overview?range=24h`).catch(() => null);
        if (dashStatus) renderRows();
    }

    async function reloadCache() {
        dashCache = await api(`${API}/cache/summary`).catch(() => dashCache);
        renderRows();
    }

    // Кнопка живёт внутри перерисовываемой панели — слушаем контейнер (делегирование).
    document.getElementById('dash-detail').addEventListener('click', async (e) => {
        if (e.target.closest('#btn-check-records') && recCheck.status !== 'running')
            checkRecordUpdates();
        if (e.target.closest('#btn-verify-records') && recVerify.status !== 'running')
            verifyRecords();
        const reset = e.target.closest('#btn-cache-reset-all, #btn-cache-reset-clubs');
        if (reset && !reset.disabled) {
            reset.disabled = true;
            if (await adminCacheReset(reset.id === 'btn-cache-reset-all' ? 'all' : 'clubs')) await reloadCache();
            else reset.disabled = false;
        }
    });

    // --- Filters ---
    function getFiltered() {
        const q     = document.getElementById('uf-search').value.toLowerCase().trim();
        const role  = document.getElementById('uf-role').value;
        const stat  = document.getElementById('uf-status').value;
        return allUsers.filter(u => {
            if (q && !u.displayName.toLowerCase().includes(q) && !u.email.toLowerCase().includes(q)) return false;
            if (role && !u.roles.includes(role)) return false;
            if (stat === '1' && !u.isActive) return false;
            if (stat === '0' && u.isActive)  return false;
            return true;
        });
    }

    function applyFilters() {
        const filtered = getFiltered();
        const cnt = document.getElementById('uf-count');
        cnt.textContent = filtered.length !== allUsers.length
            ? `${filtered.length} из ${allUsers.length}`
            : `${allUsers.length} польз.`;
        renderTable(filtered);
    }

    function populateRoleFilter() {
        const sel = document.getElementById('uf-role');
        // remove old dynamic options
        while (sel.options.length > 1) sel.remove(1);
        allRoles.forEach(r => {
            const opt = document.createElement('option');
            opt.value = r.name; opt.textContent = r.name;
            sel.appendChild(opt);
        });
    }

    function populateUserDatalist() {
        const dl = document.getElementById('dl-users');
        const vals = [...new Set([
            ...allUsers.map(u => u.displayName),
            ...allUsers.map(u => u.email)
        ])].sort();
        dl.innerHTML = vals.map(v => `<option value="${esc(v)}"></option>`).join('');
    }

    // --- Table ---
    function renderTable(users) {
        document.getElementById('users-body').innerHTML = users.map(u => {
            const sel = u.id === selectedUserId;
            const rolesHtml = u.roles.map(roleBadge).join(' ') || '<span class="text-[#546e7a] text-xs">—</span>';
            const statusHtml = u.isActive
                ? '<span class="text-[#66bb6a] text-xs font-semibold">Active</span>'
                : '<span class="inline-block py-0.5 px-2 rounded text-xs font-semibold bg-[#546e7a] text-[#cfd8dc]">Inactive</span>';
            const avatarHtml = u.avatarUrl
                ? `<img class="w-6 h-6 rounded-full align-middle mr-1.5 inline-block" src="${esc(u.avatarUrl)}" alt="">`
                : '';

            const missingRoles = allRoles.filter(r => !u.roles.includes(r.name));
            const addBtns = missingRoles.map(r =>
                `<button class="py-0.5 px-2 rounded text-xs text-white bg-[#66bb6a] hover:opacity-80 transition-opacity"
                    onclick="event.stopPropagation();addRole(${u.id},${r.id})">+ ${esc(r.name)}</button>`
            ).join('');
            const removeBtns = u.roles.map(rName => {
                const role = allRoles.find(r => r.name === rName);
                return role
                    ? `<button class="py-0.5 px-2 rounded text-xs text-white bg-[#ef5350] hover:opacity-80 transition-opacity"
                           onclick="event.stopPropagation();removeRole(${u.id},${role.id})">&minus; ${esc(rName)}</button>`
                    : '';
            }).join('');
            const toggleBtn = `<button class="py-0.5 px-2 rounded text-xs text-white bg-[#ffa726] hover:opacity-80 transition-opacity"
                onclick="event.stopPropagation();toggleActive(${u.id},${!u.isActive})">${u.isActive ? 'Disable' : 'Enable'}</button>`;

            const rowCls = sel
                ? 'border-b border-white/[.08] cursor-pointer bg-[rgba(79,195,247,0.1)]'
                : 'border-b border-white/[.08] cursor-pointer hover:bg-white/[.04] transition-colors';

            return `<tr class="${rowCls}" data-uid="${u.id}" onclick="openDetail(${u.id})">
                <td class="py-2.5 px-3 text-sm">${avatarHtml}${esc(u.displayName)}</td>
                <td class="py-2.5 px-3 text-sm text-[#90a4ae]">${esc(u.email)}</td>
                <td class="py-2.5 px-3 text-sm">${rolesHtml}</td>
                <td class="py-2.5 px-3 text-sm">${statusHtml}</td>
                <td class="py-2.5 px-3 text-sm text-[#546e7a]">${fmtDate(u.createdAt)}</td>
                <td class="py-2.5 px-3 text-sm"><div class="flex gap-1 flex-wrap">${addBtns}${removeBtns}${toggleBtn}</div></td>
            </tr>`;
        }).join('');
    }

    // --- Actions ---
    window.addRole = async function (userId, roleId) {
        await api(`${API}/users/${userId}/roles/${roleId}`, { method: 'POST' });
        toast('Role added');
        await refreshUsers();
    };
    window.removeRole = async function (userId, roleId) {
        await api(`${API}/users/${userId}/roles/${roleId}`, { method: 'DELETE' });
        toast('Role removed');
        await refreshUsers();
    };
    window.toggleActive = async function (userId, isActive) {
        await api(`${API}/users/${userId}/active`, {
            method: 'PATCH',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ isActive })
        });
        toast(isActive ? 'User activated' : 'User deactivated');
        await refreshUsers();
    };

    async function refreshUsers() {
        allUsers = await api(`${API}/users`);
        populateUserDatalist();
        applyFilters();
        if (selectedUserId !== null) openDetail(selectedUserId);
    }

    // --- Detail panel ---
    window.openDetail = async function (userId) {
        selectedUserId = userId;
        // Re-render table to update highlight (filters keep current selection)
        const filtered = getFiltered();
        renderTable(filtered);

        const panel = document.getElementById('user-detail-panel');
        panel.classList.remove('hidden');
        panel.innerHTML = `<div class="bg-white/[.05] rounded-lg p-6 text-center text-[#90a4ae] text-sm">${adminWaitHtml('Загрузка…')}</div>`;

        try {
            // «My profile» — отдельной ручкой и необязательно: не загрузился — карточка без блока.
            const [d, profile] = await Promise.all([
                api(`${API}/users/${userId}/details`),
                api(`${API}/users/${userId}/profile-setup`).catch(() => null),
            ]);
            renderDetail(d, profile);
        } catch (e) {
            panel.innerHTML = `<div class="bg-white/[.05] rounded-lg p-4 text-[#ef5350] text-sm">Ошибка: ${esc(e.message)}</div>`;
        }
    };

    window.closeDetail = function () {
        selectedUserId = null;
        document.getElementById('user-detail-panel').classList.add('hidden');
        applyFilters(); // re-render to remove highlight
    };

    /**
     * Блок «Профиль»: насколько человек заполнил My profile (/setup-profile) — шаги Me / клуб /
     * группа / семья (семья — только у отметивших «родитель»), анкета ролей и Dismiss. Данные —
     * GET /api/admin/users/{id}/profile-setup (только чтение). Уровень = сделанные/всего, как в меню.
     */
    function renderProfileSetup(p) {
        if (!p) return '';
        const pct = p.total > 0 ? Math.round(100 * p.done / p.total) : 0;
        const levelColor = p.complete ? '#66bb6a' : p.done > 0 ? '#ffa726' : '#ef5350';
        const STEP = { me: 'Это я', club: 'Клуб', group: 'Группа', family: 'Семья' };
        const rows = (p.steps || []).map(s => {
            const value = s.done
                ? esc(s.targetName || '—') + (s.status === 'pending' ? ' <span class="text-[#ffa726]">(заявка)</span>' : '')
                : s.skipped ? '<span class="text-[#546e7a]">пропущен</span>' : '<span class="text-[#546e7a]">—</span>';
            const mark = s.done
                ? '<span class="text-[#66bb6a] ml-1">✓</span>'
                : s.skipped ? '<span class="text-[#546e7a] ml-1">–</span>' : '<span class="text-[#ef5350] ml-1">✗</span>';
            return `<div class="flex items-center gap-2 text-xs py-1 border-b border-white/5">
                <span class="text-[#90a4ae] w-14 flex-shrink-0">${STEP[s.key] || esc(s.key)}</span>
                <span class="flex-1 truncate">${value}</span>${mark}
            </div>`;
        }).join('');
        const sv = p.survey || {};
        const picked = [sv.swimmer && 'пловец', sv.parent && 'родитель', sv.coach && 'тренер', sv.watcher && 'смотрит']
            .filter(Boolean).join(', ');
        const survey = sv.answeredAt
            ? `${esc(picked || 'ничего не выбрал')} <span class="text-[#546e7a]">· ${fmtDate(sv.answeredAt)}</span>`
            : '<span class="text-[#546e7a]">не отвечал</span>';
        return `
            <div class="mb-4">
                <div class="text-xs uppercase text-[#546e7a] font-semibold mb-1.5 tracking-wide">
                    Профиль <span class="normal-case font-normal" style="color:${levelColor}">${p.done} / ${p.total}</span>
                    ${p.dismissed ? '<span class="text-[#546e7a] normal-case font-normal">· скрыл пункт</span>' : ''}
                </div>
                <div class="mb-1.5" style="height:4px;border-radius:2px;background:rgba(255,255,255,.1)">
                    <div style="height:4px;border-radius:2px;width:${pct}%;background:${levelColor}"></div>
                </div>
                ${rows}
                <div class="flex items-center gap-2 text-xs py-1">
                    <span class="text-[#90a4ae] w-14 flex-shrink-0">Анкета</span>
                    <span class="flex-1 truncate">${survey}</span>
                </div>
            </div>`;
    }

    function renderDetail(d, profile) {
        const missingRoles = allRoles.filter(r => !d.roles.includes(r.name));
        const addBtns = missingRoles.map(r =>
            `<button class="py-0.5 px-2 rounded text-xs text-white bg-[#66bb6a] hover:opacity-80 transition-opacity"
                onclick="addRole(${d.id},${r.id})">+ ${esc(r.name)}</button>`
        ).join('');
        const removeBtns = d.roles.map(rName => {
            const role = allRoles.find(r => r.name === rName);
            return role
                ? `<button class="py-0.5 px-2 rounded text-xs text-white bg-[#ef5350] hover:opacity-80 transition-opacity"
                       onclick="removeRole(${d.id},${role.id})">&minus; ${esc(rName)}</button>`
                : '';
        }).join('');

        // Auth methods
        let authLines = '';
        d.externalLogins.forEach(e => {
            const verified = e.emailVerified
                ? '<span class="text-[#66bb6a] ml-1">✓</span>'
                : '<span class="text-[#ffa726] ml-1">?</span>';
            authLines += `<div class="flex items-center gap-2 text-xs py-1 border-b border-white/5">
                <span class="text-[#4fc3f7] font-semibold w-14 flex-shrink-0">${esc(e.provider)}</span>
                <span class="text-[#90a4ae] flex-1 truncate" title="${esc(e.email||'')}">${esc(e.email || '—')}</span>
                ${verified}
            </div>`;
        });
        if (d.hasLocalPassword) {
            const emailStatus = d.localEmailConfirmed
                ? '<span class="text-[#66bb6a]">подтверждён</span>'
                : '<span class="text-[#ffa726]">не подтверждён</span>';
            const failBadge = d.localFailedLoginCount > 0
                ? `<span class="text-[#ef5350] ml-1">${d.localFailedLoginCount}✗</span>` : '';
            const lockout = d.localLockoutEnd && new Date(d.localLockoutEnd) > new Date()
                ? `<div class="text-xs text-[#ef5350] mt-0.5">🔒 до ${fmtDateTime(d.localLockoutEnd)}</div>` : '';
            authLines += `<div class="text-xs py-1 border-b border-white/5">
                <span class="text-[#ce93d8] font-semibold">Local</span>
                <span class="text-[#90a4ae] ml-2">email: ${emailStatus}${failBadge}</span>
                ${lockout}
            </div>`;
        }
        if (!authLines) authLines = '<div class="text-xs text-[#546e7a]">Нет привязок</div>';

        // Login history
        let historyHtml = '';
        if (d.loginHistory.length > 0) {
            historyHtml = d.loginHistory.map(h => `
                <div class="flex items-center gap-2 text-xs py-0.5 border-b border-white/5">
                    <span class="text-[#4fc3f7] w-14 flex-shrink-0">${esc(h.provider)}</span>
                    <span class="text-[#546e7a] flex-1 truncate" title="${esc(h.ipAddress||'')}">${esc(h.ipAddress || '—')}</span>
                    <span class="text-[#90a4ae] whitespace-nowrap">${fmtDateTime(h.loginAt)}</span>
                </div>`).join('');
        } else {
            historyHtml = '<div class="text-xs text-[#546e7a]">История пуста</div>';
        }

        const avatarHtml = d.avatarUrl
            ? `<img src="${esc(d.avatarUrl)}" class="w-10 h-10 rounded-full flex-shrink-0" alt="">`
            : `<div class="w-10 h-10 rounded-full bg-white/10 flex items-center justify-center text-lg flex-shrink-0">👤</div>`;

        document.getElementById('user-detail-panel').innerHTML = `
        <div class="bg-white/[.05] rounded-lg p-4 text-sm">

            <!-- Header -->
            <div class="flex justify-between items-start mb-3">
                <div class="flex items-center gap-2.5 min-w-0">
                    ${avatarHtml}
                    <div class="min-w-0">
                        <div class="font-semibold leading-tight truncate">${esc(d.displayName)}</div>
                        <div class="text-xs text-[#90a4ae] truncate">${esc(d.email)}</div>
                    </div>
                </div>
                <button onclick="closeDetail()" class="text-[#546e7a] hover:text-white text-base leading-none flex-shrink-0 ml-2 mt-0.5" title="Закрыть">✕</button>
            </div>

            <!-- Meta -->
            <div class="flex gap-x-3 gap-y-0.5 items-center mb-4 text-xs flex-wrap">
                ${d.isActive
                    ? '<span class="text-[#66bb6a] font-semibold">● Active</span>'
                    : '<span class="text-[#ef5350] font-semibold">● Inactive</span>'}
                <span class="text-[#546e7a]">с ${fmtDate(d.createdAt)}</span>
                ${d.updatedAt ? `<span class="text-[#546e7a]">· обн. ${fmtDate(d.updatedAt)}</span>` : ''}
                ${d.swimmerId ? `<span class="text-[#90a4ae]">· 🏊 #${d.swimmerId}</span>` : ''}
            </div>

            <!-- Roles -->
            <div class="mb-4">
                <div class="text-xs uppercase text-[#546e7a] font-semibold mb-1.5 tracking-wide">Роли</div>
                <div class="flex gap-1 flex-wrap mb-1.5">
                    ${d.roles.map(roleBadge).join(' ') || '<span class="text-[#546e7a] text-xs">Нет</span>'}
                </div>
                <div class="flex gap-1 flex-wrap">${addBtns}${removeBtns}</div>
            </div>

            ${renderProfileSetup(profile)}

            <!-- Auth -->
            <div class="mb-4">
                <div class="text-xs uppercase text-[#546e7a] font-semibold mb-1.5 tracking-wide">Auth</div>
                ${authLines}
            </div>

            ${d.linkedSwimmerName ? `
            <div class="mb-4">
                <div class="text-xs uppercase text-[#546e7a] font-semibold mb-1.5 tracking-wide">Спортсмен</div>
                <div class="text-sm">${esc(d.linkedSwimmerName)}</div>
            </div>` : ''}

            <!-- Login history -->
            <div class="mb-4">
                <div class="text-xs uppercase text-[#546e7a] font-semibold mb-1.5 tracking-wide">
                    История входов
                    ${d.loginHistory.length > 0 ? `<span class="text-[#546e7a] normal-case font-normal">(${d.loginHistory.length})</span>` : ''}
                </div>
                ${historyHtml}
            </div>

            <!-- Actions -->
            <div class="border-t border-white/10 pt-3">
                <button onclick="toggleActive(${d.id},${!d.isActive})"
                    class="py-1 px-3 rounded text-xs text-white cursor-pointer border-none transition-opacity hover:opacity-80 ${d.isActive ? 'bg-[#ef5350]' : 'bg-[#66bb6a]'}">
                    ${d.isActive ? 'Деактивировать' : 'Активировать'}
                </button>
            </div>
        </div>`;
    }

    // --- Tabs ---
    document.querySelectorAll('.tab-btn').forEach(btn => {
        btn.addEventListener('click', () => {
            document.querySelectorAll('.tab-btn').forEach(b => b.classList.remove('active'));
            document.querySelectorAll('.tab-content').forEach(c => c.classList.remove('active'));
            btn.classList.add('active');
            document.getElementById('tab-' + btn.dataset.tab).classList.add('active');
        });
    });

    // --- Filter listeners ---
    ['uf-search', 'uf-role', 'uf-status'].forEach(id =>
        document.getElementById(id).addEventListener('input', applyFilters)
    );

    // --- Init ---
    try {
        // Deep-link с дашборда: ?filter=deactivated — вкладка Users с фильтром Inactive.
        if (new URLSearchParams(location.search).get('filter') === 'deactivated')
            document.getElementById('uf-status').value = '0';
        [allRoles] = await Promise.all([api(`${API}/roles`), loadStatus()]);
        populateRoleFilter();
        allUsers = await api(`${API}/users`);
        populateUserDatalist();
        applyFilters();
    } catch (e) {
        console.error('Admin init failed', e);
    }
})();
