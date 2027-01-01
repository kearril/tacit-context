use crate::icons::render_icon;
use crate::menu::{
    ID_START, ID_STOP, ID_TOGGLE_SERVICE, Locale, MenuModel, ToggleAction, TrayMenuWidgets,
    format_alert_available, format_alert_up_to_date, strings,
};
use crate::state::{TraySnapshot, UpdateNotice};
use std::process::Command;
use std::sync::mpsc::Receiver;
use tray_icon::menu::MenuEvent;
use tray_icon::{TrayIcon, TrayIconBuilder};

#[derive(Debug)]
pub enum UiMessage {
    Update(TraySnapshot),
    UpdateAlert(UpdateNotice),
    ErrorAlert(String),
    Quit,
}

pub fn attach_parent_console() {
    #[cfg(target_os = "windows")]
    unsafe {
        use windows_sys::Win32::System::Console::{ATTACH_PARENT_PROCESS, AttachConsole};
        let _ = AttachConsole(ATTACH_PARENT_PROCESS);
    }
}

pub fn configure_no_window(cmd: &mut Command) {
    #[cfg(target_os = "windows")]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        cmd.creation_flags(CREATE_NO_WINDOW);
    }
    #[cfg(not(target_os = "windows"))]
    let _ = cmd;
}

#[cfg(target_os = "windows")]
const WINDOWS_RUN_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
#[cfg(target_os = "windows")]
const WINDOWS_TRAY_RUN_VALUE: &str = "TacitContextTray";

#[cfg(target_os = "windows")]
pub fn find_tcp_listener_pid(port: u16) -> Result<Option<u32>, String> {
    use windows_sys::Win32::Foundation::{ERROR_INSUFFICIENT_BUFFER, NO_ERROR};
    use windows_sys::Win32::NetworkManagement::IpHelper::{
        GetExtendedTcpTable, MIB_TCP6ROW_OWNER_PID, MIB_TCP6TABLE_OWNER_PID, MIB_TCPROW_OWNER_PID,
        MIB_TCPTABLE_OWNER_PID, TCP_TABLE_OWNER_PID_LISTENER,
    };
    use windows_sys::Win32::Networking::WinSock::{AF_INET, AF_INET6};

    fn query_table(af: u32) -> Result<(Vec<u32>, usize), String> {
        let mut size: u32 = 0;
        for _ in 0..5 {
            let len_u32 = (size as usize).div_ceil(std::mem::size_of::<u32>());
            let mut buffer = vec![0u32; len_u32];
            let mut buf_bytes = (len_u32 * std::mem::size_of::<u32>()) as u32;
            let ptr = if buf_bytes == 0 {
                std::ptr::null_mut()
            } else {
                buffer.as_mut_ptr() as *mut core::ffi::c_void
            };
            let rc = unsafe {
                GetExtendedTcpTable(ptr, &mut buf_bytes, 0, af, TCP_TABLE_OWNER_PID_LISTENER, 0)
            };
            if rc == NO_ERROR {
                let valid_bytes = (buf_bytes as usize).min(len_u32 * std::mem::size_of::<u32>());
                return Ok((buffer, valid_bytes));
            }
            if rc != ERROR_INSUFFICIENT_BUFFER {
                return Err(format!(
                    "GetExtendedTcpTable(af={af}) failed with code {rc}"
                ));
            }
            size = buf_bytes;
        }
        Err(format!(
            "GetExtendedTcpTable(af={af}) repeatedly returned ERROR_INSUFFICIENT_BUFFER"
        ))
    }

    let mut v4_err = None;
    match query_table(AF_INET as u32) {
        Ok((v4, byte_len)) => {
            let count_off = std::mem::offset_of!(MIB_TCPTABLE_OWNER_PID, dwNumEntries);
            let header = std::mem::offset_of!(MIB_TCPTABLE_OWNER_PID, table);
            let row_size = std::mem::size_of::<MIB_TCPROW_OWNER_PID>();
            if byte_len >= header {
                let base = v4.as_ptr().cast::<u8>();
                let count = unsafe { base.add(count_off).cast::<u32>().read_unaligned() } as usize;
                if header.saturating_add(count.saturating_mul(row_size)) <= byte_len {
                    for i in 0..count {
                        let row = unsafe {
                            base.add(header + i * row_size)
                                .cast::<MIB_TCPROW_OWNER_PID>()
                                .read_unaligned()
                        };
                        if u16::from_be(row.dwLocalPort as u16) == port {
                            return Ok(Some(row.dwOwningPid));
                        }
                    }
                }
            }
        }
        Err(err) => v4_err = Some(err),
    }

    let mut v6_err = None;
    match query_table(AF_INET6 as u32) {
        Ok((v6, byte_len)) => {
            let count_off = std::mem::offset_of!(MIB_TCP6TABLE_OWNER_PID, dwNumEntries);
            let header = std::mem::offset_of!(MIB_TCP6TABLE_OWNER_PID, table);
            let row_size = std::mem::size_of::<MIB_TCP6ROW_OWNER_PID>();
            if byte_len >= header {
                let base = v6.as_ptr().cast::<u8>();
                let count = unsafe { base.add(count_off).cast::<u32>().read_unaligned() } as usize;
                if header.saturating_add(count.saturating_mul(row_size)) <= byte_len {
                    for i in 0..count {
                        let row = unsafe {
                            base.add(header + i * row_size)
                                .cast::<MIB_TCP6ROW_OWNER_PID>()
                                .read_unaligned()
                        };
                        if u16::from_be(row.dwLocalPort as u16) == port {
                            return Ok(Some(row.dwOwningPid));
                        }
                    }
                }
            }
        }
        Err(err) => v6_err = Some(err),
    }

    if let Some(err) = v4_err.or(v6_err) {
        Err(err)
    } else {
        Ok(None)
    }
}

