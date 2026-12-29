use super::*;

fn obs() -> Observation {
    Observation { window: Window { id: 1, x: -1920, y: 0, width: 1920, height: 1080 },
        revision: 1, privacy: Privacy::Checked, locked: false, complete: true, useful_controls: 0 }
}
fn ready(now: Observation) -> Session {
    let mut s = Session::default(); s.enable(true); s.observe(now);
    s.authorize_current().unwrap(); s
}

#[test]
fn frame_caps_and_bytes() {
    for (w, h) in [(1,1),(1920,1080),(3840,2160),(7680,1080),(1080,7680),(125,3000)] {
        let p = plan(w,h).unwrap();
        assert_eq!(p.native_bgra_bytes, u64::from(w)*u64::from(h)*4);
        assert!(p.native_bgra_bytes <= MAX_NATIVE_BGRA_BYTES);
        assert!(p.output_width <= w && p.output_height <= h);
        assert!(p.output_width > 0 && p.output_height > 0);
        assert!(p.output_width <= MAX_OUTPUT_SIDE && p.output_height <= MAX_OUTPUT_SIDE);
        assert!(p.output_bgra_bytes <= MAX_OUTPUT_PIXELS * 4);
    }
    let small = plan(640,480).unwrap();
    assert_eq!((small.output_width,small.output_height),(640,480));
    assert_eq!(plan(0,100),Err(SizeError::Invalid));
    assert_eq!(plan(5120,2160),Err(SizeError::TooLarge));
    assert_eq!(plan(u32::MAX,u32::MAX),Err(SizeError::TooLarge));
    assert_eq!(plan(7681,1),Err(SizeError::TooLarge));
}
#[test]
fn thousands_of_sizes_stay_inside_limits() {
    for w in (1..=7680).step_by(97) { for h in (1..=7680).step_by(113) {
        if let Ok(p)=plan(w,h) {
            assert!(p.native_bgra_bytes <= MAX_NATIVE_BGRA_BYTES);
            assert!(p.output_bgra_bytes <= MAX_OUTPUT_PIXELS*4);
            assert!(p.output_width <= w.min(MAX_OUTPUT_SIDE));
            assert!(p.output_height <= h.min(MAX_OUTPUT_SIDE));
        }
    }}
}
#[test]
fn permission_and_one_request_per_capture() {
    let now=obs(); let mut s=Session::default(); s.observe(now);
    assert_eq!(s.request(true),Err(Deny::Disabled));
    s.enable(true); assert_eq!(s.request(true),Err(Deny::NotAuthorized));
    s.authorize_current().unwrap(); assert_eq!(s.begin(),Err(Deny::NoRequest));
    s.request(false).unwrap(); let t=s.begin().unwrap();
    assert_eq!(s.request(true),Err(Deny::Busy));
    assert!(s.finish(t,true,now)); assert_eq!(s.begin(),Err(Deny::NoRequest));
}
#[test]
fn text_first_force_is_not_consent() {
    let mut now=obs(); now.useful_controls=3; let mut s=ready(now);
    assert_eq!(s.request(false),Err(Deny::EnoughText));
    s.request(true).unwrap(); let t=s.begin().unwrap(); assert!(s.finish(t,true,now));
}
#[test]
fn changing_window_revokes_and_invalidates() {
    let mut now=obs(); let mut s=ready(now); s.request(true).unwrap(); let t=s.begin().unwrap();
    now.window.id=2; s.observe(now); s.authorize_current().unwrap();
    assert_eq!(s.request(true),Err(Deny::Busy));
    assert!(!s.finish(t,true,now)); s.request(true).unwrap(); let t=s.begin().unwrap();
    assert!(s.finish(t,true,now));
    now.window.x=0; s.observe(now); assert_eq!(s.request(true),Err(Deny::NotAuthorized));
}
#[test]
fn privacy_or_lock_or_incomplete_prevents_capture() {
    for now in [Observation {privacy: Privacy::Sensitive,..obs()}, Observation {privacy:Privacy::Unknown,..obs()},
        Observation {locked:true,..obs()},Observation {complete:false,..obs()}] {
        let mut s=Session::default(); s.enable(true); s.observe(now);
        assert!(s.authorize_current().is_err()); assert!(s.request(true).is_err()); assert!(s.begin().is_err());
    }
}
#[test]
fn sensitive_then_clear_never_revives_old_ticket() {
    let now=obs(); let mut s=ready(now); s.request(true).unwrap(); let t=s.begin().unwrap();
    s.observe(Observation {privacy: Privacy::Sensitive,..now}); s.observe(now);
    assert_eq!(s.request(true),Err(Deny::NotAuthorized));
    s.authorize_current().unwrap(); assert_eq!(s.request(true),Err(Deny::Busy));
    assert!(!s.finish(t,true,now));
    s.request(true).unwrap(); let t=s.begin().unwrap(); assert!(s.finish(t,true,now));
}
#[test]
fn fresh_privacy_check_rejects_even_without_intermediate_observe() {
    let now=obs(); let mut s=ready(now); s.request(true).unwrap(); let t=s.begin().unwrap();
    assert!(!s.finish(t,true,Observation {privacy:Privacy::Unknown,..now}));
    s.observe(now); assert_eq!(s.request(true),Err(Deny::NotAuthorized));
}
#[test]
fn failure_sticky_until_geometry_or_window_changes() {
    let mut now=obs(); let mut s=ready(now); s.request(true).unwrap(); let t=s.begin().unwrap();
    assert!(!s.finish(t,false,now)); assert_eq!(s.request(true),Err(Deny::PreviousFailure));
    s.enable(false); s.enable(true); s.authorize_current().unwrap();
    assert_eq!(s.request(true),Err(Deny::PreviousFailure));
    now.window.width=1280; s.observe(now); s.authorize_current().unwrap();
    s.request(false).unwrap(); let t=s.begin().unwrap(); assert!(s.finish(t,true,now));
}
#[test]
fn oversized_is_refused_before_capture_and_not_retried() {
    let mut now=obs(); now.window.width=5120; now.window.height=2160;
    let mut s=ready(now); s.request(true).unwrap();
    assert_eq!(s.begin(),Err(Deny::TooLarge)); assert_eq!(s.request(true),Err(Deny::PreviousFailure));
}
#[test]
fn cancel_does_not_allow_overlap() {
    let now=obs(); let mut s=ready(now); s.request(true).unwrap(); let t=s.begin().unwrap();
    s.enable(false); s.enable(true); s.authorize_current().unwrap();
    assert_eq!(s.request(true),Err(Deny::Busy)); assert!(!s.finish(t,true,now));
    s.request(true).unwrap(); assert!(s.begin().is_ok());
}
#[test]
fn changed_text_requires_fresh_request() {
    let mut now=obs(); let mut s=ready(now); s.request(false).unwrap();
    now.useful_controls=3; s.observe(now); assert_eq!(s.begin(),Err(Deny::NoRequest));
    assert_eq!(s.request(false),Err(Deny::EnoughText));
}

#[test]
fn changed_content_same_control_count_invalidates_frame() {
    let now=obs(); let mut s=ready(now); s.request(true).unwrap(); let t=s.begin().unwrap();
    let changed = Observation {revision: 2, ..now};
    assert!(!s.finish(t,true,changed));
    s.request(true).unwrap(); let t=s.begin().unwrap(); assert!(s.finish(t,true,changed));
}
