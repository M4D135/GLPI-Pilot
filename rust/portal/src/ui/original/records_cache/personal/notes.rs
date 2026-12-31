use serde_json::{Value, json};

const MAX_UTF16: usize = 20_000;
const MAX_IN: usize = 20_000;

fn utf16_len(s: &str) -> usize {
    s.encode_utf16().count()
}

fn bad<T>() -> Result<T, &'static str> {
    Err("Saisie trop longue ou invalide.")
}

fn check(s: &str) -> Result<(), &'static str> {
    if utf16_len(s) > MAX_IN {
        return bad();
    }
    for c in s.chars() {
        if (c as u32) < 0x20 || (c as u32) == 0x7f {
            return bad();
        }
        if matches!(c as u32, 0x202a..=0x202e | 0x2060..=0x206f | 0x061c | 0xfeff | 0x200b..=0x200f | 0x2028 | 0x2029)
        {
            return bad();
        }
        if c.is_control() {
            return bad();
        }
    }
    Ok(())
}

fn get_str<'a>(v: &'a Value, k: &str) -> Result<&'a str, &'static str> {
    v.get(k).and_then(Value::as_str).ok_or_else(|| {
        if v.get(k).is_some_and(|x| x.is_null()) {
            "Champ manquant."
        } else {
            "Champ invalide."
        }
    })
}

fn spell(v: &Value) -> Result<Value, &'static str> {
    let orig = get_str(v, "value")?;
    check(orig)?;
    if orig.trim().is_empty() || utf16_len(orig) > 256 {
        return bad();
    }
    let mut groups: Vec<Value> = Vec::new();
    let mut cur = String::new();
    let mut n = 0usize;
    let flush = |cur: &mut String, groups: &mut Vec<Value>| {
        if !cur.is_empty() {
            groups.push(Value::String(std::mem::take(cur)));
        }
    };
    for c in orig.chars() {
        let combining = matches!(c as u32, 0x300..=0x36f | 0x1ab0..=0x1aff | 0x1dc0..=0x1dff | 0x20d0..=0x20ff | 0xfe20..=0xfe2f);
        if combining && !cur.is_empty() {
            cur.push(c);
            continue;
        }
        if c.is_alphanumeric() {
            if n >= 3 {
                flush(&mut cur, &mut groups);
                n = 0;
            }
            cur.push(c);
            n += 1;
        } else {
            flush(&mut cur, &mut groups);
            groups.push(Value::String(c.to_string()));
            n = 0;
        }
    }
    flush(&mut cur, &mut groups);
    Ok(json!({"value": orig, "groups": groups}))
}

fn report(v: &Value) -> Result<Value, &'static str> {
    let ticket = v
        .get("ticket")
        .and_then(Value::as_u64)
        .ok_or("Ticket invalide.")?;
    if !(1..=9_007_199_254_740_991).contains(&ticket) {
        return bad();
    }
    let outcome = get_str(v, "outcome")?;
    let owner = get_str(v, "owner")?;
    let next = get_str(v, "next")?;
    check(outcome)?;
    check(owner)?;
    check(next)?;
    let lines = v
        .get("lines")
        .and_then(Value::as_array)
        .ok_or("Lignes invalides.")?;
    let checks = v
        .get("checks")
        .and_then(Value::as_array)
        .ok_or("Vérifications invalides.")?;

    let mut parts: Vec<String> = Vec::new();
    for l in lines {
        let text = get_str(l, "text")?;
        check(text)?;
        if l.get("include")
            .and_then(Value::as_bool)
            .ok_or("Sélection invalide.")?
            && !text.trim().is_empty()
        {
            parts.push(text.trim().to_string());
        }
    }
    for c in checks {
        let q = get_str(c, "question")?;
        let o = get_str(c, "outcome")?;
        check(q)?;
        check(o)?;
        if !o.is_empty() && q.trim().is_empty() {
            return bad();
        }
        match o {
            "tried" => parts.push(format!("Essayé — {}", q.trim())),
            "noEffect" => parts.push(format!("Sans effet — {}", q.trim())),
            "pending" => parts.push(format!("À tester — {}", q.trim())),
            "" => {}
            _ => return bad(),
        }
    }
    let mut pending: Vec<&str> = Vec::new();
    if outcome.trim().is_empty() {
        pending.push("Résultat");
    }
    if owner.trim().is_empty() {
        pending.push("Relais");
    }
    if next.trim().is_empty() {
        pending.push("Prochaine étape");
    }
    if !outcome.trim().is_empty() {
        parts.push(format!("Résultat {}", outcome.trim()));
    }
    if !owner.trim().is_empty() {
        parts.push(format!("Relais {}", owner.trim()));
    }
    if !next.trim().is_empty() {
        parts.push(format!("Prochaine étape {}", next.trim()));
    }
    if parts.is_empty() {
        return Err("Choisissez au moins un élément à inclure.");
    }
    parts.insert(0, format!("Ticket #{ticket}"));
    let text = parts.join("\n");
    if utf16_len(&text) > MAX_UTF16 {
        return bad();
    }

    Ok(json!({"text": text, "ticket": ticket, "pending": pending}))
}

