DROP INDEX ix_outbox_pending;
DELETE FROM outbox_event WHERE destination <> 'notifications';
ALTER TABLE outbox_event
    DROP COLUMN last_error,
    DROP COLUMN failed_at,
    DROP COLUMN not_before,
    DROP COLUMN payload,
    DROP COLUMN destination;
CREATE INDEX ix_outbox_pending
    ON outbox_event (created_at)
    WHERE published_at IS NULL AND attempt_count < 10;

DROP INDEX ix_incident_customer;
DROP INDEX uq_incident_open;
CREATE UNIQUE INDEX uq_incident_open
    ON business_incident (source, ce_id)
    WHERE status = 'open';
ALTER TABLE business_incident DROP COLUMN customer;
