use super::*;

struct Directory(PathBuf);
impl Drop for Directory {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
#[test]
fn calendar_clashes_folder_replays_group_receipt_and_settles_all_members_once() {
    let tmp =
        Directory(std::env::temp_dir().join(format!("glpi-calendar-batch-{}", guid().unwrap())));
    fs::create_dir(&tmp.0).unwrap();
    let mut local = Cache::default();
    local.exchange(&tmp.0, true, false, || Role::Admin).unwrap();
    let folder = tmp.0.join(ROOT).join("team");
    for line in include_str!("../../../tests/calendar.ndjson").lines() {
        let entry: Entry = serde_json::from_str(line).unwrap();
        write(
            &folder.join(format!("{:020}.json", entry.sequence)),
            line.as_bytes(),
            false,
        )
        .unwrap();
        let checkpoint = Head {
            format: 1,
            domain: "team".into(),
            count: entry.sequence,
            hash: entry.hash,
        };
        write(
            &folder.join("head.json"),
            &wire(&checkpoint, false).unwrap(),
            true,
        )
        .unwrap();
    }
    let tech = || Role::Tech;
    local.exchange(&tmp.0, false, false, tech).unwrap();
    let mut remote = Cache::default();
    remote.exchange(&tmp.0, false, false, tech).unwrap();
    assert_eq!(local.calendar_group_count(), 1);
    let g = local.clashes.groups.values().next().unwrap().clone();
    assert!(g.members.len() > 1);
    assert_eq!(local.resolve(&g.members[0].item_id, false), Err(GROUPED));
    let mut updates = g.latest(&local).unwrap();
    for row in &mut updates {
        row.pending = true;
        row.revision += 1;
    }
    assert!(
        local
            .queue_resolution(&g.id, vec![updates[0].clone()])
            .is_err()
    );
    assert_eq!(
        local.stage(updates[0].clone().appointment_change().unwrap()),
        Err(GROUPED)
    );
    assert!(local.pending.is_empty());
    local.queue_resolution(&g.id, updates).unwrap();
    let (batches, covered) = local.resolutions().unwrap();
    assert_eq!(covered.len(), g.members.len());
    assert_eq!(batches.len(), 1);
    let original = local.count;
    {
        let mut replica = Replica::open(&tmp.0, false, &local).unwrap();
        assert!(!replica.append_calendar_batch(batches[0].clone()).unwrap());
        // The confirmation is lost before the local queue is advanced.
    }
    let bytes = crate::workspace::sealed(&local).unwrap();
    let mut local: Cache = crate::workspace::unseal(&bytes).unwrap();
    local.exchange(&tmp.0, false, true, tech).unwrap();
    assert_eq!(local.count, original + 1);
    assert!(local.pending.is_empty());
    assert!(local.resolutions().unwrap().0.is_empty());
    assert_eq!(local.calendar_group_count(), 0);
    remote.exchange(&tmp.0, false, false, tech).unwrap();
    assert_eq!(remote.calendar_group_count(), 0);
    assert!(remote.clashes.groups[&g.id].resolved);
    for m in g.members {
        assert_eq!(
            local.items[&m.item_id].central_revision,
            remote.items[&m.item_id].central_revision
        );
        assert!(local.items[&m.item_id].central_revision > m.current.central_revision);
    }
}
