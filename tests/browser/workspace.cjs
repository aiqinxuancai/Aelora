const assert = require('node:assert/strict');

// Run with a populated queue. Page width alone doesn't detect a vertical title or a checkbox drawn over its label.
module.exports = async function workspace(page) {
    const size = page.viewportSize();
    for (const width of [320, 390, 540, 760, 768, 930, 1024, 1100, 1440]) {
        await page.setViewportSize({ width, height: 844 });
        const layout = await page.evaluate(() => {
            const title = document.querySelector('.download-title h1');
            const range = document.createRange();
            range.selectNodeContents(title);
            const rows = [...document.querySelectorAll('#task-list tbody tr')];
            const list = document.querySelector('#task-list .table-scroll');
            const boxes = rows.map(row => {
                const button = row.querySelector('.task-name');
                const text = button.querySelector('span');
                const initial = text.textContent;
                text.textContent = '[字幕组] 测试长文件名 - 07 [1080p] ' + 'LongName'.repeat(12) + '.mkv';
                const name = button.getBoundingClientRect();
                const check = row.querySelector('.row-select').getBoundingClientRect();
                const badge = row.querySelector('.badge').getBoundingClientRect();
                const actions = row.querySelector('.row-actions').getBoundingClientRect();
                const lineHeight = parseFloat(getComputedStyle(button).lineHeight);
                text.textContent = initial;
                return (
                    name.left > check.right &&
                    name.right < badge.left &&
                    (!lineHeight || name.height <= 2 * lineHeight + 1) &&
                    actions.right <= list.getBoundingClientRect().right
                );
            });
            return {
                titleLines: range.getClientRects().length,
                overlap: !boxes.length || !boxes.every(Boolean),
                overflow:
                    document.documentElement.scrollWidth > document.body.clientWidth ||
                    list.scrollWidth > list.clientWidth
            };
        });
        assert.deepEqual(layout, { titleLines: 1, overlap: false, overflow: false }, 'Download layout at ' + width);
    }
    await page.setViewportSize({ width: 390, height: 844 });
    await page.locator('#task-list [data-select]').first().check();
    await page.locator('#bulk-actions').waitFor();
    await page.locator('#task-list [data-select]:checked').focus();
    await page.evaluate(async () => (await import('/js/downloads.js')).refreshTasks());
    assert.equal(await page.locator('#task-list [data-select]:checked:focus').count(), 1);
    await page.locator('#clear-selection').click();
    assert.equal(await page.locator('#task-list [data-select]:checked').count(), 0);

    await page.locator('.welcome a[href="#anime?day=today"]').click();
    await page.locator('#day-tabs [aria-current=date][aria-pressed=true]').waitFor();
    await page.locator('#global-search .search-trigger').click();
    const search = page.locator('#global-query');
    assert.equal(await search.isVisible(), true);
    await search.fill('测试作品');
    await search.press('Enter');
    await page.locator('#finder-q').waitFor();
    assert.equal(await page.locator('#finder-q').inputValue(), '测试作品');
    await page.setViewportSize(size);
    await page.locator('nav a[data-page=downloads]').click();
    await page.locator('.task-name').first().waitFor();
    await page.keyboard.press('/');
    assert.equal(await search.evaluate(x => x === document.activeElement), true);
    await search.press('Escape');
    await page.locator('#theme-toggle').click();
    assert.equal(await page.locator('html').getAttribute('data-theme'), 'dark');
    await page.locator('#theme-toggle').click();
};
