//! Native, offline Win32 map. The embedded asset is parsed as GeoJSON data,
//! never executed. Only explicitly entered reference places are drawn.
use crate::atlas::{Place, Viewport};
use std::{
    cell::RefCell,
    ptr::{null, null_mut},
    sync::LazyLock,
};
use windows_sys::{
    Win32::{Foundation::*, Graphics::Gdi::*, UI::WindowsAndMessaging::*},
    core::w,
};
pub const CLASS: *const u16 = w!("GlpiPilotPlaces");
type Rings = Vec<Vec<[f64; 2]>>;
static LAND: LazyLock<Rings> = LazyLock::new(|| {
    #[derive(serde::Deserialize)]
    struct Geo {
        features: Vec<Feature>,
    }
    #[derive(serde::Deserialize)]
    struct Feature {
        geometry: Geometry,
    }
    #[derive(serde::Deserialize)]
    struct Geometry {
        coordinates: Rings,
    }
    let asset = include_str!("../../../web/vendor/natural-earth/land.js");
    let Some((_, json)) = asset.split_once("export default ") else {
        return vec![];
    };
    serde_json::from_str::<Geo>(json.trim().trim_end_matches(';'))
        .map(|geo| {
            geo.features
                .into_iter()
                .flat_map(|f| f.geometry.coordinates)
                .collect()
        })
        .unwrap_or_default()
});
thread_local! {static POINTS:RefCell<(Vec<Place>,bool)>=const{RefCell::new((Vec::new(),false))};}
pub fn update(hwnd: HWND, points: Vec<Place>, ordered: bool) {
    POINTS.replace((points, ordered));
    unsafe {
        InvalidateRect(hwnd, null(), 1);
        UpdateWindow(hwnd);
    }
}
pub fn register(module: HINSTANCE) -> bool {
    let class = WNDCLASSW {
        lpfnWndProc: Some(canvas),
        hInstance: module,
        lpszClassName: CLASS,
        style: CS_HREDRAW | CS_VREDRAW,
        hCursor: unsafe { LoadCursorW(null_mut(), IDC_ARROW) },
        ..Default::default()
    };
    unsafe { RegisterClassW(&class) != 0 }
}
unsafe extern "system" fn canvas(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    if msg != WM_PAINT {
        return unsafe { DefWindowProcW(hwnd, msg, wp, lp) };
    }
    unsafe {
        let mut paint = PAINTSTRUCT::default();
        let dc = BeginPaint(hwnd, &mut paint);
        let mut r = RECT::default();
        GetClientRect(hwnd, &mut r);
        if !dc.is_null() && r.right > 0 && r.bottom > 0 {
            POINTS.with_borrow(|(places, ordered)| draw(dc, &r, places, *ordered));
        }
        EndPaint(hwnd, &paint);
    }
    0
}
fn draw(dc: HDC, r: &RECT, places: &[Place], ordered: bool) {
    let view = Viewport::fit(places, r.right, r.bottom);
    let point = |lon: f64, lat: f64| {
        let (x, y) = view.pixel(lon, lat);
        POINT { x, y }
    };
    unsafe {
        let saved = SaveDC(dc);
        if saved == 0 {
            return;
        }
        let brush = GetStockObject(DC_BRUSH);
        let pen = GetStockObject(DC_PEN);
        SelectObject(dc, brush);
        SelectObject(dc, pen);
        SetDCBrushColor(dc, 0xF5E9DD);
        FillRect(dc, r, brush);
        SetDCPenColor(dc, 0xAEC4B3);
        SetDCBrushColor(dc, 0xE2EDE8);
        for ring in LAND.iter() {
            let polygon = ring
                .iter()
                .map(|[lon, lat]| point(*lon, *lat))
                .collect::<Vec<_>>();
            if polygon.len() > 2
                && !polygon
                    .windows(2)
                    .any(|s| (s[1].x - s[0].x).abs() > view.wrap() / 2)
            {
                Polygon(dc, polygon.as_ptr(), polygon.len() as i32);
            }
        }
        let coords = places
            .iter()
            .enumerate()
            .filter_map(|(i, p)| Some((i, point(p.lon?, p.lat?))))
            .collect::<Vec<_>>();
        if ordered {
            let route = CreatePen(PS_SOLID, 3, 0xA04819);
            if !route.is_null() {
                let old = SelectObject(dc, route);
                for line in coords.windows(2) {
                    MoveToEx(dc, line[0].1.x, line[0].1.y, null_mut());
                    LineTo(dc, line[1].1.x, line[1].1.y);
                }
                SelectObject(dc, old);
                DeleteObject(route);
            }
        }
        SetBkMode(dc, TRANSPARENT as i32);
        SetDCPenColor(dc, 0x7A3415);
        SetDCBrushColor(dc, 0xA04819);
        SetTextColor(dc, 0xFFFFFF);
        SetTextAlign(dc, TA_CENTER | TA_TOP);
        for (i, p) in coords {
            let n = (i + 1).to_string().encode_utf16().collect::<Vec<_>>();
            let radius = if n.len() < 3 { 13 } else { 22 };
            Ellipse(dc, p.x - radius, p.y - 13, p.x + radius, p.y + 13);
            TextOutW(dc, p.x, p.y - 8, n.as_ptr(), n.len() as i32);
        }
        SetTextAlign(dc, TA_LEFT | TA_TOP);
        SetTextColor(dc, 0x493F24);
        let legend = "Natural Earth • repères déclarés • hors ligne"
            .encode_utf16()
            .collect::<Vec<_>>();
        TextOutW(dc, 8, r.bottom - 25, legend.as_ptr(), legend.len() as i32);
        RestoreDC(dc, saved);
    }
}
#[cfg(test)]
mod tests {
    #[test]
    fn land_is_embedded() {
        assert!(super::LAND.len() > 60)
    }
}