#[cfg(target_os = "windows")]
pub fn windows_query_autostart() -> Option<String> {
    use windows_sys::Win32::Foundation::ERROR_SUCCESS;
    use windows_sys::Win32::System::Registry::{HKEY_CURRENT_USER, RRF_RT_REG_SZ, RegGetValueW};

    let subkey: Vec<u16> = WINDOWS_RUN_KEY
        .encode_utf16()
        .chain(std::iter::once(0))
        .collect();
    let value_name: Vec<u16> = WINDOWS_TRAY_RUN_VALUE
        .encode_utf16()
        .chain(std::iter::once(0))
        .collect();

    let mut size: u32 = 0;
    let status = unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            subkey.as_ptr(),
            value_name.as_ptr(),
            RRF_RT_REG_SZ,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            &mut size,
        )
    };
    if status != ERROR_SUCCESS || size == 0 {
        return None;
    }

    let mut buf = vec![0u16; (size as usize).div_ceil(2)];
    let status = unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            subkey.as_ptr(),
            value_name.as_ptr(),
            RRF_RT_REG_SZ,
            std::ptr::null_mut(),
            buf.as_mut_ptr() as *mut core::ffi::c_void,
            &mut size,
        )
    };
    if status != ERROR_SUCCESS {
        return None;
    }
    let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    Some(String::from_utf16_lossy(&buf[..end]))
}

#[cfg(target_os = "windows")]
pub fn windows_set_autostart(command: Option<&str>) -> Result<(), String> {
    use windows_sys::Win32::Foundation::{ERROR_FILE_NOT_FOUND, ERROR_SUCCESS};
    use windows_sys::Win32::System::Registry::{
        HKEY_CURRENT_USER, REG_SZ, RegDeleteKeyValueW, RegSetKeyValueW,
    };

    let subkey: Vec<u16> = WINDOWS_RUN_KEY
        .encode_utf16()
        .chain(std::iter::once(0))
        .collect();
    let value_name: Vec<u16> = WINDOWS_TRAY_RUN_VALUE
        .encode_utf16()
        .chain(std::iter::once(0))
        .collect();

    if let Some(cmd) = command {
        let wide: Vec<u16> = cmd.encode_utf16().chain(std::iter::once(0)).collect();
        let byte_len = (wide.len() * std::mem::size_of::<u16>()) as u32;
        let rc = unsafe {
            RegSetKeyValueW(
                HKEY_CURRENT_USER,
                subkey.as_ptr(),
                value_name.as_ptr(),
                REG_SZ,
                wide.as_ptr() as *const core::ffi::c_void,
                byte_len,
            )
        };
        if rc != ERROR_SUCCESS {
            return Err(format!("Failed to write HKCU Run autostart (error {rc})"));
        }
    } else {
        let rc =
            unsafe { RegDeleteKeyValueW(HKEY_CURRENT_USER, subkey.as_ptr(), value_name.as_ptr()) };
        if rc != ERROR_SUCCESS && rc != ERROR_FILE_NOT_FOUND {
            return Err(format!("Failed to delete HKCU Run autostart (error {rc})"));
        }
    }
    Ok(())
}

