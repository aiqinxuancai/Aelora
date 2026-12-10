"""Local API/real-package smoke tests. No external credentials or networks needed."""
import argparse
import atexit
import base64
import hashlib
import http.cookiejar
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import math
import os
import re
from pathlib import Path
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import zlib
from datetime import datetime, timezone, timedelta
from urllib import request, error, parse

ROOT = Path(__file__).resolve().parents[1]
PASSWORD = 'integration-password-2026'
PAYLOAD = 'Aelora 下载验证\n'.encode() * 4096
TASKS = {}
OTHER_NODE_TASKS = {}
COUNTER = 0
FEED_VERSION = 1
NOTIFICATIONS = []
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


def start_app(real=False, password=None):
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
           'AELORA_UPDATE_URL': fixture + '/github/releases/latest'}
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


def check_mikan_sites(api, fixture):
    """Site list: checked in the background through the proxy, first reachable one used everywhere, posters served by this server."""
    config = api('/state')['settings']
    assert config['mikanSites'] == [fixture] and 'mikanBaseUrl' not in config and 'mikanFallbackUrl' not in config, config
    status = api('/mikan/sites')
    assert status['active'] == fixture and status['sites'][0]['available'] and status['sites'][0]['elapsedMs'] is not None, status
    checks = len(MIKAN_CHECKS)
    api('/settings', 'PUT', {**config, 'mikanSites': [fixture + '/mikan']}, expected=400)
    api('/settings', 'PUT', {**config, 'mikanSites': ['', ' ']}, expected=400)
    # Saving other settings keeps the result; changing the sites checks them again in the background.
    api('/settings', 'PUT', {**config, 'subscriptionIntervalMinutes': 30})
    assert api('/mikan/sites')['checkedAt'] == status['checkedAt'] and len(MIKAN_CHECKS) == checks
    dead = 'http://127.0.0.1:1'
    api('/settings', 'PUT', {**config, 'mikanSites': [dead + '/', fixture, fixture + '/']})
    assert api('/state')['settings']['mikanSites'] == [dead, fixture]
    status = api('/mikan/sites')
    assert status['active'] == fixture and [s['available'] for s in status['sites']] == [False, True], status
    assert status['sites'][0]['error'] and len(MIKAN_CHECKS) == checks + 1, status
    assert api('/mikan/sites/check', 'POST')['active'] == fixture and len(MIKAN_CHECKS) == checks + 2
    checks = len(MIKAN_CHECKS)
    # An unreachable first site is skipped; Mikan links saved with any address are read from the site in use.
    preview = api('/subscriptions/preview', 'POST', {'url': 'https://mikanani.me/RSS/Bangumi?bangumiId=123&subgroupid=1', 'filter': '', 'isFilterRegex': False})
    assert preview['title'] == '测试订阅' and preview['items'], preview
    calendar = api('/anime?year=2025&season=' + parse.quote('夏'))
    assert calendar[0]['url'] == fixture + '/Home/Bangumi/123', calendar[0]
    assert calendar[0]['image'] == '/api/anime/image?path=' + parse.quote('/images/Bangumi/calendar-123.png?width=400', safe=''), calendar[0]
    # Posters: raster images only, cached by browsers, never fetched from other hosts.
    image, headers = api(calendar[0]['image'][len('/api'):], raw=True)
    assert image == POSTER and headers['Content-Type'] == 'image/png' and 'max-age' in headers['Cache-Control'], headers
    assert '/images/Bangumi/calendar-123.png?width=400' in MIKAN_IMAGES
    api('/anime/image?path=' + parse.quote('/images/evil.svg', safe=''), expected=502)
    for bad in ['/state.json', '/images/../state.json', 'https://evil.example/images/a.png', '']:
        api('/anime/image?path=' + parse.quote(bad, safe=''), expected=400)
    poster, headers = api('/anime/123/poster', raw=True)
    assert poster == POSTER and headers['Content-Type'] == 'image/png', headers
    # Thumbnails are requested from Mikan at their own size, cropped to 2:3 (the calendar card used a square).
    assert MIKAN_IMAGES[-1] == '/images/Bangumi/calendar-123.png?width=144&height=216&format=webp', MIKAN_IMAGES[-1]
    api('/anime/123/poster?w=96', raw=True)
    assert MIKAN_IMAGES[-1] == '/images/Bangumi/calendar-123.png?width=96&height=144&format=webp', MIKAN_IMAGES[-1]
    api('/anime/123/poster?w=400', expected=400)
    api('/anime/999999/poster', expected=404)
    api('/anime/abc/poster', expected=400)
    api('/anime/mikan/search?q=' + parse.quote('测试作品'))
    api('/anime/123?generateAi=false')
    assert len(MIKAN_CHECKS) == checks, 'Requests use the chosen site and never check the sites themselves'
    api('/settings', 'PUT', {**config, 'mikanSites': [fixture]})
    assert [(s['url'], s['available']) for s in api('/mikan/sites')['sites']] == [(fixture, True)]
    print('PASS Mikan sites: checked in the background only, list validation, unreachable site skipped, any Mikan address read from the site in use, posters through the server')


def check_subscription_torrent(api, fixture, node, data):
    def task_gids():
        snapshot = api('/tasks?node=' + node)
        return {task['gid'] for status in ('active', 'waiting', 'stopped') for task in snapshot[status]}

    settings = api('/state')['settings']
    api('/settings', 'PUT', {**settings, 'mikanSites': ['http://127.0.0.1:1']})
    directory = Path(data) / 'downloads'
    sub = api('/subscriptions', 'POST', {'name': 'BT fixture', 'url': fixture + '/feed-torrent', 'nodeId': node,
                                         'enabled': False, 'directory': str(directory), 'namePath': 'BT fixture', 'season': 2})
    sub_path = '/subscriptions/' + sub['id']
    torrent_path = '/torrents/download?id=1'
    before = task_gids()
    requests = SOURCE_REQUESTS.count(torrent_path)
    result = api(sub_path + '/redownload', 'POST')
    assert result == {'submitted': 1, 'skipped': 0, 'errors': []}, result
    entry, = next(s for s in api('/subscriptions') if s['id'] == sub['id'])['history']
    gid = entry['gid']
    assert entry['url'] == fixture + torrent_path
    assert SOURCE_REQUESTS.count(torrent_path) == requests + 1
    assert task_gids() - before == {gid}
    task = api('/tasks/' + gid + '?node=' + node)
    assert Path(task['dir']) == directory / 'BT fixture' / 'Season 2', task
    if node == 'local':
        assert task['bittorrent']['info']['name'] == 'source-fixture.bin', task
    else:
        assert task['files'][0]['uris'][0]['uri'] == 'fixture.torrent', task
    api('/subscriptions', 'POST', {**sub, 'enabled': True})
    assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == 0
    api('/tasks/action', 'POST', {'action': 'remove', 'gids': [gid], 'nodeId': node})
    api(sub_path, 'DELETE')
    api('/settings', 'PUT', settings)
    print('PASS subscription torrent: typed enclosure without a .torrent suffix creates a single BT task')


def check_subscription_dedup(api, fixture, node):
    feed = '/RSS/subscription-dedup?kind='
    directory = '/downloads/subscription-dedup'
    other = 'other-download-node'
    original_tasks = set(TASKS)
    subscriptions = []

    def gids(sub):
        history = next(s['history'] for s in api('/subscriptions') if s['id'] == sub['id'])
        return {entry['gid'] for entry in history if entry['gid']}

    def check(sub):
        return api('/subscriptions/check', 'POST', {'id': sub['id']})

    def add(url, expected=1, **options):
        tasks = OTHER_NODE_TASKS if options.get('nodeId') == other else TASKS
        before = set(tasks)
        sub = api('/subscriptions', 'POST', {'name': 'Subscription overlap', 'url': url, 'nodeId': node,
                                             'directory': directory, **options})
        subscriptions.append(sub)
        result = check(sub)
        assert not result['errors'] and result['submitted'] in (0, expected), result
        # The periodic check can take the same item before this explicit check starts.
        assert len(set(tasks) - before) == expected and gids(sub) == set(tasks) - before, (sub, result)
        return sub

    api('/nodes', 'POST', {'id': other, 'name': 'Other download node', 'url': fixture + '/jsonrpc-other', 'downloadDirectory': directory})
    try:
        plain = add(fixture + feed + 'plain')
        assert check(plain)['submitted'] == 0
        previous_gids = gids(plain)
        result = api('/subscriptions/' + plain['id'] + '/redownload', 'POST')
        assert result['submitted'] == 1 and not result['errors'], result
        assert len(gids(plain) - previous_gids) == 1
        add(fixture + feed + 'plain-overlap', expected=0)

        first = add('https://mikanani.me' + feed + 'torrent', namePath='Show', season=2)
        final_directory = directory + '/Show/Season 2'
        gid, = gids(first)
        assert TASKS[gid]['dir'] == final_directory and TASKS[gid]['infoHash'] == SUBSCRIPTION_TORRENT_HASH
        alias = add('https://mikanime.tv' + feed + 'torrent', expected=0, directory=final_directory)
        overlap = add(fixture + feed + 'torrent-overlap', expected=0, directory=final_directory)
        assert check(alias)['submitted'] == check(overlap)['submitted'] == 0
        pair = add(fixture + feed + 'torrent-pair', expected=0, directory=final_directory)
        result = api('/subscriptions/' + pair['id'] + '/redownload', 'POST')
        assert result['submitted'] == 1 and not result['errors'] and len(gids(pair)) == 1, result
        add('https://mikanime.tv' + feed + 'torrent-overlap', directory=directory + '/Other Season')
        add(fixture + feed + 'torrent', nodeId=other, directory=final_directory)

        legacy_url = fixture + '/feed?prefix=legacy-subscription-dedup'
        legacy_dir = directory + '/Legacy'
        legacy_gid = 'f000000000000001'
        TASKS[legacy_gid] = {**TASKS[gid], 'gid': legacy_gid, 'status': 'complete', 'dir': legacy_dir}
        legacy = {'name': 'Legacy history', 'url': legacy_url, 'nodeId': node, 'directory': directory + '/Moved',
                  'enabled': False, 'history': [{'key': 'legacy-release', 'title': 'Legacy release', 'gid': legacy_gid,
                                                 'url': fixture + '/torrents/dedup-first.torrent', 'time': '2026-01-01T00:00:00Z'}]}
        assert api('/backup/import', 'POST', [legacy])['imported'] == 1
        legacy = next(s for s in api('/subscriptions') if s['url'] == legacy_url)
        subscriptions.append(legacy)
        add(fixture + feed + 'torrent-overlap&case=legacy', expected=0, directory=legacy_dir)
        assert gids(legacy) == {legacy_gid}
    finally:
        for sub in subscriptions:
            api('/subscriptions/' + sub['id'], 'DELETE')
        api('/nodes/' + other, 'DELETE')
        for gid in set(TASKS) - original_tasks:
            TASKS.pop(gid, None)
        OTHER_NODE_TASKS.clear()
    print('PASS subscription dedup: single round, redownload, Mikan aliases, torrent hash, node and destination isolation, legacy history')


