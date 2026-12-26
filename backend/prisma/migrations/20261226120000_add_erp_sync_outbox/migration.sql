-- W1: idempotent order submission + ERP outbox columns.
-- Additive only: existing purchase orders keep their data. Existing rows get a public_id
-- (generated per row) and erp_sync_status = NULL (not queued; old open orders are queued later by a reviewed backfill).

CREATE TYPE "erp_sync_status" AS ENUM ('pending', 'synced', 'failed');

ALTER TABLE "purchase_orders"
  ADD COLUMN "public_id" UUID NOT NULL DEFAULT gen_random_uuid(),
  ADD COLUMN "client_request_id" UUID,
  ADD COLUMN "client_request_hash" CHAR(64),
  ADD COLUMN "erp_sync_status" "erp_sync_status",
  ADD COLUMN "erp_sync_attempts" INTEGER NOT NULL DEFAULT 0,
  ADD COLUMN "erp_next_attempt_at" TIMESTAMPTZ(3),
  ADD COLUMN "erp_locked_until" TIMESTAMPTZ(3),
  ADD COLUMN "erp_last_attempt_at" TIMESTAMPTZ(3),
  ADD COLUMN "erp_last_error" VARCHAR(500),
  ADD COLUMN "erp_synced_at" TIMESTAMPTZ(3),
  ADD COLUMN "erp_incoming_order_id" INTEGER,
  ADD COLUMN "erp_reference" VARCHAR(40);

CREATE UNIQUE INDEX "purchase_orders_public_id_key" ON "purchase_orders"("public_id");
CREATE UNIQUE INDEX "purchase_orders_client_request_id_key" ON "purchase_orders"("client_request_id");
CREATE INDEX "purchase_orders_erp_sync_status_erp_next_attempt_at_idx" ON "purchase_orders"("erp_sync_status", "erp_next_attempt_at");

-- A request id always comes with the fingerprint of the content it was first used with.
ALTER TABLE "purchase_orders"
  ADD CONSTRAINT "purchase_orders_client_request_pair_chk"
    CHECK (("client_request_id" IS NULL) = ("client_request_hash" IS NULL)),
  ADD CONSTRAINT "purchase_orders_client_request_hash_format_chk"
    CHECK ("client_request_hash" IS NULL OR "client_request_hash" ~ '^[0-9a-f]{64}$'),
  ADD CONSTRAINT "purchase_orders_erp_sync_attempts_nonnegative_chk"
    CHECK ("erp_sync_attempts" >= 0);
