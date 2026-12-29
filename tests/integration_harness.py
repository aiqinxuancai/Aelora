"""Fixture server, shared fixture state and app start-up for the integration checks and the other test scripts."""
import atexit
import base64
import hashlib
import http.cookiejar
import json
import os
import socket
import struct
import subprocess
import tempfile
import threading
import time
import zlib
from datetime import datetime, timezone, timedelta
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib import request, error, parse


ROOT = Path(__file__).resolve().parents[1]


PASSWORD = 'integration-password-2026'


PAYLOAD = 'Aelora 下载验证\n'.encode() * 4096


TASKS = {}


OTHER_NODE_TASKS = {}


COUNTER = 0


FEED_VERSION = 1


NOTIFICATIONS = []

UPDATE_CHECKS = []


PUSH_CODES = {'pushdeer': 0, 'bark': 200}


SOURCE_REQUESTS = []


TORZNAB_KEY = 'fixture-key'


INFO_HASH = '0123456789abcdef0123456789abcdef01234567'


TORZNAB_HASHES = (INFO_HASH, '1123456789abcdef0123456789abcdef01234567')


BGM_AGENTS = []


MIKAN_IMAGES = []


MIKAN_CHECKS = []


SUBSCRIPTION_AUTOFILL_REQUESTS = []


PUSH_TITLE_REQUESTS = []


DANMAKU_XML = '<i><d p="0.5,1,25,16777215">播放页弹幕</d></i>'


DANMAKU_PC_XML = '<i><d p="0.5,1,25,16777215">弹弹play 在线弹幕</d></i>'


DANMAKU_PC_TOKEN = 'danmaku-test-key'


DANMAKU_PC_VIDEO = 'a1111111-0000-0000-0000-000000000001'


DANMAKU_PC_REQUESTS = []


def bencode(value):
    if isinstance(value, int):
        return b'i%de' % value
    if isinstance(value, bytes):
        return b'%d:%s' % (len(value), value)
    if isinstance(value, dict):
        return b'd' + b''.join(bencode(k) + bencode(v) for k, v in sorted(value.items())) + b'e'
    return b'l' + b''.join(bencode(v) for v in value) + b'e'


def png(width, height, rgb):
    """A small valid PNG, so posters render in screenshots and pass the server's raster check."""
    rows = b''.join(b'\x00' + bytes(rgb) * width for _ in range(height))
    chunk = lambda kind, data: struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(rows)) + chunk(b'IEND', b'')


POSTER = png(40, 60, (65, 100, 91))


TORRENT = bencode({b'info': {b'name': b'source-fixture.bin', b'length': 4, b'piece length': 16384, b'pieces': hashlib.sha1(b'test').digest()}})


SUBSCRIPTION_PAYLOAD = b'Subscription overlap fixture\n' * 256


SUBSCRIPTION_TORRENT_INFO = {b'name': b'subscription-overlap.bin', b'length': len(SUBSCRIPTION_PAYLOAD), b'piece length': 16384,
                             b'pieces': hashlib.sha1(SUBSCRIPTION_PAYLOAD).digest(), b'private': 1}


SUBSCRIPTION_TORRENT_HASH = hashlib.sha1(bencode(SUBSCRIPTION_TORRENT_INFO)).hexdigest()


def mikan_search(base, path):
    """Mikan search: bangumi list then a resource table (the server stops reading there, so 999 must not appear), and the search RSS.
    555 has no detail page (404), like titles Mikan lists in search but hides."""
    url = parse.urlsplit(path)
    keyword = parse.parse_qs(url.query).get('searchstr', [''])[0]
    found = '测试' in keyword or 'Fixture' in keyword
    if url.path == '/RSS/Search':
        item = f'<item><guid isPermaLink="false">[Mikan] 测试作品 - 03</guid><link>{base}/Home/Episode/{INFO_HASH}</link><title>[Mikan] 测试作品 - 03</title><torrent xmlns="https://mikanani.me/0.1/"><contentLength>1073741824</contentLength><pubDate>2026-10-17T23:42:00</pubDate></torrent><enclosure type="application/x-bittorrent" length="1073741824" url="{base}/Download/20261017/{INFO_HASH}.torrent"/></item>'
        return f'<rss version="2.0"><channel><title>Mikan Project - 搜索结果:{keyword}</title>{item if found else ""}</channel></rss>'.encode(), 'application/xml'
    card = lambda id, name: f'<li><a href="/Home/Bangumi/{id}" target="_blank"><span data-src="/images/Bangumi/search-{id}.png?width=400&amp;height=400" class="b-lazy"></span><div class="an-info"><div class="an-text" title="{name}">{name}</div></div></a></li>'
    bangumi = f'<ul class="list-inline an-ul">{card(123, "Fixture Anime")}{card(789, "周日待发布 &amp; 新番")}{card(555, "Hidden Anime")}</ul>' if found else ''
    rows = '<tr class="js-search-results-row"><td>row</td></tr>' * 200
    return f'<html><title>蜜柑计划</title>{bangumi}<div class="episode-table"><table><tbody>{rows}</tbody></table></div><ul class="an-ul">{card(999, "After Table")}</ul></html>'.encode(), 'text/html'