#[cfg(target_os = "macos")]
pub fn detect_locale() -> Locale {
    use objc2_foundation::NSLocale;
    let langs = NSLocale::preferredLanguages();
    if let Some(first) = langs.firstObject() {
        return Locale::from_tag(&first.to_string());
    }
    Locale::En
}

#[cfg(target_os = "windows")]
pub fn detect_locale() -> Locale {
    use windows_sys::Win32::Globalization::GetUserDefaultUILanguage;
    let lang_id = unsafe { GetUserDefaultUILanguage() };
    // Primary language ID 0x04 corresponds to LANG_CHINESE.
    if (lang_id & 0x03FF) == 0x04 {
        Locale::Zh
    } else {
        Locale::En
    }
}

#[cfg(target_os = "linux")]
pub fn detect_locale() -> Locale {
    crate::menu::resolve_posix_locale(
        std::env::var("LC_ALL").ok().as_deref(),
        std::env::var("LC_MESSAGES").ok().as_deref(),
        std::env::var("LANG").ok().as_deref(),
        std::env::var("LANGUAGE").ok().as_deref(),
    )
}

fn dispatch_menu_event(id: String, last_model: &MenuModel, on_menu_event: &impl Fn(String)) {
    if id == ID_TOGGLE_SERVICE {
        match last_model.toggle_action {
            ToggleAction::Start => on_menu_event(ID_START.to_string()),
            ToggleAction::Stop => on_menu_event(ID_STOP.to_string()),
            ToggleAction::Disabled => {}
        }
    } else {
        on_menu_event(id);
    }
}

fn drain_ui_messages(
    ui_rx: &Receiver<UiMessage>,
) -> (
    Vec<TraySnapshot>,
    Option<UpdateNotice>,
    Option<String>,
    bool,
) {
    let mut snapshots = Vec::new();
    let mut alert = None;
    let mut error_alert = None;
    let mut quit = false;
    while let Ok(msg) = ui_rx.try_recv() {
        match msg {
            UiMessage::Update(snapshot) => snapshots.push(snapshot),
            UiMessage::UpdateAlert(notice) => alert = Some(notice),
            UiMessage::ErrorAlert(err) => error_alert = Some(err),
            UiMessage::Quit => quit = true,
        }
    }
    (snapshots, alert, error_alert, quit)
}

fn build_tray(
    initial: &TraySnapshot,
    locale: Locale,
    guid: u128,
) -> Result<(TrayIcon, TrayMenuWidgets, MenuModel), Box<dyn std::error::Error>> {
    let model = MenuModel::from_snapshot(initial, locale);
    let widgets = TrayMenuWidgets::build(&model, locale)?;
    let (icon, is_template) =
        render_icon(initial.icon_badge(), cfg!(target_os = "macos")).into_tray_icon()?;

    let builder = TrayIconBuilder::new()
        .with_menu(Box::new(widgets.menu.clone()))
        .with_tooltip(&model.tooltip)
        .with_menu_on_left_click(true);

    #[cfg(target_os = "windows")]
    let builder = builder.with_guid(guid);
    #[cfg(not(target_os = "windows"))]
    let _ = guid;

    #[cfg(target_os = "macos")]
    let builder = if is_template {
        builder.with_icon_templated(icon)
    } else {
        builder.with_icon(icon)
    };
    #[cfg(not(target_os = "macos"))]
    let builder = {
        let _ = is_template;
        builder.with_icon(icon)
    };

    let tray = builder.build()?;
    Ok((tray, widgets, model))
}

