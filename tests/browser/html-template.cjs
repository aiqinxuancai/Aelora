const assert = require('node:assert/strict');

// The html`` tag in the page's own core.js: values are escaped like esc(), raw() inserts markup as concatenation would.
module.exports = async page => {
  const results = await page.evaluate(async () => {
    const { html, raw, esc } = await import('/js/core.js');
    const name = '<img src=x onerror=alert(1)> & "quotes" \'single\'';
    return {
      escaped: html`<b title="${name}">${name}</b>`,
      sameAsEsc: html`${name}` === esc(name),
      nested: html`<ul>${raw(['a<', 'b'].map(x => html`<li>${x}</li>`).join(''))}</ul>`,
      empty: html`[${null}][${undefined}][${0}][${false}]`,
      rawValues: html`[${raw(null)}][${raw(undefined)}][${raw(1.5)}]`
    };
  });
  assert.equal(results.escaped, '<b title="&lt;img src=x onerror=alert(1)&gt; &amp; &quot;quotes&quot; &#39;single&#39;">&lt;img src=x onerror=alert(1)&gt; &amp; &quot;quotes&quot; &#39;single&#39;</b>');
  assert.equal(results.sameAsEsc, true);
  assert.equal(results.nested, '<ul><li>a&lt;</li><li>b</li></ul>');
  assert.equal(results.empty, '[][][0][false]');
  assert.equal(results.rawValues, '[null][undefined][1.5]');
};