def source_feed(base, path):
    """RSS in the formats of ACG.RIP, Nyaa, DMHY and Torznab; ACGNX simulates a challenge page."""
    url = parse.urlsplit(path)
    query = parse.parse_qs(url.query)
    if url.path.startswith('/acgrip/'):
        return ''.join(f'<item><title>[ACG] 测试作品 - {i:02d}</title><link>{base}/acgrip/t/{i}</link><guid>{base}/acgrip/t/{i}</guid><enclosure url="/torrents/acg-{i}.torrent" length="734003200" type="application/x-bittorrent"/></item>' for i in (1, 2))
    if url.path.startswith('/nyaa/'):
        return f'<item><title>[Nyaa] Test - 01</title><link>{base}/nyaa/download/1.torrent</link><guid isPermaLink="true">{base}/nyaa/view/1</guid><nyaa:seeders>120</nyaa:seeders><nyaa:leechers>8</nyaa:leechers><nyaa:infoHash>{INFO_HASH}</nyaa:infoHash><nyaa:size>1.4 GiB</nyaa:size></item>'
    if url.path.startswith('/dmhy/'):
        return f'<item><title>[DMHY] 测试作品 01</title><link>{base}/dmhy/topics/view/1.html</link><enclosure url="magnet:?xt=urn:btih:{INFO_HASH}" length="1" type="application/x-bittorrent"/></item>'
    if url.path == '/torznab/api':
        if query.get('apikey') != [TORZNAB_KEY]:
            return None
        return ''.join(f'<item><title>[Torznab] 测试作品 - {i:02d}</title><guid>{base}/details/{i}</guid><comments>{base}/details/{i}</comments><enclosure url="{base}/torznab/dl/{i}?apikey={TORZNAB_KEY}&amp;file=x" length="0"/><torznab:attr name="seeders" value="9"/><torznab:attr name="peers" value="12"/><torznab:attr name="size" value="1048576"/></item>' for i in (1, 2))
    return ''


def bangumi(base, path):
    """Bangumi API v0 subjects and episodes. 9001 is linked from the Mikan page; 9002 is found by search and has an SVG poster."""
    url = parse.urlsplit(path)
    if url.path == '/bgm/v0/subjects/9001':
        return {'id': 9001, 'name': 'テスト番組', 'name_cn': '测试番剧中文名', 'summary': '测试简介', 'date': '2026-10-01', 'platform': 'TV', 'images': {'medium': base + '/bgm/poster.png'}, 'rating': {'score': 7.5}, 'total_episodes': 12}
    if url.path == '/bgm/v0/subjects/9002':
        return {'id': 9002, 'name': 'Search Show', 'name_cn': '', 'images': {'medium': base + '/bgm/poster.svg'}, 'rating': {'score': 0}}
    if url.path == '/bgm/v0/episodes':
        subject = parse.parse_qs(url.query).get('subject_id', [''])[0]
        data = [{'ep': i, 'sort': i, 'name': f'Episode {i}', 'name_cn': ['第一集', '第二集'][i - 1], 'airdate': f'2026-10-0{i}', 'type': 0} for i in (1, 2)] if subject == '9001' else []
        return {'data': data, 'total': len(data)}
    return None


