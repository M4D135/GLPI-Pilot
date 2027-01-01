// Common 24-unit desktop pictograms. Only static path data enters the local
// module. GLPI-specific symbols and the product logo stay in the 6.4 bundle.
macro_rules! pictograms {
    ($($name:ident => $path:literal),+ $(,)?) => {
        concat!("\nObject.assign(icons,{",$(stringify!($name),":'",$path,"',",)+ "});\n")
    };
}

pub(super) const DESKTOP: &str = pictograms!(
    // Window actions are distinct, including on an icon-only tab.
    copy => "M9 9H21V21H9ZM15 5V3H3V15H5",
    external => "M14 3H21V10M21 3L11 13M10 5H4V20H19V14",
    panel => "M3 4H21V20H3ZM9 4V20M16 9L13 12 16 15",
    down => "M6 9l6 6 6-6",
    right => "M9 6l6 6-6 6",
    star => "M12 3.5l2.6 5.4 5.9.8-4.3 4.1 1.1 5.9-5.3-2.9-5.3 2.9 1.1-5.9-4.3-4.1 5.9-.8Z",
    plus => "M12 4v16M4 12h16",
    close => "M5 5l14 14M5 19 19 5",
    arrow => "M3 12h18M15 6l6 6-6 6",
    list => "M4 5h1M4 12h1M4 19h1M9 5h12M9 12h12M9 19h12",
    log => "M6 3h9l5 5v13H6zM15 3v5h5M10 12h6M10 16h6",
    clipboard => "M9 5H5v16h14V5h-4M9 3h6v4H9zM9 12h6M9 16h6",
    tools => "M3 7h18q1 0 1 2v10q0 1-1 1H3q-1 0-1-1V9q0-2 1-2zM8 7V4h8v3M2 12h20M8 11v3M16 11v3",
    menu => "M3 4h18v16H3zM3 9h18M9 9v11M12 13h6M12 16h4",
    monitor => "M4 3h16q2 0 2 2v10q0 2-2 2H4q-2 0-2-2V5q0-2 2-2zM12 17v4M8 21h8",
    refresh => "M20 5v5h-5M4 19v-5h5M20 10a8.3 8.3 0 0 0-15-3M4 14a8.3 8.3 0 0 0 15 3",
    search => "M14 14l7 7M16 10a6 6 0 1 1-12 0 6 6 0 1 1 12 0z",
    upload => "M4 16V20H20V16M12 15V3M7 8L12 3 17 8",
    funnel => "M4 5H20L14 12.5V19L10 17V12.5Z",
    download => "M4 16v4h16v-4M12 3v12M7 10l5 5 5-5",
    folder => "M2 7V5q0-1 2-1h5l2 3h9q2 0 2 2v9q0 2-2 2H4q-2 0-2-2zM2 9h20",
    settings => "M3 6h6M13 6h8M11 4a2 2 0 1 0 0 4 2 2 0 1 0 0-4zM3 12h11M18 12h3M16 10a2 2 0 1 0 0 4 2 2 0 1 0 0-4zM3 18h3M10 18h11M8 16a2 2 0 1 0 0 4 2 2 0 1 0 0-4z",
    bell => "M6 10a6 6 0 0 1 12 0v4l2 3H4l2-3zM10 20a2.2 2.2 0 0 0 4 0",
    shield => "M12 2l9 4Q21 17 12 22Q3 17 3 6zM8 12l3 3 5-6",
    info => "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0ZM12 11v5M12 7.5h.1",
);
