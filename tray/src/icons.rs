use std::io::Cursor;
use tray_icon::Icon;

const COLOR_PNG: &[u8] = include_bytes!("../assets/tray-color.png");
const TEMPLATE_PNG: &[u8] = include_bytes!("../assets/tray-template.png");

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum IconBadge {
    Running,
    Stopped,
    Conflict,
    Update,
}

#[derive(Debug, Clone)]
pub struct RenderedIcon {
    pub rgba: Vec<u8>,
    pub width: u32,
    pub height: u32,
    pub is_template: bool,
}

impl RenderedIcon {
    pub fn into_tray_icon(self) -> Result<(Icon, bool), tray_icon::BadIcon> {
        let icon = Icon::from_rgba(self.rgba, self.width, self.height)?;
        Ok((icon, self.is_template))
    }
}

pub fn render_icon(badge: IconBadge, is_macos: bool) -> RenderedIcon {
    if is_macos {
        render_macos_icon(badge)
    } else {
        render_color_icon(badge)
    }
}

fn render_color_icon(badge: IconBadge) -> RenderedIcon {
    let (mut rgba, width, height) = decode_png(COLOR_PNG);
    if badge == IconBadge::Stopped {
        desaturate(&mut rgba, 0.72);
    }
    let dot_color = match badge {
        IconBadge::Running => [34, 197, 94, 255],   // green
        IconBadge::Stopped => [148, 163, 184, 255], // slate gray
        IconBadge::Conflict => [239, 68, 68, 255],  // red
        IconBadge::Update => [59, 130, 246, 255],   // blue
    };
    overlay_dot(&mut rgba, width, height, dot_color, [15, 23, 42, 235]);
    RenderedIcon {
        rgba,
        width,
        height,
        is_template: false,
    }
}

fn render_macos_icon(badge: IconBadge) -> RenderedIcon {
    let (mut rgba, width, height) = decode_png(TEMPLATE_PNG);
    match badge {
        IconBadge::Running => RenderedIcon {
            rgba,
            width,
            height,
            is_template: true,
        },
        IconBadge::Stopped => {
            for px in rgba.as_chunks_mut::<4>().0 {
                px[3] = ((px[3] as u16 * 120) / 255) as u8;
            }
            RenderedIcon {
                rgba,
                width,
                height,
                is_template: true,
            }
        }
        IconBadge::Conflict | IconBadge::Update => {
            // Non-template mode for colored alert/update dot: render a bright neutral silhouette with a
            // subtle dark halo so it stays legible over both dark and light menu bar wallpapers.
            let original = rgba.clone();
            apply_halo(&mut rgba, &original, width, height, [46, 52, 64, 185]);
            for (px, src) in rgba
                .as_chunks_mut::<4>()
                .0
                .iter_mut()
                .zip(original.as_chunks::<4>().0.iter())
            {
                if src[3] > 0 {
                    let coverage = src[3] as f32 / 255.0;
                    blend_over(px, [236, 240, 246, 255], coverage);
                }
            }
            let dot_color = if badge == IconBadge::Conflict {
                [239, 68, 68, 255]
            } else {
                [59, 130, 246, 255]
            };
            overlay_dot(&mut rgba, width, height, dot_color, [46, 52, 64, 220]);
            RenderedIcon {
                rgba,
                width,
                height,
                is_template: false,
            }
        }
    }
}

fn decode_png(bytes: &[u8]) -> (Vec<u8>, u32, u32) {
    let decoder = png::Decoder::new(Cursor::new(bytes));
    let mut reader = decoder.read_info().expect("embedded icon PNG is valid");
    let mut buf = vec![
        0;
        reader
            .output_buffer_size()
            .expect("embedded icon PNG buffer size")
    ];
    let info = reader
        .next_frame(&mut buf)
        .expect("embedded icon PNG frame decodes");
    buf.truncate(info.buffer_size());
    (buf, info.width, info.height)
}

