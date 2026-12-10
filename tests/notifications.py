"""Push provider API, switches, completion delivery and retry regression using local fixtures."""
import json
import time
from pathlib import Path
from integration import start_app, TASKS, NOTIFICATIONS, PUSH_CODES, PUSH_TITLE_REQUESTS


def wait_for(predicate):
    deadline = time.monotonic() + 22
    while time.monotonic() < deadline:
        try:
            if predicate():
                return
        except PermissionError:
            # Windows may briefly deny reads while StateStore replaces its snapshot.
            pass
        time.sleep(.1)
    raise AssertionError('Notification condition timed out')


base, fixture, api, cleanup, data = start_app(False)
try:
    settings = api('/state')['settings']
    assert not settings['pushEnabled'] and not settings['barkEnabled']
    api('/push/test', 'POST', expected=400)
    api('/bark/test', 'POST', expected=400)
    settings.update(pushEndpoint=fixture + '/pushdeer', pushKey='deer-key',
                    barkEndpoint=fixture + '/bark/', barkKey='bark-key')
    api('/settings', 'PUT', settings)
    api('/push/test', 'POST')
    api('/bark/test', 'POST')
    assert NOTIFICATIONS == [
        ('pushdeer', {'pushkey': ['deer-key'], 'text': ['示例视频.mkv · 下载完成（测试）'],
                      'desp': ['256 MB'], 'type': ['text']}),
        ('bark', {'device_key': 'bark-key', 'title': '示例视频.mkv',
                  'body': '下载完成 · 256 MB\n这是一条测试通知', 'group': 'Aelora'})]
    for address in [fixture + '/bark', fixture + '/bark/push', fixture + '/bark/push/']:
        api('/settings', 'PUT', {**settings, 'barkEndpoint': address})
        api('/bark/test', 'POST')
        assert NOTIFICATIONS[-1][0] == 'bark'
    api('/settings', 'PUT', settings)
    for provider, endpoint in [('pushdeer', '/push/test'), ('bark', '/bark/test')]:
        PUSH_CODES[provider] = 400
        api(endpoint, 'POST', expected=502)
        PUSH_CODES[provider] = 0 if provider == 'pushdeer' else 200
    api('/settings', 'PUT', {**settings, 'barkEndpoint': 'file:///invalid'}, expected=400)

    def record(gid):
        state = json.loads((Path(data) / 'state.json').read_text(encoding='utf-8'))
        return next(d for d in state['downloads'] if d['gid'] == gid)

    def complete(url='/通知测试.bin', **fields):
        result = api('/tasks', 'POST', {'urls': [fixture + url], 'nodeId': 'fixture'})
        assert result[0]['error'] is None, result
        gid = result[0]['gid']
        TASKS[gid].update(status='complete', **fields)
        return gid

    for deer, bark in [(False, False), (True, False), (False, True), (True, True)]:
        settings.update(pushEnabled=deer, barkEnabled=bark)
        api('/settings', 'PUT', settings)
        saved = api('/state')['settings']
        assert saved['pushEnabled'] == deer and saved['barkEnabled'] == bark
        NOTIFICATIONS.clear()
        gid = complete(files=[{'path': r'W:\远程下载\通知测试.bin', 'length': '94208'}])
        expected = []
        if deer:
            expected.append(('pushdeer', {'pushkey': ['deer-key'], 'text': ['通知测试.bin · 下载完成'],
                                         'desp': ['92 KB'], 'type': ['text']}))
        if bark:
            expected.append(('bark', {'device_key': 'bark-key', 'title': '通知测试.bin',
                                      'body': '下载完成 · 92 KB', 'group': 'Aelora'}))
        if deer and bark:
            batch = complete('/batch.bin', bittorrent={'info': {'name': '剧集合集'}}, totalLength=str(11 * 1024 ** 2), files=[
                {'path': '/downloads/E01.mkv', 'selected': 'true', 'length': str(1024 ** 2)},
                {'path': '/downloads/E02.mkv', 'selected': 'true', 'length': str(2 * 1024 ** 2)},
                {'path': '/downloads/extra.mkv', 'selected': 'false', 'length': str(8 * 1024 ** 2)},
            ])
            fallback = complete('/%E5%A4%87%E7%94%A8.zip?apikey=private-value', files=[], totalLength='0')
            expected.extend([
                ('pushdeer', {'pushkey': ['deer-key'], 'text': ['剧集合集 · 下载完成'], 'desp': ['2 个文件 · 3 MB'], 'type': ['text']}),
                ('bark', {'device_key': 'bark-key', 'title': '剧集合集', 'body': '下载完成 · 2 个文件 · 3 MB', 'group': 'Aelora'}),
                ('pushdeer', {'pushkey': ['deer-key'], 'text': ['备用.zip · 下载完成'], 'type': ['text']}),
                ('bark', {'device_key': 'bark-key', 'title': '备用.zip', 'body': '下载完成', 'group': 'Aelora'}),
            ])
            wait_for(lambda: record(batch)['notified'] and record(fallback)['notified'])
        wait_for(lambda: record(gid)['notified'])
        assert NOTIFICATIONS == expected, NOTIFICATIONS

    # A failing channel must neither block nor repeatedly send the successful channel.
    for failing in ['pushdeer', 'bark']:
        NOTIFICATIONS.clear()
        PUSH_CODES[failing] = 400
        gid = complete()
        successful_flag = 'barkNotified' if failing == 'pushdeer' else 'pushDeerNotified'
        wait_for(lambda: record(gid)[successful_flag])
        assert not record(gid)['notified']
        wait_for(lambda: sum(p == failing for p, _ in NOTIFICATIONS) >= 2)
        assert sum(p != failing for p, _ in NOTIFICATIONS) == 1
        PUSH_CODES[failing] = 0 if failing == 'pushdeer' else 200
        wait_for(lambda: record(gid)['notified'])
        assert sum(p != failing for p, _ in NOTIFICATIONS) == 1
    print('PASS notification titles, file details, independent switches, dual delivery and isolated retries')

    # AI titles: off by default; when on, the selected AI names the work and episode, and retries reuse the title.
    assert PUSH_TITLE_REQUESTS == []
    api('/ai/profiles', 'POST', {'id': 'title-ai', 'name': '推送标题', 'baseUrl': fixture, 'modelName': 'push-title-model',
                                 'apiKey': 'test-key', 'protocol': 'OpenAIChatCompletions'})
    settings = {**api('/state')['settings'], 'pushEnabled': True, 'barkEnabled': True, 'aiPushTitle': True}
    api('/settings', 'PUT', settings)
    assert api('/state')['settings']['aiPushTitle'] is True
    NOTIFICATIONS.clear()
    for endpoint in ['/push/test', '/bark/test']:
        result = api(endpoint, 'POST')
        assert result == {'aiTitle': '通知作品 第2季 第05集', 'aiError': None}, result
    assert 'Sousou no Frieren' in PUSH_TITLE_REQUESTS[-1]['name'], PUSH_TITLE_REQUESTS
    assert NOTIFICATIONS[0][1]['text'] == ['通知作品 第2季 第05集 · 下载完成（测试）'] and NOTIFICATIONS[1][1]['title'] == '通知作品 第2季 第05集', NOTIFICATIONS

    NOTIFICATIONS.clear()
    PUSH_TITLE_REQUESTS.clear()
    PUSH_CODES['bark'] = 400
    long_name = '[字幕组] 通知作品 第二季 Notify Work S2 - 05 [WebRip 1080p HEVC-10bit AAC][简繁内封字幕].mkv'
    # Only the last three directory levels go to the AI: a subscription's folder usually holds the Chinese name.
    gid = complete(files=[{'path': '/downloads/' + long_name, 'length': '94208'}], dir='D:\\下载\\蜜柑计划RSS订阅\\通知作品\\Season 2\\')
    wait_for(lambda: record(gid)['pushDeerNotified'])
    wait_for(lambda: sum(p == 'bark' for p, _ in NOTIFICATIONS) >= 2)
    PUSH_CODES['bark'] = 200
    wait_for(lambda: record(gid)['notified'])
    assert PUSH_TITLE_REQUESTS == [{'name': long_name, 'folder': '蜜柑计划RSS订阅/通知作品/Season 2', 'files': []}], PUSH_TITLE_REQUESTS
    assert NOTIFICATIONS[0] == ('pushdeer', {'pushkey': ['deer-key'], 'text': ['通知作品 第2季 第05集 · 下载完成'], 'desp': ['92 KB'], 'type': ['text']}), NOTIFICATIONS
    assert all(body['title'] == '通知作品 第2季 第05集' for p, body in NOTIFICATIONS if p == 'bark'), NOTIFICATIONS

    # A failing AI: the test buttons report it, and completions still go out under the original name.
    api('/ai/profiles', 'POST', {'id': 'broken-ai', 'name': '失效接口', 'baseUrl': fixture + '/invalid', 'modelName': 'm',
                                 'apiKey': 'test-key', 'protocol': 'OpenAIChatCompletions'})
    api('/ai/profiles/broken-ai/select', 'POST')
    NOTIFICATIONS.clear()
    result = api('/push/test', 'POST')
    assert result['aiTitle'] is None and '401' in result['aiError'], result
    assert NOTIFICATIONS[-1][1]['text'][0].startswith('[ANi] 葬送的芙莉莲'), NOTIFICATIONS
    NOTIFICATIONS.clear()
    gid = complete(files=[{'path': '/downloads/' + long_name, 'length': '94208'}])
    wait_for(lambda: record(gid)['notified'])
    assert [body.get('title', body.get('text', [''])[0]) for _, body in NOTIFICATIONS] == [long_name + ' · 下载完成', long_name], NOTIFICATIONS
    assert any(n['level'] == 'warning' and 'AI 精简推送标题失败' in n['message'] for n in api('/state')['notices'])
    print('PASS AI notification titles, reused across retries, falling back to the original name')
finally:
    cleanup()
