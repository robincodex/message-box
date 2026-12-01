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
              color-scheme: dark; font: 14px/1.6 "Segoe UI", "Microsoft YaHei", system-ui, sans-serif;
              --base: #111416; --surface: #191d20; --input: #121618; --line: #343c41;
              --text: #e6edef; --muted: #a4b0b7; --accent: #88ccbb;
            }
            * { box-sizing: border-box; }
            [hidden] { display: none !important; }
            body { margin: 0; background: var(--base); color: var(--text); }
            button, input, select { font: inherit; }
            button { cursor: pointer; white-space: nowrap; border: 1px solid #48545a; border-radius: 6px;
              background: #273035; color: var(--text); padding: 9px 15px; font-weight: 600; }
            button:hover { background: #354249; border-color: #70838c; }
            button:active { transform: translateY(1px); }
            button:disabled { cursor: wait; opacity: .6; }
            :focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; }
            input, select { min-width: 0; width: 100%; color: var(--text); background: var(--input);
              border: 1px solid #48545a; border-radius: 6px; padding: 10px 12px; }
            input::placeholder { color: #99a6ae; }
            input[type="checkbox"] { width: 16px; height: 16px; margin: 0; accent-color: var(--accent); flex: 0 0 auto; }
            h1, h2, p { margin: 0; }
            h1 { font-size: 24px; letter-spacing: -.5px; line-height: 1.4; }
            h2 { font-size: 17px; font-weight: 600; }
            a { color: var(--accent); text-decoration: none; }
            a:hover { text-decoration: underline; }
            .shell { max-width: 1320px; margin: auto; padding: 36px 36px 72px; }
            .topbar { display: flex; justify-content: space-between; align-items: center; gap: 20px;
              border-bottom: 1px solid var(--line); padding-bottom: 26px; margin-bottom: 24px; }
            .brand { display: flex; align-items: center; gap: 14px; }
            .mark { width: 42px; height: 42px; display: grid; place-items: center; border: 1px solid #56766e;
              border-radius: 8px; color: var(--accent); font: 22px/1 Consolas, monospace; background: #1b2b28; }
            .muted, .hint { color: var(--muted); }
            .hint { font-size: 12px; font-weight: 400; }
            .connection { border: 1px solid var(--line); border-radius: 8px; background: var(--surface); padding: 20px 24px; }
            #login { display: grid; grid-template-columns: minmax(160px, 1fr) auto auto; align-items: end; gap: 10px; }
            #status { margin-top: 12px; min-height: 23px; overflow-wrap: anywhere; }
            .error { color: #ffb4ad; white-space: pre-wrap; }
            .ready { color: var(--accent); }
            #panel { display: grid; grid-template-columns: 1fr 1fr; gap: 20px; margin-top: 24px; }
            section { min-width: 0; background: var(--surface); border: 1px solid var(--line); border-radius: 8px; }
            .section-head { padding: 20px 24px; border-bottom: 1px solid var(--line);
              display: flex; align-items: center; gap: 10px; }
            .count { color: var(--muted); font: 12px Consolas, monospace; }
            .section-body { padding: 22px 24px; }
            .wide { grid-column: 1 / -1; }
            form.editor { display: grid; grid-template-columns: 1fr 1fr; align-items: end; gap: 16px; }
            label.field { display: flex; flex-direction: column; gap: 7px; color: #c5d0d5; font-weight: 500; }
            label.check { display: flex; align-items: center; gap: 8px; min-height: 24px; color: #c5d0d5; }
            .actions { display: flex; flex-wrap: wrap; gap: 8px; }
            .primary { color: #10251f; background: var(--accent); border-color: var(--accent); }
            .primary:hover { background: #a3ddce; border-color: #a3ddce; }
            ul { list-style: none; padding: 0; margin: 22px 0 0; }
            li { padding: 16px 0; border-top: 1px solid var(--line); overflow-wrap: anywhere; }
            li .entry-title { display: block; padding: 0; border: 0; background: none; text-align: left;
              font-weight: 600; color: var(--text); margin-bottom: 12px; }
            .entry-title:hover { color: var(--accent); }
            .tag-options { display: flex; align-items: center; flex-wrap: wrap; gap: 10px 18px; margin: 10px 0; }
            .tag-options label { display: flex; align-items: center; gap: 6px; }
            .entry-detail { color: var(--muted); margin: 4px 0 12px; font-size: 13px; }
            .entry-name { font-weight: 600; }
            .badge { display: inline-block; font-size: 11px; color: var(--accent); border: 1px solid #43645b;
              padding: 1px 7px; border-radius: 4px; margin-left: 9px; vertical-align: 1px; }
            .danger { color: #ffb4ad; }
            .empty { color: var(--muted); padding: 20px 0 0; font-size: 13px; }
            .note { margin-top: 16px; color: var(--muted); font-size: 12px; }
            #issuedResult { border: 1px solid #507c6f; background: #172a25; border-radius: 6px; padding: 16px; margin-top: 20px; }
            pre { overflow-wrap: anywhere; white-space: pre-wrap; font: 12px/1.8 Consolas, monospace; margin: 8px 0 14px; }
            #settings { grid-template-columns: minmax(160px, 1fr) 160px auto; }
            @media (max-width: 767px) {
              .shell { padding: 20px 16px 40px; }
              .topbar { align-items: flex-start; }
              .topbar > .muted { display: none; }
              #panel { grid-template-columns: 1fr; }
              .section-head, .section-body, .connection { padding: 18px; }
              form.editor, #settings { grid-template-columns: 1fr; }
              #login { grid-template-columns: 1fr 1fr; }
              #login .field { grid-column: 1 / -1; }
            }
          </style>
        </head>
        <body>
          <div class="shell">
          <header class="topbar">
            <div class="brand"><div class="mark" aria-hidden="true">#</div><div>
              <h1>消息站管理</h1><p class="muted">MessageBox / 控制台</p>
            </div></div>
            <span class="muted">集中管理，按需订阅</span>
          </header>
          <div class="connection">
          <form id="login">
            <label class="field" for="adminToken">管理员令牌
              <input id="adminToken" type="password" autocomplete="current-password" placeholder="输入管理员令牌" required>
            </label>
            <button class="primary">连接</button>
            <button id="logout" type="button">退出</button>
          </form>
          <p id="status" class="muted" role="status">请输入管理员令牌。</p>
          </div>
          <main id="panel" hidden>
            <section class="wide">
              <div class="section-head"><h2>消息站</h2></div>
              <div class="section-body">
              <form id="settings" class="editor">
                <label class="field">名称 <input name="name" required maxlength="120"></label>
                <label class="field">保留天数 <input name="retentionDays" type="number" min="1" max="36500" required></label>
                <button class="primary">保存</button>
              </form>
              </div>
            </section>
            <section>
              <div class="section-head"><h2>频道</h2><span class="count" id="channelCount"></span></div>
              <div class="section-body">
              <form id="channelForm" class="editor">
                <label class="field">固定标识<input name="id" placeholder="例如 general" pattern="[a-z0-9_\-]+" required></label>
                <label class="field">显示名称<input name="name" placeholder="例如 常规" maxlength="120" required></label>
                <div class="actions wide"><button>保存频道</button></div>
              </form>
              <ul id="channels"></ul>
              <p class="note">频道标签限制发送；订阅标签只筛选消息，不隔离正文。</p>
              </div>
            </section>
            <section>
              <div class="section-head"><h2>标签</h2><span class="count" id="tagCount"></span></div>
              <div class="section-body">
              <form id="tagForm" class="editor">
                <label class="field">固定标识<input name="id" placeholder="例如 build" pattern="[a-z0-9_\-]+" required></label>
                <label class="field">显示名称<input name="name" placeholder="例如 构建" maxlength="120" required></label>
                <div class="actions wide"><button>保存标签</button></div>
              </form>
              <ul id="tags"></ul>
              </div>
            </section>
            <section class="wide">
              <div class="section-head"><h2>订阅和 API 密钥</h2><span class="count" id="credentialCount"></span></div>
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
            function showReady() { status.textContent = '已连接'; status.className = 'ready'; $('#panel').hidden = false; }
            function clearIssued() { issuedValue = ''; $('#tokenResult').textContent = ''; $('#issuedResult').hidden = true; }
            function emptyList(list, text) {
              const item = document.createElement('li'); item.className = 'empty'; item.textContent = text; list.append(item);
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
                const item = document.createElement('li');
                const title = document.createElement('button');
                title.type = 'button'; title.className = 'entry-title'; title.textContent = `# ${channel.name} (${channel.id})`;
                title.onclick = () => {
                  $('#channelForm').elements.id.value = channel.id;
                  $('#channelForm').elements.name.value = channel.name;
                };
                item.append(title);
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
                const item = document.createElement('li');
                const edit = document.createElement('button');
                edit.type = 'button'; edit.className = 'entry-title'; edit.textContent = `${tag.name} (${tag.id})`;
                edit.onclick = () => {
                  $('#tagForm').elements.id.value = tag.id;
                  $('#tagForm').elements.name.value = tag.name;
                };
                item.append(edit); list.append(item);
              }
            }
            function renderCredentials(credentials) {
              const list = $('#credentials'); list.replaceChildren();
              if (!credentials.length) emptyList(list, '还没有凭据，在上方签发订阅或发布密钥。');
              for (const credential of credentials) {
                const item = document.createElement('li');
                const detail = credential.allChannels
                  ? '全部频道' : `频道：${[...credential.channelIds].join(', ') || '无'}`;
                const tags = credential.allTags
                  ? '全部标签' : `标签：${[...credential.tagIds].join(', ') || '无'}`;
                const name = document.createElement('span'); name.className = 'entry-name'; name.textContent = credential.name;
                const badge = document.createElement('span'); badge.className = 'badge';
                badge.textContent = credential.isRevoked ? '已撤销' : credential.kind === 'subscription' ? '订阅' : '发布密钥';
                const description = document.createElement('p'); description.className = 'entry-detail'; description.textContent = `${detail} / ${tags}`;
                item.append(name, badge, description);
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
              try { await load(); } catch (error) { $('#panel').hidden = true; report(error); }
            };
            $('#adminToken').value = sessionStorage.getItem('adminToken') || '';
            if ($('#adminToken').value) load().catch(error => { sessionStorage.removeItem('adminToken'); report(error); });
            $('#logout').onclick = () => {
              sessionStorage.removeItem('adminToken'); $('#adminToken').value = ''; $('#panel').hidden = true;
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
