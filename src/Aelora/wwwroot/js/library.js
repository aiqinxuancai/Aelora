import {
  $,
  icon,
  esc,
  state,
  api,
  run,
  toast,
  modal,
  closeModal,
  heading,
  empty,
  bytes,
  field,
  html,
  raw
} from './core.js';
import {
  episodeLabel,
  episodeNumber,
  episodeTitle,
  clock,
  percent,
  resumable,
  externalMenu,
  bindExternal,
  seriesPlaylist
} from './media.js';

// The search, sort and filter survive visits to a work and back.
const view = { q: '', sort: 'updated', filter: 'all', from: '#library', fromLabel: '媒体库' };
let token = 0;
let timer = 0;
let overview = null;
let mode = null;
let observer = null;
const STATUS = { Pending: '获取中', Unmatched: '未匹配', Failed: '获取失败' };
const SOURCE = {
  Manual: '手动指定',
  Subscription: '订阅记录',
  Mikan: 'Mikan 番剧页',
  Search: '名称搜索',
  Ai: 'AI 刮削'
};
const CATEGORY = { Anime: '番剧', Series: '剧集', Movie: '电影' };
// #library/{slug} lists every work of a kind; any other #library/{id} is a work.
const SLUGS = { all: 'all', anime: 'Anime', series: 'Series', movie: 'Movie' };
const slug = category => Object.keys(SLUGS).find(k => SLUGS[k] === category);
const SOURCES = { bangumi: 'Bangumi', tmdb: 'TMDB', 'tmdb-movie': 'TMDB', ai: 'AI 整理' };
const KINDS = [
  ['Episode', '正片'],
  ['Special', '特别篇'],
  ['Extra', '花絮']
];
const SORTS = [
  ['updated', '最近更新'],
  ['played', '最近观看'],
  ['added', '最近入库'],
  ['title', '名称'],
  ['score', '评分']
];
const FILTERS = [
  ['all', '全部作品'],
  ['unwatched', '有未看的集'],
  ['unmatched', '未匹配资料']
];
const LATEST = 20;
const options = (list, value) =>
  list.map(([v, l]) => html`<option value="${v}"${raw(v === value ? ' selected' : '')}>${l}</option>`).join('');
const scrollPositions = new Map();
const date = v => (v ? Date.parse(v) : 0);
const newest = (a, b) => date(b.updatedAt) - date(a.updatedAt);

export async function library(id) {
  const current = ++token;
  clearTimeout(timer);
  const list = !id || Object.hasOwn(SLUGS, id),
    key = id || 'home';
  state.leave = () => {
    clearTimeout(timer);
    observer?.disconnect();
    token++;
    if (list) scrollPositions.set(key, scrollY);
  };
  if (!list) return detail(id, current);
  const filter = new URLSearchParams(location.hash.split('?')[1] || '').get('filter');
  if (filter && FILTERS.some(([v]) => v === filter)) view.filter = filter;
  mode = id ? SLUGS[id] : null;
  view.from = '#library' + (id ? '/' + id : '');
  view.fromLabel = !mode ? '媒体库' : mode === 'all' ? '全部作品' : CATEGORY[mode];
  await wall(current);
  // Coming back from a work returns to the same place.
  if (current === token) scrollTo(0, scrollPositions.get(key) || 0);
}