pub(super) fn compose(a: &Value) -> Result<Value, &'static str> {
    if utf16_len(&a.to_string()) > MAX_IN * 4 + 1024 {
        return bad();
    }
    match get_str(a, "action")? {
        "spell" => spell(a),
        "report" => report(a),
        _ => bad(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn spell_groups_and_concat() {
        let r = compose(&json!({"action":"spell","value":"00AZ-003x"})).unwrap();
        assert_eq!(r["value"], "00AZ-003x");
        let gs: Vec<&str> = r["groups"]
            .as_array()
            .unwrap()
            .iter()
            .map(|g| g.as_str().unwrap())
            .collect();
        assert_eq!(gs.join(""), "00AZ-003x");
        assert!(gs.iter().all(|g| !g.chars().any(|c| c.is_alphanumeric())
            || g.chars().filter(|c| c.is_alphanumeric()).count() <= 3));
    }

    #[test]
    fn spell_combining_and_separators() {
        let r = compose(&json!({"action":"spell","value":"e\u{301} AB c"})).unwrap();
        let gs: Vec<&str> = r["groups"]
            .as_array()
            .unwrap()
            .iter()
            .map(|g| g.as_str().unwrap())
            .collect();
        assert_eq!(gs.join(""), "e\u{301} AB c");
        assert_eq!(gs[0], "e\u{301}");
    }

    #[test]
    fn report_only_checked_and_pending() {
        let r = compose(&json!({"action":"report","lines":[{"text":"Son","include":true},{"text":"Cache","include":false}],"checks":[{"question":"Redemarrage","outcome":"tried"},{"question":"Cable","outcome":""}],"outcome":"","owner":"Ada","next":"","ticket":42})).unwrap();
        assert_eq!(r["ticket"], 42);
        assert!(
            r["text"]
                .as_str()
                .unwrap()
                .starts_with("Ticket #42\nSon\nEssayé — Redemarrage")
        );
        assert!(!r["text"].as_str().unwrap().contains("Cache"));
        assert!(r["text"].as_str().unwrap().contains("Son"));
        assert!(r["text"].as_str().unwrap().contains("Redemarrage"));
        assert!(!r["text"].as_str().unwrap().contains(':'));
        assert!(!r["text"].as_str().unwrap().contains(';'));
        assert_eq!(r["pending"], json!(["Résultat", "Prochaine étape"]));
    }

    #[test]
    fn report_rejects_control_and_bad_outcome() {
        assert!(compose(&json!({"action":"report","lines":[],"checks":[],"outcome":"x\ny","owner":"o","next":"n","ticket":1})).is_err());
        assert!(compose(&json!({"action":"report","lines":[],"checks":[{"question":"q","outcome":"done"}],"outcome":"o","owner":"p","next":"n","ticket":1})).is_err());
    }
}
