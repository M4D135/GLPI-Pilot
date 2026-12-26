use std::path::PathBuf;

/// Cargo embeds the build host's absolute path. A transferred Windows test
/// bundle carries the application beside the test executables instead.
pub fn pilot() -> PathBuf {
    let built = PathBuf::from(env!("CARGO_BIN_EXE_glpi-pilot"));
    if built.is_file() {
        return built;
    }
    let mut sibling = std::env::current_exe().unwrap();
    sibling.set_file_name(format!("glpi-pilot{}", std::env::consts::EXE_SUFFIX));
    assert!(sibling.is_file(), "Exécutable de test manquant");
    sibling
}
