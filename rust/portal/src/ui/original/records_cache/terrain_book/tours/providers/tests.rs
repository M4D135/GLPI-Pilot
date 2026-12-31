use super::*;
struct Sample {
    queries: Vec<String>,
    response: Value,
}
impl Get for Sample {
    fn get(&mut self, url: &str, max: usize) -> Local<Vec<u8>> {
        assert_eq!(max, 2 * 1024 * 1024);
        self.queries.push(url.into());
        Ok(self.response.to_string().into_bytes())
    }
}
#[test]
fn no_network_until_approved_then_only_coordinates_profile_and_days() {
    let mut data: Value = serde_json::from_str(include_str!(
        "../../../../../../../../parity/tourproviders-session.json"
    ))
    .unwrap();
    let mut file = super::super::super::tests::source(&data["sources"][0]);
    file.loaded_at = s(&data["sources"][0], "extractedAt").into();
    for (i, c) in data["cities"]["cities"]
        .as_array_mut()
        .unwrap()
        .iter_mut()
        .enumerate()
    {
        c["latitude"] = json!(45 + i);
        c["longitude"] = json!(3 + i);
    }
    let ctx = Context {
        role: Role::Tech,
        revision: 1,
        saved: &data["cities"],
        effective: &data["cities"],
        file: Some(&file),
        historical: false,
    };
    let home = "https://terrain.invalid/glpi";
    let src = Source::read(&ctx, home, &overrides::empty()).unwrap();
    let mut t = document::create(
        &ctx,
        &src,
        home,
        &[0, 1],
        &json!({"date":"2026-03-26","name":"Secret entretien","technician":"Test Un"}),
        &team::stamp(),
    )
    .unwrap();
    t["start"] = json!({"label":"Maison","latitude":43,"longitude":2});
    let api = "https://visites.invalid/api/";
    let args = json!({"consent":true,"consentEndpoint":api,"settings":{"routingEndpoint":api,"weatherEndpoint":api}});
    let prepare_call = |routing| prepare(&t, &ctx, &src, &args, routing).unwrap();
    let cases: Value = serde_json::from_str(include_str!(
        "../../../../../../../../parity/tourresponses-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&cases, "calls").unwrap().len(), 8);
    for case in rows(&cases, "calls").unwrap() {
        struct Replay<'a>(&'a str, Vec<String>);
        impl Get for Replay<'_> {
            fn get(&mut self, raw: &str, _: usize) -> Local<Vec<u8>> {
                self.1.push(raw.to_string());
                Ok(self.0.as_bytes().to_vec())
            }
        }
        let routing = case["route"] == true;
        let mut replay = Replay(s(case, "body"), Vec::new());
        let reply = execute(prepare_call(routing), true, api, &mut replay, || Ok(()));
        assert_eq!(json!(replay.1), case["uris"]);
        if let Err(message) = reply {
            assert_eq!(message, case["error"]);
            continue;
        }
        assert_eq!("", case["error"]);
        let mut values = reply.unwrap()[if routing { "roadLegs" } else { "weather" }].clone();
        for row in values.as_array_mut().unwrap() {
            chrono::DateTime::parse_from_rfc3339(s(row, "retrievedAt")).unwrap();
            row["retrievedAt"] = json!("<time>");
            for k in ["fromStop", "toStop", "stopId"] {
                if let Some(id) = row[k].as_str().filter(|v| *v != "start") {
                    let pos = rows(&t, "stops")
                        .unwrap()
                        .iter()
                        .position(|v| v["id"] == id)
                        .unwrap();
                    row[k] = json!(format!("stop-{pos}"));
                }
            }
            for n in row.as_object_mut().unwrap().values_mut() {
                if let Some(d) = n.as_f64().filter(|d| d.fract() == 0.0) {
                    *n = json!(d as i64);
                }
            }
        }
        assert_eq!(values, case["result"]);
    }
    let legs = json!([{"distance":12500,"duration":600},{"distance":3200,"duration":120}]);
    let mut client = Sample {
        queries: Vec::new(),
        response: json!({"code":"Ok","routes":[{"legs":legs}]}),
    };
    assert!(execute(prepare_call(true), false, api, &mut client, || Ok(())).is_err());
    assert_eq!(
        execute(
            prepare_call(true),
            true,
            "https://other.invalid/",
            &mut client,
            || Ok(())
        ),
        Err(ENDPOINT_CHANGED)
    );
    assert_eq!(
        execute(prepare_call(true), true, api, &mut client, || Err(PROFILE)),
        Err(PROFILE)
    );
    assert!(client.queries.is_empty());
    let routed = execute(prepare_call(true), true, api, &mut client, || Ok(())).unwrap();
    assert_eq!(
        client.queries,
        [
            "https://visites.invalid/api/route/v1/driving/2,43;3,45;4,46?overview=false&steps=false&alternatives=false"
        ]
    );
    assert_eq!(routed["roadLegs"][0]["distanceKm"], 12.5);
    assert_eq!(routed["roadLegs"][1]["durationMinutes"], 2.0);
    assert!(t["roadLegs"].as_array().unwrap().is_empty());
    client.response["routes"][0]["legs"][0]["distance"] = json!(-1);
    assert_eq!(
        execute(prepare_call(true), true, api, &mut client, || Ok(())),
        Err(LEG_INVALID)
    );
    client.response = json!({"daily":{"time":["2026-03-26"],"weather_code":[3],"temperature_2m_min":[-1.0],"precipitation_probability_max":[20]}});
    let result = execute(prepare_call(false), true, api, &mut client, || Ok(())).unwrap();
    assert_eq!(client.queries.len(), 4);
    assert_eq!(rows(&result, "weather").unwrap().len(), 2);
    assert_eq!(result["weather"][1]["weatherCode"], 3);
    for url in &client.queries[2..] {
        assert!(url.starts_with("https://visites.invalid/api?latitude="));
        assert!(url.contains("&start_date=2026-03-26&end_date=2026-03-26"));
        assert!(
            !["Maison", "Secret", "Test", "Alpha", "Beta", "ticket"]
                .iter()
                .any(|k| url.contains(k))
        );
    }
    client.response["daily"]["time"] = json!(["2026-03-27"]);
    assert_eq!(
        execute(prepare_call(false), true, api, &mut client, || Ok(())),
        Err(DATE_MISMATCH)
    );
    assert_eq!(client.queries.len(), 5);
}
