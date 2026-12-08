//! bitdo_backkeys — maps the 8BitDo Ultimate 3 (Xbox, 2.4G/wired GIP) extra buttons
//! (L4/R4/PL/PR back buttons, Square, Star, Share) to keyboard keys from *inside* the process that loads it (e.g. a game
//! via Special K's [Import.*]). Windows.Gaming.Input only delivers controller data to
//! the foreground process, so this must run in the game.
//!
//! How: register a custom GIP controller factory, switch the controller into the
//! 8BitDo app's "test mode" (vendor msg 0x13: 04 07 00 01 + heartbeat 04 55 / 400 ms),
//! read the vendor report (msg 0x12, 04 00 03 ...) and SendInput the mapped keys.
//!
//! Test mode also makes the controller report *raw* sticks: its own deadzone and
//! anti-deadzone are skipped. So the DLL redoes them (ini LEFT_/RIGHT_[ANTI_]DEADZONE)
//! on what the game reads via XInputGetState, hooked in the game exe's import table.

#![allow(non_snake_case)]

use std::ffi::c_void;
use std::fs::OpenOptions;
use std::io::Write;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU16, AtomicU32, AtomicUsize, Ordering};
use std::sync::{Mutex, OnceLock};
use std::time::Duration;

use windows::core::{implement, interface, IInspectable, IUnknown, Interface, Ref, Result, GUID, HRESULT};
use windows::Gaming::Input::Custom::*;
use windows::Gaming::Input::IGameController;
use windows::Win32::Foundation::{HMODULE, S_OK};
use windows::Win32::System::LibraryLoader::{GetModuleFileNameW, GetModuleHandleW};
use windows::Win32::System::Memory::{VirtualProtect, PAGE_PROTECTION_FLAGS, PAGE_READWRITE};
use windows::Win32::System::SystemServices::DLL_PROCESS_ATTACH;
use windows::Win32::System::WinRT::{RoInitialize, RO_INIT_MULTITHREADED};
use windows::Win32::UI::Input::KeyboardAndMouse::*;

const GIP_GAMEPAD_INTERFACE: GUID = GUID::from_u128(0x082E402C_07DF_45E1_A5AB_A3127AF197B5);
const VID_8BITDO: u16 = 0x2DC8;

// ---------------------------------------------------------------------------------
// Undocumented WRL aggregation interface the GIP stack QIs for on the object we return
// from CreateGameController. Layout: IInspectable + HRESULT SetOuter(IInspectable*).
// Declared on IUnknown with the three IInspectable slots spelled out so the vtable
// matches regardless of how the macro treats an IInspectable parent.
#[interface("06e58977-7684-4dc5-bad1-cda52a4aa06d")]
unsafe trait IAggregableInspectable: IUnknown {
    fn GetIids(&self, count: *mut u32, iids: *mut *mut GUID) -> HRESULT;
    fn GetRuntimeClassName(&self, name: *mut *mut c_void) -> HRESULT;
    fn GetTrustLevel(&self, level: *mut i32) -> HRESULT;
    fn SetOuter(&self, outer: *mut c_void) -> HRESULT;
}

// ---------------------------------------------------------------------------------
// State

/// Buttons readable from the test report: (ini name, byte in report, bit mask, default key).
/// Square/Star send nothing to the game; Share also sets the standard report's Share bit.
const BUTTONS: [(&str, usize, u8, u16); 7] = [
    ("L4", 18, 0x20, 0x77),     // F8
    ("R4", 19, 0x40, 0x78),     // F9
    ("PL", 19, 0x02, 0x79),     // F10
    ("PR", 19, 0x04, 0x7A),     // F11
    ("SQUARE", 19, 0x08, 0x74), // F5
    ("STAR", 18, 0x01, 0x75),   // F6
    ("SHARE", 19, 0x20, 0x76),  // F7
];
const N: usize = BUTTONS.len();

static MODULE: OnceLock<usize> = OnceLock::new();
static MAPPING: Mutex<[u16; N]> = Mutex::new([0; N]);
static INI_MTIME: Mutex<Option<std::time::SystemTime>> = Mutex::new(None);
static PROVIDER: Mutex<Option<GipGameControllerProvider>> = Mutex::new(None);
static ACTIVE: AtomicBool = AtomicBool::new(false);
/// A test report arrived since the last resume, i.e. the pad really sends raw sticks now.
static RAW_STICKS: AtomicBool = AtomicBool::new(false);
static BACK_STATE: AtomicU16 = AtomicU16::new(0);
static HEARTBEAT_STARTED: AtomicBool = AtomicBool::new(false);

