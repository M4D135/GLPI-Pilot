pub fn decode(b: &[u8], allow_utf32: bool) -> Option<String> {
    if allow_utf32 {
        for (bom, be) in [([255, 254, 0, 0], false), ([0, 0, 254, 255], true)] {
            if let Some(raw) = b.strip_prefix(&bom) {
                if !raw.len().is_multiple_of(4) {
                    return None;
                }
                return raw
                    .chunks_exact(4)
                    .map(|p| {
                        let word = p.try_into().ok()?;
                        char::from_u32(if be {
                            u32::from_be_bytes(word)
                        } else {
                            u32::from_le_bytes(word)
                        })
                    })
                    .collect();
            }
        }
    }
    for (bom, be) in [([255, 254], false), ([254, 255], true)] {
        if let Some(raw) = b.strip_prefix(&bom) {
            if !raw.len().is_multiple_of(2) {
                return None;
            }
            return char::decode_utf16(raw.chunks_exact(2).map(|p| {
                if be {
                    u16::from_be_bytes([p[0], p[1]])
                } else {
                    u16::from_le_bytes([p[0], p[1]])
                }
            }))
            .collect::<std::result::Result<String, _>>()
            .ok();
        }
    }
    std::str::from_utf8(b.strip_prefix(&[239, 187, 191]).unwrap_or(b))
        .ok()
        .map(str::to_owned)
}

pub fn legacy(bytes: &[u8]) -> String {
    let table: Vec<char> = "€\u{81}‚ƒ„…†‡ˆ‰Š‹Œ\u{8d}Ž\u{8f}\u{90}‘’“”•–—˜™š›œ\u{9d}žŸ"
        .chars()
        .collect();
    bytes
        .iter()
        .map(|&b| {
            if (128..160).contains(&b) {
                table[(b - 128) as usize]
            } else {
                char::from(b)
            }
        })
        .collect()
}
