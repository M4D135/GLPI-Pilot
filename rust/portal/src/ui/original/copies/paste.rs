//! One-shot read after native confirmation. No listener or history API.
//! CF_HDROP is preferred to Unicode text and is never opened as a URL.
use super::*;
use windows_sys::Win32::{
    System::{
        DataExchange::{
            CloseClipboard, GetClipboardData, GetClipboardSequenceNumber,
            IsClipboardFormatAvailable, OpenClipboard,
        },
        Memory::{GlobalLock, GlobalSize, GlobalUnlock},
    },
    UI::Shell::DragQueryFileW,
};
const TEXT: u32 = 13;
const DROP: u32 = 15;
pub(super) fn sequence() -> u32 {
    // SAFETY: this reads the Windows sequence number only.
    unsafe { GetClipboardSequenceNumber() }
}
struct Open;
impl Drop for Open {
    fn drop(&mut self) {
        // SAFETY: guard is created only on successful OpenClipboard, on this thread.
        unsafe {
            CloseClipboard();
        }
    }
}
fn decode(words: &[u16]) -> Local<Input> {
    let end = words.iter().position(|u| *u == 0).ok_or(BAD_TEXT)?;
    if end > glpi_pilot::copies::LIMIT {
        return Err(BAD_TEXT);
    }
    let text = String::from_utf16(&words[..end]).map_err(|_| BAD_TEXT)?;
    Ok(Input::Text(Zeroizing::new(text)))
}
pub(super) fn read(win: &Window, approved: u32) -> Local<Option<Input>> {
    // SAFETY: the owner window is alive for this call and a successful open is
    // held until every copied path or string has been detached.
    if approved == 0 || unsafe { OpenClipboard(win.hwnd) } == 0 {
        return Err(IO);
    }
    let _guard = Open;
    if sequence() != approved {
        return Err("Le presse-papiers a changé. Recommencez le collage.");
    }
    // SAFETY: GetClipboardData returns a borrowed handle; DROP is probed first.
    if unsafe { IsClipboardFormatAvailable(DROP) } != 0 {
        let data = unsafe { GetClipboardData(DROP) };
        if data.is_null() {
            return Err(IO);
        }
        // SAFETY: MAX asks for the number of paths. The selected path is
        // copied into a writable UTF-16 buffer including its trailing NUL.
        let count = unsafe { DragQueryFileW(data, u32::MAX, std::ptr::null_mut(), 0) };
        if count != 1 {
            return Err("Copiez un seul fichier à la fois.");
        }
        let mut path = vec![0u16; 32768];
        let n = unsafe { DragQueryFileW(data, 0, path.as_mut_ptr(), path.len() as u32) } as usize;
        if n == 0 || n + 1 >= path.len() {
            return Err(IO);
        }
        let path = String::from_utf16(&path[..n]).map_err(|_| IO)?;
        return Ok(Some(Input::File(path.into())));
    }
    // SAFETY: CF_UNICODETEXT is a movable Windows memory block. Keep it
    // locked while reading only the bounded number of allocated code units.
    if unsafe { IsClipboardFormatAvailable(TEXT) } == 0 {
        return Ok(None);
    }
    let data = unsafe { GetClipboardData(TEXT) };
    if data.is_null() {
        return Err(IO);
    }
    let size = unsafe { GlobalSize(data) } / 2;
    if size == 0 {
        return Err(IO);
    }
    let ptr = unsafe { GlobalLock(data) }.cast::<u16>();
    if ptr.is_null() {
        return Err(IO);
    }
    let words = unsafe { std::slice::from_raw_parts(ptr, size.min(glpi_pilot::copies::LIMIT + 1)) };
    let answer = decode(words);
    unsafe {
        GlobalUnlock(data);
    }
    answer.map(Some)
}
#[cfg(test)]
#[test]
fn explicit_paste_reads_only_a_terminated_string() {
    assert!(matches!(decode(&[65,0,66]),Ok(Input::Text(text)) if *text=="A"));
    assert!(decode(&[0xdc00, 0]).is_err());
    assert!(decode(&[65, 66]).is_err());
}
