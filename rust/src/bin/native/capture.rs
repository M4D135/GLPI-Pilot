//! Render only the synthetic checks window, even on a non-interactive desktop.
use std::{fs::File, ptr::null_mut};
use windows_sys::Win32::{Foundation::*, Graphics::Gdi::*, UI::WindowsAndMessaging::*};

pub(super) fn save(hwnd: HWND, file: &File) -> Result<(), &'static str> {
    const ERROR: &str = "Rendu de contrôle indisponible.";
    let mut r = RECT::default();
    // SAFETY: this is our own client, painted synchronously on the UI thread.
    // The top-down 32-bit bitmap has exactly four bytes per pixel, no padding.
    let pixels = unsafe {
        if GetClientRect(hwnd, &mut r) == 0 {
            return Err(ERROR);
        }
        if !(1..=8192).contains(&r.right) || !(1..=8192).contains(&r.bottom) {
            return Err(ERROR);
        }
        let mut info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: r.right,
                biHeight: -r.bottom,
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut pixels = vec![0u8; (r.right * r.bottom * 4) as usize];
        let dc = CreateCompatibleDC(null_mut());
        if dc.is_null() {
            return Err(ERROR);
        }
        let mut ptr = null_mut();
        let image = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &mut ptr, null_mut(), 0);
        if image.is_null() {
            DeleteDC(dc);
            return Err(ERROR);
        }
        let old = SelectObject(dc, image);
        if !old.is_null() {
            SendMessageW(hwnd, WM_ERASEBKGND, dc as WPARAM, 0);
            // Ask each native control to paint itself at its actual client
            // position. This excludes the frame supplied by the desktop manager.
            let mut item = GetWindow(hwnd, GW_CHILD);
            while !item.is_null() {
                let mut bounds = RECT::default();
                GetWindowRect(item, &mut bounds);
                let mut origin = POINT {
                    x: bounds.left,
                    y: bounds.top,
                };
                ScreenToClient(hwnd, &mut origin);
                let saved = SaveDC(dc);
                SetViewportOrgEx(dc, origin.x, origin.y, null_mut());
                SendMessageW(
                    item,
                    WM_PRINT,
                    dc as WPARAM,
                    (PRF_NONCLIENT | PRF_CLIENT | PRF_ERASEBKGND) as LPARAM,
                );
                RestoreDC(dc, saved);
                item = GetWindow(item, GW_HWNDNEXT);
            }
            SelectObject(dc, old);
        }
        let lines = GetDIBits(
            dc,
            image,
            0,
            r.bottom as u32,
            pixels.as_mut_ptr().cast(),
            &mut info,
            DIB_RGB_COLORS,
        );
        DeleteObject(image);
        DeleteDC(dc);
        if lines != r.bottom || old.is_null() {
            return Err(ERROR);
        }
        pixels
    };
    let rgb: Vec<u8> = pixels
        .chunks_exact(4)
        .flat_map(|p| [p[2], p[1], p[0]])
        .collect();
    if rgb.chunks_exact(3).all(|p| p == &rgb[..3]) {
        return Err(ERROR);
    }
    let mut encoder = png::Encoder::new(file, r.right as u32, r.bottom as u32);
    encoder.set_color(png::ColorType::Rgb);
    let mut writer = encoder.write_header().map_err(|_| ERROR)?;
    writer.write_image_data(&rgb).map_err(|_| ERROR)?;
    writer.finish().map_err(|_| ERROR)
}
