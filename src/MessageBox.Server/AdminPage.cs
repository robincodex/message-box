namespace MessageBox.Server;

/// <summary>
/// 提供内置的轻量消息站管理网页。
/// </summary>
public static class AdminPage
{
    /// <summary>
    /// 获取使用 DOM 文本节点展示所有服务端数据的管理页面。
    /// </summary>
    public const string Html = """
        <!doctype html>
        <html lang="zh-CN">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>消息站管理</title>
          <style>
            :root {
              color-scheme: dark;
              --deep: #0f172a; --slate-800: #1e293b; --slate-700: #334155; --slate-500: #64748b; --slate-400: #94a3b8;
              --blue: #3b82f6; --blue-500: #60a5fa; --green: #22c55e; --amber: #f59e0b; --red: #ef4444;
              --text: #e2e8f0; --muted: #94a3b8; --line: rgba(255,255,255,.08); --line-strong: rgba(255,255,255,.16);
              --inset: inset 0 1px 0 rgba(255,255,255,.15);
              font: 400 14px/1.6 Inter, system-ui, -apple-system, "Segoe UI", "Microsoft YaHei", sans-serif;
            }
            * { box-sizing: border-box; }
            [hidden] { display: none !important; }
            body { margin: 0; min-height: 100vh; color: var(--text); background:
              radial-gradient(ellipse 900px 420px at 50% -120px, rgba(59,130,246,.12), transparent 70%), var(--deep); }
            button, input, select { font: inherit; }
            h1, h2, p { margin: 0; }
            h1 { font-size: 20px; font-weight: 600; line-height: 1.35; letter-spacing: -.01em; }
            h2 { font-size: 16px; font-weight: 600; line-height: 1.35; }
            a { color: var(--blue-500); text-decoration: none; }
            a:hover { text-decoration: underline; }
            :focus-visible { outline: 2px solid var(--blue); outline-offset: 2px; }

            button { cursor: pointer; white-space: nowrap; border: 1px solid var(--line); border-radius: 8px;
              background: var(--slate-800); color: var(--text); padding: 8px 16px; font-weight: 500; box-shadow: var(--inset);
              transition: background-color .2s ease-out, border-color .2s ease-out, box-shadow .2s ease-out, transform .2s ease-out; }
            button:hover { background: var(--slate-700); border-color: var(--line-strong); }
            button:active { transform: scale(.98); box-shadow: inset 0 2px 4px rgba(0,0,0,.3); }
            button:disabled { cursor: wait; opacity: .55; transform: none; }
            .primary { background: var(--blue); border-color: transparent; color: #fff; }
            .primary:hover { background: var(--blue-500); border-color: transparent; box-shadow: var(--inset), 0 0 10px rgba(59,130,246,.3); }
            .danger { color: #fca5a5; }
            .danger:hover { background: rgba(239,68,68,.15); border-color: rgba(239,68,68,.35); }
            .ghost { background: transparent; box-shadow: none; }

            input, select { min-width: 0; width: 100%; color: var(--text); background: var(--slate-800);
              border: 1px solid var(--slate-700); border-radius: 8px; padding: 8px 12px; transition: border-color .2s, box-shadow .2s; }
            input::placeholder { color: var(--slate-400); opacity: .8; }
            input:focus, select:focus { outline: none; border-color: var(--blue); box-shadow: 0 0 0 2px rgba(59,130,246,.3); }
            input:disabled, select:disabled { opacity: .6; }
            input[type="checkbox"] { width: 16px; height: 16px; padding: 0; margin: 0; accent-color: var(--blue); flex: 0 0 auto; box-shadow: none; }

            .shell { max-width: 1200px; margin: auto; padding: 32px 24px 64px; }
            .topbar { display: flex; justify-content: space-between; align-items: center; gap: 16px;
              padding-bottom: 24px; margin-bottom: 32px; border-bottom: 1px solid rgba(255,255,255,.06); }
            .brand { display: flex; align-items: center; gap: 16px; }
            .mark { width: 40px; height: 40px; display: grid; place-items: center; border-radius: 12px;
              background: var(--blue); color: #fff; font: 600 20px/1 Consolas, monospace; box-shadow: var(--inset); }
            .label { font-size: 12px; font-weight: 500; line-height: 1.4; letter-spacing: .04em; color: var(--muted); text-transform: uppercase; }
            .muted { color: var(--muted); }
            .hint { color: var(--muted); font-size: 12px; font-weight: 400; }

            .chip { display: inline-flex; align-items: center; gap: 6px; border-radius: 999px; padding: 2px 10px;
              font-size: 12px; font-weight: 500; line-height: 1.6; white-space: nowrap;
              background: rgba(148,163,184,.12); color: #cbd5e1; }
            .chip::before { content: ""; width: 6px; height: 6px; border-radius: 50%; background: currentColor; }
            .chip.ok { background: rgba(34,197,94,.15); color: #4ade80; }
            .chip.warn { background: rgba(245,158,11,.15); color: #fbbf24; }
            .chip.bad { background: rgba(239,68,68,.15); color: #f87171; }
            .chip.plain::before { display: none; }

            .card { min-width: 0; background: rgba(30,41,59,.5); border: 1px solid var(--line); border-radius: 12px; }
            .connection { padding: 24px; }
            #login { display: grid; grid-template-columns: minmax(160px, 1fr) auto auto; align-items: end; gap: 8px; }
            #status { margin-top: 16px; min-height: 22px; overflow-wrap: anywhere; color: var(--muted); }
            #status.error { color: #fca5a5; white-space: pre-wrap; }
            #status.ready { color: #4ade80; }

            #panel { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; margin-top: 16px; }
            .section-head { padding: 16px 24px; border-bottom: 1px solid var(--line); display: flex; align-items: center; gap: 8px; }
            .section-head .count { margin-left: auto; }
            .section-body { padding: 24px; }
            .wide { grid-column: 1 / -1; }
            form.editor { display: grid; grid-template-columns: 1fr 1fr; align-items: end; gap: 16px; }
            label.field { display: flex; flex-direction: column; gap: 8px; color: #cbd5e1; font-weight: 500; }
            label.check { display: flex; align-items: center; gap: 8px; min-height: 38px; color: #cbd5e1; cursor: pointer; }
            .actions { display: flex; flex-wrap: wrap; gap: 8px; }
            .actions:empty { display: none; }
            .entry-detail:last-child, .entry-detail:has(+ .actions:empty) { margin-bottom: 0; }

            ul { list-style: none; padding: 0; margin: 24px 0 0; display: grid; gap: 8px; }
            li.entry { padding: 16px; border: 1px solid var(--line); border-radius: 12px; background: rgba(15,23,42,.45);
              overflow-wrap: anywhere; transition: background-color .3s ease-out, border-color .3s ease-out; }
            li.entry:hover { background: var(--slate-800); border-color: var(--line-strong); }
            .entry-head { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
            .entry-title { padding: 0; border: 0; background: none; box-shadow: none; text-align: left; font-weight: 600; color: var(--text); }
            .entry-title:hover { background: none; color: var(--blue-500); }
            .entry-id { font: 12px Consolas, monospace; color: var(--muted); }
            .entry-detail { color: var(--muted); margin: 8px 0 16px; font-size: 13px; }
            .tag-options { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; margin: 16px 0; }
            .tag-options label { display: inline-flex; align-items: center; gap: 6px; padding: 4px 12px; border-radius: 999px;
              border: 1px solid var(--slate-700); color: #cbd5e1; cursor: pointer; font-size: 13px; transition: all .2s ease-out; }
            .tag-options label:hover { border-color: var(--slate-500); }
            .tag-options label:has(input:checked) { border-color: rgba(59,130,246,.6); background: rgba(59,130,246,.15); color: #bfdbfe; }
            .tag-options input { width: 14px; height: 14px; }
            .empty { color: var(--muted); padding: 24px; font-size: 13px; text-align: center;
              border: 1px dashed var(--line-strong); border-radius: 12px; }
            .note { margin-top: 16px; color: var(--muted); font-size: 12px; }
            #issuedResult { border: 1px solid rgba(59,130,246,.4); background: rgba(59,130,246,.08); border-radius: 12px; padding: 16px; margin-top: 24px; }
            pre { overflow-wrap: anywhere; white-space: pre-wrap; font: 12px/1.8 Consolas, monospace; margin: 8px 0 16px;
              padding: 8px 12px; border-radius: 8px; background: var(--deep); border: 1px solid var(--line); }
            #settings { grid-template-columns: minmax(160px, 1fr) 160px auto; }

            @media (max-width: 767px) {
              .shell { padding: 24px 16px 48px; }
              .topbar { align-items: flex-start; }
              #panel { grid-template-columns: 1fr; }
              .section-head, .section-body, .connection { padding: 16px; }
              form.editor, #settings { grid-template-columns: 1fr; }
              #login { grid-template-columns: 1fr 1fr; }
              #login .field { grid-column: 1 / -1; }
            }
            @media (prefers-reduced-motion: reduce) {
              *, *::before, *::after { transition: none !important; }
              button:active { transform: none; }
            }
          </style>
        </head>
        <body>
          <div class="shell">
          <header class="topbar">
            <div class="brand"><div class="mark" aria-hidden="true">#</div><div>
              <h1>消息站管理</h1><p class="label">MessageBox Console</p>
            </div></div>
            <span id="connChip" class="chip">未连接</span>
          </header>
          <div class="card connection">
          <form id="login">
            <label class="field" for="adminToken">管理员令牌
              <input id="adminToken" type="password" autocomplete="current-password" placeholder="输入管理员令牌" required>
            </label>
            <button class="primary">连接</button>
            <button id="logout" type="button" class="ghost">退出</button>
          </form>
          <p id="status" class="muted" role="status">请输入管理员令牌。</p>
          </div>
          <main id="panel" hidden>
            <section class="card wide">
              <div class="section-head"><h2>消息站</h2></div>
              <div class="section-body">
              <form id="settings" class="editor">
                <label class="field">名称 <input name="name" required maxlength="120"></label>
                <label class="field">保留天数 <input name="retentionDays" type="number" min="1" max="36500" required></label>
                <button class="primary">保存</button>
              </form>
              </div>
            </section>
            <section class="card">
              <div class="section-head"><h2>频道</h2><span class="chip plain count" id="channelCount"></span></div>
              <div class="section-body">
              <form id="channelForm" class="editor">
                <label class="field">固定标识<input name="id" placeholder="例如 general" pattern="[a-z0-9_\-]+" required></label>
                <label class="field">显示名称<input name="name" placeholder="例如 常规" maxlength="120" required></label>
                <div class="actions wide"><button class="primary">保存频道</button></div>
              </form>
              <ul id="channels"></ul>
              <p class="note">频道标签限制发送；订阅标签只筛选消息，不隔离正文。</p>
              </div>
            </section>
            <section class="card">
              <div class="section-head"><h2>标签</h2><span class="chip plain count" id="tagCount"></span></div>
              <div class="section-body">
              <form id="tagForm" class="editor">
                <label class="field">固定标识<input name="id" placeholder="例如 build" pattern="[a-z0-9_\-]+" required></label>
                <label class="field">显示名称<input name="name" placeholder="例如 构建" maxlength="120" required></label>
                <div class="actions wide"><button class="primary">保存标签</button></div>
              </form>
              <ul id="tags"></ul>
              </div>
            </section>
            <section class="card wide">
              <div class="section-head"><h2>订阅和 API 密钥</h2><span class="chip ok count" id="credentialCount"></span></div>
              <div class="section-body">
              <form id="credentialForm" class="editor">
                <label class="field">名称<input name="name" placeholder="例如 工作电脑" maxlength="120" required></label>
                <label class="field">用途<select name="kind">
                  <option value="subscription">订阅</option>
                  <option value="publisher">API 密钥</option>
                </select></label>
                <label class="check"><input name="allChannels" type="checkbox" checked> 全部频道（含以后新增）</label>
                <label class="field">指定频道<input name="channelIds" placeholder="general, alerts"></label>
                <label class="check"><input name="allTags" type="checkbox" checked> 全部标签（含以后新增）</label>
                <label class="field">指定标签<input name="tagIds" placeholder="build, uncategorized"><span class="hint">逗号分隔；uncategorized 表示未分类</span></label>
                <div class="actions wide">
                  <button type="submit" class="primary">签发凭据</button>
                  <button id="cancelEdit" type="button" hidden>取消修改</button>
                </div>
              </form>
              <div id="issuedResult" hidden role="region" aria-label="新签发的凭据">
                <strong>请立即保存，关闭后不再显示</strong>
                <pre id="tokenResult"></pre>
                <div class="actions"><button id="copyToken" type="button">复制</button><button id="dismissToken" type="button">关闭</button></div>
              </div>
              <ul id="credentials"></ul>
              <p class="note">订阅命中任一标签即可；发布密钥须获准所有消息标签。令牌仅签发时显示。</p>
              </div>
            </section>
          </main>
          </div>
          <script>
            const $ = (selector) => document.querySelector(selector);
            const status = $('#status');
            let editingId = null;
            let issuedValue = '';
            const formValues = (form) => Object.fromEntries(new FormData(form));
            const splitIds = (value) => value.split(',').map(x => x.trim()).filter(Boolean);
            async function api(path, method = 'GET', body) {
              const headers = { 'X-Admin-Token': sessionStorage.getItem('adminToken') || '' };
              if (body !== undefined) headers['Content-Type'] = 'application/json';
              const response = await fetch('/admin/api' + path, {
                method, headers, body: body === undefined ? undefined : JSON.stringify(body)
              });
              if (!response.ok) {
                let detail = response.statusText;
                try { const error = await response.json(); detail = error.message || error.error || detail; } catch {}
                throw new Error(`${response.status}: ${detail}`);
              }
              return response.status === 204 ? null : response.json();
            }
            function report(error) { status.textContent = error.message; status.className = 'error'; }
            function setConnection(text, state) {
              const chip = $('#connChip'); chip.textContent = text; chip.className = state ? `chip ${state}` : 'chip';
            }
            function showReady() { status.textContent = '已连接'; status.className = 'ready'; setConnection('已连接', 'ok'); $('#panel').hidden = false; }
            function clearIssued() { issuedValue = ''; $('#tokenResult').textContent = ''; $('#issuedResult').hidden = true; }
            function emptyList(list, text) {
              const item = document.createElement('li'); item.className = 'empty'; item.textContent = text; list.append(item);
            }
            function entryHead(item, title, id) {
              const head = document.createElement('div'); head.className = 'entry-head';
              const code = document.createElement('span'); code.className = 'entry-id'; code.textContent = id;
              head.append(title, code); item.append(head); return head;
            }
            async function load() {
              const [settings, channels, tags, credentials] = await Promise.all([
                api('/settings'), api('/channels'), api('/tags'), api('/credentials')
              ]);
              const settingsForm = $('#settings');
              settingsForm.elements.name.value = settings.name;
              settingsForm.elements.retentionDays.value = settings.retentionDays;
              renderChannels(channels, tags);
              renderTags(tags);
              renderCredentials(credentials);
              $('#channelCount').textContent = channels.length;
              $('#tagCount').textContent = tags.length;
              $('#credentialCount').textContent = credentials.filter(item => !item.isRevoked).length + ' 个有效';
              showReady();
            }
            function renderChannels(channels, tags) {
              const list = $('#channels'); list.replaceChildren();
              if (!channels.length) emptyList(list, '还没有频道，在上方创建第一个。');
              for (const channel of channels) {
                const item = document.createElement('li'); item.className = 'entry';
                const title = document.createElement('button');
                title.type = 'button'; title.className = 'entry-title'; title.textContent = `# ${channel.name}`; title.title = '编辑名称';
                title.onclick = () => {
                  $('#channelForm').elements.id.value = channel.id;
                  $('#channelForm').elements.name.value = channel.name;
                };
                entryHead(item, title, channel.id);
                const options = document.createElement('div'); options.className = 'tag-options';
                const selected = new Set(channel.tagIds);
                for (const tag of tags) {
                  const label = document.createElement('label');
                  const checkbox = document.createElement('input');
                  checkbox.type = 'checkbox'; checkbox.value = tag.id; checkbox.checked = selected.has(tag.id);
                  label.append(checkbox, document.createTextNode(tag.name));
                  options.append(label);
                }
                item.append(options);
                const save = document.createElement('button');
                save.type = 'button'; save.textContent = '保存标签分配';
                if (!tags.length) { options.className = 'hint tag-options'; options.textContent = '还没有标签可分配。'; save.hidden = true; }
                save.onclick = async () => {
                  try {
                    const tagIds = [...item.querySelectorAll('input:checked')].map(input => input.value);
                    await api(`/channels/${encodeURIComponent(channel.id)}/tags`, 'PUT', { tagIds });
                    await load();
                  } catch (error) { report(error); }
                };
                item.append(save); list.append(item);
              }
            }
            function renderTags(tags) {
              const list = $('#tags'); list.replaceChildren();
              if (!tags.length) emptyList(list, '还没有标签，未打标签的消息归入「未分类」。');
              for (const tag of tags) {
                const item = document.createElement('li'); item.className = 'entry';
                const edit = document.createElement('button');
                edit.type = 'button'; edit.className = 'entry-title'; edit.textContent = tag.name; edit.title = '编辑名称';
                edit.onclick = () => {
                  $('#tagForm').elements.id.value = tag.id;
                  $('#tagForm').elements.name.value = tag.name;
                };
                entryHead(item, edit, tag.id); list.append(item);
              }
            }
            function renderCredentials(credentials) {
              const list = $('#credentials'); list.replaceChildren();
              if (!credentials.length) emptyList(list, '还没有凭据，在上方签发订阅或发布密钥。');
              for (const credential of credentials) {
                const item = document.createElement('li'); item.className = 'entry';
                const detail = credential.allChannels
                  ? '全部频道' : `频道：${[...credential.channelIds].join(', ') || '无'}`;
                const tags = credential.allTags
                  ? '全部标签' : `标签：${[...credential.tagIds].join(', ') || '无'}`;
                const name = document.createElement('span'); name.className = 'entry-name'; name.textContent = credential.name;
                const kind = document.createElement('span'); kind.className = 'chip plain';
                kind.textContent = credential.kind === 'subscription' ? '订阅' : '发布密钥';
                const state = document.createElement('span');
                state.className = credential.isRevoked ? 'chip bad' : 'chip ok';
                state.textContent = credential.isRevoked ? '已撤销' : '有效';
                const head = document.createElement('div'); head.className = 'entry-head'; head.append(name, kind, state);
                const description = document.createElement('p'); description.className = 'entry-detail'; description.textContent = `${detail} / ${tags}`;
                item.append(head, description);
                const actions = document.createElement('div'); actions.className = 'actions'; item.append(actions);
                if (!credential.isRevoked && credential.id !== 'bootstrap-publisher') {
                  const edit = document.createElement('button');
                  edit.type = 'button'; edit.textContent = '修改';
                  edit.onclick = () => {
                    clearIssued();
                    editingId = credential.id;
                    const form = $('#credentialForm');
                    form.elements.name.value = credential.name;
                    form.elements.kind.value = credential.kind;
                    form.elements.kind.disabled = true;
                    form.elements.allChannels.checked = credential.allChannels;
                    form.elements.channelIds.value = [...credential.channelIds].join(', ');
                    form.elements.allTags.checked = credential.allTags;
                    form.elements.tagIds.value = [...credential.tagIds].join(', ');
                    form.querySelector('button[type=submit]').textContent = '保存修改';
                    $('#cancelEdit').hidden = false;
                    form.scrollIntoView({ block: 'center' });
                  };
                  const revoke = document.createElement('button');
                  revoke.type = 'button'; revoke.className = 'danger'; revoke.textContent = '撤销';
                  revoke.onclick = async () => {
                    if (!confirm(`撤销“${credential.name}”？`)) return;
                    try { await api(`/credentials/${encodeURIComponent(credential.id)}`, 'DELETE'); await load(); }
                    catch (error) { report(error); }
                  };
                  actions.append(edit, revoke);
                }
                list.append(item);
              }
            }
            $('#login').onsubmit = async (event) => {
              event.preventDefault();
              sessionStorage.setItem('adminToken', $('#adminToken').value);
              try { await load(); } catch (error) { $('#panel').hidden = true; setConnection('连接失败', 'bad'); report(error); }
            };
            $('#adminToken').value = sessionStorage.getItem('adminToken') || '';
            if ($('#adminToken').value) load().catch(error => { sessionStorage.removeItem('adminToken'); setConnection('连接失败', 'bad'); report(error); });
            $('#logout').onclick = () => {
              sessionStorage.removeItem('adminToken'); $('#adminToken').value = ''; $('#panel').hidden = true; setConnection('未连接');
              clearIssued(); $('#cancelEdit').click(); status.textContent = '已退出'; status.className = 'muted';
            };
            $('#dismissToken').onclick = clearIssued;
            $('#copyToken').onclick = async () => {
              try { await navigator.clipboard.writeText(issuedValue); status.textContent = '已复制'; status.className = 'ready'; }
              catch (error) { report(new Error('无法复制，请手动选择保存。' + error.message)); }
            };
            $('#settings').onsubmit = async (event) => {
              event.preventDefault();
              try { const form = formValues(event.currentTarget); await api('/settings', 'PUT', { name: form.name, retentionDays: Number(form.retentionDays) }); await load(); }
              catch (error) { report(error); }
            };
            $('#channelForm').onsubmit = async (event) => {
              event.preventDefault();
              const form = event.currentTarget;
              try { const values = formValues(form); await api(`/channels/${encodeURIComponent(values.id)}`, 'PUT', { name: values.name }); form.reset(); await load(); }
              catch (error) { report(error); }
            };
            $('#tagForm').onsubmit = async (event) => {
              event.preventDefault();
              const form = event.currentTarget;
              try { const values = formValues(form); await api(`/tags/${encodeURIComponent(values.id)}`, 'PUT', { name: values.name }); form.reset(); await load(); }
              catch (error) { report(error); }
            };
            $('#credentialForm').onsubmit = async (event) => {
              event.preventDefault();
              const form = event.currentTarget;
              const values = formValues(form);
              const body = {
                name: values.name, kind: form.elements.kind.value,
                allChannels: form.elements.allChannels.checked,
                channelIds: splitIds(values.channelIds || ''),
                allTags: form.elements.allTags.checked,
                tagIds: splitIds(values.tagIds || '')
              };
              try {
                if (editingId) {
                  await api(`/credentials/${encodeURIComponent(editingId)}`, 'PUT', body);
                  editingId = null;
                } else {
                  const issued = await api('/credentials', 'POST', body);
                  issuedValue = issued.credential.kind === 'subscription'
                    ? `${location.origin}/subscribe#token=${encodeURIComponent(issued.token)}` : issued.token;
                  $('#tokenResult').textContent = issuedValue;
                  $('#issuedResult').hidden = false;
                }
                form.reset(); form.elements.kind.disabled = false;
                form.querySelector('button[type=submit]').textContent = '签发凭据';
                $('#cancelEdit').hidden = true;
                await load();
              } catch (error) { report(error); }
            };
            $('#cancelEdit').onclick = () => {
              editingId = null;
              const form = $('#credentialForm'); form.reset(); form.elements.kind.disabled = false;
              form.querySelector('button[type=submit]').textContent = '签发凭据'; $('#cancelEdit').hidden = true;
            };
            for (const form of document.forms) {
              const submit = form.onsubmit;
              if (!submit) continue;
              form.onsubmit = async (event) => {
                event.preventDefault();
                if (form.dataset.busy) return;
                form.dataset.busy = 'true';
                const button = form.querySelector('button:not([type=button])'); button.disabled = true;
                try { await submit(event); }
                finally { delete form.dataset.busy; button.disabled = false; }
              };
            }
          </script>
        </body>
        </html>
        """;
}
