-- Free trials. A subscription bought with a trial is free until trial_end; the card is
-- charged then unless the subscription was cancelled first.
ALTER TABLE licences
  ADD COLUMN trial_end timestamptz,
  -- Cancelled in Stripe but still running to the end of the trial or paid period.
  ADD COLUMN cancels_at_end boolean NOT NULL DEFAULT false;