/** The home page (shelves, as on Jellyfin's home screen) or the full list of one kind of work. */
async function wall(current) {
  const data = await api('/library');
  if (current !== token) return;
  const s = data.status,
    home = !mode;
  const search = html`<input id="library-search" type="search" class="search" placeholder="搜索作品…" aria-label="搜索媒体库" value="${view.q}">`;
  const actions = s.enabled
    ? html`${raw(home ? html`${raw(search)}<a class="button" href="#library/all">全部作品</a>` : '')}<button id="library-scan" class="with-icon">${raw(icon('refresh'))} 扫描媒体目录</button>`
    : '';
  $('#content').innerHTML = html`${raw(
    (home ? '' : '<a class="back-link" href="#library">← 媒体库</a>') +
      heading(view.fromLabel, home ? '浏览已入库的番剧、剧集和电影' : '', actions)
  )}<div id="library-body"></div>`;
  if (!s.enabled) {
    $('#library-body').innerHTML =
      '<div class="callout">媒体库已关闭，可以在 <a href="#settings">设置中心 → 媒体库</a> 中启用。</div>';
    return;
  }
  $('#library-body').innerHTML = html`<div id="library-notice"></div>${raw(
    home
      ? '<div id="library-home"></div>'
      : html`<div id="library-categories" class="tabs library-categories" role="navigation" aria-label="类别"></div><div class="library-tools">${raw(search)}<select id="library-sort" aria-label="排序">${raw(options(SORTS, view.sort))}</select><select id="library-filter" aria-label="筛选">${raw(options(FILTERS, view.filter))}</select></div><div id="library-grid"></div>`
  )}`;
  const redraw = () => (home ? shelves() : grid());
  $('#library-search').oninput = e => {
    view.q = e.target.value;
    redraw();
  };
  if (!home) {
    $('#library-sort').onchange = e => {
      view.sort = e.target.value;
      grid();
    };
    $('#library-filter').onchange = e => {
      view.filter = e.target.value;
      grid();
    };
  }
  $('#library-scan').onclick = e =>
    run(async () => {
      const r = await api('/library/scan', 'POST');
      toast('扫描完成 · ' + r.series + ' 部作品，' + r.episodes + ' 个视频');
      await refresh(current);
    }, e.currentTarget);
  show(data, current);
}

async function refresh(current) {
  try {
    const data = await api('/library');
    if (current === token && $('#library-body')) show(data, current);
  } catch {}
}

function show(data, current) {
  overview = data;
  const s = data.status;
  const notices = [];
  if (s.warning) notices.push(html`<div class="callout error">${s.warning}</div>`);
  if (s.fetchMetadata && s.pending)
    notices.push(html`<div class="callout">正在后台获取 ${s.pending} 部作品的海报和简介…</div>`);
  $('#library-notice').innerHTML = notices.join('');
  if (mode) {
    tabs();
    grid();
  } else shelves();
  // Posters arrive one work at a time, and AI scraping takes a while; keep the page current until they are done.
  clearTimeout(timer);
  if ((s.fetchMetadata && s.pending) || s.scanning || data.aiScraping.length)
    timer = setTimeout(() => refresh(current), 4000);
}

/** Kinds present in the library, in a fixed order. */
const kinds = () => Object.keys(CATEGORY).filter(k => overview.series.some(s => s.category === k));