/// Stick shaping, ini keys in this order; stored as f32 bits (fraction 0..1).
const STICK_KEYS: [&str; 4] = ["LEFT_DEADZONE", "LEFT_ANTI_DEADZONE", "RIGHT_DEADZONE", "RIGHT_ANTI_DEADZONE"];
static STICKS: [AtomicU32; 4] = [const { AtomicU32::new(0) }; 4];
static ORIG_GET_STATE: AtomicUsize = AtomicUsize::new(0);
static ORIG_GET_STATE_EX: AtomicUsize = AtomicUsize::new(0);

fn module_dir() -> PathBuf {
    let mut buf = [0u16; 1024];
    let h = HMODULE(*MODULE.get().unwrap_or(&0) as *mut c_void);
    let n = unsafe { GetModuleFileNameW(Some(h), &mut buf) } as usize;
    let p = PathBuf::from(String::from_utf16_lossy(&buf[..n]));
    p.parent().map(|d| d.to_path_buf()).unwrap_or_default()
}

fn log(msg: &str) {
    if let Ok(mut f) = OpenOptions::new().create(true).append(true).open(module_dir().join("bitdo_backkeys.log")) {
        let exe = std::env::current_exe().ok().and_then(|p| p.file_name().map(|s| s.to_string_lossy().into_owned())).unwrap_or_default();
        let _ = writeln!(f, "[{:?}] [{}] {}", std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default().as_millis(), exe, msg);
    }
}

fn parse_key(s: &str) -> Option<u16> {
    let s = s.trim().to_ascii_uppercase();
    if let Some(n) = s.strip_prefix('F').and_then(|n| n.parse::<u16>().ok()) {
        if (1..=24).contains(&n) { return Some(VK_F1.0 + n - 1); }
    }
    if let Some(h) = s.strip_prefix("0X") { return u16::from_str_radix(h, 16).ok(); }
    if s.len() == 1 {
        let c = s.as_bytes()[0];
        if c.is_ascii_alphanumeric() { return Some(c as u16); }
    }
    match s.as_str() {
        "NONE" | "" => Some(0),
        "SPACE" => Some(VK_SPACE.0), "TAB" => Some(VK_TAB.0), "ENTER" => Some(VK_RETURN.0),
        "ESC" | "ESCAPE" => Some(VK_ESCAPE.0), "SHIFT" => Some(VK_LSHIFT.0), "CTRL" => Some(VK_LCONTROL.0),
        "ALT" => Some(VK_LMENU.0), "BACKSPACE" => Some(VK_BACK.0),
        _ => None,
    }
}

