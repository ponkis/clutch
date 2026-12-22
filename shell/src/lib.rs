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
const CLSCTX_LOCAL_SERVER: u32 = 4;
const SWC_DESKTOP: i32 = 0x8;
const SWFO_NEEDDISPATCH: i32 = 0x1;
const SVGIO_BACKGROUND: u32 = 0;
const VT_EMPTY: u16 = 0;
const VT_I4: u16 = 3;
const VT_BSTR: u16 = 8;
const SW_SHOWNORMAL: i32 = 1;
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

// {9BA05972-F6A8-11CF-A442-00A0C90A8F39}
const CLSID_SHELLWINDOWS: GUID = GUID {
    data1: 0x9BA0_5972,
    data2: 0xF6A8,
    data3: 0x11CF,
    data4: [0xA4, 0x42, 0x00, 0xA0, 0xC9, 0x0A, 0x8F, 0x39],
};

// {85CB6900-4D95-11CF-960C-0080C7F4EE85}
const IID_ISHELLWINDOWS: GUID = GUID {
    data1: 0x85CB_6900,
    data2: 0x4D95,
    data3: 0x11CF,
    data4: [0x96, 0x0C, 0x00, 0x80, 0xC7, 0xF4, 0xEE, 0x85],
};

// {6D5140C1-7436-11CE-8034-00AA006009FA}
const IID_ISERVICEPROVIDER: GUID = GUID {
    data1: 0x6D51_40C1,
    data2: 0x7436,
    data3: 0x11CE,
    data4: [0x80, 0x34, 0x00, 0xAA, 0x00, 0x60, 0x09, 0xFA],
};

// {4C96BE40-915C-11CF-99D3-00AA004AE837}
const SID_STOPLEVELBROWSER: GUID = GUID {
    data1: 0x4C96_BE40,
    data2: 0x915C,
    data3: 0x11CF,
    data4: [0x99, 0xD3, 0x00, 0xAA, 0x00, 0x4A, 0xE8, 0x37],
};