def check_subscription_dedup_real(api, data):
    feed = '/RSS/subscription-dedup?kind=torrent'
    directory = Path(data) / 'downloads' / 'subscription-dedup'

    def add(origin):
        return api('/subscriptions', 'POST', {'name': 'Subscription overlap', 'url': origin + feed, 'nodeId': 'local',
                                              'directory': str(directory)})

    def history(sub):
        return next(s['history'] for s in api('/subscriptions') if s['id'] == sub['id'])

    downloaded = directory / 'subscription-overlap.bin'

    def check(sub):
        return api('/subscriptions/check', 'POST', {'id': sub['id']})

    def wait_for_download(sub):
        entry, = history(sub)
        gid = entry['gid']
        task_path = '/tasks/' + gid + '?node=local'
        for _ in range(100):
            task = api(task_path)
            if task['status'] in ('complete', 'error'):
                break
            time.sleep(.1)
        assert task['status'] == 'complete' and task['infoHash'] == SUBSCRIPTION_TORRENT_HASH, task
        assert downloaded.read_bytes() == SUBSCRIPTION_PAYLOAD
        return gid

    first = add('https://mikanani.me')
    result = check(first)
    assert result['submitted'] == 1 and not result['errors'], result
    gid = wait_for_download(first)
    alias = add('https://mikanime.tv')
    result = check(alias)
    assert result['submitted'] == 0 and result['duplicates'] == 1 and not result['errors'], result

    def completed_notice():
        return any(n['message'] == '下载完成：subscription-overlap.bin' for n in api('/state')['notices'])

    for _ in range(100):
        if completed_notice():
            break
        time.sleep(.1)
    else:
        raise AssertionError('Subscription completion was not recorded')
    action = api('/tasks/action', 'POST', {'action': 'forget', 'gids': [gid], 'nodeId': 'local'})
    assert not action[0]['error'], action

    result = check(alias)
    assert result['submitted'] == 0 and result['duplicates'] == 1 and not result['errors'], result
    assert not any(entry['gid'] for entry in history(alias))
    snapshot = api('/tasks?node=local')
    assert not any(task.get('infoHash') == SUBSCRIPTION_TORRENT_HASH
                   for status in ('active', 'waiting', 'stopped') for task in snapshot[status])
    assert downloaded.read_bytes() == SUBSCRIPTION_PAYLOAD

    downloaded.unlink()
    result = check(alias)
    assert result['submitted'] == 1 and not result['errors'], result
    wait_for_download(alias)

    downloaded.unlink()
    replacement = add('https://mikanani.tv')
    result = check(replacement)
    assert result['submitted'] == 1 and not result['errors'], result
    wait_for_download(replacement)
    for sub in (first, alias, replacement):
        api('/subscriptions/' + sub['id'], 'DELETE')
    print('PASS real aria2 subscription dedup: Mikan alias does not resubmit after completion and result removal')


def check_subscription_names(api, fixture, node):
    """Subscriptions saved without a name are named from their feed; Mikan works carry a poster."""
    mikan = api('/subscriptions', 'POST', {'name': '', 'url': fixture + '/RSS/Search?searchstr=' + parse.quote('测试作品'), 'nodeId': node, 'enabled': False})
    assert mikan['name'] == '测试作品 · Mikan', mikan
    plain = api('/subscriptions', 'POST', {'name': '  ', 'url': fixture + '/feed?naming=1', 'nodeId': node, 'enabled': False})
    assert plain['name'] == '测试订阅', plain
    named = api('/subscriptions', 'POST', {'name': ' 自定义 ', 'url': fixture + '/feed?naming=2', 'nodeId': node, 'enabled': False})
    assert named['name'] == '自定义', named
    linked = api('/subscriptions', 'POST', {'name': '', 'url': fixture + '/RSS/Bangumi?bangumiId=123&subgroupid=1', 'nodeId': node, 'enabled': False})
    assert linked['mikanId'] == '123' and linked['name'] == '测试订阅', linked
    listed = {s['id']: s for s in api('/subscriptions')}
    assert listed[linked['id']]['posters'] == ['/api/anime/123/poster'] and listed[plain['id']]['posters'] == [], listed[linked['id']]
    files = api('/subscriptions/' + linked['id'] + '/files')
    assert files == {'local': False, 'files': [], 'totalSize': 0} or node == 'local', files
    api('/subscriptions/missing/files', expected=404)
    for sub in [mikan, plain, named, linked]:
        assert api('/subscriptions/' + sub['id'] + '?deleteFiles=true', 'DELETE') == {'deleted': 0, 'failed': []}
    assert not any(s['id'] in {mikan['id'], plain['id'], named['id'], linked['id']} for s in api('/subscriptions'))
    print('PASS subscription names from feeds, Mikan posters listed, deleting without local files')


def finished_subscription(api, sub_id, data):
    gids = [h['gid'] for h in next(s for s in api('/subscriptions') if s['id'] == sub_id)['history'] if h['gid']]
    for _ in range(150):
        tasks = [api('/tasks/' + gid + '?node=local') for gid in gids]
        if all(t['status'] == 'complete' for t in tasks):
            return gids, [Path(data) / t['files'][0]['path'] for t in tasks]
        time.sleep(.2)
    raise AssertionError(tasks)


def check_subscription_files(api, fixture, data):
    """Real aria2: deleting a subscription with its files removes only what it downloaded, even in a shared folder."""
    first = api('/subscriptions', 'POST', {'name': '删除文件测试', 'url': fixture + '/feed?prefix=keep-a', 'nodeId': 'local', 'namePath': '删除测试'})
    other = api('/subscriptions', 'POST', {'name': '同目录订阅', 'url': fixture + '/feed?prefix=keep-b', 'nodeId': 'local', 'namePath': '删除测试'})
    for sub in [first, other]:
        assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == FEED_VERSION
    gids, paths = finished_subscription(api, first['id'], data)
    _, kept = finished_subscription(api, other['id'], data)
    assert paths[0].parent == kept[0].parent, (paths, kept)
    sidecar = paths[0].with_name(paths[0].stem + '.chs.ass')
    sidecar.write_text('subtitle', encoding='utf-8')  # Not a video: only an aria2 file of this subscription, so not a sidecar either.
    listed = api('/subscriptions/' + first['id'] + '/files')
    names = sorted(Path(f['path']).name for f in listed['files'])
    assert listed['local'] and names == sorted(p.name for p in paths) and listed['totalSize'] == len(PAYLOAD) * len(paths), listed
    result = api('/subscriptions/' + first['id'] + '?deleteFiles=true', 'DELETE')
    assert result == {'deleted': len(paths), 'failed': []}, result
    assert not any(p.exists() for p in paths) and all(p.exists() for p in kept) and sidecar.exists()
    for gid in gids:
        api('/tasks/' + gid + '?node=local', expected=502)
    api('/subscriptions/' + other['id'], 'DELETE')
    assert all(p.exists() for p in kept), 'Deleting without the option keeps files'
    print('PASS deleting a subscription with its files: only its own downloads, tasks removed, shared folder kept')


def check_subscription_files_after_restart(api, fixture, data):
    """Relative custom directory and disabled media library must work after aria2 forgets the results."""
    settings = api('/state')['settings']
    api('/settings', 'PUT', {**settings, 'library': {**settings['library'], 'enabled': False}})
    directory = 'shared-relative'
    first = api('/subscriptions', 'POST', {'name': '重启后删除', 'url': fixture + '/feed?prefix=restart-a', 'nodeId': 'local', 'directory': directory})
    other = api('/subscriptions', 'POST', {'name': '重启后保留', 'url': fixture + '/feed?prefix=restart-b', 'nodeId': 'local', 'directory': directory})
    for sub in [first, other]:
        assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == FEED_VERSION
    gids, paths = finished_subscription(api, first['id'], data)
    _, kept = finished_subscription(api, other['id'], data)
    assert all(p.is_file() and p.parent == Path(data) / directory for p in [*paths, *kept]), (paths, kept)
    endpoint = '/subscriptions/' + first['id']
    before = api(endpoint + '/files')
    assert {Path(f['path']) for f in before['files']} == set(paths), (before, paths)
    assert api('/local/restart', 'POST')['running']
    for gid in gids:
        api('/tasks/' + gid + '?node=local', expected=502)
    assert api(endpoint + '/files') == before
    replaced = paths.pop()
    replaced.write_bytes(b'a replacement at the same path')
    assert {Path(f['path']) for f in api(endpoint + '/files')['files']} == set(paths)
    legacy = replaced.with_name('legacy.mkv')
    legacy.write_bytes(b'old file with no task')
    browse = api(endpoint + '/files/browse')
    choices = {f['path']: f for f in browse['files']}
    assert not any(p.name in choices for p in kept), choices
    chosen = {'root': browse['root'], 'files': [choices[legacy.name], choices[paths[0].name]], 'deleteFiles': True}
    assert api(endpoint + '/delete', 'POST', chosen) == {'deleted': len(paths) + 1, 'failed': []}
    assert not any(p.exists() for p in [*paths, legacy]) and all(p.exists() for p in [*kept, replaced])
    api('/subscriptions/' + other['id'], 'DELETE')
    api('/settings', 'PUT', settings)
    print('PASS subscription files after aria2 restart with a relative custom directory and media library disabled')