function shelves() {
  const box = $('#library-home');
  if (!box || !overview) return;
  observer?.disconnect();
  const all = overview.series;
  if (!all.length) {
    box.innerHTML = html`<div class="panel">${raw(
      empty(
        '媒体库还是空的',
        '下载完成的视频会自动出现在这里。下载目录和其他媒体目录里已有的视频，点右上角「扫描媒体目录」即可整理。',
        'tv'
      )
    )}</div>`;
    return;
  }
  if (view.q.trim()) {
    const found = visible(all, 'all');
    box.innerHTML = found.length
      ? html`<div class="anime-grid library-grid">${raw(found.map(card).join(''))}</div>`
      : empty('没有找到作品', '换个关键词试试，原名和文件夹名也能搜到。', 'tv');
    return;
  }
  // Redrawing while posters arrive keeps each shelf where it was scrolled to.
  const scrolled = new Map([...box.querySelectorAll('.shelf-row')].map(r => [r.dataset.row, r.scrollLeft]));
  const byId = new Map(all.map(s => [s.id, s]));
  const playing = overview.continueWatching.map(c => ({ ...c, series: byId.get(c.seriesId) })).filter(c => c.series);
  const resuming = playing.filter(c => resumable(c.episode)),
    upNext = playing.filter(c => !resumable(c.episode));
  const present = kinds();
  box.innerHTML =
    shelf('media', '我的媒体', present.map(tile).join(''), 'tiles') +
    (resuming.length ? shelf('resume', '继续观看', resuming.map(thumb).join(''), 'wide') : '') +
    (upNext.length ? shelf('next', '接下来', upNext.map(thumb).join(''), 'wide') : '') +
    present
      .map(k =>
        shelf(
          'latest-' + k,
          '最近添加的' + CATEGORY[k],
          all
            .filter(s => s.category === k)
            .sort(newest)
            .slice(0, LATEST)
            .map(card)
            .join(''),
          'posters',
          '#library/' + slug(k)
        )
      )
      .join('');
  // Arrows for mouse users, shown only when a shelf overflows.
  const update = row => {
    const nav = row.parentElement.querySelector('.shelf-nav'),
      [back, forward] = nav.children;
    nav.hidden = row.scrollWidth <= row.clientWidth + 1;
    back.disabled = row.scrollLeft <= 1;
    forward.disabled = row.scrollLeft + row.clientWidth >= row.scrollWidth - 1;
  };
  observer = new ResizeObserver(entries => entries.forEach(e => update(e.target)));
  box.querySelectorAll('.shelf-row').forEach(row => {
    row.scrollLeft = scrolled.get(row.dataset.row) || 0;
    row.addEventListener('scroll', () => update(row), { passive: true });
    observer.observe(row);
  });
  box.querySelectorAll('[data-shelf]').forEach(
    b =>
      (b.onclick = () => {
        const row = b.closest('.shelf').querySelector('.shelf-row');
        row.scrollBy({ left: Number(b.dataset.shelf) * row.clientWidth * 0.85, behavior: 'smooth' });
      })
  );
}

const shelf = (key, title, items, kind, href) =>
  html`<section class="shelf" aria-label="${title}"><div class="shelf-head"><h2>${raw(href ? html`<a href="${href}">${title}<span aria-hidden="true"> ›</span></a>` : esc(title))}</h2><div class="shelf-nav" hidden><button type="button" class="icon-button" data-shelf="-1" aria-label="向左滚动">‹</button><button type="button" class="icon-button" data-shelf="1" aria-label="向右滚动">›</button></div></div><div class="shelf-row ${kind}" data-row="${key}">${raw(items)}</div></section>`;

/** A kind of work, pictured by the posters of its latest works, like Jellyfin's library tiles. */
function tile(kind) {
  const list = overview.series.filter(s => s.category === kind).sort(newest);
  return html`<a class="media-thumb media-tile" href="#library/${slug(kind)}"><div class="thumb-art tile-art" aria-hidden="true">${raw(
    list
      .filter(s => s.poster)
      .slice(0, 3)
      .map(s => html`<img loading="lazy" src="${s.poster}" alt="">`)
      .join('')
  )}</div><div class="tile-label"><strong>${CATEGORY[kind]}</strong><small>${list.length} 部作品</small></div></a>`;
}

/** Continue watching / up next: the backdrop when there is one, else the poster on a blurred copy of itself, else the title. */
function thumb(c) {
  const e = c.episode,
    s = c.series,
    movie = s.category === 'Movie',
    started = resumable(e);
  const art = s.fanart
    ? html`<img loading="lazy" src="${s.fanart}" alt="">`
    : s.poster
      ? html`<img loading="lazy" class="thumb-blur" src="${s.poster}" alt=""><img loading="lazy" class="thumb-poster" src="${s.poster}" alt="">`
      : '';
  const line = movie ? (started ? '看到 ' + clock(e.position) + ' / ' + clock(e.duration) : '电影') : episodeTitle(e);
  return html`<a class="media-thumb" href="#play/${e.id}" title="${s.title + ' · ' + line}"><div class="thumb-art"><div class="poster-fallback"><strong>${s.title}</strong></div>${raw(art)}<i aria-hidden="true">${raw(icon('play'))}</i>${raw(started ? html`<div class="library-progress"><i style="width:${percent(e)}%"></i></div>` : '')}</div><strong>${s.title}</strong><small>${line}</small></a>`;
}

