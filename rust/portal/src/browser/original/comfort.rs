//! Adapt the embedded ticket list, command palette and density styles. Never serve
//! these additions to a remote page or overwrite the shared 6.4 bundle.
use std::sync::OnceLock;

const MENU: &str = "action('Choisir les colonnes',";
const ITEM: &str = "denseMenuAction(action,grid,paint),pendingRepliesAction(action,ctx,revision),";
const DRAW: &str = "positionFrozen();highlight(activeRow);";
const REPACK: &str = "compactRows(grid);watchDraftMarks(ctx,grid,revision);";
const JS: &str = include_str!("comfort/compact.js");
const CSS: &str = include_str!("comfort/compact.css");
const PALETTE: &str = "js/command-palette.js";
const DESK: &str = include_str!("comfort/desk.js");
const COMMANDS: &str = "rank(commands.actions || [], query, 6)";
const AUGMENT: &str = "rank([...deskActions(api,getState,getPageSignal,navigate), ...(commands.actions || [])], query, 6)";
const LIST: &str = "js/pages/records.js";
const STYLE: &str = "css/tickets.css";

pub(super) fn adapt(key: &str, original: &'static [u8]) -> &'static [u8] {
    static TOOLS: OnceLock<Vec<u8>> = OnceLock::new();
    static SCRIPT: OnceLock<Vec<u8>> = OnceLock::new();
    static SHEET: OnceLock<Vec<u8>> = OnceLock::new();
    match key {
        PALETTE => TOOLS.get_or_init(|| {
            let Ok(source) = std::str::from_utf8(original) else {
                return original.to_vec();
            };
            if source.matches(COMMANDS).count() != 1 {
                return original.to_vec();
            }
            let mut s = source.replace(COMMANDS, AUGMENT);
            s.push_str(DESK);
            s.into_bytes()
        }),
        LIST => SCRIPT.get_or_init(|| {
            let Ok(source) = std::str::from_utf8(original) else {
                return original.to_vec();
            };
            if source.matches(MENU).count() != 1 || source.matches(DRAW).count() != 1 {
                return original.to_vec();
            }
            let mut list = source
                .replace(MENU, &format!("{ITEM}{MENU}"))
                .replace(DRAW, &format!("{DRAW}{REPACK}"));
            list.push_str(JS);
            list.into_bytes()
        }),
        STYLE => SHEET.get_or_init(|| [original, CSS.as_bytes()].concat()),
        _ => original,
    }
}

#[cfg(test)]
pub(super) fn check_original(key: &str, original: &[u8], actual: &[u8]) {
    if key == LIST {
        let script = std::str::from_utf8(actual)
            .unwrap()
            .strip_suffix(JS)
            .unwrap();
        assert_eq!(script.matches(ITEM).count(), 1);
        assert_eq!(script.matches(REPACK).count(), 1);
        assert_eq!(
            script.replace(ITEM, "").replace(REPACK, "").as_bytes(),
            original
        );
    } else if key == PALETTE {
        let s = std::str::from_utf8(actual)
            .unwrap()
            .strip_suffix(DESK)
            .unwrap();
        assert_eq!(s.matches(AUGMENT).count(), 1);
        assert_eq!(s.replace(AUGMENT, COMMANDS).as_bytes(), original);
    } else if key == STYLE {
        assert_eq!(actual.strip_suffix(CSS.as_bytes()).unwrap(), original);
    } else {
        assert_eq!(actual, original);
    }
}
