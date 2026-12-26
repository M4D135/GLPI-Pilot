//! Presentational functions shared by native Rust tests and the WebAssembly preview.
pub mod words;

#[cfg(target_arch = "wasm32")]
mod wasm {
    use super::words;
    use std::cell::RefCell;

    // One instance per document, no imports, no callbacks. JS borrows the input only
    // until the next call. Rust always owns both allocation and length.
    thread_local! {
        static BUFFER: RefCell<Vec<u16>> = const { RefCell::new(Vec::new()) };
    }

    #[unsafe(no_mangle)]
    pub extern "C" fn reserve_text(units: usize) -> *mut u16 {
        BUFFER.with_borrow_mut(|text| {
            text.resize(units, 0);
            text.as_mut_ptr()
        })
    }

    #[unsafe(no_mangle)]
    pub extern "C" fn text_len() -> usize {
        BUFFER.with_borrow(Vec::len)
    }

    fn result(render: impl FnOnce(&[u16]) -> Vec<u16>) -> *const u16 {
        BUFFER.with_borrow_mut(|text| {
            *text = render(text);
            text.as_ptr()
        })
    }

    #[unsafe(no_mangle)]
    pub extern "C" fn spaced() -> *const u16 {
        result(words::spaced)
    }

    #[unsafe(no_mangle)]
    pub extern "C" fn stepped() -> *const u16 {
        result(words::stepped)
    }

    #[unsafe(no_mangle)]
    pub extern "C" fn work_line(read: u32, known: bool, kept: u32, removed: u32) -> *const u16 {
        result(|_| {
            words::work_line(read, known.then_some(kept), removed)
                .encode_utf16()
                .collect()
        })
    }

    #[unsafe(no_mangle)]
    pub extern "C" fn seconds(ms: f64) -> *const u16 {
        result(|_| words::seconds(ms).encode_utf16().collect())
    }
}
