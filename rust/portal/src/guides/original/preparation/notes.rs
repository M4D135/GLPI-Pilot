//! RelaisRagPreparation. The model may suggest a sentence, but only
//! material linked to an exact, local passage is retained.
use super::*;
const INVALID: &str = "Le modèle n’a pas rendu une analyse lisible. Les passages originaux restent disponibles ; la préparation peut être reprise.";
const NO_QUOTE: &str = "Le modèle a proposé une information sans extrait vérifiable. Les passages originaux restent disponibles.";
const END: &str = "\n\nLa synthèse affichée a atteint sa limite de taille. Tous les passages originaux restent conservés et recherchables.";

fn units(s: &str) -> usize {
    s.encode_utf16().count()
}
pub(in crate::guides) fn clip(s: &str, max: usize) -> &str {
    let mut n = 0;
    for (i, c) in s.char_indices() {
        n += c.len_utf16();
        if n > max {
            return &s[..i];
        }
    }
    s
}
pub(in crate::guides) fn next(parts: &[Part]) -> &[Part] {
    let mut used = 0;
    for (i, part) in parts.iter().enumerate() {
        used += units(&part.text);
        if i > 0 && (i >= 6 || used > 2500) {
            return &parts[..i];
        }
    }
    parts
}
pub(in crate::guides) fn append(old: &str, additional: &str) -> (String, bool) {
    if old.ends_with(END) {
        return (old.into(), true);
    }
    let combined = match (old, additional) {
        ("", s) | (s, "") => s.to_owned(),
        (a, b) => format!("{a}\n\n{b}"),
    };
    if units(&combined) > 60000 {
        (
            format!("{}{END}", clip(&combined, 60000 - units(END))),
            true,
        )
    } else {
        (combined, false)
    }
}
fn normalized(s: &str) -> (String, Vec<(usize, usize)>) {
    let mut clean = String::new();
    let mut spans: Vec<(usize, usize)> = vec![];
    let mut space = false;
    for (i, c) in s.char_indices() {
        let end = i + c.len_utf8();
        let symbol = if c.is_whitespace() {
            if clean.is_empty() {
                continue;
            }
            if space {
                spans.last_mut().unwrap().1 = end;
                continue;
            }
            space = true;
            ' '
        } else {
            space = false;
            if c == '’' { '\'' } else { c }
        };
        clean.push(symbol);
        spans.extend(std::iter::repeat_n((i, end), symbol.len_utf8()));
    }
    if space {
        clean.pop();
        spans.pop();
    }
    (clean, spans)
}
fn original<'a>(source: &'a str, quote: &str) -> Option<&'a str> {
    if let Some(at) = source.find(quote) {
        return Some(&source[at..at + quote.len()]);
    }
    let (needle, _) = normalized(quote);
    if needle.is_empty() {
        return None;
    }
    let (text, map) = normalized(source);
    let at = text.find(&needle)?;
    Some(&source[map[at].0..map[at + needle.len() - 1].1])
}
fn depth(value: &Value, remaining: usize) -> bool {
    match value {
        Value::Array(a) => remaining > 0 && a.iter().all(|v| depth(v, remaining - 1)),
        Value::Object(a) => remaining > 0 && a.values().all(|v| depth(v, remaining - 1)),
        _ => true,
    }
}
pub(in crate::guides) fn parse(
    text: &str,
    id: &str,
    offset: usize,
    parts: &[Part],
) -> Result<String> {
    if units(text) > 24000 {
        return Err(
            "L’analyse du modèle est trop longue ; les passages originaux restent conservés.",
        );
    }
    let mut body = text.trim();
    if body.starts_with("```")
        && body.ends_with("```")
        && let Some((_, inside)) = body.split_once('\n')
    {
        body = inside.strip_suffix("```").ok_or(INVALID)?.trim();
    }
    let obj: Value = serde_json::from_str(body).map_err(|_| INVALID)?;
    if !depth(&obj, 8) {
        return Err(INVALID);
    }
    let list = obj["informations"]
        .as_array()
        .filter(|v| v.len() <= 30)
        .ok_or(INVALID)?;
    let mut lines = Vec::new();
    let mut seen = BTreeSet::new();
    for row in list {
        let text = |key: &str, n: usize| {
            row[key]
                .as_str()
                .filter(|s| !s.contains('\0') && units(s) <= n)
                .map(str::trim)
                .ok_or(INVALID)
        };
        let reference = text("passage", 80)?;
        let quote = text("extrait", 600)?;
        let description = text("information", 1000)?;
        let source = parts
            .iter()
            .enumerate()
            .find(|(i, _)| reference == passage_id(id, offset + *i + 1))
            .map(|(_, p)| p)
            .ok_or(NO_QUOTE)?;
        if units(quote) < 4 || description.is_empty() {
            return Err(NO_QUOTE);
        }
        let slice = original(&source.text, quote).ok_or(NO_QUOTE)?;
        if seen.insert((reference, slice)) {
            lines.push(format!(
                "{}\r\n{description}\r\nExtrait : « {slice} »",
                source.source
            ));
        }
    }
    Ok(lines.join("\r\n\r\n").trim().into())
}

pub(in crate::guides) fn analyze(
    engine: &dyn Engine,
    g: &Guide,
    offset: usize,
    parts: &[Part],
    stop: &dyn Fn() -> bool,
) -> Result<String> {
    let passages = parts
        .iter()
        .enumerate()
        .map(|(i, p)| {
            json!({
                "id":passage_id(&g.id,offset+i+1),"emplacement":p.source,"texte":p.text
            })
        })
        .collect::<Vec<_>>();
    let payload = json!({"document":g.name,"passages":passages})
        .to_string()
        .replace('<', "\\u003c")
        .replace('>', "\\u003e");
    let run = |insist| {
        if stop() {
            return Err(STALE);
        }
        let response = engine.write(&payload, insist, stop)?;
        if stop() {
            return Err(STALE);
        }
        parse(&response, &g.id, offset, parts)
    };
    let notes = run(false)?;
    if !notes.is_empty()
        || parts
            .iter()
            .map(|p| content_words(&p.text).len())
            .sum::<usize>()
            < 8
    {
        return Ok(notes);
    }
    match run(true) {
        Err(_) if !stop() => Ok(String::new()),
        other => other,
    }
}
