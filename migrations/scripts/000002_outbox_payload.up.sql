-- An install has one subscriber: the Dapr notification queue, as before, or a signed
-- webhook. Both are fed from this one outbox, by one processor; the row does not
-- say which, so after a switch the new subscriber gets what is still queued.
-- payload: the incident as it stood after the event, so a late delivery still says what
-- happened then. Rows queued before this have none.
ALTER TABLE outbox_event ADD COLUMN payload jsonb;
-- Not tried again before this (backoff after a failed delivery). An event given up for good
-- (refused, or out of attempts) has attempt_count 10, as before: it is never tried again.
ALTER TABLE outbox_event ADD COLUMN not_before timestamptz;

-- An incident's events are sent one at a time, in order: an event waits while an older one
-- of the same incident is still pending (not given up). This finds that older one.
CREATE INDEX ix_outbox_pending_incident
    ON outbox_event (incident_id, created_at)
    WHERE published_at IS NULL AND attempt_count < 10;