fn apply_snapshot(
    tray: &TrayIcon,
    guid: u128,
    widgets: &mut TrayMenuWidgets,
    last_model: &mut MenuModel,
    last_badge: &mut crate::icons::IconBadge,
    snapshot: &TraySnapshot,
    locale: Locale,
) {
    let model = MenuModel::from_snapshot(snapshot, locale);
    if model != *last_model {
        widgets.apply(&model);
        #[cfg(target_os = "windows")]
        win_notify::set_tooltip(tray.window_handle(), guid, &model.tooltip);
        #[cfg(not(target_os = "windows"))]
        {
            let _ = guid;
            let _ = tray.set_tooltip(Some(&model.tooltip));
        }
        *last_model = model;
    } else {
        // Native CheckMenuItem flips visually on click; always resync so failed toggles revert immediately.
        widgets.sync_start_at_login(model.start_at_login_checked);
    }

    let badge = snapshot.icon_badge();
    if badge != *last_badge
        && let Ok((icon, is_template)) =
            render_icon(badge, cfg!(target_os = "macos")).into_tray_icon()
    {
        #[cfg(target_os = "macos")]
        if is_template {
            let _ = tray.set_icon_templated(Some(icon));
        } else {
            let _ = tray.set_icon(Some(icon));
        }
        #[cfg(not(target_os = "macos"))]
        {
            let _ = is_template;
            let _ = tray.set_icon(Some(icon));
        }
        *last_badge = badge;
    }
}

#[cfg(target_os = "windows")]
mod win_notify {
    use std::cell::RefCell;
    use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, WPARAM};
    use windows_sys::Win32::UI::Shell::{
        DefSubclassProc, NIF_GUID, NIF_INFO, NIF_TIP, NIIF_INFO, NIIF_WARNING, NIM_MODIFY,
        NIN_BALLOONHIDE, NIN_BALLOONTIMEOUT, NIN_BALLOONUSERCLICK, NOTIFYICONDATAW,
        RemoveWindowSubclass, SetWindowSubclass, Shell_NotifyIconW,
    };
    use windows_sys::core::GUID;

    // Matches tray-icon 0.29's internal WM_USER_TRAYICON message on Windows.
    const TRAY_CALLBACK_MSG: u32 = 6002;
    const BALLOON_SUBCLASS_ID: usize = 0x5441_4349;

    thread_local! {
        static CLICK_URL: RefCell<Option<String>> = const { RefCell::new(None) };
    }

    fn copy_utf16(dst: &mut [u16], text: &str) {
        let truncated = crate::state::truncate_utf16(text, dst.len());
        dst.fill(0);
        for (i, unit) in truncated.encode_utf16().enumerate() {
            dst[i] = unit;
        }
    }

    unsafe extern "system" fn subclass_proc(
        hwnd: HWND,
        msg: u32,
        wparam: WPARAM,
        lparam: LPARAM,
        _uid_subclass: usize,
        _dw_ref_data: usize,
    ) -> LRESULT {
        if msg == TRAY_CALLBACK_MSG {
            let event = (lparam as u32) & 0xFFFF;
            if event == NIN_BALLOONUSERCLICK {
                let url = CLICK_URL.with(|slot| slot.borrow_mut().take());
                if let Some(url) = url {
                    let _ = open::that(url);
                }
                return 0;
            }
            if event == NIN_BALLOONTIMEOUT || event == NIN_BALLOONHIDE {
                CLICK_URL.with(|slot| *slot.borrow_mut() = None);
                return 0;
            }
        }
        unsafe { DefSubclassProc(hwnd, msg, wparam, lparam) }
    }

    pub fn install_click_handler(hwnd: HWND) {
        unsafe {
            let _ = SetWindowSubclass(hwnd, Some(subclass_proc), BALLOON_SUBCLASS_ID, 0);
        }
    }

    pub fn remove_click_handler(hwnd: HWND) {
        CLICK_URL.with(|slot| *slot.borrow_mut() = None);
        unsafe {
            let _ = RemoveWindowSubclass(hwnd, Some(subclass_proc), BALLOON_SUBCLASS_ID);
        }
    }

    // tray-icon 0.29 omits NIF_GUID in TrayIcon::set_tooltip, which makes Shell_NotifyIconW fail
    // for icons registered with with_guid. Update the tooltip directly with NIF_GUID | NIF_TIP.
    pub fn set_tooltip(hwnd: HWND, guid_u128: u128, text: &str) {
        let mut nid = NOTIFYICONDATAW {
            cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: hwnd,
            uFlags: NIF_GUID | NIF_TIP,
            guidItem: GUID::from_u128(guid_u128),
            ..unsafe { std::mem::zeroed() }
        };
        copy_utf16(&mut nid.szTip, text);
        unsafe {
            let _ = Shell_NotifyIconW(NIM_MODIFY, &nid);
        }
    }

    pub fn show_balloon(
        hwnd: HWND,
        guid_u128: u128,
        title: &str,
        body: &str,
        warning: bool,
        click_url: Option<&str>,
    ) {
        CLICK_URL.with(|slot| *slot.borrow_mut() = click_url.map(str::to_string));

        let guid = GUID::from_u128(guid_u128);
        let mut nid = NOTIFYICONDATAW {
            cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: hwnd,
            uFlags: NIF_GUID | NIF_INFO,
            guidItem: guid,
            dwInfoFlags: if warning { NIIF_WARNING } else { NIIF_INFO },
            ..unsafe { std::mem::zeroed() }
        };
        copy_utf16(&mut nid.szInfoTitle, title);
        copy_utf16(&mut nid.szInfo, body);
        unsafe {
            let _ = Shell_NotifyIconW(NIM_MODIFY, &nid);
        }
    }
}