def check_legacy_subscription_files(api, fixture, data):
    """Without a GID or library origin, the dialog can browse and delete only the files explicitly selected."""
    root = Path(data) / 'old-subscription-downloads'
    folder = root / '旧作品' / 'Season 2'
    folder.mkdir(parents=True)
    episode = folder / '旧剧集.mkv'
    subtitle = folder / '旧剧集.chs.ass'
    unrelated = folder / '另一订阅.mkv'
    partial = folder / '下载中.mkv'
    control = partial.with_suffix('.mkv.aria2')
    for file in (episode, subtitle, unrelated, partial, control):
        file.write_bytes(b'fixture')
    sub = api('/subscriptions', 'POST', {
        'name': '没有来源记录的旧订阅', 'url': fixture + '/feed?legacy=1', 'nodeId': 'local', 'enabled': False,
        'directory': root.name, 'namePath': '旧作品', 'season': 2,
        'history': [{'key': 'old', 'title': '旧剧集', 'url': fixture + '/expired.torrent',
                     'time': '2024-01-01T00:00:00Z', 'skipped': True}]
    })
    endpoint = '/subscriptions/' + sub['id']
    assert api(endpoint + '/files')['files'] == []
    browse = api(endpoint + '/files/browse')
    assert Path(browse['directory']) == folder and browse['parent'] == '旧作品', browse
    assert browse['files'][0]['name'] == episode.name and browse['files'][0]['matchesHistory'], browse
    assert {f['name'] for f in browse['files']} == {episode.name, subtitle.name, unrelated.name}, browse
    up = api(endpoint + '/files/browse?directory=' + parse.quote(browse['parent']))
    assert up['parent'] == '' and up['folders'][0]['path'] == '旧作品/Season 2', up
    api(endpoint + '/files/browse?directory=../', expected=400)
    choice = browse['files'][0]
    api(endpoint + '/delete', 'POST', {'root': browse['root'], 'files': [{**choice, 'path': '../state.json'}]}, expected=400)
    episode.write_bytes(b'file changed after it appeared in the preview')
    api(endpoint + '/delete', 'POST', {'root': browse['root'], 'files': [choice]}, expected=400)
    assert any(s['id'] == sub['id'] for s in api('/subscriptions')) and episode.is_file()
    browse = api(endpoint + '/files/browse')
    chosen = [f for f in browse['files'] if f['name'] in (episode.name, subtitle.name)]
    assert api(endpoint + '/delete', 'POST', {'root': browse['root'], 'files': chosen}) == {'deleted': 2, 'failed': []}
    assert not episode.exists() and not subtitle.exists() and all(p.is_file() for p in (unrelated, partial, control))
    assert all(s['id'] != sub['id'] for s in api('/subscriptions'))
    print('PASS legacy subscription files are selectable without task records, with scope and stale-file checks')


def check_anime_sources(api, fixture, node):
    """Resource search, Torznab and generic torrent prefetch against local fixtures (fixture RPC records addUri / addTorrent)."""
    config = api('/state')['settings']
    sources = config['animeSources']
    assert config['proxyTorrentDownloads'] is True and sources['mikan']['enabled'] and sources['acgRip']['enabled'] and not sources['acgnx']['enabled'], config
    for key, path in [('acgRip', '/acgrip'), ('nyaa', '/nyaa/'), ('dmhy', '/dmhy'), ('acgnx', '/acgnx')]:
        sources[key] = {'enabled': True, 'baseUrl': fixture + path}
    api('/settings', 'PUT', config)
    api('/settings', 'PUT', {**config, 'animeSources': {**sources, 'nyaa': {'enabled': True, 'baseUrl': 'javascript:alert(1)'}}}, expected=400)
    endpoint = {'id': 'fx', 'name': 'Fixture Prowlarr', 'url': fixture + '/torznab/api', 'apiKey': TORZNAB_KEY, 'categories': '5070'}
    api('/anime/torznab', 'POST', {**endpoint, 'url': fixture + '/torznab/api?apikey=leak'}, expected=400)
    api('/anime/torznab', 'POST', endpoint)
    caps = api('/anime/torznab/test', 'POST', endpoint)
    assert caps['title'] == 'Fixture Indexer' and caps['anime'] and caps['searchAvailable'], caps
    assert 'Invalid API Key' in str(api('/anime/torznab/test', 'POST', {**endpoint, 'apiKey': 'wrong'}, expected=502))
    assert [s['id'] for s in api('/anime/sources')] == ['mikan', 'acgrip', 'nyaa', 'dmhy', 'acgnx', 'torznab:fx']

    results = {r['sourceId']: r for r in api('/anime/search?source=all&q=' + parse.quote('测试作品'))}
    assert results['acgnx']['error'] and results['acgnx']['items'] == [], results['acgnx']
    assert '人机验证' in results['acgnx']['error'], results['acgnx']
    acg = results['acgrip']['items']
    assert len(acg) == 2 and acg[0]['url'] == fixture + '/torrents/acg-1.torrent' and acg[0]['pageUrl'] == fixture + '/acgrip/t/1', acg
    assert results['acgrip']['subscribeRssUrl'] == fixture + '/acgrip/.xml?term=' + parse.quote('测试作品'), results['acgrip']
    mikan = results['mikan']
    assert mikan['subscribeRssUrl'] == fixture + '/RSS/Search?searchstr=' + parse.quote('测试作品'), mikan
    assert mikan['items'][0]['published'] == '2026-10-17T23:42:00+08:00' and mikan['items'][0]['size'] == '1073741824', mikan
    assert mikan['items'][0]['url'] == f'{fixture}/Download/20261017/{INFO_HASH}.torrent' and mikan['items'][0]['pageUrl'] == f'{fixture}/Home/Episode/{INFO_HASH}', mikan
    # Bangumi matches open the same detail as calendar cards; reading stops before the resource table.
    bangumi = api('/anime/mikan/search?q=' + parse.quote('测试作品'))
    assert [(c['id'], c['name']) for c in bangumi] == [('123', 'Fixture Anime'), ('789', '周日待发布 & 新番'), ('555', 'Hidden Anime')], bangumi
    assert bangumi[0]['url'] == fixture + '/Home/Bangumi/123', bangumi
    assert bangumi[0]['image'] == '/api/anime/image?path=' + parse.quote('/images/Bangumi/search-123.png?width=400&height=400', safe=''), bangumi
    hidden = api('/anime/555?generateAi=false')
    assert hidden['name'] == 'Hidden Anime' and hidden['groups'] == [{'name': '全部字幕组', 'url': fixture + '/RSS/Bangumi?bangumiId=555'}], hidden
    assert api('/anime/mikan/search?q=nothing') == []
    api('/anime/mikan/search?q=', expected=400)
    nyaa = results['nyaa']['items'][0]
    assert nyaa['size'] == '1503238554' and nyaa['seeders'] == 120 and nyaa['pageUrl'] == fixture + '/nyaa/view/1', nyaa
    assert results['dmhy']['items'][0]['url'].startswith('magnet:') and results['dmhy']['items'][0]['size'] == ''
    torznab = results['torznab:fx']
    assert torznab['sourceName'] == 'Fixture Prowlarr' and len(torznab['items']) == 2 and torznab['items'][0]['leechers'] == 3, torznab
    assert 'apikey' not in torznab['subscribeRssUrl'] and 'cat=5070' in torznab['subscribeRssUrl'], torznab
    api('/anime/search?source=nyaa&q=x&category=1_3&filter=2')
    assert any(p.startswith('/nyaa/?page=rss&q=x&c=1_3&f=2') for p in SOURCE_REQUESTS), SOURCE_REQUESTS
    api('/anime/search?source=nyaa&q=x&category=bad', expected=400)
    api('/anime/search?source=all&q=', expected=400)
    api('/anime/search?source=missing&q=x', expected=400)

    # Torznab subscriptions are stored without the key; the server adds it, and download links 302 to magnets.
    preview = api('/subscriptions/preview', 'POST', {'url': torznab['subscribeRssUrl'], 'filter': '', 'isFilterRegex': False})
    assert len(preview['items']) == 2, preview
    sub = api('/subscriptions', 'POST', {'name': 'Torznab 订阅', 'url': torznab['subscribeRssUrl'], 'nodeId': node})
    before = set(TASKS)
    assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == 2
    added = [TASKS[g] for g in set(TASKS) - before]
    assert sorted(t['files'][0]['uris'][0]['uri'] for t in added) == [f'magnet:?xt=urn:btih:{digest}&dn=torznab-{i}' for i, digest in enumerate(TORZNAB_HASHES, 1)], added
    backup = json.dumps(api('/backup'))
    assert TORZNAB_KEY not in backup and 'apikey=***' in backup, backup

    # Generic .torrent prefetch, outside the Mikan host (whose fallback would reach the real site).
    config = api('/state')['settings']
    mikan = config['mikanSites']
    api('/settings', 'PUT', {**config, 'mikanSites': ['https://mikan.invalid']})

    def add(url):
        before = set(TASKS)
        result = api('/tasks', 'POST', {'urls': [url], 'nodeId': node, 'directory': None})[0]
        new = [TASKS[g] for g in set(TASKS) - before]
        return result, (new[0]['files'][0]['uris'][0]['uri'] if new else None)

    assert add(fixture + '/torrents/valid.torrent')[1] == 'fixture.torrent'
    assert add(fixture + '/torrents/hop.torrent')[1] == 'fixture.torrent'
    result, uri = add(fixture + '/torrents/html.torrent')
    assert uri is None and '不是有效种子' in result['error'], result
    unreachable = f'http://127.0.0.1:{free_port()}/missing.torrent'
    assert add(unreachable)[1] == unreachable
    assert any('已交由下载节点直接下载' in n['message'] for n in api('/state')['notices'])
    api('/settings', 'PUT', {**api('/state')['settings'], 'proxyTorrentDownloads': False})
    assert add(fixture + '/torrents/valid.torrent')[1] == fixture + '/torrents/valid.torrent'
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'proxyTorrentDownloads': True, 'mikanSites': mikan})
    api('/subscriptions/' + sub['id'], 'DELETE')
    print('PASS anime sources: multi-source search, isolation, Torznab caps/key injection/302 magnet, torrent prefetch')


