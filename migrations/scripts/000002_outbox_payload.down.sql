DROP INDEX ix_outbox_pending_incident;
ALTER TABLE outbox_event
    DROP COLUMN not_before,
    DROP COLUMN payload;
