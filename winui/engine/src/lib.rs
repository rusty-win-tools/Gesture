use std::{
    fs, io,
    path::Path,
    sync::{Arc, Mutex},
};

#[path = r"..\..\..\src\capture.rs"]
pub mod capture;
#[path = r"..\..\..\src\gesture.rs"]
pub mod gesture;
#[path = r"..\..\..\src\listener.rs"]
pub mod listener;

// Keep the existing chord cancellation, match gating and fixed shortcut allowlist.
// The WinUI host pulls just the latest recognition label; it needs no repaint callback.
extern crate self as pulse_ui;
pub mod egui {
    pub type Context = ();
}

pub struct Latest<T>(Mutex<Option<T>>);

impl<T> Latest<T> {
    pub fn new(_: &()) -> Arc<Self> {
        Arc::new(Self(Mutex::new(None)))
    }

    pub fn post(&self, value: T) {
        *self.0.lock().unwrap() = Some(value);
    }

    pub fn take(&self) -> Option<T> {
        self.0.lock().unwrap().take()
    }
}

pub fn save(path: &Path, bytes: impl AsRef<[u8]>) -> io::Result<()> {
    let pending = path.with_added_extension(format!("pending-{}", std::process::id()));
    fs::write(&pending, bytes)?;
    fs::rename(pending, path)
}

pub mod native {
    use std::{path::PathBuf, sync::OnceLock};
    use windows_sys::Win32::{
        Foundation::CloseHandle,
        System::Threading::{
            OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, QueryFullProcessImageNameW,
        },
    };

    pub static HOST: OnceLock<u32> = OnceLock::new();

    pub fn executable(pid: u32) -> Option<PathBuf> {
        // Host and engine are separate processes. Never resolve the host as a target.
        if pid == std::process::id() || HOST.get().is_none_or(|id| *id == pid) {
            return None;
        }
        let mut path = [0u16; 1024];
        let mut len = path.len() as u32;
        unsafe {
            let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
            if process.is_null() {
                return None;
            }
            let ok = QueryFullProcessImageNameW(process, 0, path.as_mut_ptr(), &mut len);
            CloseHandle(process);
            if ok == 0 {
                return None;
            }
        }
        let value = String::from_utf16(&path[..len as usize]).ok()?;
        Some(PathBuf::from(value.rsplit('\\').next()?))
    }
}
