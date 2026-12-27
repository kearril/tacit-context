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
) -> (Vec<TraySnapshot>, Option<UpdateNotice>, bool) {
    let mut snapshots = Vec::new();
    let mut alert = None;
    let mut quit = false;
    while let Ok(msg) = ui_rx.try_recv() {
        match msg {
            UiMessage::Update(snapshot) => snapshots.push(snapshot),
            UiMessage::UpdateAlert(notice) => alert = Some(notice),
            UiMessage::Quit => quit = true,
        }
    }
    (snapshots, alert, quit)
}

fn build_tray(
    initial: &TraySnapshot,
    locale: Locale,
) -> Result<(TrayIcon, TrayMenuWidgets, MenuModel), Box<dyn std::error::Error>> {
    let model = MenuModel::from_snapshot(initial, locale);
    let widgets = TrayMenuWidgets::build(&model, locale)?;
    let (icon, is_template) =
        render_icon(initial.icon_badge(), cfg!(target_os = "macos")).into_tray_icon()?;

    let builder = TrayIconBuilder::new()
        .with_menu(Box::new(widgets.menu.clone()))
        .with_tooltip(&model.tooltip)
        .with_menu_on_left_click(true);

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
    widgets: &mut TrayMenuWidgets,
    last_model: &mut MenuModel,
    last_badge: &mut crate::icons::IconBadge,
    snapshot: &TraySnapshot,
    locale: Locale,
) {
    let model = MenuModel::from_snapshot(snapshot, locale);
    if model != *last_model {
        widgets.apply(&model);
        let _ = tray.set_tooltip(Some(&model.tooltip));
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

#[cfg(target_os = "windows")]
fn show_update_alert(notice: &UpdateNotice, locale: Locale) {
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        IDYES, MB_ICONINFORMATION, MB_ICONWARNING, MB_OK, MB_SETFOREGROUND, MB_TOPMOST, MB_YESNO,
        MessageBoxW,
    };

    let t = strings(locale);
    let to_wide = |s: &str| -> Vec<u16> { s.encode_utf16().chain(std::iter::once(0)).collect() };
    let title = to_wide(t.alert_title);

    let (body, flags, open_url) = match notice {
        UpdateNotice::Available {
            version,
            current,
            url,
        } => {
            let prompt = match locale {
                Locale::Zh => "是否打开下载页？",
                Locale::En => "Open the release page?",
            };
            (
                format!(
                    "{}\n\n{prompt}",
                    format_alert_available(locale, version, current)
                ),
                MB_YESNO | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST,
                Some(url.as_str()),
            )
        }
        UpdateNotice::UpToDate { version } => (
            format_alert_up_to_date(locale, version),
            MB_OK | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST,
            None,
        ),
        UpdateNotice::Failed => (
            t.alert_failed_body.to_string(),
            MB_OK | MB_ICONWARNING | MB_SETFOREGROUND | MB_TOPMOST,
            None,
        ),
    };
    let text = to_wide(&body);
    let result = unsafe { MessageBoxW(std::ptr::null_mut(), text.as_ptr(), title.as_ptr(), flags) };
    if let Some(url) = open_url
        && result == IDYES
    {
        let _ = open::that(url);
    }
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

#[cfg(target_os = "macos")]
pub fn run_event_loop(
    initial: TraySnapshot,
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
    let (tray, mut widgets, mut last_model) = build_tray(&initial, locale)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        let should_quit = objc2::rc::autoreleasepool(|_| {
            let (snapshots, alert, quit) = drain_ui_messages(&ui_rx);
            if quit {
                return true;
            }
            for snapshot in &snapshots {
                apply_snapshot(
                    &tray,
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
pub fn run_event_loop(
    initial: TraySnapshot,
    ui_rx: Receiver<UiMessage>,
    on_menu_event: impl Fn(String) + 'static,
) -> Result<(), Box<dyn std::error::Error>> {
    use std::mem::MaybeUninit;
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        DispatchMessageW, MSG, PM_REMOVE, PeekMessageW, TranslateMessage, WM_QUIT,
    };

    let locale = detect_locale();
    let (tray, mut widgets, mut last_model) = build_tray(&initial, locale)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        let (snapshots, alert, quit) = drain_ui_messages(&ui_rx);
        if quit {
            return Ok(());
        }
        for snapshot in &snapshots {
            apply_snapshot(
                &tray,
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

        while let Ok(event) = menu_rx.try_recv() {
            dispatch_menu_event(event.id.0, &last_model, &on_menu_event);
        }

        unsafe {
            let mut msg = MaybeUninit::<MSG>::zeroed();
            while PeekMessageW(msg.as_mut_ptr(), std::ptr::null_mut(), 0, 0, PM_REMOVE) != 0 {
                let msg = msg.assume_init();
                if msg.message == WM_QUIT {
                    return Ok(());
                }
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }

        std::thread::sleep(std::time::Duration::from_millis(40));
    }
}

#[cfg(target_os = "linux")]
pub fn run_event_loop(
    initial: TraySnapshot,
    ui_rx: Receiver<UiMessage>,
    on_menu_event: impl Fn(String) + 'static,
) -> Result<(), Box<dyn std::error::Error>> {
    let locale = detect_locale();
    let (tray, mut widgets, mut last_model) = build_tray(&initial, locale)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        let (snapshots, alert, quit) = drain_ui_messages(&ui_rx);
        if quit {
            return Ok(());
        }
        for snapshot in &snapshots {
            apply_snapshot(
                &tray,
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

        while let Ok(event) = menu_rx.try_recv() {
            dispatch_menu_event(event.id.0, &last_model, &on_menu_event);
        }

        std::thread::sleep(std::time::Duration::from_millis(50));
    }
}
