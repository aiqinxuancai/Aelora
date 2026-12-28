// Run after a Release build. Fetches real Mikan and Bangumi data over the network.
// Nothing is written to the user's library. Set SHOTS_OUT to preview the captures elsewhere.
const loadDemo = require('./readme-live.cjs');
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const readline = require('node:readline');
const { chromium, request } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const root = path.resolve(__dirname, '../..');
const out = process.env.SHOTS_OUT ? path.resolve(process.env.SHOTS_OUT) : path.join(root, 'docs/images');

async function open(browser, info, demo, options, scheme) {
    const context = await browser.newContext({ ...options, colorScheme: scheme });
    const page = await context.newPage();
    await demo.stage(page);
    await page.goto(info.base);
    if (info.password) {
        await page.locator('#login-form input').fill(info.password);
        await page.locator('#login-form button').click();
    }
    await page.locator('.task-name').first().waitFor();
    await page.addStyleTag({
        content: 'html{scrollbar-width:none}::-webkit-scrollbar{display:none}*{caret-color:transparent}'
    });
    return page;
}

async function go(page, hash, ready) {
    await page.evaluate(h => {
        location.hash = h;
    }, hash);
    await page.locator(ready).first().waitFor();
    await page.mouse.move(0, 0);
    await page.waitForTimeout(400);
}

async function ready(page) {
    // Don't commit screenshots with fallback covers, placeholders or broken network images.
    await page.waitForFunction(
        () => {
            const visible = el => {
                const r = el.getBoundingClientRect();
                return r.width > 0 && r.height > 0 && r.top < innerHeight && r.bottom > 0 && r.left < innerWidth;
            };
            const covers = document.querySelectorAll(
                '.calendar-poster, .sub-card, .library-card, .media-thumb, .library-hero .poster'
            );
            return [...covers].filter(visible).every(el => {
                const imgs = [...el.querySelectorAll('img')];
                return (
                    imgs.length > 0 &&
                    imgs.every(img => img.naturalWidth > 0) &&
                    !el.querySelector('[aria-busy="true"]')
                );
            });
        },
        null,
        { timeout: 60000 }
    );
    await page.evaluate(async () => {
        const art = new Image();
        art.src = document.documentElement.dataset.theme === 'dark' ? '/art/starlight.webp' : '/art/summer.webp';
        await Promise.all([document.fonts.ready, art.decode()]);
    });
    await page.waitForLoadState('networkidle', { timeout: 15000 }).catch(() => {});
    await page.mouse.move(0, 0);
}

async function openPlayer(page, demo) {
    // Keep the video at its pre-play poster. The still belongs to the actual episode in the list.
    await page.evaluate(still => {
        const observer = new MutationObserver(() => {
            const video = document.querySelector('#player');
            if (video?.getAttribute('src') !== '/preview/episode') return;
            observer.disconnect();
            video.preload = 'none';
            video.removeAttribute('src');
            video.poster = still;
            video.load();
        });
        observer.observe(document.querySelector('#content'), {
            childList: true,
            subtree: true,
            attributes: true,
            attributeFilter: ['src']
        });
    }, demo.still);
    await go(page, 'play/' + demo.episode, '#player[poster]');
    await page.locator('#player').evaluate(async video => {
        const poster = new Image();
        poster.src = video.poster;
        await poster.decode();
        if (video.error || document.querySelector('#player-notice .error')) throw Error('Player failed to load');
    });
}

async function phoneComposite(browser, shots, file) {
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const frames = shots
        .map(s => `<figure><img src="data:image/png;base64,${fs.readFileSync(s).toString('base64')}"></figure>`)
        .join('');
    await page.setContent(
        `<style>body{margin:0;width:1440px;height:900px;display:flex;align-items:center;justify-content:center;gap:56px;background:radial-gradient(circle at 20% 15%,#ff9e54 0,transparent 45%),radial-gradient(circle at 85% 90%,#ffb793 0,transparent 45%),#ffead4}figure{margin:0;width:340px;height:736px;border-radius:46px;padding:10px;background:#05090c;box-shadow:0 30px 60px #0008,inset 0 0 0 1.5px #2c3a40}img{display:block;width:100%;height:100%;object-fit:cover;object-position:top;border-radius:36px}</style>${frames}`
    );
    await page.evaluate(() => Promise.all([...document.images].map(i => i.decode())));
    await page.screenshot({ path: file });
    await page.close();
}

