// /Admin/Jobs — попап «Подробно» блока loglig (решение Влада 11.12.2026). Внутри — прежний блок страницы
// целиком: уровень обращений, старты окна start-list, темп запросов, статистика, прогноз, ночная очередь.
// Разметка секций лежит в попапе с теми же id, их скрипты (jobs-loglig-level/-pace/-night.js) не менялись.
// Не <dialog>.showModal(): модальный диалог уходит в верхний слой и делает остальную страницу инертной,
// а попап справки «ⓘ» (admin-notes.js) живёт в <body> — под диалогом он был бы не виден и не нажимался.
// Адрес: #loglig открывает попап; якорь секции (#jobs-loglig-stats и т.п.) — открывает и прокручивает к ней.
(function () {
    const pop = document.getElementById('jobs-loglig-pop');
    const box = document.getElementById('jobs-loglig-pop-box');
    const body = document.getElementById('jobs-loglig-pop-body');
    if (!pop || !box || !body) return;

    const HASH = '#loglig';
    let opener = null;
    let ownHash = false; // хеш в адресе поставлен попапом (или привёл в него) — при закрытии убрать

    function setHash(hash) {
        history.replaceState(null, '', `${location.pathname}${location.search}${hash || ''}`);
    }

    function open(from) {
        if (!pop.hidden) return;
        // Панель службы осталась бы под затемнением и делила бы с попапом Esc и хеш адреса — закрываем её.
        const M = window.JobsMon;
        if (M.detailKey && M.detailKey()) M.closeDetail();
        opener = from || document.activeElement;
        pop.hidden = false;
        document.documentElement.classList.add('overflow-hidden'); // страница под попапом не прокручивается
        box.focus({ preventScroll: true });
        if (!ownHash) { setHash(HASH); ownHash = true; }
    }

    function close() {
        if (pop.hidden) return;
        pop.hidden = true;
        document.documentElement.classList.remove('overflow-hidden');
        if (ownHash) { setHash(''); ownHash = false; }
        if (opener && opener.isConnected && opener.focus) opener.focus({ preventScroll: true });
        opener = null;
    }

    // Секция попапа по id из якоря. Вложенные раскрывашки уровня рисует скрипт после ответа API — ждём недолго.
    function reveal(id, tries) {
        const el = document.getElementById(id);
        if (!el || !body.contains(el)) {
            if (tries > 0 && id.startsWith('jobs-loglig-level-')) setTimeout(() => reveal(id, tries - 1), 200);
            return;
        }
        // Раскрыть саму секцию и раскрывашки над ней (событие toggle запустит ленивую загрузку).
        for (let d = el; d && d !== body; d = d.parentElement) if (d.tagName === 'DETAILS') d.open = true;
        el.scrollIntoView({ block: 'start' });
    }

    function fromHash() {
        const hash = location.hash;
        if (hash === HASH) { ownHash = true; open(null); return; }
        const id = decodeURIComponent(hash.slice(1));
        if (!/^jobs-(loglig|start-list)-/.test(id)) return;
        const el = document.getElementById(id);
        if ((el && body.contains(el)) || id.startsWith('jobs-loglig-level-')) {
            ownHash = true;
            open(null);
            reveal(id, 15);
        }
    }

    document.addEventListener('click', e => {
        const btn = e.target.closest && e.target.closest('[data-loglig-pop]');
        if (btn) open(btn);
    });
    pop.addEventListener('click', e => { if (e.target.closest('[data-loglig-pop-close]')) close(); });
    // Клик по затемнению. Нажатие должно и начаться на нём: выделение текста мышью, отпущенное мимо окна, не закрывает.
    let downOnBackdrop = false;
    pop.addEventListener('pointerdown', e => { downOnBackdrop = e.target === pop; });
    pop.addEventListener('click', e => { if (e.target === pop && downOnBackdrop) close(); });
    // Esc: справку «ⓘ» закрывает её собственный обработчик раньше (capture + stopImmediatePropagation).
    document.addEventListener('keydown', e => {
        if (e.key !== 'Escape' || pop.hidden || e.defaultPrevented) return;
        e.preventDefault();
        close();
    });
    window.addEventListener('hashchange', fromHash);

    window.JobsMon.logligPop = { open, close };
    fromHash();
})();