/** Links between the kinds, shown once the library holds more than one. */
function tabs() {
  const box = $('#library-categories');
  if (!box || !overview) return;
  const present = kinds();
  box.hidden = present.length < 2;
  box.innerHTML = [
    ['all', '全部', overview.series.length],
    ...present.map(k => [k, CATEGORY[k], overview.series.filter(s => s.category === k).length])
  ]
    .map(
      ([k, label, n]) =>
        html`<a href="#library/${slug(k)}"${raw(mode === k ? ' class="active" aria-current="page"' : '')}>${label} <small>${n}</small></a>`
    )
    .join('');
}

function visible(list, kind) {
  const q = view.q.trim().toLowerCase();
  const items = list.filter(
    s =>
      (kind === 'all' || s.category === kind) &&
      (!q || [s.title, s.originalTitle, s.folderTitle].some(t => (t || '').toLowerCase().includes(q)))
  );
  const shown =
    view.filter === 'unwatched'
      ? items.filter(s => s.episodeCount > s.watchedCount)
      : view.filter === 'unmatched'
        ? items.filter(s => s.status !== 'Matched')
        : items;
  const by = {
    updated: newest,
    played: (a, b) => date(b.playedAt) - date(a.playedAt) || newest(a, b),
    added: (a, b) => date(b.addedAt) - date(a.addedAt),
    title: (a, b) => a.title.localeCompare(b.title, 'zh-CN'),
    score: (a, b) => (b.score ?? -1) - (a.score ?? -1)
  };
  return shown.sort(by[view.sort] || by.updated);
}

function grid() {
  const box = $('#library-grid');
  if (!box || !overview) return;
  if (!overview.series.some(s => mode === 'all' || s.category === mode)) {
    box.innerHTML = html`<div class="panel">${raw(
      empty(
        mode === 'all' ? '媒体库还是空的' : '还没有' + CATEGORY[mode],
        '下载完成的视频会自动出现在这里；可以在 设置中心 → 媒体库 添加媒体目录并设置类别。',
        'tv'
      )
    )}</div>`;
    return;
  }
  const items = visible(overview.series, mode);
  box.innerHTML = items.length
    ? html`<div class="anime-grid library-grid">${raw(items.map(card).join(''))}</div>`
    : empty('没有符合条件的作品', '换个关键词或筛选条件试试。', 'tv');
}

function card(s) {
  const total = s.totalEpisodes && s.totalEpisodes >= s.episodeCount ? s.totalEpisodes : null;
  const left = s.episodeCount - s.watchedCount;
  const done = s.episodeCount > 0 && left === 0;
  const pct = s.episodeCount ? Math.round((s.watchedCount / s.episodeCount) * 100) : 0;
  const recent = Date.now() - Date.parse(s.updatedAt) < 3 * 864e5;
  const movie = s.category === 'Movie';
  const year = s.airDate ? s.airDate.slice(0, 4) : s.year || '';
  const meta = (
    movie
      ? ['电影', year, s.episodeCount > 1 ? s.episodeCount + ' 个文件' : '']
      : [
          s.category === 'Series' ? '剧集' : '',
          s.season > 1 ? '第 ' + s.season + ' 季' : '',
          year,
          s.episodeCount
            ? s.episodeCount + (total ? ' / ' + total : '') + ' 集'
            : s.extraCount
              ? s.extraCount + ' 个视频'
              : ''
        ]
  )
    .filter(Boolean)
    .join(' · ');
  const badge = overview.aiScraping.includes(s.id)
    ? '<b class="pending">AI 识别中</b>'
    : STATUS[s.status]
      ? html`<b class="${s.status.toLowerCase()}">${STATUS[s.status]}</b>`
      : '';
  const flag =
    s.watchedCount > 0 && left > 0 && !movie
      ? html`<b class="unwatched">${left} 集未看</b>`
      : !s.watchedCount && recent
        ? '<b class="unwatched">新</b>'
        : '';
  return html`<a class="library-card" href="#library/${s.id}" data-series="${s.id}"><div class="poster">${raw(
    s.poster
      ? html`<img loading="lazy" src="${s.poster}" alt="">`
      : html`<div class="poster-fallback"><strong>${s.title}</strong></div>`
  )}<div class="library-badges">${raw(badge)}${raw(flag)}</div>${raw(done ? '<span>✓ 已看完</span>' : '')}${raw(
    pct > 0 && !done
      ? html`<div class="library-progress" aria-label="已看 ${s.watchedCount} 集"><i style="width:${pct}%"></i></div>`
      : ''
  )}</div><h3 title="${s.title}">${s.title}</h3><small>${meta}</small></a>`;
}

