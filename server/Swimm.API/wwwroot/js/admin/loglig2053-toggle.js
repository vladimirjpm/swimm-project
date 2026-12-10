// Переключатель loglig.com:2053 в красной полосе ProdAdmin (_Loglig2053Toggle.cshtml, 10.12.2026).
// Ставит оба ключа сразу и перечитывает страницу — подписи «пропущено — :2053 выключен» на ней
// считаются сервером. Подтверждение обязательно: это прод.
(() => {
    const btn = document.getElementById('loglig2053-toggle');
    if (!btn) return;
    const KEYS = ['Loglig2053ManualEnabled', 'Loglig2053JobsEnabled'];
    btn.addEventListener('click', async () => {
        const on = btn.dataset.turnOn === 'true';
        const ok = await adminConfirm({
            title: on ? 'Включить loglig.com:2053?' : 'Выключить loglig.com:2053?',
            message: on
                ? 'Кнопки админки и фоновые службы снова пойдут на loglig.com:2053. Если loglig вернёт 429, этот адрес сам встанет на паузу.'
                : 'Кнопки и службы перестанут ходить на loglig.com:2053: забор откажет с текстом «пропущено — :2053 выключен», импорт пометит соревнования «без :2053».',
            confirmText: on ? 'Включить' : 'Выключить',
            danger: !on,
        });
        if (!ok) return;
        btn.disabled = true;
        try {
            for (const key of KEYS) {
                await api(`/api/admin/settings/${key}`, {
                    method: 'PUT',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ value: on ? 'true' : 'false' }),
                });
            }
            location.reload();
        } catch (e) {
            btn.disabled = false;
            toast(`loglig :2053: не сохранилось — ${e.message}`, 7000);
        }
    });
})();
