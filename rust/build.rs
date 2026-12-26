use std::env;
use std::fs;
use std::path::Path;

fn collect(dir: &Path, names: &mut Vec<String>) {
    for entry in fs::read_dir(dir).expect("dossier web absent") {
        let entry = entry.unwrap();
        let kind = entry.file_type().unwrap();
        let path = entry.path();
        if kind.is_dir() {
            collect(&path, names);
        } else {
            assert!(kind.is_file(), "ressource spéciale ou lien dans web");
            let name = path
                .strip_prefix("../web")
                .unwrap()
                .to_str()
                .unwrap()
                .replace('\\', "/");
            assert!(
                name.bytes()
                    .all(|b| b.is_ascii_alphanumeric() || b"/-._".contains(&b))
            );
            names.push(name);
        }
    }
}

fn main() {
    println!("cargo:rerun-if-changed=../web");
    let mut names = Vec::new();
    collect(Path::new("../web"), &mut names);
    names.sort();
    let mut generated = String::from("&[\n");
    for name in names {
        generated.push_str(&format!(
            r#"("{name}", include_bytes!(concat!(env!("CARGO_MANIFEST_DIR"), "/../web/{name}")) as &[u8]),"#
        ));
        generated.push('\n');
    }
    generated.push(']');
    fs::write(
        Path::new(&env::var_os("OUT_DIR").unwrap()).join("web.rs"),
        generated,
    )
    .unwrap();
}
