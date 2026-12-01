"""Optional live, read-only Mikan check; never submits a download or subscription."""
import json
import os
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import quote

from integration import start_app


def main():
    base, fixture, api, cleanup, data = start_app(False)
    source = os.environ.get('MIKAN_TEST_URL', 'https://mikanime.tv')
    report = {'checkedAt': datetime.now(timezone.utc).isoformat(), 'source': source,
              'scope': 'Live calendar, anime detail and RSS preview only; no downloads or subscriptions.'}
    try:
        settings = api('/state')['settings']
        settings['mikanSites'] = [source]
        api('/settings', 'PUT', settings)
        now = datetime.now()
        season = ['冬', '春', '夏', '秋'][(now.month - 1) // 3]
        cards = api('/anime?year=' + str(now.year) + '&season=' + quote(season))
        assert cards and all(card['id'] and card['name'] for card in cards), cards
        weekdays = ['星期一', '星期二', '星期三', '星期四', '星期五', '星期六', '星期日']
        day_order = [weekdays.index(c['day']) if c['day'] in weekdays else 7 for c in cards]
        assert day_order == sorted(day_order), 'Calendar is not ordered by weekday'
        assert all(isinstance(c['hasReleases'], bool) for c in cards)
        unpublished = next((c for c in cards if not c['hasReleases']), None)
        if unpublished:
            unreleased_detail = api('/anime/' + unpublished['id'] + '?generateAi=false')
            assert unreleased_detail['name'] == unpublished['name'], unreleased_detail
            assert unreleased_detail['groups'] == [], unreleased_detail
            report.update(unpublishedId=unpublished['id'], unpublishedName=unreleased_detail['name'],
                          unpublishedSummaryAvailable=bool(unreleased_detail['summary']))
        published = next(c for c in cards if c['hasReleases'])
        detail = api('/anime/' + published['id'])
        assert detail['name'] and detail['groups'], detail
        badges = api('/anime/' + published['id'] + '/badges')
        assert badges['groupCount'] == len(detail['groups']), badges
        assert badges['latestEpisode'] >= 0 and badges['updatedGroups'] <= badges['groupCount']
        feed = api('/subscriptions/preview', 'POST', {'url': detail['groups'][0]['url'], 'filter': '', 'isFilterRegex': False})
        assert 'items' in feed, feed
        # Resource search: the calendar title is among the bangumi matches, and Mikan resources carry a publish time.
        found = api('/anime/mikan/search?q=' + quote(detail['name']))
        assert any(c['id'] == published['id'] and c['image'] for c in found), found
        search = api('/anime/search?source=mikan&q=' + quote(detail['name']))[0]
        assert not search['error'] and all(item['published'] for item in search['items']), search
        report.update(searchBangumiCount=len(found), searchItemCount=len(search['items']))
        # The site is checked through the proxy; posters and Mikan links saved under another address go through it.
        sites = api('/mikan/sites')
        assert sites['active'] == source and sites['sites'][0]['available'], sites
        image, headers = api(published['image'][len('/api'):], raw=True)
        assert headers['Content-Type'].startswith('image/') and len(image) > 1000, headers
        poster, headers = api('/anime/' + published['id'] + '/poster', raw=True)
        assert headers['Content-Type'].startswith('image/') and len(poster) > 1000, headers
        other = 'https://mikanani.me' if 'mikanime' in source else 'https://mikanime.tv'
        moved = api('/subscriptions/preview', 'POST', {'url': detail['groups'][0]['url'].replace(source, other), 'filter': '', 'isFilterRegex': False})
        assert len(moved['items']) == len(feed['items']), (moved['title'], len(moved['items']), len(feed['items']))
        report.update(siteCheckMs=sites['sites'][0]['elapsedMs'], posterBytes=len(poster))
        report.update(passed=True, calendarCount=len(cards), animeId=published['id'],
                      unpublishedCount=sum(not c['hasReleases'] for c in cards),
                      weekdays=list(dict.fromkeys(c['day'] for c in cards)),
                      animeName=detail['name'], groupCount=len(detail['groups']), feedItemCount=len(feed['items']), badges=badges)
    except Exception as error:
        report.update(passed=False, error=str(error))
        raise
    finally:
        output = Path(__file__).resolve().parents[1] / 'artifacts/live-mikan-results.json'
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
        print(json.dumps(report, ensure_ascii=False, indent=2), flush=True)
        cleanup()


if __name__ == '__main__':
    main()
