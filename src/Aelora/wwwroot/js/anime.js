import { $, esc, state, api, icon, run, modal, closeModal, empty, bytes, time, html, raw } from './core.js';
import { editSubscription } from './subscriptions.js';
import { addTask } from './downloads.js';
import { bindAnimeReview } from './anime-review.js';
let cards = [];
let search = '';
let day = '全部';
let badgeObserver;
let calendarRequest = 0;
// "calendar" browses Mikan; "search" queries the enabled download sources. Plain #anime always opens the calendar.
let mode = 'calendar';
// anime: Mikan bangumi matching the keyword, shown above the resource list ({q,items,error,expanded}; items is null while loading).
const finder = {
  q: '',
  title: '',
  source: 'all',
  category: '',
  filter: '',
  sources: [],
  results: null,
  anime: null,
  request: 0
};
const MAX_ROWS = 300;
const ANIME_PREVIEW = 6;
const weekdays = ['星期一', '星期二', '星期三', '星期四', '星期五', '星期六', '星期日'];
const today = () => weekdays[(new Date().getDay() + 6) % 7];
const dayOrder = value => {
  const index = weekdays.indexOf(value);
  return index < 0 ? 7 : index;
};
const orderedDays = items => [...new Set(items.map(c => c.day || '其他'))].sort((a, b) => dayOrder(a) - dayOrder(b));
const todayBadge = (value, today) => (value === today ? '<span class="anime-today">今天</span>' : '');
export async function anime() {
  const params = new URLSearchParams(location.hash.split('?')[1] || '');
  mode = params.get('mode') === 'search' ? 'search' : 'calendar';
  if (mode === 'calendar') {
    day = params.get('day') === 'today' ? today() : '全部';
    search = '';
  } else if (params.get('q') && params.get('q') !== finder.q) {
    Object.assign(finder, {
      q: params.get('q'),
      source: 'all',
      category: '',
      filter: '',
      title: '',
      results: null,
      anime: null
    });
  }
  state.leave = () => {
    badgeObserver?.disconnect();
    calendarRequest++;
    finder.request++;
  };
  $('#content').innerHTML = html`<section class="scenic-banner anime-hero">
      <div class="banner-kicker">${raw(icon('calendar'))}<span id="quarter"></span></div>
      <h1>发现番剧<span class="spark">${raw(icon('spark'))}</span></h1>
      <p id="anime-subtitle"></p>
    </section>
    <div class="anime-heading">
      <div class="segmented" role="tablist" aria-label="浏览方式">
        <button class="with-icon" type="button" role="tab" data-mode="calendar">${raw(icon('calendar'))}番剧日历</button>
        <button class="with-icon" type="button" role="tab" data-mode="search">${raw(icon('search'))}资源搜索</button>
      </div>
      <div class="toolbar" id="anime-tools"></div>
    </div><div id="anime-body"></div>`;
  $('.segmented').onclick = e => {
    const b = e.target.closest('[data-mode]');
    if (b && b.dataset.mode !== mode) run(() => switchMode(b.dataset.mode));
  };
  await renderMode();
}
function switchMode(next) {
  badgeObserver?.disconnect();
  mode = next;
  if (mode === 'calendar') day = '全部';
  history.replaceState(
    null,
    '',
    next === 'search' ? '#anime?mode=search' + (finder.q ? '&q=' + encodeURIComponent(finder.q) : '') : '#anime'
  );
  return renderMode();
}
async function renderMode() {
  document.querySelectorAll('.segmented [data-mode]').forEach(b => {
    const on = b.dataset.mode === mode;
    b.classList.toggle('active', on);
    b.setAttribute('aria-selected', String(on));
  });
  $('.anime-hero').hidden = mode === 'search';
  if (mode === 'search') {
    $('#anime-tools').innerHTML = '';
    await renderFinder();
    return;
  }
  const now = new Date();
  $('#anime-tools').innerHTML = html`<select id="anime-year" aria-label="年份">${raw(
    Array.from({ length: 12 }, (_, i) => now.getFullYear() - i)
      .map(y => html`<option value="${y}">${y} 年</option>`)
      .join('')
  )}</select><select id="anime-season" aria-label="季度">${raw(
    ['冬', '春', '夏', '秋']
      .map(
        (s, i) =>
          html`<option value="${s}" ${raw(i === Math.floor(now.getMonth() / 3) ? 'selected' : '')}>${s}季</option>`
      )
      .join('')
  )}</select><button id="anime-load" class="with-icon">${raw(icon('refresh'))}加载季度</button>`;
  $('#anime-body').innerHTML =
    html`<div class="calendar-bar"><div id="day-tabs" class="tabs" aria-label="放送日"></div><label class="inline-search">${raw(icon('search'))}<input id="anime-search" type="search" class="search" placeholder="筛选本季番剧" aria-label="搜索番剧" value="${search}"></label></div><div id="anime-results"><div class="loading">正在连接 Mikan…</div></div>`;
  $('#anime-search').oninput = e => {
    search = e.target.value;
    if ($('#day-tabs').children.length) render();
  };
  $('#anime-load').onclick = e => run(() => load(true), e.currentTarget);
  await load(false);
}
async function load(refresh) {
  const request = ++calendarRequest;
  const year = $('#anime-year').value;
  const season = $('#anime-season').value;
  $('#quarter').textContent = year + ' 年 · ' + season + '季';
  $('#anime-subtitle').textContent = '选择番剧，订阅字幕组自动追更';
  $('#day-tabs').replaceChildren();
  $('#anime-results').innerHTML = '<div class="loading">正在获取季度番剧…</div>';
  try {
    const data = await api('/anime?year=' + year + '&season=' + encodeURIComponent(season) + '&refresh=' + refresh);
    if (request !== calendarRequest || mode !== 'calendar' || !$('#day-tabs')) return;
    cards = data;
    const days = ['全部', ...new Set([...weekdays, ...orderedDays(cards)])];
    if (!days.includes(day)) day = '全部';
    $('#anime-subtitle').textContent =
      '全季 ' + cards.length + ' 部 · 今日 ' + cards.filter(c => c.day === today()).length + ' 部';
    $('#day-tabs').innerHTML = days.map(d => html`<button data-day="${d}">${d}</button>`).join('');
    $('#day-tabs').onclick = e => {
      const b = e.target.closest('[data-day]');
      if (b) {
        day = b.dataset.day;
        if (location.hash.includes('day=today')) history.replaceState(null, '', '#anime');
        render();
      }
    };
    render();
  } catch (error) {
    if (request === calendarRequest && state.page === 'anime' && $('#anime-results'))
      $('#anime-results').innerHTML =
        html`<div class="callout error">${error.message}<br>请在 <a href="#settings">设置中心</a> 的下载设置中检测 Mikan 站点或配置网络代理，然后重试。</div>`;
  }
}
function cardMarkup(c) {
  const unpublished = c.hasReleases === false;
  return html`<button class="anime-card${raw(unpublished ? ' unpublished' : '')}" data-anime="${c.id}"${raw(unpublished ? ' aria-label="' + esc(c.name + '，暂无字幕组发布，查看详情') + '"' : '')}><div class="poster calendar-poster">${raw(
    c.image ? html`<img loading="lazy" src="${c.image}" alt="" referrerpolicy="no-referrer">` : ''
  )}${raw(unpublished ? '<span>暂无字幕组发布</span>' : '')}<div class="anime-badges" aria-busy="${!unpublished}"></div><div class="anime-episode"></div></div><h3 title="${c.name}">${c.name}</h3></button>`;
}
function badgeMarkup(b) {
  return (
    (b.hot ? html`<b class="hot ${b.hot}" title="${b.groupCount} 个字幕组">Hot</b>` : '') +
    (b.updatedGroups ? html`<b class="updated" title="最近 24 小时更新的字幕组">${b.updatedGroups} 更新</b>` : '')
  );
}
// Calendar and search cards are never shown together, so one observer serves both.
function observeBadges(root, list) {
  badgeObserver?.disconnect();
  const observer = (badgeObserver = new IntersectionObserver(
    entries => {
      entries
        .filter(x => x.isIntersecting)
        .forEach(entry => {
          observer.unobserve(entry.target);
          const card = list.find(c => c.id === entry.target.dataset.anime);
          if (!card) return;
          const show = b => {
            if (!entry.target.isConnected) return;
            const badges = entry.target.querySelector('.anime-badges');
            badges.innerHTML = badgeMarkup(b);
            badges.setAttribute('aria-busy', 'false');
            entry.target.querySelector('.anime-episode').textContent = b.latestEpisode
              ? '第 ' + b.latestEpisode + ' 集'
              : '';
          };
          if (card.badges) {
            show(card.badges);
            return;
          }
          card.badgeRequest ??= api('/anime/' + card.id + '/badges')
            .then(b => (card.badges = b))
            .finally(() => (card.badgeRequest = null));
          card.badgeRequest.then(show).catch(() => {
            if (!entry.target.isConnected) return;
            const badges = entry.target.querySelector('.anime-badges');
            badges.title = '更新信息暂不可用';
            badges.setAttribute('aria-busy', 'false');
          });
        });
    },
    { rootMargin: '100px' }
  ));
  root.querySelectorAll('.anime-card[data-anime]:not(.unpublished)').forEach(card => observer.observe(card));
}
// Calendar cells and Mikan search results open the same detail dialog.
function bindCards(root, list) {
  root.querySelectorAll('.calendar-poster img').forEach(img => {
    img.onerror = () => img.remove();
  });
  root
    .querySelectorAll('[data-anime]')
    .forEach(b => (b.onclick = () => run(() => detail(list.find(c => c.id === b.dataset.anime)), b)));
  observeBadges(root, list);
}
function render() {
  const currentDay = today();
  $('#day-tabs')
    .querySelectorAll('[data-day]')
    .forEach(b => {
      const d = b.dataset.day;
      b.classList.toggle('active', d === day);
      b.setAttribute('aria-pressed', String(day === d));
      if (d === currentDay) b.setAttribute('aria-current', 'date');
      else b.removeAttribute('aria-current');
      b.innerHTML = esc(d) + todayBadge(d, currentDay);
    });
  const matches = cards.filter(
    c => (day === '全部' || (c.day || '其他') === day) && c.name.toLowerCase().includes(search.toLowerCase())
  );
  $('#anime-results').innerHTML = matches.length
    ? orderedDays(matches)
        .map(d => {
          const items = matches.filter(c => (c.day || '其他') === d);
          return html`<section class="anime-day" aria-label="${d}"><div class="anime-day-heading"><h2>${d}</h2>${raw(todayBadge(d, currentDay))}<span>${items.length} 部作品</span></div><div class="anime-grid">${raw(items.map(cardMarkup).join(''))}</div></section>`;
        })
        .join('')
    : empty(day !== '全部' && !search ? day + '暂无放送' : '没有找到相关作品', '试试其他放送日、季度或关键词。', 'tv');
  bindCards($('#anime-results'), cards);
}
function feedKey(value) {
  try {
    const url = new URL(value);
    url.hash = '';
    url.searchParams.sort();
    return url.href;
  } catch {
    return value;
  }
}
function subscriptionBadge(group, subscriptions) {
  const matches = subscriptions.filter(s => feedKey(s.url) === feedKey(group.url));
  if (!matches.length) return '';
  const nodes = matches
    .map(s => (state.config.nodes.find(n => n.id === s.nodeId)?.name || s.nodeId) + (s.enabled ? '' : '（已暂停）'))
    .join('、');
  return html`<span class="badge anime-subscribed" title="${'已添加至：' + nodes}">✓ 已订阅${raw(matches.every(s => !s.enabled) ? ' · 已暂停' : '')}</span>`;
}
// Some Mikan entries contain a translation and a second block headed [简介原文].
function synopsis(text) {
  const match = text.match(/^([\s\S]+?)\s*\[简介原文\]\s*([\s\S]+)$/);
  const primary = (match?.[1] || text).trim().replace(/\n(?:\s*\n)+/g, '\n\n');
  return html`<p class="pre" id="anime-summary">${primary}</p>${raw(match ? html`<details class="original-summary"><summary>查看简介原文</summary><p class="pre">${match[2].trim()}</p></details>` : '')}`;
}

