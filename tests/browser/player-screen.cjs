const assert = require('node:assert/strict');

// Uses the two seekable recordings and sidecars from library-player in a separate touch context.
module.exports = async (browser, seriesUrl) => {
    const portrait = { width: 390, height: 844 };
    const page = await browser.newPage({ viewport: portrait, isMobile: true, hasTouch: true });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.setDefaultTimeout(10000);
    try {
        await page.goto(seriesUrl);
        const episodes = page.locator('.episode-main');
        const first = await episodes.first().getAttribute('href');
        const second = await episodes.nth(1).getAttribute('href');
        await episodes.first().tap();
        const frame = page.locator('.player-frame');
        const player = page.locator('#player');
        const full = page.locator('#player-fullscreen');
        const drawer = page.locator('#player-drawer');
        const tap = selector => page.locator(selector).tap();
        async function playing(hash) {
            await page.waitForFunction(
                hash => {
                    const video = document.querySelector('#player');
                    return (
                        location.hash === hash &&
                        video?.readyState >= 2 &&
                        !video.paused &&
                        document.querySelector('.player-episodes a.active')?.hash === hash
                    );
                },
                hash,
                { timeout: 15000 }
            );
        }
        const inline = async () => {
            await page.locator('.player-frame:not(.is-immersive)').waitFor();
            const bounds = await frame.boundingBox();
            assert(bounds.y >= 0 && bounds.y + bounds.height <= page.viewportSize().height + 1, JSON.stringify(bounds));
            assert(await player.evaluate(v => v.controls));
        };
        const rotated = async (width, height) => {
            await page.setViewportSize({ width, height });
            await page.locator('.player-fullscreen-fallback').waitFor();
            assert.deepEqual(await frame.boundingBox(), { x: 0, y: 0, width, height });
            assert.deepEqual(await player.boundingBox(), { x: 0, y: 0, width, height });
            assert(await player.evaluate(v => !v.controls && getComputedStyle(v).objectFit === 'contain'));
        };

        await playing(first);
        const original = await player.elementHandle();
        await player.evaluate(v => {
            v.playbackRate = 0.25;
            v.muted = true;
        });
        await inline();
        await rotated(844, 390);
        await page.waitForFunction(() => getComputedStyle(document.querySelector('.player-top')).opacity === '0');
        assert(await page.locator('.player-bottom').evaluate(el => getComputedStyle(el).pointerEvents === 'none'));
        await player.tap();
        await tap('#player-play');
        assert(await player.evaluate(v => v.paused));
        await tap('#player-seek');
        await page.waitForFunction(() => {
            const video = document.querySelector('#player');
            return !video.seeking && Math.abs(video.currentTime - video.duration / 2) < 0.2;
        });
        await tap('#player-settings');
        const picture = await player.boundingBox();
        const panel = await drawer.boundingBox();
        assert(picture.x + picture.width <= panel.x + 1, 'Settings must not cover the picture');
        await drawer.locator('#player-subtitle').selectOption('t1');
        assert.deepEqual(await player.evaluate(v => [...v.textTracks].map(t => t.mode)), ['disabled', 'showing']);
        await drawer.locator('#player-danmaku[aria-pressed=true]').tap();
        await drawer.locator('#player-danmaku-settings summary').tap();
        await drawer.locator('#player-danmaku-opacity').fill('40');
        assert.equal(await page.locator('#player-danmaku-layer').evaluate(el => el.style.opacity), '0.4');
        assert(await drawer.evaluate(el => el.scrollWidth <= el.clientWidth));
        await page.keyboard.press('Escape');
        await drawer.waitFor({ state: 'hidden' });
        assert(await frame.evaluate(f => f.classList.contains('is-immersive')));
        assert.deepEqual(await player.boundingBox(), await frame.boundingBox());
        await page.setViewportSize(portrait);
        await inline();
        assert.equal(await page.locator('.player-actions #player-subtitle').inputValue(), 't1');
        assert.equal(await page.locator('.player-actions #player-danmaku').getAttribute('aria-pressed'), 'false');
        assert.equal(await page.locator('.player-actions #player-danmaku-opacity').inputValue(), '40');

        // Respect an explicit exit in landscape, including a rejected fullscreen request.
        await rotated(844, 390);
        await full.tap();
        await inline();
        await frame.evaluate(f => {
            f.requestFullscreen = () => Promise.reject(new Error('Denied'));
        });
        await full.tap();
        await page.locator('.player-fullscreen-fallback').waitFor();
        await full.tap();
        await frame.evaluate(f => {
            delete f.requestFullscreen;
        });
        await page.setViewportSize({ width: 667, height: 375 });
        await inline();
        await page.setViewportSize(portrait);
        await page.waitForFunction(() => matchMedia('(orientation: portrait)').matches);
        await rotated(667, 375);

        // Check manual switching in viewport mode, then upgrade to actual element fullscreen.
        await tap('#player-picker');
        await drawer.locator('.player-episodes a').nth(1).tap();
        await playing(second);
        await drawer.waitFor({ state: 'hidden' });
        assert(
            await player.evaluate((v, original) => v === original && v.muted && v.textTracks.length === 0, original)
        );
        assert(await frame.evaluate(f => f.classList.contains('player-fullscreen-fallback')));
        await tap('#player-system');
        await page.waitForFunction(() => document.fullscreenElement?.classList.contains('player-frame'));
        await tap('#player-picker');
        await drawer.locator('.player-episodes a').first().tap();
        await playing(first);
        assert.equal(await player.evaluate(v => v.textTracks[1].mode), 'showing');
        assert(await frame.evaluate(f => document.fullscreenElement === f));
        await player.evaluate(v => {
            v.playbackRate = 1;
            v.currentTime = v.duration - 0.15;
        });
        await page.locator('#player-next:not([hidden])').waitFor();
        await playing(second); // Let the real eight-second countdown run.
        assert(await original.evaluate(v => v.isConnected && document.fullscreenElement === v.parentElement));
        await full.tap();
        await page.waitForFunction(() => !document.fullscreenElement);
        await inline();
        await tap('.back-link');
        await page.locator('.library-hero').waitFor();
        assert.equal(await page.locator('.player-frame,[inert]').count(), 0);
        // Open a new player while already in landscape, under video-only WebKit capabilities.
        // This verifies the opt-in handoff, not the native iPhone UI.
        await page.evaluate(() => {
            const frame = HTMLDivElement.prototype;
            Object.defineProperty(frame, 'requestFullscreen', { value: undefined });
            Object.defineProperty(frame, 'webkitRequestFullscreen', { value: undefined });
            Object.defineProperty(HTMLVideoElement.prototype, 'webkitSupportsFullscreen', { value: true });
            HTMLVideoElement.prototype.webkitEnterFullscreen = function () {
                this.dataset.systemPlayback = 'requested';
            };
        });
        await episodes.first().tap();
        await playing(first);
        await page.locator('.player-fullscreen-fallback').waitFor();
        assert.equal(await player.getAttribute('data-system-playback'), null);
        await tap('#player-system');
        assert.equal(await player.getAttribute('data-system-playback'), 'requested');
        assert(await player.evaluate(v => v.playsInline));
        await tap('#player-settings');
        await page.touchscreen.tap(60, 120);
        await drawer.waitFor({ state: 'hidden' });

        // A failed episode request must keep the frame, offer a retry and clean up on navigation.
        await page.route(
            '**/api/library/episodes/' + second.split('/').pop(),
            route =>
                route.fulfill({
                    status: 503,
                    json: { error: '暂时不可用' }
                }),
            { times: 1 }
        );
        await tap('#player-forward');
        await frame.locator('.callout.error', { hasText: '暂时不可用' }).waitFor();
        await tap('.player-message button');
        await playing(second);
        assert(await frame.evaluate(f => f.classList.contains('player-fullscreen-fallback')));
        await tap('#player-picker');
        await page.goto(seriesUrl);
        await page.locator('.library-hero').waitFor();
        assert.equal(await page.locator('.player-frame,[inert]').count(), 0);
        assert.deepEqual(errors, []);
    } finally {
        await page.close();
    }
};