(async () => {
    fs.mkdirSync(out, { recursive: true });
    const tmp = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'aelora-shots-'));
    const server = spawn(process.env.PYTHON || 'python', ['tests/integration.py', '--serve'], {
        cwd: root,
        stdio: ['pipe', 'pipe', 'inherit']
    });
    let browser, client;
    try {
        const info = await new Promise((resolve, reject) => {
            readline.createInterface({ input: server.stdout }).on('line', text => {
                if (text.startsWith('{')) resolve(JSON.parse(text));
            });
            server.on('exit', code => reject(new Error('Fixture exited ' + code)));
        });
        browser = await chromium.launch({
            headless: true,
            ...(process.env.CHROMIUM_PATH ? { executablePath: process.env.CHROMIUM_PATH } : {})
        });
        const desktop = { viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 };
        const mobile = { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true };

        client = await request.newContext({
            userAgent: 'aiqinxuancai/Aelora (https://github.com/aiqinxuancai/Aelora)'
        });
        const demo = await loadDemo(client, info.base);
        const shot = async (page, name, folder = tmp) => {
            await ready(page);
            await page.screenshot({ path: path.join(folder, name + '.png') });
        };
        const light = await open(browser, info, demo, desktop, 'light');
        await shot(light, 'downloads');
        await go(light, 'anime', '.anime-card');
        const card = light.locator(`.anime-card[data-anime="${demo.featured}"]`);
        await card.waitFor();
        await shot(light, 'anime');
        await card.click();
        await light.locator('.anime-group-row').first().waitFor();
        await shot(light, 'anime-detail');
        await light.locator('#modal-close').click();
        await go(light, 'subscriptions', '.sub-card');
        await shot(light, 'subscriptions');
        await go(light, 'library/' + demo.work, '.library-hero');
        await shot(light, 'library-detail');

        const dark = await open(browser, info, demo, desktop, 'dark');
        await go(dark, 'library', '.library-card');
        await shot(dark, 'library');
        await openPlayer(dark, demo);
        await shot(dark, 'player');

        const phoneLight = await open(browser, info, demo, mobile, 'light');
        await shot(phoneLight, 'm1');
        await go(phoneLight, 'anime', '.anime-card');
        await phoneLight.evaluate(() => {
            document.querySelector('.anime-day').scrollIntoView();
            scrollBy(0, -82);
        });
        await shot(phoneLight, 'm3');
        const phoneDark = await open(browser, info, demo, mobile, 'dark');
        await go(phoneDark, 'library', '.media-tile');
        await phoneDark.evaluate(() => {
            document.querySelector('.shelf').scrollIntoView();
            scrollBy(0, -82);
        });
        await shot(phoneDark, 'm2');
        await openPlayer(phoneDark, demo);
        await phoneDark.setViewportSize({ width: 844, height: 390 });
        await phoneDark.locator('.player-fullscreen-fallback #player-picker').tap();
        await phoneDark.locator('#player-drawer .player-episodes a.active').waitFor();
        await shot(phoneDark, 'player-landscape');
        await phoneComposite(
            browser,
            ['m1', 'm2', 'm3'].map(n => path.join(tmp, n + '.png')),
            path.join(tmp, 'mobile.png')
        );
        for (const name of [
            'downloads',
            'anime',
            'anime-detail',
            'subscriptions',
            'library',
            'library-detail',
            'player',
            'player-landscape',
            'mobile'
        ]) {
            fs.copyFileSync(path.join(tmp, name + '.png'), path.join(out, name + '.png'));
        }
        console.log('Screenshots written to ' + path.relative(root, out));
    } finally {
        await client?.dispose();
        await browser?.close();
        fs.rmSync(tmp, { recursive: true, force: true });
        // Closing stdin lets the fixture stop the app it launched; kill only as a fallback.
        server.stdin.end();
        if (server.exitCode === null)
            await Promise.race([
                new Promise(resolve => server.once('exit', resolve)),
                new Promise(resolve => setTimeout(resolve, 15000))
            ]);
        if (server.exitCode === null) server.kill();
    }
})().then(
    () => process.exit(0),
    error => {
        console.error(error);
        process.exit(1);
    }
);