async function detail(card) {
  const id = card.id;
  modal(card.name || '番剧详情', '<div class="loading">获取作品与字幕组…</div>');
  const loading = $('#modal-body .loading');
  let d, subscriptions;
  try {
    [d, subscriptions] = await Promise.all([api('/anime/' + id + '?generateAi=false'), api('/subscriptions')]);
  } catch (e) {
    if (loading.isConnected) $('#modal-body').innerHTML = html`<div class="callout error">${e.message}</div>`;
    return;
  }
  if (!loading.isConnected || !$('#modal').open) return;
  $('#modal-title').textContent = d.name;
  $('#modal-body').innerHTML =
    html`<div class="anime-overview">${raw(card.image ? html`<div class="poster calendar-poster"><img src="${card.image}" alt="" referrerpolicy="no-referrer"></div>` : '')}<div>${raw(synopsis(d.summary || d.tmdb?.overview || '源站暂未提供该番剧的简介。'))}${raw(
      d.tmdb
        ? html`<div class="detail-metrics"><div>${d.tmdb.score.toFixed(1)}<small>TMDB 评分 · ${d.tmdb.voteCount} 人</small></div><div>${d.tmdb.popularity.toFixed(0)}<small>TMDB 热度</small></div><div>${d.tmdb.firstAirDate || '—'}<small>首播日期</small></div></div><p class="hint">TMDB 匹配作品：${d.tmdb.name}。搜索匹配可能存在同名差异。</p>`
        : '<p class="hint">配置 TMDB API Key 后可显示真实评分、投票数与热度。</p>'
    )}<div class="toolbar"><button id="ai-review" class="with-icon">${raw(icon('spark'))}AI 评析</button><button id="translate-summary">翻译简介</button><a href="${card.url || '#'}" target="_blank" rel="noopener noreferrer">前往 Mikan ↗</a></div></div></div><div id="ai-review-content" style="margin-top:20px">${raw(d.review ? esc((d.review.score ?? '信息不足') + ' · ' + d.review.review) : '')}</div><h3 style="margin-top:25px">选择字幕组</h3>${raw(
      d.groups
        .map((g, i) => {
          const subscribed = subscriptionBadge(g, subscriptions);
          return html`<div class="file-row anime-group-row"><span class="anime-group-name">${g.name}${raw(subscribed)}</span><button data-feed="${i}">查看更新</button><button class="primary" data-sub="${i}">${subscribed ? '另建订阅' : '订阅'}</button></div>`;
        })
        .join('')
    )}${raw(d.groups.length ? '' : '<p class="hint" id="anime-groups-empty">暂无字幕组发布，发布后可查看更新和订阅。</p>')}<div class="anime-cross-source"><button type="button" id="search-sources" class="with-icon">${raw(icon('search'))}在其他下载源中搜索</button><span class="hint">用作品名在 ACG.RIP、Nyaa 等已启用的下载源中查找补充资源</span></div><div id="anime-feed"></div>`;
  const poster = $('.anime-overview img');
  if (poster) poster.onerror = () => poster.remove();
  $('#search-sources').onclick = () => {
    closeModal();
    run(() => openFinder(d.name));
  };
  bindAnimeReview(id, d.review, $('#ai-review'), $('#ai-review-content'), state.config.settings.autoReview);
  const summaryElement = $('#anime-summary');
  const translateButton = $('#translate-summary');
  const translate = () =>
    run(async () => {
      const r = await api('/anime/translate', 'POST', {
        text: d.originalSummary || d.summary || d.tmdb?.overview || ''
      });
      if (summaryElement.isConnected) summaryElement.textContent = r.text;
    }, translateButton);
  translateButton.onclick = translate;
  translateButton.disabled = !(d.originalSummary || d.summary || d.tmdb?.overview);
  if (state.config.settings.translateSummary && d.originalSummary && d.summary === d.originalSummary) translate();
  $('#modal-body')
    .querySelectorAll('[data-sub]')
    .forEach(
      b =>
        (b.onclick = () =>
          editSubscription({
            name: d.name + ' · ' + d.groups[b.dataset.sub].name,
            url: d.groups[b.dataset.sub].url,
            namePath: d.name,
            mikanId: d.id
          }))
    );
  $('#modal-body')
    .querySelectorAll('[data-feed]')
    .forEach(
      b =>
        (b.onclick = () =>
          run(async () => {
            const result = await api('/subscriptions/preview', 'POST', { url: d.groups[b.dataset.feed].url });
            $('#anime-feed').innerHTML = html`<h3 style="margin-top:24px">最新发布</h3><div class="file-list">${raw(
              result.items
                .map(
                  (x, i) =>
                    html`<div class="file-row"><span>${x.item.title}<br><small class="muted">${bytes(x.item.size)}</small></span><button data-download="${i}">下载</button></div>`
                )
                .join('')
            )}</div>`;
            $('#anime-feed')
              .querySelectorAll('[data-download]')
              .forEach(btn => (btn.onclick = () => addTask(result.items[btn.dataset.download].item.url)));
          }, b))
    );
}