def check_library(api, fixture, data, base):
    """Media library: subscription folder → Mikan page → Bangumi subject, search fallback, poster cache and manual match."""
    downloads = Path(data) / 'downloads'

    def touch(path):
        target = downloads / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(b'video')

    config = api('/state')['settings']
    library = config['library']
    assert library['enabled'] and library['fetchMetadata'] and library['bangumiApiUrl'] == 'https://api.bgm.tv', library
    api('/settings', 'PUT', {**config, 'library': {**library, 'scanIntervalMinutes': 1}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'bangumiApiUrl': 'file:///etc/passwd'}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'bangumiApiUrl': fixture + '/bgm'}})
    sub = api('/subscriptions', 'POST', {'name': '测试番剧 · Fixture Group', 'url': fixture + '/RSS/123?group=library', 'nodeId': 'local', 'namePath': '测试番剧', 'season': 1, 'mikanId': '123', 'enabled': False})
    assert sub['mikanId'] == '123' and sub['bgmId'] is None, sub
    for episode in (1, 2, 3):
        touch(f'测试番剧/Season 1/[Fixture] 测试番剧 - {episode:02d} [1080p].mkv')
    touch('测试番剧/Season 1/[Fixture] 测试番剧 - 03 [1080p].mkv.aria2')  # still downloading
    touch('测试番剧/Season 1/[Fixture] 测试番剧 - 01 [1080p].ass')
    (downloads / '测试番剧/Season 1/[Fixture] 测试番剧 - 01 [1080p].danmaku.xml').write_text(DANMAKU_XML, encoding='utf-8')
    touch('[ANi] Search Show - 05 [1080P].mp4')
    status = api('/library/scan', 'POST')
    assert status['series'] == 2 and status['episodes'] == 3 and status['lastScan'], status
    for _ in range(150):
        overview = api('/library')
        if all(s['status'] != 'Pending' for s in overview['series']):
            break
        time.sleep(.2)
    series = {s['folderTitle']: s for s in overview['series']}
    work = series['测试番剧']
    assert work['status'] == 'Matched' and work['matchedBy'] == 'Mikan' and work['bgmId'] == 9001 and work['subscriptionId'] == sub['id'], work
    assert work['title'] == '测试番剧中文名' and work['score'] == 7.5 and work['episodeCount'] == 2 and work['latestEpisode'] == 2, work
    poster, headers = api(work['poster'].removeprefix('/api'), raw=True)
    assert poster.startswith(b'\x89PNG') and headers['Content-Type'] == 'image/png' and 'max-age' in headers['Cache-Control'], headers
    detail = api('/library/' + work['id'])
    assert [e['title'] for e in detail['episodes']] == ['第一集', '第二集'] and detail['metadata']['url'] == 'https://bgm.tv/subject/9001', detail
    assert next(s for s in api('/subscriptions') if s['id'] == sub['id'])['bgmId'] == 9001  # Mikan match kept on the subscription
    loose = series['Search Show']
    assert loose['status'] == 'Matched' and loose['matchedBy'] == 'Search' and loose['bgmId'] == 9002, loose
    assert loose['poster'] == '', loose  # SVG artwork is refused
    api('/library/' + loose['id'] + '/poster', expected=404)
    assert BGM_AGENTS and all('Aelora' in agent for agent in BGM_AGENTS), BGM_AGENTS

    manual = api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': 9001})
    assert manual['series']['manualMatch'] and manual['series']['bgmId'] == 9001 and manual['series']['status'] == 'Matched', manual
    api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': -1}, expected=400)
    missing = api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': 404404})
    assert missing['series']['status'] == 'Failed' and missing['series']['error'], missing
    api('/library/' + loose['id'] + '/match', 'POST', {'bgmId': 9001})
    api('/library/missing', expected=404)
    api('/library/0123456789abcdef/poster', expected=404)
    api('/library/..%2Fstate/poster', expected=404)
    api('/library/scan', 'POST')
    assert next(s for s in api('/library')['series'] if s['id'] == loose['id'])['manualMatch']

    check_playback(api, fixture, base, work, touch)
    first, second = detail['episodes']
    unmatched = api('/library/' + loose['id'])['episodes'][0]
    check_online_danmaku(api, fixture, first['id'], second['id'], unmatched['id'])

    # A subscription form opened before the match must not erase it; another Mikan work clears it.
    current = next(s for s in api('/subscriptions') if s['id'] == sub['id'])
    assert api('/subscriptions', 'POST', {**current, 'bgmId': None})['bgmId'] == 9001
    assert api('/subscriptions', 'POST', {**current, 'mikanId': '456'})['bgmId'] is None

    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'enabled': False}})
    api('/library/scan', 'POST', expected=400)
    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'enabled': True}})
    api('/subscriptions/' + sub['id'], 'DELETE')
    print('PASS media library: subscription folders, Mikan -> Bangumi, search fallback, posters, manual match, settings validation')


def check_categories(api, fixture, data):
    """Library folders and categories, AI scraping with a scripted model (manual and automatic), search provider settings."""
    downloads, external = Path(data) / 'downloads', Path(data) / 'external-movies'

    def touch(path):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b'video')

    def wait(predicate, what):
        for _ in range(150):
            value = predicate()
            if value:
                return value
            time.sleep(.2)
        raise AssertionError('timed out waiting for ' + what)

    def text(path, what):
        return wait(lambda: path.read_text(encoding='utf-8') if path.exists() else None, what)

    # NFO for Jellyfin / Emby / Kodi, written when the first-phase work matched (subject 9001 with episode titles and a PNG poster).
    show = downloads / '测试番剧'
    nfo = text(show / 'tvshow.nfo', 'tvshow.nfo')
    assert 'Written by Aelora' in nfo and '<title>测试番剧中文名</title>' in nfo and '<uniqueid type="bangumi" default="true">9001</uniqueid>' in nfo and '<plot>测试简介</plot>' in nfo, nfo
    assert (show / 'poster.png').read_bytes().startswith(b'\x89PNG') and (show / 'season01-poster.png').exists(), sorted(p.name for p in show.iterdir())
    assert '<seasonnumber>1</seasonnumber>' in text(show / 'Season 1' / 'season.nfo', 'season.nfo')
    episode = text(show / 'Season 1' / '[Fixture] 测试番剧 - 01 [1080p].nfo', 'episode NFO')
    assert '<title>第一集</title>' in episode and '<episode>1</episode>' in episode and '<aired>2026-10-01</aired>' in episode, episode

    config = api('/state')['settings']
    library = config['library']
    assert config['searchProvider'] == 'keenable' and config['keenableApiKey'] == '' and config['fetchProvider'] == 'direct' and library['writeNfo'], config['searchProvider']
    api('/settings', 'PUT', {**config, 'fetchProvider': 'browser'}, expected=400)
    for invalid in ('google', 'bing'):
        api('/settings', 'PUT', {**config, 'searchProvider': invalid}, expected=400)
    assert [(f['id'], f['path'], f['category']) for f in library['folders']] == [('downloads', '', 'Anime'), ('tvshows', 'tvshows', 'Series'), ('movies', 'movies', 'Movie')], library['folders']
    api('/settings', 'PUT', {**config, 'library': {**library, 'folders': library['folders'] + [{'id': '', 'path': str(downloads / 'movies'), 'category': 'Movie'}]}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'folders': library['folders'] + [{'id': '', 'path': 'x', 'category': 'Music'}]}}, expected=400)
    api('/settings', 'PUT', {**config, 'library': {**library, 'aiScrape': False, 'folders': library['folders'] + [{'id': '', 'path': str(external), 'category': 'Movie'}]}})
    folders = api('/state')['settings']['library']['folders']
    outside = folders[3]['id']
    assert outside.startswith('f') and folders[3]['path'] == str(external) and folders[3]['category'] == 'Movie', folders

    touch(downloads / 'tvshows' / 'AI 作品' / 'Season 1' / 'AI.Show.S01E02.1080p.mkv')
    touch(downloads / 'movies' / '网页作品 (2020)' / 'Web.Movie.2020.1080p.mkv')
    touch(external / 'Some Film (1999)' / 'film.mkv')
    api('/library/scan', 'POST')
    wait(lambda: all(s['status'] != 'Pending' for s in api('/library')['series']), 'metadata')
    works = {s['folderTitle']: s for s in api('/library')['series']}
    show, movie, film = works['AI 作品'], works['网页作品'], works['Some Film']
    assert show['category'] == 'Series' and show['folderId'] == 'tvshows' and show['season'] == 1 and show['latestEpisode'] == 2, show
    assert movie['category'] == 'Movie' and movie['year'] == 2020 and movie['episodeCount'] == 1, movie
    assert film['folderId'] == outside and film['directory'] == '@' + outside + '/Some Film (1999)' and film['year'] == 1999, film
    assert all(w['status'] == 'Unmatched' for w in (show, movie, film)), [(w['folderTitle'], w['status']) for w in (show, movie, film)]
    assert not any(w['folderTitle'] in ('tvshows', 'movies') for w in works.values())  # not anime works in the download root
    # A video outside the download directory plays and links like any other.
    episode = api('/library/' + film['id'])['episodes'][0]
    content, _ = api('/library/episodes/' + episode['id'] + '/stream', raw=True, headers={'Range': 'bytes=0-1'}, expected=206)
    assert episode['path'].startswith('@' + outside + '/') and content == b'vi', episode

    # AI scraping needs an AI service; the scripted fixture model answers per folder.
    api('/library/' + show['id'] + '/ai-scrape', 'POST', expected=400)
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'aiProfiles': [{'id': 'scrape-ai', 'name': 'AI', 'protocol': 'OpenAIChatCompletions', 'baseUrl': fixture, 'modelName': 'test', 'apiKey': 'test'}], 'selectedAiId': 'scrape-ai'})

    def scrape(work):
        assert api('/library/' + work['id'] + '/ai-scrape', 'POST')['state'] == 'running'
        return wait(lambda: (lambda d: d if d['aiScrape'] and d['aiScrape']['state'] != 'running' else None)(api('/library/' + work['id'])), 'AI scraping')

    found = scrape(show)
    assert found['aiScrape']['state'] == 'succeeded' and found['series']['bgmId'] == 9002 and found['series']['matchedBy'] == 'Ai' and found['metadata']['source'] == 'bangumi', found
    assembled = scrape(movie)
    meta = assembled['metadata']
    assert assembled['series']['matchedBy'] == 'Ai' and assembled['series']['title'] == '网页作品中文名' and meta['source'] == 'ai' and meta['summary'] == '根据网页整理的简介' and meta['airDate'] == '2020-05-01', assembled
    show_nfo = text(downloads / 'tvshows' / 'AI 作品' / 'tvshow.nfo', 'series NFO')
    assert '<uniqueid type="bangumi" default="true">9002</uniqueid>' in show_nfo, show_nfo
    episode = text(downloads / 'tvshows' / 'AI 作品' / 'Season 1' / 'AI.Show.S01E02.1080p.nfo', 'series episode NFO')
    assert '<season>1</season>' in episode and '<episode>2</episode>' in episode and '<title>第 2 集</title>' in episode, episode
    movie_nfo = text(downloads / 'movies' / '网页作品 (2020)' / 'movie.nfo', 'movie NFO')
    assert '<movie>' in movie_nfo and '<title>网页作品中文名</title>' in movie_nfo and '<year>2020</year>' in movie_nfo and 'uniqueid' not in movie_nfo, movie_nfo
    unsure = scrape(film)
    assert unsure['aiScrape']['state'] == 'failed' and '同名作品太多' in unsure['aiScrape']['message'] and unsure['series']['status'] == 'Unmatched', unsure
    # Automatic: an unmatched work gets one AI attempt after normal matching; the reason lands in its error.
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'aiScrape': True}})
    api('/library/scan', 'POST')
    wait(lambda: '同名作品太多' in (next(s for s in api('/library')['series'] if s['id'] == film['id'])['error'] or ''), 'automatic AI scraping')
    assert api('/library')['series'] and next(s for s in api('/library')['series'] if s['id'] == show['id'])['matchedBy'] == 'Ai'  # kept across scans

    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'aiProfiles': [], 'searchProvider': 'none', 'library': {**config['library'], 'folders': library['folders']}})
    assert api('/state')['settings']['searchProvider'] == 'none'
    api('/settings', 'PUT', {**api('/state')['settings'], 'searchProvider': 'keenable'})
    api('/library/scan', 'POST')
    assert not any(s['folderId'] == outside for s in api('/library')['series'])
    print('PASS media categories: library folders, series / movie grouping, outside folders, AI scraping (Bangumi ID, web metadata, unsure, automatic)')


