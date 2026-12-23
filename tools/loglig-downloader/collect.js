// Что качать со страницы соревнования loglig (AthleticsDisciplines/<id>). Чистая функция: на входе — адреса
// ссылок, уже стоящих на открытой странице, на выходе — список файлов. Сама в сеть не ходит.
// Работает и как скрипт страницы (globalThis.LogligCollect), и в node (тест test/collect.test.mjs).
(function (root) {
  'use strict';

  // Группы в порядке скачивания. on — включена ли по умолчанию.
  const GROUPS = [
    { key: 'res', label: 'PDF результатов (Res)', on: true },
    { key: 'takanon', label: 'Таканон', on: true },
    { key: 'sl', label: 'Стартлист всех дней (SL)', on: true },
    { key: 'splits', label: 'Промежуточные по дисциплинам (PDF)', on: true },
    { key: 'results', label: 'Страницы результатов по категориям (HTML)', on: false },
    { key: 'heats', label: 'Страницы результатов по заплывам (HTML)', on: false },
    { key: 'startlists', label: 'Стартлисты дисциплин (HTML)', on: false },
  ];

  const ALL_DAYS = 'הכל'; // значение «все дни» в списке дат кнопки SL
  const PAGES_FOLDER = 'ISR/_pages/'; // InboxPageRules.Folder

  function idFromPath(pathname) {
    const m = /\/LeagueTable\/AthleticsDisciplines\/(\d+)/i.exec(pathname || '');
    return m ? Number(m[1]) : null;
  }

  // Номера из ссылок вида <prefix><число>, по порядку страницы, без повторов.
  function idsOf(urls, prefix) {
    const rx = new RegExp('^' + prefix + '(\\d+)$', 'i');
    const seen = new Set();
    for (const u of urls) {
      const m = rx.exec(u.pathname);
      if (m) seen.add(Number(m[1]));
    }
    return [...seen];
  }

  /**
   * @param {string[]} hrefs    значения href ссылок страницы (относительные или полные)
   * @param {number}   logligId номер соревнования из адреса страницы
   * @param {string}   origin   откуда открыта страница (https://loglig.com:2053)
   * @returns {{group:string,url:string,method:string,form?:object,filename:string,via:string,expect:string,
   *            inbox:{scope:string,name:string}}[]}
   *   via: fetch — запрос со страницы (тот же сайт); background — другой адрес, со страницы не прочитать, запрос
   *   делает фоновая часть. expect: pdf — не PDF значит «файла нет»; html; any — как отдали.
   *   inbox: куда класть во «Входящих» Azure — scope comp (папка соревнования) или pages (ISR/_pages/).
   *   Имена results.pdf / takanon.pdf / start-list.pdf / event-<N>.html сайт узнаёт сам (InboxDownloadRules,
   *   InboxPageRules); имена с «_» он пропускает — так лежит то, что разбирать пока нечем.
   */
  function collect(hrefs, logligId, origin) {
    origin = origin || 'https://loglig.com:2053';
    const urls = [];
    for (const h of hrefs) {
      if (!h) continue;
      try { urls.push(new URL(h, origin)); } catch { /* не адрес — пропускаем */ }
    }
    const dir = 'loglig/' + logligId + '/';
    const items = [];
    const add = (group, url, filename, expect, inbox, extra) => items.push(Object.assign({
      group, url: url.toString(), method: 'GET', filename: dir + filename, expect, inbox,
      via: url.origin === origin ? 'fetch' : 'background',
    }, extra || {}));
    const comp = name => ({ scope: 'comp', name });

    const res = urls.find(u => /\/Leagues\/ExportSwimmingCompetitionResults$/i.test(u.pathname));
    if (res) add('res', res, 'res-' + logligId + '.pdf', 'pdf', comp('results.pdf'));

    const takanon = urls.find(u => /\/LeagueTable\/ShowLeagueDoc\/\d+$/i.test(u.pathname));
    if (takanon) {
      add('takanon', takanon, 'takanon-' + takanon.pathname.split('/').pop() + '.pdf', 'any', comp('takanon.pdf'));
    }

    const sl = urls.find(u => /\/LeagueTable\/GenerateSwimmingAllStartList$/i.test(u.pathname));
    if (sl) {
      const all = new URL(sl.toString());
      all.searchParams.set('SelectedDate', ALL_DAYS);
      add('sl', all, 'startlist-all-' + logligId + '.pdf', 'pdf', comp('start-list.pdf'));
    }

    const disciplines = idsOf(urls, '/LeagueTable/AthleticsDisciplineResults/');
    for (const d of disciplines) {
      add('splits',
        new URL('/LeagueTable/ExportSwimmingDisciplineResults?leagueId=' + logligId + '&IsSplitResults=True', origin),
        'splits-' + logligId + '-' + d + '.pdf', 'pdf', comp('_splits-' + d + '.pdf'),
        { method: 'POST', form: { DisciplineCompetitionId: String(d) } });
    }
    for (const d of disciplines) {
      add('results', new URL('/LeagueTable/AthleticsDisciplineResults/' + d + '?isModal=True&showCategories=True', origin),
        'results-' + d + '.html', 'html', { scope: 'pages', name: 'event-' + d + '.html' });
    }
    for (const d of idsOf(urls, '/LeagueTable/AthleticsDisciplineResultsByHeat/')) {
      add('heats', new URL('/LeagueTable/AthleticsDisciplineResultsByHeat/' + d + '?isModal=True', origin),
        'heats-' + d + '.html', 'html', comp('_heats-' + d + '.html'));
    }
    for (const d of idsOf(urls, '/LeagueTable/StartList/')) {
      add('startlists', new URL('/LeagueTable/StartList/' + d + '?isModal=True', origin),
        'startlist-' + d + '.html', 'html', comp('_startlist-' + d + '.html'));
    }
    return items;
  }

  /** Путь файла во «Входящих»; null — папки соревнования нет, класть некуда. */
  function inboxPath(item, compFolder) {
    if (item.inbox.scope === 'pages') return PAGES_FOLDER + item.inbox.name;
    return compFolder ? compFolder.replace(/\/?$/, '/') + item.inbox.name : null;
  }

  const api = { GROUPS, idFromPath, collect, inboxPath };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.LogligCollect = api;
})(globalThis);