async function detail(id, current) {
  const d = await api('/library/' + encodeURIComponent(id));
  if (current !== token) return;
  scrollTo(0, 0);
  renderDetail(d);
}

function renderDetail(d) {
  const s = d.series,
    m = d.metadata,
    r = d.resume;
  const movie = s.category === 'Movie';
  const facts = [
    CATEGORY[s.category],
    !movie && s.season ? '第 ' + s.season + ' 季' : '',
    m?.platform && m.platform !== '电影' ? m.platform : '',
    m?.airDate ? (movie ? '上映 ' : '首播 ') + m.airDate : s.year ? s.year + ' 年' : '',
    m?.score ? '★ ' + m.score.toFixed(1) : '',
    movie
      ? s.episodeCount > 1
        ? s.episodeCount + ' 个文件'
        : ''
      : s.episodeCount
        ? s.episodeCount + (m?.totalEpisodes ? ' / ' + m.totalEpisodes : '') + ' 集'
        : '',
    !movie && s.watchedCount ? '已看 ' + s.watchedCount + ' 集' : '',
    ...(s.genres || []).slice(0, 4),
    s.studio,
    s.size == null ? null : bytes(s.size)
  ].filter(Boolean);
  const name = m ? (SOURCES[m.source] || m.source) + (m.sourceId ? ' #' + m.sourceId : '') : '';
  const source = m
    ? '资料：' +
      (m.url ? html`<a href="${m.url}" target="_blank" rel="noopener noreferrer">${name}</a>` : esc(name)) +
      (s.matchedBy ? ' · 通过' + SOURCE[s.matchedBy] + '匹配' : '')
    : '';
  const ai = d.aiScrape;
  const aiNotice = ai
    ? html`<div class="callout${raw(ai.state === 'failed' ? ' error' : '')}" id="ai-scrape-status">${raw(ai.state === 'running' ? '<span class="spinner" aria-hidden="true"></span>' : '')}${ai.message}</div>`
    : '';
  const status =
    s.status === 'Matched' || ai?.state === 'running'
      ? ''
      : html`<div class="callout${raw(s.status === 'Failed' ? ' error' : '')}">${s.status === 'Pending' ? '正在获取海报和简介…' : s.error || '没有找到匹配的条目'}${raw(d.aiAvailable ? '，可以点「AI 刮削」让 AI 识别，或' : '，可以')}点「修正匹配」手动选择。</div>`;
  const resumed = r && resumable(r);
  const play = r
    ? html`<a class="button primary" href="#play/${r.id}">▶ ${raw(resumed ? '继续播放' : '播放')}${raw(r.number != null && !movie ? ' ' + esc(episodeLabel(r)) : '')}${raw(resumed ? ' · ' + clock(r.position) : '')}</a>`
    : '';
  const fixed = d.episodes.some(e => e.numberSource);
  const more = html`<details class="sub-more popup"><summary>更多</summary><div class="sub-menu"><button type="button" data-all="true">全部标为已看</button><button type="button" data-all="false">全部标为未看</button><button type="button" id="series-playlist">下载播放列表（M3U）</button>${raw(fixed ? '<button type="button" id="series-reset">恢复自动识别集数</button>' : '')}</div></details>`;
  const unnumbered =
    s.unnumbered && !movie
      ? html`<div class="callout">有 ${s.unnumbered} 个视频没能从文件名识别出集数。${raw(
          d.aiAvailable
            ? '<button type="button" class="compact" id="series-recognize">用 AI 识别集数</button>'
            : '在设置中配置 AI 后可以自动识别，'
        )} 也可以点视频旁的「集数」手动修改。</div>`
      : '';
  $('#content').innerHTML =
    html`<a class="back-link" href="${view.from}">← ${view.fromLabel}</a><section class="panel library-hero">${raw(
      s.fanart
        ? html`<div class="library-backdrop" style="background-image:url('${s.fanart}')" aria-hidden="true"></div>`
        : ''
    )}<div class="poster">${raw(
      s.poster
        ? html`<img src="${s.poster}" alt="">`
        : html`<div class="poster-fallback"><strong>${s.title}</strong></div>`
    )}</div><div class="library-info"><div class="eyebrow">${s.directory || '下载目录'}</div><h1>${s.title}</h1>${raw(
      s.originalTitle && s.originalTitle !== s.title ? html`<p class="library-original">${s.originalTitle}</p>` : ''
    )}<div class="library-facts">${raw(facts.map(f => html`<span>${f}</span>`).join(''))}</div></div><div class="library-more">${raw(m?.summary ? html`<p class="library-summary" id="library-summary">${m.summary}</p>` : '')}${raw(source ? html`<p class="library-source">${raw(source)}</p>` : '')}${raw(aiNotice)}${raw(status)}<div class="library-actions">${raw(play)}${raw(
      d.aiAvailable
        ? html`<button type="button" id="series-ai"${raw(ai?.state === 'running' ? ' disabled' : '')}>AI 刮削</button>`
        : ''
    )}<button type="button" id="series-match">修正匹配</button><button type="button" id="series-refresh">重新获取资料</button>${raw(more)}</div></div></section>${raw(unnumbered)}${raw(
      d.episodes.length
        ? KINDS.map(([kind, label]) => {
            const list = d.episodes.filter(e => e.kind === kind);
            return list.length
              ? html`<section class="panel episode-panel"><div class="panel-head"><h2>${raw(movie && kind === 'Episode' ? '视频文件' : label)}</h2><span class="muted">${list.length} 个视频</span></div><div class="episode-list">${raw(list.map(e => row(e, movie)).join(''))}</div></section>`
              : '';
          }).join('')
        : html`<div class="panel">${raw(empty('没有视频', '这部作品的视频可能已被移动或删除。', 'tv'))}</div>`
    )}`;
  const summary = $('#library-summary');
  if (summary && summary.scrollHeight > summary.clientHeight + 4) {
    summary.insertAdjacentHTML(
      'afterend',
      '<button type="button" class="text-button" id="summary-toggle">展开简介</button>'
    );
    $('#summary-toggle').onclick = e => {
      const open = summary.classList.toggle('expanded');
      e.target.textContent = open ? '收起简介' : '展开简介';
    };
  }
  bindExternal($('#content'));
  const update = next => {
    if (state.page === 'library') renderDetail(next);
  };
  $('#series-match').onclick = () => editMatch(d, update);
  if ($('#series-ai'))
    $('#series-ai').onclick = e =>
      run(async () => {
        await api('/library/' + s.id + '/ai-scrape', 'POST');
        update(await api('/library/' + s.id));
      }, e.currentTarget);
  // AI scraping runs in the background: follow it until it ends, then show the result.
  clearTimeout(timer);
  if (ai?.state === 'running') {
    const current = token;
    timer = setTimeout(async () => {
      try {
        const next = await api('/library/' + s.id);
        if (current !== token) return;
        update(next);
        if (next.aiScrape && next.aiScrape.state !== 'running')
          toast(next.aiScrape.message, next.aiScrape.state === 'failed');
      } catch {}
    }, 2000);
  }
  $('#series-refresh').onclick = e =>
    run(async () => {
      update(await api('/library/' + s.id + '/refresh', 'POST'));
      toast('资料已更新');
    }, e.currentTarget);
  $('#series-playlist').onclick = e => run(() => seriesPlaylist(s.id), e.currentTarget);
  document.querySelectorAll('[data-all]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          update(await api('/library/' + s.id + '/watched', 'POST', { watched: b.dataset.all === 'true' }));
        }, b))
  );
  if ($('#series-reset'))
    $('#series-reset').onclick = e =>
      run(async () => {
        if (!confirm('清除这部作品所有手动和 AI 修改的集数，重新按文件名识别？')) return;
        update(await api('/library/' + s.id + '/numbers', 'DELETE'));
        toast('已恢复按文件名识别');
      }, e.currentTarget);
  if ($('#series-recognize'))
    $('#series-recognize').onclick = e =>
      run(async () => {
        const result = await api('/library/' + s.id + '/recognize', 'POST');
        update(result.detail);
        toast('AI 识别了 ' + result.recognized + ' / ' + result.total + ' 个视频的集数');
      }, e.currentTarget);
  document.querySelectorAll('[data-watched]').forEach(
    b =>
      (b.onclick = () =>
        run(async () => {
          await api('/library/episodes/' + b.dataset.watched + '/watched', 'POST', {
            watched: b.getAttribute('aria-pressed') !== 'true'
          });
          update(await api('/library/' + s.id));
        }, b))
  );
  document.querySelectorAll('[data-number]').forEach(
    b =>
      (b.onclick = () =>
        editNumber(
          d.episodes.find(e => e.id === b.dataset.number),
          update
        ))
  );
}