fn default_ini() -> String {
    let mut t = String::from("# bitdo_backkeys: key per button (F1-F24, A-Z, 0-9, SPACE, TAB, ENTER, ESC, SHIFT, CTRL, ALT, 0xVK, NONE)
# Reloaded whenever the game regains focus. Avoid F12 (Steam screenshot).
# Test mode makes the controller skip its own stick deadzone/anti-deadzone, so set the
# same values here (percent, radial; 0 = off). Applied while the game has focus.
");
    for k in STICK_KEYS { t += &format!("{k}=0\n"); }
    for (name, _, _, vk) in BUTTONS { t += &format!("{name}=F{}
", vk - VK_F1.0 + 1); }
    t
}

fn load_mapping() -> [u16; N] {
    let mut m: [u16; N] = BUTTONS.map(|b| b.3);
    let mut sticks = [0f32; 4];
    let path = module_dir().join("bitdo_backkeys.ini");
    match std::fs::read_to_string(&path) {
        Ok(text) => {
            for line in text.lines() {
                let line = line.split(['#', ';']).next().unwrap_or("").trim();
                let Some((k, v)) = line.split_once('=') else { continue };
                let k = k.trim().to_ascii_uppercase();
                if let Some(i) = STICK_KEYS.iter().position(|s| *s == k) {
                    match v.trim().trim_end_matches('%').parse::<f32>() {
                        Ok(pct) => sticks[i] = (pct / 100.0).clamp(0.0, 0.9),
                        Err(_) => log(&format!("ini: can't parse percentage '{}'", v.trim())),
                    }
                    continue;
                }
                let Some(idx) = BUTTONS.iter().position(|b| b.0 == k) else { log(&format!("ini: unknown button '{k}'")); continue };
                match parse_key(v) { Some(vk) => m[idx] = vk, None => log(&format!("ini: can't parse key '{}'", v.trim())) }
            }
        }
        Err(_) => { let _ = std::fs::write(&path, default_ini()); }
    }
    let desc: Vec<String> = BUTTONS.iter().zip(m).map(|(b, vk)| format!("{}={vk:#04x}", b.0)).collect();
    log(&format!("mapping {}", desc.join(" ")));
    for (a, v) in STICKS.iter().zip(sticks) { a.store(v.to_bits(), Ordering::Relaxed); }
    log(&format!("sticks deadzone/anti L {:.0}%/{:.0}% R {:.0}%/{:.0}%",
        sticks[0] * 100.0, sticks[1] * 100.0, sticks[2] * 100.0, sticks[3] * 100.0));
    m
}

/// (Re)load the ini if it changed since the last load.
fn refresh_mapping() {
    let path = module_dir().join("bitdo_backkeys.ini");
    let mtime = std::fs::metadata(&path).and_then(|m| m.modified()).ok();
    let mut last = INI_MTIME.lock().unwrap();
    if last.is_some() && *last == mtime { return; }
    *last = mtime;
    drop(last);
    let m = load_mapping();
    *MAPPING.lock().unwrap() = m;
}

fn mapping() -> [u16; N] { *MAPPING.lock().unwrap() }

// ---------------------------------------------------------------------------------
// Controller I/O

fn send_vendor(head: &[u8]) -> Result<()> {
    let mut buf = [0u8; 60];
    buf[..head.len()].copy_from_slice(head);
    let guard = PROVIDER.lock().unwrap();
    match guard.as_ref() {
        Some(p) => p.SendMessage(GipMessageClass::Command, 0x13, &buf),
        None => Ok(()),
    }
}

fn start_heartbeat() {
    if HEARTBEAT_STARTED.swap(true, Ordering::SeqCst) { return; }
    std::thread::spawn(|| loop {
        std::thread::sleep(Duration::from_millis(400));
        if ACTIVE.load(Ordering::SeqCst) {
            if let Err(e) = send_vendor(&[0x04, 0x55]) { log(&format!("heartbeat failed: {e}")); }
        }
    });
}

fn press(vk: u16, down: bool) {
    if vk == 0 { return; }
    let scan = unsafe { MapVirtualKeyW(vk as u32, MAPVK_VK_TO_VSC) } as u16;
    // VK drives WM_KEYDOWN-based games; wScan is still delivered to raw-input readers.
    let flags = if down { KEYBD_EVENT_FLAGS(0) } else { KEYEVENTF_KEYUP };
    let input = INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 { ki: KEYBDINPUT { wVk: VIRTUAL_KEY(vk), wScan: scan, dwFlags: flags, time: 0, dwExtraInfo: 0 } },
    };
    let sent = unsafe { SendInput(&[input], std::mem::size_of::<INPUT>() as i32) };
    log(&format!("key {:#04x} scan {:#04x} {} (sent={sent})", vk, scan, if down { "down" } else { "up" }));
}

fn release_all() {
    let prev = BACK_STATE.swap(0, Ordering::SeqCst);
    let map = mapping();
    for i in 0..N { if prev & (1 << i) != 0 { press(map[i], false); } }
}

fn on_vendor_report(p: &[u8]) {
    if p.len() < 20 || p[0] != 0x04 || p[2] != 0x03 { return; }
    if !RAW_STICKS.swap(true, Ordering::Relaxed) { log("test report seen: shaping sticks"); }
    let mut now = 0u16;
    for (i, (_, byte, mask, _)) in BUTTONS.iter().enumerate() {
        if p[*byte] & mask != 0 { now |= 1 << i; }
    }
    let prev = BACK_STATE.swap(now, Ordering::SeqCst);
    let changed = prev ^ now;
    if changed == 0 { return; }
    let map = mapping();
    for i in 0..N {
        if changed & (1 << i) != 0 { press(map[i], now & (1 << i) != 0); }
    }
}

// ---------------------------------------------------------------------------------
// Stick shaping (XInputGetState hook)

/// Radial deadzone + anti-deadzone on one stick (x, y at xy[0], xy[1]).
unsafe fn shape_stick(xy: *mut i16, stick: usize) {
    let dz = f32::from_bits(STICKS[stick * 2].load(Ordering::Relaxed));
    let ad = f32::from_bits(STICKS[stick * 2 + 1].load(Ordering::Relaxed));
    if dz <= 0.0 && ad <= 0.0 { return; }
    let (x, y) = unsafe { (*xy as f32, *xy.add(1) as f32) };
    let m = (x * x + y * y).sqrt() / 32767.0;
    if m <= dz {
        unsafe { *xy = 0; *xy.add(1) = 0; }
        return;
    }
    let mc = m.min(1.0); // square-gate corners (m > 1) stay as they are
    let out = ad + (1.0 - ad) * ((mc - dz) / (1.0 - dz));
    let s = out / mc;
    unsafe {
        *xy = (x * s).round().clamp(-32768.0, 32767.0) as i16;
        *xy.add(1) = (y * s).round().clamp(-32768.0, 32767.0) as i16;
    }
}

/// XINPUT_STATE: dwPacketNumber @0, wButtons @4, triggers @6/7, LX LY RX RY @8..16.
unsafe fn after_get_state(r: u32, state: *mut u8) -> u32 {
    if r == 0 && !state.is_null() && ACTIVE.load(Ordering::Relaxed) && RAW_STICKS.load(Ordering::Relaxed) {
        unsafe {
            let sticks = state.add(8) as *mut i16;
            shape_stick(sticks, 0);
            shape_stick(sticks.add(2), 1);
        }
    }
    r
}

type GetStateFn = unsafe extern "system" fn(u32, *mut u8) -> u32;

unsafe extern "system" fn get_state_hook(user: u32, state: *mut u8) -> u32 {
    unsafe {
        let orig: GetStateFn = std::mem::transmute(ORIG_GET_STATE.load(Ordering::Relaxed));
        after_get_state(orig(user, state), state)
    }
}

unsafe extern "system" fn get_state_ex_hook(user: u32, state: *mut u8) -> u32 {
    unsafe {
        let orig: GetStateFn = std::mem::transmute(ORIG_GET_STATE_EX.load(Ordering::Relaxed));
        after_get_state(orig(user, state), state)
    }
}

/// Point the game exe's XInputGetState / XInputGetStateEx (ordinal 100) imports at
/// our hooks. Only the import table is touched; Special K's own XInput detours stay
/// in the chain (we call whatever the import pointed to before).
unsafe fn hook_xinput_imports() {
    unsafe {
        let Ok(h) = GetModuleHandleW(None) else { return };
        let base = h.0 as *const u8;
        let nt = base.add(*(base.add(0x3C) as *const u32) as usize);
        if *(nt.add(24) as *const u16) != 0x20B { log("xinput hook: not PE32+"); return; }
        let imp_rva = *(nt.add(24 + 112 + 8) as *const u32) as usize;
        if imp_rva == 0 { return; }
        let mut hooked = 0;
        let mut desc = base.add(imp_rva) as *const u32;
        while *desc.add(3) != 0 {
            let (oft, name_rva, ft) = (*desc as usize, *desc.add(3) as usize, *desc.add(4) as usize);
            desc = desc.add(5);
            let dll = std::ffi::CStr::from_ptr(base.add(name_rva) as *const i8).to_string_lossy().to_ascii_lowercase();
            if !dll.starts_with("xinput") { continue; }
            let by_ordinal = dll.starts_with("xinput1_3") || dll.starts_with("xinput1_4");
            let mut lookup = base.add(if oft != 0 { oft } else { ft }) as *const u64;
            let mut iat = base.add(ft) as *mut usize;
            while *lookup != 0 {
                let v = *lookup;
                let which = if v & (1 << 63) != 0 {
                    match (by_ordinal, v & 0xFFFF) { (true, 2) => 1, (true, 100) => 2, _ => 0 }
                } else {
                    match std::ffi::CStr::from_ptr(base.add((v as u32) as usize + 2) as *const i8).to_bytes() {
                        b"XInputGetState" => 1, _ => 0,
                    }
                };
                if which != 0 {
                    let (orig, hook) = if which == 1 {
                        (&ORIG_GET_STATE, get_state_hook as GetStateFn as usize)
                    } else {
                        (&ORIG_GET_STATE_EX, get_state_ex_hook as GetStateFn as usize)
                    };
                    let mut old = PAGE_PROTECTION_FLAGS(0);
                    if VirtualProtect(iat as *const c_void, 8, PAGE_READWRITE, &mut old).is_ok() {
                        orig.store(*iat, Ordering::SeqCst);
                        std::ptr::write_volatile(iat, hook);
                        let _ = VirtualProtect(iat as *const c_void, 8, old, &mut old);
                        hooked += 1;
                        log(&format!("xinput hook: {dll} {}", if which == 1 { "XInputGetState" } else { "XInputGetStateEx" }));
                    }
                }
                lookup = lookup.add(1);
                iat = iat.add(1);
            }
        }
        if hooked == 0 { log("xinput hook: game exe imports no XInputGetState; sticks not shaped"); }
    }
}

// ---------------------------------------------------------------------------------
// WinRT objects

#[implement(ICustomGameControllerFactory)]
struct Factory;

impl ICustomGameControllerFactory_Impl for Factory_Impl {
    fn CreateGameController(&self, provider: Ref<IGameControllerProvider>) -> Result<IInspectable> {
        let mut is_8bitdo = false;
        if let Some(p) = provider.as_ref() {
            let vid = p.HardwareVendorId().unwrap_or(0);
            let pid = p.HardwareProductId().unwrap_or(0);
            is_8bitdo = vid == VID_8BITDO;
            log(&format!("controller {vid:04X}:{pid:04X} (8BitDo: {is_8bitdo})"));
            if is_8bitdo {
                match p.cast::<GipGameControllerProvider>() {
                    Ok(g) => { *PROVIDER.lock().unwrap() = Some(g); start_heartbeat(); }
                    Err(e) => log(&format!("no GipGameControllerProvider: {e}")),
                }
            }
        }
        let sink: IGipGameControllerInputSink = Sink { is_8bitdo }.into();
        sink.cast()
    }
    fn OnGameControllerAdded(&self, _value: Ref<IGameController>) -> Result<()> { Ok(()) }
    fn OnGameControllerRemoved(&self, _value: Ref<IGameController>) -> Result<()> {
        ACTIVE.store(false, Ordering::SeqCst);
        release_all();
        *PROVIDER.lock().unwrap() = None;
        log("controller removed");
        Ok(())
    }
}

#[implement(IGipGameControllerInputSink, IGameControllerInputSink, IAggregableInspectable)]
struct Sink { is_8bitdo: bool }

impl IGameControllerInputSink_Impl for Sink_Impl {
    fn OnInputResumed(&self, _t: u64) -> Result<()> {
        if self.is_8bitdo {
            refresh_mapping();
            match send_vendor(&[0x04, 0x07, 0x00, 0x01]) {
                Ok(()) => { ACTIVE.store(true, Ordering::SeqCst); log("input resumed: test mode enabled"); }
                Err(e) => log(&format!("enable failed: {e}")),
            }
        }
        Ok(())
    }
    fn OnInputSuspended(&self, _t: u64) -> Result<()> {
        if self.is_8bitdo {
            ACTIVE.store(false, Ordering::SeqCst);
            RAW_STICKS.store(false, Ordering::SeqCst);
            release_all();
            log("input suspended");
        }
        Ok(())
    }
}

impl IGipGameControllerInputSink_Impl for Sink_Impl {
    fn OnKeyReceived(&self, _t: u64, _key: u8, _pressed: bool) -> Result<()> { Ok(()) }
    fn OnMessageReceived(&self, _t: u64, _class: GipMessageClass, id: u8, _seq: u8, buf: &[u8]) -> Result<()> {
        if self.is_8bitdo && id == 0x12 && ACTIVE.load(Ordering::Relaxed) { on_vendor_report(buf); }
        Ok(())
    }
}

impl IAggregableInspectable_Impl for Sink_Impl {
    unsafe fn GetIids(&self, count: *mut u32, iids: *mut *mut GUID) -> HRESULT {
        unsafe {
            if !count.is_null() { *count = 0; }
            if !iids.is_null() { *iids = std::ptr::null_mut(); }
        }
        S_OK
    }
    unsafe fn GetRuntimeClassName(&self, name: *mut *mut c_void) -> HRESULT {
        unsafe { if !name.is_null() { *name = std::ptr::null_mut(); } }
        S_OK
    }
    unsafe fn GetTrustLevel(&self, level: *mut i32) -> HRESULT {
        unsafe { if !level.is_null() { *level = 0; } }
        S_OK
    }
    unsafe fn SetOuter(&self, _outer: *mut c_void) -> HRESULT { S_OK }
}

// ---------------------------------------------------------------------------------
// Entry

fn init() {
    refresh_mapping();
    unsafe { hook_xinput_imports(); }
    unsafe { let _ = RoInitialize(RO_INIT_MULTITHREADED); }
    let factory: ICustomGameControllerFactory = Factory.into();
    match GameControllerFactoryManager::RegisterCustomFactoryForGipInterface(&factory, GIP_GAMEPAD_INTERFACE) {
        Ok(()) => log("registered GIP factory"),
        Err(e) => log(&format!("register failed: {e}")),
    }
    std::mem::forget(factory); // keep alive for the process lifetime
}

#[unsafe(no_mangle)]
extern "system" fn DllMain(module: HMODULE, reason: u32, _reserved: *mut c_void) -> i32 {
    if reason == DLL_PROCESS_ATTACH {
        let _ = MODULE.set(module.0 as usize);
        std::thread::spawn(init); // never do WinRT work under the loader lock
    }
    1
}