class Fixtures(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, data, content_type='application/json'):
        encoded = json.dumps(data, ensure_ascii=False).encode() if not isinstance(data, bytes) else data
        self.send_response(200)
        self.send_header('Content-Type', content_type)
        self.send_header('Content-Length', str(len(encoded)))
        self.end_headers()
        self.wfile.write(encoded)

    def do_GET(self):
        base = f'http://127.0.0.1:{self.server.server_port}'
        if self.path.startswith(('/danmaku-pc/', '/danmaku-pc-redirect/')):
            return self.danmaku_pc()
        if self.path == '/subscription-overlap.bin':
            return self.reply_subscription_payload()
        if self.path == '/trackers':
            return self.reply(b'udp://tracker.example:6969/announce\n\nhttps://tracker.example/announce\nudp://tracker.example:6969/announce\ninvalid\n', 'text/plain')
        if self.path == '/empty-trackers':
            return self.reply(b'<html>not a tracker list</html>', 'text/html')
        if self.path.startswith('/file'):
            return self.reply(PAYLOAD, 'application/octet-stream')
        if self.path == '/github/releases/latest':
            UPDATE_CHECKS.append(time.monotonic())
            return self.reply(release_fixture(base))
        if self.path == '/':
            MIKAN_CHECKS.append(time.time())  # Only the site check requests the home page in these tests.
            return self.reply((ROOT / 'tests/fixtures/mikan-calendar.html').read_bytes(), 'text/html')
        if self.path.startswith('/images/'):
            MIKAN_IMAGES.append(self.path)
            return self.reply(b'<svg xmlns="http://www.w3.org/2000/svg"/>' if '.svg' in self.path else POSTER, 'image/png')
        if self.path.startswith(('/Home/Search', '/RSS/Search')):
            return self.reply(*mikan_search(base, self.path))
        if self.path == '/feed-torrent':
            item = f'<item><title>BT episode</title><enclosure url="/torrents/download?id=1" length="{len(TORRENT)}" type="application/x-bittorrent"/></item>'
            return self.reply(f'<rss><channel><title>BT fixture</title>{item}</channel></rss>'.encode(), 'application/xml')
        if self.path == '/feed-mixed':
            titles = [
                '[樱都字幕组] 飙马野郎 JOJO的奇妙冒险 / Steel Ball Run： JoJo no Kimyou na Bouken [11][1080P][简繁内封]',
                '[樱都字幕组] 飙马野郎 JOJO的奇妙冒险 / Steel Ball Run： JoJo no Kimyou na Bouken [11][1080P][繁体内嵌]',
                '[樱都字幕组] 飙马野郎 JOJO的奇妙冒险 / Steel Ball Run： JoJo no Kimyou na Bouken [11][1080P][简体内嵌]',
                '[樱都字幕组] 飙马野郎 JOJO的奇妙冒险 / Steel Ball Run： JoJo no Kimyou na Bouken [10][1080P][简繁内封]',
                '[樱都字幕组] 飙马野郎 JOJO的奇妙冒险 / Steel Ball Run： JoJo no Kimyou na Bouken [10][1080P][简体内嵌]',
            ]
            items = ''.join(f'<item><guid>mixed-{i}</guid><title>{t}</title><enclosure url="{base}/file-mixed-{i}.bin" length="{len(PAYLOAD)}" /></item>' for i, t in enumerate(titles, 1))
            return self.reply(f'<rss><channel><title>Mikan Project - 飙马野郎 JOJO的奇妙冒险 第一赛段</title>{items}</channel></rss>'.encode(), 'application/xml')
        if self.path.startswith('/RSS/subscription-dedup?'):
            kind = parse.parse_qs(parse.urlsplit(self.path).query)['kind'][0]
            attachments = {
                'plain': [('first', '/file-dedup.bin'), ('second', '/file-dedup.bin')],
                'plain-overlap': [('plain-overlap', '/file-dedup.bin')],
                'torrent': [('torrent', '/torrents/dedup-first.torrent')],
                'torrent-overlap': [('torrent-overlap', '/torrents/dedup-second.torrent')],
                'torrent-pair': [('torrent', '/torrents/dedup-first.torrent'), ('torrent-overlap', '/torrents/dedup-second.torrent')],
            }[kind]
            items = ''.join(f'<item><guid>{guid}</guid><title>{guid}</title><enclosure url="{url}"/></item>' for guid, url in attachments)
            return self.reply(f'<rss><channel><title>Subscription overlap</title>{items}</channel></rss>'.encode(), 'application/xml')
        if self.path.startswith(('/feed', '/RSS')):
            prefix = parse.parse_qs(parse.urlsplit(self.path).query).get('prefix', [''])[0]
            tag = prefix + '-' if prefix else ''
            items = ''.join(f'<item><guid>episode-{tag}{i}</guid><title>测试作品 - {i:02d} [1080p]</title><enclosure url="{base}/file-{tag}{i}.bin" length="{len(PAYLOAD)}" /></item>' for i in range(1, FEED_VERSION + 1))
            return self.reply(f'<rss><channel><title>测试订阅</title>{items}</channel></rss>'.encode(), 'application/xml')
        if self.path.startswith('/Home/Bangumi/123'):
            date = (datetime.now(timezone(timedelta(hours=8))) - timedelta(hours=1)).strftime('%Y/%m/%d %H:%M')
            groups = ''.join(f'<div class="subgroup-text"><a>Fixture Group</a><a class="mikan-rss" href="/RSS/123?group={i}">RSS</a></div><div class="episode-table"><table><tbody><tr><td></td><td><a class="magnet-link-wrap">Fixture - {i:02d}</a></td><td>1GB</td><td>{date}</td></tr></tbody></table></div>' for i in range(1, 8))
            bgm = '<div class="bangumi-poster" style="background-image: url(\'/images/Bangumi/detail-123.png?width=400&amp;height=560\');"></div><p class="bangumi-info">Bangumi番组计划链接：<br /><a class="w-other-c" target="_blank" href="https://bgm.tv/subject/9001">https://bgm.tv/subject/9001</a></p>'
            return self.reply(('<html><h1>Fixture Anime</h1><p class="header2-desc">A sample description.</p>' + bgm + groups + '</html>').encode(), 'text/html')
        if self.path.startswith('/Home/Bangumi/456'):
            self.send_response(302)
            self.send_header('Location', '/mikan')
            self.end_headers()
            return
        if self.path.startswith('/Home/Bangumi/789'):
            return self.reply('<html><p class="bangumi-title">周日待发布 &amp; 新番</p><div class="header2-desc">尚未发布作品的真实简介。</div></html>'.encode(), 'text/html')
        if self.path.startswith(('/Home/BangumiCoverFlowByDayOfWeek', '/mikan')):
            return self.reply((ROOT / 'tests/fixtures/mikan-calendar.html').read_bytes(), 'text/html')
        if self.path.startswith(('/acgrip/', '/nyaa/', '/dmhy/', '/acgnx/', '/torznab/', '/torrents/')):
            SOURCE_REQUESTS.append(self.path)
            route = parse.urlsplit(self.path).path
            if route.startswith('/acgnx/'):
                return self.send_error(503, 'Checking your browser')
            if route == '/torznab/api' and 't=caps' in self.path:
                if f'apikey={TORZNAB_KEY}' not in self.path:
                    return self.reply(b'<error code="100" description="Invalid API Key"/>', 'application/xml')
                return self.reply(b'<caps><server title="Fixture Indexer"/><searching><search available="yes" supportedParams="q"/></searching><categories><category id="5000" name="TV"><subcat id="5070" name="TV/Anime"/></category></categories></caps>', 'application/xml')
            if route.startswith('/torznab/dl/'):
                episode = int(route.rsplit('/', 1)[-1])
                self.send_response(302)
                self.send_header('Location', f'magnet:?xt=urn:btih:{TORZNAB_HASHES[episode - 1]}&dn=torznab-{episode}')
                self.end_headers()
                return
            if route == '/torrents/hop.torrent':
                self.send_response(302)
                self.send_header('Location', '/torrents/valid.torrent')
                self.end_headers()
                return
            if route in ('/torrents/dedup-first.torrent', '/torrents/dedup-second.torrent'):
                torrent = bencode({b'info': SUBSCRIPTION_TORRENT_INFO, b'comment': route.encode(),
                                   b'url-list': [(base + '/subscription-overlap.bin').encode()]})
                return self.reply(torrent, 'application/x-bittorrent')
            if route.startswith('/torrents/'):
                return self.reply(b'<html>Just a moment...</html>' if 'html' in route else TORRENT, 'application/x-bittorrent')
            items = source_feed(base, self.path)
            if items is None:
                return self.reply(b'<error code="100" description="Invalid API Key"/>', 'application/xml')
            return self.reply(f'<rss xmlns:nyaa="https://nyaa.si/xmlns/nyaa" xmlns:torznab="http://torznab.com/schemas/2015/feed"><channel><title>Source</title>{items}</channel></rss>'.encode(), 'application/xml')
        if self.path == '/bgm/poster.png':
            return self.reply(b'\x89PNG\r\n\x1a\n' + bytes(32), 'image/png')
        if self.path == '/bgm/poster.svg':
            return self.reply(b'<svg xmlns="http://www.w3.org/2000/svg" onload="alert(1)"/>', 'image/svg+xml')
        if self.path.startswith('/bgm/v0/'):
            BGM_AGENTS.append(self.headers.get('User-Agent', ''))
            data = bangumi(base, self.path)
            return self.reply(data) if data is not None else self.send_error(404)
        if self.path.startswith('/poster.svg'):
            return self.reply(b'<svg xmlns="http://www.w3.org/2000/svg" width="320" height="480"><rect width="320" height="480" fill="#41645b"/><circle cx="210" cy="160" r="90" fill="#8bbdaf"/><text x="25" y="380" fill="white" font-size="30">Test fixture</text></svg>', 'image/svg+xml')
        self.send_error(404)

    def danmaku_pc(self):
        authorization = self.headers.get('Authorization')
        DANMAKU_PC_REQUESTS.append((self.path, authorization))
        if authorization != f'Bearer {DANMAKU_PC_TOKEN}':
            return self.send_error(401)
        if self.path == '/danmaku-pc-redirect/api/v1/library':
            self.send_response(302)
            self.send_header('Location', '/danmaku-pc/api/v1/library')
            self.send_header('Content-Length', '0')
            self.end_headers()
            return
        if self.path == '/danmaku-pc/api/v1/library':
            first = '[Fixture] 测试番剧 - 01 [1080p].mkv'
            second = '[Fixture] 测试番剧 - 02 [1080p].mkv'
            return self.reply([
                {'Id': 'a1111111-0000-0000-0000-000000000002', 'Name': first, 'Size': 6},
                {'Id': DANMAKU_PC_VIDEO, 'Name': first.upper(), 'Size': 5},
                {'Id': DANMAKU_PC_VIDEO, 'Name': first.upper(), 'Size': 5},
                {'Id': 'b2222222-0000-0000-0000-000000000001', 'Name': second, 'Size': 5},
                {'Id': 'b2222222-0000-0000-0000-000000000002', 'Name': second, 'Size': 5},
                {'Id': 'c3333333-0000-0000-0000-000000000001', 'Name': '[ANi] Search Show - 05 [1080P].mp4', 'Size': 6},
            ])
        if self.path == '/danmaku-pc/api/v1/comment/id/' + DANMAKU_PC_VIDEO:
            return self.reply(DANMAKU_PC_XML.encode(), 'application/xml')
        self.send_error(404)

    def do_HEAD(self):
        if self.path == '/subscription-overlap.bin':
            return self.reply_subscription_payload()
        self.send_error(501, 'Unsupported method (HEAD)')

    def reply_subscription_payload(self):
        length = len(SUBSCRIPTION_PAYLOAD)
        range_header = self.headers.get('Range')
        if range_header:
            first, last = range_header.removeprefix('bytes=').split('-')
            start, end = int(first), min(int(last), length - 1) if last else length - 1
            self.send_response(206)
            self.send_header('Content-Range', f'bytes {start}-{end}/{length}')
        else:
            start, end = 0, length - 1
            self.send_response(200)
        self.send_header('Content-Length', str(end - start + 1))
        self.send_header('Accept-Ranges', 'bytes')
        self.end_headers()
        if self.command == 'GET':
            self.wfile.write(SUBSCRIPTION_PAYLOAD[start:end + 1])

    def do_POST(self):
        global COUNTER
        if self.path in ('/jsonrpc', '/jsonrpc-other') and self.headers.get('Transfer-Encoding', '').lower() == 'chunked':
            self.send_error(500, 'aria2 requires Content-Length')
            return
        if self.headers.get('Transfer-Encoding', '').lower() == 'chunked':
            chunks = []
            while True:
                size = int(self.rfile.readline().strip().split(b';')[0], 16)
                if size == 0:
                    self.rfile.readline()
                    break
                chunks.append(self.rfile.read(size))
                self.rfile.read(2)
            raw = b''.join(chunks)
        else:
            raw = self.rfile.read(int(self.headers.get('Content-Length', 0)))
        if self.path == '/pushdeer':
            NOTIFICATIONS.append(('pushdeer', parse.parse_qs(raw.decode())))
            return self.reply({'code': PUSH_CODES['pushdeer']})
        body = json.loads(raw or b'{}')
        if self.path == '/bark/push':
            NOTIFICATIONS.append(('bark', body))
            return self.reply({'code': PUSH_CODES['bark']})
        if self.path.startswith('/bgm/v0/search/subjects'):
            BGM_AGENTS.append(self.headers.get('User-Agent', ''))
            found = 'Search Show' in body.get('keyword', '') and 2 in body.get('filter', {}).get('type', [])
            data = [{'id': 9002, 'name': 'Search Show', 'name_cn': '', 'date': '2026-10-01', 'infobox': [], 'eps': 12, 'images': {'common': f'http://127.0.0.1:{self.server.server_port}/bgm/poster.png'}}] if found else [{'id': 1, 'name': 'Unrelated', 'name_cn': '无关作品', 'infobox': []}]
            return self.reply({'data': data, 'total': len(data)})
        if self.path.startswith('/invalid/'):
            self.send_error(401, 'Invalid test credentials')
            return
        ai_text = '连接成功'
        if 'RSS 订阅信息整理助手' in json.dumps(body, ensure_ascii=False):
            SUBSCRIPTION_AUTOFILL_REQUESTS.append({'path': self.path, 'body': body, 'headers': dict(self.headers)})
            ai_text = json.dumps({'namePath': '补全/作品:测试', 'season': 2, 'name': '补全作品 第二季 · Fixture'}, ensure_ascii=False)
            if 'autofill-incomplete' in self.path or 'autofill-incomplete' in json.dumps(body):
                ai_text = '{"namePath":"部分结果","season":2}'
        if '下载完成通知的标题整理助手' in json.dumps(body, ensure_ascii=False):
            PUSH_TITLE_REQUESTS.append(next(json.loads(m['content']) for m in body.get('messages', []) if m.get('role') == 'user'))
            ai_text = json.dumps({'title': '通知作品', 'season': 2, 'episode': '05'}, ensure_ascii=False)
        if '番剧调查 Agent' in json.dumps(body, ensure_ascii=False):
            ai_text = json.dumps({'action': 'finish', 'score': None, 'overview': '作品概况', 'originalWork': '原作资料尚未核实', 'adaptation': '改编资料尚未核实', 'review': '测试评析', 'recommendation': '建议参考官方信息', 'caveats': '未联网核实'}, ensure_ascii=False)
        if '媒体库刮削 Agent' in json.dumps(body, ensure_ascii=False):
            # Library AI scraping, scripted by folder name: look up Bangumi then finish, assemble from the web, or give up.
            prompt = next(json.loads(m['content']) for m in body.get('messages', []) if m.get('role') == 'user')
            folder, seen = prompt['target']['folder'], prompt['observations']
            if 'AI 作品' in folder:
                action = {'action': 'bangumi_search', 'keyword': 'Search Show'} if not seen else {'action': 'finish', 'source': 'bangumi', 'id': 9002, 'confidence': 'high', 'reason': '罗马字名对应'}
            elif '网页作品' in folder:
                action = {'action': 'finish', 'source': 'none', 'confidence': 'medium', 'title': '网页作品中文名', 'originalTitle': 'Web Movie', 'date': '2020-05-01', 'summary': '根据网页整理的简介'}
            else:
                action = {'action': 'finish', 'source': 'none', 'confidence': 'low', 'reason': '同名作品太多'}
            ai_text = json.dumps(action, ensure_ascii=False)
        if '判断每个视频文件是第几集' in json.dumps(body, ensure_ascii=False):
            # Media library episode recognition: every listed file becomes episode 3.
            prompt = next(json.loads(m['content']) for m in body.get('messages', []) if m.get('role') == 'user')
            ai_text = '```json\n' + json.dumps([{'file': f, 'episode': 3, 'kind': 'episode'} for f in prompt['files']] + [{'file': 'not-listed.mkv', 'episode': 1}], ensure_ascii=False) + '\n```'
        if self.path.endswith('/chat/completions'):
            return self.reply({'choices': [{'message': {'content': ai_text}}]})
        if self.path.endswith('/responses'):
            return self.reply({'output': [{'type': 'message', 'content': [{'type': 'output_text', 'text': ai_text}]}]})
        if self.path.endswith('/messages'):
            return self.reply({'content': [{'type': 'text', 'text': ai_text}]})
        if 'generateContent' in self.path:
            return self.reply({'candidates': [{'content': {'parts': [{'text': ai_text}]}}]})
        method = body.get('method', '').removeprefix('aria2.')
        args = body.get('params', [])
        if args and isinstance(args[0], str) and args[0].startswith('token:'):
            args = args[1:]
        tasks = OTHER_NODE_TASKS if self.path == '/jsonrpc-other' else TASKS
        result = 'OK'
        if method == 'getVersion':
            result = {'version': 'fixture-1.0', 'enabledFeatures': ['BitTorrent']}
        elif method == 'getGlobalStat':
            result = {'downloadSpeed': '1024', 'uploadSpeed': '128', 'numActive': str(sum(t['status'] == 'active' for t in tasks.values())), 'numWaiting': '0', 'numStopped': '0'}
        elif method in ['tellActive', 'tellWaiting', 'tellStopped']:
            statuses = {'tellActive': ['active'], 'tellWaiting': ['waiting', 'paused'], 'tellStopped': ['complete', 'error', 'removed']}[method]
            result = [t for t in tasks.values() if t['status'] in statuses]
        elif method in ['addUri', 'addTorrent', 'addMetalink']:
            COUNTER += 1
            gid = f'{COUNTER:016x}'
            uri = args[0][0] if method == 'addUri' else 'fixture.torrent'
            opts = args[1] if method == 'addUri' else args[-1]
            tasks[gid] = {'gid': gid, 'status': 'active', 'totalLength': str(len(PAYLOAD)), 'completedLength': '2048', 'downloadSpeed': '1024', 'uploadSpeed': '128', 'connections': '4', 'dir': opts.get('dir', '/downloads'), 'files': [{'index': '1', 'path': '/downloads/' + uri.split('/')[-1], 'length': str(len(PAYLOAD)), 'selected': 'true', 'uris': [{'uri': uri}]}]}
            if method == 'addTorrent' and b'4:info' + bencode(SUBSCRIPTION_TORRENT_INFO) in base64.b64decode(args[0]):
                tasks[gid]['infoHash'] = SUBSCRIPTION_TORRENT_HASH
            result = [gid] if method == 'addMetalink' else gid
        elif method == 'tellStatus':
            result = tasks[args[0]]
        elif method in ['pause', 'unpause', 'remove']:
            tasks[args[0]]['status'] = {'pause': 'paused', 'unpause': 'active', 'remove': 'removed'}[method]
            result = args[0]
        elif method == 'removeDownloadResult':
            tasks.pop(args[0], None)
        elif method == 'purgeDownloadResult':
            for gid in [gid for gid, task in tasks.items() if task['status'] in ['complete', 'removed', 'error']]:
                tasks.pop(gid)
        elif method in ['pauseAll', 'unpauseAll']:
            for task in tasks.values():
                task['status'] = 'paused' if method == 'pauseAll' else 'active'
        elif method in ['getGlobalOption', 'getOption']:
            result = {'dir': '/engine-default', 'max-download-limit': '0', 'max-upload-limit': '0', 'max-concurrent-downloads': '5', 'seed-ratio': '0'}
        elif method == 'getPeers':
            result = []
        self.reply({'jsonrpc': '2.0', 'id': body.get('id'), 'result': result})


