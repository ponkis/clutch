//! Native Windows 11 File Explorer IExplorerCommand COM shell extension.
//! Zero external dependencies; forwards single or multi-selected paths to Clutch.exe.

#![cfg(windows)]
#![allow(non_snake_case, non_camel_case_types, clippy::upper_case_acronyms)]

use std::{
    ffi::c_void,
    fs,
    path::PathBuf,
    ptr::{self, null_mut},
    sync::atomic::{AtomicPtr, AtomicU32, Ordering},
};

type HRESULT = i32;

const S_OK: HRESULT = 0;
const S_FALSE: HRESULT = 1;
const E_NOTIMPL: HRESULT = 0x8000_4001u32 as i32;
const E_NOINTERFACE: HRESULT = 0x8000_4002u32 as i32;
const E_POINTER: HRESULT = 0x8000_4003u32 as i32;
const E_FAIL: HRESULT = 0x8000_4005u32 as i32;
const E_OUTOFMEMORY: HRESULT = 0x8007_000Eu32 as i32;
const CLASS_E_NOAGGREGATION: HRESULT = 0x8004_0110u32 as i32;
const CLASS_E_CLASSNOTAVAILABLE: HRESULT = 0x8004_0111u32 as i32;

const DLL_PROCESS_ATTACH: u32 = 1;
const ECS_ENABLED: u32 = 0;
const ECS_HIDDEN: u32 = 2;
const ECF_DEFAULT: u32 = 0;
const SIGDN_FILESYSPATH: u32 = 0x8005_8000;
const EXTENDED_STARTUPINFO_PRESENT: u32 = 0x0008_0000;
const PROC_THREAD_ATTRIBUTE_PARENT_PROCESS: usize = 0x0002_0000;
const PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY: usize = 0x0002_0012;
const PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_ENABLE_PROCESS_TREE: u32 = 0x01;
const PROCESS_CREATE_PROCESS: u32 = 0x0080;
const ASFW_ANY: u32 = 0xFFFF_FFFF;

#[repr(C)]
#[derive(Clone, Copy, PartialEq, Eq)]
pub struct GUID {
    data1: u32,
    data2: u16,
    data3: u16,
    data4: [u8; 8],
}

// {8B4D4B6A-51E2-4F7C-9D33-7B2C189A6E41}
const CLSID_CLUTCH: GUID = GUID {
    data1: 0x8B4D_4B6A,
    data2: 0x51E2,
    data3: 0x4F7C,
    data4: [0x9D, 0x33, 0x7B, 0x2C, 0x18, 0x9A, 0x6E, 0x41],
};

