//! Offline prototype: bounded, permission-gated capture decisions.
//! No OS calls, image data, network, filesystem, or input injection.
#![forbid(unsafe_code)]

use std::sync::atomic::{AtomicU64, Ordering};
static NEXT_SERIAL: AtomicU64 = AtomicU64::new(1);

pub const MAX_NATIVE_PIXELS: u64 = 3840 * 2160;
pub const MAX_NATIVE_SIDE: u32 = 7680;
pub const MAX_NATIVE_BGRA_BYTES: u64 = MAX_NATIVE_PIXELS * 4;
pub const MAX_OUTPUT_PIXELS: u64 = 1_150_000;
pub const MAX_OUTPUT_SIDE: u32 = 1568;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Window {
    /// A session-scoped, nonzero identity; must not be just a reused HWND.
    pub id: u64,
    pub x: i32,
    pub y: i32,
    pub width: u32,
    pub height: u32,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Privacy {
    /// All relevant controls have been checked; no protected fields detected.
    Checked,
    Sensitive,
    Unknown,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Observation {
    pub window: Window,
    /// Backend update generation for meaningful changes to target content.
    pub revision: u64,
    pub privacy: Privacy,
    pub locked: bool,
    pub complete: bool,
    /// Count named, actionable controls, excluding title-bar/system buttons.
    pub useful_controls: u32,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Plan {
    pub native_bgra_bytes: u64,
    pub output_width: u32,
    pub output_height: u32,
    pub output_bgra_bytes: u64,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum SizeError { Invalid, TooLarge }

/// The limits are checked before any caller allocates a capture surface.
/// A plan is not a measurement of peak process/GPU memory.
pub fn plan(width: u32, height: u32) -> Result<Plan, SizeError> {
    if width == 0 || height == 0 { return Err(SizeError::Invalid); }
    let pixels = u64::from(width) * u64::from(height);
    if width > MAX_NATIVE_SIDE || height > MAX_NATIVE_SIDE || pixels > MAX_NATIVE_PIXELS {
        return Err(SizeError::TooLarge);
    }
    // Integer search for the largest scale in millionths with bounded dimensions.
    // We avoid rounding above the pixel/side cap and floating-point edge cases.
    const ONE: u64 = 1_000_000;
    let output_at = |scale: u64| {
        (((u64::from(width) * scale / ONE).max(1)) as u32,
         ((u64::from(height) * scale / ONE).max(1)) as u32)
    };
    let fits = |(w,h): (u32,u32)| w <= MAX_OUTPUT_SIDE && h <= MAX_OUTPUT_SIDE
        && u64::from(w) * u64::from(h) <= MAX_OUTPUT_PIXELS;
    let (mut lo, mut hi) = (0, ONE);
    while lo < hi {
        let mid = lo + (hi - lo + 1) / 2;
        if fits(output_at(mid)) { lo = mid; } else { hi = mid - 1; }
    }
    let (w,h) = output_at(lo);
    Ok(Plan { native_bgra_bytes: pixels * 4, output_width: w, output_height: h,
        output_bgra_bytes: u64::from(w) * u64::from(h) * 4 })
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Deny { Disabled, Locked, Privacy, Incomplete, InvalidWindow, TooLarge,
    EnoughText, NotAuthorized, NoRequest, PreviousFailure, Busy }

#[derive(Debug, Eq, PartialEq)]
pub struct Ticket { window: Window, serial: u64, plan: Plan }
impl Ticket { pub fn plan(&self) -> Plan { self.plan } }

/// One session, one authorized window, one outstanding capture at most.
/// The application must call observe on every window/lock/privacy change, even
/// when not requesting a frame. It must drop pixels if accept returns false.
#[derive(Default)]
pub struct Session {
    enabled: bool,
    current: Option<Observation>,
    authorized: Option<Window>,
    requested: bool,
    failure: Option<Window>,
    pending: Option<(u64, bool)>, // serial, still valid; stays busy until completion
}

impl Session {
    pub fn enable(&mut self, enabled: bool) {
        self.enabled = enabled;
        if !enabled { self.revoke(); }
    }
    fn revoke(&mut self) {
        self.authorized = None;
        self.requested = false;
        self.invalidate_pending();
    }
    fn invalidate_pending(&mut self) {
        if let Some((_, valid)) = &mut self.pending { *valid = false; }
    }
    pub fn observe(&mut self, now: Observation) {
        if self.current.map(|old| old.window) != Some(now.window) {
            self.revoke();
            self.failure = None;
        }
        if now.locked || now.privacy != Privacy::Checked || !now.complete || now.window.id == 0 {
            self.revoke();
        }
        // Clear snapshot-derived authorization even when a new UI read changes
        // only control count. A stale capture must not override a fresher read.
        if self.current != Some(now) {
            self.invalidate_pending();
            self.requested = false;
        }
        self.current = Some(now);
    }
    fn eligible(&self) -> Result<Observation, Deny> {
        if !self.enabled { return Err(Deny::Disabled); }
        let now = self.current.ok_or(Deny::InvalidWindow)?;
        if now.locked { return Err(Deny::Locked); }
        if now.privacy != Privacy::Checked { return Err(Deny::Privacy); }
        if !now.complete { return Err(Deny::Incomplete); }
        if now.window.id == 0 { return Err(Deny::InvalidWindow); }
        Ok(now)
    }
    /// Called only by trusted UI after a human explicitly permits this window.
    pub fn authorize_current(&mut self) -> Result<(), Deny> {
        let now = self.eligible()?;
        self.authorized = Some(now.window);
        Ok(())
    }
    /// Called when a picture is requested; text-first by default. A request
    /// is not permission. Force is useful for UI that cannot be read from UIA.
    pub fn request(&mut self, force: bool) -> Result<(), Deny> {
        let now = self.eligible()?;
        if self.authorized != Some(now.window) { return Err(Deny::NotAuthorized); }
        if self.pending.is_some() { return Err(Deny::Busy); }
        if self.failure == Some(now.window) { return Err(Deny::PreviousFailure); }
        if !force && now.useful_controls >= 3 { return Err(Deny::EnoughText); }
        self.requested = true;
        Ok(())
    }
    /// Call immediately before allocating/capturing. Consume a request once.
    pub fn begin(&mut self) -> Result<Ticket, Deny> {
        let now = self.eligible()?;
        if self.pending.is_some() { return Err(Deny::Busy); }
        if self.authorized != Some(now.window) { return Err(Deny::NotAuthorized); }
        if !self.requested { return Err(Deny::NoRequest); }
        self.requested = false;
        if self.failure == Some(now.window) { return Err(Deny::PreviousFailure); }
        let p = match plan(now.window.width, now.window.height) {
            Ok(p) => p,
            Err(e) => { self.failure = Some(now.window); return Err(match e {
                SizeError::Invalid => Deny::InvalidWindow, SizeError::TooLarge => Deny::TooLarge }); }
        };
        // Never allow a ticket identity to wrap and match an earlier capture.
        let serial = loop {
            let n = NEXT_SERIAL.load(Ordering::Relaxed);
            let next = n.checked_add(1).ok_or(Deny::Disabled)?;
            if NEXT_SERIAL.compare_exchange_weak(n, next, Ordering::Relaxed, Ordering::Relaxed).is_ok() { break n; }
        };
        self.pending = Some((serial, true));
        Ok(Ticket { window: now.window, serial, plan: p })
    }
    /// Recheck privacy/window before using a frame (not before remote sending
    /// or clicking: those still require their own explicit policy). The caller
    /// must stop/join the backend and release its buffers before finishing a
    /// canceled capture; revoked tickets stay busy until this call.
    pub fn finish(&mut self, ticket: Ticket, success: bool, fresh: Observation) -> bool {
        if self.pending.map(|(serial, _)| serial) != Some(ticket.serial) { return false; }
        self.observe(fresh);
        let valid = self.pending.take() == Some((ticket.serial, true));
        if !valid { return false; }
        if self.eligible().is_err() || self.authorized != Some(fresh.window) || ticket.window != fresh.window {
            return false;
        }
        if !success { self.failure = Some(ticket.window); return false; }
        true
    }
}

#[cfg(test)]
mod tests;
