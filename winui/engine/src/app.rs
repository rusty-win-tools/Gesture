use anyhow::{Context, Result, anyhow, bail, ensure};
use rusty_gesture_engine::{
    gesture::{Action, Binding, Outcome, Point, SHORTCUT_APPS, Settings, Stroke},
    listener::Listener,
    native::HOST,
};
use serde_json::{Value, json};
use std::{
    fs, io,
    os::windows::{ffi::OsStrExt, fs::MetadataExt},
    path::{Path, PathBuf},
    time::{SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::Storage::FileSystem::{FILE_ATTRIBUTE_REPARSE_POINT, MoveFileW};

#[derive(PartialEq, Eq)]
struct DamagedLibrary {
    path: PathBuf,
    length: u64,
    created: u64,
    modified: u64,
}

impl DamagedLibrary {
    fn inspect(path: &Path) -> Option<Self> {
        let meta = fs::symlink_metadata(path).ok()?;
        (meta.is_file() && meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0).then(|| {
            Self {
                path: path.to_owned(),
                length: meta.len(),
                created: meta.creation_time(),
                modified: meta.last_write_time(),
            }
        })
    }

    fn back_up(&self, path: &Path) -> Result<PathBuf> {
        ensure!(
            Self::inspect(path).as_ref() == Some(self) && Settings::load(path).is_err(),
            "The settings file changed. Try reloading it before resetting."
        );
        let time = SystemTime::now().duration_since(UNIX_EPOCH)?.as_millis();
        let backup = path.with_extension(format!("backup-{time}.json"));
        let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
        // MoveFileW, unlike fs::rename, will never overwrite a previous backup.
        if unsafe { MoveFileW(wide(path).as_ptr(), wide(&backup).as_ptr()) } == 0 {
            return Err(io::Error::last_os_error()).context("Could not back up settings");
        }
        Ok(backup)
    }
}

#[derive(Default, Clone, Copy, PartialEq, Eq)]
enum Mode {
    #[default]
    Stopped,
    Paused,
    Preview,
    Shortcuts,
}

#[derive(Default)]
pub struct Engine {
    settings: Settings,
    loaded: bool,
    listener: Option<Listener>,
    mode: Mode,
    latest: String,
    recovery: Option<DamagedLibrary>,
}

fn practice(settings: &Settings, request: &Value) -> Result<Value> {
    let points = request["points"]
        .as_array()
        .context("Draw a stroke first.")?;
    ensure!(points.len() <= 2048, "Too complex. Try a smoother stroke.");
    let mut stroke = Stroke::default();
    for point in points {
        let p: Point = serde_json::from_value(point.clone())?;
        ensure!(
            p.iter().all(|v| v.is_finite() && v.abs() <= 32768.),
            "Invalid pad coordinates."
        );
        stroke.push(p);
    }
    let shape = stroke.normalize().map_err(|e| anyhow!(e))?;
    let app = request["app"].as_str().unwrap_or_default();
    let outcome = settings.recognize(&shape, app);
    let detail = match outcome {
        Outcome::Match(i, _) => {
            let b = &settings.bindings[i];
            format!("{}  ·  {}", b.scope(), b.action.label())
        }
        Outcome::Ambiguous(..) => "Close competitors. Redraw or disable one binding.".into(),
        _ => format!("{}% minimum similarity", settings.threshold),
    };
    Ok(
        json!({"shape":shape,"score":outcome.score(),"result":outcome.describe(settings),"detail":detail}),
    )
}

fn edit(settings: &Settings, request: &Value) -> Result<(Settings, Vec<String>, Option<usize>)> {
    let mut next = settings.clone();
    if request["op"] == "activation" {
        let threshold: u8 = serde_json::from_value(request["threshold"].clone())?;
        ensure!(
            (75..=96).contains(&threshold),
            "Choose a threshold from 75 to 96%."
        );
        next.threshold = threshold;
        next.trigger = serde_json::from_value(request["trigger"].clone())?;
        return Ok((next, Vec::new(), None));
    }
    let index: Option<usize> = serde_json::from_value(request["index"].clone())?;
    if let Some(index) = index {
        let original: Binding = serde_json::from_value(request["original"].clone())?;
        ensure!(
            next.bindings.get(index) == Some(&original),
            "This gesture changed. Reload it before editing."
        );
    }
    if request["op"] == "delete" {
        next.bindings.remove(index.context("Choose a gesture.")?);
        return Ok((next, Vec::new(), None));
    }
    let mut binding: Binding = serde_json::from_value(request["draft"].clone())?;
    binding.name = binding.name.trim().to_owned();
    binding.app = binding.app.trim().to_lowercase();
    binding.validate().map_err(|e| anyhow!(e))?;
    ensure!(
        index.is_some() || next.bindings.len() < 80,
        "The library holds up to 80 gestures. Edit or remove one first."
    );
    ensure!(
        !next.bindings.iter().enumerate().any(|(i, entry)| {
            Some(i) != index
                && entry.app.to_lowercase() == binding.app
                && entry.name.to_lowercase() == binding.name.to_lowercase()
        }),
        "That name is already used for this app."
    );
    let warnings = settings.warnings(&binding, index);
    let saved = index.unwrap_or(next.bindings.len());
    if index.is_some() {
        next.bindings[saved] = binding;
    } else {
        next.bindings.push(binding);
    }
    Ok((next, warnings, Some(saved)))
}

fn permission(settings: &Settings, request: &Value) -> Result<Mode> {
    ensure!(
        request["confirmed"] == true,
        "Review and confirm the desktop chord first."
    );
    ensure!(
        settings.bindings.iter().any(|b| b.enabled),
        "Enable at least one saved gesture."
    );
    match request["mode"].as_str() {
        Some("Preview") => Ok(Mode::Preview),
        Some("Shortcuts") => {
            ensure!(
                settings
                    .bindings
                    .iter()
                    .any(|b| b.enabled && b.action != Action::Preview),
                "Save a supported app shortcut first."
            );
            ensure!(
                request["approved"] == approved(settings),
                "Review the current named shortcuts."
            );
            Ok(Mode::Shortcuts)
        }
        _ => bail!("Choose how to start the listener."),
    }
}

fn approved(settings: &Settings) -> Value {
    Value::Array(
        settings
            .bindings
            .iter()
            .filter(|b| b.enabled && b.action != Action::Preview)
            .map(|b| json!(format!("{}  ·  {}  ·  {}", b.name, b.app, b.action.label())))
            .collect(),
    )
}

impl Engine {
    fn stop(&mut self, pause: bool) {
        self.listener = None;
        self.mode = if pause { Mode::Paused } else { Mode::Stopped };
        self.latest = "Listener removed. Shortcuts are off.".into();
    }

    fn active(&self) -> bool {
        matches!(self.mode, Mode::Preview | Mode::Shortcuts)
    }

    fn status(&mut self) -> Value {
        if let Some(listener) = &self.listener {
            if let Some(message) = listener.updates.take() {
                self.latest = message;
            }
            if !listener.running() {
                self.stop(false);
                self.latest = "Listener stopped unexpectedly. Start preview to try again.".into();
            }
        }
        let state = match self.mode {
            Mode::Stopped => "Stopped",
            Mode::Paused => "Paused",
            Mode::Preview => "Preview on",
            Mode::Shortcuts => "Shortcuts on",
        };
        json!({"active":self.active(),"state":state,"latest":self.latest,"trigger":self.settings.trigger.label()})
    }

    fn focus(&mut self, focused: bool) -> Result<()> {
        if !self.active() {
            return Ok(());
        }
        if focused {
            self.status();
            self.listener = None;
        } else if self.listener.is_none() {
            match Listener::start(&(), self.settings.clone(), self.mode == Mode::Shortcuts) {
                Ok(listener) => self.listener = Some(listener),
                Err(e) => {
                    self.stop(false);
                    self.latest = format!("Listener unavailable: {e}");
                    bail!("{}", self.latest);
                }
            }
        }
        Ok(())
    }

    fn snapshot(&mut self, index: Option<usize>) -> Value {
        json!({"settings":self.settings,"status":self.status(),"apps":SHORTCUT_APPS,
            "actions":Action::ALL.map(|a| json!({"id":a,"label":a.label()})),
            "approved":approved(&self.settings), "index":index})
    }

    fn load(&mut self, path: &Path, recover: bool, confirmed: bool) -> Result<Value> {
        let backup = if recover {
            ensure!(confirmed, "Confirm backing up the unreadable file first.");
            Some(
                self.recovery
                    .as_ref()
                    .context("Reload the settings file before resetting.")?
                    .back_up(path)?,
            )
        } else {
            None
        };
        if self.active() {
            self.stop(true);
        }
        self.recovery = None;
        match Settings::load(path) {
            Ok(settings) => {
                self.settings = settings;
                self.loaded = true;
                let mut data = self.snapshot(None);
                if let Some(backup) = backup {
                    data["backup"] = json!(backup);
                }
                Ok(data)
            }
            Err(error) => {
                self.loaded = false;
                self.settings = Settings::default();
                self.recovery = DamagedLibrary::inspect(path);
                Ok(json!({
                    "recovery":{"path":path,"error":error.to_string(),"can_reset":self.recovery.is_some()},
                    "status":self.status()
                }))
            }
        }
    }

    fn start(&mut self, request: &Value) -> Result<Value> {
        let mode = permission(&self.settings, request)?;
        ensure!(
            self.loaded && self.mode != mode,
            "Reload saved gestures or stop the current session first."
        );
        let host: u32 = serde_json::from_value(request["host"].clone())?;
        ensure!(
            host != 0 && *HOST.get_or_init(|| host) == host,
            "Unknown host."
        );
        self.listener = None;
        self.mode = mode;
        self.latest = "Ready in other apps. Release the mouse button before the modifier.".into();
        self.focus(request["focused"].as_bool().unwrap_or(true))?;
        Ok(self.status())
    }

    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        let op = request["op"].as_str().context("Missing gesture action.")?;
        match op {
            "practice" => return practice(&self.settings, request),
            "stop" | "pause" => {
                self.stop(op == "pause");
                return Ok(self.status());
            }
            "status" => return Ok(self.status()),
            "focus" => {
                self.focus(
                    request["focused"]
                        .as_bool()
                        .context("Missing window state.")?,
                )?;
                return Ok(self.status());
            }
            "start" => return self.start(request),
            "review" => {
                let (_, warnings, _) = edit(&self.settings, request)?;
                return Ok(json!(warnings));
            }
            "load" | "recover" | "save" | "delete" | "activation" => {}
            _ => bail!("Unknown gesture action."),
        }
        let path = crate::data_dir()?.join("bindings.json");
        if matches!(op, "load" | "recover") {
            return self.load(&path, op == "recover", request["confirmed"] == true);
        }
        let disk = Settings::load(&path)
            .context("Cannot read bindings.json. Original settings are protected.")?;
        ensure!(
            self.loaded && self.settings == disk,
            "Gestures changed elsewhere. Reload before saving."
        );
        let (next, warnings, index) = edit(&self.settings, request)?;
        ensure!(
            warnings.is_empty() || request["accept_overlap"] == true,
            "Review overlapping gestures before saving."
        );
        if op == "delete" {
            ensure!(
                request["confirmed"] == true,
                "Confirm removing the gesture."
            );
        }
        next.save(&path)?;
        if self.active() {
            self.stop(true);
        }
        self.settings = next;
        Ok(self.snapshot(index))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn training() -> (Settings, Value) {
        let mut settings = Settings::default();
        let draw = json!({"op":"practice","points":[[0,0],[0,50],[50,50]],"app":"notepad.exe"});
        let shape = practice(&settings, &draw).unwrap()["shape"].clone();
        settings.bindings.push(serde_json::from_value(json!({
            "app":"notepad.exe", "name":"Corner","enabled":true,"samples":[shape],"action":"Find"
        })).unwrap());
        (settings, draw)
    }

    #[test]
    fn practice_returns_normalized_geometry_and_never_arms_the_listener() {
        let (settings, draw) = training();
        let mut engine = Engine {
            settings,
            ..Default::default()
        };
        let reply = engine.handle(&draw).unwrap();
        assert_eq!(reply["shape"].as_array().unwrap().len(), 48);
        assert_eq!(reply["score"], 100);
        assert!(!engine.active());
        assert!(engine.listener.is_none());
        assert!(
            engine
                .handle(&json!({"op":"practice","points":[[0,0],[2,2]]}))
                .is_err()
        );
    }

    #[test]
    fn overlap_warning_and_stale_edits_are_checked_before_persistence() {
        let (settings, _) = training();
        let mut draft = settings.bindings[0].clone();
        draft.name = "Similar".into();
        let (_, warnings, index) = edit(&settings, &json!({"op":"save","draft":draft})).unwrap();
        assert_eq!(index, Some(1));
        assert_eq!(warnings.len(), 1);
        assert!(
            edit(
                &settings,
                &json!({"op":"delete","index":0,"original":draft})
            )
            .is_err()
        );
    }

    #[test]
    fn review_checks_scope_and_chord_changes_without_changing_the_active_library() {
        let (settings, _) = training();
        let mut draft = settings.bindings[0].clone();
        draft.app = "NOTEPAD.EXE".into();
        assert!(edit(&settings, &json!({"op":"review","draft":draft})).is_err());
        draft.app = "custom.exe".into();
        assert!(edit(&settings, &json!({"op":"review","draft":draft})).is_err());
        draft.action = Action::Preview;
        assert!(edit(&settings, &json!({"op":"review","draft":draft})).is_ok());
        let mut change = json!({
            "op":"activation","threshold":97,
            "trigger":{"modifier":"Both","button":"Right"}
        });
        assert!(edit(&settings, &change).is_err());
        change["threshold"] = json!(88);
        let (modified, _, _) = edit(&settings, &change).unwrap();
        assert_eq!(modified.trigger.label(), "Ctrl + Shift + Right");
        assert_eq!(modified.threshold, 88);
        assert_ne!(settings.trigger, modified.trigger);
        assert_eq!(settings.bindings, modified.bindings);
    }

    #[test]
    fn only_explicit_session_approval_of_current_actions_can_arm_shortcuts() {
        let (settings, _) = training();
        let mut request = json!({"mode":"Shortcuts","approved":approved(&settings)});
        assert!(permission(&settings, &request).is_err());
        request["confirmed"] = json!(true);
        assert!(matches!(
            permission(&settings, &request),
            Ok(Mode::Shortcuts)
        ));
        request["approved"] = json!([]);
        assert!(permission(&settings, &request).is_err());
        request["mode"] = json!("Preview");
        assert!(matches!(permission(&settings, &request), Ok(Mode::Preview)));
    }

    #[test]
    fn corrupt_library_is_protected_until_backed_up_and_repaired_files_are_preserved() -> Result<()>
    {
        let path =
            std::env::current_dir()?.join(format!("gesture-{}-fixture.json", std::process::id()));
        fs::File::create_new(&path)?;
        let broken = b"{bad bindings";
        fs::write(&path, broken)?;
        let mut engine = Engine::default();
        let data = engine.load(&path, false, false)?;
        assert_eq!(data["recovery"]["can_reset"], true);
        assert!(!engine.loaded && engine.listener.is_none());
        assert!(engine.load(&path, true, false).is_err());
        assert_eq!(fs::read(&path)?, broken);
        let (settings, _) = training();
        settings.save(&path)?;
        assert!(engine.load(&path, true, true).is_err());
        assert_eq!(Settings::load(&path)?, settings);
        fs::write(&path, broken)?;
        engine.load(&path, false, false)?;
        let result = engine.load(&path, true, true)?;
        let backup = PathBuf::from(result["backup"].as_str().unwrap());
        assert_eq!(backup.parent(), path.parent());
        assert_eq!(fs::read(&backup)?, broken);
        assert!(!path.try_exists()?);
        assert!(engine.loaded && !engine.active());
        assert_eq!(engine.settings, Settings::default());
        fs::remove_file(backup)?;
        Ok(())
    }

    #[test]
    fn changing_between_session_modes_is_opt_in_and_downgrades_without_listening_in_focus() {
        let (settings, _) = training();
        let mut engine = Engine {
            settings,
            loaded: true,
            mode: Mode::Shortcuts,
            ..Default::default()
        };
        let mut request = json!({"mode":"Preview","host":1234,"focused":true});
        assert!(engine.start(&request).is_err());
        request["confirmed"] = json!(true);
        let status = engine.start(&request).unwrap();
        assert_eq!(status["state"], "Preview on");
        request["mode"] = json!("Shortcuts");
        assert!(engine.start(&request).is_err());
        assert!(engine.listener.is_none() && engine.mode == Mode::Preview);
    }
}