def check_transcoding(api, data):
    """Third phase with a real ffmpeg (skipped without one): probing, embedded subtitles, remux and transcode HLS with seeking, burn-in."""
    import media_fixtures
    found = media_fixtures.tools()
    config = api('/state')['settings']
    # The download button's details: a build for this machine, saved in the data folder; nothing is downloaded here.
    download = api('/library/ffmpeg')['download']
    assert download['supported'] and download['site'] in ('gyan.dev', 'ffmpeg.martin-riedl.de'), download
    assert download['folder'] == str(Path(data) / 'ffmpeg') and download['status']['state'] == 'idle', download
    assert api('/library/ffmpeg/download')['state'] == 'idle'
    missing = api('/library/ffmpeg/test-decode', 'POST', {'ffmpegPath': str(Path(data) / 'missing-ffmpeg')}, expected=400)
    assert 'ffmpeg 和 ffprobe' in missing['error'], missing
    if not found:
        assert api('/library/ffmpeg')['available'] is False
        unavailable = api('/library/ffmpeg/test-decode', 'POST', expected=400)
        assert 'ffmpeg 和 ffprobe' in unavailable['error'], unavailable
        print('SKIP media transcoding: ffmpeg / ffprobe not found (set TEST_FFMPEG to their folder)')
        return
    ffmpeg, ffprobe = found
    decode_options = {'ffmpegPath': str(Path(ffmpeg).parent), 'vaapiDevice': '/dev/aelora-missing-vaapi-device'}
    methods = {'win32': {'d3d11va', 'cuda'}, 'linux': {'vaapi', 'cuda'}, 'darwin': {'videotoolbox'}}[sys.platform]
    advertised = subprocess.run([ffmpeg, '-hide_banner', '-hwaccels'], check=True, capture_output=True, text=True, timeout=10)
    methods.intersection_update(advertised.stdout.split())
    if methods:
        results = api('/library/ffmpeg/test-decode', 'POST', decode_options)
        codecs = {'H.264'} if sys.platform == 'darwin' else {'H.264', 'HEVC 10-bit'}
        assert {(r['method'], r['codec']) for r in results} == {(m, c) for m in methods for c in codecs}, results
        for result in results:
            assert (result['seconds'] is not None) != bool(result['error']), result
            if result['method'] == 'vaapi':
                assert result['error'], result  # The missing device must not produce a software decode success.
            assert 'base64,' not in (result['error'] or ''), result
    else:
        api('/library/ffmpeg/test-decode', 'POST', decode_options, expected=400)
    assert api('/state')['settings']['library'] == config['library']

    api('/settings', 'PUT', {**config, 'library': {**config['library'], 'ffmpegPath': str(Path(ffmpeg).parent), 'maxHeight': 720}})
    status = api('/library/ffmpeg?refresh=true')
    assert status['available'] and 'libx264' in status['encoders'] and status['version'].startswith('ffmpeg'), status
    assert api('/library/ffmpeg/test', 'POST', {'encoder': 'libx264'})['seconds'] > 0
    api('/library/ffmpeg/test', 'POST', {'encoder': 'libx265'}, expected=400)
    made = media_fixtures.make(ffmpeg, Path(data) / 'downloads')
    api('/library/scan', 'POST')
    episodes = {}
    for series in api('/library')['series']:
        for episode in api('/library/' + series['id'])['episodes']:
            episodes[episode['name']] = episode['id']
    h264, hevc = episodes[made['h264'].name], episodes[made['hevc'].name]

    media = api('/library/episodes/' + h264 + '/media')
    info = media['info']
    assert media['available'] and media['maxHeight'] == 720 and info['container'] == 'mkv' and abs(info['duration'] - 12) < 0.2, media
    assert info['video']['codec'] == 'h264' and info['video']['codecString'] == 'avc1.42E01F' and info['video']['height'] == 720, info['video']
    assert info['audio'][0]['codec'] == 'aac' and info['audio'][0]['codecString'] == 'mp4a.40.2', info['audio']
    subtitle = info['subtitles'][0]
    assert subtitle['text'] and subtitle['styled'] and subtitle['label'] == '简体中文' and len(info['fonts']) == 1, info
    vtt = api('/library/episodes/' + h264 + '/subtitles/embedded/' + str(subtitle['index']), raw=True)[0].decode()
    # Some ffmpeg versions shift the whole test file by the AAC encoder delay (about 20 ms) when writing it, so allow that.
    cue = re.search(r'(\d\d):(\d\d):(\d\d\.\d{3}) --> (\d\d):(\d\d):(\d\d\.\d{3}) line:0\n内封字幕测试\n第二行', vtt)
    assert vtt.startswith('WEBVTT') and cue, vtt
    start, end = (int(cue[1]) * 3600 + int(cue[2]) * 60 + float(cue[3])), (int(cue[4]) * 3600 + int(cue[5]) * 60 + float(cue[6]))
    assert abs(start - 0.5) < 0.05 and abs(end - start - 11.0) < 0.01, vtt
    api('/library/episodes/' + h264 + '/subtitles/embedded/99', expected=404)
    other = api('/library/episodes/' + hevc + '/media')['info']
    assert other['video']['codecString'] == 'hvc1.2.4.L' + str(other['video']['level']) + '.B0' and other['video']['bitDepth'] == 10 and other['audio'][0]['codec'] == 'flac', other

    def fetch(session, name):
        return api(session['playlist'].removeprefix('/api').replace('index.m3u8', name), raw=True)[0]

    # Remux: one segment per GOP; asking for a later segment first restarts ffmpeg there, and its timestamps match the playlist.
    copy = api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'copy'})
    playlist = fetch(copy, 'index.m3u8').decode()
    assert copy['segments'] == 6 and copy['encoder'] == 'copy' and copy['audioCopy'] and playlist.count('#EXTINF:') == 6 and '#EXT-X-ENDLIST' in playlist, (copy, playlist)
    later = fetch(copy, '4.m4s')
    init = fetch(copy, 'init.mp4')
    assert init[4:8] == b'ftyp' and {'avc1', 'mp4a'} <= media_fixtures.codecs(init), media_fixtures.codecs(init)
    starts = media_fixtures.start_times(init, later)
    assert starts and all(abs(t - 8.0) < 0.1 for t in starts.values()), starts
    first = media_fixtures.start_times(init, fetch(copy, '0.m4s'))
    assert all(abs(t) < 0.1 for t in first.values()), first
    api(copy['playlist'].removeprefix('/api').replace('index.m3u8', '6.m4s'), expected=404)

    # Transcode HEVC 10-bit to H.264 at the 720p limit, starting in the middle.
    encode = api('/library/episodes/' + hevc + '/hls', 'POST', {'mode': 'transcode', 'height': 480})
    assert encode['segments'] == math.ceil(other['duration'] / 4 - 1e-6) >= 3 and encode['height'] == 480 and encode['encoder'] == 'libx264', (encode, other['duration'])
    middle = fetch(encode, '2.m4s')
    init = fetch(encode, 'init.mp4')
    assert 'avc1' in media_fixtures.codecs(init) and 'mp4a' in media_fixtures.codecs(init), media_fixtures.codecs(init)
    assert all(abs(t - 8.0) < 0.15 for t in media_fixtures.start_times(init, middle).values()), media_fixtures.start_times(init, middle)
    remux_hevc = api('/library/episodes/' + hevc + '/hls', 'POST', {'mode': 'copy'})
    assert 'hvc1' in media_fixtures.codecs(fetch(remux_hevc, 'init.mp4'))  # Safari needs the hvc1 sample entry

    # Burning in the embedded ASS (with its font) and the failure paths.
    burned = api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'transcode', 'burn': 'embedded:' + str(subtitle['index'])})
    assert len(fetch(burned, '1.m4s')) > 1000
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'copy', 'burn': 'embedded:' + str(subtitle['index'])}, expected=400)
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'stream'}, expected=400)
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'transcode', 'audio': 42}, expected=400)
    for session in (copy, encode, remux_hevc, burned):
        api(session['playlist'].removeprefix('/api').replace('/index.m3u8', ''), 'DELETE')
    api(copy['playlist'].removeprefix('/api'), expected=404)
    api('/settings', 'PUT', {**api('/state')['settings'], 'library': {**api('/state')['settings']['library'], 'transcoding': False}})
    assert api('/library/episodes/' + h264 + '/media')['available'] is False
    api('/library/episodes/' + h264 + '/hls', 'POST', {'mode': 'copy'}, expected=400)
    api('/settings', 'PUT', config)
    print('PASS media transcoding: ffprobe details, embedded subtitles, remux and transcode HLS with seeking, hvc1 tagging, burn-in')


