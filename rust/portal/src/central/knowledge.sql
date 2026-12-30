CREATE INDEX IF NOT EXISTS glpi_pilot_library_knowledge_conflict_key ON glpi_pilot_library_conflicts(ticket_key);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_evidence AS
SELECT t.ticket_key,'selected' AS version_id,'selected' AS version_kind,t.document_json,t.content_hash,
  CAST(COALESCE((t.document_json::jsonb #>> '{localRevision}'),'0') AS BIGINT) AS local_revision,t.revision AS central_revision,CAST(NULL AS TEXT) AS recorded_at,'' AS reason
  FROM glpi_pilot_library_tickets t
UNION ALL SELECT h.ticket_key,'history:' || CAST(h.revision AS TEXT),'history',h.document_json,(h.document_json::jsonb #>> '{contentHash}'),
  CAST(COALESCE((h.document_json::jsonb #>> '{localRevision}'),'0') AS BIGINT),CAST(COALESCE((h.document_json::jsonb #>> '{centralRevision}'),'0') AS BIGINT),CAST(NULL AS TEXT),h.reason FROM glpi_pilot_library_history h
UNION ALL SELECT c.ticket_key,'conflict:' || c.conflict_id || ':current','conflict-current',c.current_json,(c.current_json::jsonb #>> '{contentHash}'),
  CAST(COALESCE((c.current_json::jsonb #>> '{localRevision}'),'0') AS BIGINT),CAST(COALESCE((c.current_json::jsonb #>> '{centralRevision}'),'0') AS BIGINT),CAST(c.recorded_at AS TEXT),c.reason FROM glpi_pilot_library_conflicts c
UNION ALL SELECT c.ticket_key,'conflict:' || c.conflict_id || ':incoming','conflict-incoming',c.incoming_json,(c.incoming_json::jsonb #>> '{contentHash}'),
  CAST(COALESCE((c.incoming_json::jsonb #>> '{localRevision}'),'0') AS BIGINT),CAST(COALESCE((c.incoming_json::jsonb #>> '{centralRevision}'),'0') AS BIGINT),CAST(c.recorded_at AS TEXT),c.reason FROM glpi_pilot_library_conflicts c;
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_versions AS
SELECT e.ticket_key,e.version_id,e.version_kind,(e.document_json::jsonb #>> '{installation}') AS installation,(e.document_json::jsonb #>> '{seed,ticket,id}') AS ticket_id,
  (e.document_json::jsonb #>> '{seed,ticket,url}') AS ticket_url,(e.document_json::jsonb #>> '{seed,title}') AS title,(e.document_json::jsonb #>> '{detail,title}') AS detail_title,
  (e.document_json::jsonb #>> '{seed,status}') AS status,CAST((e.document_json::jsonb #>> '{seed,statusCode}') AS INTEGER) AS status_code,(e.document_json::jsonb #>> '{seed,category}') AS category,
  (e.document_json::jsonb #>> '{seed,lastModifiedRaw}') AS last_modified_raw,(e.document_json::jsonb #>> '{seed,lastModifiedAt}') AS last_modified_at,
  CASE WHEN (e.document_json::jsonb #>> '{seed,lastModifiedReliable}')='true' THEN 1 ELSE 0 END AS last_modified_reliable,(e.document_json::jsonb #>> '{seed,lastModifiedPrecision}') AS last_modified_precision,
  (e.document_json::jsonb #>> '{seed,observedAt}') AS observed_at,(e.document_json::jsonb #>> '{readAt}') AS read_at,(e.document_json::jsonb #>> '{detailModifiedRaw}') AS detail_modified_raw,(e.document_json::jsonb #>> '{detailModifiedAt}') AS detail_modified_at,
  e.content_hash,e.local_revision,e.central_revision,e.recorded_at,e.reason,(e.document_json::jsonb #>> '{readerSignature}') AS reader_signature,
  CASE WHEN (e.document_json::jsonb #>> '{detailComplete}')='true' THEN 1 ELSE 0 END AS detail_complete,CASE WHEN e.version_kind='selected' AND ((e.document_json::jsonb #> '{detail}') IS NOT NULL AND (e.document_json::jsonb #> '{detail}')<>'null'::jsonb) AND CASE WHEN (e.document_json::jsonb #>> '{detailsCurrent}')='true' THEN 1 ELSE 0 END=1 AND CASE WHEN (e.document_json::jsonb #>> '{confirmationPending}')='true' THEN 1 ELSE 0 END=0 AND length(e.content_hash)=64 AND (e.document_json::jsonb #>> '{confirmedContentHash}')=e.content_hash AND (e.document_json::jsonb #>> '{confirmationId}') ~ '^[0-9A-Fa-f]{32}$' THEN 1 ELSE 0 END AS content_confirmed,
  CASE WHEN (e.document_json::jsonb #>> '{confirmationPending}')='true' THEN 1 ELSE 0 END AS confirmation_pending,CASE WHEN ((e.document_json::jsonb #> '{detail}') IS NOT NULL AND (e.document_json::jsonb #> '{detail}')<>'null'::jsonb) THEN 1 ELSE 0 END AS has_content,
  CAST((e.document_json::jsonb #>> '{coverage,tabsDiscovered}') AS INTEGER) AS tabs_discovered,CAST((e.document_json::jsonb #>> '{coverage,tabsLoaded}') AS INTEGER) AS tabs_loaded,
  CASE WHEN (e.document_json::jsonb #>> '{coverage,complete}')='true' THEN 1 ELSE 0 END AS coverage_complete,
  (SELECT COUNT(*) FROM glpi_pilot_library_conflicts c WHERE c.ticket_key=e.ticket_key) AS conflict_count,
  'collecting-session' AS access_basis,'unknown' AS visibility
FROM glpi_pilot_library_knowledge_v1_evidence e;
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_tickets AS
SELECT * FROM glpi_pilot_library_knowledge_v1_versions WHERE version_kind='selected';
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_fields AS
SELECT e.ticket_key,e.version_id,e.version_kind,'seed-field' AS origin,'/seed/fields/' || replace(replace(f.key,'~','~0'),'/','~1') AS source_path,-1 AS column_index,f.key AS name,f.value AS value
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_each_text(COALESCE(NULLIF((e.document_json::jsonb #> '{seed,fields}'),'null'::jsonb),'{}'::jsonb)) AS f(key,value)
UNION ALL SELECT e.ticket_key,e.version_id,e.version_kind,'index-column','/seed/indexValues/' || CAST((a.ordinal-1) AS TEXT),(a.ordinal-1),
  (((e.document_json::jsonb #> '{seed}')::jsonb #> '{indexHeaders}') ->> CAST((a.ordinal-1) AS INTEGER)),(a.value #>> '{}')
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{seed,indexValues}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS a(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_sections AS
SELECT e.ticket_key,e.version_id,e.version_kind,(s.ordinal-1) AS section_index,'/detail/sections/' || CAST((s.ordinal-1) AS TEXT) AS source_path,
  (s.value::jsonb #>> '{name}') AS name,(s.value::jsonb #>> '{kind}') AS kind,(s.value::jsonb #>> '{tabKey}') AS tab_key,(s.value::jsonb #>> '{tabName}') AS tab_name,
  (s.value::jsonb #>> '{selector}') AS selector,(s.value::jsonb #>> '{tabSelector}') AS tab_selector,(s.value::jsonb #>> '{data,sourceUrl}') AS source_url,
  (s.value::jsonb #>> '{data,title}') AS title,(s.value::jsonb #>> '{data,extractedAt}') AS extracted_at,(s.value::jsonb #>> '{data,scope}') AS scope,
  CASE WHEN (s.value::jsonb #>> '{data,complete}')='true' THEN 1 ELSE 0 END AS complete,CAST((s.value::jsonb #>> '{data,expectedTotal}') AS BIGINT) AS expected_rows,
  jsonb_array_length(COALESCE(NULLIF((s.value::jsonb #> '{data,rows}'),'null'::jsonb),'[]'::jsonb)) AS row_count,jsonb_array_length(COALESCE(NULLIF((s.value::jsonb #> '{data,headers}'),'null'::jsonb),'[]'::jsonb)) AS column_count,
  (s.value::jsonb #> '{data,quality}') AS quality_json,(s.value::jsonb #> '{data,provenance}') AS provenance_json
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,sections}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS s(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_headers AS
SELECT e.ticket_key,e.version_id,e.version_kind,(s.ordinal-1) AS section_index,(h.ordinal-1) AS column_index,(h.value #>> '{}') AS name
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,sections}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS s(value,ordinal) CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((s.value::jsonb #> '{data,headers}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS h(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_rows AS
SELECT e.ticket_key,e.version_id,e.version_kind,(s.ordinal-1) AS section_index,(r.ordinal-1) AS row_index,
  '/detail/sections/' || CAST((s.ordinal-1) AS TEXT) || '/data/rows/' || CAST((r.ordinal-1) AS TEXT) AS source_path,
  (s.value::jsonb #>> '{name}') AS section,(s.value::jsonb #>> '{tabKey}') AS section_key,(s.value::jsonb #>> '{kind}') AS kind,
  (s.value::jsonb #>> '{data,sourceUrl}') AS source_url,(s.value::jsonb #>> '{data,extractedAt}') AS observed_at,
  CASE WHEN (s.value::jsonb #>> '{data,complete}')='true' THEN 1 ELSE 0 END AS complete,jsonb_array_length(COALESCE(NULLIF(r.value,'null'::jsonb),'[]'::jsonb)) AS cell_count,CASE WHEN (s.value::jsonb #>> '{kind}')='timeline' AND lower((((s.value::jsonb #> '{data}')::jsonb #> '{headers}') ->> CAST(4 AS INTEGER)))='informations' AND strpos(chr(10) || lower(replace(COALESCE((r.value->>4),''),chr(13),'')) || chr(10),chr(10) || 'privé' || chr(10))>0 THEN 'private' ELSE 'unknown' END AS visibility,(SELECT COALESCE(string_agg(line,chr(10) ORDER BY ordinal),'') FROM (SELECT (c.ordinal-1) AS ordinal,CASE WHEN (c.value #>> '{}')='' THEN '' WHEN COALESCE((((s.value::jsonb #> '{data}')::jsonb #> '{headers}') ->> CAST((c.ordinal-1) AS INTEGER)),'')='' THEN (c.value #>> '{}') ELSE (((s.value::jsonb #> '{data}')::jsonb #> '{headers}') ->> CAST((c.ordinal-1) AS INTEGER)) || ': ' || (c.value #>> '{}') END AS line FROM (SELECT 1) AS anchor CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF(r.value,'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS c(value,ordinal)) AS lines WHERE line IS NOT NULL AND line<>'') AS body
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,sections}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS s(value,ordinal) CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((s.value::jsonb #> '{data,rows}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS r(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_cells AS
SELECT e.ticket_key,e.version_id,e.version_kind,(s.ordinal-1) AS section_index,(r.ordinal-1) AS row_index,(c.ordinal-1) AS column_index,
  (((s.value::jsonb #> '{data}')::jsonb #> '{headers}') ->> CAST((c.ordinal-1) AS INTEGER)) AS name,(c.value #>> '{}') AS value
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,sections}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS s(value,ordinal) CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((s.value::jsonb #> '{data,rows}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS r(value,ordinal) CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF(r.value,'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS c(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_items AS
SELECT e.ticket_key,e.version_id,e.version_kind,(i.ordinal-1) AS item_index,'/detail/observedItems/' || CAST((i.ordinal-1) AS TEXT) AS source_path,
  (i.value::jsonb #>> '{observedAt}') AS observed_at,(i.value::jsonb #>> '{sourceTabKey}') AS source_tab_key,(i.value::jsonb #>> '{sourceTabSelector}') AS source_tab_selector,
  (i.value::jsonb #>> '{sourceSelector}') AS source_selector,(i.value::jsonb #>> '{kind}') AS kind,
  (i.value::jsonb #>> '{identity}') AS identity,
  (i.value::jsonb #>> '{sourceSection}') AS source_section,
  (i.value::jsonb #>> '{title}') AS title,
  (i.value::jsonb #>> '{date}') AS date,
  (i.value::jsonb #>> '{author}') AS author,
  (i.value::jsonb #>> '{authorRole}') AS author_role,
  (i.value::jsonb #>> '{owner}') AS owner,
  (i.value::jsonb #>> '{status}') AS status,
  (i.value::jsonb #>> '{due}') AS due,
  (i.value::jsonb #>> '{plannedStart}') AS planned_start,
  (i.value::jsonb #>> '{plannedEnd}') AS planned_end,
  (i.value::jsonb #>> '{completedAt}') AS completed_at,
  (i.value::jsonb #>> '{requestedAt}') AS requested_at,
  (i.value::jsonb #>> '{waitingStart}') AS waiting_start,
  (i.value::jsonb #>> '{waitingEnd}') AS waiting_end,
  (i.value::jsonb #>> '{waitingReason}') AS waiting_reason,
  (i.value::jsonb #>> '{url}') AS url,
  (i.value::jsonb #>> '{relatedType}') AS related_type,'unknown' AS visibility,(SELECT COALESCE(string_agg(line,chr(10) ORDER BY ordinal),'') FROM (SELECT 0 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{kind}'),'')='' THEN '' ELSE 'kind: ' || (i.value::jsonb #>> '{kind}') END AS line UNION ALL SELECT 1 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{identity}'),'')='' THEN '' ELSE 'identity: ' || (i.value::jsonb #>> '{identity}') END AS line UNION ALL SELECT 2 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{sourceSection}'),'')='' THEN '' ELSE 'sourceSection: ' || (i.value::jsonb #>> '{sourceSection}') END AS line UNION ALL SELECT 3 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{title}'),'')='' THEN '' ELSE 'title: ' || (i.value::jsonb #>> '{title}') END AS line UNION ALL SELECT 4 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{date}'),'')='' THEN '' ELSE 'date: ' || (i.value::jsonb #>> '{date}') END AS line UNION ALL SELECT 5 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{author}'),'')='' THEN '' ELSE 'author: ' || (i.value::jsonb #>> '{author}') END AS line UNION ALL SELECT 6 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{authorRole}'),'')='' THEN '' ELSE 'authorRole: ' || (i.value::jsonb #>> '{authorRole}') END AS line UNION ALL SELECT 7 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{owner}'),'')='' THEN '' ELSE 'owner: ' || (i.value::jsonb #>> '{owner}') END AS line UNION ALL SELECT 8 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{status}'),'')='' THEN '' ELSE 'status: ' || (i.value::jsonb #>> '{status}') END AS line UNION ALL SELECT 9 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{due}'),'')='' THEN '' ELSE 'due: ' || (i.value::jsonb #>> '{due}') END AS line UNION ALL SELECT 10 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{plannedStart}'),'')='' THEN '' ELSE 'plannedStart: ' || (i.value::jsonb #>> '{plannedStart}') END AS line UNION ALL SELECT 11 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{plannedEnd}'),'')='' THEN '' ELSE 'plannedEnd: ' || (i.value::jsonb #>> '{plannedEnd}') END AS line UNION ALL SELECT 12 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{completedAt}'),'')='' THEN '' ELSE 'completedAt: ' || (i.value::jsonb #>> '{completedAt}') END AS line UNION ALL SELECT 13 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{requestedAt}'),'')='' THEN '' ELSE 'requestedAt: ' || (i.value::jsonb #>> '{requestedAt}') END AS line UNION ALL SELECT 14 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{waitingStart}'),'')='' THEN '' ELSE 'waitingStart: ' || (i.value::jsonb #>> '{waitingStart}') END AS line UNION ALL SELECT 15 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{waitingEnd}'),'')='' THEN '' ELSE 'waitingEnd: ' || (i.value::jsonb #>> '{waitingEnd}') END AS line UNION ALL SELECT 16 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{waitingReason}'),'')='' THEN '' ELSE 'waitingReason: ' || (i.value::jsonb #>> '{waitingReason}') END AS line UNION ALL SELECT 17 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{url}'),'')='' THEN '' ELSE 'url: ' || (i.value::jsonb #>> '{url}') END AS line UNION ALL SELECT 18 AS ordinal,CASE WHEN COALESCE((i.value::jsonb #>> '{relatedType}'),'')='' THEN '' ELSE 'relatedType: ' || (i.value::jsonb #>> '{relatedType}') END AS line) AS lines WHERE line IS NOT NULL AND line<>'') AS body
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,observedItems}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS i(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_tabs AS
SELECT e.ticket_key,e.version_id,e.version_kind,(a.ordinal-1) AS tab_index,(a.value::jsonb #>> '{key}') AS tab_key,(a.value::jsonb #>> '{name}') AS name,
  (a.value::jsonb #>> '{category}') AS category,(a.value::jsonb #>> '{selector}') AS selector,CASE WHEN (a.value::jsonb #>> '{isActive}')='true' THEN 1 ELSE 0 END AS is_active,CASE WHEN (a.value::jsonb #>> '{loaded}')='true' THEN 1 ELSE 0 END AS loaded
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,tabs}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS a(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_limitations AS
SELECT e.ticket_key,e.version_id,e.version_kind,'coverage' AS origin,-1 AS section_index,(a.ordinal-1) AS ordinal,(a.value #>> '{}') AS body
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{coverage,limitations}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS a(value,ordinal)
UNION ALL SELECT e.ticket_key,e.version_id,e.version_kind,'detail-warning',-1,(a.ordinal-1),(a.value #>> '{}')
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,warnings}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS a(value,ordinal)
UNION ALL SELECT e.ticket_key,e.version_id,e.version_kind,'section-warning',(s.ordinal-1),(a.ordinal-1),(a.value #>> '{}')
  FROM glpi_pilot_library_knowledge_v1_evidence e CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((e.document_json::jsonb #> '{detail,sections}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS s(value,ordinal) CROSS JOIN LATERAL jsonb_array_elements(COALESCE(NULLIF((s.value::jsonb #> '{data,warnings}'),'null'::jsonb),'[]'::jsonb)) WITH ORDINALITY AS a(value,ordinal);
CREATE OR REPLACE VIEW glpi_pilot_library_knowledge_v1_texts AS
SELECT v.*,x.source_path,x.source_kind,x.section,x.section_key,x.row_index,x.source_url,x.source_observed_at,x.text_visibility,x.body,
  v.ticket_key || '@' || v.content_hash || '/' || v.version_id || x.source_path AS citation_key
FROM glpi_pilot_library_knowledge_v1_versions v JOIN (
  SELECT v.ticket_key,v.version_id,v.version_kind,'/seed' AS source_path,'index-summary' AS source_kind,'Index GLPI' AS section,'index' AS section_key,-1 AS row_index,
    v.ticket_url AS source_url,v.observed_at AS source_observed_at,'unknown' AS text_visibility,
    COALESCE(v.ticket_id,'') || chr(10) || COALESCE(v.title,'') || chr(10) || COALESCE(v.category,'') || chr(10) || COALESCE(v.status,'') AS body FROM glpi_pilot_library_knowledge_v1_versions v
  UNION ALL SELECT f.ticket_key,f.version_id,f.version_kind,f.source_path,f.origin,'Index GLPI','index',f.column_index,NULL,NULL,'unknown',COALESCE(f.name || ': ','') || COALESCE(f.value,'') FROM glpi_pilot_library_knowledge_v1_fields f
  UNION ALL SELECT v.ticket_key,v.version_id,v.version_kind,'/detail/title','detail-title','Titre de la fiche GLPI','detail',-1,v.ticket_url,v.read_at,'unknown',v.detail_title FROM glpi_pilot_library_knowledge_v1_versions v WHERE v.has_content=1
  UNION ALL SELECT r.ticket_key,r.version_id,r.version_kind,r.source_path,'section-row',r.section,r.section_key,r.row_index,r.source_url,r.observed_at,r.visibility,r.body FROM glpi_pilot_library_knowledge_v1_rows r
  UNION ALL SELECT i.ticket_key,i.version_id,i.version_kind,i.source_path,'observed-item',i.source_section,i.source_tab_key,i.item_index,i.url,i.observed_at,i.visibility,i.body FROM glpi_pilot_library_knowledge_v1_items i
) x ON x.ticket_key=v.ticket_key AND x.version_id=v.version_id;
