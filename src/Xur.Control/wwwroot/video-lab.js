(() => {
    const panel = document.getElementById('lab-video');
    if (!panel) return;
    const byId = id => document.getElementById('video-' + id);
    const form = byId('form'), target = byId('target'), player = byId('player');
    const token = document.querySelector('#lab-token input').value;
    const root = '/api/model-lab/videos';
    const limit = Number(form.dataset.maxMib);
    const variant = {fl2va:'FL2VA', 'fl2va-disk':'FL2VA from disk', ref2va:'Ref2VA'};
    const tasks = {t2va:'Text to video', fl2va:'Keyframes', ref2va:'References'};
    const roles = {first:'First frame', last:'Last frame', image:'Image', audio:'Audio', video:'Video'};
    const make = (tag, text, className) => {
        const node = document.createElement(tag);
        if (text != null) node.textContent = text;
        if (className) node.className = className;
        return node;
    };
    let models = [], attachments = [], submitting = false, selected = null, pinned = false;
    let version = null, offset = 0, requestNumber = 0, unsubscribe, timer, deleteId, galleryKey;
    const current = () => models.find(m => m.workloadId === target.value);
    const references = () => current()?.variant === 'ref2va';
    const say = (message, error = false) => {
        byId('status').textContent = message;
        byId('status').classList.toggle('danger-text', error);
    };
    async function api(path, method = 'GET', body) {
        const response = await (window.xurFetch ?? window.fetch)(root + path, {
            method, body, headers:{RequestVerificationToken:token}
        });
        if (response.status === 204 || (response.status === 202 && path.endsWith('/cancel'))) return;
        const data = await response.json().catch(() => null);
        if (!response.ok || !data) throw Error(data?.error || (response.status === 413
            ? 'The upload is too large. Choose smaller files.' : 'Could not reach the video lab. Refresh and try again.'));
        return data;
    }

    function guide() {
        byId('guide').hidden = byId('guide').disabled = !byId('guided').checked;
        byId('ref-guide').hidden = byId('ref-guide').disabled = !references();
    }
    byId('guided').onchange = guide;
    function controls() {
        const model = current();
        byId('generate').disabled = !model || submitting;
        byId('generate').textContent = submitting ? 'Submitting…' : 'Generate video';
        target.disabled = submitting || !models.length;
        byId('frames').hidden = references();
        byId('refs').hidden = !references();
        guide();
        byId('target-info').textContent = model
            ? 'MiniMax H3 · ' + variant[model.variant] + ' · ' + model.gpuCount + (model.gpuCount === 1 ? ' GPU' : ' GPUs')
            : models.length ? 'The requested model is unavailable. Select a running video model.'
                : 'Load a MiniMax H3 workload in Profiles, then refresh. Saved videos are still available below.';
    }
    async function loadTargets() {
        byId('refresh').disabled = true;
        const previous = current(), preferred = previous?.workloadId || new URLSearchParams(location.search).get('workload');
        try {
            models = await api('/targets');
            target.replaceChildren(...models.map(m => new Option(m.name + ' · ' + variant[m.variant], m.workloadId)));
            if (!models.length) target.add(new Option('No running video models', ''));
            if (preferred) {
                if (models.length && !models.some(m => m.workloadId === preferred))
                    target.prepend(new Option('Choose a running model', ''));
                target.value = models.some(m => m.workloadId === preferred) ? preferred : '';
            }
            if (previous && previous.variant !== current()?.variant) clearFiles();
            controls();
        } catch (e) {
            models = [];
            target.replaceChildren(new Option('Models unavailable', ''));
            controls();
            byId('target-info').textContent = e.message;
        } finally { byId('refresh').disabled = false; }
    }
    target.onchange = () => { clearFiles(); say(''); controls(); };
    byId('refresh').onclick = () => { loadTargets(); loadJobs(); };

    function showFiles() {
        const list = byId('inputs');
        list.replaceChildren();
        list.hidden = !attachments.length;
        const counts = {};
        for (const item of attachments) {
            const row = make('div', null, 'video-file');
            if (item.thumbnail) {
                const image = make('img');
                image.src = item.thumbnail;
                image.alt = '';
                row.append(image);
            }
            const label = make('span');
            const kind = item.role === 'image' ? 'Picture' : roles[item.role];
            counts[kind] = (counts[kind] || 0) + 1;
            label.append(make('strong', references() ? '<' + kind + ' ' + counts[kind] + '>' : kind), document.createTextNode(item.file.name));
            const remove = make('button', 'Remove', 'quiet');
            remove.type = 'button';
            remove.setAttribute('aria-label', 'Remove ' + item.file.name);
            remove.onclick = () => { discard(item); showFiles(); say(''); };
            row.append(label, remove);
            list.append(row);
        }
        const mib = attachments.reduce((sum, item) => sum + item.file.size, 0) / 1048576;
        byId('upload-info').textContent = attachments.length
            ? (mib < 0.1 ? '< 0.1' : mib.toFixed(1)) + ' of ' + limit + ' MiB attached'
            : 'Drop files or select them above · ' + limit + ' MiB total';
    }
    function discard(item) {
        if (item.thumbnail) URL.revokeObjectURL(item.thumbnail);
        attachments.splice(attachments.indexOf(item), 1);
    }
    function clearFiles() {
        while (attachments.length) discard(attachments[0]);
        showFiles();
    }
    function addFiles(field, files) {
        if (!files.length) return;
        const multi = field === 'references';
        if (!multi && files.length !== 1) return say('Choose one image per keyframe.', true);
        const keep = attachments.filter(item => item.role !== field);
        const incoming = Array.from(files, file => ({file, role:multi ? file.type.split('/')[0] : field}));
        const combined = [...keep, ...incoming];
        const count = role => combined.filter(item => item.role === role).length;
        const types = byId(field).accept.split(',');
        if (incoming.some(item => !item.file.size || !types.includes(item.file.type)))
            return say(multi ? 'Use JPEG, PNG, WebP, MP4, WebM, MOV, MP3, WAV or FLAC files.' : 'Choose a JPEG, PNG or WebP image.', true);
        if (combined.length > 12 || count('image') > 9 || count('video') > 3 || count('audio') > 3)
            return say('Use up to 9 images, 3 videos and 3 audio files, 12 in total.', true);
        if (combined.reduce((sum, item) => sum + item.file.size, 0) > limit * 1048576)
            return say('Choose files totalling at most ' + limit + ' MiB.', true);
        for (const old of attachments.filter(item => item.role === field)) discard(old);
        for (const item of incoming) {
            if (item.file.type.startsWith('image/')) item.thumbnail = URL.createObjectURL(item.file);
            attachments.push(item);
        }
        showFiles();
        say('');
    }
    for (const drop of panel.querySelectorAll('.video-drop')) {
        const field = drop.dataset.role, input = byId(field);
        input.onchange = () => { addFiles(field, input.files); input.value = ''; };
        drop.ondragover = event => { event.preventDefault(); drop.classList.add('dragging'); };
        drop.ondragleave = () => drop.classList.remove('dragging');
        drop.ondrop = event => { event.preventDefault(); drop.classList.remove('dragging'); addFiles(field, event.dataTransfer.files); };
    }
    byId('shuffle').onclick = () => { byId('seed').value = crypto.getRandomValues(new Uint32Array(1))[0] >>> 1; };
    form.onreset = () => { clearFiles(); say(''); byId('negative-details').open = false; queueMicrotask(guide); };
    form.onsubmit = async event => {
        event.preventDefault();
        const model = current();
        if (submitting || !model) return;
        if (!byId('prompt').value.trim()) return say('Enter a video prompt.', true);
        if (references() && !attachments.some(item => ['image','video'].includes(item.role)))
            return say('Attach an image or video for Ref2VA. Audio is optional.', true);
        const body = new FormData(form);
        body.set('workloadId', model.workloadId);
        body.set('instanceId', model.instanceId);
        for (const {file, role} of attachments) body.append(references() ? 'references' : role, file);
        submitting = true;
        controls();
        say('');
        try {
            const job = await api('', 'POST', body);
            say('Added to the queue · Seed ' + job.settings.seed);
            offset = 0;
            pinned = false;
            await loadJobs();
        } catch (e) { say(e.message, true); }
        finally { submitting = false; controls(); }
    };

    function elapsed(start, end = Date.now()) {
        const seconds = Math.max(0, Math.floor((end - Date.parse(start)) / 1000));
        return Math.floor(seconds / 60) + 'm ' + String(seconds % 60).padStart(2,'0') + 's';
    }
    function tick() {
        for (const time of byId('queue').querySelectorAll('time')) time.textContent = elapsed(time.dateTime);
    }
    function showQueue(jobs) {
        const list = byId('queue');
        list.replaceChildren();
        byId('count').textContent = jobs.length ? String(jobs.length) : 'Empty';
        for (const job of jobs) {
            const row = make('div', null, 'video-row'), text = make('div');
            const status = make('small', job.state + ' · ' + job.target.name);
            if (job.started) {
                const time = make('time');
                time.dateTime = job.started;
                status.append(' · ', time);
            }
            text.append(make('strong', job.settings.prompt), status);
            const cancel = make('button', 'Cancel', 'secondary');
            cancel.disabled = job.state === 'Cancelling';
            cancel.onclick = async () => {
                cancel.disabled = true;
                try {
                    await api('/' + job.id + '/cancel', 'POST');
                    say('');
                    await loadJobs();
                } catch (e) { cancel.disabled = false; say(e.message, true); }
            };
            row.append(text, cancel);
            list.append(row);
        }
        clearInterval(timer);
        if (jobs.length && !panel.hidden) { tick(); timer = setInterval(tick, 1000); }
    }
    const content = job => root + '/' + job.id + '/content';
    const summary = s => s.canvas.width + ' × ' + s.canvas.height + ' · ' + s.duration + ' s · Seed ' + s.seed;
    player.onerror = () => { if (!player.hidden) byId('playback-error').hidden = false; };
    function display(job) {
        for (const button of byId('history').querySelectorAll('button'))
            button.setAttribute('aria-current', button.dataset.id === job?.id ? 'true' : 'false');
        if (selected?.id === job?.id) return;
        selected = job;
        const ready = job?.state === 'Completed';
        player.pause();
        byId('playback-error').hidden = true;
        if (ready) player.src = content(job);
        else { player.removeAttribute('src'); player.load(); }
        player.hidden = byId('download').hidden = !ready;
        byId('empty').hidden = ready;
        byId('state').hidden = byId('detail').hidden = !job;
        byId('placeholder').textContent = job?.error || (job ? 'This render was ' + job.state.toLowerCase() + '.' : 'Your finished video will appear here.');
        if (!job) return;
        byId('state').textContent = byId('state').dataset.state = job.state;
        const s = job.settings;
        byId('download').href = content(job) + '?download=true';
        byId('spec').textContent = tasks[s.task] + ' · ' + summary(s);
        byId('caption').textContent = s.prompt;
        const details = byId('settings');
        details.replaceChildren();
        const add = (key, value) => details.append(make('dt', key), make('dd', value));
        add('Model', job.target.name + ' · ' + variant[job.target.variant]);
        add('Revision', job.target.revision);
        add('Settings', s.steps + ' steps · 24 fps · Lossless');
        if (s.guide) {
            if (s.guide.subjects) {
                add('Subjects',s.guide.subjects);
                add('Summary',s.guide.summary);
                add('What to keep',s.guide.retention);
            }
            add('Soundscape',s.guide.soundscape);
            add('Music',s.guide.music);
        }
        if (s.negativePrompt) add('Avoid', s.negativePrompt);
        if (s.inputs.length) add('Inputs', s.inputs.map(role => roles[role]).join(', '));
        add('Submitted', new Date(job.created).toLocaleString());
        if (job.started && job.finished) add('Render time', elapsed(job.started, Date.parse(job.finished)));
    }
    function showHistory(history, more) {
        // Queue activity should not reload every saved video in the gallery.
        const key = [offset, more, ...history.map(job => job.id)].join('/');
        if (key === galleryKey) return;
        galleryKey = key;
        const list = byId('history');
        list.replaceChildren();
        if (!history.length) list.append(make('p','No videos yet.'));
        for (const job of history) {
            const button = make('button');
            button.type = 'button';
            button.dataset.id = job.id;
            if (job.state === 'Completed') {
                const thumb = make('video');
                thumb.muted = true;
                thumb.playsInline = true;
                thumb.preload = 'metadata';
                thumb.setAttribute('loading','lazy');
                thumb.setAttribute('aria-hidden','true');
                thumb.src = content(job) + '#t=0.1';
                button.append(thumb);
            }
            button.append(make('small',job.state + ' · ' + new Date(job.created).toLocaleString()),
                make('strong', job.settings.prompt), make('small', summary(job.settings)));
            button.onclick = () => {
                pinned = true;
                display(job);
                byId('detail').closest('section').scrollIntoView({block:'nearest'});
            };
            list.append(button);
        }
        byId('newer').parentElement.hidden = !more && !offset;
        byId('newer').disabled = offset === 0;
        byId('older').disabled = !more;
        const previous = history.find(job => job.id === selected?.id);
        display((pinned || !player.paused) && previous ? previous : history[0]);
    }
    async function loadJobs() {
        const number = ++requestNumber;
        try {
            const data = await api('?offset=' + offset);
            if (number !== requestNumber) return;
            if (!data.history.length && offset) { offset = 0; return loadJobs(); }
            byId('history-status').textContent = data.warning || '';
            version = data.version;
            showQueue(data.queue);
            showHistory(data.history, data.more);
        } catch (e) {
            if (number === requestNumber) byId('history-status').textContent = e.message;
        }
    }
    byId('newer').onclick = () => { offset = Math.max(0, offset - 12); loadJobs(); };
    byId('older').onclick = () => { offset += 12; loadJobs(); };
    byId('reuse').onclick = () => {
        const s = selected.settings;
        const matching = models.find(m => m.workloadId === selected.target.workloadId);
        if (matching) target.value = matching.workloadId;
        else if (models.length && (s.task === 'ref2va') !== references()) {
            if (!target.querySelector('option[value=""]')) target.prepend(new Option('Choose a running model', ''));
            target.value = '';
        }
        clearFiles();
        byId('guided').checked = !!s.guide;
        for (const field of byId('guide').querySelectorAll('input')) field.value = s.guide?.[field.name] || '';
        controls();
        byId('prompt').value = s.prompt;
        byId('negative').value = s.negativePrompt;
        byId('negative-details').open = !!s.negativePrompt;
        byId('size').value = s.canvas.size;
        byId('duration').value = s.duration;
        byId('steps').value = s.steps;
        byId('seed').value = s.seed;
        const hint = s.inputs.length ? ' Reattach ' + s.inputs.map(role => roles[role].toLowerCase()).join(', ') + '.' : '';
        say((matching ? 'Settings restored.' : 'Settings restored. Select the original ' + variant[selected.target.variant] + ' workload to repeat this job.') + hint);
        byId('prompt').focus();
        form.scrollIntoView({block:'nearest'});
    };
    const dialog = byId('delete-dialog');
    byId('delete').onclick = () => { deleteId = selected.id; dialog.showModal(); };
    byId('keep').onclick = () => dialog.close();
    byId('confirm').onclick = async () => {
        dialog.close();
        try { await api('/' + deleteId, 'DELETE'); await loadJobs(); }
        catch (e) { byId('history-status').textContent = e.message; }
    };
    function toggle() {
        unsubscribe?.();
        clearInterval(timer);
        if (panel.hidden) { player.pause(); return; }
        loadTargets();
        loadJobs();
        unsubscribe = window.xurLive?.watch('video-jobs', (latest, failed) => {
            if (failed) byId('history-status').textContent = 'Could not refresh the video queue. Retrying…';
            else if (latest !== version) loadJobs();
        });
    }
    window.addEventListener('hashchange', toggle);
    toggle();
})();
