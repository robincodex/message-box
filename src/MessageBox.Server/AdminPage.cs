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
            :root { color-scheme: light dark; font: 15px/1.5 system-ui, sans-serif; }
            body { max-width: 1080px; margin: 32px auto; padding: 0 20px; }
            h1, h2 { line-height: 1.2; }
            section { margin: 20px 0; padding: 18px; border: 1px solid #8886; border-radius: 12px; }
            form, .row { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
            input, select, button { font: inherit; padding: 7px 10px; }
            input[type="text"], input[type="password"], input[type="number"] { min-width: 150px; }
            li { margin: 9px 0; }
            .muted { opacity: .7; }
            .error { color: #d33; white-space: pre-wrap; }
            pre { overflow-wrap: anywhere; white-space: pre-wrap; }
            #tokenResult { padding: 12px; background: #8882; border-radius: 8px; }
            label { margin-right: 8px; }
          </style>
        </head>
        <body>
          <h1>消息站管理</h1>
          <form id="login">
            <label for="adminToken">管理员令牌</label>
            <input id="adminToken" type="password" autocomplete="current-password" required>
            <button>连接</button>
            <button id="logout" type="button">退出</button>
          </form>
          <p id="status" class="muted" role="status">请输入管理员令牌。</p>
          <main id="panel" hidden>
            <section>
              <h2>消息站</h2>
              <form id="settings">
                <label>名称 <input name="name" required maxlength="120"></label>
                <label>保留天数 <input name="retentionDays" type="number" min="1" max="36500" required></label>
                <button>保存</button>
              </form>
            </section>
            <section>
              <h2>频道</h2>
              <form id="channelForm">
                <input name="id" placeholder="固定标识" required>
                <input name="name" placeholder="显示名称" maxlength="120" required>
                <button>保存频道</button>
              </form>
              <ul id="channels"></ul>
              <p class="muted">频道标签只限制发送；订阅标签是筛选条件，不隔离消息内容。</p>
            </section>
            <section>
              <h2>标签</h2>
              <form id="tagForm">
                <input name="id" placeholder="固定标识" required>
                <input name="name" placeholder="显示名称" maxlength="120" required>
                <button>保存标签</button>
              </form>
              <ul id="tags"></ul>
            </section>
            <section>
              <h2>订阅和 API 密钥</h2>
              <form id="credentialForm">
                <input name="name" placeholder="名称" maxlength="120" required>
                <select name="kind">
                  <option value="subscription">订阅</option>
                  <option value="publisher">API 密钥</option>
                </select>
                <label><input name="allChannels" type="checkbox"> 全部频道（含以后新增）</label>
                <input name="channelIds" placeholder="频道标识，以逗号分隔">
                <label><input name="allTags" type="checkbox"> 全部标签（含以后新增）</label>
                <input name="tagIds" placeholder="标签标识；无标签消息填 uncategorized">
                <button type="submit">签发凭据</button>
                <button id="cancelEdit" type="button" hidden>取消修改</button>
              </form>
              <pre id="tokenResult" hidden></pre>
              <ul id="credentials"></ul>
              <p class="muted">订阅按任一选中标签匹配；发布密钥必须获准消息中的每个标签。令牌仅在签发时显示一次。</p>
            </section>
          </main>
          <script>
            const $ = (selector) => document.querySelector(selector);
            const status = $('#status');
            let editingId = null;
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
            function showReady() { status.textContent = '已连接'; status.className = 'muted'; $('#panel').hidden = false; }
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
              showReady();
            }
            function renderChannels(channels, tags) {
              const list = $('#channels'); list.replaceChildren();
              for (const channel of channels) {
                const item = document.createElement('li');
                const title = document.createElement('button');
                title.type = 'button'; title.textContent = `${channel.id} — ${channel.name}`;
                title.onclick = () => {
                  $('#channelForm').elements.id.value = channel.id;
                  $('#channelForm').elements.name.value = channel.name;
                };
                item.append(title, document.createTextNode(' 允许标签：'));
                const selected = new Set(channel.tagIds);
                for (const tag of tags) {
                  const label = document.createElement('label');
                  const checkbox = document.createElement('input');
                  checkbox.type = 'checkbox'; checkbox.value = tag.id; checkbox.checked = selected.has(tag.id);
                  label.append(checkbox, document.createTextNode(tag.name));
                  item.append(label);
                }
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
              for (const tag of tags) {
                const item = document.createElement('li');
                const edit = document.createElement('button');
                edit.type = 'button'; edit.textContent = `${tag.id} — ${tag.name}`;
                edit.onclick = () => {
                  $('#tagForm').elements.id.value = tag.id;
                  $('#tagForm').elements.name.value = tag.name;
                };
                item.append(edit); list.append(item);
              }
            }
            function renderCredentials(credentials) {
              const list = $('#credentials'); list.replaceChildren();
              for (const credential of credentials) {
                const item = document.createElement('li');
                const detail = credential.allChannels
                  ? '全部频道' : `频道：${[...credential.channelIds].join(', ') || '无'}`;
                const tags = credential.allTags
                  ? '全部标签' : `标签：${[...credential.tagIds].join(', ') || '无'}`;
                item.append(document.createTextNode(
                  `${credential.name}（${credential.kind}；${detail}；${tags}）${credential.isRevoked ? '［已撤销］' : ''} `
                ));
                if (!credential.isRevoked && credential.id !== 'bootstrap-publisher') {
                  const edit = document.createElement('button');
                  edit.type = 'button'; edit.textContent = '修改';
                  edit.onclick = () => {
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
                  };
                  const revoke = document.createElement('button');
                  revoke.type = 'button'; revoke.textContent = '撤销';
                  revoke.onclick = async () => {
                    if (!confirm(`撤销“${credential.name}”？`)) return;
                    try { await api(`/credentials/${encodeURIComponent(credential.id)}`, 'DELETE'); await load(); }
                    catch (error) { report(error); }
                  };
                  item.append(edit, revoke);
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
            $('#logout').onclick = () => { sessionStorage.removeItem('adminToken'); $('#adminToken').value = ''; $('#panel').hidden = true; status.textContent = '已退出'; };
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
                  $('#tokenResult').textContent = `请立即复制并保存此令牌：\n${issued.token}`;
                  $('#tokenResult').hidden = false;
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
          </script>
        </body>
        </html>
        """;
}
