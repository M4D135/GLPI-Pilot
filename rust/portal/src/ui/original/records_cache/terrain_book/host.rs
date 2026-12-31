//! Native commands operate on the same encrypted settings transaction as
//! dashboard.business.*, never on a second or untrusted reference file.
use super::*;

// A legacy retained table only includes its column interpretation. Never
// present a newer live dictionary as if it were the one from that capture.
pub(super) fn observed_cities<'a>(file: Option<&'a LocalFileState>, live: &'a Value) -> &'a Value {
    static EMPTY: LazyLock<Value> =
        LazyLock::new(|| json!({"cities":[],"sites":[],"buildings":[]}));
    match file {
        Some(file) if file.cached => file
            .settings
            .as_ref()
            .and_then(|v| v.get("cities"))
            .filter(|v| v.is_object())
            .unwrap_or(&EMPTY),
        Some(file) => &file.settings(live)["cities"],
        None => &live["cities"],
    }
}

pub(super) fn decode_reference(data: &[u8]) -> Local<List> {
    if data.starts_with(&[255, 254, 0, 0]) || data.starts_with(&[0, 0, 254, 255]) {
        return Err(
            "L’encodage UTF-32 n’est pas pris en charge. Enregistre le CSV en UTF-8 ou UTF-16.",
        );
    }
    if [
        b"PK\x03\x04".as_slice(),
        b"PK\x05\x06",
        b"%PDF-",
        b"GIF8",
        b"MZ",
        b"\xd0\xcf\x11\xe0",
        b"\x89PNG",
        b"\xff\xd8\xff",
        b"\x1f\x8b",
        b"\x7fELF",
    ]
    .iter()
    .any(|sig| data.starts_with(sig))
    {
        return Err("Le téléchargement contient un format binaire ou un document autre qu’un CSV.");
    }
    crate::ui::lists::decode(data).map(|(list, _)| list)
}
pub(super) fn encode_reference(table: &List) -> Local<Vec<u8>> {
    table.export(&(0..table.rows().len()).collect::<Vec<_>>(), "csv")
}

