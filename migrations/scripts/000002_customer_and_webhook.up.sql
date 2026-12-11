-- Keep the customer of the source urn:<customer>:<component>. Component names repeat
-- across customers, so an incident is identified by customer, component and CloudEvent ID.
-- Incidents stored before this have lost their customer: they keep an empty one.
ALTER TABLE business_incident ADD COLUMN customer text NOT NULL DEFAULT '';
ALTER TABLE business_incident ALTER COLUMN customer DROP DEFAULT;

DROP INDEX uq_incident_open;
CREATE UNIQUE INDEX uq_incident_open
    ON business_incident (customer, source, ce_id)
    WHERE status = 'open';

CREATE INDEX ix_incident_customer ON business_incident (customer, source);

-- An install has one subscriber: the Dapr notification queue, as before, or a signed
-- webhook (Pharos). The row says which. A webhook row carries the incident as it stood
-- after the event (payload), so a late delivery still says what happened then.
ALTER TABLE outbox_event
    ADD COLUMN destination text NOT NULL DEFAULT 'notifications'
        CHECK (destination IN ('notifications', 'webhook'));
ALTER TABLE outbox_event ADD COLUMN payload jsonb;
-- Not tried again before this (backoff after a failed delivery).
ALTER TABLE outbox_event ADD COLUMN not_before timestamptz;
-- Refused for good (the subscriber answered 400 or 401): never tried again.
ALTER TABLE outbox_event ADD COLUMN failed_at timestamptz;
ALTER TABLE outbox_event ADD COLUMN last_error text;

DROP INDEX ix_outbox_pending;
CREATE INDEX ix_outbox_pending
    ON outbox_event (destination, created_at)
    WHERE published_at IS NULL AND failed_at IS NULL AND attempt_count < 10;
