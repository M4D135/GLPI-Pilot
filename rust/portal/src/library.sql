CREATE TABLE IF NOT EXISTS glpi_pilot_library_schema (
  singleton integer PRIMARY KEY CHECK(singleton=1), version integer NOT NULL, identity uuid NOT NULL, last_revision bigint NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS glpi_pilot_library_tickets (
  ticket_key text PRIMARY KEY, document_json text NOT NULL CHECK(octet_length(document_json)<=8388608),
  content_hash text NOT NULL, revision bigint NOT NULL);
CREATE TABLE IF NOT EXISTS glpi_pilot_library_changes (
  revision bigint PRIMARY KEY, ticket_key text NOT NULL, document_json text NOT NULL CHECK(octet_length(document_json)<=8388608),
  incoming_json text CHECK(octet_length(incoming_json)<=8388608), reason text NOT NULL, recorded_at timestamptz NOT NULL DEFAULT now());
CREATE TABLE IF NOT EXISTS glpi_pilot_library_receipts (
  mutation_id uuid PRIMARY KEY, ticket_key text NOT NULL, request_hash text NOT NULL, receipt_json text NOT NULL CHECK(octet_length(receipt_json)<=16777216));
CREATE TABLE IF NOT EXISTS glpi_pilot_library_conflicts (
  conflict_id text PRIMARY KEY, ticket_key text NOT NULL, reason text NOT NULL,
  current_json text NOT NULL CHECK(octet_length(current_json)<=8388608), incoming_json text NOT NULL CHECK(octet_length(incoming_json)<=8388608), recorded_at timestamptz NOT NULL DEFAULT now());
CREATE TABLE IF NOT EXISTS glpi_pilot_library_history (
  ticket_key text NOT NULL, revision bigint NOT NULL, document_json text NOT NULL CHECK(octet_length(document_json)<=8388608), reason text NOT NULL,
  PRIMARY KEY(ticket_key,revision));
