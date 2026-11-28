'use strict';

// Everything that talks to Stripe: showing the price, starting a checkout, the customer
// portal, and turning Stripe's events into licences.

const PRICE_CACHE_MS = 10 * 60 * 1000;
// Marks the checkouts this site started, so other sales on the same Stripe account are ignored.
const PRODUCT = 'pointerpath-licence';

function licenceStatusFor(subscriptionStatus) {
  if (subscriptionStatus === 'active' || subscriptionStatus === 'trialing') return 'active';
  if (subscriptionStatus === 'past_due') return 'past_due';
  return 'cancelled';
}

// Stripe moved the period end from the subscription onto its items in 2025 API versions.
function periodEnd(subscription) {
  const seconds = subscription.current_period_end ?? subscription.items?.data?.[0]?.current_period_end;
  return seconds ? new Date(seconds * 1000) : null;
}

const dateOf = (seconds) => (seconds ? new Date(seconds * 1000) : null);
// Cancelled, but left to run to the end of the trial or the period already paid for.
const endsAtPeriodEnd = (subscription) => Boolean(subscription.cancel_at_period_end || subscription.cancel_at);

const idOf = (value) => (value && typeof value === 'object' ? value.id : value) || null;

function createBilling({ stripe, db, config, mailer, conversions, log = console }) {
  const enabled = Boolean(stripe && config.stripe.priceId);
  let cached = null;

  // STRIPE_PRICE_ID is meant to hold a price's ID (price_...). Stripe's dashboard shows the
  // product's ID (prod_...) more prominently, so that is accepted too: the product's default
  // price is used, or its only active price.
  let resolvedPriceId = null;
  async function priceId() {
    if (resolvedPriceId) return resolvedPriceId;
    const id = config.stripe.priceId;
    if (!id.startsWith('prod_')) return (resolvedPriceId = id);
    const product = await stripe.products.retrieve(id);
    let found = idOf(product.default_price);
    if (!found) {
      const { data } = await stripe.prices.list({ product: id, active: true, limit: 2 });
      if (data.length !== 1) {
        throw new Error(
          `STRIPE_PRICE_ID is the product ${id}, which has ${data.length === 0 ? 'no active price' : 'more than one active price and no default'}. Set it to the ID of the price to sell (price_...).`
        );
      }
      found = data[0].id;
    }
    return (resolvedPriceId = found);
  }

  // The price as set in Stripe, so the site never shows a different figure from the checkout.
  async function getPrice() {
    if (!enabled) return null;
    if (cached && Date.now() - cached.at < PRICE_CACHE_MS) return cached.price;
    try {
      const p = await stripe.prices.retrieve(await priceId());
      const money = (cents) =>
        new Intl.NumberFormat('en-AU', {
          style: 'currency',
          currency: p.currency.toUpperCase(),
          minimumFractionDigits: cents % 100 === 0 ? 0 : 2,
        }).format(cents / 100);
      const fullCents = Math.round(config.stripe.priceFull * 100);
      const price = {
        amount: money(p.unit_amount),
        // The same as a plain number of dollars, for reporting a sale to the ad platform.
        value: p.unit_amount / 100,
        // The price after the beta, shown beside the one charged, and only while it is more.
        full: fullCents > p.unit_amount ? money(fullCents) : null,
        currency: p.currency.toUpperCase(),
        recurring: p.type === 'recurring',
        interval: p.recurring ? p.recurring.interval : null,
        // The free trial a new customer gets. Only a subscription can start with one.
        trialDays: p.type === 'recurring' ? config.stripe.trialDays : 0,
        tax: p.tax_behavior === 'exclusive' ? 'plus GST' : p.tax_behavior === 'inclusive' ? 'including GST' : '',
      };
      cached = { at: Date.now(), price };
      return price;
    } catch (err) {
      log.error('[billing] could not read the price from Stripe:', err.message);
      // With nothing remembered, don't ask Stripe again on every page for the next minute.
      if (!cached) cached = { at: Date.now() - PRICE_CACHE_MS + 60 * 1000, price: null };
      return cached.price;
    }
  }

  async function customerFor(user) {
    if (user.stripe_customer_id) return user.stripe_customer_id;
    const customer = await stripe.customers.create({ email: user.email, metadata: { user_id: String(user.id) } });
    await db.query('UPDATE users SET stripe_customer_id = $1 WHERE id = $2', [customer.id, user.id]);
    return customer.id;
  }

  // The free trial this visitor would get, in days: none for someone who has had a licence
  // before, so the trial can be taken once per account.
  async function trialDaysFor(user) {
    const price = await getPrice();
    if (!price || !price.trialDays) return 0;
    if (user && (await db.query('SELECT 1 FROM licences WHERE user_id = $1 LIMIT 1', [user.id])).rows.length) return 0;
    return price.trialDays;
  }

  // `country` is where the buyer's connection is, when PointerPath is restricted to some countries.
  async function createCheckout(user, { country = null } = {}) {
    const price = await stripe.prices.retrieve(await priceId());
    const recurring = price.type === 'recurring';
    const trialDays = recurring ? await trialDaysFor(user) : 0;
    const metadata = { user_id: String(user.id), product: PRODUCT, ...(country ? { ip_country: country } : {}) };
    const session = await stripe.checkout.sessions.create({
      mode: recurring ? 'subscription' : 'payment',
      customer: await customerFor(user),
      line_items: [{ price: price.id, quantity: 1 }],
      client_reference_id: String(user.id),
      metadata,
      // Restricted to some countries: have Stripe collect the billing address, for the record.
      ...(config.region.allowed.length ? { billing_address_collection: 'required' } : {}),
      ...(recurring
        ? { subscription_data: { metadata, ...(trialDays ? { trial_period_days: trialDays } : {}) } }
        : { payment_intent_data: { metadata } }),
      ...(config.stripe.automaticTax
        ? { automatic_tax: { enabled: true }, customer_update: { address: 'auto', name: 'auto' }, tax_id_collection: { enabled: true } }
        : {}),
      success_url: `${config.baseUrl}/checkout/return?session_id={CHECKOUT_SESSION_ID}`,
      cancel_url: `${config.baseUrl}/account`,
    });
    return session.url;
  }

  async function createPortal(user) {
    const session = await stripe.billingPortal.sessions.create({
      customer: user.stripe_customer_id,
      return_url: `${config.baseUrl}/account`,
    });
    return session.url;
  }

  // Give the buyer their licence. Called from the webhook and again when the buyer lands
  // back on the site, whichever comes first; the second call changes nothing.
  async function fulfilCheckout(session) {
    if (session.metadata?.product !== PRODUCT) return null;
    if (session.payment_status !== 'paid' && session.payment_status !== 'no_payment_required') return null;
    const userId = Number(session.client_reference_id || session.metadata?.user_id);
    if (!Number.isInteger(userId)) {
      log.error(`[billing] checkout ${session.id} has no account attached; no licence created`);
      return null;
    }

    let kind = 'perpetual';
    let status = 'active';
    let end = null;
    let trialEnd = null;
    const subscriptionId = idOf(session.subscription);
    if (session.mode === 'subscription' && subscriptionId) {
      const subscription = await stripe.subscriptions.retrieve(subscriptionId);
      kind = 'subscription';
      status = licenceStatusFor(subscription.status);
      end = periodEnd(subscription);
      trialEnd = subscription.status === 'trialing' ? dateOf(subscription.trial_end) : null;
    }

    const { rows } = await db.query(
      `INSERT INTO licences
         (user_id, kind, status, max_machines, stripe_checkout_session_id, stripe_subscription_id, stripe_payment_intent_id,
          current_period_end, purchase_country, billing_country, trial_end)
       SELECT u.id, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11 FROM users u WHERE u.id = $1
       ON CONFLICT (stripe_checkout_session_id) DO NOTHING
       RETURNING id, (SELECT email FROM users WHERE id = $1) AS email`,
      [
        userId,
        kind,
        status,
        config.licence.maxMachines,
        session.id,
        subscriptionId,
        idOf(session.payment_intent),
        end,
        session.metadata?.ip_country || null,
        session.customer_details?.address?.country || null,
        trialEnd,
      ]
    );
    if (!rows[0]) return null; // already fulfilled, or the account no longer exists
    (trialEnd ? mailer.sendTrialStarted(rows[0].email, { until: trialEnd }) : mailer.sendLicenceActive(rows[0].email)).catch((err) =>
      log.error('[mail] licence email failed:', err.message)
    );
    // Tell Reddit Ads: a free trial started (nothing paid yet), or a sale.
    if (trialEnd) {
      await conversions.report({ type: 'Lead', conversionId: `licence-${rows[0].id}`, user: await redditUser(userId) });
    } else {
      const amount = session.amount_total ?? null;
      const price = amount === null ? await getPrice() : null;
      await reportPurchase(rows[0].id, {
        value: amount !== null ? amount / 100 : price ? price.value : null,
        currency: session.currency || (price ? price.currency : null),
      });
    }
    return rows[0].id;
  }

  // What Reddit can match a customer by: a hash of their email address (made when it is
  // sent), and the ad click and browser they came by, if they came from Reddit.
  async function redditUser(userId) {
    const u = (await db.query('SELECT email, reddit_click_id, reddit_uuid FROM users WHERE id = $1', [userId])).rows[0];
    return u ? { email: u.email, clickId: u.reddit_click_id, uuid: u.reddit_uuid } : {};
  }

  // Report a licence's first payment to Reddit Ads, once however many times this is called.
  async function reportPurchase(licenceId, { value, currency }) {
    if (!conversions.enabled) return;
    const { rows } = await db.query(
      'UPDATE licences SET purchase_reported_at = now() WHERE id = $1 AND purchase_reported_at IS NULL RETURNING user_id',
      [licenceId]
    );
    if (!rows[0]) return;
    await conversions.report({ type: 'Purchase', conversionId: `licence-${licenceId}`, value, currency, user: await redditUser(rows[0].user_id) });
  }

  // An invoice was paid. The first one that takes money is the sale: straight away for a
  // purchase without a trial, or when the free trial ends.
  async function invoicePaid(invoice) {
    if (!(invoice.amount_paid > 0)) return;
    const subscriptionId = idOf(invoice.subscription) || idOf(invoice.parent?.subscription_details?.subscription);
    if (!subscriptionId) return;
    const licence = (await db.query('SELECT id FROM licences WHERE stripe_subscription_id = $1', [subscriptionId])).rows[0];
    if (licence) await reportPurchase(licence.id, { value: invoice.amount_paid / 100, currency: invoice.currency });
  }

  async function syncSubscription(subscription) {
    await db.query(
      `UPDATE licences SET status = $1, current_period_end = COALESCE($2, current_period_end),
         trial_end = COALESCE($4, trial_end), cancels_at_end = $5, updated_at = now()
       WHERE stripe_subscription_id = $3`,
      [licenceStatusFor(subscription.status), periodEnd(subscription), subscription.id, dateOf(subscription.trial_end), endsAtPeriodEnd(subscription)]
    );
  }

  // Every handler here can safely run twice: Stripe redelivers events.
  async function handleEvent(event) {
    const object = event.data.object;
    switch (event.type) {
      case 'checkout.session.completed':
      case 'checkout.session.async_payment_succeeded':
        await fulfilCheckout(object);
        break;
      case 'customer.subscription.updated':
      case 'customer.subscription.deleted':
        await syncSubscription(object);
        break;
      case 'invoice.paid':
        await invoicePaid(object);
        break;
      case 'charge.refunded':
        // A full refund of a one-off purchase ends the licence. Subscriptions end when
        // they are cancelled in Stripe.
        if (object.refunded && object.payment_intent) {
          await db.query(
            "UPDATE licences SET status = 'refunded', updated_at = now() WHERE stripe_payment_intent_id = $1 AND kind = 'perpetual'",
            [idOf(object.payment_intent)]
          );
        }
        break;
      default:
        break;
    }
  }

  return { enabled, getPrice, trialDaysFor, createCheckout, createPortal, fulfilCheckout, handleEvent };
}

module.exports = { createBilling };