def release_fixture(base):
    """A GitHub "latest release" response; assets use the real package names."""
    assets = [{'name': name, 'browser_download_url': f'{base}/github/download/{name}', 'size': 1, 'digest': 'sha256:' + '0' * 64}
              for name in ('Aelora-win-x64.zip', 'Aelora-osx-arm64.dmg', 'Aelora-osx-x64.dmg')]
    return {'tag_name': 'v1.0.0', 'html_url': f'{base}/github/releases/tag/v1.0.0', 'published_at': '2026-12-01T00:00:00Z',
            'body': '- 修复若干问题', 'draft': False, 'prerelease': False, 'assets': assets}


def free_port():
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        return sock.getsockname()[1]


def start_app(real=False, password=None, *, auto_updates=True):
    server = ThreadingHTTPServer(('127.0.0.1', 0), Fixtures)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    fixture = f'http://127.0.0.1:{server.server_port}'
    temporary = tempfile.TemporaryDirectory(prefix='aelora-integration-')
    # Windows TEMP can use an 8.3 alias, which .NET expands in paths returned by the app.
    data = Path(temporary.name).resolve(strict=True)
    # Never collide with a user's existing aria2 RPC server on port 6800.
    if real:
        (data / 'state.json').write_text(json.dumps({'settings': {'localRpcPort': free_port()}}), encoding='utf-8')
    logs = open(data / 'app.log', 'w', encoding='utf-8')
    port = free_port()
    base = f'http://127.0.0.1:{port}'
    env = {**os.environ, 'AELORA_DESKTOP': 'false', 'AELORA_DATA_DIR': str(data), 'AELORA_DOWNLOAD_DIR': str(data / 'downloads'), 'AELORA_LOCAL_ENABLED': str(real).lower(), 'ASPNETCORE_URLS': base, 'ASPNETCORE_ENVIRONMENT': 'Production',
           # Release checks reach the fixture instead of GitHub.
           'AELORA_UPDATE_CHECK': str(auto_updates).lower(), 'AELORA_UPDATE_URL': fixture + '/github/releases/latest'}
    if password is None:
        env.pop('AELORA_PASSWORD', None)
    else:
        env['AELORA_PASSWORD'] = password
    published = os.environ.get('TEST_PUBLISH_DIR')
    if published:
        executable = Path(published).resolve() / ('Aelora.exe' if os.name == 'nt' else 'Aelora')
        command = [str(executable)]
        cwd = data  # Verify assets resolve even outside the publish directory.
    else:
        dll = ROOT / 'src/Aelora/bin/Release/net10.0/Aelora.dll'
        if not dll.exists():
            dll = ROOT / 'src/Aelora/bin/Debug/net10.0/Aelora.dll'
        command = ['dotnet', str(dll)]
        cwd = ROOT / 'src/Aelora'
    proc = subprocess.Popen(command, cwd=cwd, env=env, stdout=logs, stderr=subprocess.STDOUT)
    cleaned = False

    def cleanup():
        nonlocal cleaned
        if cleaned:
            return
        cleaned = True
        proc.terminate()
        try:
            proc.wait(timeout=12)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()
        server.shutdown()
        logs.close()
        try:
            temporary.cleanup()
        except PermissionError:
            pass

    atexit.register(cleanup)

    def app_log():
        logs.flush()
        return (data / 'app.log').read_text(encoding='utf-8', errors='replace')

    for _ in range(200):
        try:
            request.urlopen(base + '/healthz', timeout=1)
            break
        except (OSError, error.URLError):
            if proc.poll() is not None:
                raise RuntimeError(app_log())
            time.sleep(.15)
    else:
        raise RuntimeError('Application startup timed out\n' + app_log())
    jar = http.cookiejar.CookieJar()
    client = request.build_opener(request.HTTPCookieProcessor(jar))

    def api(path, method='GET', body=None, expected=200, csrf=True, raw=False, headers=None):
        headers = {'Content-Type': 'application/json', **(headers or {})}
        if csrf:
            headers['X-Aelora'] = '1'
        payload = None if body is None else json.dumps(body).encode()
        req = request.Request(base + '/api' + path, data=payload, headers=headers, method=method)
        try:
            response = client.open(req, timeout=40)
        except error.HTTPError as ex:
            response = ex
        content = response.read()
        assert response.status == expected, (path, response.status, content.decode(errors='replace'), app_log())
        if raw:
            return content, response.headers
        return json.loads(content) if content else None

    assert request.urlopen(base).status == 200
    assert not (data / 'initial-password.txt').exists()
    if password is None:
        assert api('/auth') == {'authenticated': True, 'passwordRequired': False}
        api('/nodes/local/select', 'POST', expected=403, csrf=False)
        api('/auth/logout', 'POST', expected=403, csrf=False)
        api('/auth/logout', 'POST', expected=200, csrf=False, headers={'X-Aria2Fast': '1'})
        config = api('/state')
        assert config['auth'] == {'passwordRequired': False, 'managedByEnv': False}, config['auth']
    else:
        assert api('/auth') == {'authenticated': False, 'passwordRequired': True}
        api('/state', expected=401)
        api('/auth/login', 'POST', {'password': password}, expected=403, csrf=False)
        api('/auth/login', 'POST', {'password': 'incorrect'}, expected=401)
        api('/auth/login', 'POST', {'password': password})
        config = api('/state')
        assert config['auth'] == {'passwordRequired': True, 'managedByEnv': True}, config['auth']
    if real:
        assert config['local']['running'] and not config['local']['error'], (config['local'], app_log())
    settings = config['settings']
    settings['mikanSites'] = [fixture]
    api('/settings', 'PUT', settings)
    if not real:
        api('/nodes', 'POST', {'id': 'fixture', 'name': '测试节点', 'url': fixture + '/jsonrpc', 'secret': 'test', 'downloadDirectory': '/downloads'})
        api('/nodes/fixture/select', 'POST')
    return base, fixture, api, cleanup, str(data)
