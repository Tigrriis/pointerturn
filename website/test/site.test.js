'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const { start } = require('./helpers');

let t;
test.before(async () => {
  t = await start();
});
test.after(async () => {
  await t.stop();
});

const event = (type, object) => ({ id: `evt_${crypto.randomUUID()}`, object: 'event', type, data: { object } });
const licencesOf = async (userId) => (await t.db.query('SELECT * FROM licences WHERE user_id = $1 ORDER BY id', [userId])).rows;

function verifyLicenceToken(token, jwk) {
  const [header, payload, signature] = token.split('.');
  const key = crypto.createPublicKey({ key: jwk, format: 'jwk' });
  const ok = crypto.verify('sha256', Buffer.from(`${header}.${payload}`), { key, dsaEncoding: 'ieee-p1363' }, Buffer.from(signature, 'base64url'));
  return { ok, claims: JSON.parse(Buffer.from(payload, 'base64url')), header: JSON.parse(Buffer.from(header, 'base64url')) };
}

test('home page renders with the price from Stripe', async () => {
  const res = await t.browser().get('/');
  assert.equal(res.status, 200);
  assert.match(res.text, /swept paths/);
  assert.doesNotMatch(res.text, /Final release price/);
  assert.match(res.text, /\$495/);
  assert.match(res.text, /plus GST/);
  assert.match(res.text, /for two seats/);
});

test('sign up, confirm by email, and land signed in', async () => {
  const b = t.browser();
  const res = await b.post('/signup', { email: 'ada@example.com', password: 'correct horse battery' }, '/signup');
  assert.equal(res.status, 200);
  assert.match(res.text, /Check your email/);

  // Not signed in until the address is confirmed.
  assert.equal((await b.get('/account')).location, '/login');

  const link = t.emailLink('ada@example.com');
  assert.match(link.subject, /Confirm your email/);
  const verified = await b.get(link.path);
  assert.equal(verified.status, 302);
  const account = await b.get(verified.location);
  assert.match(account.text, /ada@example\.com/);
  assert.match(account.text, /no active licence/);

  // The link works once.
  assert.equal((await t.browser().get(link.path)).status, 400);
});

test('signing up twice says the same thing and emails the owner instead', async () => {
  await t.newAccount('twice@example.com');
  const res = await t.browser().post('/signup', { email: 'Twice@Example.com', password: 'another password 1' }, '/signup');
  assert.equal(res.status, 200);
  assert.match(res.text, /Check your email/);
  assert.match(t.emailLink('Twice@Example.com').subject, /already have/);
  assert.equal((await t.db.query("SELECT count(*)::int AS n FROM users WHERE lower(email) = 'twice@example.com'")).rows[0].n, 1);
});

test('sign-up rejects a weak password and a bad email', async () => {
  const b = t.browser();
  assert.equal((await b.post('/signup', { email: 'x@example.com', password: 'short' }, '/signup')).status, 400);
  assert.equal((await b.post('/signup', { email: 'not-an-email', password: 'long enough password' }, '/signup')).status, 400);
});

test('forms without the page token are refused', async () => {
  const b = t.browser();
  await b.get('/login');
  const res = await b.rawPost('/login', { email: 'ada@example.com', password: 'x', _csrf: 'wrong' });
  assert.equal(res.status, 403);
});

test('sign in, sign out, wrong password', async () => {
  const { email, password } = await t.newAccount('login@example.com');
  const b = t.browser();
  assert.equal((await b.post('/login', { email, password: 'wrong password!' })).status, 401);
  assert.equal((await b.post('/login', { email: 'nobody@example.com', password })).status, 401);
  const ok = await b.post('/login', { email: 'LOGIN@example.com', password });
  assert.equal(ok.location, '/account');
  assert.equal((await b.get('/account')).status, 200);
  await b.post('/logout', {}, '/account');
  assert.equal((await b.get('/account')).location, '/login');
});