#[cfg(target_os = "macos")]
fn show_update_alert(
    mtm: objc2::MainThreadMarker,
    app: &objc2_app_kit::NSApplication,
    notice: &UpdateNotice,
    locale: Locale,
) {
    use objc2::AnyThread;
    use objc2_app_kit::{
        NSAlert, NSAlertFirstButtonReturn, NSAlertStyle, NSFloatingWindowLevel, NSImage,
    };
    use objc2_foundation::{NSData, NSString};

    const APP_ICON_PNG: &[u8] = include_bytes!("../assets/app-icon.png");

    let t = strings(locale);
    let alert = NSAlert::new(mtm);
    alert.setMessageText(&NSString::from_str(t.alert_title));
    let data = NSData::with_bytes(APP_ICON_PNG);
    if let Some(icon) = NSImage::initWithData(NSImage::alloc(), &data) {
        unsafe {
            alert.setIcon(Some(&icon));
        }
    }

    let open_url = match notice {
        UpdateNotice::Available {
            version,
            current,
            url,
        } => {
            alert.setAlertStyle(NSAlertStyle::Informational);
            alert.setInformativeText(&NSString::from_str(&format_alert_available(
                locale, version, current,
            )));
            alert.addButtonWithTitle(&NSString::from_str(t.alert_open_release));
            alert.addButtonWithTitle(&NSString::from_str(t.alert_later));
            Some(url.as_str())
        }
        UpdateNotice::UpToDate { version } => {
            alert.setAlertStyle(NSAlertStyle::Informational);
            alert.setInformativeText(&NSString::from_str(&format_alert_up_to_date(
                locale, version,
            )));
            alert.addButtonWithTitle(&NSString::from_str(t.alert_ok));
            None
        }
        UpdateNotice::Failed => {
            alert.setAlertStyle(NSAlertStyle::Warning);
            alert.setInformativeText(&NSString::from_str(t.alert_failed_body));
            alert.addButtonWithTitle(&NSString::from_str(t.alert_ok));
            None
        }
    };

    let window = alert.window();
    window.setLevel(NSFloatingWindowLevel);
    app.activate();
    let response = alert.runModal();
    if let Some(url) = open_url
        && response == NSAlertFirstButtonReturn
    {
        let _ = open::that(url);
    }
}

#[cfg(target_os = "macos")]
fn show_error_alert(
    mtm: objc2::MainThreadMarker,
    app: &objc2_app_kit::NSApplication,
    message: &str,
    locale: Locale,
) {
    use objc2_app_kit::{NSAlert, NSAlertStyle, NSFloatingWindowLevel};
    use objc2_foundation::NSString;

    let t = strings(locale);
    let alert = NSAlert::new(mtm);
    alert.setAlertStyle(NSAlertStyle::Warning);
    alert.setMessageText(&NSString::from_str("TacitContext"));
    alert.setInformativeText(&NSString::from_str(message));
    alert.addButtonWithTitle(&NSString::from_str(t.alert_ok));
    alert.window().setLevel(NSFloatingWindowLevel);
    app.activate();
    let _ = alert.runModal();
}