// {000214E2-0000-0000-C000-000000000046}
const IID_ISHELLBROWSER: GUID = GUID {
    data1: 0x0002_14E2,
    data2: 0x0000,
    data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

// {00020400-0000-0000-C000-000000000046}
const IID_IDISPATCH: GUID = GUID {
    data1: 0x0002_0400,
    data2: 0x0000,
    data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

// {E7A1AF80-4D96-11CF-960C-0080C7F4EE85}
const IID_ISHELLFOLDERVIEWDUAL: GUID = GUID {
    data1: 0xE7A1_AF80,
    data2: 0x4D96,
    data3: 0x11CF,
    data4: [0x96, 0x0C, 0x00, 0x80, 0xC7, 0xF4, 0xEE, 0x85],
};

// {A4C6892C-3BA9-11D2-9DEA-00C04FB16162}
const IID_ISHELLDISPATCH2: GUID = GUID {
    data1: 0xA4C6_892C,
    data2: 0x3BA9,
    data3: 0x11D2,
    data4: [0x9D, 0xEA, 0x00, 0xC0, 0x4F, 0xB1, 0x61, 0x62],
};

static MODULE: AtomicPtr<c_void> = AtomicPtr::new(null_mut());
static LIVE_OBJECTS: AtomicU32 = AtomicU32::new(0);

#[repr(C)]
#[derive(Clone, Copy)]
struct VARIANT {
    vt: u16,
    r1: u16,
    r2: u16,
    r3: u16,
    data: u64,
    pad: u64,
}

impl VARIANT {
    const fn empty() -> Self {
        Self {
            vt: VT_EMPTY,
            r1: 0,
            r2: 0,
            r3: 0,
            data: 0,
            pad: 0,
        }
    }

    const fn i4(val: i32) -> Self {
        Self {
            vt: VT_I4,
            r1: 0,
            r2: 0,
            r3: 0,
            data: val as u32 as u64,
            pad: 0,
        }
    }

    fn bstr(ptr: *mut u16) -> Self {
        Self {
            vt: VT_BSTR,
            r1: 0,
            r2: 0,
            r3: 0,
            data: ptr as usize as u64,
            pad: 0,
        }
    }
}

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
    fn CoCreateInstance(
        rclsid: *const GUID,
        outer: *mut c_void,
        cls_ctx: u32,
        riid: *const GUID,
        ppv: *mut *mut c_void,
    ) -> HRESULT;
}

#[link(name = "oleaut32")]
unsafe extern "system" {
    fn SysAllocStringLen(str_in: *const u16, ui: u32) -> *mut u16;
    fn SysFreeString(bstr: *mut u16);
}

#[link(name = "user32")]
unsafe extern "system" {
    fn AllowSetForegroundWindow(dwProcessId: u32) -> i32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetModuleFileNameW(hModule: *mut c_void, lpFilename: *mut u16, nSize: u32) -> u32;
    fn GetCurrentProcessId() -> u32;
    fn GetTickCount64() -> u64;
    fn CloseHandle(hObject: *mut c_void) -> i32;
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

// --- Client-side Explorer COM vtables (for unpackaged launch via explorer.exe) ---

#[repr(C)]
struct IUnknownObj {
    vtbl: *const IUnknownVtbl,
}

#[repr(C)]
struct IUnknownVtbl {
    QueryInterface:
        unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> HRESULT,
    AddRef: unsafe extern "system" fn(*mut c_void) -> u32,
    Release: unsafe extern "system" fn(*mut c_void) -> u32,
}

#[repr(C)]
struct IShellWindowsVtbl {
    _base: [*const c_void; 15], // IUnknown(3) + IDispatch(4) + 8 methods before FindWindowSW
    FindWindowSW: unsafe extern "system" fn(
        *mut IShellWindows,
        *const VARIANT,
        *const VARIANT,
        i32,
        *mut i32,
        i32,
        *mut *mut c_void,
    ) -> HRESULT,
}

#[repr(C)]
struct IShellWindows {
    vtbl: *const IShellWindowsVtbl,
}

#[repr(C)]
struct IServiceProviderVtbl {
    _base: [*const c_void; 3],
    QueryService: unsafe extern "system" fn(
        *mut IServiceProvider,
        *const GUID,
        *const GUID,
        *mut *mut c_void,
    ) -> HRESULT,
}

#[repr(C)]
struct IServiceProvider {
    vtbl: *const IServiceProviderVtbl,
}

#[repr(C)]
struct IShellBrowserVtbl {
    _base: [*const c_void; 15], // IUnknown(3) + IOleWindow(2) + 10 methods before QueryActiveShellView
    QueryActiveShellView:
        unsafe extern "system" fn(*mut IShellBrowser, *mut *mut IShellView) -> HRESULT,
}

#[repr(C)]
struct IShellBrowser {
    vtbl: *const IShellBrowserVtbl,
}

#[repr(C)]
struct IShellViewVtbl {
    _base: [*const c_void; 15], // IUnknown(3) + IOleWindow(2) + 10 methods before GetItemObject
    GetItemObject:
        unsafe extern "system" fn(*mut IShellView, u32, *const GUID, *mut *mut c_void) -> HRESULT,
}

#[repr(C)]
struct IShellView {
    vtbl: *const IShellViewVtbl,
}

#[repr(C)]
struct IShellFolderViewDualVtbl {
    _base: [*const c_void; 7], // IUnknown(3) + IDispatch(4)
    get_Application:
        unsafe extern "system" fn(*mut IShellFolderViewDual, *mut *mut c_void) -> HRESULT,
}

#[repr(C)]
struct IShellFolderViewDual {
    vtbl: *const IShellFolderViewDualVtbl,
}

#[repr(C)]
struct IShellDispatch2Vtbl {
    _base: [*const c_void; 31], // IUnknown(3) + IDispatch(4) + IShellDispatch(23) + IsRestricted(1)
    ShellExecute: unsafe extern "system" fn(
        *mut IShellDispatch2,
        *mut u16,
        VARIANT,
        VARIANT,
        VARIANT,
        VARIANT,
    ) -> HRESULT,
}

#[repr(C)]
struct IShellDispatch2 {
    vtbl: *const IShellDispatch2Vtbl,
}

unsafe fn com_release(ptr: *mut c_void) {
    if !ptr.is_null() {
        let obj = ptr as *mut IUnknownObj;
        unsafe { ((*(*obj).vtbl).Release)(ptr) };
    }
}

unsafe fn com_qi(ptr: *mut c_void, riid: *const GUID) -> *mut c_void {
    if ptr.is_null() {
        return null_mut();
    }
    let mut out: *mut c_void = null_mut();
    let obj = ptr as *mut IUnknownObj;
    if unsafe { ((*(*obj).vtbl).QueryInterface)(ptr, riid, &mut out) } == S_OK {
        out
    } else {
        null_mut()
    }
}

unsafe fn alloc_bstr(text: &str) -> *mut u16 {
    let units: Vec<u16> = text.encode_utf16().collect();
    unsafe { SysAllocStringLen(units.as_ptr(), units.len() as u32) }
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

/// Asks `explorer.exe` via COM (`IShellWindows` → `IShellDispatch2::ShellExecute`) to launch
/// `Clutch.exe` from outside `dllhost.exe`'s sparse package identity so the unpackaged WinUI 3
/// bootstrapper initializes normally instead of failing with `ERROR_NOT_SUPPORTED (0x80070032)`.
unsafe fn launch_via_explorer(exe: &std::path::Path, args: &str) -> bool {
    let mut sw_raw: *mut c_void = null_mut();
    if unsafe {
        CoCreateInstance(
            &CLSID_SHELLWINDOWS,
            null_mut(),
            CLSCTX_LOCAL_SERVER,
            &IID_ISHELLWINDOWS,
            &mut sw_raw,
        )
    } != S_OK
        || sw_raw.is_null()
    {
        return false;
    }

    let mut launched = false;
    let sw = sw_raw as *mut IShellWindows;
    let loc = VARIANT::i4(0); // CSIDL_DESKTOP
    let empty = VARIANT::empty();
    let mut hwnd = 0i32;
    let mut disp_raw: *mut c_void = null_mut();
    if unsafe {
        ((*(*sw).vtbl).FindWindowSW)(
            sw,
            &loc,
            &empty,
            SWC_DESKTOP,
            &mut hwnd,
            SWFO_NEEDDISPATCH,
            &mut disp_raw,
        )
    } == S_OK
        && !disp_raw.is_null()
    {
        let sp_raw = unsafe { com_qi(disp_raw, &IID_ISERVICEPROVIDER) };
        if !sp_raw.is_null() {
            let sp = sp_raw as *mut IServiceProvider;
            let mut browser_raw: *mut c_void = null_mut();
            if unsafe {
                ((*(*sp).vtbl).QueryService)(
                    sp,
                    &SID_STOPLEVELBROWSER,
                    &IID_ISHELLBROWSER,
                    &mut browser_raw,
                )
            } == S_OK
                && !browser_raw.is_null()
            {
                let browser = browser_raw as *mut IShellBrowser;
                let mut view: *mut IShellView = null_mut();
                if unsafe { ((*(*browser).vtbl).QueryActiveShellView)(browser, &mut view) } == S_OK
                    && !view.is_null()
                {
                    let mut bg_disp: *mut c_void = null_mut();
                    if unsafe {
                        ((*(*view).vtbl).GetItemObject)(
                            view,
                            SVGIO_BACKGROUND,
                            &IID_IDISPATCH,
                            &mut bg_disp,
                        )
                    } == S_OK
                        && !bg_disp.is_null()
                    {
                        let folder_raw = unsafe { com_qi(bg_disp, &IID_ISHELLFOLDERVIEWDUAL) };
                        if !folder_raw.is_null() {
                            let folder = folder_raw as *mut IShellFolderViewDual;
                            let mut app_raw: *mut c_void = null_mut();
                            if unsafe { ((*(*folder).vtbl).get_Application)(folder, &mut app_raw) }
                                == S_OK
                                && !app_raw.is_null()
                            {
                                let shell2_raw = unsafe { com_qi(app_raw, &IID_ISHELLDISPATCH2) };
                                if !shell2_raw.is_null() {
                                    let shell2 = shell2_raw as *mut IShellDispatch2;
                                    let bstr_exe = unsafe { alloc_bstr(&exe.to_string_lossy()) };
                                    let bstr_args = unsafe { alloc_bstr(args) };
                                    let bstr_dir = exe
                                        .parent()
                                        .map(|d| unsafe { alloc_bstr(&d.to_string_lossy()) })
                                        .unwrap_or(null_mut());
                                    let bstr_open = unsafe { alloc_bstr("open") };
                                    if !bstr_exe.is_null()
                                        && !bstr_args.is_null()
                                        && !bstr_open.is_null()
                                    {
                                        let v_args = VARIANT::bstr(bstr_args);
                                        let v_dir = if bstr_dir.is_null() {
                                            VARIANT::empty()
                                        } else {
                                            VARIANT::bstr(bstr_dir)
                                        };
                                        let v_op = VARIANT::bstr(bstr_open);
                                        let v_show = VARIANT::i4(SW_SHOWNORMAL);
                                        launched = unsafe {
                                            ((*(*shell2).vtbl).ShellExecute)(
                                                shell2, bstr_exe, v_args, v_dir, v_op, v_show,
                                            )
                                        } == S_OK;
                                    }
                                    if !bstr_open.is_null() {
                                        unsafe { SysFreeString(bstr_open) };
                                    }
                                    if !bstr_dir.is_null() {
                                        unsafe { SysFreeString(bstr_dir) };
                                    }
                                    if !bstr_args.is_null() {
                                        unsafe { SysFreeString(bstr_args) };
                                    }
                                    if !bstr_exe.is_null() {
                                        unsafe { SysFreeString(bstr_exe) };
                                    }
                                    unsafe { com_release(shell2_raw) };
                                }
                                unsafe { com_release(app_raw) };
                            }
                            unsafe { com_release(folder_raw) };
                        }
                        unsafe { com_release(bg_disp) };
                    }
                    unsafe { com_release(view as *mut c_void) };
                }
                unsafe { com_release(browser_raw) };
            }
            unsafe { com_release(sp_raw) };
        }
        unsafe { com_release(disp_raw) };
    }
    unsafe { com_release(sw_raw) };
    launched
}

unsafe fn launch_direct_fallback(exe: &std::path::Path, args: &str) -> bool {
    let cmdline = format!("\"{}\" {args}", exe.display());
    let wide_exe: Vec<u16> = exe
        .as_os_str()
        .to_string_lossy()
        .encode_utf16()
        .chain(Some(0))
        .collect();
    let mut wide_cmd: Vec<u16> = cmdline.encode_utf16().chain(Some(0)).collect();
    let wide_dir: Option<Vec<u16>> = exe.parent().map(|d| {
        d.as_os_str()
            .to_string_lossy()
            .encode_utf16()
            .chain(Some(0))
            .collect()
    });
    let mut si: STARTUPINFOW = unsafe { std::mem::zeroed() };
    si.cb = std::mem::size_of::<STARTUPINFOW>() as u32;
    let mut pi: PROCESS_INFORMATION = unsafe { std::mem::zeroed() };
    let ok = unsafe {
        CreateProcessW(
            wide_exe.as_ptr(),
            wide_cmd.as_mut_ptr(),
            null_mut(),
            null_mut(),
            0,
            0,
            null_mut(),
            wide_dir.as_ref().map_or(ptr::null(), |d| d.as_ptr()),
            &raw const si,
            &mut pi,
        )
    };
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

    let args = if paths.len() == 1 {
        format!("--explorer \"{}|\"", paths[0])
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
        format!("--paths \"{}\"", list_path.display())
    };

    unsafe { AllowSetForegroundWindow(ASFW_ANY) };
    if unsafe { launch_via_explorer(&exe, &args) } || unsafe { launch_direct_fallback(&exe, &args) }
    {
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