test('password reset: one-time link, old password stops working, other sessions end', async () => {
  const { b: other, email, password } = await t.newAccount('reset@example.com');
  const b = t.browser();
  const sent = await b.post('/forgot', { email }, '/forgot');
  assert.match(sent.text, /Check your email/);
  // Asking for an unknown address looks identical.
  assert.match((await b.post('/forgot', { email: 'ghost@example.com' }, '/forgot')).text, /Check your email/);

  const link = t.emailLink(email);
  assert.match(link.subject, /Reset/);
  const form = await b.get(link.path);
  assert.equal(form.status, 200);
  const token = new URL('http://x' + link.path).searchParams.get('token');
  const done = await b.post('/reset', { token, password: 'a brand new password' }, link.path);
  assert.equal(done.location, '/account');

  assert.equal((await other.get('/account')).location, '/login');
  assert.equal((await t.browser().post('/login', { email, password })).status, 401);
  assert.equal((await t.browser().post('/login', { email, password: 'a brand new password' })).location, '/account');
  assert.equal((await t.browser().get(link.path)).status, 400);
});

test('download needs a sign-in, then goes to the installer', async () => {
  const anon = await t.browser().get('/download');
  assert.equal(anon.location, '/login');
  const { b } = await t.newAccount('dl@example.com');
  const res = await b.get('/download');
  assert.equal(res.status, 302);
  assert.equal(res.location, 'https://downloads.example.com/PointerPath-1.0.0-setup.exe');
});

test('an unconfirmed account cannot buy', async () => {
  const b = t.browser();
  await b.post('/signup', { email: 'unverified@example.com', password: 'correct horse battery' }, '/signup');
  await b.post('/login', { email: 'unverified@example.com', password: 'correct horse battery' });
  const before = t.stripe.state.created.length;
  const res = await b.post('/buy', {}, '/account');
  assert.equal(res.location, '/account');
  assert.equal(t.stripe.state.created.length, before);
  assert.match((await b.get('/account')).text, /Confirm your email address before buying/);
});

