CREATE TABLE IF NOT EXISTS gp_shared_metadata(name text PRIMARY KEY,value text NOT NULL);
CREATE TABLE IF NOT EXISTS gp_shared_items(id text PRIMARY KEY,revision bigint NOT NULL,kind text NOT NULL,
  ticket_key text NOT NULL,deleted boolean NOT NULL,content_hash text NOT NULL,document_json text NOT NULL);
CREATE TABLE IF NOT EXISTS gp_shared_changes(sequence bigserial PRIMARY KEY,item_id text NOT NULL,document_json text NOT NULL,incoming_json text,reason text NOT NULL DEFAULT '');
CREATE TABLE IF NOT EXISTS gp_shared_conflicts(id text PRIMARY KEY,item_id text NOT NULL,recorded_at timestamptz NOT NULL,current_json text NOT NULL,incoming_json text NOT NULL);
CREATE TABLE IF NOT EXISTS gp_shared_receipts(mutation_id text PRIMARY KEY,item_id text NOT NULL,request_hash text NOT NULL,response_json text NOT NULL);
CREATE TABLE IF NOT EXISTS gp_shared_batch_receipts(mutation_id text PRIMARY KEY,request_hash text NOT NULL,response_json text NOT NULL);
ALTER TABLE gp_shared_changes ADD COLUMN IF NOT EXISTS batch_id text NOT NULL DEFAULT '';
ALTER TABLE gp_shared_changes ADD COLUMN IF NOT EXISTS batch_size integer NOT NULL DEFAULT 0;
ALTER TABLE gp_shared_changes ADD COLUMN IF NOT EXISTS resolved_groups text NOT NULL DEFAULT '[]';
CREATE INDEX IF NOT EXISTS gp_shared_changes_batch ON gp_shared_changes(batch_id,sequence);
CREATE INDEX IF NOT EXISTS gp_shared_items_kind ON gp_shared_items(kind,deleted);
CREATE INDEX IF NOT EXISTS gp_shared_items_ticket ON gp_shared_items(ticket_key);
CREATE VIEW glpi_pilot_shared_items AS
  SELECT id,revision,kind,ticket_key,deleted,document_json FROM gp_shared_items;
