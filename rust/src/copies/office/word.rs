use super::*;
use std::collections::HashMap;
pub type Paragraphs = (Vec<(String, String)>, bool);
pub fn paragraphs(data: &[u8]) -> Result<Paragraphs> {
    let mut zip = package(data)?;
    let mut parts = vec!["word/document.xml".to_owned()];
    let notes =
        regex::Regex::new(r"^word/(?:header\d+|footer\d+|footnotes|endnotes)\.xml$").unwrap();
    parts.extend(
        zip.file_names()
            .flatten()
            .filter(|n| notes.is_match(n))
            .map(|n| n.into_owned()),
    );
    parts[1..].sort();
    let pictures = zip
        .file_names()
        .flatten()
        .any(|n| n.starts_with("word/media/"));
    let mut result = vec![];
    let mut size = 0;
    for path in parts {
        let prefix = match path.as_str() {
            "word/document.xml" => "",
            "word/footnotes.xml" => "Notes de bas de page · ",
            "word/endnotes.xml" => "Notes de fin · ",
            _ if path.starts_with("word/header") => "En-tête · ",
            _ => "Pied de page · ",
        };
        let xml = part(&mut zip, &path, 32 * MIB)?;
        let doc = document(&xml)?;
        if prefix.is_empty() && !doc.root_element().has_tag_name((W, "document")) {
            return Err(XML);
        }
        let mut cells = HashMap::new();
        for (t, table) in doc
            .descendants()
            .filter(|n| n.has_tag_name((W, "tbl")))
            .enumerate()
        {
            for (r, row) in table
                .children()
                .filter(|n| n.has_tag_name((W, "tr")))
                .enumerate()
            {
                for (i, c) in row
                    .children()
                    .filter(|n| n.has_tag_name((W, "tc")))
                    .enumerate()
                {
                    cells.insert(c.id(), (t + 1, r + 1, i + 1));
                }
            }
        }
        for (i, p) in doc
            .descendants()
            .filter(|n| n.has_tag_name((W, "p")))
            .enumerate()
        {
            let mut s = String::new();
            for node in p.descendants().filter(Node::is_element) {
                if node.ancestors().any(|n| n.has_tag_name((W, "del")))
                    || node.ancestors().find(|n| n.has_tag_name((W, "p"))) != Some(p)
                {
                    continue;
                }
                if node.has_tag_name((W, "t")) {
                    s.push_str(node.text().unwrap_or_default())
                } else if node.has_tag_name((W, "tab")) {
                    s.push('\t')
                } else if node.has_tag_name((W, "br")) || node.has_tag_name((W, "cr")) {
                    s.push('\n')
                }
            }
            let s = s.replace("\r\n", "\n").replace('\r', "\n");
            let body = s.trim();
            if body.is_empty() {
                continue;
            }
            size += body.encode_utf16().count();
            if size > 4_000_000 || result.len() >= 10_000 {
                return Err(TOO_LARGE);
            }
            let number = i + 1;
            let source = if let Some((t, r, c)) = p.ancestors().find_map(|n| cells.get(&n.id())) {
                format!("{prefix}Tableau {t}, ligne {r}, cellule {c} · paragraphe {number}")
            } else {
                format!("{prefix}Paragraphe {number}")
            };
            result.push((source, body.to_owned()));
        }
    }
    if result.is_empty() {
        return Err(EMPTY);
    }
    Ok((result, pictures))
}
