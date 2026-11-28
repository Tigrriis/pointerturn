'use strict';

// Reports conversions (sign-ups, free trials, sales) to Reddit Ads from the server: Reddit's
// Conversions API. The pixel in the page reports the same things from the visitor's browser;
// this also counts the ones a browser never reports, such as the first payment at the end
// of a free trial. Each event carries the same conversion ID from both sides, so Reddit
// counts it once.

const crypto = require('node:crypto');

const ENDPOINT = 'https://ads-api.reddit.com/api/v2.0/conversions/events/';
const ID = /^[\w.-]{1,200}$/;

const sha256 = (text) => crypto.createHash('sha256').update(text).digest('hex');

function cookies(req) {
  const found = {};
  for (const part of String(req.headers.cookie || '').split(';')) {
    const at = part.indexOf('=');
    if (at > 0) found[part.slice(0, at).trim()] = part.slice(at + 1).trim();
  }
  return found;
}

function createReddit({ config, log = console, fetch: send = fetch }) {
  const { pixelId, conversionsToken: token, testMode } = config.reddit;
  const enabled = Boolean(pixelId && token);
  const inFlight = new Set();

  // An ad click arrives as /?rdt_cid=...; remember it for the rest of the visit.
  function remember(req) {
    if (!enabled) return;
    const id = req.query.rdt_cid;
    if (typeof id === 'string' && ID.test(id)) req.session.rdtCid = id;
  }

  // What ties this visitor to Reddit: the ad click they arrived by, and the ID the pixel
  // gave their browser (both also kept by the pixel in cookies of this site).
  function idsFrom(req) {
    if (!enabled) return { clickId: null, uuid: null };
    const jar = cookies(req);
    const valid = (value) => (typeof value === 'string' && ID.test(value) ? value : null);
    return { clickId: valid(req.session.rdtCid) || valid(jar._rdt_cid), uuid: valid(jar._rdt_uuid) };
  }

  // type: 'SignUp', 'Lead' or 'Purchase'. Never throws: a conversion that can't be reported
  // is logged and dropped, so nothing a customer does depends on Reddit.
  function report({ type, conversionId, at = new Date(), value = null, currency = null, user = {} }) {
    if (!enabled) return Promise.resolve(false);
    const event = {
      event_at: at.toISOString(),
      event_type: { tracking_type: type },
      event_metadata: {
        conversion_id: conversionId,
        ...(type === 'Purchase' ? { item_count: 1 } : {}),
        ...(value !== null && currency ? { value_decimal: value, currency: currency.toUpperCase() } : {}),
      },
      user: {
        // Reddit matches on a hash of the address; the address itself is not sent.
        ...(user.email ? { email: sha256(user.email.trim().toLowerCase()) } : {}),
        ...(user.uuid ? { uuid: user.uuid } : {}),
        ...(user.ip ? { ip_address: user.ip } : {}),
        ...(user.userAgent ? { user_agent: user.userAgent } : {}),
      },
      ...(user.clickId ? { click_id: user.clickId } : {}),
    };
    const job = (async () => {
      try {
        const res = await send(ENDPOINT + encodeURIComponent(pixelId), {
          method: 'POST',
          headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json', 'user-agent': 'pointerpath-website/1.0' },
          body: JSON.stringify({ test_mode: testMode, events: [event] }),
          signal: AbortSignal.timeout(5000),
        });
        const text = (await res.text()).slice(0, 500);
        if (!res.ok) {
          log.error(`[reddit] ${type} ${conversionId} was refused: ${res.status} ${text}`);
          return false;
        }
        log.log(`[reddit] reported ${type} ${conversionId}${testMode ? ' (test mode)' : ''}: ${res.status} ${text}`);
        return true;
      } catch (err) {
        log.error(`[reddit] ${type} ${conversionId} could not be sent: ${err.message}`);
        return false;
      }
    })();
    inFlight.add(job);
    job.finally(() => inFlight.delete(job));
    return job;
  }

  return { enabled, remember, idsFrom, report, settled: () => Promise.all([...inFlight]) };
}

module.exports = { createReddit };
