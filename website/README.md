# PointerPath website

The public site for PointerPath: it describes the product, sells one licence through Stripe,
hands out the installer, and runs the licence API the add-in signs in to.

- **Accounts.** Sign up with an email and password, confirm the address by email (Resend),
  reset a forgotten password.
- **Buying.** One product, one price, paid through Stripe Checkout. The price shown on the
  site is read from Stripe, so the two can't disagree.
- **Licences.** A paid checkout gives the account a licence. A one-off Stripe price sells a
  licence that doesn't expire; a recurring price sells a subscription that follows Stripe
  (renewals, failed payments, cancelling). Which one you sell is decided by the Stripe price,
  not by this code.
- **Activation.** The add-in signs in with the account's email and password and gets a signed
  licence back that it can check without contacting the server. See [Licence API](#licence-api).
- **Download.** Signed-in users are sent to the installer, wherever it is hosted.
- **Analytics.** Plausible, with four goals: `Signup`, `Trial`, `Purchase` and `Download`.
- **Policies.** Terms of use, a privacy policy and a refund policy, at `/terms`, `/privacy` and
  `/refunds`. See [The policy pages](#the-policy-pages).
- **Ad tracking.** Optionally, the Reddit pixel, so Reddit Ads can tell which ads led to a
  sign-up or a sale. See [Reddit Ads tracking](#reddit-ads-tracking).

It is a Node.js (Express) app with server-rendered pages and a Postgres database. The look comes
from `../brand`; the files it needs are copied into `public/brand`.

## Running it locally

Needs Node 20 or later and a Postgres database.

```bash
cd website
npm install
cp .env.example .env    # then set DATABASE_URL
node --env-file=.env src/server.js
```

The database tables are created on first start. With no Stripe key the site runs with buying
switched off; with no Resend key, emails (including the confirmation links) are printed in the
terminal instead of sent.

To run the tests, point `TEST_DATABASE_URL` at a database that can be wiped:

```bash
TEST_DATABASE_URL=postgres://postgres@localhost:5432/pointerpath_test npm test
```

They drive the real app over HTTP: sign-up, sign-in, password reset, buying (with a stand-in for
Stripe's network calls, but real webhook signatures), and the licence API.

## Settings

All settings are environment variables. `.env.example` lists them with comments.

| Variable | Needed | What it is |
|---|---|---|
| `DATABASE_URL` | Yes | Postgres connection string |
| `SESSION_SECRET` | Yes | Random string that signs the sign-in cookie |
| `LICENCE_SIGNING_KEY` | In production | The private key that signs licences. Make one with `npm run licence-key` |
| `BASE_URL` | Once you have a domain | The site's public address, used in emails and Stripe return links. On Render it defaults to the service's `onrender.com` address |
| `STRIPE_SECRET_KEY`, `STRIPE_PRICE_ID`, `STRIPE_WEBHOOK_SECRET` | To sell | Stripe API key, the licence's Price ID, and the webhook's signing secret |
| `TRIAL_DAYS` | No | Days a new customer's subscription is free before the first charge. See [The free trial](#the-free-trial) |
| `PRICE_WAS` | No | The final release price in dollars, shown as "Final release price $39" beside the price Stripe charges while that is lower. Display only |
| `STRIPE_AUTOMATIC_TAX` | No | `1` to have Stripe Tax work out GST at checkout |
| `RESEND_API_KEY`, `EMAIL_FROM` | To send email | Resend API key and the From address (on a domain verified in Resend) |
| `PLAUSIBLE_SCRIPT_URL` or `PLAUSIBLE_DOMAIN` | No | The script address from Plausible's installation page, or (older snippet) the site's domain |
| `LEGAL_NAME`, `LEGAL_ABN`, `CONTACT_EMAIL` | No | Who the policy pages say sells PointerPath, its ABN, and the contact address. See [The policy pages](#the-policy-pages) |
| `REDDIT_PIXEL_ID` | No | The pixel ID from Reddit Ads. See [Reddit Ads tracking](#reddit-ads-tracking) |
| `REDDIT_CONVERSIONS_TOKEN`, `REDDIT_CONVERSIONS_TEST` | No | Reddit's conversion access token (a secret), for reporting from the server as well, and `1` to send those reports as tests |
| `ALLOWED_COUNTRIES` | No | Two-letter country codes PointerPath is offered in, e.g. `AU`. See [Restricting to a country](#restricting-to-a-country) |
| `INSTALLER_VERSION`, and `INSTALLER_URL` or the `R2_*` settings with `INSTALLER_FILE` | To offer the download | The version shown beside the button, and where the file is. See [The installer download](#the-installer-download) |
| `LICENCE_MAX_MACHINES` | No | Computers one licence can be active on at once. Default 2. Applies to licences sold after it is changed |
| `LICENCE_TOKEN_DAYS` | No | How long a signed licence works before the add-in must reach the server again. Default 14 |

## Deploying on Render

`render.yaml` in the repository root describes the web service and its database. In Render,
choose **New > Blueprint**, pick this repository, and fill in the values it asks for. It uses
paid plans: the free web plan sleeps when idle and the free database is deleted after 30 days.

What to set up in the other services:

1. **Licence key.** Run `npm run licence-key` once. Put the private key in `LICENCE_SIGNING_KEY`
   and keep the public key for the add-in. Changing the key later invalidates every licence
   already issued until each computer next reaches the server.
2. **Stripe.** Create one product with one price and put the price's ID (`price_...`) in
   `STRIPE_PRICE_ID`. The product's ID (`prod_...`) is accepted too, and sells the product's
   default price.
   Add a webhook endpoint at `https://<your site>/webhooks/stripe` for these events, and put
   its signing secret in `STRIPE_WEBHOOK_SECRET`:
   - `checkout.session.completed`
   - `checkout.session.async_payment_succeeded`
   - `customer.subscription.updated`
   - `customer.subscription.deleted`
   - `charge.refunded`
   - `invoice.paid` (for reporting sales to Reddit Ads; not needed otherwise)

   Turn on the customer portal in Stripe's settings so "Invoices and billing" works.
3. **Resend.** Verify your sending domain, then set `RESEND_API_KEY` and `EMAIL_FROM`.
4. **Plausible.** Add the site, set `PLAUSIBLE_SCRIPT_URL`, and add the goals `Signup`,
   `Trial`, `Purchase` and `Download`.
5. **Installer.** See [The installer download](#the-installer-download).
6. **Reddit Ads**, if you advertise there. See [Reddit Ads tracking](#reddit-ads-tracking).

## The free trial

With `TRIAL_DAYS` set (30, as deployed) and a subscription price in Stripe, a new customer's
subscription starts with that many days free. It is Stripe's own trial: the buyer gives a
card at the checkout, nothing is charged, and Stripe takes the first payment when the trial
ends unless the subscription has been cancelled by then.

- **Once per account.** An account that has ever had a licence buys without a trial. Nothing
  stops one person signing up again with another email address, though they need a card
  each time.
- **On the site**, the Buy buttons read "Start free trial", the price is shown as "Free for
  30 days, then ...", and during the trial the account page says when the card will be
  charged, or that it won't be once they have cancelled.
- **The licence works as usual** during the trial: Stripe reports the subscription as
  `trialing`, which counts as active. If the first payment fails, it goes to "Payment
  overdue" like any failed renewal.
- **In Stripe**, turn on the reminder email before a trial ends (Settings, Billing,
  Subscriptions and emails). Card schemes expect one, and the site doesn't send its own.
- **The refund policy and terms** mention the trial while it is switched on, with its length.
  The 14-day money-back promise is written into the refund page and is separate.
- **Analytics.** Starting a trial is the goal `Trial` in Plausible and a `Lead` for the
  Reddit pixel, not a `Purchase`: nothing has been paid. The first payment happens a month
  later with no browser involved, so neither tool sees it.

## The policy pages

The terms of use, privacy policy and refund policy are the three files in `src/views/legal/`.
They are linked from the footer of every page, from the sign-up form and beside the Buy button.

- **The seller.** They name `LEGAL_NAME` (default: PointerPath, as a trading name) and give
  `CONTACT_EMAIL` (default: `hello@pointerpath.app`) for questions and refund requests. Set
  `LEGAL_ABN` and the ABN appears beside the name; until then none is shown.
- **What they promise** is written into the pages: money back within 14 days of the first
  payment, 30 days' notice of a price change, the laws of Tasmania. Change the text to change
  the promise, and update the "Last updated" date at the top of the page.
- **The privacy policy follows the settings.** It mentions Plausible, the Reddit pixel and
  the country check only when each is switched on. If the site starts collecting something
  else, or using another outside service, add it there.

They were drafted without a lawyer. Have one read them before relying on them.

## The home page screenshots

The pictures at the top of the home page are in `public/screenshots/`, listed at the top of
`src/views/home.ejs` with the description each gives to screen readers (its alt text). They are shown one at a time and change every
five seconds; the dots and the Pause button are in `public/js/site.js`. To add one, crop it to
4:3 (the others are, so the frame doesn't jump), put it in that folder and add it to the list.

## Reddit Ads tracking

With `REDDIT_PIXEL_ID` set, every page loads Reddit's pixel and tells it:

| When | Reddit event |
|---|---|
| Any page is opened | `PageVisit` |
| The "Check your email" page after signing up | `SignUp` |
| The account page straight after starting a free trial | `Lead`, with the licence's number |
| The account page straight after paying (no trial) | `Purchase`, with the price charged (first payment), its currency and the licence's number |
| The download button is pressed | A custom event, `Download` |

The pixel ID is in Reddit Ads under Events Manager (it looks like `a2_…` or `t2_…`). It is not a
secret. Without it no Reddit code is loaded and nothing is sent.

### Reporting from the server as well (the Conversions API)

With `REDDIT_CONVERSIONS_TOKEN` set too, the server reports sign-ups, free trials and sales to
Reddit itself (`src/reddit.js`), so they are counted when the pixel is blocked, and so the
first payment at the end of a free trial is counted at all: no browser is there when it
happens.

| When | Reddit event | Conversion ID |
|---|---|---|
| An account is created | `SignUp` | `signup-` and a random ID |
| A checkout completes with a free trial | `Lead` | `licence-` and the licence's number |
| A licence's first payment is taken (straight away, or when the trial ends) | `Purchase`, with the amount paid | `licence-` and the licence's number |

The pixel sends the same conversion IDs, so Reddit counts an event once when both arrive.

- **The token** is made in Reddit Ads, Events Manager, under the Conversions API. It is a
  secret: set it in Render, never in the repository.
- **`invoice.paid`** must be among the events Stripe's webhook sends, or the payment at the
  end of a trial is never reported.
- **What is sent about the person:** a SHA-256 hash of their email address; the ad click ID
  (`rdt_cid`, from the ad's link) and the pixel's browser ID, when there are any, which are
  kept on the account for this; and, for a sign-up, their IP address and browser type. The
  privacy policy says so while this is switched on.
- **`REDDIT_CONVERSIONS_TEST=1`** marks the events as tests: Reddit shows them in Events
  Manager's test view and doesn't count them. Use it to check the set-up, then remove it.
- **Checking it.** Each report is logged with Reddit's reply (`[reddit] reported Purchase
  licence-12: 200 ...`), and a refusal with the reason Reddit gave. A failed report is
  logged and dropped; nothing a customer does waits on Reddit or fails because of it.
- It is written against version 2.0 of the API
  (`ads-api.reddit.com/api/v2.0/conversions/events/<pixel ID>`).

Things to know:

- **The loader is in `public/js/site.js`**, not in the page, because the site's security policy
  allows no inline scripts. The policy is widened for Reddit's hosts only while the pixel is on
  (`src/app.js`). If Reddit's pixel starts using a host that isn't listed there, the browser's
  console shows a "Content Security Policy" error naming it: add it to the list.
- **The pixel alone reports a sale from the buyer's browser**, on the page they come back to
  from Stripe. A buyer who closes the tab at Stripe, or blocks trackers, isn't counted, and
  nor is the first payment after a free trial. Reporting from the server as well (above)
  closes those gaps. Renewals aren't reported either way.
- **Unlike Plausible, the pixel sets cookies and identifies visitors to Reddit.** Say so in
  the site's privacy policy.

## The installer download

The site doesn't hold the installer. Signed-in visitors (in an allowed country) who press
Download are sent to wherever it is kept, which is one of:

- **A private bucket** (what `render.yaml` sets up: Cloudflare R2). The site signs a link to the
  file that works for five minutes and sends the visitor to it, so the file can't be fetched
  by someone who has only been given an address. Settings: `R2_ENDPOINT` (the account's S3
  address, `https://<account id>.r2.cloudflarestorage.com`), `R2_BUCKET`, `R2_ACCESS_KEY_ID` and
  `R2_SECRET_ACCESS_KEY` (an R2 API token with read access to that bucket only), and
  `INSTALLER_FILE` (the file's name in the bucket).
- **A public address**: set `INSTALLER_URL` to it. Used when the bucket settings aren't all there.

To release a new version: build it (`installer\Build-Installer.ps1 -Version 1.1.0`), upload the
new `setup.exe` to the bucket, then set `INSTALLER_FILE` to its name and `INSTALLER_VERSION` to
its number. The site redeploys and the button serves the new file. Nothing tells existing users
there is a new version.

## Restricting to a country

With `ALLOWED_COUNTRIES` set (`AU` in `render.yaml`), PointerPath is offered only there:

- **The site** can still be read from anywhere, but from outside the buy buttons are gone and a
  notice says where it is available. Signing up, buying and downloading are refused.
- **Signing up** needs a ticked declaration: "I am in Australia and will use PointerPath only in
  Australia". When it was ticked, and the country, are kept with the account.
- **Buying** has Stripe collect the billing address. The country the buyer's connection was in
  and the billing address's country are kept with the licence.
- **The add-in** can be activated only from inside. From outside, a computer already signed in is
  not given a fresh licence, so it stops when the one it holds runs out (`LICENCE_TOKEN_DAYS`,
  14 by default): a short trip abroad doesn't cut anyone off, a move does. Signing out works
  from anywhere.

The country comes from the visitor's IP address, looked up in a database bundled with the app
(`@ip-location-db/geo-whois-asn-country`, public-domain registry data). Nothing is sent to an
outside service. An address that can't be placed counts as outside. Update the package now and
then (`npm update @ip-location-db/geo-whois-asn-country`), as address allocations change.

What this does not do:

- It does not stop someone using a VPN with an Australian exit, and it will refuse an Australian
  office whose internet connection leaves through another country.
- It does not check the card. A billing address is whatever the buyer types. To refuse cards
  issued outside Australia, add a rule in Stripe Radar; that is set in Stripe, not here.
- It is not a licence term. The terms of sale need to say the licence is for use in Australia.

### How the visitor's address reaches the app

The lookup is only as good as the IP address the app is given, and that depends on the hosting
platform's proxies. On Render, traffic comes through Cloudflare and then Render's own proxy, so
left to itself the app sees a Cloudflare address. The first deploy's log showed this:

```
ip=172.71.124.52 country=SG  x-forwarded-for=35.230.99.103, 172.71.124.52  cf-connecting-ip=35.230.99.103
```

The visitor was `35.230.99.103`; `172.71.124.52` is Cloudflare. So `render.yaml` sets:

- `CLIENT_IP_HEADER=cf-connecting-ip`: the country is looked up from the address Cloudflare
  reports. Cloudflare sets this header itself and overwrites one a visitor sends.
- `TRUST_PROXY_HOPS=2`: Express takes the visitor to be the second address from the end of
  `X-Forwarded-For`, which is what rate limiting counts by.

With those set, a visit from Australia was logged with the visitor's own address, placed in
Australia, agreeing with Cloudflare's own `cf-ipcountry`.

`GEO_DEBUG=1` logs, for each request, the address used, the country found and these headers.
It is off in `render.yaml`, since it writes visitors' IP addresses to the log. On another host,
or if visitors are being placed wrongly, turn it on, read one line, and set the two values to suit. Only name a
header in `CLIENT_IP_HEADER` that the platform sets itself and visitors can't forge.

## Licence API

What the add-in calls. The add-in's side of this is described in
[docs/licensing.md](../docs/licensing.md). JSON in, JSON out, under `/api/v1`. Errors come back as
`{"error": "<code>"}` with the HTTP status shown.

### `POST /api/v1/activate`

Signs a computer in.

```json
{ "email": "…", "password": "…", "machine_id": "…", "machine_name": "DESIGN-PC-04" }
```

`machine_id` is any stable identifier for the computer (a hash of the Windows machine GUID, say);
`machine_name` is what the user sees on their account page. The reply:

```json
{
  "activation_token": "…",
  "licence_token": "<signed licence>",
  "licence_token_expires_at": "2026-11-28T04:00:00.000Z",
  "latest_version": "0.2.0",
  "licence": { "id": "12", "kind": "perpetual", "status": "active", "current_period_end": null }
}
```

The add-in keeps both tokens and discards the password. `latest_version` is the site's `INSTALLER_VERSION`
(or `null`): the add-in tells its user when it is later than the version they are running. Activating a computer that is already
signed in keeps its place and replaces its activation token.

| Status | `error` | Meaning |
|---|---|---|
| 400 | `invalid_request` | A field is missing |
| 401 | `invalid_credentials` | Wrong email or password |
| 403 | `email_not_verified` | The account's email address hasn't been confirmed |
| 403 | `region_not_allowed` | The request came from outside the countries PointerPath is offered in |
| 402 | `no_licence` | The account has no active licence |
| 409 | `machine_limit` | The licence is in use on its maximum number of computers. The reply lists them in `machines`; the user frees one on their account page |
| 429 | | Too many attempts; try later |

### `POST /api/v1/refresh`

`{ "activation_token": "…" }` returns a fresh `licence_token`. Call it when online, well before
the current one expires (daily is plenty). `401 invalid_activation` means the computer was signed
out; `402 licence_inactive` means the licence ended (cancelled, refunded); `403 region_not_allowed`
means no new licence is issued where the computer is, and the one it holds stands until it expires.

### `POST /api/v1/deactivate`

`{ "activation_token": "…" }` signs the computer out and frees its place.

### `GET /api/v1/licence-key`

The public key licences are signed with, as PEM and JWK, with its key ID.

### Checking a licence in the add-in

`licence_token` is a JWT signed with ES256 (ECDSA, P-256, SHA-256; the signature is the 64-byte
`r‖s` form that .NET's `ECDsa.VerifyData` expects). The add-in, with the public key built in:

1. Splits the token on `.`, and verifies the signature over `header.payload`.
2. Checks `iss` is `pointerpath`, `mid` is this computer's `machine_id`, and `exp` is in the future.

A licence that passes lets PointerPath run with no connection until `exp`. If the licence has
ended, `refresh` is refused and the program stops working when the last signed licence expires:
at most `LICENCE_TOKEN_DAYS` after the cancellation or refund.

Claims: `iss`, `sub` (account ID), `email`, `lic` (licence ID), `kind` (`perpetual` or
`subscription`), `mid`, `iat`, `exp`.

## Layout

```
src/server.js          Starts the app: settings, database, migrations
src/app.js             The Express app: security headers, sessions, routes
src/routes/            site (home, download), auth, account (buying, computers), api, webhooks
src/licences.js        Licences, activations and signing
src/billing.js         Stripe: price, checkout, portal, webhook events
src/mail.js            Emails through Resend
src/migrations/        Database schema
src/views/, public/    Pages, styles, brand files
test/                  End-to-end tests
```