// Resource search: built-in sites (Mikan included) and Torznab indexers, merged and sorted by publish time. Mikan bangumi matches are listed above.
async function openFinder(title) {
  Object.assign(finder, { q: title, title, source: 'all', category: '', filter: '', results: null, anime: null });
  badgeObserver?.disconnect();
  mode = 'search';
  history.replaceState(null, '', '#anime?mode=search&q=' + encodeURIComponent(title));
  await renderMode();
}
async function renderFinder() {
  $('#anime-body').innerHTML = '<div class="loading">正在读取下载源…</div>';
  try {
    finder.sources = await api('/anime/sources');
  } catch (error) {
    if (mode === 'search' && $('#anime-body'))
      $('#anime-body').innerHTML = html`<div class="callout error">${error.message}</div>`;
    return;
  }
  if (state.page !== 'anime' || mode !== 'search' || !$('#anime-body')) return;
  if (!finder.sources.length) {
    $('#anime-body').innerHTML = html`<div class="panel">${raw(
      empty(
        '尚未启用下载源',
        '前往「设置中心 → 资源搜索源」启用 Mikan、ACG.RIP、Nyaa、动漫花园，或添加 Prowlarr / Jackett。',
        'tv'
      )
    )}<p style="text-align:center;margin-top:-30px;padding-bottom:30px"><a href="#settings">前往设置 →</a></p></div>`;
    return;
  }
  if (finder.source !== 'all' && !finder.sources.some(s => s.id === finder.source)) finder.source = 'all';
  $('#anime-body').innerHTML =
    html`<form id="finder-form" class="finder-form" role="search"><input id="finder-q" name="q" type="search" required maxlength="100" aria-label="搜索关键词" placeholder="作品名、字幕组或关键词，例如：葬送的芙莉莲 1080p" value="${finder.q}"><select id="finder-source" aria-label="下载源"><option value="all">全部已启用源（${finder.sources.length}）</option>${raw(
      finder.sources
        .map(s => html`<option value="${s.id}" ${raw(s.id === finder.source ? 'selected' : '')}>${s.name}</option>`)
        .join('')
    )}</select><select id="finder-category" aria-label="分类" hidden></select><select id="finder-filter" aria-label="筛选" hidden></select><button type="submit" class="primary">搜索</button></form><p class="hint finder-hint">关键词越短结果越多。部分站点在大陆需要配置网络代理或镜像地址；遇到人机验证时可改用镜像，或通过 Prowlarr / Jackett 接入。</p><div id="finder-summary" class="finder-summary"></div><div id="finder-anime"></div><div id="finder-results"></div>`;
  const fill = () => {
    const source = finder.sources.find(s => s.id === $('#finder-source').value);
    for (const [id, key] of [
      ['#finder-category', 'categories'],
      ['#finder-filter', 'filters']
    ]) {
      const options = source?.[key] || [];
      const select = $(id);
      const current = key === 'categories' ? finder.category : finder.filter;
      select.hidden = !options.length;
      select.innerHTML = options
        .map(o => html`<option value="${o.value}" ${raw(o.value === current ? 'selected' : '')}>${o.label}</option>`)
        .join('');
    }
  };
  fill();
  $('#finder-source').onchange = () => {
    finder.category = '';
    finder.filter = '';
    fill();
  };
  $('#finder-form').onsubmit = e => {
    e.preventDefault();
    searchSources();
  };
  if (finder.results && finder.results.q === finder.q) {
    renderResults();
    if (finder.anime?.q === finder.q) renderAnime();
  } else if (finder.q) await searchSources();
  else
    $('#finder-results').innerHTML = html`<div class="panel">${raw(
      empty(
        '搜索全网资源',
        '输入作品名称，在已启用的下载源中查找资源，可直接下载，或把搜索结果转为订阅自动追更。',
        'tv'
      )
    )}</div>`;
}
async function searchSources(refresh = false) {
  const q = $('#finder-q').value.trim();
  if (!q) {
    $('#finder-q').reportValidity();
    return;
  }
  const source = $('#finder-source').value;
  Object.assign(finder, {
    q,
    source,
    category: $('#finder-category').hidden ? '' : $('#finder-category').value,
    filter: $('#finder-filter').hidden ? '' : $('#finder-filter').value
  });
  history.replaceState(null, '', '#anime?mode=search&q=' + encodeURIComponent(q));
  const params = new URLSearchParams({ source, q });
  if (source !== 'all') {
    if (finder.category) params.set('category', finder.category);
    if (finder.filter) params.set('filter', finder.filter);
  }
  if (refresh) params.set('refresh', 'true');
  const token = ++finder.request;
  const button = $('#finder-form [type=submit]');
  button.disabled = true;
  $('#finder-summary').innerHTML = '';
  $('#finder-results').innerHTML =
    html`<div class="loading">正在搜索 ${raw(source === 'all' ? finder.sources.length : 1)} 个下载源…</div>`;
  // Bangumi matches load on their own, so a slow download site never holds them back.
  finder.anime = null;
  if ((source === 'all' || source === 'mikan') && finder.sources.some(s => s.id === 'mikan'))
    searchAnime(q, refresh, token);
  else renderAnime();
  try {
    const results = await api('/anime/search?' + params);
    if (token !== finder.request || !$('#finder-results')) return;
    finder.results = { q, results };
    renderResults();
  } catch (error) {
    if (token === finder.request && $('#finder-results'))
      $('#finder-results').innerHTML = html`<div class="callout error">${error.message}</div>`;
  } finally {
    if (button.isConnected) button.disabled = false;
  }
}
async function searchAnime(q, refresh, token) {
  finder.anime = { q, items: null };
  renderAnime();
  let found;
  try {
    found = {
      q,
      items: await api('/anime/mikan/search?' + new URLSearchParams(refresh ? { q, refresh: 'true' } : { q }))
    };
  } catch (error) {
    found = { q, items: [], error: error.message };
  }
  if (token !== finder.request) return;
  finder.anime = found;
  renderAnime();
}
function renderAnime() {
  const box = $('#finder-anime');
  const found = finder.anime;
  if (!box) return;
  if (!found || (found.items?.length === 0 && !found.error)) {
    box.innerHTML = '';
    return;
  }
  const heading = note => html`<div class="anime-day-heading"><h2>Mikan 番剧</h2>${raw(note)}</div>`;
  if (!found.items) {
    box.innerHTML = html`<section class="finder-anime" aria-busy="true">${raw(heading('<span>正在搜索番剧…</span>'))}</section>`;
    return;
  }
  if (found.error) {
    box.innerHTML = html`<section class="finder-anime">${raw(heading(html`<span class="error">番剧搜索失败：${found.error}</span>`))}</section>`;
    return;
  }
  const more = found.items.length > ANIME_PREVIEW;
  const shown = more && !found.expanded ? found.items.slice(0, ANIME_PREVIEW) : found.items;
  box.innerHTML = html`<section class="finder-anime" aria-label="Mikan 番剧">${raw(heading(html`<span>${found.items.length} 部作品 · 点击查看字幕组、订阅与 AI 评析</span>`))}<div class="anime-grid">${raw(shown.map(cardMarkup).join(''))}</div>${raw(
    more
      ? html`<button type="button" class="compact quiet finder-anime-more" aria-expanded="${!!found.expanded}">${raw(found.expanded ? '收起' : '显示全部 ' + found.items.length + ' 部')}</button>`
      : ''
  )}</section>`;
  bindCards(box, found.items);
  if (more)
    box.querySelector('.finder-anime-more').onclick = () => {
      found.expanded = !found.expanded;
      renderAnime();
    };
}
function renderResults() {
  const results = finder.results.results;
  $('#finder-summary').innerHTML = html`${raw(
    results
      .map(
        (r, i) =>
          html`<div class="finder-source${raw(r.error ? ' failed' : '')}" data-source="${r.sourceId}"><div><strong>${r.sourceName}</strong><span>${raw(r.error ? esc(r.error) : r.items.length + ' 条结果')}</span></div>${raw(
            !r.error && r.subscribeRssUrl
              ? html`<button type="button" class="compact" data-subscribe="${i}" title="以此搜索结果创建订阅，自动下载之后发布的新资源">＋ 订阅</button>`
              : ''
          )}</div>`
      )
      .join('')
  )}<button type="button" class="compact quiet" id="finder-refresh">↻ 重新搜索</button>`;
  const rows = results
    .flatMap(r => r.items.map(item => ({ item, source: r })))
    .sort((a, b) => (Date.parse(b.item.published) || 0) - (Date.parse(a.item.published) || 0));
  $('#finder-results').innerHTML = rows.length
    ? html`<div class="panel finder-list">${raw(
        rows
          .slice(0, MAX_ROWS)
          .map((row, i) => {
            const x = row.item;
            const meta = [bytes(x.size)];
            if (x.seeders != null) meta.push('做种 ' + x.seeders + (x.leechers != null ? ' · 下载 ' + x.leechers : ''));
            if (x.published) meta.push(time(x.published));
            if (x.category) meta.push(x.category);
            return html`<div class="finder-row"><div class="finder-main"><div class="finder-title"><span title="${x.title}">${x.title || '（无标题）'}</span></div><div class="finder-meta"><span class="badge finder-badge">${row.source.sourceName}</span>${raw(meta.map(m => html`<span>${m}</span>`).join(''))}</div></div><div class="finder-actions">${raw(
              /^https?:\/\//i.test(x.pageUrl || '')
                ? html`<a href="${x.pageUrl}" target="_blank" rel="noopener noreferrer">原帖 ↗</a>`
                : ''
            )}<button type="button" class="primary compact" data-download="${i}">下载</button></div></div>`;
          })
          .join('')
      )}</div>${raw(
        rows.length > MAX_ROWS
          ? html`<p class="hint">共 ${rows.length} 条，仅显示最新的 ${MAX_ROWS} 条，请缩小关键词范围。</p>`
          : ''
      )}`
    : html`<div class="panel">${raw(empty('没有找到资源', '换个关键词试试，例如去掉集数或画质，或切换到其他下载源。', 'tv'))}</div>`;
  $('#finder-results')
    .querySelectorAll('[data-download]')
    .forEach(b => (b.onclick = () => addTask(rows[b.dataset.download].item.url)));
  $('#finder-summary')
    .querySelectorAll('[data-subscribe]')
    .forEach(
      b =>
        (b.onclick = () => {
          const r = results[b.dataset.subscribe];
          editSubscription({
            name: finder.q + ' · ' + r.sourceName,
            url: r.subscribeRssUrl,
            namePath: finder.title && finder.title === finder.q ? finder.title : ''
          });
        })
    );
  $('#finder-refresh').onclick = () => searchSources(true);
}
