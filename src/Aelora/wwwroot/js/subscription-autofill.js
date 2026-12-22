import { state, api } from './core.js';

export function autofillButton() {
  return '<div class="sub-ai-tools"><button type="button" id="sub-ai-fill" class="sub-ai-fill" disabled aria-describedby="sub-ai-status"><span class="sub-ai-spark" aria-hidden="true"><svg viewBox="0 0 32 32" fill="none"><path class="ai-star-main" d="m17 4 3.2 8.8L29 16l-8.8 3.2L17 28l-3.2-8.8L5 16l8.8-3.2L17 4Z" fill="currentColor"/><path class="ai-star-small" d="m6 2 1.4 3.6L11 7 7.4 8.4 6 12 4.6 8.4 1 7l3.6-1.4L6 2Zm21 22 1 2.5 2.5 1-2.5 1L27 31l-1-2.5-2.5-1 2.5-1L27 24Z" fill="currentColor"/></svg></span><span data-ai-label>AI 补全信息</span><span class="sub-ai-dots" aria-hidden="true"><i></i><i></i><i></i></span></button><p id="sub-ai-status" class="hint" role="status" aria-live="polite"></p></div>';
}

function httpUrl(value) {
  try {
    const url = new URL(value.trim());
    return ['http:', 'https:'].includes(url.protocol) && !url.username && !url.password;
  } catch {
    return false;
  }
}

export function bindAutofill(form) {
  const button = form.querySelector('#sub-ai-fill');
  const status = form.querySelector('#sub-ai-status');
  const label = button.querySelector('[data-ai-label]');
  const url = form.elements.url;
  const fields = ['namePath', 'season', 'name'].map(name => form.elements[name]);
  let busy = false,
    revision = 0,
    completed = false;
  const configured = () => {
    const settings = state.config.settings;
    const profile = settings.aiProfiles.find(p => p.id === settings.selectedAiId) || settings.aiProfiles[0];
    return profile && profile.apiKey?.trim() && profile.modelName?.trim() && httpUrl(profile.baseUrl || '');
  };
  function update(message = '', error = false) {
    const ready = httpUrl(url.value) && !!configured();
    button.disabled = busy || !!form.dataset.previewing || !ready;
    button.classList.toggle('ready', ready && !busy && !completed);
    button.classList.toggle('working', busy);
    button.classList.toggle('completed', completed && !busy);
    button.setAttribute('aria-busy', String(busy));
    label.textContent = busy ? '正在识别…' : completed ? '已补全信息' : 'AI 补全信息';
    status.classList.toggle('error-text', error);
    status.textContent =
      message ||
      (busy
        ? '正在读取 RSS 并整理作品信息…'
        : !configured()
          ? '先在设置中配置并启用 AI 模型'
          : !httpUrl(url.value)
            ? '填写 RSS 地址后，自动识别作品名、季度和订阅名称'
            : '根据 RSS 补全三项信息，填入后可继续修改');
  }
  form.addEventListener('input', event => {
    if (event.target === url || fields.includes(event.target)) {
      revision++;
      completed = false;
      update();
    }
  });
  form.addEventListener('focusin', () => {
    if (!busy) update();
  });
  form.addEventListener('subscription-idle', () => update());
  form.addEventListener(
    'submit',
    event => {
      if (busy) {
        event.preventDefault();
        event.stopImmediatePropagation();
      }
    },
    true
  );
  const modal = form.closest('dialog');
  modal.addEventListener(
    'close',
    () => {
      revision++;
    },
    { once: true }
  );
  button.onclick = async () => {
    if (button.disabled || form.dataset.previewing) return;
    const requestedUrl = url.value.trim();
    const requestedRevision = revision;
    busy = true;
    completed = false;
    form.dataset.aiFilling = 'true';
    const submit = form.querySelector('[type=submit]');
    submit.disabled = true;
    update();
    try {
      const result = await api('/subscriptions/autofill', 'POST', { url: requestedUrl });
      if (!form.isConnected || !modal.open) return;
      if (revision !== requestedRevision) {
        update('内容已更改，已忽略本次结果；可以重新补全。');
        return;
      }
      if (
        typeof result.namePath !== 'string' ||
        !result.namePath.trim() ||
        typeof result.name !== 'string' ||
        !result.name.trim() ||
        !Number.isInteger(result.season) ||
        result.season < 0 ||
        result.season > 999
      )
        throw new Error('AI 返回的信息不完整，请重试');
      for (const [index, input] of fields.entries()) {
        input.value = result[input.name];
        input.dispatchEvent(new Event('input', { bubbles: true }));
        const field = input.closest('label');
        field.style.setProperty('--ai-fill-delay', index * 120 + 'ms');
        field.classList.remove('ai-field-filled');
        void field.offsetWidth;
        field.classList.add('ai-field-filled');
        setTimeout(() => field.classList.remove('ai-field-filled'), 1900);
      }
      completed = true;
      update('已填入作品名、季度和订阅名称，请核对后保存。');
    } catch (error) {
      if (form.isConnected && modal.open) update(error.message, true);
    } finally {
      busy = false;
      delete form.dataset.aiFilling;
      submit.disabled = false;
      update(status.textContent, status.classList.contains('error-text'));
    }
  };
  update();
}
