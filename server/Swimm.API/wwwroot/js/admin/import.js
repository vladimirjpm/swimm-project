// Скрипт страницы /Admin/Import (Pages/Admin/Import.cshtml). Вынесен из разметки как есть (09.10.2026):
// классический скрипт, не модуль — функции из onclick в разметке остаются глобальными.
// Tailwind-классы отсюда собирает @source в Styles/admin.css.
(function () {
    const dropZone = document.getElementById('drop-zone');
    const fileInput = document.getElementById('file-input');
    const fileName = document.getElementById('file-name');
    const btnUpload = document.getElementById('btn-upload');
    const btnClear = document.getElementById('btn-clear');
    const progress = document.getElementById('progress');
    const resultDiv = document.getElementById('result');
    const resultCard = document.getElementById('result-card');
    const resultTitle = document.getElementById('result-title');
    const resultStats = document.getElementById('result-stats');
    const resultErrors = document.getElementById('result-errors');
    const errorList = document.getElementById('error-list');
    const preview = document.getElementById('preview');
    const previewContent = document.getElementById('preview-content');
    const resultDiag = document.getElementById('result-diag');
    const diagList = document.getElementById('diag-list');

    let selectedFile = null;

    // --- Top-level tabs (Соревнования | Рекорды) ---
    const topTabCompetitions = document.getElementById('top-tab-competitions');
    const topTabRecords = document.getElementById('top-tab-records');
    const competitionsPanel = document.getElementById('competitions-panel');
    const recordsPanel = document.getElementById('records-panel');
    let recordsStatusLoaded = false;

    function setTopMode(mode) {
        const isCompetitions = mode === 'competitions';
        competitionsPanel.classList.toggle('hidden', !isCompetitions);
        recordsPanel.classList.toggle('hidden', isCompetitions);
        topTabCompetitions.classList.toggle('import-tab-active', isCompetitions);
        topTabRecords.classList.toggle('import-tab-active', !isCompetitions);
        if (!isCompetitions && !recordsStatusLoaded) {
            recordsStatusLoaded = true;
            loadRecordSourceStatus();
            loadRecordSourceFreshness();
            loadRecordSourceLinks();
            loadCountriesCount();
        }
    }
    topTabCompetitions.addEventListener('click', () => setTopMode('competitions'));
    topTabRecords.addEventListener('click', () => setTopMode('records'));

    // Deep-link с дашборда («Проверить апдейты» нашёл изменения): ?diff=records —
    // сразу открываем таб «Рекорды». Дифф тут строится заново кнопкой Fetch нужного
    // источника (дифф с дашборда — dry-run-превью, между страницами не переносится).
    if (new URLSearchParams(location.search).get('diff') === 'records')
        setTopMode('records');

    // --- Mode switcher (JSON | PDF) — источники соревнований ---
    const tabJson = document.getElementById('tab-json');
    const tabPdf = document.getElementById('tab-pdf');
    const jsonMode = document.getElementById('json-mode');
    const pdfMode = document.getElementById('pdf-mode');

    function setMode(mode) {
        const isJson = mode === 'json';
        jsonMode.classList.toggle('hidden', !isJson);
        pdfMode.classList.toggle('hidden', isJson);
        tabJson.classList.toggle('import-tab-active', isJson);
        tabPdf.classList.toggle('import-tab-active', !isJson);
        document.querySelectorAll('.import-action-json').forEach(el => el.classList.toggle('hidden', !isJson));
        document.querySelectorAll('.import-action-pdf').forEach(el => el.classList.toggle('hidden', isJson));
        resultDiv.classList.add('hidden');
        preview.classList.add('hidden');
    }
    tabJson.addEventListener('click', () => setMode('json'));
    tabPdf.addEventListener('click', () => setMode('pdf'));

    // Категории для привязки на импорте (мультиселект).
    // cache: 'no-store' — /api/categories отдаёт Cache-Control: public, max-age=300 (рассчитан
    // на публичный сайт); без этого только что добавленная категория не появлялась бы здесь,
    // пока не истечёт браузерный кэш вкладки.
    const catList = document.getElementById('cat-list');
    fetch('/api/categories', { credentials: 'same-origin', cache: 'no-store' })
        .then(r => r.ok ? r.json() : [])
        .then(cats => {
            if (!Array.isArray(cats) || cats.length === 0) { catList.textContent = 'нет категорий'; return; }
            catList.innerHTML = cats.map(c =>
                `<label class="inline-flex items-center gap-1.5 bg-white/[.05] hover:bg-white/[.09] rounded-md py-1.5 px-3 cursor-pointer">
                    <input type="checkbox" class="cat-cb" value="${esc(c.key)}"> ${esc(c.name)}
                </label>`).join('');
        })
        .catch(() => { catList.textContent = 'ошибка загрузки категорий'; });

    // Список многодневных событий для привязки дня.
    const eventSelect = document.getElementById('event-select');
    const eventNewName = document.getElementById('event-new-name');

    function fmtEventRange(e) {
        if (!e.startDate) return '';
        const s = e.startDate, en = e.endDate;
        return en && en !== s ? ` (${s} – ${en})` : ` (${s})`;
    }

    function loadEvents() {
        fetch('/api/admin/competition-events', { credentials: 'same-origin' })
            .then(r => r.ok ? r.json() : [])
            .then(events => {
                // Сносим старые option'ы событий, оставляя два служебных.
                [...eventSelect.querySelectorAll('option[data-event]')].forEach(o => o.remove());
                if (!Array.isArray(events)) return;
                events.forEach(e => {
                    const opt = document.createElement('option');
                    opt.value = String(e.id);
                    opt.dataset.event = '1';
                    opt.textContent = `${e.name}${fmtEventRange(e)} · дней: ${e.dayCount}`;
                    eventSelect.appendChild(opt);
                });
            })
            .catch(() => {});
    }
    loadEvents();

    eventSelect.addEventListener('change', () => {
        if (eventSelect.value === '__new__') {
            eventNewName.classList.remove('hidden');
            eventNewName.focus();
        } else {
            eventNewName.classList.add('hidden');
        }
    });

    // Категории и привязка к событию общие для JSON- и PDF-режима (см. shared #cat-list/#event-select).
    function getSelectedCategories() {
        return [...document.querySelectorAll('.cat-cb:checked')].map(cb => cb.value);
    }

    function getSelectedEventOptions() {
        const evVal = eventSelect.value;
        if (evVal === '__new__') {
            const name = eventNewName.value.trim();
            return name ? { newEventName: name } : {};
        }
        if (evVal) return { eventId: Number(evVal) };
        return {};
    }

    // Правила очков (Э5): пустое значение = «Авто», поле в запрос не кладём.
    function getSelectedRuleOptions() {
        const opts = {};
        const clubs = document.getElementById('rule-clubs')?.value;
        const swimmers = document.getElementById('rule-swimmers')?.value;
        if (clubs) opts.pointRuleClubsId = Number(clubs);
        if (swimmers) opts.pointRuleSwimmersId = Number(swimmers);
        return opts;
    }

    // Правило почти всегда выбирают из существующих, поэтому «Авто» — повод переспросить:
    // молча уехавший автоподбор потом всплывает расхождением очков. Не блокируем: правила
    // может ещё не быть в БД (протокол приходит раньше регламента).
    function confirmAutoRules() {
        const missing = [];
        if (!document.getElementById('rule-clubs')?.value) missing.push('«Клубные очки»');
        if (!document.getElementById('rule-swimmers')?.value) missing.push('«High Point»');
        if (missing.length === 0) return true;

        return confirm(
            `Правило ${missing.join(' и ')} не выбрано — соревнование получит автоподбор по дате и типу.

` +
            'Продолжить импорт?'
        );
    }

    function resetEventSelectAfterImport() {
        loadEvents();
        if (eventSelect.value === '__new__') {
            eventNewName.value = '';
            eventNewName.classList.add('hidden');
            eventSelect.value = '';
        }
    }

    fetch('/api/admin/clearable-tables', { credentials: 'same-origin' })
        .then(r => r.ok ? r.json() : null)
        .then(data => {
            if (data?.tables) {
                const list = data.tables.join(', ');
                const el1 = document.getElementById('danger-tables');
                const el2 = document.getElementById('confirm-tables');
                if (el1) el1.textContent = list;
                if (el2) el2.textContent = list;
            }
        })
        .catch(() => {});

    // Upsert-чекбокс: показываем в JSON-режиме всегда (нет отдельного preview-шага перед
    // загрузкой JSON, в отличие от PDF — см. docs/plans/import-upsert-plan.md, известное упрощение),
    // в PDF-режиме — только когда /parse-pdf сообщил existingCompetitionId.
    const overwriteSection = document.getElementById('overwrite-section');
    const overwriteCb = document.getElementById('overwrite-existing-cb');
    const overwriteCompName = document.getElementById('overwrite-comp-name');
    const deleteMissingBlock = document.getElementById('delete-missing-block');
    const deleteMissingCb = document.getElementById('delete-missing-cb');
    const overwriteDeleteWarning = document.getElementById('overwrite-delete-warning');
    // Данные последнего PDF-превью (competitions + existingCompetitions с ExistingResultCount) —
    // нужны, чтобы посчитать предупреждение об удалении при переключении чекбокса delete-missing.
    let lastPdfPreviewData = null;

    function getOverwriteExisting() { return overwriteCb.checked; }
    function getDeleteMissing() { return overwriteCb.checked && deleteMissingCb.checked; }

    function setOverwriteVisible(visible, compName) {
        overwriteSection.classList.toggle('hidden', !visible);
        overwriteCompName.textContent = compName ? `«${compName}»` : '';
        if (!visible) { overwriteCb.checked = false; deleteMissingCb.checked = false; }
        updateDeleteMissingVisibility();
    }

    // «Удалять результаты, которых нет в файле» видим/доступен только когда включён overwrite —
    // удаление осмысленно лишь как часть upsert-переимпорта (ImportModels.cs, DeleteMissing).
    function updateDeleteMissingVisibility() {
        const show = overwriteCb.checked;
        deleteMissingBlock.classList.toggle('hidden', !show);
        if (!show) deleteMissingCb.checked = false;
        updateOverwriteDeleteWarning();
    }

    // Gap 1 (import-upsert-plan.md) + инцидент 2026-07-20: предупреждение о массовом удалении
    // теперь показывается только когда реально включено удаление (delete-missing-cb), а не просто
    // overwrite — сам overwrite больше ничего не удаляет. Считаем по всем сматченным дням превью:
    // в БД уже есть ExistingResultCount, в файле — resultCount дня.
    function updateOverwriteDeleteWarning() {
        if (!overwriteDeleteWarning) return;
        if (!getDeleteMissing() || !lastPdfPreviewData) {
            overwriteDeleteWarning.classList.add('hidden');
            return;
        }
        const matches = lastPdfPreviewData.existingCompetitions || [];
        let dbTotal = 0, fileTotal = 0, anyOverage = false;
        matches.forEach(m => {
            if (!m.existingCompetitionId) return;
            const existing = m.existingResultCount || 0;
            const day = (lastPdfPreviewData.competitions || [])
                .find(c => c.competition === m.competition && c.date === m.date);
            const fileCount = day ? (day.resultCount || 0) : 0;
            dbTotal += existing;
            fileTotal += fileCount;
            if (existing > fileCount) anyOverage = true;
        });
        if (!anyOverage) {
            overwriteDeleteWarning.classList.add('hidden');
            return;
        }
        const maxDeleted = Math.max(0, dbTotal - fileTotal);
        overwriteDeleteWarning.textContent =
            `В БД ${dbTotal} результатов, в файле ${fileTotal} — до ${maxDeleted} результатов будет удалено. ` +
            `Результаты с привязанным медиа удалены не будут.`;
        overwriteDeleteWarning.classList.remove('hidden');
    }

    overwriteCb.addEventListener('change', updateDeleteMissingVisibility);
    deleteMissingCb.addEventListener('change', updateOverwriteDeleteWarning);

    function setFile(file) {
        if (!file) return;
        if (!file.name.endsWith('.json')) { toast('Только .json файлы'); return; }
        selectedFile = file;
        fileName.textContent = `📎 ${file.name} (${(file.size / 1024).toFixed(1)} KB)`;
        fileName.classList.remove('hidden');
        btnUpload.disabled = false;
        btnClear.classList.remove('hidden');
        resultDiv.classList.add('hidden');
        setOverwriteVisible(true, null); // JSON: нет превью — чекбокс доступен всегда, пока файл выбран

        const reader = new FileReader();
        reader.onload = (e) => {
            try {
                const json = JSON.parse(e.target.result);
                const count = Array.isArray(json) ? json.length : (json.results ? json.results.length : 0);
                const previewText = JSON.stringify(json, null, 2);
                previewContent.textContent = previewText.substring(0, 3000) + (previewText.length > 3000 ? '\n...' : '');
                preview.querySelector('h3').textContent = `Предпросмотр JSON (${count} results)`;
                preview.classList.remove('hidden');
            } catch {
                previewContent.textContent = e.target.result.substring(0, 2000);
                preview.classList.remove('hidden');
            }
        };
        reader.readAsText(file);
    }

    function clearFile() {
        selectedFile = null;
        fileInput.value = '';
        fileName.classList.add('hidden');
        btnUpload.disabled = true;
        btnClear.classList.add('hidden');
        preview.classList.add('hidden');
        resultDiv.classList.add('hidden');
        setOverwriteVisible(false, null);
    }

    dropZone.addEventListener('dragover', (e) => { e.preventDefault(); dropZone.classList.add('drag-over'); });
    dropZone.addEventListener('dragleave', () => { dropZone.classList.remove('drag-over'); });
    dropZone.addEventListener('drop', (e) => {
        e.preventDefault(); dropZone.classList.remove('drag-over');
        if (e.dataTransfer.files[0]) setFile(e.dataTransfer.files[0]);
    });
    dropZone.addEventListener('click', (e) => {
        if (e.target.closest('label') || e.target === fileInput) return;
        fileInput.click();
    });
    fileInput.addEventListener('change', () => { if (fileInput.files[0]) setFile(fileInput.files[0]); });
    btnClear.addEventListener('click', clearFile);

    btnUpload.addEventListener('click', async () => {
        if (!selectedFile) return;
        if (!confirmAutoRules()) return;
        btnUpload.disabled = true;
        progress.classList.remove('hidden');
        resultDiv.classList.add('hidden');

        try {
            // 1. Отправляем файл — сервер ставит задачу в очередь и сразу возвращает jobId.
            const form = new FormData();
            form.append('file', selectedFile);
            getSelectedCategories().forEach(key => form.append('categories', key));

            // Привязка к событию: либо id существующего, либо имя нового.
            const evOpts = getSelectedEventOptions();
            if (evOpts.newEventName) form.append('newEventName', evOpts.newEventName);
            if (evOpts.eventId) form.append('eventId', String(evOpts.eventId));
            if (getOverwriteExisting()) form.append('overwriteExisting', 'true');
            if (getDeleteMissing()) form.append('deleteMissing', 'true');

            const ruleOpts = getSelectedRuleOptions();
            if (ruleOpts.pointRuleClubsId) form.append('pointRuleClubsId', String(ruleOpts.pointRuleClubsId));
            if (ruleOpts.pointRuleSwimmersId) form.append('pointRuleSwimmersId', String(ruleOpts.pointRuleSwimmersId));

            const res = await fetch('/api/admin/import', { method: 'POST', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': _csrfToken }, body: form });
            const queued = await res.json();
            if (!res.ok) throw new Error(queued.error || `HTTP ${res.status}`);

            const jobId = queued.jobId;
            toast('Импорт поставлен в очередь, обработка...');

            // 2. Поллим статус до завершения.
            const data = await pollJobStatus(jobId);
            showImportResult(data);
            // Обновляем список событий (могло появиться новое / вырасти число дней)
            // и сбрасываем выбор «создать новое», чтобы следующий день можно было привязать к нему.
            resetEventSelectAfterImport();
        } catch (e) {
            showImportError(e.message);
        } finally {
            progress.classList.add('hidden');
            btnUpload.disabled = false;
        }
    });

    // --- PDF mode ---
    const pdfFile = document.getElementById('pdf-file');
    const btnParsePdf = document.getElementById('btn-parse-pdf');
    const btnImportPdf = document.getElementById('btn-import-pdf');
    const pdfPreview = document.getElementById('pdf-preview');
    const pdfPreviewStats = document.getElementById('pdf-preview-stats');
    const pdfPreviewCompetitions = document.getElementById('pdf-preview-competitions');
    const pdfPreviewWarnings = document.getElementById('pdf-preview-warnings');
    const pdfWarningsList = document.getElementById('pdf-warnings-list');
    const pdfDebugDetails = document.getElementById('pdf-debug-details');
    const pdfDebugLog = document.getElementById('pdf-debug-log');
    const pdfParseError = document.getElementById('pdf-parse-error');
    const pdfParseErrorLog = document.getElementById('pdf-parse-error-log');
    const btnCopyPdfError = document.getElementById('btn-copy-pdf-error');

    btnCopyPdfError.addEventListener('click', async () => {
        try {
            await navigator.clipboard.writeText(pdfParseErrorLog.textContent);
            toast('Скопировано в буфер');
        } catch {
            toast('Не удалось скопировать — выделите текст вручную');
        }
    });

    let pdfPreviewId = null;

    pdfFile.addEventListener('change', () => {
        btnParsePdf.disabled = !pdfFile.files[0];
        btnImportPdf.disabled = true;
        pdfPreviewId = null;
        pdfPreview.classList.add('hidden');
        setOverwriteVisible(false, null);
    });

    btnParsePdf.addEventListener('click', async () => {
        if (!pdfFile.files[0]) return;
        btnParsePdf.disabled = true;
        progress.classList.remove('hidden');
        pdfPreview.classList.add('hidden');
        pdfParseError.classList.add('hidden');
        resultDiv.classList.add('hidden');

        try {
            const form = new FormData();
            form.append('file', pdfFile.files[0]);
            const f2 = document.getElementById('pdf-file-2').files[0];
            const f3 = document.getElementById('pdf-file-3').files[0];
            const f4 = document.getElementById('pdf-file-4').files[0];
            if (f2) form.append('secondaryFile', f2);
            if (f3) form.append('thirdFile', f3);
            if (f4) form.append('fourthFile', f4);
            form.append('format', document.getElementById('pdf-format').value);
            form.append('isAward', document.getElementById('pdf-is-award').checked);
            const poolType = document.getElementById('pdf-pool-type').value;
            if (poolType) form.append('poolType', poolType);
            // Страна и язык из DDL заменяют легаси-конвенцию имени файла «*_ISR_he.pdf».
            form.append('country', document.getElementById('pdf-country').value);
            form.append('language', document.getElementById('pdf-language').value);

            const res = await fetch('/api/admin/parse-pdf', { method: 'POST', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': _csrfToken }, body: form });
            const data = await res.json();
            if (!res.ok) {
                pdfParseErrorLog.textContent = data.error || `HTTP ${res.status}`;
                pdfParseError.classList.remove('hidden');
                toast('Ошибка разбора PDF — см. лог ниже', 4000);
                return;
            }

            pdfPreviewId = data.previewId;
            lastPdfPreviewData = data;
            showPdfPreview(data);
            setOverwriteVisible(!!data.existingCompetitionId,
                (data.existingCompetitions || []).find(m => m.existingCompetitionId)?.existingCompetitionName);
            btnImportPdf.disabled = false;
            toast(`Распознано результатов: ${data.resultCount}`);
        } catch (e) {
            pdfParseErrorLog.textContent = e.message;
            pdfParseError.classList.remove('hidden');
            toast('Ошибка разбора PDF — см. лог ниже', 4000);
        } finally {
            progress.classList.add('hidden');
            btnParsePdf.disabled = false;
        }
    });

    function showPdfPreview(data) {
        pdfPreviewStats.innerHTML = [
            statCard('Формат', data.format, '#4fc3f7'),
            statCard('Результатов', data.resultCount, '#66bb6a'),
            statCard('Соревнований', (data.competitions || []).length, '#4fc3f7')
        ].join('');

        pdfPreviewCompetitions.innerHTML = (data.competitions || []).map(c =>
            `<tr><td class="py-1 pr-3">${esc(c.competition)}</td><td class="py-1 pr-3">${esc(c.date)}</td><td class="py-1">${c.resultCount}</td></tr>`
        ).join('') || '<tr><td class="py-1 text-admin-text-muted" colspan="3">нет данных</td></tr>';

        if (data.warnings && data.warnings.length > 0) {
            pdfWarningsList.innerHTML = data.warnings.map(w => `<div class="mb-1">${esc(w)}</div>`).join('');
            pdfPreviewWarnings.classList.remove('hidden');
        } else {
            pdfPreviewWarnings.classList.add('hidden');
        }

        if (data.debugLog) {
            pdfDebugLog.textContent = data.debugLog;
            pdfDebugDetails.classList.remove('hidden');
        } else {
            pdfDebugDetails.classList.add('hidden');
        }

        pdfPreview.classList.remove('hidden');
    }

    btnImportPdf.addEventListener('click', async () => {
        if (!pdfPreviewId) return;
        if (!confirmAutoRules()) return;
        btnImportPdf.disabled = true;
        progress.classList.remove('hidden');
        resultDiv.classList.add('hidden');

        try {
            const body = {
                previewId: pdfPreviewId, categoryKeys: getSelectedCategories(),
                overwriteExisting: getOverwriteExisting(), deleteMissing: getDeleteMissing(),
                ...getSelectedEventOptions(), ...getSelectedRuleOptions()
            };
            const queued = await api('/api/admin/import-parsed', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(body)
            });
            toast('Импорт поставлен в очередь, обработка...');

            const data = await pollJobStatus(queued.jobId);
            showImportResult(data);
            resetEventSelectAfterImport();

            // Превью одноразовое: после импорта требуется заново распарсить.
            pdfPreviewId = null;
            lastPdfPreviewData = null;
            pdfPreview.classList.add('hidden');
            setOverwriteVisible(false, null);
        } catch (e) {
            showImportError(e.message);
        } finally {
            progress.classList.add('hidden');
            btnImportPdf.disabled = pdfPreviewId === null;
        }
    });

    async function pollJobStatus(jobId) {
        const INTERVAL_MS = 1500;
        const TIMEOUT_MS = 10 * 60 * 1000; // 10 мин макс
        const deadline = Date.now() + TIMEOUT_MS;
        while (Date.now() < deadline) {
            await new Promise(r => setTimeout(r, INTERVAL_MS));
            const res = await fetch(`/api/admin/import/status/${jobId}`, { credentials: 'same-origin' });
            if (!res.ok) throw new Error(`Status check failed: HTTP ${res.status}`);
            const status = await res.json();
            if (status.state === 'completed') return status.result;
            if (status.state === 'failed') throw new Error(status.error || 'Import job failed');
            // queued / running — продолжаем ждать
        }
        throw new Error('Import timed out after 10 minutes');
    }

    function showImportResult(data) {
        const hasErrors = data.errors > 0;
        resultDiag.classList.add('hidden');
        resultCard.classList.remove('border-l-[#66bb6a]', 'border-l-[#ef5350]', 'border-l-[#ffa726]');
        resultCard.classList.add(hasErrors ? 'border-l-[#ffa726]' : 'border-l-[#66bb6a]');

        resultTitle.textContent = data.totalRows === 0 && hasErrors
            ? '❌ Ошибка десериализации'
            : hasErrors ? '⚠️ Импорт завершен с ошибками' : '✅ Импорт успешен';
        resultTitle.className = `text-lg mb-4 ${data.totalRows === 0 && hasErrors ? 'text-[#ef5350]' : hasErrors ? 'text-[#ffa726]' : 'text-[#66bb6a]'}`;

        const isUpsert = (data.updated || 0) > 0 || (data.deleted || 0) > 0 || (data.skippedWithMedia || 0) > 0;
        resultStats.innerHTML = [
            statCard('Total', data.totalRows, '#4fc3f7'),
            statCard('Created', data.created, '#66bb6a'),
            statCard('Skipped', data.skipped, '#ffa726'),
            statCard('Errors', data.errors, data.errors ? '#ef5350' : '#546e7a'),
            ...(isUpsert ? [
                statCard('Updated', data.updated, '#4fc3f7'),
                statCard('Inserted', data.inserted, '#66bb6a'),
                statCard('Deleted', data.deleted, '#ef5350'),
                statCard('С медиа (не удалено)', data.skippedWithMedia, '#ffa726')
            ] : [])
        ].join('');

        if (data.errorMessages && data.errorMessages.length > 0) {
            errorList.innerHTML = data.errorMessages.map(m => `<div class="mb-1">${esc(m)}</div>`).join('');
            resultErrors.classList.remove('hidden');
        } else { resultErrors.classList.add('hidden'); }

        if (data.diagnosticLog && data.diagnosticLog.length > 0) {
            diagList.innerHTML = data.diagnosticLog.map(m => `<div class="mb-0.5">${esc(m)}</div>`).join('');
            resultDiag.classList.remove('hidden');
        } else { resultDiag.classList.add('hidden'); }

        resultDiv.classList.remove('hidden');
        toast(data.message || 'Import complete', 3000);
    }

    function showImportError(msg) {
        resultCard.classList.remove('border-l-[#66bb6a]', 'border-l-[#ffa726]');
        resultCard.classList.add('border-l-[#ef5350]');
        resultTitle.textContent = '❌ Ошибка импорта';
        resultTitle.className = 'text-lg mb-4 text-[#ef5350]';
        resultStats.innerHTML = `<div class="text-[#ef9a9a]">${esc(msg)}</div>`;
        resultErrors.classList.add('hidden');
        resultDiag.classList.add('hidden');
        resultDiv.classList.remove('hidden');
        toast('Import failed', 3000);
    }

    function statCard(label, value, color) {
        return `<div class="bg-white/[.07] rounded-lg py-3 px-4 text-center">
            <div class="text-2xl font-bold" style="color:${color}">${value ?? 0}</div>
            <div class="text-xs text-[#90a4ae] mt-1">${label}</div>
        </div>`;
    }

    // --- Clear Data ---
    const btnClearData = document.getElementById('btn-clear-data');
    const confirmModal = document.getElementById('confirm-modal');
    const confirmCancel = document.getElementById('confirm-cancel');
    const confirmOk = document.getElementById('confirm-ok');
    const clearResultDiv = document.getElementById('clear-result');
    const clearStats = document.getElementById('clear-stats');

    btnClearData.addEventListener('click', () => { confirmModal.style.display = 'flex'; confirmModal.classList.remove('hidden'); });
    confirmCancel.addEventListener('click', () => { confirmModal.style.display = 'none'; confirmModal.classList.add('hidden'); });
    confirmModal.addEventListener('click', (e) => { if (e.target === confirmModal) { confirmModal.style.display = 'none'; confirmModal.classList.add('hidden'); } });

    confirmOk.addEventListener('click', async () => {
        confirmModal.style.display = 'none'; confirmModal.classList.add('hidden');
        adminBusy(btnClearData, true, 'Очистка…');
        try {
            const res = await fetch('/api/admin/import/clear', { method: 'DELETE', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': _csrfToken } });
            const data = await res.json();
            if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
            const d = data.deleted;
            clearStats.innerHTML = [
                clearStatCard('Results', d.results, '#ef5350'),
                clearStatCard('Competitions', d.competitions, '#ffa726'),
                clearStatCard('Events', d.competitionEvents, '#ffa726'),
                clearStatCard('Clubs', d.clubs, '#ffa726'),
                clearStatCard('Swimmers', d.swimmers, '#ffa726'),
                clearStatCard('Countries', d.countries, '#ffa726'),
                clearStatCard('Relays', d.relays, '#546e7a'),
                clearStatCard('Galleries', d.galleries, '#546e7a'),
                clearStatCard('GalleryItems', d.galleryItems, '#546e7a'),
                clearStatCard('Total', d.total, '#4fc3f7')
            ].join('');
            clearResultDiv.classList.remove('hidden');
            toast(data.message || 'Cleared');
        } catch (e) {
            clearStats.innerHTML = `<div class="text-[#ef9a9a]">${esc(e.message)}</div>`;
            clearResultDiv.classList.remove('hidden');
            toast('Clear failed');
        } finally {
            adminBusy(btnClearData, false); btnClearData.textContent = '🗑️ Очистить все данные';
        }
    });

    function clearStatCard(label, value, color) {
        return `<div class="bg-white/[.07] rounded-lg py-2.5 px-3 text-center">
            <div class="text-xl font-bold" style="color:${color}">${value ?? 0}</div>
            <div class="text-[10px] text-[#90a4ae] mt-1">${label}</div>
        </div>`;
    }

    // ============================================================================
    // ТАБ «РЕКОРДЫ» (этап 2.6) — fetch/файл → дифф-превью → apply
    // ============================================================================
    const recordsDiff = document.getElementById('records-diff');
    const recordsDiffSource = document.getElementById('records-diff-source');
    const recordsDiffStats = document.getElementById('records-diff-stats');
    const recordsDiffRows = document.getElementById('records-diff-rows');
    const recordsAddedCb = document.getElementById('records-apply-added');
    const recordsChangedCb = document.getElementById('records-apply-changed');
    const recordsAddedCount = document.getElementById('records-added-count');
    const recordsChangedCount = document.getElementById('records-changed-count');
    const recordsApplyBtn = document.getElementById('records-apply-btn');

    const SOURCE_LABELS = {
        worldrecords: 'World Records',
        'wa-masters': 'Masters World Records',
        'wa-junior': 'World Junior Records',
        'isrorg-age': 'Age Records',
        'isrorg-masters': 'Masters Records',
        'rus-junior': 'Russia Junior Records',
        // Не источник, а прогон по странам: дифф у него такой же, показывается тем же блоком.
        countries: 'Прогон по странам',
    };
    let currentDiffId = null;
    let currentDiffSource = null;

    // Мировые (источник worldrecords) и национальные рекорды стран обновляются РАЗНЫМИ прогонами.
    // После записи мировых напоминаем про второй — иначе на витрине мировой рекорд окажется
    // быстрее национального у того же пловца (07.12.2026: мир 22.57, США 22.75 у Kate Douglass).
    // Тост — в момент Apply; постоянная полоса над кнопкой прогона — из свежести
    // (behindWorldSince, правило на сервере), см. showCountriesBehind.
    const COUNTRY_RUN_REMINDER = 'Мировые рекорды обновлены — национальные рекорды стран обновляет ' +
        'отдельный прогон: «Прогнать все страны» ниже на этой странице (около часа).';

    // Полоса «мировые свежее национальных» (решение Влада 07.12.2026): видна, пока после
    // применения мировых прогон по странам не сверен (без изменений или применён).
    function showCountriesBehind(f) {
        const el = document.getElementById('cr-behind');
        if (!el) return;
        const since = f && f.behindWorldSince;
        el.classList.toggle('hidden', !since);
        el.textContent = since
            ? `⚠ Мировые рекорды применены ${fmtDate(since)}, а страны после этого не сверялись — ` +
              'у части стран национальный рекорд медленнее мирового. Запусти «Прогнать все страны» и примени дифф.'
            : '';
    }

    function fmtDate(iso) {
        if (!iso) return '—';
        const d = new Date(iso);
        if (isNaN(d)) return '—';
        return `${String(d.getDate()).padStart(2, '0')}/${String(d.getMonth() + 1).padStart(2, '0')}/${d.getFullYear()}`;
    }

    // Что подтянет Fetch: ссылки резолвятся со страницы-оглавления источника — прямые URL в
    // конфиге протухают, потому что и федерация, и World Aquatics зашивают дату обновления
    // в адрес файла. Страница у isr.org.il одна на две карточки (age и masters), поэтому её
    // ответ фильтруем по isMasters; у wa-masters страница своя и отдаёт только своё.
    function loadRecordSourceLinks() {
        const cells = Array.from(document.querySelectorAll('.rs-links'));
        if (!cells.length) return;

        const byPage = { 'isrorg-age': ['isrorg-age', 'isrorg-masters'], 'wa-masters': ['wa-masters'] };

        Object.entries(byPage).forEach(([pageSource, cardSources]) => {
            const mineCells = cells.filter(el => cardSources.includes(el.dataset.source));
            if (!mineCells.length) return;

            fetch(`/api/admin/records/links?source=${encodeURIComponent(pageSource)}`, { credentials: 'same-origin' })
                .then(r => r.ok ? r.json() : null)
                .then(data => {
                    const links = (data && data.links) || [];
                    mineCells.forEach(el => {
                        const wantMasters = el.dataset.source.endsWith('masters');
                        const mine = links.filter(l => !!l.isMasters === wantMasters);

                        if (!mine.length) {
                            el.textContent = data && data.error ? 'сайт недоступен — грузите файлом' : 'не найдены';
                            el.title = (data && data.error) || '';
                            return;
                        }

                        el.innerHTML = mine
                            .sort((a, b) => a.poolType.localeCompare(b.poolType))
                            .map(l => {
                                const upd = l.updatedOn ? ` <span class="opacity-70">от ${fmtDateOnly(l.updatedOn)}</span>` : '';
                                // trusted=false — на сайте федерации подпись ссылки не сходится с файлом,
                                // автозагрузка её не возьмёт. Молча прятать нельзя: иначе «файл не найден»
                                // выглядит нашей поломкой (docs/data-integrity.md, И-15).
                                // Имя файла в подсказке: видно, КУДА на самом деле ведёт ссылка
                                // (16.11.2026: «мастерс 25 м» → «שיאי ישראל בריכה ארוכה 17_08_2026.pdf»).
                                const file = decodeURIComponent(l.url.split('/').pop() || '');
                                // pinnedUrl — адрес, закреплённый в настройках: Fetch качает его, а
                                // ссылку со страницы не смотрит. Без этой строки «битая ссылка»
                                // читалась как «файл не грузится», хотя он грузится (17.11.2026).
                                const pinnedFile = l.pinnedUrl ? hebrewFileName(decodeURIComponent(l.pinnedUrl.split('/').pop() || '')) : '';
                                const pinned = l.pinnedUrl
                                    ? ` <span class="block text-admin-text-muted">берём закреплённый: <a href="${l.pinnedUrl}" target="_blank" rel="noopener" class="text-admin-accent hover:underline" title="Адрес из настроек (RecordsImport:IsrOrg…RecordsUrl${l.poolType}) — Fetch качает его, а не ссылку со страницы">${pinnedFile}</a></span>`
                                    : '';
                                const warn = l.trusted === false
                                    ? (l.pinnedUrl
                                        ? ` <span class="text-admin-warning" title="Подпись на сайте федерации не сходится с файлом: ссылка ведёт на «${file}». На загрузку не влияет — Fetch берёт закреплённый адрес">⚠ на сайте битая</span>`
                                        : ` <span class="text-admin-danger" title="Подпись на сайте федерации не сходится с файлом: ссылка ведёт на «${file}». Автозагрузка её пропустит — грузите вручную">⚠ битая ссылка</span>`)
                                    : '';
                                // Каждая ссылка — своей строкой: через « · » при переносе метка
                                // «битая» визуально прилипала к СЛЕДУЮЩЕМУ бассейну.
                                return `<span class="block"><a href="${l.url}" target="_blank" rel="noopener" class="text-admin-accent hover:underline">${l.poolType}</a>${upd}${warn}${pinned}</span>`;
                            })
                            .join('');
                    });
                })
                .catch(() => {
                    mineCells.forEach(el => { el.textContent = 'не удалось проверить'; });
                });
        });
    }

    // «2026-08-17» → «17/08/2026»; сервер отдаёт DateOnly, без времени и таймзоны.
    function fmtDateOnly(d) {
        const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(String(d || ''));
        return m ? `${m[3]}/${m[2]}/${m[1]}` : String(d || '');
    }

    // Имя файла федерации («שיאים מאסטרס קצרה - 1_26.pdf») в HTML для строки слева-направо.
    // Целиком в <bdi> хвост переворачивался: «pdf.26_1 - שיאים…» — цифры через «_» и «.pdf»
    // в контексте справа-налево переставляются. Поэтому иврит изолируем отдельно, а хвост
    // после последней ивритской буквы печатаем слева-направо (17.11.2026).
    function hebrewFileName(name) {
        const esc = s => s.replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
        const m = /^(.*[֐-׿])(.*)$/s.exec(name);
        return m ? `<bdi>${esc(m[1])}</bdi><span dir="ltr">${esc(m[2])}</span>` : esc(name);
    }

    // «3 дн. назад»; полная дата — в title. Свежесть из журнала проверок (U4).
    function agoRu(iso) {
        if (!iso) return 'ни разу';
        const days = Math.floor((Date.now() - new Date(iso).getTime()) / 86400000);
        return days <= 0 ? 'сегодня' : days === 1 ? 'вчера' : `${days} дн. назад`;
    }

    function loadRecordSourceFreshness() {
        fetch('/api/admin/records/freshness', { credentials: 'same-origin' })
            .then(r => r.ok ? r.json() : [])
            .then(list => {
                (list || []).forEach(f => {
                    document.querySelectorAll(`.rs-checked[data-source="${f.source}"]`).forEach(el => {
                        const parts = [agoRu(f.checkedAt)];
                        if (f.appliedAt) parts.push(`применено ${fmtDate(f.appliedAt)}`);
                        if (f.pendingAdded + f.pendingChanged > 0) parts.push(`ждёт Apply +${f.pendingAdded} / ~${f.pendingChanged}`);
                        if (f.lastOutcome === 'failed') parts.push(`⚠ последняя попытка упала`);
                        el.textContent = parts.join(' · ');
                        el.title = [f.checkedAt ? `Последняя успешная проверка: ${new Date(f.checkedAt).toLocaleString('ru-RU')}` : '',
                            f.lastError || ''].filter(Boolean).join('\n');
                        // Жёлтым — пора проверить: старше 7 дней, ни разу или последняя попытка упала.
                        el.classList.toggle('text-admin-warning', !!f.needsCheck);
                    });
                });
                showCountriesBehind((list || []).find(f => f.source === 'worldrecords-countries'));
            })
            .catch(() => {});
        loadCountriesBehindWorld();
    }

    // Национальный рекорд медленнее мирового своего пловца — по самим данным (решение Влада
    // 07.12.2026). Правило — сервер (CountryRecordBehindOwnWorld), тот же запрос даёт проверку
    // данных records.country-slower-than-own-wr на /Admin/Health. Пусто — блока нет.
    function loadCountriesBehindWorld() {
        const el = document.getElementById('cr-behind-world');
        if (!el) return;
        fetch('/api/admin/records/countries/behind-world', { credentials: 'same-origin' })
            .then(r => r.ok ? r.json() : [])
            .then(rows => {
                el.classList.toggle('hidden', !rows.length);
                if (!rows.length) { el.innerHTML = ''; return; }
                // «Только ожидающие» (решение Влада 08.12.2026): коды стран — из этих же строк, запуск —
                // обычный прогон подмножеством (startCountryRun). Израиль прогон исключает сам (И-13),
                // поэтому в кнопку он не попадает: иначе она обещала бы то, чего прогон не сделает.
                const pendingCodes = [...new Set(rows.map(r => r.country))].filter(c => c && c !== 'ISR').sort();
                const body = rows.map(r => `<tr class="border-b border-admin-border">
                    <td class="py-1 pr-2">${esc(r.country)} · ${esc(r.gender)} ${esc(r.poolType)} ${esc(r.style)} ${esc(r.distance)}</td>
                    <td class="py-1 pr-2 text-admin-warning" title="${esc(`${r.nationalHolder || '—'}, ${r.nationalDate || '—'}`)}">${esc(r.nationalTime)}</td>
                    <td class="py-1 pr-2" title="${esc(`${r.worldHolder || '—'}, ${r.worldDate || '—'}`)}">${esc(r.worldTime)} · ${esc(r.worldHolder || '—')} · ${esc(r.worldDate || '—')}</td>
                    <td class="py-1 pr-2 text-admin-warning">+${esc(r.gap)}</td></tr>`).join('');
                el.innerHTML = `<div class="text-[11px] text-admin-warning font-semibold mb-1 leading-relaxed">
                        ⚠ Национальных рекордов медленнее мирового своего пловца: ${rows.length}. Так быть не может —
                        World Aquatics обновил мировые, а национальные списки ещё нет. В базе не правим (копия = источник):
                        прогнать страны, когда источник обновится. Те же находки — на /Admin/Health.</div>
                    <div class="overflow-auto max-h-[320px]"><table class="w-full text-xs">
                        <thead><tr class="text-left text-admin-text-muted border-b border-admin-border">
                            <th class="py-1 pr-2">Дисциплина</th><th class="py-1 pr-2">NR</th>
                            <th class="py-1 pr-2">WR · держатель · дата</th><th class="py-1 pr-2">Разница</th></tr></thead>
                        <tbody>${body}</tbody></table></div>
                    ${pendingCodes.length ? `<div class="flex flex-wrap items-center gap-2 mt-2">
                        <button id="cr-run-pending" class="admin-btn admin-btn-ghost py-1.5 px-3 text-xs">
                            ▶ Прогнать только ожидающие (${pendingCodes.length})</button>
                        <span class="text-[11px] text-admin-text-muted">${esc(pendingCodes.join(', '))} — несколько минут;
                            дату «checked» не сдвигает и в архив не пишется, как любой прогон по кодам</span></div>` : ''}`;
                const pendingBtn = document.getElementById('cr-run-pending');
                if (pendingBtn) {
                    // Таблица перерисовывается и посреди прогона (после Apply) — кнопка не должна ожить.
                    pendingBtn.disabled = !!document.getElementById('cr-run-all')?.disabled;
                    pendingBtn.onclick = () => startCountryRun(pendingCodes);
                }
            })
            .catch(() => {});
    }

    document.getElementById('rs-check-all-btn').addEventListener('click', async (e) => {
        const btn = e.currentTarget;
        const status = document.getElementById('rs-check-all-status');
        adminBusy(btn, true);
        adminWait(status, 'Проверяю источники по очереди…');
        try {
            const res = await fetch('/api/admin/records/check-all', {
                method: 'POST', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': _csrfToken }
            });
            const data = await res.json();
            if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
            status.textContent = data.map(r => r.outcome === 'failed'
                ? `${r.source}: ✗ ${r.error}`
                : `${r.source}: ${r.added + r.changed > 0 ? `+${r.added} / ~${r.changed} — нажмите Fetch у карточки` : 'без изменений'}`)
                .join(' · ');
        } catch (err) {
            status.textContent = `Ошибка: ${err.message}`;
        } finally {
            adminBusy(btn, false);
            loadRecordSourceFreshness();
        }
    });

    // «Применить все (кроме сомнительных)»: проверка всех источников + применение по порядку.
    // Долгий синхронный запрос (до 7 минут), сомнительные строки сервер не пишет.
    document.getElementById('rs-apply-all-btn').addEventListener('click', async () => {
        if (!confirm('Скачать все источники и применить изменения по порядку: World Aquatics, затем федерация. ' +
            'Сомнительные строки не применяются. До 7 минут. Продолжить?')) return;
        const checkBtn = document.getElementById('rs-check-all-btn');
        const applyBtn = document.getElementById('rs-apply-all-btn');
        const status = document.getElementById('rs-check-all-status');
        adminBusy(checkBtn, true);
        adminBusy(applyBtn, true);
        adminWait(status, 'применяю…');
        try {
            const res = await fetch('/api/admin/records/apply-all', {
                method: 'POST', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': _csrfToken }
            });
            const data = await res.json();
            if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);

            const lines = [];
            if (data.aborted) {
                const bad = data.sources.find(s => s.outcome === 'failed');
                lines.push(`Ничего не применено: ${bad ? bad.source : 'источник'} не скачался — ${bad ? bad.error : ''}`);
            } else {
                data.sources.forEach(s => {
                    if (s.outcome === 'failed') { lines.push(`${s.source}: ✗ ${s.error}`); return; }
                    let line = `${s.source}: применено ${s.applied}`;
                    if (s.skippedSuspicious > 0) line += `, пропущено сомнительных ${s.skippedSuspicious}`;
                    if (s.protectedCount > 0) line += `, защищено ${s.protectedCount}`;
                    lines.push(line);
                });
                if (data.warning) lines.push(`⚠ ${data.warning}`);
                if (data.sources.some(s => s.skippedSuspicious > 0))
                    lines.push('Сомнительные остались в диффе: открой карточку источника (Fetch) и реши глазами');
                if (data.sources.some(s => s.source === 'worldrecords' && s.applied > 0))
                    lines.push(`➡ ${COUNTRY_RUN_REMINDER}`);
            }
            // textContent у каждой строки — текст из ответа экранируется браузером.
            status.textContent = '';
            lines.forEach(t => {
                const div = document.createElement('div');
                div.textContent = t;
                status.appendChild(div);
            });
        } catch (err) {
            status.textContent = `Ошибка: ${err.message}`;
        } finally {
            adminBusy(checkBtn, false);
            adminBusy(applyBtn, false);
            loadRecordSourceFreshness();
        }
    });

    function loadRecordSourceStatus() {
        fetch('/api/admin/records/source-status', { credentials: 'same-origin' })
            .then(r => r.ok ? r.json() : [])
            .then(list => {
                (list || []).forEach(s => {
                    document.querySelectorAll(`.rs-status[data-source="${s.source}"]`).forEach(el => {
                        el.textContent = fmtDate(s.lastUpdatedAt);
                    });
                });
            })
            .catch(() => {});
    }

    // Fetch (по URL, без файлов)
    document.querySelectorAll('.rs-fetch-btn').forEach(btn => {
        btn.addEventListener('click', () => runRecordsFetch(btn.dataset.source, null, null, btn.dataset.poolPrimary, btn));
    });

    // Переключатель панели ручной загрузки файла(ов)
    document.querySelectorAll('.rs-file-toggle').forEach(btn => {
        btn.addEventListener('click', () => {
            const panel = document.querySelector(`.rs-file-panel[data-source="${btn.dataset.source}"]`);
            panel.classList.toggle('hidden');
        });
    });

    // Разобрать вручную загруженный(е) файл(ы)
    document.querySelectorAll('.rs-parse-files-btn').forEach(btn => {
        btn.addEventListener('click', () => {
            const source = btn.dataset.source;
            const panel = document.querySelector(`.rs-file-panel[data-source="${source}"]`);
            const primary = panel.querySelector('.rs-file-primary').files[0];
            const secondary = panel.querySelector('.rs-file-secondary')?.files[0];
            if (!primary) { toast('Нужен минимум основной файл'); return; }
            runRecordsFetch(source, primary, secondary, btn.dataset.poolPrimary, btn);
        });
    });

    async function runRecordsFetch(source, primaryFile, secondaryFile, poolType, triggerBtn) {
        const card = document.querySelector(`.records-source-card[data-source="${source}"]`);
        card.querySelectorAll('button').forEach(b => b.disabled = true);
        adminBusy(triggerBtn, true); // скачать источник и построить дифф — до минуты
        recordsDiff.classList.add('hidden');

        try {
            const form = new FormData();
            form.append('source', source);
            if (primaryFile) form.append('primaryFile', primaryFile);
            if (secondaryFile) form.append('secondaryFile', secondaryFile);
            if (poolType) form.append('poolType', poolType);

            const res = await fetch('/api/admin/records/fetch', {
                method: 'POST', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': _csrfToken }, body: form
            });
            const data = await res.json();
            if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);

            showRecordsDiff(source, data);
            toast(`Дифф построен: +${data.addedCount} / ~${data.changedCount} / =${data.unchangedCount}`);
        } catch (e) {
            toast(e.message, 5000);
        } finally {
            adminBusy(triggerBtn, false);
            card.querySelectorAll('button').forEach(b => b.disabled = false);
            // Fetch — это проверка: журнал сдвинулся даже при ошибке (строка failed).
            loadRecordSourceFreshness();
        }
    }

    function discipline(e) {
        const age = e.ageKey ? ` ${e.ageKey}` : '';
        const region = e.regionType === 'world' ? 'WR' : (e.regionCode || e.regionType);
        return `${esc(region)} · ${esc(e.gender)} ${esc(e.poolType)} ${esc(e.style)} ${esc(e.distance)}${esc(age)}`;
    }

    // Ключ строки диффа — 8 осей + время; им же сторож импорта помечает подозрительные.
    const diffKey = (e, time) => [e.regionType, e.regionCode, e.category, e.ageKey, e.gender,
        e.poolType, e.style, e.distance, time].join('|');

    function showRecordsDiff(source, data) {
        currentDiffId = data.diffId;
        currentDiffSource = source;
        recordsDiffSource.textContent = SOURCE_LABELS[source] || source;

        // Сторож правдоподобия (docs/data-integrity.md И-20): Apply такие строки НЕ отбрасывает —
        // копия обязана совпадать с источником, — а заводит в реестр спорных кандидатами.
        const suspicious = new Map((data.suspicious || []).map(s => [diffKey(s, s.time), s]));

        recordsDiffStats.innerHTML = [
            statCard('Новых', data.addedCount, '#66bb6a'),
            statCard('Изменилось', data.changedCount, '#ffa726'),
            statCard('Без изменений', data.unchangedCount, '#546e7a'),
            statCard('Нет в источнике', data.missingInSourceCount, '#4fc3f7'),
            ...(suspicious.size > 0 ? [statCard('Неправдоподобно → в реестр', suspicious.size, '#ef5350')] : []),
            ...(data.protectedCount > 0 ? [statCard('Защищено реестром', data.protectedCount, '#ab47bc')] : [])
        ].join('');

        recordsAddedCount.textContent = data.addedCount;
        recordsChangedCount.textContent = data.changedCount;
        recordsAddedCb.checked = data.addedCount > 0;
        recordsChangedCb.checked = data.changedCount > 0;

        const MAX_ROWS = 200;
        const rows = [
            ...(data.added || []).map(e => ({ e, kind: 'added' })),
            ...(data.changed || []).map(e => ({ e, kind: 'changed' }))
        ].map(r => ({ ...r, flag: suspicious.get(diffKey(r.e, r.e.newTime)) }));
        // Подозрительные и защищённые — наверх: иначе при большом диффе они уйдут за MAX_ROWS.
        const weight = r => (r.e.protectedByIssue ? 2 : 0) + (r.flag ? 1 : 0);
        rows.sort((a, b) => weight(b) - weight(a));
        const shown = rows.slice(0, MAX_ROWS);

        recordsDiffRows.innerHTML = shown.map(({ e, kind, flag }) => {
            const was = kind === 'added' ? '<span class="text-admin-text-muted">— новый —</span>' : `${esc(e.oldTime)} · ${esc(e.oldHolderName || '')}`;
            const will = `${esc(e.newTime)} · ${esc(e.newHolderName || '')}`;
            // Защита оспоренного времени (И-25): значение зачёркнуто — Apply его не возьмёт,
            // в базе останется то, что в колонке «было».
            const guarded = e.protectedByIssue === true;
            const rowClass = guarded ? 'text-[#ab47bc] line-through' : (kind === 'added' ? 'text-[#66bb6a]' : 'text-[#ffa726]');
            const note = flag ? `<div class="text-[11px] text-admin-warning">⚠ ${esc(flag.note)}</div>` : '';
            const guard = guarded
                ? '<div class="text-[11px] text-[#ab47bc] no-underline">🛡 защищено реестром: это значение уже разобрано как ошибка источника — не перезапишется</div>'
                : '';
            return `<tr class="border-b border-admin-border/30">
                <td class="py-1 pr-2">${discipline(e)}</td>
                <td class="py-1 pr-2 text-admin-text-muted">${was}</td>
                <td class="py-1 pr-2 ${rowClass}">${will}${note}${guard}</td>
            </tr>`;
        }).join('') || '<tr><td class="py-2 text-admin-text-muted" colspan="3">нет новых/изменившихся строк</td></tr>';

        if (rows.length > MAX_ROWS) {
            recordsDiffRows.innerHTML += `<tr><td class="py-1 text-admin-text-muted" colspan="3">…и ещё ${rows.length - MAX_ROWS} строк (показаны первые ${MAX_ROWS})</td></tr>`;
        }

        recordsDiff.classList.remove('hidden');
    }

    // ─── Прогон рекордов по странам (11.1.4) ────────────────────────────────
    // Дифф прогона — обычный RecordDiffResult, поэтому показывается тем же showRecordsDiff
    // и применяется той же кнопкой «Применить выбранное». Отдельного Apply тут нет нарочно:
    // два пути записи в Records — это два места, где можно разойтись.

    const crRunAll = document.getElementById('cr-run-all');
    const crRunSubset = document.getElementById('cr-run-subset');
    const crToggleSubset = document.getElementById('cr-toggle-subset');
    const crSubset = document.getElementById('cr-subset');
    const crCodes = document.getElementById('cr-codes');
    const crProgress = document.getElementById('cr-progress');
    const crArchive = document.getElementById('cr-archive');
    const crState = document.getElementById('cr-state');
    const crBar = document.getElementById('cr-bar');
    const crRows = document.getElementById('cr-rows');
    const crWorld = document.getElementById('cr-world');
    const crIsrael = document.getElementById('cr-israel');
    const crFailed = document.getElementById('cr-failed');
    const crMismatch = document.getElementById('cr-mismatch');
    const crHint = document.getElementById('cr-hint');

    // Прогон идёт час-два: опрашивать чаще смысла нет, а лишние запросы в лог попадут.
    const CR_POLL_MS = 4000;
    let crTimer = null;
    // Последний запуск был по всем странам — тогда «повторить упавшие» = тот же полный прогон:
    // скачанное он возьмёт из сохранённого (И-68), а в журнал и архив попадёт как полный.
    let crLastFull = false;

    // Элемент ищем внутри, а не держим в const выше: функцию зовёт setTopMode, который при
    // заходе с ?diff=records отрабатывает РАНЬШЕ этих объявлений — const в temporal dead zone
    // уронил бы всю инициализацию страницы.
    function loadCountriesCount() {
        const crTotal = document.getElementById('cr-countries-total');
        if (!crTotal) return;
        fetch('/api/admin/records/countries', { credentials: 'same-origin' })
            .then(r => r.ok ? r.json() : null)
            .then(d => {
                if (!d) return;
                crTotal.textContent = d.error ? 'источник недоступен' : (d.countries || []).length;
                if (d.error) crTotal.title = d.error;
            })
            .catch(() => { crTotal.textContent = 'не удалось проверить'; });
    }

    function crBusy(busy) {
        crRunAll.disabled = busy;
        crRunSubset.disabled = busy;
        const pendingBtn = document.getElementById('cr-run-pending');
        if (pendingBtn) pendingBtn.disabled = busy;
    }

    async function startCountryRun(codes) {
        crBusy(true);
        crFailed.classList.add('hidden');
        crMismatch.classList.add('hidden');
        crArchive.classList.add('hidden');
        crHint.textContent = '';
        crLastFull = !(codes && codes.length);
        try {
            const data = await api('/api/admin/records/countries/run', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ codes: codes && codes.length ? codes : null }),
            });
            crProgress.classList.remove('hidden');
            adminWait(crState, 'в очереди…');
            pollCountryRun(data.runId);
        } catch (e) {
            crBusy(false);
            toast('Ошибка: ' + e.message, 4000);
        }
    }

    // Сервер пропал — это должно быть ВИДНО на месте прогресса, а не тостом на 5 секунд:
    // 16.11.2026 ProdAdmin закрылся посреди прогона, а страница так и показывала «страна 103
    // из 214», будто прогон идёт (И-68).
    function crLost(text) {
        crState.textContent = text;
        adminWaitOn(crState, false); // хода не видно — «идёт» было бы неправдой
        crState.classList.replace('text-admin-accent', 'text-admin-danger');
    }

    function pollCountryRun(runId) {
        clearTimeout(crTimer);
        fetch(`/api/admin/records/countries/run/${runId}`, { credentials: 'same-origin' })
            .then(r => {
                if (r.ok) return r.json();
                // 404 — сервер жив, но прогона не помнит: его перезапускали, статус пропал.
                if (r.status === 404) {
                    crBusy(false);
                    crLost('прогон потерян: сервер перезапускали. Нажмите «Прогнать все страны» — '
                        + 'уже скачанные страны возьмутся из сохранённого');
                    return null;
                }
                // Остальное (502, 503, редирект на логин…) — ждём, что сервер оживёт.
                return Promise.reject(new Error('ответ ' + r.status));
            })
            .then(s => {
                if (!s) return;
                renderCountryRun(s);
                if (s.state === 'Running' || s.state === 'Queued') {
                    crTimer = setTimeout(() => pollCountryRun(runId), CR_POLL_MS);
                    return;
                }
                crBusy(false);
                if (s.state === 'Failed') {
                    toast('Прогон упал: ' + (s.error || 'причина не указана'), 5000);
                    return;
                }
                if (s.diff) {
                    showRecordsDiff('countries', s.diff);
                    crHint.textContent = 'дифф ниже — записи ещё нет, применяйте кнопкой';
                    recordsDiff.scrollIntoView({ behavior: 'smooth', block: 'start' });
                }
            })
            .catch(e => {
                // Сеть / сервер не отвечает: опрос не бросаем — поднимут ProdAdmin, и следующий
                // ответ скажет, жив ли прогон (скорее всего нет — тогда 404 выше).
                crLost(`сервер не отвечает (${e.message || 'нет связи'}) — ProdAdmin остановлен? `
                    + 'Скачанные страны сохранены, жду сервер…');
                crTimer = setTimeout(() => pollCountryRun(runId), CR_POLL_MS);
            });
    }

    function renderCountryRun(s) {
        crProgress.classList.remove('hidden');
        crState.classList.replace('text-admin-danger', 'text-admin-accent');

        const pct = s.total > 0 ? Math.round((s.done / s.total) * 100) : 0;
        crBar.style.width = pct + '%';
        crState.textContent = s.state === 'Completed'
            ? `готово: ${s.done} из ${s.total}`
            : s.state === 'Failed'
                ? 'прогон упал'
                : `страна ${s.done} из ${s.total}${s.currentCode ? ' · ' + s.currentCode : ''}`;
        adminWaitOn(crState, s.state === 'Running' || s.state === 'Queued');
        // Сколько стран взято из сохранённого оборванным прогоном, а не скачано заново (И-68).
        if (s.resumed > 0) {
            const from = s.resumedFrom ? new Date(s.resumedFrom).toLocaleString('ru-RU',
                { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '';
            crState.textContent += ` · из сохранённого${from ? ' (прогон от ' + from + ')' : ''}: ${s.resumed}`;
        }

        crRows.textContent = fmtN(s.rowsFetched || 0);
        crWorld.textContent = s.worldFetched ? '✓' : '—';
        // Поле есть именно для того, чтобы пропуск Израиля был ВИДЕН, а не подразумевался.
        crIsrael.textContent = s.israelSkipped ? 'Израиль пропущен (И-13)' : '';

        const failed = s.failed || [];
        if (failed.length) {
            crFailed.classList.remove('hidden');
            crFailed.innerHTML =
                `<div class="text-admin-danger mb-1">не скачались: ${failed.length}</div>` +
                `<div class="text-admin-text-muted mb-2">${failed.map(f => `${esc(f.code)} — ${esc(f.error)}`).join('<br>')}</div>` +
                `<button class="admin-btn admin-btn-ghost py-1 px-3 text-xs" id="cr-retry">${crLastFull ? 'Докачать упавшие' : 'Повторить упавшие'}</button>`;
            // Отдельного эндпоинта для ретрая нет. После полного прогона это снова полный прогон:
            // скачанные страны он возьмёт из сохранённого (И-68), сходит только за упавшими и
            // ляжет в журнал и архив как полный. После прогона подмножеством — те же коды.
            document.getElementById('cr-retry').onclick = () =>
                startCountryRun(crLastFull ? null : failed.map(f => f.code));
        }

        // Архив источников: путь показываем, чтобы файл не пришлось искать перед коммитом.
        // Подмножество стран не архивируется вовсе — это отладка, а не боевой прогон.
        if (s.archiveError) {
            crArchive.classList.remove('hidden');
            crArchive.innerHTML = `<span class="text-admin-danger">⚠ выгрузка прогона НЕ сохранена: ${esc(s.archiveError)}</span>`;
        } else if (s.archivePath) {
            crArchive.classList.remove('hidden');
            crArchive.textContent = 'выгрузка прогона сохранена: ' + s.archivePath + ' — закоммитить вместе с итогом (правило 11)';
        }

        const mism = s.mismatches || [];
        if (s.mismatchCount > 0) {
            crMismatch.classList.remove('hidden');
            // Строка с чужим кодом страны не пишется вовсе — она только здесь и видна.
            crMismatch.innerHTML =
                `⚠ источник вернул ${fmtN(s.mismatchCount)} строк с чужим кодом страны — они НЕ записаны. ` +
                `Первые: ` + mism.slice(0, 5).map(m =>
                    `${esc(m.requestedCode)}→${esc(m.reportedCountry || '—')} ${esc(m.gender)} ${esc(m.poolType)} ${esc(m.style)} ${esc(m.distance)}`
                ).join('; ');
        }
    }

    crToggleSubset?.addEventListener('click', () => crSubset.classList.toggle('hidden'));
    crRunAll?.addEventListener('click', () => startCountryRun(null));
    crRunSubset?.addEventListener('click', () => {
        const codes = (crCodes.value || '').split(',').map(c => c.trim().toUpperCase()).filter(Boolean);
        if (!codes.length) { toast('Укажите хотя бы один код страны', 3000); return; }
        startCountryRun(codes);
    });


    recordsApplyBtn.addEventListener('click', async () => {
        if (!currentDiffId) return;
        adminBusy(recordsApplyBtn, true);
        try {
            const body = { diffId: currentDiffId, applyAdded: recordsAddedCb.checked, applyChanged: recordsChangedCb.checked };
            const res = await fetch('/api/admin/records/apply', {
                method: 'POST', credentials: 'same-origin',
                headers: { 'X-XSRF-TOKEN': _csrfToken, 'Content-Type': 'application/json' },
                body: JSON.stringify(body)
            });
            const data = await res.json();
            if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);

            const worldApplied = currentDiffSource === 'worldrecords' && (data.applied || 0) > 0;
            toast(worldApplied ? `${data.message || 'Применено'}. ${COUNTRY_RUN_REMINDER}` : (data.message || 'Применено'),
                worldApplied ? 9000 : 3000);
            recordsDiff.classList.add('hidden');
            currentDiffId = null;
            loadRecordSourceStatus();
            loadRecordSourceFreshness();
        } catch (e) {
            toast(e.message, 5000);
        } finally {
            adminBusy(recordsApplyBtn, false);
        }
    });
})();
