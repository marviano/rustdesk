// RustDesk Remote ships its own out-of-the-box defaults: a session is tuned
// for the least data and the fastest reaction, and its toolbar starts out of
// the way. These only seed the DEFAULT_* maps, which sit below the stored
// config, so anything the user or a custom.txt has chosen still wins.

use base::config::keys::*;
use hbb_common::config;
use std::{collections::HashMap, sync::RwLock};

fn seed(map: &RwLock<HashMap<String, String>>, pairs: &[(&str, &str)]) {
    let Ok(mut m) = map.write() else {
        return;
    };
    for (k, v) in pairs {
        m.entry(k.to_string()).or_insert_with(|| v.to_string());
    }
}

pub fn apply() {
    seed(
        &config::DEFAULT_DISPLAY_SETTINGS,
        &[
            // RustDesk's lowest-bitrate preset, shown as "Optimize reaction time".
            (OPTION_IMAGE_QUALITY, "low"),
            // Fit the remote screen to the tab instead of scrolling a 1:1 view.
            (OPTION_VIEW_STYLE, "adaptive"),
            // Audio is pure bandwidth on the machines this build controls.
            (OPTION_DISABLE_AUDIO, "Y"),
            // The toolbar opens collapsed; its handle expands it.
            (OPTION_COLLAPSE_TOOLBAR, "Y"),
        ],
    );
    seed(
        &config::DEFAULT_LOCAL_SETTINGS,
        &[(OPTION_ENABLE_CONFIRM_CLOSING_TABS, "N")],
    );
}