#[cfg(target_os = "windows")]
fn show_update_alert(tray: &TrayIcon, guid: u128, notice: &UpdateNotice, locale: Locale) {
    let t = strings(locale);
    let (body, warning, click_url) = match notice {
        UpdateNotice::Available {
            version,
            current,
            url,
        } => {
            let hint = match locale {
                Locale::Zh => "点击打开下载页。",
                Locale::En => "Click to open the release page.",
            };
            (
                format!(
                    "{} {hint}",
                    format_alert_available(locale, version, current)
                ),
                false,
                Some(url.as_str()),
            )
        }
        UpdateNotice::UpToDate { version } => {
            (format_alert_up_to_date(locale, version), false, None)
        }
        UpdateNotice::Failed => (t.alert_failed_body.to_string(), true, None),
    };
    win_notify::show_balloon(
        tray.window_handle(),
        guid,
        t.alert_title,
        &body,
        warning,
        click_url,
    );
}

#[cfg(target_os = "windows")]
fn show_error_alert(tray: &TrayIcon, guid: u128, message: &str) {
    win_notify::show_balloon(
        tray.window_handle(),
        guid,
        "TacitContext",
        message,
        true,
        None,
    );
}

#[cfg(target_os = "linux")]
fn show_update_alert(notice: &UpdateNotice, locale: Locale) {
    use std::process::Stdio;
    let t = strings(locale);
    let title = t.alert_title;
    let body = match notice {
        UpdateNotice::Available {
            version,
            current,
            url,
        } => format!(
            "{}\n{url}",
            format_alert_available(locale, version, current)
        ),
        UpdateNotice::UpToDate { version } => format_alert_up_to_date(locale, version),
        UpdateNotice::Failed => t.alert_failed_body.to_string(),
    };
    std::thread::spawn(move || {
        let _ = Command::new("notify-send")
            .args([title, body.as_str()])
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .status();
    });
}

#[cfg(target_os = "linux")]
fn show_error_alert(message: String) {
    use std::process::Stdio;
    std::thread::spawn(move || {
        let _ = Command::new("notify-send")
            .args(["TacitContext", message.as_str()])
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .status();
    });
}

#[cfg(target_os = "macos")]
pub fn run_event_loop(
    initial: TraySnapshot,
    guid: u128,
    ui_rx: Receiver<UiMessage>,
    on_menu_event: impl Fn(String) + 'static,
) -> Result<(), Box<dyn std::error::Error>> {
    use objc2::MainThreadMarker;
    use objc2_app_kit::{NSApplication, NSApplicationActivationPolicy, NSEventMask};
    use objc2_foundation::{NSDate, NSDefaultRunLoopMode};

    let mtm = MainThreadMarker::new().expect("tacit-tray must run on the main thread");
    let app = NSApplication::sharedApplication(mtm);
    app.setActivationPolicy(NSApplicationActivationPolicy::Accessory);
    app.finishLaunching();

    let locale = detect_locale();
    let (tray, mut widgets, mut last_model) = build_tray(&initial, locale, guid)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        let should_quit = objc2::rc::autoreleasepool(|_| {
            let (snapshots, alert, error_alert, quit) = drain_ui_messages(&ui_rx);
            if quit {
                return true;
            }
            for snapshot in &snapshots {
                apply_snapshot(
                    &tray,
                    guid,
                    &mut widgets,
                    &mut last_model,
                    &mut last_badge,
                    snapshot,
                    locale,
                );
            }
            if let Some(notice) = alert {
                show_update_alert(mtm, &app, &notice, locale);
            }
            if let Some(err) = error_alert {
                show_error_alert(mtm, &app, &err, locale);
            }

            while let Ok(event) = menu_rx.try_recv() {
                dispatch_menu_event(event.id.0, &last_model, &on_menu_event);
            }

            let until = NSDate::dateWithTimeIntervalSinceNow(0.05);
            // Drain one AppKit event slice so NSMenu stays responsive while polling channels.
            let event = unsafe {
                app.nextEventMatchingMask_untilDate_inMode_dequeue(
                    NSEventMask::Any,
                    Some(&until),
                    NSDefaultRunLoopMode,
                    true,
                )
            };
            if let Some(ev) = event {
                app.sendEvent(&ev);
            }
            false
        });
        if should_quit {
            return Ok(());
        }
    }
}