function row(e, movie) {
  const pct = percent(e);
  const title = e.title || (e.number != null && !movie ? episodeLabel(e) : e.name);
  const meta = [
    title !== e.name && e.name,
    e.size != null && bytes(e.size),
    e.airDate,
    e.numberSource && (e.numberSource === 'ai' ? 'AI 识别的集数' : '手动修改的集数')
  ]
    .filter(Boolean)
    .join(' · ');
  return html`<div class="episode-row${raw(e.watched ? ' watched' : '')}"><a class="episode-main" href="#play/${e.id}"><span class="episode-no">${raw(movie ? '▶' : esc(episodeNumber(e)))}</span><span class="episode-text"><strong>${title}</strong><small>${meta}</small>${raw(resumable(e) && !e.watched ? html`<span class="progress"><span style="width:${pct}%"></span></span>` : '')}</span></a><div class="episode-actions"><button type="button" class="compact" data-watched="${e.id}" aria-pressed="${e.watched}">${raw(e.watched ? '✓ 已看' : '标为已看')}</button>${raw(externalMenu(e.id, e.name))}${raw(movie ? '' : html`<button type="button" class="compact" data-number="${e.id}">集数</button>`)}</div></div>`;
}

function editNumber(e, update) {
  modal(
    '修改集数',
    html`<form id="number-form" class="stack"><p class="hint file-name">${e.path}</p><div class="form-grid"><label>集数<input name="number" type="number" step="any" min="0" max="9999" value="${e.number ?? ''}" placeholder="留空表示没有集数"></label><label>类型<select name="kind">${raw(options(KINDS, e.kind))}</select></label></div><p class="hint">修改会一直保留，重新扫描也不会覆盖。</p><div class="toolbar"><button class="primary" type="submit">保存</button>${raw(e.numberSource ? '<button type="button" id="number-reset">恢复按文件名识别</button>' : '')}</div></form>`
  );
  const form = $('#number-form');
  form.onsubmit = ev => {
    ev.preventDefault();
    run(async () => {
      const value = form.elements.number.value;
      update(
        await api('/library/episodes/' + e.id + '/number', 'POST', {
          number: value === '' ? null : Number(value),
          kind: form.elements.kind.value
        })
      );
      closeModal();
    }, form.querySelector('[type=submit]'));
  };
  if ($('#number-reset'))
    $('#number-reset').onclick = ev =>
      run(async () => {
        update(await api('/library/episodes/' + e.id + '/number', 'DELETE'));
        closeModal();
      }, ev.currentTarget);
}