// {00000000-0000-0000-C000-000000000046}
const IID_IUNKNOWN: GUID = GUID {
    data1: 0x0000_0000,
    data2: 0x0000,
    data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

// {00000001-0000-0000-C000-000000000046}
const IID_ICLASSFACTORY: GUID = GUID {
    data1: 0x0000_0001,
    data2: 0x0000,
    data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

// {A08CE4D0-FA25-44AB-B57C-C7B1C323E0B9}
const IID_IEXPLORERCOMMAND: GUID = GUID {
    data1: 0xA08C_E4D0,
    data2: 0xFA25,
    data3: 0x44AB,
    data4: [0xB5, 0x7C, 0xC7, 0xB1, 0xC3, 0x23, 0xE0, 0xB9],
};

static MODULE: AtomicPtr<c_void> = AtomicPtr::new(null_mut());
static LIVE_OBJECTS: AtomicU32 = AtomicU32::new(0);

#[repr(C)]
struct STARTUPINFOW {
    cb: u32,
    lpReserved: *mut u16,
    lpDesktop: *mut u16,
    lpTitle: *mut u16,
    dwX: u32,
    dwY: u32,
    dwXSize: u32,
    dwYSize: u32,
    dwXCountChars: u32,
    dwYCountChars: u32,
    dwFillAttribute: u32,
    dwFlags: u32,
    wShowWindow: u16,
    cbReserved2: u16,
    lpReserved2: *mut u8,
    hStdInput: *mut c_void,
    hStdOutput: *mut c_void,
    hStdError: *mut c_void,
}

#[repr(C)]
struct STARTUPINFOEXW {
    startup_info: STARTUPINFOW,
    attribute_list: *mut c_void,
}

#[repr(C)]
struct PROCESS_INFORMATION {
    hProcess: *mut c_void,
    hThread: *mut c_void,
    dwProcessId: u32,
    dwThreadId: u32,
}

#[link(name = "ole32")]
unsafe extern "system" {
    fn CoTaskMemAlloc(cb: usize) -> *mut c_void;
    fn CoTaskMemFree(pv: *mut c_void);
}

#[link(name = "user32")]
unsafe extern "system" {
    fn AllowSetForegroundWindow(dwProcessId: u32) -> i32;
    fn GetShellWindow() -> *mut c_void;
    fn GetWindowThreadProcessId(hWnd: *mut c_void, lpdwProcessId: *mut u32) -> u32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetModuleFileNameW(hModule: *mut c_void, lpFilename: *mut u16, nSize: u32) -> u32;
    fn GetCurrentProcessId() -> u32;
    fn GetTickCount64() -> u64;
    fn OpenProcess(dwDesiredAccess: u32, bInheritHandle: i32, dwProcessId: u32) -> *mut c_void;
    fn CloseHandle(hObject: *mut c_void) -> i32;
    fn InitializeProcThreadAttributeList(
        lpAttributeList: *mut c_void,
        dwAttributeCount: u32,
        dwFlags: u32,
        lpSize: *mut usize,
    ) -> i32;
    fn UpdateProcThreadAttribute(
        lpAttributeList: *mut c_void,
        dwFlags: u32,
        Attribute: usize,
        lpValue: *const c_void,
        cbSize: usize,
        lpPreviousValue: *mut c_void,
        lpReturnSize: *mut usize,
    ) -> i32;
    fn DeleteProcThreadAttributeList(lpAttributeList: *mut c_void);
    fn CreateProcessW(
        lpApplicationName: *const u16,
        lpCommandLine: *mut u16,
        lpProcessAttributes: *mut c_void,
        lpThreadAttributes: *mut c_void,
        bInheritHandles: i32,
        dwCreationFlags: u32,
        lpEnvironment: *mut c_void,
        lpCurrentDirectory: *const u16,
        lpStartupInfo: *const STARTUPINFOW,
        lpProcessInformation: *mut PROCESS_INFORMATION,
    ) -> i32;
}

// --- Client-side IShellItem & IShellItemArray vtables ---

#[repr(C)]
struct IShellItemVtbl {
    QueryInterface:
        unsafe extern "system" fn(*mut IShellItem, *const GUID, *mut *mut c_void) -> HRESULT,
    AddRef: unsafe extern "system" fn(*mut IShellItem) -> u32,
    Release: unsafe extern "system" fn(*mut IShellItem) -> u32,
    BindToHandler: *const c_void,
    GetParent: *const c_void,
    GetDisplayName: unsafe extern "system" fn(*mut IShellItem, u32, *mut *mut u16) -> HRESULT,
}

#[repr(C)]
struct IShellItem {
    vtbl: *const IShellItemVtbl,
}

#[repr(C)]
struct IShellItemArrayVtbl {
    QueryInterface:
        unsafe extern "system" fn(*mut IShellItemArray, *const GUID, *mut *mut c_void) -> HRESULT,
    AddRef: unsafe extern "system" fn(*mut IShellItemArray) -> u32,
    Release: unsafe extern "system" fn(*mut IShellItemArray) -> u32,
    BindToHandler: *const c_void,
    GetPropertyStore: *const c_void,
    GetPropertyDescriptionList: *const c_void,
    GetAttributes: *const c_void,
    GetCount: unsafe extern "system" fn(*mut IShellItemArray, *mut u32) -> HRESULT,
    GetItemAt:
        unsafe extern "system" fn(*mut IShellItemArray, u32, *mut *mut IShellItem) -> HRESULT,
}

#[repr(C)]
struct IShellItemArray {
    vtbl: *const IShellItemArrayVtbl,
}

// --- Server-side IExplorerCommand ---

#[repr(C)]
struct IExplorerCommandVtbl {
    QueryInterface:
        unsafe extern "system" fn(*mut ClutchCommand, *const GUID, *mut *mut c_void) -> HRESULT,
    AddRef: unsafe extern "system" fn(*mut ClutchCommand) -> u32,
    Release: unsafe extern "system" fn(*mut ClutchCommand) -> u32,
    GetTitle: unsafe extern "system" fn(
        *mut ClutchCommand,
        *mut IShellItemArray,
        *mut *mut u16,
    ) -> HRESULT,
    GetIcon: unsafe extern "system" fn(
        *mut ClutchCommand,
        *mut IShellItemArray,
        *mut *mut u16,
    ) -> HRESULT,
    GetToolTip: unsafe extern "system" fn(
        *mut ClutchCommand,
        *mut IShellItemArray,
        *mut *mut u16,
    ) -> HRESULT,
    GetCanonicalName: unsafe extern "system" fn(*mut ClutchCommand, *mut GUID) -> HRESULT,
    GetState: unsafe extern "system" fn(
        *mut ClutchCommand,
        *mut IShellItemArray,
        i32,
        *mut u32,
    ) -> HRESULT,
    Invoke:
        unsafe extern "system" fn(*mut ClutchCommand, *mut IShellItemArray, *mut c_void) -> HRESULT,
    GetFlags: unsafe extern "system" fn(*mut ClutchCommand, *mut u32) -> HRESULT,
    EnumSubCommands: unsafe extern "system" fn(*mut ClutchCommand, *mut *mut c_void) -> HRESULT,
}

#[repr(C)]
struct ClutchCommand {
    vtbl: *const IExplorerCommandVtbl,
    refs: AtomicU32,
}

static COMMAND_VTBL: IExplorerCommandVtbl = IExplorerCommandVtbl {
    QueryInterface: cmd_query_interface,
    AddRef: cmd_add_ref,
    Release: cmd_release,
    GetTitle: cmd_get_title,
    GetIcon: cmd_get_icon,
    GetToolTip: cmd_get_tooltip,
    GetCanonicalName: cmd_get_canonical_name,
    GetState: cmd_get_state,
    Invoke: cmd_invoke,
    GetFlags: cmd_get_flags,
    EnumSubCommands: cmd_enum_subcommands,
};

unsafe fn alloc_wide(text: &str) -> *mut u16 {
    let units: Vec<u16> = text.encode_utf16().chain(Some(0)).collect();
    let bytes = units.len() * std::mem::size_of::<u16>();
    let mem = unsafe { CoTaskMemAlloc(bytes) } as *mut u16;
    if !mem.is_null() {
        unsafe { ptr::copy_nonoverlapping(units.as_ptr(), mem, units.len()) };
    }
    mem
}

fn clutch_exe_path() -> Option<PathBuf> {
    let module = MODULE.load(Ordering::Relaxed);
    let mut buf = vec![0u16; 32_768];
    let len = unsafe { GetModuleFileNameW(module, buf.as_mut_ptr(), buf.len() as u32) } as usize;
    if len == 0 || len >= buf.len() {
        return None;
    }
    let dll = PathBuf::from(String::from_utf16_lossy(&buf[..len]));
    let dir = dll.parent()?;
    Some(dir.join("Clutch.exe"))
}

unsafe fn extract_paths(items: *mut IShellItemArray) -> Vec<String> {
    if items.is_null() {
        return Vec::new();
    }
    let mut count = 0u32;
    let vtbl = unsafe { &*(*items).vtbl };
    if unsafe { (vtbl.GetCount)(items, &mut count) } != S_OK || count == 0 {
        return Vec::new();
    }
    let mut paths = Vec::with_capacity(count.min(1000) as usize);
    for idx in 0..count.min(1000) {
        let mut item: *mut IShellItem = null_mut();
        if unsafe { (vtbl.GetItemAt)(items, idx, &mut item) } != S_OK || item.is_null() {
            continue;
        }
        let item_vtbl = unsafe { &*(*item).vtbl };
        let mut raw_name: *mut u16 = null_mut();
        if unsafe { (item_vtbl.GetDisplayName)(item, SIGDN_FILESYSPATH, &mut raw_name) } == S_OK
            && !raw_name.is_null()
        {
            let mut len = 0usize;
            while unsafe { *raw_name.add(len) } != 0 {
                len += 1;
            }
            let slice = unsafe { std::slice::from_raw_parts(raw_name, len) };
            let path = String::from_utf16_lossy(slice);
            if !path.is_empty() {
                paths.push(path);
            }
            unsafe { CoTaskMemFree(raw_name as *mut c_void) };
        }
        unsafe { (item_vtbl.Release)(item) };
    }
    paths
}

unsafe extern "system" fn cmd_query_interface(
    this: *mut ClutchCommand,
    riid: *const GUID,
    ppv: *mut *mut c_void,
) -> HRESULT {
    if ppv.is_null() {
        return E_POINTER;
    }
    unsafe { *ppv = null_mut() };
    if riid.is_null() {
        return E_NOINTERFACE;
    }
    let iid = unsafe { *riid };
    if iid == IID_IUNKNOWN || iid == IID_IEXPLORERCOMMAND {
        unsafe { *ppv = this as *mut c_void };
        unsafe { cmd_add_ref(this) };
        S_OK
    } else {
        E_NOINTERFACE
    }
}

unsafe extern "system" fn cmd_add_ref(this: *mut ClutchCommand) -> u32 {
    unsafe { (*this).refs.fetch_add(1, Ordering::Relaxed) + 1 }
}

unsafe extern "system" fn cmd_release(this: *mut ClutchCommand) -> u32 {
    let remaining = unsafe { (*this).refs.fetch_sub(1, Ordering::Release) - 1 };
    if remaining == 0 {
        std::sync::atomic::fence(Ordering::Acquire);
        unsafe { drop(Box::from_raw(this)) };
        LIVE_OBJECTS.fetch_sub(1, Ordering::Relaxed);
    }
    remaining
}

unsafe extern "system" fn cmd_get_title(
    _this: *mut ClutchCommand,
    _items: *mut IShellItemArray,
    ppsz_name: *mut *mut u16,
) -> HRESULT {
    if ppsz_name.is_null() {
        return E_POINTER;
    }
    let ptr = unsafe { alloc_wide("Share with Clutch") };
    if ptr.is_null() {
        return E_OUTOFMEMORY;
    }
    unsafe { *ppsz_name = ptr };
    S_OK
}

unsafe extern "system" fn cmd_get_icon(
    _this: *mut ClutchCommand,
    _items: *mut IShellItemArray,
    ppsz_icon: *mut *mut u16,
) -> HRESULT {
    if ppsz_icon.is_null() {
        return E_POINTER;
    }
    let Some(exe) = clutch_exe_path() else {
        return E_FAIL;
    };
    let spec = format!("{},0", exe.display());
    let ptr = unsafe { alloc_wide(&spec) };
    if ptr.is_null() {
        return E_OUTOFMEMORY;
    }
    unsafe { *ppsz_icon = ptr };
    S_OK
}

unsafe extern "system" fn cmd_get_tooltip(
    _this: *mut ClutchCommand,
    _items: *mut IShellItemArray,
    ppsz_tip: *mut *mut u16,
) -> HRESULT {
    if !ppsz_tip.is_null() {
        unsafe { *ppsz_tip = null_mut() };
    }
    E_NOTIMPL
}

unsafe extern "system" fn cmd_get_canonical_name(
    _this: *mut ClutchCommand,
    pguid: *mut GUID,
) -> HRESULT {
    if pguid.is_null() {
        return E_POINTER;
    }
    unsafe { *pguid = CLSID_CLUTCH };
    S_OK
}

unsafe extern "system" fn cmd_get_state(
    _this: *mut ClutchCommand,
    items: *mut IShellItemArray,
    _ok_to_be_slow: i32,
    state: *mut u32,
) -> HRESULT {
    if state.is_null() {
        return E_POINTER;
    }
    if items.is_null() {
        unsafe { *state = ECS_HIDDEN };
        return S_OK;
    }
    let vtbl = unsafe { &*(*items).vtbl };
    let mut count = 0u32;
    if unsafe { (vtbl.GetCount)(items, &mut count) } != S_OK || count == 0 {
        unsafe { *state = ECS_HIDDEN };
        return S_OK;
    }
    let mut first: *mut IShellItem = null_mut();
    if unsafe { (vtbl.GetItemAt)(items, 0, &mut first) } != S_OK || first.is_null() {
        unsafe { *state = ECS_HIDDEN };
        return S_OK;
    }
    let item_vtbl = unsafe { &*(*first).vtbl };
    let mut raw: *mut u16 = null_mut();
    let has_path = unsafe { (item_vtbl.GetDisplayName)(first, SIGDN_FILESYSPATH, &mut raw) }
        == S_OK
        && !raw.is_null();
    if !raw.is_null() {
        unsafe { CoTaskMemFree(raw as *mut c_void) };
    }
    unsafe { (item_vtbl.Release)(first) };
    unsafe { *state = if has_path { ECS_ENABLED } else { ECS_HIDDEN } };
    S_OK
}

/// Launches `Clutch.exe` outside of the COM surrogate's sparse package identity so the
/// unpackaged WinUI 3 bootstrapper initializes normally and shares the user's activation pipe.
unsafe fn spawn_with_attr(
    wide_exe: &[u16],
    cmdline: &str,
    wide_dir: Option<&[u16]>,
    attr: Option<(usize, *const c_void, usize)>,
) -> bool {
    let mut wide_cmd: Vec<u16> = cmdline.encode_utf16().chain(Some(0)).collect();
    let mut attr_buf: Vec<u64> = Vec::new();
    let mut has_attrs = false;

    if let Some((attr_id, value_ptr, value_size)) = attr {
        let mut attr_size = 0usize;
        unsafe { InitializeProcThreadAttributeList(null_mut(), 1, 0, &mut attr_size) };
        if attr_size > 0 {
            attr_buf = vec![0u64; attr_size.div_ceil(8)];
            let attr_list = attr_buf.as_mut_ptr() as *mut c_void;
            if unsafe { InitializeProcThreadAttributeList(attr_list, 1, 0, &mut attr_size) } != 0 {
                if unsafe {
                    UpdateProcThreadAttribute(
                        attr_list,
                        0,
                        attr_id,
                        value_ptr,
                        value_size,
                        null_mut(),
                        null_mut(),
                    )
                } != 0
                {
                    has_attrs = true;
                } else {
                    unsafe { DeleteProcThreadAttributeList(attr_list) };
                }
            }
        }
        if !has_attrs {
            return false;
        }
    }

    let mut si_ex: STARTUPINFOEXW = unsafe { std::mem::zeroed() };
    si_ex.startup_info.cb = if has_attrs {
        std::mem::size_of::<STARTUPINFOEXW>() as u32
    } else {
        std::mem::size_of::<STARTUPINFOW>() as u32
    };
    if has_attrs {
        si_ex.attribute_list = attr_buf.as_mut_ptr() as *mut c_void;
    }
    let mut pi: PROCESS_INFORMATION = unsafe { std::mem::zeroed() };
    let flags = if has_attrs {
        EXTENDED_STARTUPINFO_PRESENT
    } else {
        0
    };
    let ok = unsafe {
        CreateProcessW(
            wide_exe.as_ptr(),
            wide_cmd.as_mut_ptr(),
            null_mut(),
            null_mut(),
            0,
            flags,
            null_mut(),
            wide_dir.map_or(ptr::null(), |d| d.as_ptr()),
            &raw const si_ex.startup_info,
            &mut pi,
        )
    };
    if has_attrs {
        unsafe { DeleteProcThreadAttributeList(attr_buf.as_mut_ptr() as *mut c_void) };
    }
    if ok != 0 {
        unsafe { AllowSetForegroundWindow(pi.dwProcessId) };
        if !pi.hThread.is_null() {
            unsafe { CloseHandle(pi.hThread) };
        }
        if !pi.hProcess.is_null() {
            unsafe { CloseHandle(pi.hProcess) };
        }
        true
    } else {
        false
    }
}

unsafe fn launch_unpackaged(exe: &std::path::Path, cmdline: &str) -> bool {
    let wide_exe: Vec<u16> = exe
        .as_os_str()
        .to_string_lossy()
        .encode_utf16()
        .chain(Some(0))
        .collect();
    let wide_dir: Option<Vec<u16>> = exe.parent().map(|d| {
        d.as_os_str()
            .to_string_lossy()
            .encode_utf16()
            .chain(Some(0))
            .collect()
    });
    let dir_slice = wide_dir.as_deref();

    unsafe { AllowSetForegroundWindow(ASFW_ANY) };

    // Primary: reparent the spawned Clutch.exe to Explorer (which has no package identity),
    // cleanly escaping dllhost.exe's Clutch.ContextMenu sparse package identity.
    let shell_hwnd = unsafe { GetShellWindow() };
    if !shell_hwnd.is_null() {
        let mut explorer_pid = 0u32;
        unsafe { GetWindowThreadProcessId(shell_hwnd, &mut explorer_pid) };
        if explorer_pid != 0 {
            let parent_handle = unsafe { OpenProcess(PROCESS_CREATE_PROCESS, 0, explorer_pid) };
            if !parent_handle.is_null() {
                let launched = unsafe {
                    spawn_with_attr(
                        &wide_exe,
                        cmdline,
                        dir_slice,
                        Some((
                            PROC_THREAD_ATTRIBUTE_PARENT_PROCESS,
                            (&raw const parent_handle) as *const c_void,
                            std::mem::size_of::<*mut c_void>(),
                        )),
                    )
                };
                unsafe { CloseHandle(parent_handle) };
                if launched {
                    return true;
                }
            }
        }
    }

    // Fallback 1: enable desktop app breakaway for the process tree (without OVERRIDE).
    let policy: u32 = PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_ENABLE_PROCESS_TREE;
    if unsafe {
        spawn_with_attr(
            &wide_exe,
            cmdline,
            dir_slice,
            Some((
                PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY,
                (&raw const policy) as *const c_void,
                std::mem::size_of::<u32>(),
            )),
        )
    } {
        return true;
    }

    // Fallback 2: plain CreateProcessW.
    unsafe { spawn_with_attr(&wide_exe, cmdline, dir_slice, None) }
}

unsafe extern "system" fn cmd_invoke(
    _this: *mut ClutchCommand,
    items: *mut IShellItemArray,
    _pbc: *mut c_void,
) -> HRESULT {
    let Some(exe) = clutch_exe_path() else {
        return E_FAIL;
    };
    let paths = unsafe { extract_paths(items) };
    if paths.is_empty() {
        return S_OK;
    }

    let cmdline = if paths.len() == 1 {
        format!("\"{}\" --explorer \"{}|\"", exe.display(), paths[0])
    } else {
        let temp_dir = std::env::temp_dir().join("Clutch");
        let _ = fs::create_dir_all(&temp_dir);
        let stamp = unsafe { GetTickCount64() };
        let pid = unsafe { GetCurrentProcessId() };
        let list_path = temp_dir.join(format!("select-{pid}-{stamp}.paths"));
        let joined = paths.join("\n");
        if fs::write(&list_path, joined.as_bytes()).is_err() {
            return E_FAIL;
        }
        format!("\"{}\" --paths \"{}\"", exe.display(), list_path.display())
    };

    if unsafe { launch_unpackaged(&exe, &cmdline) } {
        S_OK
    } else {
        E_FAIL
    }
}

unsafe extern "system" fn cmd_get_flags(_this: *mut ClutchCommand, flags: *mut u32) -> HRESULT {
    if flags.is_null() {
        return E_POINTER;
    }
    unsafe { *flags = ECF_DEFAULT };
    S_OK
}

unsafe extern "system" fn cmd_enum_subcommands(
    _this: *mut ClutchCommand,
    pp_enum: *mut *mut c_void,
) -> HRESULT {
    if !pp_enum.is_null() {
        unsafe { *pp_enum = null_mut() };
    }
    E_NOTIMPL
}

// --- Static IClassFactory ---

#[repr(C)]
struct IClassFactoryVtbl {
    QueryInterface:
        unsafe extern "system" fn(*mut ClutchFactory, *const GUID, *mut *mut c_void) -> HRESULT,
    AddRef: unsafe extern "system" fn(*mut ClutchFactory) -> u32,
    Release: unsafe extern "system" fn(*mut ClutchFactory) -> u32,
    CreateInstance: unsafe extern "system" fn(
        *mut ClutchFactory,
        *mut c_void,
        *const GUID,
        *mut *mut c_void,
    ) -> HRESULT,
    LockServer: unsafe extern "system" fn(*mut ClutchFactory, i32) -> HRESULT,
}

#[repr(C)]
struct ClutchFactory {
    vtbl: *const IClassFactoryVtbl,
}

unsafe impl Sync for ClutchFactory {}
unsafe impl Sync for IClassFactoryVtbl {}
unsafe impl Sync for IExplorerCommandVtbl {}

static FACTORY_VTBL: IClassFactoryVtbl = IClassFactoryVtbl {
    QueryInterface: factory_query_interface,
    AddRef: factory_add_ref,
    Release: factory_release,
    CreateInstance: factory_create_instance,
    LockServer: factory_lock_server,
};

static FACTORY: ClutchFactory = ClutchFactory {
    vtbl: &FACTORY_VTBL,
};

unsafe extern "system" fn factory_query_interface(
    this: *mut ClutchFactory,
    riid: *const GUID,
    ppv: *mut *mut c_void,
) -> HRESULT {
    if ppv.is_null() {
        return E_POINTER;
    }
    unsafe { *ppv = null_mut() };
    if riid.is_null() {
        return E_NOINTERFACE;
    }
    let iid = unsafe { *riid };
    if iid == IID_IUNKNOWN || iid == IID_ICLASSFACTORY {
        unsafe { *ppv = this as *mut c_void };
        S_OK
    } else {
        E_NOINTERFACE
    }
}

unsafe extern "system" fn factory_add_ref(_this: *mut ClutchFactory) -> u32 {
    1
}

unsafe extern "system" fn factory_release(_this: *mut ClutchFactory) -> u32 {
    1
}

unsafe extern "system" fn factory_create_instance(
    _this: *mut ClutchFactory,
    outer: *mut c_void,
    riid: *const GUID,
    ppv: *mut *mut c_void,
) -> HRESULT {
    if ppv.is_null() {
        return E_POINTER;
    }
    unsafe { *ppv = null_mut() };
    if !outer.is_null() {
        return CLASS_E_NOAGGREGATION;
    }
    let obj = Box::into_raw(Box::new(ClutchCommand {
        vtbl: &COMMAND_VTBL,
        refs: AtomicU32::new(1),
    }));
    LIVE_OBJECTS.fetch_add(1, Ordering::Relaxed);
    let hr = unsafe { cmd_query_interface(obj, riid, ppv) };
    unsafe { cmd_release(obj) };
    hr
}

unsafe extern "system" fn factory_lock_server(_this: *mut ClutchFactory, lock: i32) -> HRESULT {
    if lock != 0 {
        LIVE_OBJECTS.fetch_add(1, Ordering::Relaxed);
    } else {
        LIVE_OBJECTS.fetch_sub(1, Ordering::Relaxed);
    }
    S_OK
}

// --- DLL Exports ---

/// # Safety
/// Called by the Windows loader when the DLL is attached or detached.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllMain(
    hinst: *mut c_void,
    reason: u32,
    _reserved: *mut c_void,
) -> i32 {
    if reason == DLL_PROCESS_ATTACH {
        MODULE.store(hinst, Ordering::Relaxed);
    }
    1
}

/// # Safety
/// Called by COM with valid pointers `rclsid`, `riid`, and `ppv`.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllGetClassObject(
    rclsid: *const GUID,
    riid: *const GUID,
    ppv: *mut *mut c_void,
) -> HRESULT {
    if ppv.is_null() {
        return E_POINTER;
    }
    unsafe { *ppv = null_mut() };
    if rclsid.is_null() || unsafe { *rclsid } != CLSID_CLUTCH {
        return CLASS_E_CLASSNOTAVAILABLE;
    }
    unsafe { factory_query_interface(&raw const FACTORY as *mut ClutchFactory, riid, ppv) }
}

/// # Safety
/// Called by COM to determine whether the in-process DLL can be unloaded.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllCanUnloadNow() -> HRESULT {
    if LIVE_OBJECTS.load(Ordering::Relaxed) == 0 {
        S_OK
    } else {
        S_FALSE
    }
}