struct Windows<'a> {
    window: &'a Window,
    web: &'a Original,
    id: &'a str,
    profile: Profile,
    epoch: i64,
    check: bool,
    test: bool,
    pilot: &'a mut pilot::Pilot,
    settings: &'a Value,
    accepted: Option<Value>,
}
impl Windows<'_> {
    fn sheet_path(&self, ext: &str, day: &str) -> Local<Option<std::path::PathBuf>> {
        self.guard()?;
        if self.check || self.test {
            return Ok(None);
        }
        let filter = match ext {
            "ics" => "Calendrier ICS\0*.ics\0",
            "html" => "Briefing HTML\0*.html\0",
            _ => return Err(FAILED),
        };
        let path = match files::dialog(
            self.window,
            Some(ext),
            &format!("GLPI-Tournee-{day}.{ext}"),
            filter,
        ) {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(None),
            Err(e) => return Err(e),
        };
        self.guard()?;
        let name = path.to_str().ok_or(team::IO)?;
        metrics::file_path(name, ext)?;
        if !self.web.confirming(self.id,||self.window.confirm(&format!("Créer un nouveau fichier en clair avec les tickets et les consignes de cette tournée ?\n{name}"))){return Ok(None)}
        self.guard()?;
        Ok(Some(path))
    }
    fn export_cities(&self, table: List) -> Local<Value> {
        self.guard()?;
        let cancel = || json!({"cancelled":true});
        if self.check {
            return Ok(cancel());
        }
        let path = match files::dialog(
            self.window,
            Some("xlsx"),
            "GLPI-Tournee-villes.xlsx",
            "Classeur Excel\0*.xlsx\0CSV\0*.csv\0",
        ) {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(cancel()),
            Err(e) => return Err(e),
        };
        self.guard()?;
        let name = path.to_str().ok_or(team::IO)?;
        let ext = tours::grouping::extension(&path)?;
        let target = metrics::file_path(name, ext)?;
        let n = table.rows().len();
        if !self.web.confirming(self.id, || {
            self.window.confirm(&format!(
                "Créer un nouveau fichier en clair avec {n} lignes de la tournée ?\n{name}"
            ))
        }) {
            return Ok(cancel());
        }
        self.guard()?;
        let bytes = tours::grouping::encode(&table, ext)?;
        team::write_checked(target, &bytes, false, || self.guard())?;
        Ok(json!({"path":name,"rows":n}))
    }
    fn guard(&self) -> Local<()> {
        if self.profile.active() == Role::User
            || policy::profile() != self.profile
            || policy::generation() != self.epoch
            || policy::blocked()
            || self.web.local_source().is_none()
        {
            Err(PROFILE)
        } else {
            Ok(())
        }
    }
}
impl LocalIo for Windows<'_> {
    fn select(&mut self) -> Local<Option<(String, List)>> {
        self.guard()?;
        if self.check {
            return Ok(None);
        }
        let path = match files::dialog(self.window, None, "", "CSV\0*.csv\0") {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(None),
            Err(e) => return Err(e),
        };
        self.guard()?;
        let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "csv")?;
        let name = path
            .file_name()
            .and_then(|n| n.to_str())
            .ok_or(team::IO)?
            .to_owned();
        let data = team::read(path, 8 * 1024 * 1024 + 1)?;
        if data.len() > 8 * 1024 * 1024 {
            return Err("Le référentiel CSV dépasse 8 Mio.");
        }
        let table = decode_reference(&data)?;
        self.guard()?;
        Ok(Some((name, table)))
    }
    fn export(&mut self, table: List) -> Local<Value> {
        self.guard()?;
        let n = table.rows().len();
        let bytes = encode_reference(&table)?;
        let cancel = || json!({"cancelled":true});
        if self.check {
            return Ok(cancel());
        }
        let path = match files::dialog(
            self.window,
            Some("csv"),
            "GLPI-Referentiel-villes-sites.csv",
            "CSV\0*.csv\0",
        ) {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(cancel()),
            Err(e) => return Err(e),
        };
        self.guard()?;
        let name = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(name, "csv")?;
        if !self.web.confirming(self.id, || {
            self.window.confirm(&format!(
                "Créer un nouveau fichier en clair avec {n} entrées du référentiel ?\n{name}"
            ))
        }) {
            return Ok(cancel());
        }
        team::write_checked(target, &bytes, false, || self.guard())?;
        Ok(json!({"path":name,"rows":n}))
    }
    fn commit(&mut self, cities: &Value) -> Local<()> {
        self.guard()?;
        let mut next = self.settings.clone();
        next["cities"] = cities.clone();
        if !self.test {
            let base = work::local(self.check)?;
            team::make_local(&base)?;
            let _guard = team::exclusive(&base.join("terrain-reference.lock"))?;
            self.guard()?;
            self.pilot.save(&next, self.profile.active())?;
        }
        self.accepted = Some(next);
        Ok(())
    }
}
impl LocalFileState {
    pub(super) fn project_terrain(&mut self, table: List) {
        self.terrain_width.get_or_insert(self.table.headers.len());
        self.table = table;
        self.instance = None;
        self.overview = None;
        self.boards = Default::default();
    }
}
impl Host {
    pub(in crate::ui::original) fn terrain_reference(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        self.terrain_step(win, web, id, op, a, None)
    }
    fn terrain_step(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
        approval: Option<(i64, tours::Permit)>,
    ) -> Local<Value> {
        let epoch = policy::generation();
        if approval
            .as_ref()
            .is_some_and(|(issued, _)| *issued != epoch)
        {
            return Err(PROFILE);
        }
        let role = self.profile.active();
        if role == Role::User {
            return Err(personal::DENIED);
        }
        if self.demo.is_some()
            || self.change
            || self.archives.busy()
            || self.journal.active()
            || self.relais_live.busy()
        {
            return Err(PROFILE);
        }
        self.check_live_grid(web)?;
        let tours = op.starts_with("terrain.tours.");
        let search = if matches!(op, "terrain.tours.list" | "terrain.tours.createFromSearch") {
            self.calendar_search_rows(a)?
        } else {
            None
        };
        let file = self.records_cache.file.as_ref();
        let test = self.records_cache.testing();
        let effective = file.map_or(&self.settings.value, |f| f.settings(&self.settings.value));
        let base = if test {
            effective
        } else {
            &self.settings.value
        };
        let historical = file.is_some_and(|f| f.cached);
        let ctx = Context {
            role,
            revision: self.revision,
            saved: &base["cities"],
            effective: observed_cities(file, &self.settings.value),
            file,
            historical,
        };
        let correction = op.starts_with("terrain.review.") || op.starts_with("terrain.correction.");
        let key = if correction || tours {
            overrides::source(&self.current())
        } else {
            String::new()
        };
        let root = if (correction || tours) && !test {
            Some(work::local(self.check)?)
        } else {
            None
        };
        let mut io = Windows {
            window: win,
            web,
            id,
            profile: self.profile,
            epoch: policy::generation(),
            check: self.check,
            test,
            pilot: &mut self.pilot,
            settings: base,
            accepted: None,
        };
        io.guard()?;
        let book = if test {
            let stamp = &file.ok_or(PROFILE)?.loaded_at;
            let exercise = &mut self.terrain_book.exercise;
            if exercise.as_ref().is_none_or(|(id, _)| id != stamp) {
                *exercise = Some((stamp.clone(), Box::default()));
            }
            exercise.as_mut().ok_or(PROFILE)?.1.as_mut()
        } else {
            self.terrain_book.exercise = None;
            &mut self.terrain_book
        };
        if tours {
            let prefs = if !test
                && matches!(
                    op,
                    "terrain.tours.save"
                        | "terrain.tours.calculate"
                        | "terrain.tours.stops"
                        | "terrain.tours.capacity"
                        | "terrain.tours.allocate"
                        | "terrain.tours.transition"
                        | "terrain.tours.delay"
                        | "terrain.tours.compare"
                ) {
                Some(
                    people::active_store(base, self.check, role)?
                        .dispatch(role, &technicians::key())?,
                )
            } else {
                None
            };
            let access = tours::Access {
                prefs: if test {
                    file.and_then(|f| f.simulated_technicians.as_ref())
                } else {
                    prefs.as_ref()
                },
                source: &key,
                root: root.as_deref(),
                search: search.as_ref(),
            };
            if matches!(op, "terrain.tours.route" | "terrain.tours.weather") {
                return book.provider(
                    &ctx,
                    access,
                    (id, op),
                    a,
                    || io.guard(),
                    |message| !io.test && !io.check && web.confirming(id, || win.confirm(message)),
                );
            }
            if matches!(op, "terrain.tours.export" | "terrain.tours.departure") {
                return book.briefing(
                    &ctx,
                    access,
                    op,
                    a,
                    || io.guard(),
                    |ext, day| io.sheet_path(ext, day),
                );
            }
            if op.starts_with("terrain.tours.projection") {
                return book.group(
                    &ctx,
                    access,
                    op,
                    a,
                    || io.guard(),
                    |table| io.export_cities(table),
                );
            }
            let mut response = match approval {
                Some((_, permit)) => {
                    book.tour_checked(&ctx, access, op, a, || io.guard(), Some(permit))?
                }
                None => book.tour(&ctx, access, op, a, || io.guard())?,
            };
            if let Some(permit) = response.permit(a, |proposal| self.tour_alerts(web, proposal))? {
                return self.terrain_step(win, web, id, op, a, Some((epoch, permit)));
            }
            response.review(|proposal| self.tour_alerts(web, proposal))?;
            if let Some(changed) = response.changed {
                event(web, "tours.changed", changed).map_err(|_| FAILED)?;
            }
            return Ok(response.value);
        }
        if op.starts_with("terrain.services.") {
            let store = if test {
                None
            } else {
                Some(people::active_store(base, self.check, role)?)
            };
            return book.services(role, store.as_ref(), op, a, || io.guard());
        }
        if correction {
            let answer = book.decision(
                &ctx,
                op,
                a,
                &key,
                root.as_deref(),
                (team::guid, || io.guard()),
            )?;
            if let Some(table) = answer.projected {
                let file = self.records_cache.file.as_mut().ok_or(PROFILE)?;
                file.project_terrain(table);
                self.revision = answer.next;
                self.remap_grid();
                self.feedback = None;
                self.proposed = None;
                self.memory_review = None;
                event(web, "session.changed", self.current()).map_err(|_| FAILED)?;
            }
            return Ok(answer.value);
        }
        let answer = book.request(&ctx, op, a, &mut io)?;
        io.guard()?;
        if let Some(next) = io.accepted {
            let previous = self.current();
            if !test {
                self.settings.value = next.clone();
            }
            if let Some(file) = self.records_cache.file.as_mut()
                && !historical
            {
                if test {
                    file.set_settings(next)
                } else if let Some(settings) = &mut file.settings {
                    settings["cities"] = next["cities"].clone();
                }
                if let Some(table) = answer.projected {
                    file.project_terrain(table);
                }
            }
            self.revision = answer.next;
            self.remap_grid();
            self.feedback = None;
            self.proposed = None;
            self.memory_review = None;
            let interim = self.revision - u64::from(ctx_current(&answer.value));
            for (i, name) in answer.events.iter().enumerate() {
                let data = match (*name, i) {
                    ("session.changed", 0) => {
                        let mut session = previous.clone();
                        session["revision"] = json!(interim);
                        session
                    }
                    ("session.changed", _) => self.current(),
                    ("settings.changed", _) => {
                        let v = if test {
                            self.records_cache
                                .file
                                .as_ref()
                                .ok_or(PROFILE)?
                                .settings(&self.settings.value)
                        } else {
                            &self.settings.value
                        };
                        json!({"revision":interim,"settings":v})
                    }
                    _ => json!({"revision":self.revision}),
                };
                event(web, name, data).map_err(|_| FAILED)?;
            }
        }
        Ok(answer.value)
    }
}
fn ctx_current(value: &Value) -> bool {
    value["observationKind"] == "current"
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn legacy_cache_never_links_to_live_places() {
        let live = json!({"cities":{"cities":[{"name":"Courante"}]}});
        let mut f = LocalFileState::new(
            "Cache".into(),
            List::from_snapshot(vec!["ID".into()], vec![vec!["1".into()]]).unwrap(),
            false,
        );
        f.cached = true;
        assert_eq!(observed_cities(Some(&f), &live)["cities"], json!([]));
        f.settings = Some(json!({"cities":{"cities":[{"name":"Conservée"}]}}));
        assert_eq!(
            observed_cities(Some(&f), &live)["cities"][0]["name"],
            "Conservée"
        );
    }
}
