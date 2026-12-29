"""Local API/real-package smoke tests. No external credentials or networks needed."""
import argparse
import hashlib
import json
import sys
import time
from pathlib import Path
from urllib import request, error, parse

import integration_harness as harness
# NOTIFICATIONS, PUSH_CODES and PUSH_TITLE_REQUESTS are only re-exported: the other test scripts import them from here.
from integration_harness import (NOTIFICATIONS, PASSWORD, PAYLOAD, PUSH_CODES, PUSH_TITLE_REQUESTS,  # noqa: F401
                                 SUBSCRIPTION_AUTOFILL_REQUESTS, TASKS, free_port, start_app)
from integration_subscriptions import check_legacy_subscription_files, check_subscription_dedup, check_subscription_dedup_real, check_subscription_files, check_subscription_files_after_restart, check_subscription_names, check_subscription_torrent
from integration_anime import check_anime_sources, check_mikan_sites, check_updates
from integration_library import check_categories, check_library, check_play_link, check_transcoding


def check_env_password():
    before = len(harness.UPDATE_CHECKS)
    _, _, api, cleanup, _ = start_app(False, password=PASSWORD, auto_updates=False)
    try:
        status = api('/update')
        assert not status['checking'] and not status['checkedAt'] and len(harness.UPDATE_CHECKS) == before, status
        assert api('/update/check', 'POST')['latest']['version'] == 'v1.0.0'
        assert len(harness.UPDATE_CHECKS) == before + 1
        api('/auth/password', 'POST', {'currentPassword': PASSWORD, 'newPassword': PASSWORD + '-2'}, expected=400)
        api('/auth/password/clear', 'POST', {'currentPassword': PASSWORD}, expected=400)
        api('/auth/logout', 'POST')
        api('/state', expected=401)
    finally:
        cleanup()


def main():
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
        # Startup fetches once without a browser, and a simultaneous manual check reuses that response.
        for _ in range(50):
            initial = api('/update')
            if not initial['checking']:
                break
            time.sleep(.1)
        assert not initial['checking'] and initial['checkedAt'] and initial['latest']['version'] == 'v1.0.0', initial
        assert api('/update/check', 'POST')['checkedAt'] == initial['checkedAt']
        assert len(harness.UPDATE_CHECKS) == 1, harness.UPDATE_CHECKS
        print('PASS automatic startup update check and reuse of the recent result')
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
        harness.FEED_VERSION = 2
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