function editMatch(d, update) {
  const s = d.series;
  const tmdbLabel = s.category === 'Movie' ? 'TMDB 电影 ID' : 'TMDB 剧集 ID';
  modal(
    '修正匹配',
    html`<form id="match-search" class="finder-form"><input name="q" type="search" required maxlength="100" value="${s.folderTitle}" aria-label="作品名"><button class="primary" type="submit">搜索 Bangumi</button></form><div id="match-results" class="match-results" aria-live="polite"></div><details class="match-manual"><summary>直接填写条目 ID</summary><form id="match-id" class="stack"><div class="form-grid">${raw(
      field(
        'Bangumi 条目 ID',
        'bgmId',
        s.manualMatch && s.bgmId ? s.bgmId : '',
        'number',
        'min="1" placeholder="bgm.tv/subject/ 后的数字"'
      )
    )}${raw(
      field(
        tmdbLabel,
        'tmdbId',
        s.manualMatch && !s.bgmId && s.tmdbId ? s.tmdbId : '',
        'number',
        'min="1" placeholder="需要 TMDB API Key"'
      )
    )}</div><div class="toolbar"><button class="primary" type="submit">保存</button></div></form></details>${raw(s.manualMatch ? '<button type="button" id="match-auto">恢复自动匹配</button>' : '')}`
  );
  const choose = (body, button) =>
    run(async () => {
      const next = await api('/library/' + s.id + '/match', 'POST', body);
      closeModal();
      update(next);
      toast(
        next.series.status === 'Matched' ? '已匹配：' + next.series.title : next.series.error || '匹配失败',
        next.series.status !== 'Matched'
      );
    }, button);
  const search = async () => {
    const q = $('#match-search').elements.q.value.trim();
    if (!q) return;
    const box = $('#match-results');
    box.innerHTML = '<div class="loading">正在搜索…</div>';
    try {
      const list = await api('/library/search?q=' + encodeURIComponent(q) + '&category=' + s.category);
      box.innerHTML = list.length
        ? list
            .map(
              c =>
                html`<div class="match-row${raw(c.id === s.bgmId ? ' current' : '')}">${raw(
                  c.image
                    ? html`<img src="${c.image}" alt="" loading="lazy" referrerpolicy="no-referrer">`
                    : '<span class="match-thumb"></span>'
                )}<div><strong>${c.nameCn || c.name}</strong><small>${[c.nameCn ? c.name : '', c.date, c.episodes ? c.episodes + ' 集' : ''].filter(Boolean).join(' · ')}</small><a href="${c.url}" target="_blank" rel="noopener noreferrer">在 bgm.tv 查看</a></div><button type="button" class="compact${raw(c.id === s.bgmId ? '' : ' primary')}" data-pick="${c.id}">${raw(c.id === s.bgmId ? '当前' : '选择')}</button></div>`
            )
            .join('')
        : '<p class="hint">没有找到，换个名称（中文、日文或罗马字）试试。</p>';
      box
        .querySelectorAll('[data-pick]')
        .forEach(b => (b.onclick = () => choose({ bgmId: Number(b.dataset.pick) }, b)));
    } catch (error) {
      box.innerHTML = html`<div class="callout error">${error.message}</div>`;
    }
  };
  $('#match-search').onsubmit = e => {
    e.preventDefault();
    search();
  };
  $('#match-id').onsubmit = e => {
    e.preventDefault();
    const f = e.target.elements;
    const bgmId = Number(f.bgmId.value) || null,
      tmdbId = Number(f.tmdbId.value) || null;
    if (!bgmId && !tmdbId) {
      toast('请填写 Bangumi 或 TMDB 条目 ID', true);
      return;
    }
    choose({ bgmId, tmdbId: bgmId ? null : tmdbId }, e.target.querySelector('[type=submit]'));
  };
  if ($('#match-auto')) $('#match-auto').onclick = e => choose({ bgmId: null, tmdbId: null }, e.currentTarget);
  search();
}