def check_play_link(api, fixture):
    """A finished local video notifies with a link to its player page. Needs real aria2: the fixture node is remote."""
    config = api('/state')['settings']
    api('/settings', 'PUT', {
        **config, 'publicUrl': 'https://media.example/',
        'pushEnabled': True, 'pushKey': 'deer-key', 'pushEndpoint': fixture + '/pushdeer',
        'barkEnabled': True, 'barkKey': 'bark-key', 'barkEndpoint': fixture + '/bark/'
    })
    NOTIFICATIONS.clear()
    filename = 'file-episode-01.mkv'
    result = api('/tasks', 'POST', {'urls': [fixture + '/' + filename], 'nodeId': 'local'})
    assert result[0]['error'] is None, result
    for _ in range(300):
        if any(provider == 'bark' for provider, _ in NOTIFICATIONS):
            break
        time.sleep(.2)
    received = dict(NOTIFICATIONS)
    expected = 'https://media.example/#play/' + hashlib.sha256(filename.encode()).hexdigest()[:16]
    size_kb = f'{len(PAYLOAD) // 1024} KB'
    assert received['bark'] == {
        'device_key': 'bark-key', 'title': filename, 'body': f'下载完成 · {size_kb}\n点击通知播放',
        'group': 'Aelora', 'url': expected,
    }, received
    assert received['pushdeer'] == {
        'pushkey': ['deer-key'], 'text': [filename + ' · 下载完成'], 'desp': [size_kb + '\n\n播放：' + expected], 'type': ['text'],
    }, received
    api('/settings', 'PUT', config)
    print('PASS completion notification links to the player (real aria2)')


def check_playback(api, fixture, base, work, touch):
    """Player API: streaming, subtitles, danmaku, progress, signed links, number corrections and AI recognition."""
    detail = api('/library/' + work['id'])
    first, second = detail['episodes'][0], detail['episodes'][1]
    content, headers = api('/library/episodes/' + first['id'] + '/stream', raw=True, headers={'Range': 'bytes=1-3'}, expected=206)
    assert content == b'ide' and headers['Content-Range'] == 'bytes 1-3/5' and headers['Content-Type'] == 'video/x-matroska', dict(headers)
    page = api('/library/episodes/' + first['id'])
    assert page['next'] == second['id'] and page['previous'] is None and page['type'] == 'video/x-matroska', page
    assert [t['label'] for t in page['subtitles']] == ['字幕'] and page['subtitles'][0]['format'] == 'ASS', page['subtitles']
    vtt, headers = api(page['subtitles'][0]['url'].removeprefix('/api'), raw=True)
    assert vtt.startswith(b'WEBVTT') and headers['Content-Type'].startswith('text/vtt'), dict(headers)
    api('/library/episodes/' + first['id'] + '/subtitles/5', expected=404)
    assert [source['format'] for source in page['danmaku']] == ['xml'], page['danmaku']
    danmaku = page['danmaku'][0]['url']
    xml, headers = api(danmaku.removeprefix('/api'), raw=True)
    assert xml.decode() == DANMAKU_XML and headers['Content-Type'].startswith('text/plain'), dict(headers)
    assert api('/library/episodes/' + second['id'])['danmaku'] == []
    api('/library/episodes/' + second['id'] + '/danmaku/0', expected=404)
    api('/library/episodes/0123456789abcdef', expected=404)
    api('/library/episodes/0123456789abcdef/stream', expected=404)

    # Progress: resume point, watched past 90 %, "continue watching" moves to the next episode.
    assert not api('/library/episodes/' + first['id'] + '/progress', 'POST', {'position': 600, 'duration': 1440})['watched']
    api('/library/episodes/' + first['id'] + '/progress', 'POST', {'position': -1, 'duration': 1440}, expected=400)
    api('/library/episodes/0123456789abcdef/progress', 'POST', {'position': 1, 'duration': 1440}, expected=404)
    resume = api('/library')['continueWatching']
    assert resume and resume[0]['episode']['id'] == first['id'] and resume[0]['episode']['position'] == 600, resume
    assert api('/library/' + work['id'])['resume']['id'] == first['id']
    assert api('/library/episodes/' + first['id'] + '/progress', 'POST', {'position': 1400, 'duration': 1440})['watched']
    overview = api('/library')
    assert overview['continueWatching'][0]['episode']['id'] == second['id'], overview['continueWatching']
    assert next(s for s in overview['series'] if s['id'] == work['id'])['watchedCount'] == 1
    marked = api('/library/' + work['id'] + '/watched', 'POST', {'watched': True})
    assert all(e['watched'] for e in marked['episodes']) and marked['resume'] is None, marked
    api('/library/episodes/' + second['id'] + '/watched', 'POST', {'watched': False})
    assert api('/library/' + work['id'])['resume']['id'] == second['id']
    api('/library/' + work['id'] + '/watched', 'POST', {'watched': False})

    # Signed links open without the login cookie, support Range and HEAD, and reject tampering.
    link = api('/library/episodes/' + first['id'] + '/link', 'POST')
    assert link['url'].startswith('/media/') and link['url'].endswith(parse.quote('[Fixture] 测试番剧 - 01 [1080p].mkv')) and link['expiresAt'], link
    with request.urlopen(request.Request(base + link['url'], headers={'Range': 'bytes=0-1'}), timeout=10) as anonymous:
        assert anonymous.status == 206 and anonymous.read() == b'vi' and anonymous.headers['Content-Type'] == 'video/x-matroska'
    with request.urlopen(request.Request(base + link['url'], method='HEAD'), timeout=10) as head:
        assert head.status == 200 and head.headers['Content-Length'] == '5'
    token = link['url'].split('/')[2]
    for bad in ('/media/' + token[:-4] + ('AAAA' if not token.endswith('AAAA') else 'BBBB') + '/x.mkv', '/media/not-a-token/x.mkv', '/api/library/episodes/' + first['id'] + '/stream', danmaku):
        try:
            request.urlopen(base + bad, timeout=10)
            raise AssertionError('unauthenticated media access: ' + bad)
        except error.HTTPError as ex:
            assert ex.code in (401, 404), (bad, ex.code)
    playlist = api('/library/' + work['id'] + '/links', 'POST')
    assert [e['episodeId'] for e in playlist['episodes']] == [e['id'] for e in detail['episodes']] and all(e['url'].startswith('/media/') for e in playlist['episodes']), playlist

    # Search for a manual match lists Bangumi candidates with artwork.
    found = api('/library/search?q=' + parse.quote('Search Show'))
    assert found[0]['id'] == 9002 and found[0]['image'].endswith('/bgm/poster.png') and found[0]['episodes'] == 12 and found[0]['url'] == 'https://bgm.tv/subject/9002', found
    api('/library/search?q=', expected=400)

    # A video without a number: AI recognition, kept across scans, manual correction, reset.
    touch('测试番剧/Season 1/测试番剧 最终回 [1080p].mkv')
    api('/library/scan', 'POST')
    detail = api('/library/' + work['id'])
    unnumbered = next(e for e in detail['episodes'] if e['number'] is None)
    assert detail['series']['unnumbered'] == 1 and not detail['aiAvailable'], detail['series']
    api('/library/' + work['id'] + '/recognize', 'POST', expected=400)  # no AI configured
    config = api('/state')['settings']
    api('/settings', 'PUT', {**config, 'aiProfiles': [{'id': 'library-ai', 'name': 'AI', 'protocol': 'OpenAIChatCompletions', 'baseUrl': fixture, 'modelName': 'test', 'apiKey': 'test'}], 'selectedAiId': 'library-ai'})
    recognized = api('/library/' + work['id'] + '/recognize', 'POST')
    assert recognized['recognized'] == 1 and recognized['total'] == 1 and recognized['detail']['aiAvailable'], recognized
    fixed = next(e for e in recognized['detail']['episodes'] if e['id'] == unnumbered['id'])
    assert fixed['number'] == 3 and fixed['numberSource'] == 'ai', fixed
    api('/library/' + work['id'] + '/recognize', 'POST', expected=400)  # nothing left to recognize
    api('/library/scan', 'POST')
    assert next(e for e in api('/library/' + work['id'])['episodes'] if e['id'] == unnumbered['id'])['number'] == 3
    manual = api('/library/episodes/' + unnumbered['id'] + '/number', 'POST', {'number': 13, 'kind': 'Special'})
    corrected = next(e for e in manual['episodes'] if e['id'] == unnumbered['id'])
    assert corrected['number'] == 13 and corrected['kind'] == 'Special' and corrected['numberSource'] == 'manual', corrected
    api('/library/episodes/' + unnumbered['id'] + '/number', 'POST', {'number': -2}, expected=400)
    api('/library/episodes/' + unnumbered['id'] + '/number', 'POST', {'number': 1, 'kind': 'Movie'}, expected=400)
    reset = api('/library/' + work['id'] + '/numbers', 'DELETE')
    assert next(e for e in reset['episodes'] if e['id'] == unnumbered['id'])['number'] is None
    api('/settings', 'PUT', {**api('/state')['settings'], 'aiProfiles': []})

    # The public address used in notifications.
    config = api('/state')['settings']
    for invalid in ('https://media.example/?x=1', 'ftp://media.example', 'https://media.example/#play'):
        api('/settings', 'PUT', {**config, 'publicUrl': invalid}, expected=400)
    api('/settings', 'PUT', {**config, 'publicUrl': ' https://media.example/aria2/ '})
    assert api('/state')['settings']['publicUrl'] == 'https://media.example/aria2'
    api('/settings', 'PUT', {**config, 'publicUrl': ''})
    print('PASS media playback: Range streaming, subtitles, progress, signed links, Bangumi search, AI and manual episode numbers')


