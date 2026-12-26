use crate::icons::render_icon;
use crate::menu::{MenuModel, TrayMenuWidgets};
use crate::state::TraySnapshot;
use std::process::Command;
use std::sync::mpsc::Receiver;
use tray_icon::menu::MenuEvent;
use tray_icon::{TrayIcon, TrayIconBuilder};

#[derive(Debug)]
pub enum UiMessage {
    Update(TraySnapshot),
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

fn build_tray(
    initial: &TraySnapshot,
) -> Result<(TrayIcon, TrayMenuWidgets, MenuModel), Box<dyn std::error::Error>> {
    let model = MenuModel::from_snapshot(initial);
    let widgets = TrayMenuWidgets::build(&model)?;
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
) {
    let model = MenuModel::from_snapshot(snapshot);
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

    let (tray, mut widgets, mut last_model) = build_tray(&initial)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        let should_quit = objc2::rc::autoreleasepool(|_| {
            while let Ok(msg) = ui_rx.try_recv() {
                match msg {
                    UiMessage::Update(snapshot) => {
                        apply_snapshot(
                            &tray,
                            &mut widgets,
                            &mut last_model,
                            &mut last_badge,
                            &snapshot,
                        );
                    }
                    UiMessage::Quit => return true,
                }
            }

            while let Ok(event) = menu_rx.try_recv() {
                on_menu_event(event.id.0);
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

    let (tray, mut widgets, mut last_model) = build_tray(&initial)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        while let Ok(msg) = ui_rx.try_recv() {
            match msg {
                UiMessage::Update(snapshot) => {
                    apply_snapshot(
                        &tray,
                        &mut widgets,
                        &mut last_model,
                        &mut last_badge,
                        &snapshot,
                    );
                }
                UiMessage::Quit => return Ok(()),
            }
        }

        while let Ok(event) = menu_rx.try_recv() {
            on_menu_event(event.id.0);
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
    let (tray, mut widgets, mut last_model) = build_tray(&initial)?;
    let mut last_badge = initial.icon_badge();
    let menu_rx = MenuEvent::receiver();

    loop {
        while let Ok(msg) = ui_rx.try_recv() {
            match msg {
                UiMessage::Update(snapshot) => {
                    apply_snapshot(
                        &tray,
                        &mut widgets,
                        &mut last_model,
                        &mut last_badge,
                        &snapshot,
                    );
                }
                UiMessage::Quit => return Ok(()),
            }
        }

        while let Ok(event) = menu_rx.try_recv() {
            on_menu_event(event.id.0);
        }

        std::thread::sleep(std::time::Duration::from_millis(50));
    }
}