test('buying: checkout, webhook, licence, confirmation email', async () => {
  const { b, id, email } = await t.newAccount('buyer@example.com');
  const res = await b.post('/buy', {}, '/account');
  assert.equal(res.status, 303);
  assert.match(res.location, /^https:\/\/checkout\.stripe\.com\//);
  const { id: sessionId, params } = t.stripe.state.created.at(-1);
  assert.equal(params.mode, 'payment');
  assert.equal(params.client_reference_id, String(id));
  assert.equal(params.line_items[0].price, 'price_1');
  assert.match(params.success_url, /^http:\/\/site\.test\/checkout\/return/);

  const session = t.paidSession(sessionId, id);
  assert.equal(await t.webhook(event('checkout.session.completed', session), { secret: 'whsec_wrong' }), 400);
  assert.equal((await licencesOf(id)).length, 0);

  assert.equal(await t.webhook(event('checkout.session.completed', session)), 200);
  assert.equal(await t.webhook(event('checkout.session.completed', session)), 200); // Stripe redelivers
  const [licence, ...rest] = await licencesOf(id);
  assert.equal(rest.length, 0);
  assert.equal(licence.kind, 'perpetual');
  assert.equal(licence.status, 'active');
  assert.equal(licence.max_machines, 2);
  assert.match(t.emailLink(email).subject, /licence is active/);

  const back = await b.get(`/checkout/return?session_id=${sessionId}`);
  assert.equal(back.location, '/account?purchased=1');
  const account = await b.get(back.location);
  assert.match(account.text, /data-page-event="Purchase"/);
  // What the sale was worth, for the ad platform's conversion tracking.
  const sale = JSON.parse(account.text.match(/data-page-event-data="([^"]*)"/)[1].replaceAll('&#34;', '"'));
  assert.deepEqual(sale, { value: 495, currency: 'AUD', id: `licence-${licence.id}` });
  assert.match(account.text, /does not expire/);

  // A second purchase is refused while the first is active.
  assert.equal((await b.post('/buy', {}, '/account')).location, '/account');
});

test('returning from checkout creates the licence if the webhook has not arrived', async () => {
  const { b, id } = await t.newAccount('early@example.com');
  await b.post('/buy', {}, '/account');
  const sessionId = t.stripe.state.created.at(-1).id;
  t.paidSession(sessionId, id);
  assert.equal((await b.get(`/checkout/return?session_id=${sessionId}`)).location, '/account?purchased=1');
  assert.equal((await licencesOf(id)).length, 1);
});

test('unpaid, foreign and unrelated checkouts create nothing', async () => {
  const { b, id } = await t.newAccount('nolicence@example.com');
  const other = await t.newAccount('someoneelse@example.com');

  // Not paid yet.
  await t.webhook(event('checkout.session.completed', t.paidSession('cs_test_unpaid', id, { payment_status: 'unpaid' })));
  // Another sale on the same Stripe account, not started by this site.
  await t.webhook(event('checkout.session.completed', t.paidSession('cs_test_other', id, { metadata: { user_id: String(id) } })));
  assert.equal((await licencesOf(id)).length, 0);

  // Someone else's paid checkout, opened from this account's browser.
  t.paidSession('cs_test_theirs', other.id);
  assert.equal((await b.get('/checkout/return?session_id=cs_test_theirs')).location, '/account');
  assert.equal((await licencesOf(id)).length, 0);
  assert.equal((await licencesOf(other.id)).length, 0);
});

test('licence API: activate, verify the signature, machine limit, refresh, deactivate', async () => {
  const { b, id, email, password } = await t.newAccount('cad@example.com');
  const pc = (n) => ({ email, password, machine_id: `machine-${n}`, machine_name: `DESK-${n}` });

  assert.equal((await t.api('/activate', { email })).status, 400);
  assert.equal((await t.api('/activate', { ...pc(1), password: 'wrong password!' })).body.error, 'invalid_credentials');
  assert.equal((await t.api('/activate', { ...pc(1), email: 'nobody@example.com' })).status, 401);
  const none = await t.api('/activate', pc(1));
  assert.equal(none.status, 402);
  assert.equal(none.body.error, 'no_licence');

  await t.webhook(event('checkout.session.completed', t.paidSession('cs_test_cad', id)));

  const first = await t.api('/activate', pc(1));
  assert.equal(first.status, 200);
  assert.equal(first.body.latest_version, null); // no installer version is set in these tests
  const { body: key } = await t.api('/licence-key');
  const checked = verifyLicenceToken(first.body.licence_token, key.jwk);
  assert.equal(checked.ok, true);
  assert.equal(checked.header.alg, 'ES256');
  assert.equal(checked.header.kid, key.kid);
  assert.equal(checked.claims.mid, 'machine-1');
  assert.equal(checked.claims.email, email);
  assert.equal(checked.claims.kind, 'perpetual');
  const days = (checked.claims.exp - checked.claims.iat) / 86400;
  assert.equal(days, 14);
  // A tampered licence does not verify.
  const [h, , s] = first.body.licence_token.split('.');
  const forged = Buffer.from(JSON.stringify({ ...checked.claims, exp: checked.claims.exp + 1e6 })).toString('base64url');
  assert.equal(verifyLicenceToken(`${h}.${forged}.${s}`, key.jwk).ok, false);

  assert.equal((await t.api('/activate', pc(2))).status, 200);
  const third = await t.api('/activate', pc(3));
  assert.equal(third.status, 409);
  assert.equal(third.body.error, 'machine_limit');
  assert.deepEqual(third.body.machines.map((m) => m.name), ['DESK-1', 'DESK-2']);

  // The same computer signing in again keeps its place and gets a new token.
  const again = await t.api('/activate', pc(1));
  assert.equal(again.status, 200);
  assert.equal((await t.api('/refresh', { activation_token: first.body.activation_token })).body.error, 'invalid_activation');
  const refreshed = await t.api('/refresh', { activation_token: again.body.activation_token });
  assert.equal(refreshed.status, 200);
  assert.equal(verifyLicenceToken(refreshed.body.licence_token, key.jwk).ok, true);

  // Signing out from the add-in frees the place.
  assert.equal((await t.api('/deactivate', { activation_token: again.body.activation_token })).status, 200);
  assert.equal((await t.api('/refresh', { activation_token: again.body.activation_token })).status, 401);
  const fourth = await t.api('/activate', pc(3));
  assert.equal(fourth.status, 200);

  // And so does signing a computer out from the account page.
  const account = await b.get('/account');
  assert.match(account.text, /signed in on 2 of 2 computers/);
  const machineId = (await t.db.query("SELECT id FROM activations WHERE machine_id = 'machine-3' AND revoked_at IS NULL")).rows[0].id;
  await b.post(`/account/machines/${machineId}/deactivate`, {}, '/account');
  assert.equal((await t.api('/refresh', { activation_token: fourth.body.activation_token })).status, 401);
  assert.match((await b.get('/account')).text, /signed in on 1 of 2 computers/);

  // Another account cannot sign this one's computers out.
  const stranger = await t.newAccount('stranger@example.com');
  const remaining = (await t.db.query("SELECT id FROM activations WHERE machine_id = 'machine-2' AND revoked_at IS NULL")).rows[0].id;
  await stranger.b.post(`/account/machines/${remaining}/deactivate`, {}, '/account');
  assert.match((await b.get('/account')).text, /signed in on 1 of 2 computers/);
});

test('the add-in cannot activate an unconfirmed account', async () => {
  const b = t.browser();
  await b.post('/signup', { email: 'pending@example.com', password: 'correct horse battery' }, '/signup');
  const res = await t.api('/activate', { email: 'pending@example.com', password: 'correct horse battery', machine_id: 'm' });
  assert.equal(res.status, 403);
  assert.equal(res.body.error, 'email_not_verified');
});

test('a full refund ends a one-off licence', async () => {
  const { id, email, password } = await t.newAccount('refund@example.com');
  await t.webhook(event('checkout.session.completed', t.paidSession('cs_test_refund', id)));
  const active = await t.api('/activate', { email, password, machine_id: 'm1' });
  assert.equal(active.status, 200);

  await t.webhook(event('charge.refunded', { id: 'ch_1', refunded: false, payment_intent: 'pi_cs_test_refund' })); // partial
  assert.equal((await licencesOf(id))[0].status, 'active');
  await t.webhook(event('charge.refunded', { id: 'ch_1', refunded: true, payment_intent: 'pi_cs_test_refund' }));
  assert.equal((await licencesOf(id))[0].status, 'refunded');

  const refresh = await t.api('/refresh', { activation_token: active.body.activation_token });
  assert.equal(refresh.status, 402);
  assert.equal(refresh.body.error, 'licence_inactive');
});

test('a recurring price sells a subscription that follows Stripe', async () => {
  t.stripe.state.price = { id: 'price_1', type: 'recurring', currency: 'aud', unit_amount: 29900, tax_behavior: 'unspecified', recurring: { interval: 'year' } };
  try {
    const { b, id, email, password } = await t.newAccount('sub@example.com');
    const res = await b.post('/buy', {}, '/account');
    assert.equal(res.status, 303);
    const { id: sessionId, params } = t.stripe.state.created.at(-1);
    assert.equal(params.mode, 'subscription');

    const end = Math.floor(Date.now() / 1000) + 365 * 86400;
    // Newer Stripe API versions report the period end on the subscription's items.
    t.stripe.state.subscriptions.sub_1 = { id: 'sub_1', status: 'active', items: { data: [{ current_period_end: end }] } };
    await t.webhook(event('checkout.session.completed', t.paidSession(sessionId, id, { mode: 'subscription', subscription: 'sub_1', payment_intent: null })));
    const [licence] = await licencesOf(id);
    assert.equal(licence.kind, 'subscription');
    assert.equal(Math.floor(licence.current_period_end.getTime() / 1000), end);
    assert.match((await b.get('/account')).text, /Paid until/);

    const active = await t.api('/activate', { email, password, machine_id: 'm1' });
    assert.equal(active.status, 200);

    // A failed renewal keeps the program working while Stripe retries the card.
    await t.webhook(event('customer.subscription.updated', { id: 'sub_1', status: 'past_due', current_period_end: end }));
    assert.equal((await t.api('/refresh', { activation_token: active.body.activation_token })).status, 200);
    assert.match((await b.get('/account')).text, /Payment overdue/);

    await t.webhook(event('customer.subscription.deleted', { id: 'sub_1', status: 'canceled', current_period_end: end }));
    assert.equal((await licencesOf(id))[0].status, 'cancelled');
    assert.equal((await t.api('/refresh', { activation_token: active.body.activation_token })).status, 402);
    assert.match((await b.get('/account')).text, /no active licence/);

    // "Invoices and billing" hands over to Stripe's portal.
    assert.match((await b.post('/billing', {}, '/account')).location, /^https:\/\/billing\.stripe\.com\//);
  } finally {
    t.stripe.state.price = { id: 'price_1', type: 'one_time', currency: 'aud', unit_amount: 49500, tax_behavior: 'exclusive', recurring: null };
  }
});

test('pages send a content security policy and no inline styles or scripts', async () => {
  const res = await fetch(`http://127.0.0.1:${t.port}/`);
  assert.match(res.headers.get('content-security-policy'), /form-action 'self' https:\/\/checkout\.stripe\.com/);
  const html = await res.text();
  assert.doesNotMatch(html, /\sstyle="/);
  assert.doesNotMatch(html, /<script(?![^>]*\ssrc=)/);
});

test('the terms, privacy and refund pages are open to everyone and linked from every page', async () => {
  const b = t.browser();
  const home = await b.get('/');
  for (const [path, heading] of [['/terms', 'Terms of use'], ['/privacy', 'Privacy policy'], ['/refunds', 'Refund policy']]) {
    assert.ok(home.text.includes(`href="${path}"`), `${path} is linked from the footer`);
    const page = await b.get(path);
    assert.equal(page.status, 200);
    assert.ok(page.text.includes(`<h1>${heading}</h1>`));
    assert.match(page.text, /hello@pointerpath\.app/);
    assert.doesNotMatch(page.text, /ABN/); // no ABN is shown until LEGAL_ABN is set
    assert.doesNotMatch(page.text, /\sstyle="/);
  }
  const refunds = (await b.get('/refunds')).text;
  assert.match(refunds, /within 14 days of your first payment/);
  assert.doesNotMatch(refunds, /free trial/); // no trial is switched on here
  assert.match((await b.get('/terms')).text, /laws of Tasmania/);
  // The privacy page names only the trackers that are switched on.
  assert.doesNotMatch((await b.get('/privacy')).text, /Reddit|Plausible/);
  assert.match((await b.get('/signup')).text, /href="\/terms"/);
});

test('the home page shows the screenshots, each of which exists', async () => {
  const home = await t.browser().get('/');
  const files = [...home.text.matchAll(/src="(\/screenshots\/[a-z-]+\.png)/g)].map((m) => m[1]);
  assert.equal(files.length, 4);
  for (const file of files) {
    const res = await fetch(`http://127.0.0.1:${t.port}${file}`);
    assert.equal(res.status, 200, file);
    assert.equal(res.headers.get('content-type'), 'image/png');
  }
  assert.equal((home.text.match(/class="shots__dot"/g) || []).length, 4);
});

test('a free trial is offered once per account and is not counted as a sale', async () => {
  await t.stop();
  t = await start({ TRIAL_DAYS: '30' });
  const day = 86400;
  const now = Math.floor(Date.now() / 1000);

  // A one-off price can't have a trial, whatever the setting says.
  assert.doesNotMatch((await t.browser().get('/')).text, /free trial/i);
  await t.stop();

  t = await start({ TRIAL_DAYS: '30' });
  t.stripe.state.price = { id: 'price_1', type: 'recurring', currency: 'aud', unit_amount: 1900, tax_behavior: 'unspecified', recurring: { interval: 'month' } };
  const home = (await t.browser().get('/')).text;
  assert.match(home, /Free for 30 days, then/);
  assert.match(home, /Start free trial/);
  assert.match((await t.browser().get('/refunds')).text, /30-day free trial/);
  assert.match((await t.browser().get('/terms')).text, /30-day free trial/);

  const { b, id, email, password } = await t.newAccount('trial@example.com');
  assert.match((await b.get('/account')).text, /Start 30-day free trial/);
  await b.post('/buy', {}, '/account');
  let { id: sessionId, params } = t.stripe.state.created.at(-1);
  assert.equal(params.subscription_data.trial_period_days, 30);

  // Stripe: the checkout is complete with nothing to pay, and the subscription is trialing.
  const trialEnd = now + 30 * day;
  t.stripe.state.subscriptions.sub_t = { id: 'sub_t', status: 'trialing', trial_end: trialEnd, items: { data: [{ current_period_end: trialEnd }] } };
  await t.webhook(event('checkout.session.completed', t.paidSession(sessionId, id, { mode: 'subscription', subscription: 'sub_t', payment_intent: null, payment_status: 'no_payment_required' })));
  const [licence] = await licencesOf(id);
  assert.equal(licence.status, 'active');
  assert.equal(Math.floor(licence.trial_end.getTime() / 1000), trialEnd);
  assert.match(t.emailLink(email).subject, /free trial has started/);
  assert.equal((await t.api('/activate', { email, password, machine_id: 'm1' })).status, 200);

  const back = await b.get(`/checkout/return?session_id=${sessionId}`);
  let account = (await b.get(back.location)).text;
  assert.match(account, /data-page-event="Trial"/);
  assert.doesNotMatch(account, /data-page-event="Purchase"/);
  assert.match(account, /Free trial/);
  assert.match(account, /Your card is charged then/);

  // Cancelled in Stripe's portal during the trial: it runs to the end and nothing is charged.
  await t.webhook(event('customer.subscription.updated', { id: 'sub_t', status: 'trialing', trial_end: trialEnd, cancel_at_period_end: true, current_period_end: trialEnd }));
  account = (await b.get('/account')).text;
  assert.match(account, /your card is not charged/);
  assert.doesNotMatch(account, /Your card is charged then/);

  // The trial ends and the subscription with it. Buying again comes without a trial.
  await t.webhook(event('customer.subscription.deleted', { id: 'sub_t', status: 'canceled', trial_end: trialEnd, current_period_end: trialEnd }));
  account = (await b.get('/account')).text;
  assert.match(account, /no active licence/);
  assert.doesNotMatch(account, /free trial/i);
  assert.match(account, />Buy a licence<\/button>/);
  await b.post('/buy', {}, '/account');
  ({ id: sessionId, params } = t.stripe.state.created.at(-1));
  assert.equal(params.subscription_data.trial_period_days, undefined);

  // Paid straight away this time, so it is a sale.
  t.stripe.state.subscriptions.sub_p = { id: 'sub_p', status: 'active', trial_end: null, items: { data: [{ current_period_end: now + 30 * day }] } };
  await t.webhook(event('checkout.session.completed', t.paidSession(sessionId, id, { mode: 'subscription', subscription: 'sub_p', payment_intent: null })));
  account = (await b.get('/account?purchased=1')).text;
  assert.match(account, /data-page-event="Purchase"/);
  assert.match(account, /Paid until/);
  await t.stop();
  t = await start();
});

test('sign-ups, trials and first payments are reported to Reddit from the server, once each', async () => {
  // Without a token nothing is sent anywhere.
  await t.newAccount('quiet@example.com');
  assert.equal(t.reddit.sent.length, 0);
  await t.stop();

  t = await start({ TRIAL_DAYS: '30', REDDIT_PIXEL_ID: 'a2_abc123', REDDIT_CONVERSIONS_TOKEN: 'secret-token' });
  t.stripe.state.price = { id: 'price_1', type: 'recurring', currency: 'aud', unit_amount: 1900, tax_behavior: 'unspecified', recurring: { interval: 'month' } };
  const hash = (text) => crypto.createHash('sha256').update(text).digest('hex');

  // Arrive from a Reddit ad, with the pixel's cookie set, and sign up.
  const b = t.browser({ 'user-agent': 'TestBrowser/1.0' });
  await b.get('/?rdt_cid=click_123');
  const email = 'Ad.Visitor@example.com';
  const page = await b.post('/signup', { email, password: 'correct horse battery', in_region: 'yes' }, '/signup');
  assert.equal(t.reddit.sent.length, 1);
  const signup = t.reddit.sent[0];
  assert.equal(signup.url, 'https://ads-api.reddit.com/api/v2.0/conversions/events/a2_abc123');
  assert.equal(signup.headers.authorization, 'Bearer secret-token');
  assert.equal(signup.body.test_mode, false);
  const [signedUp] = signup.body.events;
  assert.equal(signedUp.event_type.tracking_type, 'SignUp');
  assert.equal(signedUp.click_id, 'click_123');
  assert.equal(signedUp.user.email, hash('ad.visitor@example.com')); // hashed, never the address itself
  assert.equal(signedUp.user.user_agent, 'TestBrowser/1.0');
  assert.doesNotMatch(JSON.stringify(signup.body), /Ad\.Visitor|example\.com/i);
  // The page carries the same ID for the pixel, so Reddit counts the sign-up once.
  assert.ok(page.text.includes(signedUp.event_metadata.conversion_id));

  await b.get(t.emailLink(email).path);

  // Signing up again with the same address makes no account and reports nothing.
  await t.browser().post('/signup', { email, password: 'correct horse battery', in_region: 'yes' }, '/signup');
  assert.equal(t.reddit.sent.length, 1);

  const id = (await t.db.query('SELECT id FROM users WHERE email = $1', [email])).rows[0].id;
  await b.post('/buy', {}, '/account');
  const { id: sessionId } = t.stripe.state.created.at(-1);

  // The trial starts: a Lead, not a Purchase.
  const day = 86400;
  const trialEnd = Math.floor(Date.now() / 1000) + 30 * day;
  t.stripe.state.subscriptions.sub_r = { id: 'sub_r', status: 'trialing', trial_end: trialEnd, items: { data: [{ current_period_end: trialEnd }] } };
  const session = t.paidSession(sessionId, id, { mode: 'subscription', subscription: 'sub_r', payment_intent: null, payment_status: 'no_payment_required', amount_total: 0, currency: 'aud' });
  await t.webhook(event('checkout.session.completed', session));
  await t.webhook(event('checkout.session.completed', session)); // Stripe redelivers
  await t.webhook(event('invoice.paid', { id: 'in_0', subscription: 'sub_r', amount_paid: 0, currency: 'aud' })); // the trial's $0 invoice
  const [licence] = await licencesOf(id);
  assert.deepEqual(t.reddit.sent.slice(1).map((s) => s.body.events[0].event_type.tracking_type), ['Lead']);
  const lead = t.reddit.sent[1].body.events[0];
  assert.equal(lead.event_metadata.conversion_id, `licence-${licence.id}`);
  assert.equal(lead.click_id, 'click_123');
  assert.equal(lead.user.email, hash('ad.visitor@example.com'));

  // A month later Stripe takes the first payment: the Purchase, reported once.
  const paid = event('invoice.paid', { id: 'in_1', parent: { subscription_details: { subscription: 'sub_r' } }, amount_paid: 1900, currency: 'aud' });
  await t.webhook(paid);
  await t.webhook(paid);
  await t.webhook(event('invoice.paid', { id: 'in_2', subscription: 'sub_r', amount_paid: 1900, currency: 'aud' })); // a renewal
  assert.equal(t.reddit.sent.length, 3);
  const purchase = t.reddit.sent[2].body.events[0];
  assert.equal(purchase.event_type.tracking_type, 'Purchase');
  assert.deepEqual(purchase.event_metadata, { conversion_id: `licence-${licence.id}`, item_count: 1, value_decimal: 19, currency: 'AUD' });
  assert.equal(purchase.click_id, 'click_123');

  // The privacy policy says so while this is on.
  assert.match((await b.get('/privacy')).text, /Reports to Reddit from our server/);

  // Reddit refusing a report doesn't break the webhook.
  t.reddit.status = 401;
  const other = await t.newAccount('second@example.com');
  await other.b.post('/buy', {}, '/account');
  const next = t.stripe.state.created.at(-1).id;
  t.stripe.state.subscriptions.sub_s = { id: 'sub_s', status: 'trialing', trial_end: trialEnd, items: { data: [{ current_period_end: trialEnd }] } };
  assert.equal(await t.webhook(event('checkout.session.completed', t.paidSession(next, other.id, { mode: 'subscription', subscription: 'sub_s', payment_intent: null, payment_status: 'no_payment_required' }))), 200);
  assert.equal((await licencesOf(other.id)).length, 1);
  await t.stop();
  t = await start();
});

test('Plausible is loaded only when configured, and allowed by the security policy', async () => {
  const none = await (await fetch(`http://127.0.0.1:${t.port}/`)).text();
  assert.doesNotMatch(none, /plausible/i);
  await t.stop();

  for (const [env, src] of [
    [{ PLAUSIBLE_DOMAIN: 'pointerpath.example' }, 'https://plausible.io/js/script.js'],
    [{ PLAUSIBLE_SCRIPT_URL: 'https://plausible.io/js/pa-abc123.js' }, 'https://plausible.io/js/pa-abc123.js'],
  ]) {
    t = await start(env);
    const res = await fetch(`http://127.0.0.1:${t.port}/`);
    assert.match(res.headers.get('content-security-policy'), /script-src 'self' https:\/\/plausible\.io/);
    assert.ok((await res.text()).includes(`src="${src}"`));
    await t.stop();
  }
  t = { stop: async () => {} };
});

test('the Reddit pixel is loaded only when configured, and allowed by the security policy', async () => {
  t = await start({ PLAUSIBLE_SCRIPT_URL: 'https://plausible.io/js/pa-abc123.js' });
  let res = await fetch(`http://127.0.0.1:${t.port}/`);
  assert.doesNotMatch(res.headers.get('content-security-policy'), /reddit/);
  assert.doesNotMatch(await res.text(), /reddit/i);
  await t.stop();

  // Something that is not a pixel ID is ignored rather than put in the page.
  t = await start({ REDDIT_PIXEL_ID: '"><script>' });
  res = await fetch(`http://127.0.0.1:${t.port}/`);
  assert.doesNotMatch(await res.text(), /reddit/i);
  await t.stop();

  t = await start({ REDDIT_PIXEL_ID: ' a2_abc123 ', PLAUSIBLE_SCRIPT_URL: 'https://plausible.io/js/pa-abc123.js' });
  res = await fetch(`http://127.0.0.1:${t.port}/`);
  const csp = res.headers.get('content-security-policy');
  assert.match(csp, /script-src 'self' https:\/\/plausible\.io https:\/\/www\.redditstatic\.com;/);
  assert.match(csp, /connect-src [^;]*https:\/\/alb\.reddit\.com/);
  assert.match(csp, /img-src 'self' data: https:\/\/alb\.reddit\.com/);
  const html = await res.text();
  assert.match(html, /<body[^>]* data-reddit-pixel="a2_abc123"/);
  const privacy = await (await fetch(`http://127.0.0.1:${t.port}/privacy`)).text();
  assert.match(privacy, /Reddit Pixel/);
  assert.match(privacy, /Plausible Analytics/);
  assert.doesNotMatch(html, /<script(?![^>]*\ssrc=)/); // the loader is in site.js, not inline
  await t.stop();
  t = { stop: async () => {} };
});