def check_online_danmaku(api, fixture, first_id, second_id, unmatched_id):
    """An opted-in player can fetch only an unambiguous match, without sending its token to the browser."""
    settings = api('/state')['settings']
    library = settings['library']
    assert not library['autoDanmaku'], library
    first = '/library/episodes/' + first_id
    second = '/library/episodes/' + second_id
    online = '/danmaku/online'
    server = fixture + '/danmaku-pc/'
    settings_with_server = {**library, 'danmakuServer': server, 'danmakuToken': DANMAKU_PC_TOKEN}

    DANMAKU_PC_REQUESTS.clear()
    api('/settings', 'PUT', {**settings, 'library': settings_with_server})
    assert api(first)['onlineDanmaku'] is None
    api(first + online, expected=404)
    assert DANMAKU_PC_REQUESTS == []

    enabled = {**settings_with_server, 'autoDanmaku': True}
    api('/settings', 'PUT', {**settings, 'library': enabled})
    page = api(first)
    assert page['onlineDanmaku'] == '/api' + first + online and page['danmaku'], page
    assert DANMAKU_PC_TOKEN not in json.dumps(page) and DANMAKU_PC_REQUESTS == [], DANMAKU_PC_REQUESTS
    for _ in range(2):
        xml, headers = api(first + online, raw=True)
        assert xml.decode() == DANMAKU_PC_XML and headers['Content-Type'].startswith('text/plain'), dict(headers)
    api(second + online, expected=404)
    api('/library/episodes/' + unmatched_id + online, expected=404)
    bearer = f'Bearer {DANMAKU_PC_TOKEN}'
    assert DANMAKU_PC_REQUESTS == [
        ('/danmaku-pc/api/v1/library', bearer), ('/danmaku-pc/api/v1/comment/id/' + DANMAKU_PC_VIDEO, bearer)
    ], DANMAKU_PC_REQUESTS

    api('/settings', 'PUT', {**settings, 'library': {**enabled, 'danmakuToken': ''}})
    api(first + online, expected=502)
    assert DANMAKU_PC_REQUESTS[-1] == ('/danmaku-pc/api/v1/library', None), DANMAKU_PC_REQUESTS

    DANMAKU_PC_REQUESTS.clear()
    api('/settings', 'PUT', {**settings, 'library': {**enabled, 'danmakuServer': fixture + '/danmaku-pc-redirect/'}})
    api(first + online, expected=502)
    assert DANMAKU_PC_REQUESTS == [('/danmaku-pc-redirect/api/v1/library', bearer)], DANMAKU_PC_REQUESTS
    api('/settings', 'PUT', settings)
    print('PASS online danmaku: opt-in, exact match, ambiguous match, bearer auth, caching and rejected redirects')


def check_updates(api):
    status = api('/update')
    assert api('/state')['update']['instance'] == status['instance']
    assert status['mode'] == 'manual' and status['canInstall'] is False and status['installBlocker'], status
    assert status['current'] and status['instance'], status
    checked = api('/update/check', 'POST')
    assert checked['latest']['version'] == 'v1.0.0' and checked['latest']['notes'] == '- 修复若干问题', checked
    assert checked['releasesUrl'].endswith('/github/releases/tag/v1.0.0') and not checked['error'], checked
    # Only desktop builds download or install packages.
    api('/update/download', 'POST', expected=400)
    api('/update/install', 'POST', expected=400)


def check_env_password():
    _, _, api, cleanup, _ = start_app(False, password=PASSWORD)
    try:
        api('/auth/password', 'POST', {'currentPassword': PASSWORD, 'newPassword': PASSWORD + '-2'}, expected=400)
        api('/auth/password/clear', 'POST', {'currentPassword': PASSWORD}, expected=400)
        api('/auth/logout', 'POST')
        api('/state', expected=401)
    finally:
        cleanup()


