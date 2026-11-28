-- Reddit Ads conversion reporting from the server (the Conversions API).
ALTER TABLE users
  -- The ID Reddit put on the ad link this person arrived by (rdt_cid), and the ID its pixel
  -- gave their browser, kept so a later sale can be counted against the ad.
  ADD COLUMN reddit_click_id text,
  ADD COLUMN reddit_uuid text;

ALTER TABLE licences
  -- When the first payment for this licence was reported, so it is reported once.
  ADD COLUMN purchase_reported_at timestamptz;
