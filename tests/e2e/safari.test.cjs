const { test } = require('node:test');
const { Builder, By, until } = require('selenium-webdriver');
const { startServer } = require('./server.cjs');

test('Safari: participant retracts a vote and host completes a round', {
    skip: process.platform !== 'darwin' && 'Safari requires macOS'
}, async t => {
    const url = await startServer(t);
    const driver = await new Builder().forBrowser('safari').build();
    t.after(() => driver.quit());

    const element = selector => driver.findElement(By.css(selector));
    async function expectText(selector, text) {
        await driver.wait(until.elementTextIs(await element(selector), text), 15000, selector);
    }

    await driver.get(url);
    await expectText('#online', '1');
    await element('[data-score="7"]').click();
    await element('#confirm').click();
    await expectText('#voted', '1');
    await element('#retract').click();
    await expectText('#voted', '0');

    await driver.get(url + '/admin');
    await expectText('#online', '1');
    await element('#admin-vote').sendKeys('9');
    await expectText('#admin-vote-status', 'Оценка сохранена');
    await expectText('#voted', '1');
    await element('#reveal').click();
    await expectText('#average', '~ 9.00');
    await expectText('[data-count="9"]', '1');
    await element('#restart').click();
    await expectText('#voted', '0');
    await driver.wait(until.elementIsNotVisible(await element('#average')), 15000);
});