def main():
    global FEED_VERSION
    parser = argparse.ArgumentParser()
    parser.add_argument('--serve', action='store_true')
    parser.add_argument('--real-aria', action='store_true')
    args = parser.parse_args()
    base, fixture, api, cleanup, data = start_app(args.real_aria)
    if args.serve:
        print(json.dumps({'base': base, 'fixture': fixture, 'password': '', 'data': data}), flush=True)
        try:
            sys.stdin.read()
        finally:
            cleanup()
        return
    try:
        # Exercise setting a password from the default passwordless state.
        api('/auth/password', 'POST', {'newPassword': 'too-short'}, expected=400)
        api('/auth/password', 'POST', {'newPassword': PASSWORD})
        assert api('/auth') == {'authenticated': False, 'passwordRequired': True}
        api('/state', expected=401)
        api('/auth/login', 'POST', {'password': PASSWORD}, expected=403, csrf=False)
        api('/auth/login', 'POST', {'password': 'incorrect'}, expected=401)
        api('/auth/login', 'POST', {'password': PASSWORD})
        assert api('/state')['auth'] == {'passwordRequired': True, 'managedByEnv': False}
        check_updates(api)

        node = 'local' if args.real_aria else 'fixture'
        version = api('/nodes/' + node + '/test', 'POST')
        assert version.get('version')
        result = api('/tasks', 'POST', {'urls': [fixture + '/file.bin'], 'nodeId': node, 'directory': None, 'options': {'pause': 'true'}})
        assert result[0]['error'] is None, result
        gid = result[0]['gid']
        api('/tasks/action', 'POST', {'action': 'resume', 'gids': [gid], 'nodeId': node})
        if args.real_aria:
            for _ in range(100):
                task = api('/tasks/' + gid + '?node=local')
                if task['status'] == 'complete':
                    break
                time.sleep(.2)
            assert task['status'] == 'complete', task
            downloaded = Path(task['files'][0]['path']).read_bytes()
            assert hashlib.sha256(downloaded).digest() == hashlib.sha256(PAYLOAD).digest()
            api('/local/restart', 'POST')
            api('/nodes/local/test', 'POST')
            check_play_link(api, fixture)
        else:
            api('/tasks/action', 'POST', {'action': 'pause', 'gids': [gid], 'nodeId': node})
            assert api('/tasks/' + gid + '?node=fixture')['status'] == 'paused'
        assert 'stats' in api('/tasks?node=' + node)
        directory = api('/nodes/' + node + '/directory')['directory']
        assert directory, directory
        if not args.real_aria:
            api('/nodes', 'POST', {'id': 'engine-default', 'name': 'Engine default', 'url': fixture + '/jsonrpc', 'downloadDirectory': ''})
            assert api('/nodes/engine-default/directory')['directory'] == '/engine-default'
        api('/options', 'POST', {'nodeId': node, 'options': {'on-download-complete': 'invalid'}}, expected=400)
        check_subscription_torrent(api, fixture, node, data)
        if args.real_aria:
            check_subscription_dedup_real(api, data)
        else:
            check_subscription_dedup(api, fixture, node)
        preview = api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'filter': '1080p', 'isFilterRegex': False})
        assert preview['items'][0]['matches']
        assert preview['suggestedName'] == preview['suggestedNamePath'] == '测试订阅' and preview['directory'] is None, preview
        before_preview = api('/subscriptions')
        path_preview = api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'nodeId': node, 'directory': 'D:\\Downloads\\', 'season': 2, 'autoDir': True})
        assert path_preview['directory'] == {'current': 'D:\\Downloads/{AI 识别的作品名}/Season 2', 'suggested': 'D:\\Downloads/测试订阅/{AI 识别的作品名}/Season 2'}, path_preview
        path_preview = api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'nodeId': node, 'namePath': '手填:作品', 'season': 1})
        assert path_preview['suggestedNamePath'] is None and path_preview['directory']['suggested'] is None, path_preview
        assert path_preview['directory']['current'] == directory.rstrip('/\\') + '/手填_作品/Season 1', path_preview
        path_preview = api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'nodeId': 'local'})
        assert path_preview['directory']['current'] == api('/state')['settings']['downloadDirectory'], path_preview
        if not args.real_aria:
            path_preview = api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'nodeId': 'engine-default'})
            assert path_preview['directory']['suggested'] == '/engine-default/测试订阅', path_preview
        api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'nodeId': node, 'namePath': '..'}, expected=400)
        api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'nodeId': node, 'season': -1}, expected=400)
        assert api('/subscriptions') == before_preview, 'Preview must not create or update subscriptions'
        excluded = api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'filter': '1080p', 'excludeFilter': '1080p', 'isFilterRegex': False})
        assert not excluded['items'][0]['matches']
        sub = api('/subscriptions', 'POST', {'name': '测试番剧', 'url': fixture + '/feed', 'nodeId': node, 'skipExisting': True, 'filter': '1080p'})
        api('/subscriptions/check', 'POST', {'id': sub['id']})
        items = api('/subscriptions')[0]
        assert len(items['history']) == 1 and items['history'][0]['skipped']
        FEED_VERSION = 2
        api('/subscriptions/check', 'POST', {'id': sub['id']})
        api('/subscriptions/check', 'POST', {'id': sub['id']})
        history = api('/subscriptions')[0]['history']
        assert len(history) == 2 and history[-1]['gid']
        replay = api('/subscriptions/' + sub['id'] + '/redownload', 'POST')
        assert replay == {'submitted': 2, 'skipped': 0, 'errors': []}, replay
        replayed = api('/subscriptions')[0]
        assert len(replayed['history']) == 4 and all(h['gid'] for h in replayed['history'][-2:])
        assert api('/subscriptions/check', 'POST', {'id': sub['id']})['submitted'] == 0
        api('/subscriptions', 'POST', {**replayed, 'enabled': False, 'excludeFilter': '- 02'})
        filtered = api('/subscriptions/' + sub['id'] + '/redownload', 'POST')
        assert filtered == {'submitted': 1, 'skipped': 0, 'errors': []}, filtered
        assert not api('/subscriptions')[0]['enabled']
        api('/subscriptions/missing/redownload', 'POST', expected=400)
        fresh = api('/subscriptions', 'POST', {'name': '默认补齐测试', 'url': fixture + '/feed?prefix=fresh', 'nodeId': node})
        assert fresh['skipExisting'] is False
        assert api('/subscriptions/check', 'POST', {'id': fresh['id']})['submitted'] == 2
        assert api('/subscriptions/check', 'POST', {'id': fresh['id']})['submitted'] == 0
        calendar = api('/anime?year=2026&season=' + parse.quote('秋'))
        assert [c['id'] for c in calendar] == ['123', '456', '789'], calendar
        assert [c['day'] for c in calendar] == ['星期一', '星期三', '星期日']
        assert [c['hasReleases'] for c in calendar] == [True, False, False]
        assert calendar[2]['name'] == '周日待发布 & 新番'
        assert api('/anime/123')['groups'][0]['name'] == 'Fixture Group'
        unpublished = api('/anime/456?generateAi=false')
        assert unpublished['name'] == '周三待发布' and unpublished['groups'] == [], unpublished
        assert unpublished['summary'] == '' and unpublished['originalSummary'] == '', unpublished
        unpublished_with_summary = api('/anime/789?generateAi=false')
        assert unpublished_with_summary['name'] == '周日待发布 & 新番', unpublished_with_summary
        assert unpublished_with_summary['summary'] == '尚未发布作品的真实简介。' and unpublished_with_summary['groups'] == [], unpublished_with_summary
        assert api('/anime/123/badges') == {'groupCount': 7, 'updatedGroups': 7, 'latestEpisode': 7, 'hot': 'purple'}
        subscription_snapshot = api('/subscriptions')
        # The model must be configured before attempting any RSS request.
        unavailable = api('/subscriptions/autofill', 'POST', {'url': fixture + '/not-a-feed'}, expected=400)
        assert 'AI' in unavailable['error'], unavailable
        for protocol in ['OpenAIChatCompletions', 'OpenAIResponses', 'Claude', 'Gemini']:
            config = api('/state')['settings']
            config['aiProfiles'] = [{'id': 'test-ai', 'name': protocol, 'protocol': protocol, 'baseUrl': fixture, 'modelName': 'test', 'apiKey': 'test'}]
            config['selectedAiId'] = 'test-ai'
            api('/settings', 'PUT', config)
            assert api('/ai/test', 'POST')['text'] == '连接成功'
            filled = api('/subscriptions/autofill', 'POST', {'url': fixture + '/feed?private=keep-local'})
            assert filled == {'namePath': '补全_作品_测试', 'season': 2, 'name': '补全作品 第二季 · Fixture'}, filled
            sent = SUBSCRIPTION_AUTOFILL_REQUESTS[-1]
            serialized = json.dumps(sent['body'])
            assert 'feedTitle' in serialized and 'releaseTitles' in serialized, sent
            assert 'keep-local' not in serialized and fixture not in serialized, sent
            assert api('/subscriptions') == subscription_snapshot, 'AI filling must not save or alter subscriptions'
            config['autoReview'] = True
            api('/settings', 'PUT', config)
            review = api('/anime/123/review?refresh=true', 'POST')
            assert review['version'] == 2 and review['originalWork'] == '原作资料尚未核实'
            assert review['score'] is None and review['warnings']
            task = next(t for t in api('/anime/review-tasks') if t['animeId'] == '123')
            assert task['status'] == 'completed' and '保存' in task['progress']
            notices = api('/state')['notices']
            assert any(n['level'] == 'success' and '调查与评析已完成' in n['message'] for n in notices)
            assert any('正在分析资料' in n['message'] for n in notices)

            assert api('/anime/123?generateAi=false')['review'] == review
            assert api('/anime/123/review', 'POST') == review
        # The app proxy is for subscriptions and downloads. With it down, RSS fails, while models, notifications,
        # update checks and Bangumi metadata still connect directly.
        api('/settings', 'PUT', {**config, 'proxyUrl': f'http://127.0.0.1:{free_port()}',
                                 'pushKey': 'deer-key', 'pushEndpoint': fixture + '/pushdeer', 'barkKey': 'bark-key', 'barkEndpoint': fixture + '/bark/',
                                 'library': {**config['library'], 'bangumiApiUrl': fixture + '/bgm'}})
        api('/subscriptions/preview', 'POST', {'url': fixture + '/feed', 'filter': '', 'isFilterRegex': False}, expected=502)
        assert api('/ai/test', 'POST')['text'] == '连接成功'
        assert api('/ai/test-profile', 'POST', config['aiProfiles'][0])['text'] == '连接成功'
        api('/push/test', 'POST')
        api('/bark/test', 'POST')
        checked = api('/update/check', 'POST')
        assert checked['latest']['version'] == 'v1.0.0' and not checked['error'], checked
        assert api('/library/search?q=' + parse.quote('Search Show'))[0]['id'] == 9002
        api('/settings', 'PUT', config)
        config['aiProfiles'] = []
        config['selectedAiId'] = 'removed-model'
        api('/settings', 'PUT', config)
        assert len(SUBSCRIPTION_AUTOFILL_REQUESTS) == 4
        config['aiProfiles'] = [{'id': 'invalid-ai-fill', 'name': 'Invalid output', 'protocol': 'OpenAIChatCompletions', 'baseUrl': fixture, 'modelName': 'autofill-incomplete', 'apiKey': 'test'}]
        config['selectedAiId'] = 'invalid-ai-fill'
        api('/settings', 'PUT', config)
        invalid_fill = api('/subscriptions/autofill', 'POST', {'url': fixture + '/feed'}, expected=502)
        assert '完整' in invalid_fill['error'], invalid_fill
        assert api('/subscriptions') == subscription_snapshot
        config['aiProfiles'] = []
        config['selectedAiId'] = 'removed-model'
        api('/settings', 'PUT', config)
        assert api('/anime/123/review', 'POST') == review
        api('/anime/123/review?refresh=true', 'POST', expected=400)
        assert api('/anime/123')['review'] == review

        if not args.real_aria:
            failed = {'gid':'failed-retry','status':'error','dir':'/downloads/retry','files':[{'index':'1','path':'/downloads/retry/original.bin','uris':[{'uri':fixture+'/file-retry.bin'}]}]}
            TASKS['failed-retry'] = failed
            result = api('/tasks/action','POST',{'action':'retry','gids':['failed-retry'],'nodeId':node})[0]
            assert not result['error'] and result['result'] in TASKS
            assert 'failed-retry' not in TASKS
            assert TASKS[result['result']]['dir'] == '/downloads/retry/'
            repeated = api('/tasks/action','POST',{'action':'retry','gids':['failed-retry'],'nodeId':node})[0]
            assert repeated['result'] == result['result']
            invalid = api('/tasks/action','POST',{'action':'retry','gids':[result['result']],'nodeId':node})[0]
            assert invalid['error']
            TASKS['no-source'] = {**failed,'gid':'no-source','files':[]}
            assert api('/tasks/action','POST',{'action':'retry','gids':['no-source'],'nodeId':node})[0]['error']
            assert 'no-source' in TASKS
        if not args.real_aria:
            for status in ['complete','error','removed','paused','waiting','active']:
                TASKS['status-'+status] = {'gid':'status-'+status,'status':status}
            api('/tasks/remove-by-status','POST',{'nodeId':node,'statuses':[]},expected=400)
            api('/tasks/remove-by-status','POST',{'nodeId':node,'statuses':['unknown']},expected=400)
            results = api('/tasks/remove-by-status','POST',{'nodeId':node,'statuses':['complete','error']})
            assert all(not r['error'] for r in results)
            assert 'status-complete' not in TASKS and 'status-error' not in TASKS
            assert all('status-'+s in TASKS for s in ['removed','paused','waiting','active'])
            results = api('/tasks/remove-by-status','POST',{'nodeId':node,'statuses':['paused']})
            assert any(r['gid']=='status-paused' and r['removed'] for r in results)
            assert 'status-paused' not in TASKS and 'status-active' in TASKS
        check_subscription_names(api, fixture, node)
        check_legacy_subscription_files(api, fixture, data)
        if args.real_aria:
            check_subscription_files(api, fixture, data)
            check_subscription_files_after_restart(api, fixture, data)
        if not args.real_aria:
            check_mikan_sites(api, fixture)
            check_anime_sources(api, fixture, node)
            check_library(api, fixture, data, base)
            check_categories(api, fixture, data)
            check_transcoding(api, data)
        backup = api('/backup')
        assert api('/backup/import', 'POST', backup)['imported'] == 0
        api('/not-a-route', expected=404)
        # Change password, verify session revocation, then clear password back to passwordless mode.
        next_password = PASSWORD + '-next'
        api('/auth/password', 'POST', {'currentPassword': 'wrong', 'newPassword': next_password}, expected=400)
        api('/auth/password', 'POST', {'currentPassword': PASSWORD, 'newPassword': next_password})
        api('/state', expected=401)
        api('/auth/login', 'POST', {'password': next_password})
        api('/auth/password/clear', 'POST', {'currentPassword': 'wrong'}, expected=400)
        api('/auth/password/clear', 'POST', {'currentPassword': next_password})
        assert api('/auth') == {'authenticated': True, 'passwordRequired': False}
        assert api('/state')['auth'] == {'passwordRequired': False, 'managedByEnv': False}
        if not args.real_aria:
            check_env_password()
        print('PASS integration: passwordless default, optional/env auth & CSRF, RPC, download, subscriptions/dedup, Mikan, four AI protocols, backup, logout' + ('; real bundled aria2 verified' if args.real_aria else '; RPC and external services use fixtures'))
    finally:
        cleanup()


if __name__ == '__main__':
    main()