fn apply_halo(dst: &mut [u8], src: &[u8], width: u32, height: u32, color: [u8; 4]) {
    dst.fill(0);
    let w = width as i32;
    let h = height as i32;
    for y in 0..h {
        for x in 0..w {
            let mut max_cov = 0.0_f32;
            for dy in -1..=1 {
                for dx in -1..=1 {
                    let nx = x + dx;
                    let ny = y + dy;
                    if nx < 0 || ny < 0 || nx >= w || ny >= h {
                        continue;
                    }
                    let idx = ((ny * w + nx) * 4 + 3) as usize;
                    let alpha = src[idx] as f32 / 255.0;
                    if alpha <= 0.0 {
                        continue;
                    }
                    let weight = if dx == 0 && dy == 0 {
                        1.0
                    } else if dx == 0 || dy == 0 {
                        0.95
                    } else {
                        0.6
                    };
                    max_cov = max_cov.max(alpha * weight);
                }
            }
            if max_cov > 0.0 {
                let idx = ((y * w + x) * 4) as usize;
                blend_over(&mut dst[idx..idx + 4], color, max_cov);
            }
        }
    }
}

fn desaturate(rgba: &mut [u8], alpha_scale: f32) {
    for px in rgba.as_chunks_mut::<4>().0 {
        let lum = (0.299 * px[0] as f32 + 0.587 * px[1] as f32 + 0.114 * px[2] as f32) as u8;
        px[0] = lum;
        px[1] = lum;
        px[2] = lum;
        px[3] = (px[3] as f32 * alpha_scale) as u8;
    }
}

fn overlay_dot(rgba: &mut [u8], width: u32, height: u32, fill: [u8; 4], ring: [u8; 4]) {
    let wf = width as f32;
    let hf = height as f32;
    let radius = (wf * 0.17).max(4.0);
    let ring_radius = radius + 1.3;
    let cx = wf - ring_radius - 1.0;
    let cy = hf - ring_radius - 1.0;

    for y in 0..height {
        for x in 0..width {
            let dx = x as f32 + 0.5 - cx;
            let dy = y as f32 + 0.5 - cy;
            let dist = (dx * dx + dy * dy).sqrt();
            let idx = ((y * width + x) * 4) as usize;

            if dist <= radius + 0.5 {
                let coverage = (radius + 0.5 - dist).clamp(0.0, 1.0);
                blend_over(&mut rgba[idx..idx + 4], fill, coverage);
            } else if dist <= ring_radius + 0.5 {
                let coverage = (ring_radius + 0.5 - dist).clamp(0.0, 1.0);
                blend_over(&mut rgba[idx..idx + 4], ring, coverage);
            }
        }
    }
}

fn blend_over(dst: &mut [u8], src: [u8; 4], coverage: f32) {
    let sa = (src[3] as f32 / 255.0) * coverage;
    let da = dst[3] as f32 / 255.0;
    let out_a = sa + da * (1.0 - sa);
    if out_a <= 1e-6 {
        return;
    }
    for i in 0..3 {
        let sc = src[i] as f32 / 255.0;
        let dc = dst[i] as f32 / 255.0;
        let out_c = (sc * sa + dc * da * (1.0 - sa)) / out_a;
        dst[i] = (out_c * 255.0 + 0.5).clamp(0.0, 255.0) as u8;
    }
    dst[3] = (out_a * 255.0 + 0.5).clamp(0.0, 255.0) as u8;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn renders_all_badges_for_macos_and_color_platforms() {
        for badge in [
            IconBadge::Running,
            IconBadge::Stopped,
            IconBadge::Conflict,
            IconBadge::Update,
        ] {
            let color = render_icon(badge, false);
            assert_eq!(color.width, 32);
            assert_eq!(color.height, 32);
            assert_eq!(color.rgba.len(), 32 * 32 * 4);
            assert!(!color.is_template);

            let mac = render_icon(badge, true);
            assert_eq!(mac.width, 36);
            assert_eq!(mac.height, 36);
            assert_eq!(mac.rgba.len(), 36 * 36 * 4);
            let expected_template = matches!(badge, IconBadge::Running | IconBadge::Stopped);
            assert_eq!(mac.is_template, expected_template);
        }

        let mac_running = render_icon(IconBadge::Running, true);
        let mac_stopped = render_icon(IconBadge::Stopped, true);
        let running_alpha: u64 = mac_running
            .rgba
            .as_chunks::<4>()
            .0
            .iter()
            .map(|p| p[3] as u64)
            .sum();
        let stopped_alpha: u64 = mac_stopped
            .rgba
            .as_chunks::<4>()
            .0
            .iter()
            .map(|p| p[3] as u64)
            .sum();
        assert!(stopped_alpha < running_alpha);
    }
}