#[cfg(target_os = "windows")]
fn enable_windows_dpi_awareness() {
    use core::ffi::c_void;
    use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};

    // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (DPI_AWARENESS_CONTEXT)-4
    const DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2: *mut c_void = (-4isize) as *mut c_void;
    type SetProcessDpiAwarenessContextFn = unsafe extern "system" fn(*mut c_void) -> i32;

    // Resolve dynamically so the PE import table does not take a hard dependency on Win10 1703+.
    const USER32_UTF16: [u16; 11] = [
        b'u' as u16,
        b's' as u16,
        b'e' as u16,
        b'r' as u16,
        b'3' as u16,
        b'2' as u16,
        b'.' as u16,
        b'd' as u16,
        b'l' as u16,
        b'l' as u16,
        0,
    ];
    unsafe {
        let user32 = GetModuleHandleW(USER32_UTF16.as_ptr());
        if user32.is_null() {
            return;
        }
        if let Some(proc) = GetProcAddress(
            user32,
            c"SetProcessDpiAwarenessContext".as_ptr().cast::<u8>(),
        ) {
            let set_dpi: SetProcessDpiAwarenessContextFn = std::mem::transmute(proc);
            let _ = set_dpi(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
    }
}

#[cfg(target_os = "windows")]
pub fn run_event_loop(
    initial: TraySnapshot,
    guid: u128,
    ui_rx: Receiver<UiMessage>,
    on_menu_event: impl Fn(String) + 'static,
) -> Result<(), Box<dyn std::error::Error>> {
    use std::mem::MaybeUninit;
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        DispatchMessageW, MSG, PM_REMOVE, PeekMessageW, TranslateMessage, WM_QUIT,
    };

    enable_windows_dpi_awareness();
    let locale = detect_locale();
    let (tray, mut widgets, mut last_model) = build_tray(&initial, locale, guid)?;
    win_notify::install_click_handler(tray.window_handle());
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    let result = loop {
        let (snapshots, alert, error_alert, quit) = drain_ui_messages(&ui_rx);
        if quit {
            break Ok(());
        }
        for snapshot in &snapshots {
            apply_snapshot(
                &tray,
                guid,
                &mut widgets,
                &mut last_model,
                &mut last_badge,
                snapshot,
                locale,
            );
        }
        if let Some(notice) = alert {
            show_update_alert(&tray, guid, &notice, locale);
        }
        if let Some(err) = error_alert {
            show_error_alert(&tray, guid, &err);
        }

        while let Ok(event) = menu_rx.try_recv() {
            dispatch_menu_event(event.id.0, &last_model, &on_menu_event);
        }

        unsafe {
            let mut msg = MaybeUninit::<MSG>::zeroed();
            while PeekMessageW(msg.as_mut_ptr(), std::ptr::null_mut(), 0, 0, PM_REMOVE) != 0 {
                let msg = msg.assume_init();
                if msg.message == WM_QUIT {
                    win_notify::remove_click_handler(tray.window_handle());
                    return Ok(());
                }
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }

        std::thread::sleep(std::time::Duration::from_millis(25));
    };

    win_notify::remove_click_handler(tray.window_handle());
    result
}

#[cfg(target_os = "linux")]
pub fn run_event_loop(
    initial: TraySnapshot,
    guid: u128,
    ui_rx: Receiver<UiMessage>,
    on_menu_event: impl Fn(String) + 'static,
) -> Result<(), Box<dyn std::error::Error>> {
    let locale = detect_locale();
    let (tray, mut widgets, mut last_model) = build_tray(&initial, locale, guid)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        let (snapshots, alert, error_alert, quit) = drain_ui_messages(&ui_rx);
        if quit {
            return Ok(());
        }
        for snapshot in &snapshots {
            apply_snapshot(
                &tray,
                guid,
                &mut widgets,
                &mut last_model,
                &mut last_badge,
                snapshot,
                locale,
            );
        }
        if let Some(notice) = alert {
            show_update_alert(&notice, locale);
        }
        if let Some(err) = error_alert {
            show_error_alert(err);
        }

        while let Ok(event) = menu_rx.try_recv() {
            dispatch_menu_event(event.id.0, &last_model, &on_menu_event);
        }

        std::thread::sleep(std::time::Duration::from_millis(40));
    }
}
